using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Worship;

internal sealed class ProjectionWindow : Window
{
    internal ProjectionSlide Slide { get; } = new();

    private bool fillsMacScreen;

    internal bool IsPresenting => IsVisible && (fillsMacScreen || WindowState == WindowState.FullScreen);

    internal PixelRect? TargetBounds
    {
        get; private set;
    }

    public Screen? Target
    {
        get; private set;
    }

    public void Present(SlideContent content, ProjectionStyle? style = null, IImage? picture = null) =>
        Slide.Present(content, style, picture);

    public ProjectionWindow()
    {
        Title = "Worship Inc • " + UiStrings.Lyrics;
        Background = Brushes.Black;
        SystemDecorations = SystemDecorations.None;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = Slide;
    }

    public void ShowOn(Screen screen)
    {
        Target = screen;
        TargetBounds = screen.Bounds;
        // Start small and invisible inside the target monitor. Starting at full size can
        // leave Avalonia with the primary monitor's DPI even when the OS frame is correct.
        Width = 320;
        Height = 180;
        Position = screen.Bounds.Center;
        var opacity = Opacity;
        Opacity = 0;
        Show();
        // On mixed-DPI desktops the native move queues a DPI resize. Enter full
        // screen after it has settled so that resize cannot override our bounds.
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible)
            {
                return;
            }

            // A normal, borderless window avoids moving the projector into a
            // separate macOS Space when the operator enters or leaves full screen.
            if (OperatingSystem.IsMacOS() && Screens.ScreenFromWindow(this)?.Bounds == screen.Bounds)
            {
                fillsMacScreen = MacProjection.Fill(this);
            }

            if (!fillsMacScreen)
            {
                WindowState = WindowState.FullScreen;
            }

            Opacity = opacity;
        }, DispatcherPriority.Background);
    }
}
