using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Worship;

/// <summary>Read complete sections down each column, then across, at one common scale.</summary>
internal sealed class FittedChart(double preferredFont) : Panel
{
    private const double Gutter = 8, SectionGap = 16;
    private readonly List<Rect> cells = [];
    private readonly ColumnLines lines = new();

    public Control Dividers => lines;

    private readonly ScaleTransform zoom = new();
    private static readonly Pen Rule = new(Brush.Parse("#DCE7EE"), 1);

    private record Column(int Start, int End, double Width, double Natural);

    private record Measurement(double Width, double[] Heights);

    private sealed class ColumnLines : Control
    {
        public readonly List<double> Positions = [];

        public override void Render(DrawingContext context)
        {
            foreach (double x in Positions)
            {
                context.DrawLine(Rule, new(x, 2), new(x, Bounds.Height - 2));
            }
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        cells.Clear();
        var dividers = lines.Positions;
        dividers.Clear();
        if (Children.Count == 0 || !double.IsFinite(available.Width) || !double.IsFinite(available.Height)
            || available.Width <= 2 || available.Height <= 2)
        {
            return default;
        }

        double width = available.Width - 2, height = available.Height - 2;
        int n = Children.Count, maxColumns = Math.Min(n, 6);
        // When several layouts fit at full size, leave space for longer lyric lines.
        int preferred = Math.Clamp((int)Math.Round(width / (preferredFont * 30)), 1, maxColumns);
        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
        }

        var natural = Children.Select(c => c.DesiredSize).ToArray();
        double longest = natural.Max(s => s.Width);
        double minimum = Math.Min(preferredFont * 17, longest);
        // Cache measured heights at a few reading widths. The search below never
        // reflows controls, and can use each column's exact unwrapped width too.
        var samples = new List<Measurement>();
        foreach (int em in new[] { 17, 19, 21, 23, 25, 27, 30, 34, 39, 45, 52, 60 })
        {
            double w = Math.Ceiling(em * preferredFont);
            if (w >= longest)
            {
                break;
            }

            var heights = new double[n + 1];
            for (int i = 0; i < n; i++)
            {
                if (natural[i].Width > w)
                {
                    Children[i].Measure(new Size(w, double.PositiveInfinity));
                }

                double h = natural[i].Width > w ? Children[i].DesiredSize.Height : natural[i].Height;
                heights[i + 1] = heights[i] + h + SectionGap;
            }

            samples.Add(new(w, heights));
        }

        // For each prefix of the chart, keep the narrowest way of fitting it
        // into k columns. This allows short verses to give space to long choruses.
        Column[]? Plan(double maxHeight, double maxWidth, int? required = null, bool unwrapped = false)
        {
            int count = required ?? maxColumns;
            var cost = new double[count + 1, n + 1];
            var previous = new Column?[count + 1, n + 1];
            for (int k = 0; k <= count; k++)
            {
                for (int i = 0; i <= n; i++)
                {
                    cost[k, i] = double.PositiveInfinity;
                }
            }

            cost[0, 0] = 0;
            for (int start = 0; start < n; start++)
            {
                double h = 0, wide = minimum;
                for (int end = start + 1; end <= n; end++)
                {
                    h += natural[end - 1].Height + (end == start + 1 ? 0 : SectionGap);
                    if (h > maxHeight)
                    {
                        break;
                    }

                    wide = Math.Max(wide, Math.Ceiling(natural[end - 1].Width) + 1);
                    double w = wide;
                    foreach (var sample in samples)
                    {
                        if (unwrapped || sample.Width >= wide)
                        {
                            break;
                        }

                        if (sample.Heights[end] - sample.Heights[start] - SectionGap <= maxHeight)
                        {
                            w = sample.Width;
                            break;
                        }
                    }

                    for (int k = 1; k <= Math.Min(count, start + 1); k++)
                    {
                        double total = cost[k - 1, start] + w + (k > 1 ? Gutter : 0);
                        if (total > maxWidth || total > cost[k, end])
                        {
                            continue;
                        }

                        cost[k, end] = total;
                        previous[k, end] = new(start, end, w, wide);
                    }
                }
            }

            int columns = required ?? Enumerable.Range(1, count).Where(k => previous[k, n] != null)
                .OrderBy(k => Math.Abs(k - preferred)).FirstOrDefault();
            if (columns == 0 || previous[columns, n] == null)
            {
                return null;
            }

            var plan = new Column[columns];
            int last = n;
            for (int k = columns; k > 0; k--)
            {
                var column = previous[k, last]!;
                plan[k - 1] = column;
                last = column.Start;
            }

            return plan;
        }

