using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Worship;

// A word and its chord labels form one wrapping unit. Align the lyric
// baselines even when the neighbouring word has no chord above it.
internal sealed class ChordWord : Panel
{
    private readonly TextBlock lyric;
    private readonly List<int> offsets = [];
    private readonly List<double> positions = [];

    public ChordWord(TextBlock lyric)
    {
        this.lyric = lyric;
        Children.Add(lyric);
        VerticalAlignment = VerticalAlignment.Bottom;
    }

    public void AddChord(TextBlock chord, int offset)
    {
        Children.Add(chord);
        offsets.Add(offset);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        lyric.Measure(Size.Infinity);
        positions.Clear();
        double right = 0, height = 0;
        for (int i = 0; i < offsets.Count; i++)
        {
            var chord = Children[i + 1];
            chord.Measure(Size.Infinity);
            // Use the shaped text, just as the visual song editor does.
            double x = Math.Max(right, lyric.TextLayout.HitTestTextPosition(offsets[i]).X);
            positions.Add(x);
            right = x + chord.DesiredSize.Width + 5;
            height = Math.Max(height, chord.DesiredSize.Height);
        }

        double width = Math.Max(lyric.DesiredSize.Width, lyric.TextLayout.WidthIncludingTrailingWhitespace);
        return new(Math.Max(width, right), height + lyric.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = finalSize.Height - lyric.DesiredSize.Height;
        lyric.Arrange(new Rect(0, y, finalSize.Width, lyric.DesiredSize.Height));
        for (int i = 0; i < positions.Count; i++)
        {
            var chord = Children[i + 1];
            chord.Arrange(new Rect(new Point(positions[i], y - chord.DesiredSize.Height), chord.DesiredSize));
        }

        return finalSize;
    }
}
