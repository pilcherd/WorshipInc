using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.Reflection;

namespace Worship;

public partial class App : Application
{
    internal static string? BundleVersion
    {
        get; set;
    }

    internal static string BuildVersion => BundleVersion ?? FormatVersion(
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(App).Assembly.GetName().Version!.ToString(3));

    internal static string FormatVersion(string version)
    {
        // The desktop SDK appends the source revision to the package version.
        int separator = version.LastIndexOfAny(['+', '.']);
        if (separator >= 0 && version.Contains('+') && version.Length - separator == 41 &&
            version.AsSpan(separator + 1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
        {
            return version[..separator] + " (" + version.Substring(separator + 1, 7) + ")";
        }

        return version;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    internal static (Size Client, PixelPoint Position) StartupBounds(PixelRect work, double scale, Size frame)
    {
        // WorkingArea is in screen pixels. Avalonia's client size and frame are in logical units.
        const int gap = 16;
        var width = Math.Clamp(Math.Floor(work.Width / scale - frame.Width - 2 * gap), 1, 1320);
        var height = Math.Clamp(Math.Floor(work.Height / scale - frame.Height - 2 * gap), 1, 860);
        var left = work.X + (int)Math.Floor((work.Width - (width + frame.Width) * scale) / 2);
        var top = work.Y + (int)Math.Floor((work.Height - (height + frame.Height) * scale) / 2);
        return (new Size(width, height), new PixelPoint(left, top));
    }

    private static void FitDesktop(Window window)
    {
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen == null)
        {
            return;
        }

        var work = screen.WorkingArea;
        if (work.Width <= 0 || work.Height <= 0)
        {
            work = screen.Bounds;
        }

        // Some platforms don't report the title bar and resize borders until first show.
        var frame = window.FrameSize ?? window.ClientSize;
        var trim = new Size(Math.Max(16, frame.Width - window.ClientSize.Width),
                            Math.Max(40, frame.Height - window.ClientSize.Height));
        var (client, position) = StartupBounds(work, screen.Scaling, trim);
        window.MinWidth = Math.Min(window.MinWidth, client.Width);
        window.MinHeight = Math.Min(window.MinHeight, client.Height);
        window.Width = client.Width;
        window.Height = client.Height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = position;
    }

    internal static Window CreateDesktopWindow(bool guest)
    {
        var window = new Window
        {
            Title = guest ? "Worship Inc • " + UiStrings.Guest : "Worship Inc",
            Width = 1320,
            Height = 860,
            MinWidth = 800,
            MinHeight = 560,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        // Set the restore bounds before maximizing so Restore stays in the work area.
        FitDesktop(window);
        window.WindowState = WindowState.Maximized;
        return window;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            bool guest = desktop.Args?.Contains("--guest") == true;
            var window = desktop.MainWindow = CreateDesktopWindow(guest);
            if (OperatingSystem.IsWindows())
            {
                // WM_POWERBROADCAST includes resume and changes between AC and battery.
                // WM_WTSSESSION_CHANGE reports lock and unlock for the current session.
                Win32Properties.AddWndProcHookCallback(window,
                    (nint hwnd, uint message, nint wParam, nint lParam, ref bool handled) =>
                    {
                        if (window.Content is not Stage stage)
                        {
                            return 0;
                        }

                        if (message == 0x0218 && wParam is 0x12 or 0x07 or 0x0A)
                        {
                            if (wParam != 0x0A)
                            {
                                stage.ResumePublishing();
                            }

                            stage.WindowsAwake?.Refresh(powerChanged: true);
                        }

                        if (message == 0x02B1 && wParam is 7 or 8)
                        {
                            stage.WindowsAwake?.SessionChanged(wParam == 7);
                        }

                        return 0;
                    });
            }

            var path = guest ? Path.Combine(Stage.DataPath, "Guest") : Stage.DataPath;
            Ui.Load(path);
            var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorshipInc", "Database");
            string? import = OperatingSystem.IsWindows() && !guest && Directory.Exists(old) ? old : null;
            var message = new TextBlock { FontSize = 20, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var retry = new Button { Content = UiStrings.RetryImport };
            window.Content = new StackPanel
            {
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                MaxWidth = 540,
                Spacing = 20,
                Children = { message, retry }
            };
            ProjectionWindow? standby = null;
            async Task Load()
            {
                retry.IsVisible = false;
                message.Text = import != null && !File.Exists(Path.Combine(path, "playlist.json"))
                    ? UiStrings.ImportingSongsAndPlaylist : UiStrings.OpeningYourSongLibrary;
                try
                {
                    // Black out the configured screen before waiting for library import.
                    if (standby == null && Stage.TargetScreen(window, DisplaySettings.Load(path).Monitor) is { } screen)
                    {
                        standby = new ProjectionWindow();
                        standby.ShowOn(screen);
                    }

                    var library = await Task.Run(() => new Library(path, import));
                    if (!window.IsVisible)
                    {
                        return;
                    }

                    var stage = new Stage(path, library);
                    if (standby is { IsVisible: true })
                    {
                        stage.AdoptOutput(standby);
                    }

                    window.Content = stage;
                    standby = null;
                    if (OperatingSystem.IsWindows() && !guest)
                    {
                        _ = stage.CheckFirewall(startup: true);
                    }
                }
                catch (Exception ex)
                {
                    message.Text = UiStrings.CouldNotOpenTheLibrary + " " + ex.Message + "\n" + UiStrings.CloseOldApp;
                    retry.IsVisible = true;
                }
            }

            window.Opened += async (_, _) => await Load();
            retry.Click += async (_, _) => await Load();
            window.Closed += (_, _) =>
            {
                (window.Content as Stage)?.Dispose();
                standby?.Close();
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime mobile)
        {
            mobile.MainView = MobileView(Stage.DataPath);
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static Control MobileView(string path, ITabletDisplay? display = null, TabletAwake? awake = null)
    {
        Ui.Load(path);
        var message = new TextBlock
        {
            FontSize = 18,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Foreground = Avalonia.Media.Brushes.White
        };
        var retry = new Button { Content = UiStrings.Retry, IsVisible = false };
        var view = new Border
        {
            Background = Avalonia.Media.Brush.Parse("#10243C"),
            Child = new StackPanel
            {
                Margin = new(24),
                Spacing = 16,
                MaxWidth = 480,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { message, retry }
            }
        };
        TopLevel.SetAutoSafeAreaPadding(view, true);
        async Task Load()
        {
            retry.IsVisible = false;
            message.Text = UiStrings.OpeningYourSongLibrary;
            try
            {
                var library = await Task.Run(() => new Library(path));
                var stage = new Stage(path, library) { SingleView = true, TabletDisplay = display, TabletAwake = awake };
                view.Child = new TabletViewport(stage);
            }
            catch (Exception ex)
            {
                message.Text = UiStrings.CouldNotOpenTheLibrary + " " + ex.Message;
                retry.IsVisible = true;
            }
        }

        retry.Click += async (_, _) => await Load();
        // Start once, after Avalonia has installed its UI synchronization context.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () => await Load());
        return view;
    }
}
