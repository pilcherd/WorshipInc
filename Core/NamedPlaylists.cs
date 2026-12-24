using System.Text.Json;
using System.Text.Json.Serialization;

namespace Worship;

public record PlaylistRef(Guid Id, Guid Change);

public record NamedPlaylist(Guid Id, string Name, SavedItem[] Items, int Index, int Part,
    DateTimeOffset Modified, long Revision, Guid Change, bool Deleted = false, int? SequenceStep = null)
{
    public const int MaxNameLength = 100;

    [JsonIgnore] public PlaylistRef Reference => new(Id, Change);

    public void Validate()
    {
        if (Id == Guid.Empty || Change == Guid.Empty || Revision is < 1 or long.MaxValue ||
            Name == null || Name.Length > MaxNameLength || Name.Any(char.IsControl) ||
            Items == null || Items.Length > Playlist.MaxItems || Items.Any(i => i == null || i.Song == Guid.Empty || i.Shift is < -Tuning.MaxShift or > Tuning.MaxShift) ||
            (Deleted ? Items.Length != 0 || Name != "" : string.IsNullOrWhiteSpace(Name) || Items.Length == 0) ||
            Index < 0 || Index >= Math.Max(1, Items.Length) || Part < 0)
        {
            throw new InvalidDataException("Invalid saved playlist.");
        }
    }

    public bool Matches(Playlist list) => Items.Length == list.Items.Length &&
        Items.Select((item, i) => item.Song == list.Items[i].Song.Id && item.Shift == list.Items[i].Shift).All(s => s);

    public Playlist Open(Library library)
    {
        if (Deleted)
        {
            throw new InvalidOperationException(Messages.PlaylistDeleted);
        }

        if (Items.Any(i => !library.Songs.ContainsKey(i.Song)))
        {
            throw new InvalidOperationException(Messages.PlaylistMissingSongs);
        }

        return new Playlist(Items.Select(i => new Entry(library.Songs[i.Song], i.Shift)).ToArray(), Index, Part, SequenceStep).Clamp();
    }

    // Deletion is permanent for this ID. A new list with the same name gets a new ID.
    internal bool NewerThan(NamedPlaylist other) => Deleted != other.Deleted ? Deleted :
        Revision != other.Revision ? Revision > other.Revision : Change.CompareTo(other.Change) > 0;
}

// Only the playlist document goes over the wire. Device privacy and Azure links stay local.
public record StoredPlaylist(NamedPlaylist List, bool LocalOnly = false, string? Container = null,
    Guid? BlobId = null, string? Tag = null, bool Pending = false);

[JsonSerializable(typeof(StoredPlaylist[]))]
[JsonSerializable(typeof(NamedPlaylist))]
internal partial class PlaylistJson : JsonSerializerContext;

public sealed class PlaylistStore
{
    private readonly Library library;
    private readonly string path;
    private readonly Dictionary<Guid, StoredPlaylist> records = [];

    public string? Warning
    {
        get;
    }

    internal IEnumerable<StoredPlaylist> All => records.Values;

    public IEnumerable<StoredPlaylist> Recent => All.Where(r => !r.List.Deleted)
        .OrderByDescending(r => r.List.Modified).ThenBy(r => r.List.Name);

    public StoredPlaylist? Find(Guid id) => records.GetValueOrDefault(id);

    public StoredPlaylist? Active(PlaylistRef? reference) =>
        reference != null && Find(reference.Id) is { List.Deleted: false } entry ? entry : null;

    internal PlaylistStore(Library library, string directory)
    {
        this.library = library;
        path = Path.Combine(directory, "playlists.json");
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(path), PlaylistJson.Default.StoredPlaylistArray)
                ?? throw new InvalidDataException();
            foreach (var entry in saved)
            {
                if (entry?.List == null)
                {
                    throw new InvalidDataException();
                }

                entry.List.Validate();
                if (!records.TryAdd(entry.List.Id, entry))
                {
                    throw new InvalidDataException();
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            records.Clear();
            Warning = Messages.PlaylistWarning;
        }
    }

