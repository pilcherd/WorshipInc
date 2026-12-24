using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;
using static Worship.ScreenAwake.ExecutionState;

internal static partial class Program
{
    private static ToggleSwitch AwakeSwitch(Stage stage) => stage.GetVisualDescendants().OfType<ToggleSwitch>()
        .Single(t => AutomationProperties.GetName(t) == "Keep screen awake");

    private static void CheckScreenAwake(string path)
    {
        using var stage = new Stage(path);
        var window = new Window { Content = stage, Width = 1350, Height = 860 };
        window.Show();
        try
        {
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            var power = stage.WindowsAwake!;
            var settings = stage.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Settings");
            settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var toggle = AwakeSwitch(stage);
            const ScreenAwake.ExecutionState on = Continuous | SystemRequired | DisplayRequired;
            bool State(ScreenAwake.ExecutionState expected) => WaitUntil(() => power.Applied == expected, 2);
            Check(toggle.IsChecked == false && State(Continuous), "keep awake defaults to off");
            toggle.IsChecked = true;
            Check(new Library(path).KeepScreenAwake, "keep awake is remembered in the local profile");
            Check(window.IsActive && State(on), "active window requests both Windows display and system overrides");
            power.SessionChanged(true);
            Check(State(Continuous | SystemRequired), "locking releases the Windows display override");
            power.SessionChanged(false);
            Check(State(on), "unlocking restores display override");
            window.WindowState = WindowState.Minimized;
            Check(State(Continuous), "minimizing releases the Windows power request");
            window.WindowState = WindowState.Normal;
            window.Activate();
            // Drain the headless backend's posted activation before simulating Alt+Tab.
            Dispatcher.UIThread.RunJobs();
            Check(State(on), "restoring the active window requests keep awake again");
            // Headless windows don't deactivate each other. Deliver the same
            // activation callbacks that the Win32 backend sends on Alt+Tab.
            void Simulate(string name)
            {
                var backend = window.PlatformImpl!;
                var contract = backend.GetType().GetInterface("Avalonia.Platform.IWindowBaseImpl")!;
                ((Action)contract.GetProperty(name)!.GetValue(backend)!)();
            }

            Simulate("Deactivated");
            Check(!window.IsActive && State(Continuous), "switching focus releases the Windows power request");
            Simulate("Activated");
            Check(State(on), "returning focus restores the Windows power request");
            toggle.IsChecked = false;
            Check(!new Library(path).KeepScreenAwake && State(Continuous), "switching off releases the request immediately");
            toggle.IsChecked = true;
            Check(State(on), "can reactivate the power request");
            window.Close();
            Check(State(Continuous), "closing the window clears the Windows power request");
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }
}
