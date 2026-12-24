using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Worship;

public record Song(Guid Id, string Source)
{
    [JsonIgnore] public Chart Chart => cached ??= Chart.Parse(Source);

    private Chart? cached;
    private string? searchLyrics;

    internal string SearchLyrics => searchLyrics ??= SongSearch.Normalize(string.Join(" ", Chart.Sections.Select(s => s.Lyrics)));

    // Keep the flag and source in one atomic file, outside the editable song text.
    private const string Marker = "# WorshipInc: private";

    [JsonIgnore]
    public bool IsPrivate
    {
        get; init;
    }

    internal string FileText => IsPrivate ? Marker + "\n" + Source : Source;

    public static Song FromFile(Guid id, string text)
    {
        int end = text.IndexOf('\n');
        return end >= 0 && text[..end].TrimEnd() == Marker
            ? new Song(id, text[(end + 1)..]) { IsPrivate = true }
            : new Song(id, text);
    }
}

public record Section(string Label, string[] Lines)
{
    // Hide old continuation markers but keep the original rows and chord order.
    private static readonly Regex Continuation = new(@"\s*\*\s*(?=(?:\s|\[[^\]]+\])*$)");

    public IEnumerable<string> DisplayLines() =>
        Lines.Select(line => line.Contains('*') ? Continuation.Replace(line, "", 1) : line);

    public string Lyrics => string.Join('\n', DisplayLines().Select(Chart.Words).Where(s => s.Length > 0));
}

public record Chart(string Title, string Artist, string Key, Section[] Sections)
{
    public const int MaxSourceLength = 250_000;

    public int[] Sequence { get; init; } = Enumerable.Range(0, Sections.Length).ToArray();

    public bool HasSequence => !Sequence.SequenceEqual(Enumerable.Range(0, Sections.Length));

    public string Author { get; init; } = "";

    public string Copyright { get; init; } = "";

    public static readonly Regex Chord = new(@"\[([^\]\r\n]+)\]");

    public static string Words(string line) => Chord.Replace(line, "").TrimEnd();

    public static Chart Parse(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > MaxSourceLength)
        {
            throw new InvalidDataException(Messages.SongLength);
        }

        string title = "", artist = "", author = "", composer = "", copyright = "", key = "", label = "";
        bool blank = false;
        List<Section> sections = [];
        List<string> lines = [];
        void Flush()
        {
            if (lines.Count > 0)
            {
                sections.Add(new(label.Length > 0 ? label : $"Part {sections.Count + 1}", [.. lines]));
            }

            label = "";
            lines.Clear();
        }

        foreach (var raw in source.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('#'))
            {
                continue;
            }

            if (line.Length == 0)
            {
                if (label.Length == 0)
                {
                    Flush();
                }

                continue;
            }

            if (line.StartsWith('{') && line.EndsWith('}'))
            {
                var pair = line[1..^1].Split(':', 2, StringSplitOptions.TrimEntries);
                var value = pair.ElementAtOrDefault(1) ?? "";
                var tag = pair[0].ToLowerInvariant() switch
                {
                    "sov" => "start_of_verse",
                    "soc" => "start_of_chorus",
                    "sob" => "start_of_bridge",
                    "eov" => "end_of_verse",
                    "eoc" => "end_of_chorus",
                    "eob" => "end_of_bridge",
                    var other => other
                };
                switch (tag)
                {
                    case "title" or "t":
                        title = value;
                        break;
                    case "artist" or "subtitle" or "st":
                        artist = value;
                        break;
                    case "author":
                        author = value;
                        break;
                    case "copyright":
                        copyright = value;
                        break;
                    case "composer" or "lyricist":
                        composer = value;
                        break;
                    case "key":
                        key = value;
                        break;
                    case "comment" or "c":
                        Flush();
                        if (value == "Empty song")
                        {
                            blank = true;
                        }
                        else
                        {
                            label = value;
                        }

                        break;
                    case "chorus":
                        Flush();
                        if (sections.LastOrDefault(s => s.Label.StartsWith("Chorus", StringComparison.OrdinalIgnoreCase)) is { } chorus)
                        {
                            sections.Add(chorus);
                        }

                        break;
                    default:
                        if (tag.StartsWith("start_of_") && tag.Length > 9)
                        {
                            Flush();
                            label = value.Length > 0 ? value : char.ToUpperInvariant(tag[9]) + tag[10..].Replace('_', ' ');
                        }
                        else if (tag.StartsWith("end_of_"))
                        {
                            Flush();
                        }

                        break;
                }
            }
            else
            {
                lines.Add(raw.TrimEnd());
            }
        }

        Flush();
        if (blank && sections.Count == 0)
        {
            sections.Add(new("Empty song", []));
        }

        if (title.Length == 0 || sections.Count == 0)
        {
            throw new InvalidDataException(Messages.MissingSongContent);
        }

        return new(title, artist, key, [.. sections])
        {
            Author = author.Length > 0 ? author : composer.Length > 0 ? composer : artist,
            Copyright = copyright,
            Sequence = SongSequence.Read(source, sections.Count)
        };
    }
}