    internal void Put(params StoredPlaylist[] entries)
    {
        if (Warning != null)
        {
            throw new InvalidOperationException(Warning);
        }

        var next = new Dictionary<Guid, StoredPlaylist>(records);
        foreach (var entry in entries)
        {
            entry.List.Validate();
            next[entry.List.Id] = entry;
        }

        Library.Write(path, JsonSerializer.Serialize(next.Values.ToArray(), PlaylistJson.Default.StoredPlaylistArray));
        foreach (var entry in entries)
        {
            records[entry.List.Id] = entry;
        }
    }

    public Playlist Open(PlaylistRef reference, bool forGroup = false)
    {
        var entry = Check(reference);
        var list = entry.List.Open(library);
        if (forGroup && (entry.LocalOnly || list.Items.Any(i => i.Song.IsPrivate)))
        {
            throw new InvalidOperationException(Messages.PrivatePlaylistGroup);
        }

        return list;
    }

    internal StoredPlaylist Check(PlaylistRef reference)
    {
        if (Active(reference) is not { } current || current.List.Change != reference.Change)
        {
            throw new InvalidOperationException(Messages.PlaylistChanged);
        }

        return current;
    }

    public NamedPlaylist Save(string name, Playlist list, PlaylistRef? update = null, bool? isPrivate = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > NamedPlaylist.MaxNameLength || name.Any(char.IsControl))
        {
            throw new InvalidOperationException(Messages.PlaylistNameLimit);
        }

        if (list.Items.Length is 0 or > Playlist.MaxItems)
        {
            throw new InvalidOperationException(Messages.PlaylistLength);
        }

        var previous = update == null ? null : Check(update);
        if (previous?.Container != null)
        {
            throw new InvalidOperationException(Messages.ManageSharedPlaylist);
        }

        if (Recent.Any(r => r.List.Id != update?.Id && r.List.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(Messages.PlaylistNameTaken);
        }

        var doc = Snapshot(name, list, previous?.List);
        // Keep privacy when updating without an explicit choice. Private songs always win.
        bool local = (isPrivate ?? previous?.LocalOnly ?? false) ||
            doc.Items.Any(i => library.Songs[i.Song].IsPrivate);
        Put(new StoredPlaylist(doc, local));
        return doc;
    }

    internal NamedPlaylist Snapshot(string name, Playlist list, NamedPlaylist? previous)
    {
        list = list.ForStorage();
        if (list.Items.Any(e => !library.Songs.ContainsKey(e.Song.Id)))
        {
            throw new InvalidOperationException(Messages.SyncBeforeSaving);
        }

        var doc = new NamedPlaylist(previous?.Id ?? Guid.NewGuid(), name,
            list.Items.Select(e => new SavedItem(e.Song.Id, e.Shift)).ToArray(), list.Index, list.Part,
            DateTimeOffset.UtcNow, (previous?.Revision ?? 0) + 1, Guid.NewGuid(), SequenceStep: list.SequenceStep);
        doc.Validate();
        return doc;
    }

    internal static NamedPlaylist Removed(NamedPlaylist doc) => new(doc.Id, "", [], 0, 0, DateTimeOffset.UtcNow,
        doc.Revision + 1, Guid.NewGuid(), true);

    public void Delete(PlaylistRef reference)
    {
        var current = Check(reference);
        if (current.Container != null)
        {
            throw new InvalidOperationException(Messages.ManageSharedPlaylist);
        }

        Put(current with
        {
            List = Removed(current.List)
        });
    }

    internal static StoredPlaylist Recovered(NamedPlaylist doc) => new(doc with
    {
        Name = doc.Name[..Math.Min(80, doc.Name.Length)] + " (recovered)",
        Id = Guid.NewGuid(),
        Revision = 1,
        Change = Guid.NewGuid()
    }, LocalOnly: true);
}
