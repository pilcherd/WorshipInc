using System.Globalization;

namespace Worship;

// One-based section numbers in a ChordPro comment. The chart itself stays in written order.
public static class SongSequence
{
    private const string Prefix = "# WorshipInc-Sequence:";
    public const int Limit = 256;

    public static int[] Read(string source, int count)
    {
        foreach (var raw in source.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var steps = line[Prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (steps.Length is 0 or > Limit)
            {
                break;
            }

            var order = steps.Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n - 1 : -1).ToArray();
            if (order.All(i => i >= 0 && i < count))
            {
                return order;
            }

            break;
        }

        return Enumerable.Range(0, count).ToArray();
    }

    public static string Write(string source, int count, IReadOnlyList<int> order)
    {
        var newline = source.Contains("\r\n") ? "\r\n" : "\n";
        var lines = source.ReplaceLineEndings("\n").Split('\n')
            .Where(s => !s.TrimStart().StartsWith(Prefix, StringComparison.Ordinal)).ToList();
        if (order.Count > 0 && !order.SequenceEqual(Enumerable.Range(0, count)))
        {
            if (order.Count > Limit || order.Any(i => i < 0 || i >= count))
            {
                throw new InvalidDataException(Messages.InvalidSequence);
            }

            lines.Insert(0, Prefix + " " + string.Join(" ", order.Select(i => (i + 1).ToString(CultureInfo.InvariantCulture))));
        }

        return string.Join(newline, lines);
    }
}
