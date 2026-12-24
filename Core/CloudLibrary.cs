using Azure;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Worship;

// LocalId can differ from the blob ID if a personal song already occupied that ID.
public record SongLink(Guid BlobId, Guid LocalId, string? Tag, bool Archived = false,
    bool Pending = false, RemoteSong? Conflict = null, bool Missing = false)
{
    [JsonIgnore] public bool NeedsReview => Conflict != null || Missing;
}

public record LibraryIndex(string Container, Dictionary<Guid, SongLink> Songs, string EditorName = "");

[JsonSerializable(typeof(LibraryIndex))]
internal partial class CatalogJson : JsonSerializerContext;

public enum Resolution
{
    UseShared, KeepBoth, ReplaceShared
}

// All state transitions run on the caller's (UI) context. Network awaits may interleave
// with edits, so recheck the entry before applying a response.
public sealed partial class CloudLibrary
{
    private readonly Library library;
    private readonly ICloudSongs storage;
    private readonly string path;
    private LibraryIndex index;

    public bool CanWrite
    {
        get;
    }

    public bool Running
    {
        get; private set;
    }

    public int Skipped
    {
        get; private set;
    }

    public string Container => index.Container;

    public string EditorName => index.EditorName;

    public IEnumerable<SongLink> Links => index.Songs.Values;

    public int Pending => Links.Count(s => s.Pending) + SharedPlaylists.Count(p => p.Pending);

    public int Conflicts => Links.Count(s => s.NeedsReview);

    public SongLink? Find(Guid local) => index.Songs.GetValueOrDefault(local);

    public event Action<Song>? Updated;

    public event Action? Changed;

    public CloudLibrary(string folder, Library library, LibraryAccess access, ICloudSongs? storage = null)
    {
        this.library = library;
        this.storage = storage ?? new AzureSongs(access);
        CanWrite = access.Editor;
        path = Path.Combine(folder, "shared-library.json");
        index = File.Exists(path)
            ? JsonSerializer.Deserialize(File.ReadAllText(path), CatalogJson.Default.LibraryIndex)
                ?? throw new InvalidDataException("Cannot open sync state.")
            : new(access.Container, []);
        if (index.Container != access.Container)
        {
            throw new InvalidOperationException(Messages.DisconnectFirst);
        }

        if (index.Songs == null || index.Songs.Any(p => p.Value == null || p.Key != p.Value.LocalId))
        {
            throw new InvalidDataException("Invalid sync state.");
        }
    }

