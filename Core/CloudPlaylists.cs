using System.Text.Json;
using Azure;

namespace Worship;

public sealed partial class CloudLibrary
{
    public IEnumerable<StoredPlaylist> SharedPlaylists => library.Playlists.All.Where(p => p.Container == Container);

    public int RecoveredPlaylists
    {
        get; private set;
    }

    public void SharePlaylist(PlaylistRef reference)
    {
        RequireWrite();
        var entry = library.Playlists.Check(reference);
        if (entry.Container != null || entry.LocalOnly)
        {
            throw new InvalidOperationException(Messages.ShareablePlaylist);
        }

        QueuePlaylist(entry with
        {
            Container = Container,
            BlobId = Guid.NewGuid()
        });
    }

    private StoredPlaylist Editable(PlaylistRef reference)
    {
        RequireWrite();
        var entry = library.Playlists.Check(reference);
        if (entry.Container != Container)
        {
            throw new InvalidOperationException(Messages.ConnectPlaylistLibrary);
        }

        return entry;
    }

    public NamedPlaylist UpdatePlaylist(PlaylistRef reference, Playlist list)
    {
        var entry = Editable(reference);
        var doc = library.Playlists.Snapshot(entry.List.Name, list, entry.List);
        QueuePlaylist(entry with
        {
            List = doc
        });
        return doc;
    }

    public void DeletePlaylist(PlaylistRef reference)
    {
        var entry = Editable(reference);
        QueuePlaylist(entry with
        {
            List = PlaylistStore.Removed(entry.List)
        });
    }

    private void QueuePlaylist(StoredPlaylist entry)
    {
        var ids = entry.List.Items.Select(i => i.Song).Distinct().ToArray();
        if (ids.Any(id => !library.Songs.TryGetValue(id, out var song) || song.IsPrivate || Find(id)?.Archived == true))
        {
            throw new InvalidOperationException(Messages.RemoveUnsharedSongs);
        }

        if (ids.Any(id => Find(id) == null))
        {
            Share(ids);
        }

        library.Playlists.Put(entry with
        {
            Pending = true
        });
        Changed?.Invoke();
    }

    // Local song IDs can differ from blob IDs. Never send a local ID, song text or credential.
    private static NamedPlaylist Map(NamedPlaylist doc, Guid id, Func<Guid, Guid> translate) =>
        doc with
        {
            Id = id,
            Items = doc.Items.Select(i => i with { Song = translate(i.Song) }).ToArray()
        };

    private async Task<int> SyncPlaylists(CancellationToken token)
    {
        RecoveredPlaylists = 0;
        if (library.Playlists.Warning != null)
        {
            Skipped++;
            return 0;
        }

        int changed = 0;
        var remote = (await storage.ListPlaylists(token)).ToDictionary(r => r.Id);
        var songs = Links.ToDictionary(l => l.BlobId, l => l.LocalId);
        foreach (var info in remote.Values)
        {
            var entry = SharedPlaylists.FirstOrDefault(p => p.BlobId == info.Id);
            if (info.Tag == entry?.Tag)
            {
                continue;
            }

            NamedPlaylist doc;
            try
            {
                var json = await storage.ReadPlaylist(info, token);
                doc = JsonSerializer.Deserialize(json, PlaylistJson.Default.NamedPlaylist) ?? throw new InvalidDataException();
                doc.Validate();
                if (doc.Id != info.Id || doc.Items.Any(i => !songs.TryGetValue(i.Song, out var local) ||
                    !library.Songs.TryGetValue(local, out var chart) || chart.IsPrivate))
                {
                    throw new InvalidDataException();
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or System.Text.DecoderFallbackException
                or RequestFailedException { Status: 404 or 412 })
            {
                Skipped++;
                continue;
            }

            token.ThrowIfCancellationRequested();
            if (entry != null && library.Playlists.Find(entry.List.Id) != entry)
            {
                continue;
            }

            var id = entry?.List.Id ?? (library.Playlists.Find(info.Id) == null ? info.Id : Guid.NewGuid());
            var current = new StoredPlaylist(Map(doc, id, key => songs[key]), Container: Container, BlobId: info.Id, Tag: info.Tag);
            if (entry is { Pending: true, List.Deleted: false } && entry.List.Change != doc.Change)
            {
                library.Playlists.Put(PlaylistStore.Recovered(entry.List), current);
                RecoveredPlaylists++;
            }
            else
            {
                library.Playlists.Put(current);
            }

            changed++;
        }

        if (!CanWrite)
        {
            return changed;
        }

        foreach (var entry in SharedPlaylists.Where(p => p.Pending).ToArray())
        {
            token.ThrowIfCancellationRequested();
            var doc = entry.List;
            if (library.Playlists.Find(doc.Id) != entry || entry.BlobId is not Guid blob)
            {
                continue;
            }

            if (remote.GetValueOrDefault(blob)?.Tag != entry.Tag ||
                doc.Items.Any(i => Find(i.Song) is not { Tag: not null, Pending: false, NeedsReview: false } ||
                    !library.Songs.TryGetValue(i.Song, out var song) || song.IsPrivate))
            {
                Skipped++;
                continue;
            }

            var payload = Map(doc, blob, id => Find(id)!.BlobId);
            var json = JsonSerializer.Serialize(payload, PlaylistJson.Default.NamedPlaylist);
            string tag;
            try
            {
                tag = await storage.WritePlaylist(blob, json, entry.Tag, token);
            }
            catch (RequestFailedException ex) when (ex.Status is 409 or 412)
            {
                // Fetch the winner next time and retain the pending arrangement as a local copy.
                Skipped++;
                continue;
            }

            var latest = library.Playlists.Find(doc.Id)!;
            library.Playlists.Put(latest with
            {
                Tag = tag,
                Pending = latest.List.Change != doc.Change
            });
            changed++;
        }

        return changed;
    }
}
