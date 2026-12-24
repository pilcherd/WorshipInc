using Avalonia;
using Avalonia.iOS;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using System.Diagnostics.CodeAnalysis;
using Foundation;
using UIKit;
using Worship;

internal static class Program
{
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(OperatorScene))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(LyricsScene))]
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, IAvaloniaAppDelegate
{
    internal static AppDelegate Current => (AppDelegate)UIApplication.SharedApplication.Delegate;

    internal readonly IPadDisplay Output = new();
    internal readonly TabletAwake Awake = new(disabled => UIApplication.SharedApplication.IdleTimerDisabled = disabled);

    internal Control? MainView
    {
        get; set;
    }

    public override UIWindow? Window
    {
        get; set;
    }

    public event EventHandler<ActivatedEventArgs>? Activated;

    public event EventHandler<ActivatedEventArgs>? Deactivated;

    public override bool FinishedLaunching(UIApplication application, NSDictionary? options)
    {
        var bundle = NSBundle.MainBundle;
        if (bundle.ObjectForInfoDictionary("CFBundleShortVersionString") is NSString version &&
            bundle.ObjectForInfoDictionary("CFBundleVersion") is NSString build)
            App.BundleVersion = $"{version} ({build})";

        // UIKit supplies the two windows in separate scene callbacks. Initialise
        // Avalonia only once, independently of which scene connects first.
        AppBuilder.Configure<App>().UseiOS(this).WithInterFont().SetupWithoutStarting();
        return true;
    }

    internal void Foreground(bool active)
    {
        var args = new ActivatedEventArgs(ActivationKind.Background);
        if (active)
            Activated?.Invoke(this, args);
        else
            Deactivated?.Invoke(this, args);
    }
}
