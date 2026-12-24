using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private sealed class TestDisplay : ITabletDisplay
    {
        public event Action? Changed;

        public OutputScreen? Screen
        {
            get; private set;
        }

        public ProjectionSlide? Slide
        {
            get; private set;
        }

        public bool Visible => Slide != null;

        public string? Lyrics => (Slide?.Children[0] as TextBlock)?.Text;

        public bool Blank => Visible && string.IsNullOrEmpty(Lyrics) &&
            Slide!.Children.OfType<Image>().All(image => image.Source == null) &&
            Slide.Background is Avalonia.Media.ISolidColorBrush brush && brush.Color == Avalonia.Media.Colors.Black;

        public void Connect(bool attached)
        {
            Screen = attached ? new("iPad external display", "External display", 16d / 9) : null;
            if (!attached)
            {
                SetOutput(false);
            }

            Changed?.Invoke();
        }

        public void SetOutput(bool enabled)
        {
            if (enabled)
            {
                Slide ??= new ProjectionSlide();
            }
            else
            {
                Slide = null;
            }
        }
    }

    // Host the real single-view entry point with a headless surface. This exercises
    // tablet layout and commands without relying on the desktop window lifetime.
    private static void CheckTablet(string profile, bool network)
    {
        var display = new TestDisplay();
        bool idleDisabled = false;
        var awake = new TabletAwake(value => idleDisabled = value);
        var root = App.MobileView(profile, display, awake);
        var window = new Window { Width = 744, Height = 1080, Content = root };
        window.Show();
        void WaitFor(Func<bool> condition, string label)
        {
            var end = DateTime.UtcNow.AddSeconds(6);
            while (!condition() && DateTime.UtcNow < end)
            {
                using var delay = new CancellationTokenSource(20);
                Dispatcher.UIThread.MainLoop(delay.Token);
            }

            Check(condition(), label);
        }

        WaitFor(() => root.GetVisualDescendants().OfType<Stage>().Any(), "iPad single view loads the library");
        using var stage = root.GetVisualDescendants().OfType<Stage>().Single();
        Button? ButtonNamed(string name) => stage.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
            b.IsEffectivelyVisible && b.IsEffectivelyEnabled && AutomationProperties.GetName(b) == name);
        void Click(string name)
        {
            Dispatcher.UIThread.RunJobs();
            var button = ButtonNamed(name) ?? throw new Exception($"Missing tablet command {name}");
            var top = button.TranslatePoint(default, window)!.Value;
            var bottom = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
            if (top.X < 0 || top.Y < 0 || bottom.X > window.ClientSize.Width || bottom.Y > window.ClientSize.Height ||
                top.X >= bottom.X || top.Y >= bottom.Y)
            {
                throw new Exception($"Tablet command {name} is outside the viewport at {top} to {bottom}.");
            }

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        void Capture(string file)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            using var frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(AppContext.BaseDirectory, file + ".png"));
        }

        CheckChartFit(window, "iPad mini portrait chart fits");
        Check(ButtonNamed("Control projector") != null && !display.Visible, "tablet starts with projection off");
        Capture("ipad-portrait");
        void Swipe(double dx, double dy)
        {
            var page = stage.GetVisualDescendants().OfType<FittedChart>().Single();
            var start = page.TranslatePoint(new Point(page.Bounds.Width / 2, 60), window)!.Value;
            var end = start + new Point(dx, dy);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        Swipe(-140, 10);
        Check(new Library(profile).Last.Index == 1, "swipe left advances one song in whole song mode");
        Swipe(15, 160);
        Swipe(-25, 0);
        Check(new Library(profile).Last.Index == 1, "vertical and short drags keep the current song");
        Swipe(140, -5);
        Check(new Library(profile).Last.Index == 0, "swipe right returns to the previous song");
        Check(ButtonNamed("Enable verse selection") == null, "tablet verse selection requires projector control");
        Click("Settings");
        var toggle = AwakeSwitch(stage);
        Check(toggle.IsChecked == false && !idleDisabled, "iPad keeps normal Auto-Lock by default");
        toggle.IsChecked = true;
        Check(!idleDisabled && new Library(profile).KeepScreenAwake, "iPad saves the switch without overriding Auto-Lock while inactive");
        awake.SetActive(true);
        Check(idleDisabled, "active iPad operator scene disables the idle timer");
        awake.SetActive(false);
        Check(!idleDisabled, "inactive iPad operator scene restores Auto-Lock");
        awake.SetActive(true);
        Check(idleDisabled, "iPad restores keep awake on return");
        toggle.IsChecked = false;
        Check(!idleDisabled, "iPad releases the idle timer when switched off");
        toggle.IsChecked = true;
        Click("Publishing");
        var deviceName = stage.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "Device name");
        Check(deviceName.Text!.StartsWith("iPad ") && new ApprovedDevices(profile).TabletName() == deviceName.Text,
            "tablet generates a persistent friendly name for sharing");
        deviceName.Text = "David’s iPad";
        Click("Save name");
        Check(new ApprovedDevices(profile).TabletName() == "David’s iPad", "tablet saves a custom name for Bonjour");
        Click("Close");
        Click("Edit");
        Capture("ipad-editor");
        Click("Sequence");
        Click("Append Chorus");
        Click("Append Verse 1");
        Click("Apply sequence");
        Click("Save to library");
        Check(new Library(profile).Last.Part == 1, "tablet saves a custom sequence");
        ComboBox ScreenChoice() => stage.GetVisualDescendants().OfType<ComboBox>()
            .Single(b => AutomationProperties.GetName(b) == "Projection screen");
        void Monitor(int index)
        {
            Click("Settings");
            Click("External display");
            Click("Output & CCLI");
            ScreenChoice().SelectedIndex = index;
            Click("Save settings");
        }

        Click("Control projector");
        Check(ScreenChoice().SelectedIndex == 0, "projector shortcut opens tablet output settings");
        display.Connect(true);
        Capture("ipad-output");
        Check(ScreenChoice().ItemCount == 3 && !display.Visible, "connection updates the selector and respects None");
        Click("Cancel");
        Monitor(1);
        Check(!display.Visible, "iPad waits for control before using the screen");
        Click("Control projector");
        Click("Enable verse selection");
        Check(display.Blank, "verse mode waits for a selection");
        Swipe(150, 5);
        Check(display.Blank && new Library(profile).Last.Index == 0, "a swipe before the first song cannot select or project a verse");
        Click("1. Chorus");
        var selected = new Library(profile).Last;
        Check(display.Lyrics == selected.Section!.Lyrics, "tablet projects the explicitly selected chorus");
        Click("Project whole song");
        Check(display.Lyrics == new DisplaySettings().Slide(selected, null, null, true).Lyrics, "tablet projects the whole song");
        Click("Enable verse selection");
        display.Connect(false);
        Check(!display.Visible, "unplugging the iPad display releases its output");
        display.Connect(true);
        Check(display.Lyrics == selected.Section.Lyrics, "reconnecting restores the active selection");
        Click("Release projector");
        Check(!display.Visible, "releasing projection closes the external view");
        Click("Control projector");
        Check(display.Lyrics == new DisplaySettings().Slide(selected, null, null, true).Lyrics,
            "retaking control immediately restores the whole song");
        Click("Release projector");
        Monitor(0);
        Check(!display.Visible, "None closes tablet output");
        Monitor(2);
        Check(!display.Visible && DisplaySettings.Load(profile).Monitor == display.Screen!.Id,
            "explicit tablet screen persists without taking the screen");
        Click("Settings");
        Click("Song sheet");
        Click("Close");
        Click("Add song");
        Capture("ipad-library");
        Click("Close");
        window.Width = 1024;
        window.Height = 724;
        CheckChartFit(window, "single view refits after rotation to landscape");
        var viewport = root.GetVisualDescendants().OfType<TabletViewport>().Single();
        var keyboard = new Rect(0, 350, 1024, 374);
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        bool Visible(TextBox box)
        {
            var y = box.TranslatePoint(default, window)!.Value.Y;
            return y >= 0 && y + box.Bounds.Height <= keyboard.Top;
        }

        Click("Join");
        Click("Enter address");
        var address = stage.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible);
        address.Focus();
        Layout();
        Check(!Visible(address), "landscape keyboard would cover the publisher address");
        viewport.SetKeyboard(keyboard);
        Layout();
        Check(Visible(address) && address.IsFocused, "iPad scrolls the focused network address above the keyboard");
        var position = stage.TranslatePoint(default, window)!.Value.Y;
        window.MouseWheel(new Point(80, 200), new Vector(0, -2));
        Layout();
        Check(stage.TranslatePoint(default, window)!.Value.Y < position, "operator can scroll the whole tablet view with keyboard open");
        viewport.SetKeyboard(new Rect(0, 210, 1024, 514));
        Layout();
        Check(address.TranslatePoint(new Point(0, address.Bounds.Height), window)!.Value.Y <= 210,
            "keyboard height changes keep the address visible");
        viewport.SetKeyboard(default);
        Layout();
        Check(stage.TranslatePoint(default, window)!.Value.Y == 0, "hiding the keyboard restores the operator view");
        Click("Close");
        Click("Edit");
        Layout();
        var lyrics = stage.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible &&
            AutomationProperties.GetName(t) == "Lyrics").ToArray();
        var low = lyrics.Where(t => t.TranslatePoint(default, window)!.Value.Y < 600)
            .MaxBy(t => t.TranslatePoint(default, window)!.Value.Y)!;
        low.Focus();
        Layout();
        viewport.SetKeyboard(keyboard);
        Layout();
        Check(Visible(low) && low.IsFocused, "iPad keeps the selected lyric visible while editing");
        var high = lyrics.MinBy(t => t.TranslatePoint(default, window)!.Value.Y)!;
        high.Focus();
        Layout();
        Check(Visible(high) && high.IsFocused, "switching fields with the keyboard open scrolls back up");
        var floating = new Rect(high.TranslatePoint(default, window)!.Value.X, 10, 310, 240);
        viewport.SetKeyboard(floating);
        Layout();
        Check(high.TranslatePoint(default, window)!.Value.Y >= floating.Bottom,
            "editing moves below a floating keyboard near the top of the screen");
        viewport.SetKeyboard(default);
        Layout();
        Click("ChordPro");
        var source = stage.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible &&
            AutomationProperties.GetName(t) == "ChordPro source");
        source.Focus();
        source.CaretIndex = 0;
        viewport.SetKeyboard(keyboard);
        Layout();
        source.CaretIndex = source.Text!.Length;
        Layout();
        var presenter = source.GetVisualDescendants().OfType<TextPresenter>().First();
        var cursor = presenter.TextLayout.HitTestTextPosition(presenter.CaretIndex);
        var caretBottom = presenter.TranslatePoint(cursor.BottomLeft, window)!.Value.Y;
        Check(caretBottom > 0 && caretBottom <= keyboard.Top, "iPad follows the caret through multiline ChordPro");
        viewport.SetKeyboard(default);
        Layout();
        Click("Cancel edit");
        Click("Full screen");
        Swipe(-150, 0);
        Check(new Library(profile).Last.Index == 1, "swipe left in full screen section mode changes song");
        Swipe(150, 0);
        Check(new Library(profile).Last.Index == 0, "swipe right in full screen returns to the first song");
        Click("Exit full screen");
        if (network)
        {
            string? requestedBy = null;
            using var publisher = new Publisher(new Library(profile).Last, IPAddress.Loopback, approve: (request, token) =>
            {
                requestedBy = request.Device;
                return AllowTestJoin(request, token);
            });
            Click("Join");
            Click("Enter address");
            stage.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible).Text = $"127.0.0.1:{publisher.Port}";
            Click("Request to join");
            WaitFor(() => ButtonNamed("Leave") != null, "tablet joins a group");
            Check(requestedBy == "David’s iPad", "join request uses the saved tablet name");
            publisher.Local(new(null, 1, ControlProjector: true));
            publisher.Local(new(null, 1, Cue: ProjectionCue.From(selected)));
            WaitFor(() => display.Lyrics == selected.Section.Lyrics, "another controller drives the iPad external screen");
            publisher.Local(new(null, 1, ControlProjector: false));
            WaitFor(() => display.Blank, "remote release blanks the iPad external screen");
            Click("Control projector");
            WaitFor(() => ButtonNamed("Release projector") != null, "tablet can claim projection without taking the lead");
            Click("Enable verse selection");
            Click("Next section");
            WaitFor(() => publisher.Local(new(null, 0)) is { Leader: "Publisher", Projector.Cue.Part: 0 },
                "tablet advances the custom sequence on a remote display without leading");
            Click("Leave");
            Check(display.Blank, "leaving restores black standby on iPad");
        }

        stage.Dispose();
        Check(!idleDisabled, "disposing the tablet restores the idle timer");
        Check(!display.Visible, "disposing the tablet closes the external view");
        window.Close();
    }
}
