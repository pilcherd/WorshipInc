using System.Text.Json;
using System.Text.Json.Serialization;

namespace Worship;

public record Entry(Song Song, int Shift = 0)
{
    // Only live sessions need to distinguish repeated copies of the same song.
    public Guid RowId
    {
        get; init;
    }
}

public record Playlist(Entry[] Items, int Index = 0, int Part = 0, int? SequenceStep = null)
{
    public const int MaxItems = 1_000;

    // Removing the live row must not interrupt a performance. While the leader
    // finishes this song, Index points at the next remaining row.
    public Entry? Held
    {
        get; init;
    }

    [JsonIgnore] public Entry? Current => Held ?? Items.ElementAtOrDefault(Index);

    [JsonIgnore] public int NextIndex => Held == null ? Index + 1 : Index;

    public Playlist ForStorage() => Held == null ? this : new Playlist(Items).Select(Math.Min(Index, Items.Length - 1));

    [JsonIgnore] public Section? Section => Current?.Song.Chart.Sections.ElementAtOrDefault(Part);

    // Part always identifies the actual section for projection, even on a manual
    // jump outside the sequence. SequenceStep disambiguates repeated sections.
    [JsonIgnore]
    public int Position => Current is { } entry
        ? SequenceStep ?? Array.IndexOf(entry.Song.Chart.Sequence, Part) : -1;

    public Playlist AtStep(int step)
    {
        if (Current is not { } entry || step < 0 || step >= entry.Song.Chart.Sequence.Length)
        {
            return this;
        }

        var chart = entry.Song.Chart;
        return this with
        {
            Part = chart.Sequence[step],
            SequenceStep = chart.HasSequence ? step : null
        };
    }

    public Playlist AtSection(int part)
    {
        if (Current is not { } entry || part < 0 || part >= entry.Song.Chart.Sections.Length)
        {
            return this;
        }

        if (part == Part)
        {
            return this;
        }

        var order = entry.Song.Chart.Sequence;
        int next = Array.IndexOf(order, part, Position + 1);
        if (next < 0)
        {
            next = Array.IndexOf(order, part);
        }

        return next < 0 ? this with
        {
            Part = part,
            SequenceStep = null
        } : AtStep(next);
    }

    public Playlist Add(Song song) => new Playlist([.. Items, new(song, Items.FirstOrDefault(e => e.Song.Id == song.Id)?.Shift ?? 0)], Items.Length).AtStep(0);

    public Playlist Select(int index) => index < 0 || index >= Items.Length ? this : new Playlist(Items, index).AtStep(0);

    public Playlist Remove()
    {
        if (Current == null)
        {
            return this;
        }

        var items = Items.Where((_, i) => i != Index).ToArray();
        return new Playlist(items, Math.Clamp(Index, 0, Math.Max(0, items.Length - 1))).AtStep(0);
    }

    public Playlist Move(int delta)
    {
        int next = Index + delta;
        if (Current == null || next < 0 || next >= Items.Length)
        {
            return this;
        }

        var items = Items.ToArray();
        (items[Index], items[next]) = (items[next], items[Index]);
        return new(items, next, Part, SequenceStep);
    }

    public Playlist Transpose(int delta)
    {
        if (Current == null)
        {
            return this;
        }

        int shift = (Current.Shift + delta) % Tuning.SemitonesPerOctave;
        return this with
        {
            Items = Items.Select(e => e.Song.Id == Current.Song.Id ? e with { Shift = shift } : e).ToArray(),
            Held = Held == null ? null : Held with
            {
                Shift = shift
            }
        };
    }

    public Playlist Replace(Song song)
    {
        var updated = this with
        {
            Items = Items.Select(e => e.Song.Id == song.Id ? e with { Song = song } : e).ToArray(),
            Held = Held?.Song.Id == song.Id ? Held with
            {
                Song = song
            } : Held
        };
        return Current?.Song.Id == song.Id && !Current.Song.Chart.Sequence.SequenceEqual(song.Chart.Sequence)
            ? updated.AtStep(0) : updated.Clamp();
    }

