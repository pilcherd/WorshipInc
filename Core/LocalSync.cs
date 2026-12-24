using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Worship;

// Revisions belong to one publisher session. Only the content last accepted on this
// device needs to be remembered across sessions, so offline edits can be distinguished.
public record SongRevision(long Revision, Song Song);

public record LocalRequest(long Cursor, SongRevision[] Changes, PlaylistBatch Playlists);

public record LocalPage(long Latest, SongRevision[] Changes, PlaylistBatch Playlists);

public record PlaylistBatch(long Cursor, NamedPlaylist[] Changes, bool More = false)
{
    internal void Validate()
    {
        if (Cursor < 0 || Changes == null || Changes.Length > 4 || Changes.Any(c => c == null))
        {
            throw new InvalidDataException("Invalid playlist batch.");
        }

        foreach (var item in Changes)
        {
            item.Validate();
        }
    }
}

[JsonSerializable(typeof(Dictionary<Guid, string>), TypeInfoPropertyName = "Hashes")]
internal partial class SyncJson : JsonSerializerContext;

internal sealed class LocalCatalog
{
    private const int MaxSongsPerPage = 64;
    private const int MaxCharactersPerPage = 450_000;

    private readonly Dictionary<Guid, SongRevision> entries = [];
    private long latest;
    private readonly Dictionary<Guid, (long Sequence, NamedPlaylist List)> playlists = [];
    private long sequence;

    public LocalCatalog(IEnumerable<Song> seed, IEnumerable<NamedPlaylist>? saved)
    {
        foreach (var song in seed.Where(s => !s.IsPrivate))
        {
            entries[song.Id] = new(++latest, song);
        }

        foreach (var list in saved ?? [])
        {
            playlists[list.Id] = (++sequence, list);
        }
    }

    private PlaylistBatch ExchangePlaylists(PlaylistBatch request)
    {
        if (request.Cursor > sequence)
        {
            throw new InvalidDataException("Invalid playlist cursor.");
        }

        foreach (var list in request.Changes)
        {
            if (playlists.TryGetValue(list.Id, out var old) && !list.NewerThan(old.List))
            {
                continue;
            }

            if (list.Items.Any(i => !entries.ContainsKey(i.Song)))
            {
                throw new InvalidDataException("Sync the songs before sharing a playlist.");
            }

            playlists[list.Id] = (++sequence, list);
        }

        if (request.Cursor == sequence)
        {
            return new(sequence, []);
        }

        var page = playlists.Values.Where(p => p.Sequence > request.Cursor).OrderBy(p => p.Sequence).Take(4).ToArray();
        long end = page[^1].Sequence;
        return new(end, page.Select(p => p.List).ToArray(), end < sequence);
    }

    // Keep each exchange well below the frame limit, even with JSON escaping.
    internal static SongRevision[] Batch(IEnumerable<SongRevision> changes)
    {
        List<SongRevision> page = [];
        int chars = 0;
        foreach (var item in changes)
        {
            if (page.Count == MaxSongsPerPage || chars + item.Song.Source.Length > MaxCharactersPerPage)
            {
                break;
            }

            chars += item.Song.Source.Length;
            page.Add(item);
        }

        return page.ToArray();
    }

    internal static void Validate(SongRevision[] items)
    {
        if (items == null || items.Length > MaxSongsPerPage || items.Any(c => c?.Song == null || c.Song.Id == Guid.Empty ||
            c.Song.IsPrivate || c.Revision < 0 || c.Song.Chart.Sections.Length == 0))
        {
            throw new InvalidDataException("Invalid local library update.");
        }
    }

    // Called under the publisher lock. A stale change is answered with the winning
    // revision through the normal download path. Never overwrite an unseen edit.
    public LocalPage Exchange(LocalRequest request, Action<Song> changed)
    {
        Validate(request.Changes);
        if (request.Playlists == null)
        {
            throw new InvalidDataException("Missing playlist batch.");
        }

        request.Playlists.Validate();
        if (request.Cursor < 0 || request.Cursor > latest)
        {
            throw new InvalidDataException("Invalid library cursor.");
        }

        foreach (var edit in request.Changes)
        {
            var song = edit.Song;
            var existing = entries.GetValueOrDefault(song.Id);
            if ((existing?.Revision ?? 0) != edit.Revision || existing?.Song.Source == song.Source)
            {
                continue;
            }

            entries[song.Id] = new(++latest, song);
            changed(song);
        }

        var saved = ExchangePlaylists(request.Playlists);
        return new(latest, request.Cursor == latest ? [] :
            Batch(entries.Values.Where(e => e.Revision > request.Cursor).OrderBy(e => e.Revision)), saved);
    }
}

public sealed class LocalSync : IDisposable
{
    private readonly Library library;
    private readonly Func<Guid, bool> eligible;
    private readonly Dictionary<Guid, long> revisions = [];
    private readonly Dictionary<Guid, Song> pending = [];
    private readonly Dictionary<Guid, string> baseline;
    private readonly Dictionary<Guid, string> sending = [];
    private long cursor;
    private bool caughtUp;

    public int Conflicts
    {
        get; private set;
    }

    private readonly Dictionary<Guid, Guid> knownLists = [];
    private long playlistCursor;
    private bool moreLists;

