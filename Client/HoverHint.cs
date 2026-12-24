using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Worship;

// Draw hints inside the stage. A native popup can capture the first click
// even when the controls inside that popup have hit testing disabled.
internal sealed class HoverHint : Canvas
{
    private static readonly AttachedProperty<string?> Tip =
        AvaloniaProperty.RegisterAttached<HoverHint, Control, string?>("Tip");

    public static void SetTip(Control control, string? text) => control.SetValue(Tip, text);

    private readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly TextBlock text = new() { Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly Border bubble = new()
    {
        Background = Brush.Parse("#F0192C41"),
        CornerRadius = new(6),
        Padding = new(10, 6),
        IsVisible = false,
        IsHitTestVisible = false
    };

    private Control? target;

    public HoverHint(Control stage)
    {
        IsHitTestVisible = false;
        bubble.Child = text;
        Children.Add(bubble);
        delay.Tick += (_, _) => Show();
        stage.AddHandler(PointerMovedEvent, Move, RoutingStrategies.Tunnel, true);
        stage.AddHandler(PointerPressedEvent, (_, _) => Hide(), RoutingStrategies.Tunnel, true);
        stage.AddHandler(PointerWheelChangedEvent, (_, _) => Hide(), RoutingStrategies.Tunnel, true);
        stage.PointerExited += (_, _) => Hide();
        stage.DetachedFromVisualTree += (_, _) => Hide();
    }

    private void Move(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Hide();
            return;
        }

        var next = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>()
            .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.GetValue(Tip)));
        if (next == target)
        {
            return;
        }

        Hide();
        if (next == null)
        {
            return;
        }

        target = next;
        target.DetachedFromVisualTree += TargetRemoved;
        delay.Start();
    }

    private void TargetRemoved(object? sender, VisualTreeAttachmentEventArgs e) => Hide();

    private void Hide()
    {
        delay.Stop();
        if (target != null)
        {
            target.DetachedFromVisualTree -= TargetRemoved;
        }

        target = null;
        bubble.IsVisible = false;
    }

    private void Show()
    {
        delay.Stop();
        if (target?.TranslatePoint(default, this) is not { } origin || !target.IsPointerOver ||
            target.GetValue(Tip) is not { } tip || Bounds.Width < 40)
        {
            return;
        }

        text.Text = tip;
        bubble.MaxWidth = Math.Min(340, Bounds.Width - 16);
        bubble.IsVisible = true;
        bubble.Measure(Bounds.Size);
        var size = bubble.DesiredSize;
        double above = origin.Y - size.Height - 6;
        SetTop(bubble, above >= 4 ? above : origin.Y + target.Bounds.Height + 6);
        SetLeft(bubble, Math.Clamp(origin.X + (target.Bounds.Width - size.Width) / 2, 4, Math.Max(4, Bounds.Width - size.Width - 4)));
    }
}