    private void Save()
    {
        string temp = path + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(index, CatalogJson.Default.LibraryIndex));
        File.Move(temp, path, true);
        Changed?.Invoke();
    }

    public void SetName(string value)
    {
        index = index with
        {
            EditorName = value.Trim()
        };
        Save();
    }

    public void Forget()
    {
        if (Running || Pending > 0 || Conflicts > 0)
        {
            throw new InvalidOperationException(Messages.FinishSync);
        }

        foreach (var item in SharedPlaylists.ToArray())
        {
            library.Playlists.Put(new StoredPlaylist(item.List, LocalOnly: true));
        }

        File.Delete(path);
    }

    private void RequireWrite()
    {
        if (!CanWrite)
        {
            throw new InvalidOperationException(Messages.ReadOnly);
        }
    }

    private void Track(SongLink link)
    {
        index.Songs[link.LocalId] = link;
        Save();
    }

    public void Share(IEnumerable<Guid> ids)
    {
        RequireWrite();
        var used = Links.Select(l => l.BlobId).ToHashSet();
        foreach (var id in ids.ToArray())
        {
            if (Find(id) != null || !library.Songs.TryGetValue(id, out var song) || song.IsPrivate)
            {
                continue;
            }

            Guid remote = used.Add(id) ? id : Guid.NewGuid();
            index.Songs.Add(id, new(remote, id, null, Pending: true));
        }

        Save();
    }

    public void Edit(Song song)
    {
        if (Find(song.Id) is not { } entry)
        {
            library.Store(song);
            return;
        }

        if (song.IsPrivate)
        {
            throw new InvalidOperationException(Messages.PrivateCopy);
        }

        RequireWrite();
        _ = song.Chart;
        if (!entry.Pending)
        {
            Track(entry with
            {
                Pending = true
            });
        }

        try
        {
            library.Store(song);
        }
        catch
        {
            if (!entry.Pending)
            {
                Track(entry);
            }

            throw;
        }
    }

    public void Archive(Guid id, bool archive)
    {
        RequireWrite();
        var entry = index.Songs[id];
        Track(entry with
        {
            Archived = archive,
            Pending = true
        });
    }

    private void Accept(Song song, RemoteSong remote)
    {
        library.Store(song);
        Track(new(remote.Id, song.Id, remote.Tag, remote.Archived));
        Updated?.Invoke(song);
    }

    public async Task<int> Sync(CancellationToken token = default)
    {
        if (Running)
        {
            return 0;
        }

        Running = true;
        Skipped = 0;
        int changes = 0;
        try
        {
            var remote = (await storage.List(null, token)).ToDictionary(s => s.Id);
            var byBlob = Links.ToDictionary(s => s.BlobId);
            foreach (var info in remote.Values)
            {
                token.ThrowIfCancellationRequested();
                var entry = byBlob.GetValueOrDefault(info.Id);
                if (entry != null && library.Songs.TryGetValue(entry.LocalId, out var existing))
                {
                    if (existing.IsPrivate)
                    {
                        Skipped++;
                        continue;
                    }

                    if (entry.Tag == info.Tag)
                    {
                        if (entry.NeedsReview)
                        {
                            Track(entry with
                            {
                                Conflict = null,
                                Missing = false
                            });
                        }

                        continue;
                    }

                    if (entry.Pending)
                    {
                        if (entry.Conflict != info)
                        {
                            Track(entry with
                            {
                                Conflict = info,
                                Missing = false
                            });
                        }

                        continue;
                    }
                }

                Song downloaded;
                try
                {
                    downloaded = await Preview(info, token);
                }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.DecoderFallbackException
                    or RequestFailedException { Status: 404 or 412 })
                {
                    // A malformed or concurrently replaced blob must not stall unrelated saves.
                    Skipped++;
                    continue;
                }

                token.ThrowIfCancellationRequested();
                if (entry != null && Find(entry.LocalId) != entry)
                {
                    continue;
                }

                if (entry == null && Links.Any(l => l.BlobId == info.Id))
                {
                    continue;
                }

                // Never take ownership of an existing personal file just because IDs match.
                Guid local = entry?.LocalId ?? (library.Songs.ContainsKey(info.Id) ? Guid.NewGuid() : info.Id);
                Accept(new(local, downloaded.Source), info);
                changes++;
            }

            foreach (var entry in Links.ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (Find(entry.LocalId) != entry)
                {
                    continue;
                }

                if (entry.Tag != null && !remote.ContainsKey(entry.BlobId))
                {
                    if (!entry.Missing)
                    {
                        Track(entry with
                        {
                            Conflict = null,
                            Missing = true
                        });
                    }

                    continue;
                }

                if (!entry.Pending || entry.NeedsReview || !CanWrite)
                {
                    continue;
                }

                if (!library.Songs.TryGetValue(entry.LocalId, out var local) || local.IsPrivate)
                {
                    Skipped++;
                    continue;
                }

                string tag;
                try
                {
                    tag = await storage.Write(new(entry.BlobId, local.Source), entry.Archived, entry.Tag, index.EditorName, token);
                }
                catch (RequestFailedException ex) when (ex.Status is 409 or 412)
                {
                    var current = (await storage.List(null, token)).FirstOrDefault(s => s.Id == entry.BlobId);
                    if (current == null)
                    {
                        throw;
                    }

                    Track(index.Songs[entry.LocalId] with
                    {
                        Conflict = current
                    });
                    continue;
                }

                var latest = index.Songs[entry.LocalId];
                bool edited = latest.Archived != entry.Archived || library.Songs[entry.LocalId].Source != local.Source;
                Track(latest with
                {
                    Tag = tag,
                    Pending = edited
                });
                changes++;
            }

            return changes + await SyncPlaylists(token);
        }
        finally { Running = false; }
    }

    public async Task<Song> Preview(RemoteSong info, CancellationToken token = default)
    {
        var song = new Song(info.Id, await storage.Read(info, token));
        _ = song.Chart;
        return song;
    }

    public Task<List<RemoteSong>> History(Guid localId, CancellationToken token = default) =>
        storage.List(index.Songs[localId].BlobId, token);

    public void Restore(SongLink before, RemoteSong version, Song preview)
    {
        RequireWrite();
        if (Running || Find(before.LocalId) != before || before.NeedsReview || before.Pending ||
            version.Id != before.BlobId || preview.Id != version.Id)
        {
            throw new InvalidOperationException(Messages.SyncThenRetry);
        }

        Edit(new(before.LocalId, preview.Source));
        Archive(before.LocalId, version.Archived);
        Updated?.Invoke(library.Songs[before.LocalId]);
    }

    public void Resolve(SongLink seen, Resolution choice, Song? preview = null)
    {
        if (Running || Find(seen.LocalId) != seen || !seen.NeedsReview)
        {
            throw new InvalidOperationException(Messages.SyncThenRetry);
        }

        if (choice == Resolution.ReplaceShared)
        {
            RequireWrite();
            Track(seen with
            {
                Tag = seen.Conflict?.Tag,
                Pending = true,
                Missing = false,
                Conflict = null
            });
            return;
        }

        if (seen.Missing)
        {
            index.Songs.Remove(seen.LocalId);
            Save();
            return;
        }

        if (seen.Conflict == null || preview?.Id != seen.BlobId)
        {
            throw new InvalidOperationException(Messages.SyncThenRetry);
        }

        if (choice == Resolution.KeepBoth)
        {
            library.PrivateCopy(library.Songs[seen.LocalId], library.PrivateTitle(library.Songs[seen.LocalId]));
        }

        Accept(new(seen.LocalId, preview.Source), seen.Conflict);
    }
}
