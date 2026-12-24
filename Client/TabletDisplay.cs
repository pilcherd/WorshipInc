namespace Worship;

internal sealed record OutputScreen(string Id, string Label, double Aspect);

// UIKit owns the external scene. The operator and the projector must never share a view.
internal interface ITabletDisplay
{
    event Action? Changed;

    OutputScreen? Screen
    {
        get;
    }

    ProjectionSlide? Slide
    {
        get;
    }

    bool Visible
    {
        get;
    }

    void SetOutput(bool enabled);
}

internal static class TabletOutput
{
    public static bool Selected(this ITabletDisplay display, string monitor) =>
        monitor != DisplaySettings.NoMonitor && display.Screen is { } screen &&
        (monitor.Length == 0 || screen.Id == monitor);
}
