using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Worship;

// A single horizontal viewport keeps a long lyric and its chord positions in sync.
internal sealed class LyricRow : ScrollViewer
{
    private const int Band = 32;
    private readonly Canvas lane = new() { Height = Band, Background = Brushes.Transparent };
    private readonly TextBox lyric = new()
    {
        FontSize = 17,
        MinHeight = 32,
        Height = 34,
        Padding = new(6, 2),
        VerticalContentAlignment = VerticalAlignment.Center,
        BorderBrush = Brush.Parse("#BDC9D6"),
        BorderThickness = new(1),
        CornerRadius = new(3),
        Watermark = UiStrings.TypeLyrics
    };

    private readonly ChordLine line;
    private readonly Action<string, bool> changed;
    private readonly Action<LyricRow?> select;
    private readonly Dictionary<ChordLine.Mark, Border> labels = [];
    private ChordLine.Mark? active;
    private IPointer? pointer;
    private Point press;
    private double grab;
    private int original;
    private bool moved;
    private TextPresenter? presenter;

    public string Chord => active?.Name ?? "";

    public LyricRow(string source, Action<string, bool> changed, Action<LyricRow?> select,
        Action<string, string> split, Action remove)
    {
        line = new(source);
        this.changed = changed;
        this.select = select;
        AutomationProperties.SetName(lyric, UiStrings.Lyrics);
        lyric.Text = line.Lyrics;
        lyric.TextChanging += (_, _) =>
        {
            if (line.Lyrics == (lyric.Text ?? ""))
            {
                return;
            }

            line.Edit(lyric.Text ?? "");
            changed(line.Serialize(), true);
            Dispatcher.UIThread.Post(Position, DispatcherPriority.Loaded);
        };
        lyric.GotFocus += (_, _) => select(null);
        lyric.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                int p = lyric.CaretIndex;
                split(line.Serialize(until: p), line.Serialize(p));
                e.Handled = true;
            }
            else if (e.Key == Key.Back && line.Lyrics == "" && line.Marks.Count == 0)
            {
                remove();
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ScrollViewer.SetHorizontalScrollBarVisibility(lyric, ScrollBarVisibility.Disabled);
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Content = new StackPanel { Children = { lane, lyric } };
        foreach (var mark in line.Marks)
        {
            AddLabel(mark);
        }

        lane.PointerMoved += Drag;
        lane.PointerReleased += Release;
        lane.PointerCaptureLost += (_, _) =>
        {
            if (pointer != null && active != null)
            {
                active.Offset = original;
                pointer = null;
                Position();
            }
        };
        IPointer? adding = null;
        lane.PointerPressed += (_, e) =>
        {
            if (pointer != null || !PrimaryPress(e))
            {
                return;
            }

            adding = e.Pointer;
            press = e.GetPosition(lane);
        };
        lane.PointerReleased += (_, e) =>
        {
            if (e.Pointer != adding)
            {
                return;
            }

            adding = null;
            if (((Vector)(e.GetPosition(lane) - press)).Length > 6)
            {
                return;
            }

            var mark = new ChordLine.Mark("C", Nearest(e.GetPosition(lane).X));
            line.Marks.Add(mark);
            active = mark;
            AddLabel(mark);
            Position();
            changed(line.Serialize(), false);
            select(this);
            e.Handled = true;
        };
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(Position, DispatcherPriority.Loaded);
        lyric.SizeChanged += (_, _) => Position();
    }

    public void FocusText()
    {
        lyric.Focus();
        lyric.BringIntoView();
    }

    private void AddLabel(ChordLine.Mark mark)
    {
        var text = new TextBlock
        {
            Text = mark.Name,
            Foreground = Brush.Parse("#473513"),
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var chip = new Border
        {
            Child = text,
            Height = Band - 3,
            MinWidth = 26,
            Padding = new(5, 1),
            CornerRadius = new(6),
            BorderThickness = new(1),
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
            Focusable = true
        };
        AutomationProperties.SetName(chip, UiStrings.Chord + " " + mark.Name);
        // Renaming a chord can change its measured width on the next layout pass.
        chip.SizeChanged += (_, _) => Position();
        HoverHint.SetTip(chip, UiStrings.DragToMoveClickToEdit);
        chip.PointerPressed += (_, e) =>
        {
            if (pointer != null || !PrimaryPress(e))
            {
                return;
            }

            active = mark;
            original = mark.Offset;
            press = e.GetPosition(lane);
            grab = press.X - X(mark.Offset);
            moved = false;
            pointer = e.Pointer;
            pointer.Capture(lane);
            e.PreventGestureRecognition();
            e.Handled = true;
            Position();
        };
        chip.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Left or Key.Right or Key.Enter or Key.Delete))
            {
                return;
            }

