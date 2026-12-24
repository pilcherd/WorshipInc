using System.Globalization;
using System.Text;

namespace Worship;

/// <summary>Offsets point into the lyric text, never into its ChordPro markup.</summary>
public sealed class ChordLine
{
    public sealed class Mark(string name, int offset)
    {
        public string Name { get; set; } = name;

        public int Offset { get; set; } = offset;
    }

    public string Lyrics
    {
        get; private set;
    }

    public List<Mark> Marks { get; } = [];

    public int[] Stops
    {
        get; private set;
    }

    public ChordLine(string source)
    {
        int tags = 0;
        foreach (System.Text.RegularExpressions.Match match in Chart.Chord.Matches(source))
        {
            Marks.Add(new(match.Groups[1].Value, match.Index - tags));
            tags += match.Length;
        }

        Lyrics = Chart.Chord.Replace(source, "");
        Stops = [.. StringInfo.ParseCombiningCharacters(Lyrics), Lyrics.Length];
    }

    public void Edit(string next)
    {
        if (Lyrics == next)
        {
            return;
        }

        int start = 0;
        while (start < Math.Min(Lyrics.Length, next.Length) && Lyrics[start] == next[start])
        {
            start++;
        }

        int end = Lyrics.Length, delta = next.Length - Lyrics.Length;
        while (end > start && end + delta > start && Lyrics[end - 1] == next[end + delta - 1])
        {
            end--;
        }

        int[] stops = [.. StringInfo.ParseCombiningCharacters(next), next.Length];
        foreach (var mark in Marks)
        {
            int pos = mark.Offset;
            // A chord already at the end of a line belongs to the next word as it is typed.
            if (pos >= end && (end > start || end < Lyrics.Length))
            {
                pos += delta;
            }
            else if (pos > start && pos < end)
            {
                pos = Math.Min(pos, end + delta);
            }

            int i = Array.BinarySearch(stops, pos);
            mark.Offset = i >= 0 ? pos : stops[Math.Clamp(~i - 1, 0, stops.Length - 1)];
        }

        Lyrics = next;
        Stops = stops;
    }

    public string Serialize(int from = 0, int? until = null)
    {
        int limit = until ?? Lyrics.Length;
        var text = new StringBuilder();
        int cursor = from;
        foreach (var mark in Marks.OrderBy(m => m.Offset))
        {
            if (mark.Offset < from || mark.Offset >= until)
            {
                continue;
            }

            text.Append(Lyrics, cursor, mark.Offset - cursor);
            text.Append('[').Append(mark.Name).Append(']');
            cursor = mark.Offset;
        }

        return text.Append(Lyrics, cursor, limit - cursor).ToString();
    }
}
