using System.Text.RegularExpressions;

namespace Worship;

public record SongMatch(Song Song, string? Excerpt = null);

public static class SongSearch
{
    private static readonly Regex Spaces = new(@"\s+");

    internal static string Normalize(string text) => Spaces.Replace(text.Trim().Replace('’', '\''), " ");

    public static List<SongMatch> Find(IEnumerable<Song> songs, string? query)
    {
        string term = Normalize(query ?? "");
        var titles = new List<SongMatch>();
        var lyrics = new List<SongMatch>();
        var authors = new List<SongMatch>();
        const StringComparison compare = StringComparison.OrdinalIgnoreCase;
        foreach (var song in songs.OrderBy(s => s.Chart.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var chart = song.Chart;
            if (term.Length == 0 || Normalize(chart.Title).Contains(term, compare))
            {
                titles.Add(new(song));
                continue;
            }

            var words = song.SearchLyrics;
            int hit = words.IndexOf(term, compare);
            if (hit >= 0)
            {
                int start = Math.Max(0, hit - 16);
                int end = Math.Min(words.Length, hit + term.Length + 48);
                var excerpt = (start == 0 ? "" : "…") + words[start..end] + (end == words.Length ? "" : "…");
                lyrics.Add(new(song, excerpt));
            }
            else if (Normalize(chart.Author).Contains(term, compare) || Normalize(chart.Artist).Contains(term, compare))
            {
                authors.Add(new(song));
            }
        }

        titles.AddRange(lyrics);
        titles.AddRange(authors);
        return titles;
    }
}