            active = mark;
            if (e.Key == Key.Enter)
            {
                select(this);
            }
            else if (e.Key == Key.Delete)
            {
                RemoveChord();
            }
            else
            {
                Nudge(e.Key == Key.Left ? -1 : 1);
            }

            e.Handled = true;
        };
        labels[mark] = chip;
        lane.Children.Add(chip);
    }

    private bool PrimaryPress(PointerPressedEventArgs e) =>
        e.Pointer.Type == PointerType.Touch || e.GetCurrentPoint(lane).Properties.IsLeftButtonPressed;

    private void Drag(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != pointer || active == null)
        {
            return;
        }

        double x = e.GetPosition(lane).X;
        if (!moved && Math.Abs(x - press.X) < 3)
        {
            return;
        }

        moved = true;
        active.Offset = Nearest(x - grab);
        Position();
        e.Handled = true;
    }

    private void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != pointer || active == null)
        {
            return;
        }

        Drag(sender, e);
        pointer = null;
        e.Pointer.Capture(null);
        if (moved)
        {
            if (active.Offset != original)
            {
                changed(line.Serialize(), false);
            }

            select(null);
            Deselect();
        }
        else
        {
            select(this);
        }

        e.Handled = true;
    }

    public void Deselect()
    {
        active = null;
        Position();
    }

    public void Rename(string value)
    {
        if (active == null || value == active.Name)
        {
            return;
        }

        active.Name = value;
        var chip = labels[active];
        ((TextBlock)chip.Child!).Text = value;
        AutomationProperties.SetName(chip, UiStrings.Chord + " " + value);
        Position();
        changed(line.Serialize(), true);
    }

    public void Nudge(int delta)
    {
        if (active == null)
        {
            return;
        }

        int i = Array.IndexOf(line.Stops, active.Offset) + delta;
        if (i < 0 || i >= line.Stops.Length)
        {
            return;
        }

        active.Offset = line.Stops[i];
        Position();
        changed(line.Serialize(), false);
    }

    public void RemoveChord()
    {
        if (active == null)
        {
            return;
        }

        line.Marks.Remove(active);
        lane.Children.Remove(labels[active]);
        labels.Remove(active);
        changed(line.Serialize(), false);
        Deselect();
        select(null);
    }

    // Use the actual shaped glyph positions so proportional text, spaces and emoji work.
    private double X(int offset)
    {
        presenter ??= lyric.FindDescendantOfType<TextPresenter>();
        if (presenter == null)
        {
            return 7;
        }

        var pos = presenter.TextLayout.HitTestTextPosition(offset);
        return (presenter.TranslatePoint(new Point(pos.X, 0), lane)?.X ?? 7);
    }

    private int Nearest(double x) => line.Stops.MinBy(p => Math.Abs(X(p) - x));

    private void Position()
    {
        if (!this.IsAttachedToVisualTree())
        {
            return;
        }

        // Without lyrics there are no syllable positions to align to. Keep these
        // chords in source order on a single scrollable row, even at offset zero.
        bool instrumental = string.IsNullOrWhiteSpace(line.Lyrics);
        List<double> ends = [];
        double right = 0;
        foreach (var mark in line.Marks.OrderBy(m => m.Offset))
        {
            var chip = labels[mark];
            bool selected = active == mark;
            chip.Background = Brush.Parse(selected ? "#FFCF64" : "#FFF1C9");
            chip.BorderBrush = Brush.Parse(selected ? "#AC7105" : "#F3D892");
            chip.Measure(Size.Infinity);
            double left = Math.Max(0, X(mark.Offset) - 6);
            if (instrumental && right > 0)
            {
                left = Math.Max(left, right + 8);
            }

            int band = ends.FindIndex(end => end + 2 <= left);
            if (band < 0)
            {
                band = ends.Count;
                ends.Add(0);
            }

            ends[band] = left + chip.DesiredSize.Width;
            right = Math.Max(right, ends[band]);
            Canvas.SetLeft(chip, left);
            Canvas.SetBottom(chip, band * Band + 1);
        }

        lane.Height = Math.Max(1, ends.Count) * Band;
        lane.MinWidth = Math.Ceiling(right) + 4;
    }
}
