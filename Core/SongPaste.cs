using System.Text;
using System.Text.RegularExpressions;

namespace Worship;

public static class SongPaste
{
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Heading = new(
        @"^\[?((?:verse|chorus|pre[- ]?chorus|post[- ]?chorus|bridge|intro|outro|ending|refrain|tag|instrumental|interlude|vamp)(?:\s*\d+)?)\]?:?$", IgnoreCase);

    private static readonly Regex Metadata = new(@"^(title|author|artist|key|copyright|composer):\s*(.+)$", IgnoreCase);
    private static readonly Regex Title = new(@"^[ \t]*\{(?:title|t)\s*:", IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex Token = new(@"[^\s|]+");
    private static readonly Regex EmptyKey = new(@"^[ \t]*\{[ \t]*key[ \t]*:?[ \t]*\}[ \t]*(?=\r?$)", IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex Symbol = new(
        @"^[A-G][#b♭♯]?(?:maj|min|dim|aug|sus|add|alt|no|[mM°øΔ0-9()+#b-])*(?:/[A-G][#b♭♯]?)?$",
        RegexOptions.NonBacktracking);

    public static Song Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > Chart.MaxSourceLength)
        {
            throw new InvalidDataException(Messages.SongLength);
        }

        var draft = Song.FromFile(Guid.NewGuid(), text.TrimStart('\uFEFF', '\r', '\n'));
        if (!Title.IsMatch(draft.Source))
        {
            draft = new(draft.Id, ConvertSheet(draft.Source))
            {
                IsPrivate = draft.IsPrivate
            };
        }

        var chart = draft.Chart;
        if (chart.Key.Length > 0 || GuessKey(chart) is not { } key)
        {
            return draft;
        }

        var source = draft.Source;
        string directive = "{key: " + key + "}";
        if (EmptyKey.IsMatch(source))
        {
            source = EmptyKey.Replace(source, directive, 1);
        }
        else
        {
            int end = source.IndexOf('\n', Title.Match(source).Index);
            string newline = source.Contains("\r\n") ? "\r\n" : "\n";
            source = source.Insert(end + 1, directive + newline);
        }

        return source.Length > Chart.MaxSourceLength ? draft : new Song(draft.Id, source) { IsPrivate = draft.IsPrivate };
    }

    private enum Quality
    {
        Major, Minor, Diminished, Open, Dominant
    }

    private readonly record struct Harmony(string Root, int Pitch, Quality Quality);

    private static string? GuessKey(Chart chart)
    {
        var chords = new List<Harmony>();
        foreach (var line in chart.Sections.SelectMany(s => s.Lines))
        {
            foreach (Match mark in Chart.Chord.Matches(line))
            {
                var symbol = mark.Groups[1].Value.Trim().Replace('♭', 'b').Replace('♯', '#');
                if (!Symbol.IsMatch(symbol))
                {
                    continue;
                }

                // An inversion changes the bass, not the harmonic root.
                int length = symbol.Length > 1 && symbol[1] is '#' or 'b' ? 2 : 1;
                string root = symbol[..length];
                string suffix = symbol[length..].Split('/')[0];
                var quality = suffix switch
                {
                    "5" => Quality.Open,
                    _ when suffix.Contains("sus") => Quality.Open,
                    _ when suffix.StartsWith("dim") || suffix.StartsWith('°') || suffix.StartsWith('ø') ||
                        suffix.StartsWith("m7b5") => Quality.Diminished,
                    _ when suffix.StartsWith('-') || suffix.StartsWith('m') && !suffix.StartsWith("maj") => Quality.Minor,
                    _ when suffix.StartsWith('7') || suffix.StartsWith('9') || suffix.StartsWith("11") ||
                        suffix.StartsWith("13") => Quality.Dominant,
                    _ => Quality.Major
                };
                chords.Add(new(root, Tuning.Pitch(root), quality));
            }
        }

        if (chords.Count == 0)
        {
            return null;
        }

        // Compare the chord qualities of each possible tonic. Minor also allows
        // the raised leading tone in V and vii°. Give extra weight to resolutions.
        int Score(Harmony tonic)
        {
            bool minor = tonic.Quality == Quality.Minor;
            int score = 0, previous = -1;
            foreach (var chord in chords)
            {
                int degree = (chord.Pitch - tonic.Pitch + Tuning.SemitonesPerOctave) % Tuning.SemitonesPerOctave;
                bool fits = degree switch
                {
                    0 => chord.Quality == tonic.Quality,
                    2 => chord.Quality == (minor ? Quality.Diminished : Quality.Minor),
                    3 or 8 or 10 => minor && chord.Quality == Quality.Major,
                    4 or 9 => !minor && chord.Quality == Quality.Minor,
                    5 => chord.Quality == (minor ? Quality.Minor : Quality.Major),
                    7 => chord.Quality is Quality.Major or Quality.Dominant || minor && chord.Quality == Quality.Minor,
                    11 => chord.Quality == Quality.Diminished,
                    _ => false
                };
                if (chord.Quality == Quality.Open)
                {
                    fits = degree is 0 or 5 or 7 || (minor && degree == 10);
                }

                score += fits ? 2 : -3;
                if (fits && degree == 0)
                {
                    score += previous switch
                    {
                        7 or 11 => 5,
                        5 => 2,
                        _ => 1
                    };
                }

                if (degree == 7 && chord.Quality == Quality.Dominant)
                {
                    score += 3;
                }

                previous = degree;
            }

            if (chords[0].Pitch == tonic.Pitch)
            {
                score += 4;
            }

            if (chords[^1].Pitch == tonic.Pitch)
            {
                score += 3;
            }

            return score;
        }

        var candidates = chords.Where(c => c.Quality is Quality.Major or Quality.Minor)
            .DistinctBy(c => (c.Pitch, c.Quality)).ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var best = candidates.MaxBy(Score);
        return best.Root + (best.Quality == Quality.Minor ? "m" : "");
    }