    public Playlist Clamp()
    {
        var list = this with
        {
            Index = Math.Clamp(Index, 0, Held != null ? Items.Length : Math.Max(0, Items.Length - 1))
        };
        var chart = list.Current?.Song.Chart;
        bool valid = SequenceStep is int step && chart != null && step >= 0 && step < chart.Sequence.Length && chart.Sequence[step] == Part;
        return list with
        {
            Part = Math.Clamp(Part, 0, (chart?.Sections.Length ?? 1) - 1),
            SequenceStep = valid ? SequenceStep : null
        };
    }

    public void Validate()
    {
        static bool Invalid(Entry e) => e?.Song == null || e.Song.Id == Guid.Empty || e.Song.IsPrivate ||
            e.Shift is < -Tuning.MaxShift or > Tuning.MaxShift || e.Song.Chart.Sections.Length == 0;
        if (Items == null || Items.Length > MaxItems || Items.Any(Invalid) || (Held != null && Invalid(Held)) || Clamp() != this)
        {
            throw new InvalidDataException("Invalid shared playlist.");
        }
    }

    internal Playlist IdentifyRows()
    {
        var used = new HashSet<Guid>();
        if (Held != null)
        {
            used.Add(Held.RowId);
        }

        return this with
        {
            Items = Items.Select(e => e.RowId != Guid.Empty && used.Add(e.RowId)
            ? e : e with
            {
                RowId = Guid.NewGuid()
            }).ToArray()
        };
    }

    public Playlist ForGroup()
    {
        var items = Items.Where(e => !e.Song.IsPrivate).ToArray();
        var index = Items.Take(Index).Count(e => !e.Song.IsPrivate);
        var result = new Playlist(items, index, Part, SequenceStep).Clamp();
        return Current?.Song.IsPrivate == true ? result.AtStep(0) : result;
    }
}

// Intentionally excluded from disk and from the wire protocol.
public class Musician
{
    private readonly Dictionary<Guid, int> capos = [];

    public Tuning For(Entry entry) => new(entry.Shift, capos.GetValueOrDefault(entry.Song.Id));

    public void Adjust(Entry entry, int delta) => capos[entry.Song.Id] = Math.Clamp(For(entry).Capo + delta, 0, Tuning.MaxCapo);
}

public record SavedItem(Guid Song, int Shift);

public record SavedList(SavedItem[] Items, int Index, int Part, bool Chords, int TextSize = Library.DefaultTextSize, PlaylistRef? Named = null,
    bool HideSequence = false, int? SequenceStep = null, bool KeepScreenAwake = false);

public sealed class Library
{
    public const int MinTextSize = 12;
    public const int MaxTextSize = 32;
    public const int DefaultTextSize = 20;

    private readonly string folder;
    private readonly string state;

    public Dictionary<Guid, Song> Songs { get; } = [];

    public event Action<Song>? Stored;

    internal string LocalSyncPath => Path.Combine(Path.GetDirectoryName(state)!, "local-sync.json");

    public Playlist Last { get; private set; } = new([]);

    public PlaylistStore Playlists
    {
        get;
    }

    public PlaylistRef? LastNamed
    {
        get; private set;
    }

    public bool Chords { get; private set; } = true;

    public bool ShowSequence { get; set; } = true;

    public bool KeepScreenAwake
    {
        get; set;
    }

    public int TextSize { get; set; } = DefaultTextSize;

    public string? Warning
    {
        get; private set;
    }

