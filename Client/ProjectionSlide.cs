using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Worship;

// Both the settings preview and live window render this panel. Sizes are relative
// to a 1080-line display so the preview remains accurate across different DPI.
internal sealed class ProjectionSlide : Panel
{
    private const int ReferenceHeight = 1_080;
    private const int MaxLinesForColumnSearch = 1_024;

    private readonly TextBlock text = Label(64), credit = Label(24);
    private readonly Image image = new() { ZIndex = -3 };
    private readonly Border tint = new() { ZIndex = -2, Background = Brushes.Black };
    private readonly List<(TextBlock Label, double X, double Y)> edges = [];
    private ProjectionStyle style = new();
    private SlideContent? shown;

    private static TextBlock Label(int size) => new()
    {
        FontSize = size,
        TextWrapping = TextWrapping.NoWrap,
        RenderTransformOrigin = RelativePoint.TopLeft,
        RenderTransform = new ScaleTransform(),
        Foreground = Brushes.White
    };

    public ProjectionSlide()
    {
        ClipToBounds = true;
        Children.AddRange([text, credit, image, tint]);
    }

    public void Present(SlideContent content, ProjectionStyle? options = null, IImage? picture = null)
    {
        if (content is { Lyrics: "", Credit: "", SongId: null })
        {
            options = null;
            picture = null;
        }

        var next = options ?? new ProjectionStyle();
        if (shown != null && style == next && ReferenceEquals(image.Source, picture))
        {
            if (shown == content)
            {
                return;
            }

            shown = content;
            text.Text = content.Lyrics;
            foreach (var edge in edges)
            {
                edge.Label.Text = content.Lyrics;
            }

            credit.Text = content.Credit;
            credit.IsVisible = style.ShowCredits && content.Credit.Length > 0;
            InvalidateMeasure();
            return;
        }

        shown = content;
        style = next;
        Background = Brush.Parse(style.BackgroundColor);
        image.Source = picture;
        image.Stretch = style.Fit switch
        {
            PictureFit.Stretch => Stretch.Fill,
            PictureFit.Contain => Stretch.Uniform,
            _ => Stretch.UniformToFill
        };
        tint.Opacity = picture == null ? 0 : style.Darken / 100d;
        var family = FontFamily.Default;
        if (!string.IsNullOrWhiteSpace(style.Font))
        {
            try
            {
                family = new FontFamily(style.Font);
            }
            catch (ArgumentException) { }
        }

        var ink = Brush.Parse(style.TextColor);
        var outline = Brush.Parse(style.EdgeColor);
        void Format(TextBlock label, IBrush brush)
        {
            label.Text = content.Lyrics;
            label.FontFamily = family;
            label.FontWeight = style.Bold ? FontWeight.SemiBold : FontWeight.Normal;
            label.TextAlignment = style.Horizontal switch
            {
                0 => TextAlignment.Left,
                2 => TextAlignment.Right,
                _ => TextAlignment.Center
            };
            label.LineSpacing = label.FontSize * style.LineSpacing / 100;
            label.Foreground = brush;
        }

        Format(text, ink);
        credit.FontFamily = family;
        credit.Foreground = ink;
        credit.Text = content.Credit;
        credit.IsVisible = style.ShowCredits && content.Credit.Length > 0;
        foreach (var edge in edges)
        {
            Children.Remove(edge.Label);
        }

        edges.Clear();
        void Edge(double angle, double radius)
        {
            var layer = Label(64);
            layer.ZIndex = -1;
            Format(layer, outline);
            Children.Add(layer);
            edges.Add((layer, radius * Math.Cos(angle), -radius * Math.Sin(angle)));
        }

        if (style.Shadow)
        {
            Edge(style.ShadowDirection * Math.PI / 180, style.ShadowDepth);
        }

        if (style.Outline)
        {
            for (int i = 0; i < 8; i++)
            {
                Edge(i * Math.PI / 4, 1.65);
            }
        }

        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        // DisplaySettings has already selected the verse or line group. Only reflow
        // that slice, keeping the operator's chart and navigation unchanged.
        if (shown is { } song && (song.WholeSong || song.SongId != null) && double.IsFinite(available.Width) &&
            double.IsFinite(available.Height) && available.Width > 0 && available.Height > 0)
        {
            credit.Measure(Size.Infinity);
            var layout = FitLyrics(song.Lyrics, available);
            text.Text = layout;
            foreach (var edge in edges)
            {
                edge.Label.Text = layout;
            }
        }

        foreach (var child in Children)
        {
            child.Measure(child == image || child == tint ? available : Size.Infinity);
        }

        if (!double.IsFinite(available.Width) || !double.IsFinite(available.Height))
        {
            return text.DesiredSize;
        }

        return available;
    }

