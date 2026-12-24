using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Worship;

// Keep the editor at its normal height so moving the keyboard doesn't move
// lyrics between columns or replace the text box currently being edited.
internal sealed class TabletViewport : Grid
{
    private const double Gap = 12;
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        BringIntoViewOnFocusChange = false
    };

    private readonly Control page;
    private Rect keyboard;
    private bool pending;
    private double offsetChange;

    internal TabletViewport(Control page)
    {
        this.page = page;
        scroll.Content = page;
        Children.Add(scroll);
        SizeChanged += (_, _) => UpdateSpace();
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is TextBox)
            {
                RevealAfterLayout();
            }
        }, RoutingStrategies.Bubble, true);
        // Includes caret movement in long, multiline ChordPro and paste fields.
        AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            if (e.TargetObject is TextPresenter)
            {
                RevealAfterLayout();
            }
        }, RoutingStrategies.Bubble, true);
    }

    // UIKit supplies the keyboard rectangle in operator view coordinates.
    internal void SetKeyboard(Rect frame)
    {
        keyboard = frame;
        UpdateSpace();
    }

    private void UpdateSpace()
    {
        if (TopLevel.GetTopLevel(this) is not { } root || this.TranslatePoint(default, root) is not { } origin)
        {
            return;
        }

        var covered = new Rect(origin, Bounds.Size).Intersect(keyboard);
        if (covered.Width <= 0 || covered.Height <= 0)
        {
            offsetChange = 0;
            scroll.Offset = default;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            page.Height = double.NaN;
            page.Margin = default;
            return;
        }

        // A floating keyboard may leave more space below it than above it.
        double top = covered.Top - origin.Y, bottom = covered.Bottom - origin.Y;
        double before = bottom < Bounds.Height - 1 ? bottom + Gap : 0;
        offsetChange += before - page.Margin.Top;
        page.Height = Bounds.Height;
        page.Margin = new Thickness(0, before, 0, Bounds.Height - top + Gap);
        scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        RevealAfterLayout();
    }

    private static Rect? EditingBounds(TopLevel root)
    {
        if (root.FocusManager?.GetFocusedElement() is not TextBox { IsEffectivelyVisible: true } box)
        {
            return null;
        }

        if (box.AcceptsReturn && box.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is { } target)
        {
            var cursor = target.TextLayout.HitTestTextPosition(target.CaretIndex);
            if (target.TranslatePoint(cursor.Position, root) is { } point)
            {
                return new Rect(point, cursor.Size);
            }
        }

        return box.TranslatePoint(default, root) is { } field ? new Rect(field, box.Bounds.Size) : null;
    }

    private void RevealAfterLayout()
    {
        if (pending || scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
        {
            return;
        }

        pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            pending = false;
            var root = TopLevel.GetTopLevel(this);
            if (root == null || scroll.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            {
                return;
            }

            double delta = offsetChange;
            offsetChange = 0;
            if (EditingBounds(root) is { } rect && this.TranslatePoint(default, root) is { } origin)
            {
                double y = rect.Y - delta;
                double min = origin.Y + Gap, max = origin.Y + Bounds.Height - Gap - rect.Height;
                double desired = Math.Clamp(y, min, Math.Max(min, max));
                if (rect.Right >= keyboard.Left && rect.Left <= keyboard.Right &&
                    desired + rect.Height + Gap > keyboard.Top && desired - Gap < keyboard.Bottom)
                {
                    double above = keyboard.Top - Gap - rect.Height, below = keyboard.Bottom + Gap;
                    desired = below <= max && (above < min || below - desired < desired - above) ? below : above;
                }

                delta += y - desired;
            }

            if (Math.Abs(delta) > 0.5)
            {
                scroll.Offset = new Vector(0, scroll.Offset.Y + delta);
            }
        }, DispatcherPriority.Loaded);
    }
}