    public Library(string path, string? legacyFolder = null)
    {
        folder = Directory.CreateDirectory(Path.Combine(path, "Songs")).FullName;
        Playlists = new(this, path);
        state = Path.Combine(path, "playlist.json");
        // Writing playlist.json last commits the import. Retry interrupted copies on the next open.
        if (!File.Exists(state) && legacyFolder != null && LegacyImport.Exists(legacyFolder))
        {
            var migration = LegacyImport.Load(legacyFolder);
            foreach (var song in migration.Songs)
            {
                Store(song);
            }

            if (migration.Skipped.Length > 0)
            {
                Write(Path.Combine(path, "import-skipped.txt"), string.Join(Environment.NewLine, migration.Skipped));
                Warning = string.Format(Messages.ImportSummaryFormat, Songs.Count, migration.Skipped.Length);
            }

            Save(migration.List, true);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.cho"))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id))
            {
                continue;
            }

            try
            {
                var song = Song.FromFile(id, File.ReadAllText(file));
                _ = song.Chart;
                Songs[id] = song;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                Warning = string.Format(Messages.SkippedChartFormat, Path.GetFileName(file));
            }
        }

        if (!File.Exists(state))
        {
            if (Songs.Count != 0)
            {
                return;
            }

            foreach (var sample in Samples.All)
            {
                Store(sample);
            }

            Save(new(Songs.Values.Select(s => new Entry(s)).ToArray()), true);
            return;
        }

        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(state), WireJson.Default.SavedList)
                ?? throw new InvalidDataException();
            var entries = saved.Items.Where(i => Songs.ContainsKey(i.Song)).Select(i => new Entry(Songs[i.Song], i.Shift)).ToArray();
            Last = new Playlist(entries, saved.Index, saved.Part, saved.SequenceStep).Clamp();
            ShowSequence = !saved.HideSequence;
            KeepScreenAwake = saved.KeepScreenAwake;
            LastNamed = Playlists.Active(saved.Named) == null ? null : saved.Named;
            Chords = saved.Chords;
            TextSize = saved.TextSize is >= MinTextSize and <= MaxTextSize ? saved.TextSize : DefaultTextSize;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException)
        {
            Warning = Messages.RestoreFailed;
        }
    }

    public void Store(Song song)
    {
        _ = song.Chart;
        Write(Path.Combine(folder, $"{song.Id}.cho"), song.FileText);
        Songs[song.Id] = song;
        Stored?.Invoke(song);
    }

    public string PrivateTitle(Song original)
    {
        var titles = Songs.Values.Select(s => s.Chart.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = original.Chart.Title + " (private)";
        if (!titles.Contains(name))
        {
            return name;
        }

        int suffix = 2;
        while (titles.Contains($"{name} {suffix}"))
        {
            suffix++;
        }

        return $"{name} {suffix}";
    }

    public Song PrivateCopy(Song original, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.IndexOfAny(['\r', '\n', '{', '}']) >= 0 ||
            name.Equals(original.Chart.Title, StringComparison.OrdinalIgnoreCase) ||
            Songs.Values.Any(s => s.Chart.Title.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(Messages.SongTitleTaken);
        }

        string newline = original.Source.Contains("\r\n") ? "\r\n" : "\n";
        var lines = original.Source.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith('{') || !line.EndsWith('}'))
            {
                continue;
            }

            string tag = line[1..^1].Split(':', 2)[0].Trim().ToLowerInvariant();
            if (tag is "t" or "title")
            {
                lines[i] = "{title: " + name + "}";
            }
        }

        var copy = new Song(Guid.NewGuid(), string.Join(newline, lines)) { IsPrivate = true };
        Store(copy);
        return copy;
    }

    public void Save(Playlist list, bool chords, PlaylistRef? named = null)
    {
        list = list.ForStorage();
        var saved = new SavedList(list.Items.Select(e => new SavedItem(e.Song.Id, e.Shift)).ToArray(), list.Index, list.Part,
            chords, TextSize, named, !ShowSequence, list.SequenceStep, KeepScreenAwake);
        Write(state, JsonSerializer.Serialize(saved, WireJson.Default.SavedList));
        Last = list;
        LastNamed = named;
        Chords = chords;
    }

    internal static void Write(string path, string contents)
    {
        string temp = path + ".new";
        File.WriteAllText(temp, contents);
        File.Move(temp, path, true);
    }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(SavedList))]
[JsonSerializable(typeof(SharingPreferences))]
[JsonSerializable(typeof(DisplaySettings))]
[JsonSerializable(typeof(Dictionary<Guid, SongPlays>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(Reply))]
internal partial class WireJson : JsonSerializerContext;