    private static string ConvertSheet(string source)
    {
        var rows = source.ReplaceLineEndings("\n").Trim('\n').Replace("\t", "    ").Split('\n');
        var output = new List<string>();
        string? title = null, firstLyric = null;
        MatchCollection? chords = null;
        for (int i = 0; i < rows.Length; i++)
        {
            string line = rows[i].Trim();
            var meta = Metadata.Match(line);
            var heading = Heading.Match(line);
            var tokens = Token.Matches(rows[i]);
            bool isChords = tokens.Count > 0 && tokens.All(t => Symbol.IsMatch(t.Value));
            bool isDirective = line.StartsWith('#') || (line.StartsWith('{') && line.EndsWith('}'));
            if (chords != null && (line == "" || meta.Success || heading.Success || isChords || isDirective))
            {
                output.Add(Combine(chords, ""));
                chords = null;
            }

            if (meta.Success)
            {
                string tag = meta.Groups[1].Value.ToLowerInvariant();
                string value = meta.Groups[2].Value;
                if (tag == "title")
                {
                    title = value;
                }
                else
                {
                    output.Add("{" + tag + ": " + value + "}");
                }
            }
            else if (heading.Success)
            {
                output.Add("{comment: " + heading.Groups[1].Value + "}");
            }
            else if (isChords)
            {
                chords = tokens;
            }
            else if (isDirective || line == "")
            {
                output.Add(line);
            }
            else if (i == 0 && rows.Length > 1 && !line.Contains('[') &&
                (string.IsNullOrWhiteSpace(rows[1]) || Heading.IsMatch(rows[1].Trim()) || Metadata.IsMatch(rows[1].Trim()) ||
                 Token.Matches(rows[1]).All(t => Symbol.IsMatch(t.Value))))
            {
                title = line;
            }
            else
            {
                string lyric = chords == null ? rows[i].TrimEnd() : Combine(chords, rows[i]);
                output.Add(lyric);
                chords = null;
                string words = Chart.Words(lyric).Trim();
                if (words.Length > 0)
                {
                    firstLyric ??= words.TrimEnd('*').TrimEnd();
                }
            }
        }

        if (chords != null)
        {
            output.Add(Combine(chords, ""));
        }

        return "{title: " + (title ?? firstLyric ?? "Untitled") + "}\n" + string.Join('\n', output);
    }

    // Keep the original character columns, including multiple chords beyond the last word.
    private static string Combine(MatchCollection chords, string lyric)
    {
        var result = new StringBuilder();
        int start = 0;
        foreach (Match chord in chords)
        {
            int at = Math.Min(chord.Index, lyric.Length);
            if (at > 0 && at < lyric.Length && char.IsLowSurrogate(lyric[at]))
            {
                at--;
            }

            result.Append(lyric, start, at - start).Append('[').Append(chord.Value).Append(']');
            start = at;
        }

        return result.Append(lyric.AsSpan(start)).ToString().TrimEnd();
    }
}