        // First maximise type size, then balance the columns at that size.
        double scale = 1;
        var best = Plan(height, width);
        if (best == null)
        {
            double low = 0, high = 1;
            for (int pass = 0; pass < 10; pass++)
            {
                double trial = (low + high) / 2;
                var candidate = Plan(height / trial, width / trial);
                if (candidate == null)
                {
                    high = trial;
                }
                else
                {
                    low = trial;
                    best = candidate;
                }
            }

            scale = low;
        }

        if (best == null) // Extremely long charts can need a scale below the search resolution.
        {
            best = [new(0, n, width, width)];
            scale = 1;
        }

        // More wrap points can make an extra narrow column seem attractive.
        // Keep whole lyric lines if dropping a column costs at most 5% in size.
        if (best.Length > preferred)
        {
            double limit = scale * .95;
            var intact = Plan(height / limit, width / limit, unwrapped: true);
            if (intact != null && intact.Length < best.Length)
            {
                double widest = intact.Sum(c => c.Width) + (intact.Length - 1) * Gutter;
                double highest = intact.Max(c => natural[c.Start..c.End].Sum(s => s.Height + SectionGap) - SectionGap);
                scale = Math.Min(scale, Math.Min(width / widest, height / highest));
                best = intact;
            }
        }

        if (best.Length > 1)
        {
            double low = natural.Max(s => s.Height), high = height / scale;
            for (int pass = 0; pass < 10 && high - low > 0.5; pass++)
            {
                double trial = (low + high) / 2;
                var candidate = Plan(trial, width / scale, best.Length);
                if (candidate == null)
                {
                    low = trial;
                }
                else
                {
                    high = trial;
                    best = candidate;
                }
            }

            // Prefer keeping long lines together when a slightly less even
            // column break avoids wrapping, without reducing the font size.
            best = Plan(Math.Min(high * 1.1, height / scale), width / scale, best.Length, unwrapped: true) ?? best;
        }

        double spare = Math.Max(0, width / scale - (best.Length - 1) * Gutter - best.Sum(c => c.Width));
        double need = best.Sum(c => c.Natural - c.Width);
        // Once every line fits, give more breathing room to the denser columns.
        var density = best.Select(c => natural[c.Start..c.End].Sum(s => s.Height * s.Width)).ToArray();
        double totalDensity = Math.Max(1, density.Sum());
        double x = 0, tallest = 0;
        for (int index = 0; index < best.Length; index++)
        {
            var column = best[index];
            double extra = spare >= need ? column.Natural - column.Width + (spare - need) * density[index] / totalDensity
                : spare * (column.Natural - column.Width) / need;
            double w = Math.Floor(column.Width + extra);
            double y = 0;
            if (x > 0)
            {
                dividers.Add(x - Gutter / 2);
            }

            for (int i = column.Start; i < column.End; i++)
            {
                var child = Children[i];
                child.Measure(new Size(w, double.PositiveInfinity));
                child.RenderTransformOrigin = RelativePoint.TopLeft;
                child.RenderTransform = zoom;
                cells.Add(new Rect(x, y, w, child.DesiredSize.Height));
                y += child.DesiredSize.Height + SectionGap;
            }

            tallest = Math.Max(tallest, y - SectionGap);
            x += w + Gutter;
        }

        // A chord group can wrap differently at the final pixel-rounded width.
        zoom.ScaleX = zoom.ScaleY = Math.Min(scale, height / tallest);
        for (int i = 0; i < dividers.Count; i++)
        {
            dividers[i] *= zoom.ScaleX;
        }

        lines.InvalidateVisual();
        return available;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            var r = cells[i];
            Children[i].Arrange(new Rect(r.X * zoom.ScaleX, r.Y * zoom.ScaleY, r.Width, r.Height));
        }

        return finalSize;
    }
}
