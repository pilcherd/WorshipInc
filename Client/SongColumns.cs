using Avalonia;
using Avalonia.Controls;

namespace Worship;

/// <summary>Read down a column, then across. Never detach the focused text box during reflow.</summary>
internal sealed class SongColumns : Panel
{
    private const double Gap = 20;
    private const double LineGap = 4;
    private const double SectionGap = 16;
    private readonly List<Rect> cells = [];
    private double viewport;

    public void SetViewport(double height)
    {
        if (Math.Abs(viewport - height) < 1)
        {
            return;
        }

        viewport = height;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Children.Count == 0)
        {
            return default;
        }

        double width = double.IsFinite(available.Width) ? available.Width : 480;
        int across = Math.Max(1, (int)((width + Gap) / (360 + Gap)));
        double columnWidth = Math.Max(0, (width - Gap * (across - 1)) / across);
        foreach (var child in Children)
        {
            child.Measure(new Size(columnWidth, double.PositiveInfinity));
        }

        // Each group starts with its heading. Measure real row heights, including stacked chords.
        var groups = new List<(int Start, int End, double Height)>();
        for (int i = 0; i < Children.Count;)
        {
            int start = i;
            double h = Children[i++].DesiredSize.Height;
            while (i < Children.Count && Children[i] is LyricRow)
            {
                h += LineGap + Children[i++].DesiredSize.Height;
            }

            groups.Add((start, i, h));
        }

        double limit = Math.Max(viewport, 160);
        int ArrangeColumns(double height, bool commit)
        {
            int column = 0, groupNumber = 0;
            double y = 0;
            foreach (var group in groups)
            {
                // Break a section only if it cannot fit even in a fresh column.
                double first = Children[group.Start].DesiredSize.Height;
                if (group.End > group.Start + 1)
                {
                    first += LineGap + Children[group.Start + 1].DesiredSize.Height;
                }

                double need = group.Height <= limit ? group.Height : first;
                bool spare = commit && groups.Count - groupNumber <= across - column - 1;
                groupNumber++;
                if (y > 0 && (spare || y + SectionGap + need > height))
                {
                    column++;
                    y = 0;
                }
                else if (y > 0)
                {
                    y += SectionGap;
                }

                for (int i = group.Start; i < group.End; i++)
                {
                    double h = Children[i].DesiredSize.Height;
                    if (i > group.Start)
                    {
                        if (i > group.Start + 1 && y + LineGap + h > height)
                        {
                            column++;
                            y = 0;
                        }
                        else
                        {
                            y += LineGap;
                        }
                    }

                    if (commit)
                    {
                        cells.Add(new Rect(column * (columnWidth + Gap), y, columnWidth, h));
                    }

                    y += h;
                }
            }

            return column + 1;
        }

        // For a song taller than the available columns, balance the remaining scroll distance.
        double lower = limit, upper = groups.Sum(g => g.Height + SectionGap);
        if (ArrangeColumns(limit, false) <= across)
        {
            upper = limit;
        }
        else
        {
            while (upper - lower > 1)
            {
                double middle = (upper + lower) / 2;
                if (ArrangeColumns(middle, false) > across)
                {
                    lower = middle;
                }
                else
                {
                    upper = middle;
                }
            }
        }

        cells.Clear();
        int used = ArrangeColumns(upper, true);
        if (used < across)
        {
            double expanded = Math.Max(0, (width - Gap * (used - 1)) / used);
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                var index = Math.Round(cell.X / (columnWidth + Gap));
                cells[i] = new Rect(index * (expanded + Gap), cell.Y, expanded, cell.Height);
                Children[i].Measure(new Size(expanded, double.PositiveInfinity));
            }
        }

        return new Size(width, cells.Max(c => c.Bottom));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            Children[i].Arrange(cells[i]);
        }

        return finalSize;
    }
}
