namespace Worship;

public enum PlaylistAction
{
    Add, Remove, Up, Down, Clear, RaiseKey, LowerKey
}

// Guests can change rows, never submit a replacement playlist or choose the
// leader's cursor. Apply each operation to the publisher's latest snapshot.
public record PlaylistChange(PlaylistAction Kind, Guid RowId = default, Song? Song = null)
{
    internal Playlist Apply(Playlist current, bool hasLeader, bool isLeader)
    {
        var items = current.Items;
        if (Kind is PlaylistAction.RaiseKey or PlaylistAction.LowerKey)
        {
            if (!isLeader || current.Current?.RowId != RowId)
            {
                throw new InvalidDataException(GroupWire.LeaderKeyOnly);
            }

            return current.Transpose(Kind == PlaylistAction.RaiseKey ? 1 : -1);
        }

        if (Kind == PlaylistAction.Add)
        {
            if (Song == null || Song.IsPrivate || Song.Id == Guid.Empty || string.IsNullOrWhiteSpace(Song.Source) || items.Length >= Playlist.MaxItems)
            {
                throw new InvalidDataException(GroupWire.CannotShareSong);
            }

            var existing = items.FirstOrDefault(e => e.Song.Id == Song.Id);
            var added = (existing ?? new Entry(Song)) with
            {
                RowId = Guid.NewGuid()
            };
            var result = current with
            {
                Items = [.. items, added]
            };
            return current.Current == null ? result.AtStep(0) : result;
        }

        if (Kind == PlaylistAction.Clear)
        {
            return hasLeader ? current with
            {
                Items = [],
                Index = 0,
                Held = current.Current
            } : new([]);
        }

        int row = Array.FindIndex(items, e => e.RowId == RowId);
        if (row < 0 || RowId == Guid.Empty)
        {
            throw new InvalidDataException(GroupWire.SongRemoved);
        }

        if (Kind == PlaylistAction.Remove)
        {
            if (row == current.Index && current.Held == null && !hasLeader)
            {
                return current.Remove();
            }

            return current with
            {
                Items = items.Where((_, i) => i != row).ToArray(),
                Index = current.Index - (row < current.Index ? 1 : 0),
                Held = current.Held ?? (row == current.Index ? current.Current : null)
            };
        }

        int target = Kind switch
        {
            PlaylistAction.Up => row - 1,
            PlaylistAction.Down => row + 1,
            _ => throw new InvalidDataException("Unknown playlist action.")
        };
        if (target < 0 || target >= items.Length)
        {
            return current;
        }

        var reordered = items.ToArray();
        (reordered[row], reordered[target]) = (items[target], items[row]);
        int index = current.Index;
        if (current.Held == null)
        {
            index = index == row ? target : index == target ? row : index;
        }

        return current with
        {
            Items = reordered,
            Index = index
        };
    }
}