    public bool Ready => caughtUp && pending.Count == 0 && !moreLists && !PendingLists.Any();

    public int Count => revisions.Count;

    public IEnumerable<Song> PublicSongs => library.Songs.Values.Where(Shareable);

    private bool EligibleList(StoredPlaylist entry) => !entry.LocalOnly && entry.Container == null &&
        entry.List.Items.All(i => library.Songs.TryGetValue(i.Song, out var song) && Shareable(song));

    private readonly bool songsOnly;

    public IEnumerable<NamedPlaylist> PublicPlaylists => songsOnly ? [] : library.Playlists.All.Where(EligibleList).Select(r => r.List);

    private IEnumerable<NamedPlaylist> PendingLists => PublicPlaylists.Where(p => knownLists.GetValueOrDefault(p.Id) != p.Change);

    public LocalSync(Library library, Func<Guid, bool>? eligible = null, bool songsOnly = false)
    {
        this.songsOnly = songsOnly;
        this.library = library;
        this.eligible = eligible ?? (_ => true);
        baseline = File.Exists(library.LocalSyncPath)
            ? JsonSerializer.Deserialize(File.ReadAllText(library.LocalSyncPath), SyncJson.Default.Hashes) ?? []
            : [];
        foreach (var song in PublicSongs)
        {
            pending[song.Id] = song;
        }

        library.Stored += Queue;
    }

    private bool Shareable(Song song) => !song.IsPrivate && eligible(song.Id);

    private void Queue(Song song)
    {
        if (!Shareable(song) || (revisions.ContainsKey(song.Id) && !sending.ContainsKey(song.Id) &&
            baseline.GetValueOrDefault(song.Id) == Hash(song)))
        {
            pending.Remove(song.Id);
        }
        else
        {
            pending[song.Id] = song;
        }
    }

    private static string Hash(Song song) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(song.Source.ReplaceLineEndings("\n"))));

    public LocalRequest Request()
    {
        // Pull the initial snapshot before proposing any local additions.
        var saved = new PlaylistBatch(playlistCursor, caughtUp && !moreLists && pending.Count == 0
            ? PendingLists.Take(4).ToArray() : []);
        if (!caughtUp || pending.Count == 0)
        {
            return new(cursor, [], saved);
        }

        foreach (var id in pending.Keys.Where(id => !eligible(id)).ToArray())
        {
            pending.Remove(id);
        }

        var batch = LocalCatalog.Batch(pending.Values.Where(Shareable)
            .Select(s => new SongRevision(revisions.GetValueOrDefault(s.Id), s)));
        foreach (var item in batch)
        {
            sending[item.Song.Id] = item.Song.Source;
        }

        return new(cursor, batch, saved);
    }

    public void Receive(LocalPage page)
    {
        LocalCatalog.Validate(page.Changes);
        var saved = page.Playlists ?? throw new InvalidDataException("Missing playlist batch.");
        saved.Validate();
        if (songsOnly && saved.Changes.Length != 0)
        {
            throw new InvalidDataException("Unexpected playlist in a songs-only session.");
        }

        bool dirty = false;
        foreach (var item in page.Changes)
        {
            if (item.Revision <= cursor || item.Revision > page.Latest)
            {
                throw new InvalidDataException("Invalid library revision.");
            }

            cursor = item.Revision;
            var incoming = item.Song;
            var id = incoming.Id;
            revisions[id] = item.Revision;
            var local = library.Songs.GetValueOrDefault(id);
            if (!eligible(id) || local?.IsPrivate == true)
            {
                pending.Remove(id);
                continue;
            }

            var prior = baseline.GetValueOrDefault(id);
            string hash = Hash(incoming);
            sending.Remove(id, out var sent);
            if (local == null || Hash(local) != hash)
            {
                if (local != null && (hash == prior || sent == incoming.Source))
                {
                    // Only this device changed, or a newer local edit arrived during the upload.
                    pending[id] = local;
                    baseline[id] = hash;
                    dirty |= prior != hash;
                    continue;
                }

                if (local != null && Hash(local) != prior)
                {
                    library.PrivateCopy(local, library.PrivateTitle(local));
                    Conflicts++;
                }

                library.Store(incoming);
            }

            pending.Remove(id);
            baseline[id] = hash;
            dirty |= prior != hash;
        }

        caughtUp = cursor == page.Latest;
        foreach (var incoming in saved.Changes)
        {
            var old = library.Playlists.Find(incoming.Id);
            if (old == null || EligibleList(old) && incoming.NewerThan(old.List))
            {
                if (old != null && !old.List.Deleted && incoming.Revision == old.List.Revision)
                {
                    library.Playlists.Put(PlaylistStore.Recovered(old.List), new StoredPlaylist(incoming));
                    Conflicts++;
                }
                else
                {
                    library.Playlists.Put(new StoredPlaylist(incoming));
                }
            }

            knownLists[incoming.Id] = incoming.Change;
        }

        playlistCursor = saved.Cursor;
        moreLists = saved.More;
        if (dirty)
        {
            Library.Write(library.LocalSyncPath, JsonSerializer.Serialize(baseline, SyncJson.Default.Hashes));
        }
    }

    public void Dispose() => library.Stored -= Queue;
}