    private static void Position(TextBlock label, double x, double y, double scale)
    {
        var transform = (ScaleTransform)label.RenderTransform!;
        transform.ScaleX = transform.ScaleY = scale;
        label.Arrange(new Rect(new Point(x, y), label.DesiredSize));
    }

    private (Rect Area, Point Footer, double FooterZoom) Geometry(Size size)
    {
        double unit = size.Height / ReferenceHeight;
        double left = size.Width * style.Left / 100, top = size.Height * style.Top / 100;
        double width = size.Width * (100 - style.Left - style.Right) / 100;
        double height = size.Height * (100 - style.Top - style.Bottom) / 100;
        var line = credit.DesiredSize;
        var footerZoom = Math.Min(style.CreditSize * unit / credit.FontSize, width / Math.Max(1, line.Width));
        var footer = new Point(left, top + height - line.Height * footerZoom);
        if (credit.IsVisible)
        {
            height -= line.Height * footerZoom + size.Height * .025;
        }

        var area = new Rect(left, top, width, Math.Max(0, height));
        return (area, footer, footerZoom);
    }

    private double PaddingSize => Math.Max(style.Shadow ? style.ShadowDepth : 0, style.Outline ? 2 : 0);

    private double Scale(Size natural, Rect area, Size size)
    {
        var pad = PaddingSize;
        var zoom = Math.Min(area.Width / Math.Max(1, natural.Width + 2 * pad), area.Height / Math.Max(1, natural.Height + 2 * pad));
        return style.AutoSize ? zoom : Math.Min(zoom, style.FontSize * size.Height / ReferenceHeight / text.FontSize);
    }

    private (Chart Chart, int Count, ProjectionStyle Style, Size Size, Rect Area)? sizingKey;
    private double songScale;

    private double VerseScale(Chart chart, int count, Size size, Rect area)
    {
        // Measure once per song, display geometry and style, not on every cue.
        var key = (chart, count, style, size, area);
        if (sizingKey == key)
        {
            return songScale;
        }

        double limit = double.PositiveInfinity;
        var probe = CreateProbe();
        var seen = new HashSet<string>();
        foreach (var section in chart.Sections)
        {
            var lines = section.Lyrics.Split('\n');
            int step = count > 0 ? count : lines.Length;
            for (int i = 0; i < lines.Length; i += step)
            {
                string lyrics = string.Join('\n', lines, i, Math.Min(step, lines.Length - i));
                if (string.IsNullOrWhiteSpace(lyrics) || !seen.Add(lyrics))
                {
                    continue;
                }

                probe.Text = FitLyrics(lyrics, size);
                probe.Measure(Size.Infinity);
                limit = Math.Min(limit, Scale(probe.DesiredSize, area, size));
            }
        }

        sizingKey = key;
        return songScale = limit;
    }

    private TextBlock CreateProbe()
    {
        var probe = Label(64);
        probe.FontFamily = text.FontFamily;
        probe.FontWeight = text.FontWeight;
        probe.LineSpacing = text.LineSpacing;
        probe.TextAlignment = text.TextAlignment;
        return probe;
    }

    private string FitLyrics(string lyrics, Size size)
    {
        var lines = lyrics.Split('\n');
        if (lines.Length < 2 || lines.Length > MaxLinesForColumnSearch)
        {
            return lyrics;
        }

        var area = Geometry(size).Area;
        var probe = CreateProbe();
        Size MeasureText(string value)
        {
            probe.Text = value;
            probe.Measure(Size.Infinity);
            return probe.DesiredSize;
        }

        var original = MeasureText(lyrics);
        double best = Scale(original, area, size);
        if (best <= 0 || (original.Width + 2 * PaddingSize) * best >= area.Width - .5 ||
            (!style.AutoSize && best >= style.FontSize * size.Height / ReferenceHeight / text.FontSize))
        {
            return lyrics;
        }

        // Each empty row is a hard section boundary. Never split a lyric phrase.
        const string gap = "   ";
        var widths = new double[lines.Length, 4];
        var limits = new SortedSet<double>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length == 0)
            {
                continue;
            }

            widths[i, 1] = MeasureText(lines[i]).Width;
            for (int n = 2; n <= 3 && i + n <= lines.Length && lines[i + n - 1].Length > 0; n++)
            {
                double width = MeasureText(string.Join(gap, lines, i, n)).Width;
                widths[i, n] = width;
                limits.Add(width);
            }
        }

        // Wider rows reduce the height needed until width becomes the limiting dimension.
        var choices = limits.ToArray();
        int lo = 0, hi = choices.Length - 1;
        string result = lyrics;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            // Minimize row count, then balance widths. A blank line can only
            // occupy its own row, so the optimization never crosses sections.
            var plan = new (int Rows, double Cost, int Take)[lines.Length + 1];
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                for (int n = 1; n <= 3 && i + n <= lines.Length; n++)
                {
                    double width = widths[i, n];
                    if (n > 1 && (width == 0 || width > choices[mid]))
                    {
                        break;
                    }

                    var tail = plan[i + n];
                    int count = tail.Rows + 1;
                    double cost = tail.Cost + width * width;
                    if (n == 1 || count < plan[i].Rows || (count == plan[i].Rows && cost < plan[i].Cost))
                    {
                        plan[i] = (count, cost, n);
                    }
                }
            }

            var rows = new List<string>();
            for (int i = 0; i < lines.Length; i += plan[i].Take)
            {
                rows.Add(string.Join(gap, lines, i, plan[i].Take));
            }

            var candidate = string.Join('\n', rows);
            var natural = MeasureText(candidate);
            var scale = Scale(natural, area, size);
            if (scale > best)
            {
                best = scale;
                result = candidate;
            }

            if (area.Width / (natural.Width + 2 * PaddingSize) > area.Height / (natural.Height + 2 * PaddingSize))
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return result;
    }

    protected override Size ArrangeOverride(Size size)
    {
        image.Arrange(new Rect(size));
        tint.Arrange(new Rect(size));
        var (area, footer, footerZoom) = Geometry(size);
        var natural = text.DesiredSize;
        var pad = PaddingSize;
        var zoom = Scale(natural, area, size);
        if (shown is { SizingChart: { } chart } content)
        {
            zoom = Math.Min(zoom, VerseScale(chart, content.GroupSize, size, area));
        }
        else
        {
            sizingKey = null;
        }

        var x = area.X + pad * zoom + (area.Width - (natural.Width + 2 * pad) * zoom) * style.Horizontal / 2;
        var y = area.Y + pad * zoom + (area.Height - (natural.Height + 2 * pad) * zoom) * style.Vertical / 2;
        Position(text, x, y, zoom);
        foreach (var edge in edges)
        {
            Position(edge.Label, x + edge.X * zoom, y + edge.Y * zoom, zoom);
        }

        Position(credit, footer.X, footer.Y, footerZoom);
        return size;
    }
}
