using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Worship;

public sealed partial class Stage : UserControl, IDisposable
{
    private const int RefreshIntervalMilliseconds = 350;
    private const int WideWindowWidth = 1_250;
    private const int MediumWindowWidth = 990;
    private const int WideSidebarWidth = 300;
    private const int MediumSidebarWidth = 264;
    private const int NarrowSidebarWidth = 224;
    private const int MinSingleLineBrandWidth = 240;
    private const int MinFullToolbarWidth = 290;
    private const int MinEnglishPageWidth = 760;
    private const int MinTranslatedPageWidth = 950;

    private readonly Library library;
    private readonly PlayHistory history;
    private readonly Musician player = new();
    private readonly Backgrounds backgrounds;
    private readonly Grid root = new();
    private readonly Image sky = new() { Stretch = Stretch.UniformToFill };
    private readonly Border surface = new();
    private readonly Border modal = new() { Background = Brush.Parse("#9D09172A"), IsVisible = false };
    private readonly TextBlock clock = Text("", 18, "#F5FAFF", true);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(RefreshIntervalMilliseconds) };
    private Playlist list;
    private PlaylistRef? named;
    private bool full, chords;
    private double font = Library.DefaultTextSize;
    private WindowState previous;
    private double width = WideWindowWidth;

    private int sidebar => full ? 0 :
        width >= WideWindowWidth ? WideSidebarWidth :
        width >= MediumWindowWidth ? MediumSidebarWidth : NarrowSidebarWidth;

    private double pageWidth => width - sidebar - 22;

    private bool compact => pageWidth < (Ui.Language == "en" ? MinEnglishPageWidth : MinTranslatedPageWidth);

    internal bool SingleView
    {
        get; init;
    }

    private Window? Main => SingleView ? null : TopLevel.GetTopLevel(this) as Window;

    internal ScreenAwake? WindowsAwake
    {
        get; private set;
    }

    internal TabletAwake? TabletAwake
    {
        get; init;
    }

    private Action? dialogCleanup;
    private TextBlock? error;
    private bool disposed;

    public static string DataPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorshipInc.Next");

    public Stage() : this(DataPath) { }

    public Stage(string path, Library? prepared = null, Func<LibraryAccess, ICloudSongs>? cloudFactory = null,
        TimeProvider? timeProvider = null)
    {
        storageFor = cloudFactory ?? (access => new AzureSongs(access));
        library = prepared ?? new(path);
        history = new(path, timeProvider);
        profile = path;
        approvals = new(path);
        display = DisplaySettings.Load(path);
        projectionPictures = new(path);
        font = library.TextSize;
        vault = new(path);
        OpenLibrary();
        backgrounds = new(path);
        list = library.Last;
        named = library.LastNamed;
        chords = library.Chords;
        Background = Brush.Parse("#10243C");
        Focusable = true;
        root.Children.Add(sky);
        root.Children.Add(new Border { Background = Brush.Parse("#58102036") });
        root.Children.Add(surface);
        root.Children.Add(modal);
        root.Children.Add(new HoverHint(this));
        Content = root;
        clock.Text = DateTime.Now.ToString("HH:mm");
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(width - e.NewSize.Width) < 1)
            {
                return;
            }

            width = e.NewSize.Width;
            Draw();
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (TabletDisplay != null)
            {
                TabletDisplay.Changed += OutputChanged;
            }

            TabletAwake?.SetEnabled(library.KeepScreenAwake);
            if (Main is { } main)
            {
                main.AddHandler(KeyDownEvent, DesktopEscape, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                desktopScreens = main.Screens;
                desktopScreens.Changed += ScreensChanged;
                if (OperatingSystem.IsWindows())
                {
                    WindowsAwake = new ScreenAwake(main, library.KeepScreenAwake, Fail);
                }
            }

            Draw();
            timer.Start();
            Focus();
        };
        DetachedFromVisualTree += (_, e) =>
        {
            if (e.Root is Window window)
            {
                window.RemoveHandler(KeyDownEvent, DesktopEscape);
            }

            DetachWindow();
        };
        timer.Tick += (_, _) =>
        {
            clock.Text = DateTime.Now.ToString("HH:mm");
            advertisement?.Tick();
            TrackOutput();
            Poll();
            SyncTick();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (denyJoin is { } deny)
            {
                if (e.Key == Key.Escape)
                {
                    deny();
                    e.Handled = true;
                }

                return;
            }

            if (modal.IsVisible)
            {
                if (e.Key == Key.Escape)
                {
                    if (modal.Child is not Border { Child: SongEditor editor } || !editor.CancelSequence())
                    {
                        CloseDialog();
                    }

                    e.Handled = true;
                }

                return;
            }

            if (e.Key is Key.PageUp or Key.PageDown)
            {
                int delta = e.Key == Key.PageUp ? 1 : -1;
                if (e.KeyModifiers == KeyModifiers.None)
                {
                    ChangeKey(delta);
                }
                else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
                {
                    ChangeCapo(delta);
                }
                else
                {
                    return;
                }

                e.Handled = true;
                return;
            }

            if (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == KeyModifiers.Meta)
            {
                switch (e.Key)
                {
                    case Key.F when Online:
                        ToggleFollow();
                        break;
                    case Key.L when Online:
                        ToggleLead();
                        break;
                    case Key.P when (Online || Main != null || TabletDisplay != null) &&
                        (Driving || list.Current?.Song.IsPrivate != true):
                        Project();
                        break;
                    default:
                        return;
                }

                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case Key.F11:
                    Fullscreen();
                    break;
                case Key.Escape when SingleView && full:
                    Fullscreen();
                    break;
                case Key.Left:
                    Step(-1);
                    break;
                case Key.Right:
                    Step(1);
                    break;
                case Key.Up when CanSelectVerse:
                    MoveSlide(-1);
                    break;
                case Key.Down when CanSelectVerse:
                    MoveSlide(1);
                    break;
                default:
                    return;
            }

            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        if ((library.Warning ?? library.Playlists.Warning ?? history.Warning) is { } warning)
        {
            Message(warning);
        }
    }

    private static TextBlock Text(string text, double size = 15, string colour = "#192C41", bool bold = false) =>
        new()
        {
            Text = text,
            FontSize = size,
            Foreground = Brush.Parse(colour),
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

    private static StackPanel Row(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.AddRange(controls);
        return panel;
    }

    private static WrapPanel Actions(params Control[] controls)
    {
        var panel = new WrapPanel();
        foreach (var control in controls)
        {
            control.Margin = new(0, 2, 6, 2);
            panel.Children.Add(control);
        }

        return panel;
    }

    private static Grid Layout(string rows, string cols, params (Control view, int row, int col)[] cells)
    {
        Grid grid = new()
        {
            RowDefinitions = new(rows),
            ColumnDefinitions = new(cols)
        };
        foreach (var (view, r, c) in cells)
        {
            Grid.SetRow(view, r);
            Grid.SetColumn(view, c);
            grid.Children.Add(view);
        }

        return grid;
    }

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static PathIcon Glyph(string name, double size = 20, string? color = null)
    {
        var icon = new PathIcon
        {
            Data = (Geometry)Application.Current!.FindResource("ph-" + name)!,
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        if (color != null)
        {
            icon.Foreground = Brush.Parse(color);
        }

        return icon;
    }

    private static Control Caption(string icon, string label, bool trailing = false)
    {
        var symbol = Glyph(icon, 19);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        return trailing ? Row(text, symbol) : Row(symbol, text);
    }

    private static Button Btn(string label, Action? onClick, string? tip = null, bool light = false,
        bool enabled = true, string? icon = null, bool trailing = false)
    {
        var button = new Button { Content = icon == null ? label : Caption(icon, label, trailing), IsEnabled = enabled };
        if (light)
        {
            button.Classes.Add("light");
        }

        if (tip != null)
        {
            HoverHint.SetTip(button, tip);
        }

        AutomationProperties.SetName(button, tip ?? label);
        if (onClick != null)
        {
            button.Click += (_, _) => onClick();
        }

        return button;
    }

    private static Button Icon(string symbol, string tip, Action? onClick, bool enabled = true, bool night = false)
    {
        var button = Btn("", onClick, tip, enabled: enabled);
        button.Classes.Add(night ? "night" : "light");
        button.Content = symbol is "♭" or "♯" ? symbol : Glyph(symbol, 22);
        button.FontSize = 22;
        button.MinWidth = 42;
        button.Padding = new(6, 2);
        return button;
    }

    private Border? sheetHost;
    private Action? updateNavigation, updateTracks, updateSection, updateSequence, updateFollow;

    // Preserve focus, scroll positions and fitted layout for local and shared navigation.
    private void RefreshSelection(Playlist previousList)
    {
        if (disposed)
        {
            return;
        }

        if (sheetHost == null || previousList.Items != list.Items || previousList.Held != list.Held)
        {
            Draw();
            return;
        }

        RefreshProjection();
        updateFollow?.Invoke();
        if (previousList.Index != list.Index)
        {
            updateNavigation?.Invoke();
            updateTracks?.Invoke();
            sky.Source = backgrounds.Get(list.Current?.Song.Id);
            if (full && clock.Parent is Border old)
            {
                old.Child = null;
            }

            sheetHost.Child = Sheet();
        }
        else
        {
            updateSection?.Invoke();
            updateSequence?.Invoke();
        }
    }

    private void Draw()
    {
        if (disposed)
        {
            return;
        }

        if (groupDetails != null)
        {
            groupDetails.Child = GroupPanel();
        }

        RefreshProjection();
        sky.Source = backgrounds.Get(list.Current?.Song.Id);
        // Detach the reusable clock before replacing this view.
        if (clock.Parent is Border old)
        {
            old.Child = null;
        }

        updateNavigation = updateTracks = updateFollow = null;
        var page = sheetHost = new Border
        {
            Background = Brushes.White,
            CornerRadius = new(full ? 0 : 14),
            Child = Sheet(),
            ClipToBounds = true
        };
        var content = full ? (Control)page : Layout("66,*", "*", (Navigation(), 0, 0), (page, 1, 0));
        content.Margin = full ? new(0) : new(11, 0, 11, 11);
        surface.Child = full ? content : Layout("*", $"{sidebar},*", (Sidebar(), 0, 0), (content, 0, 1));
        // A toolbar click can replace the focused button along with the sheet.
        if (full && !SingleView && !IsKeyboardFocusWithin && !modal.IsVisible && denyJoin == null)
        {
            Focus();
        }
    }

    private Control Navigation()
    {
        var timerPanel = new Border
        {
            Child = clock,
            Padding = new(0, 0, 12, 0),
            BorderThickness = new(0, 0, 1, 0),
            BorderBrush = Brush.Parse("#40FFFFFF"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var prev = Text("", 15, "#DDEAF8", true);
        prev.TextAlignment = TextAlignment.Right;
        var next = Text("", 15, "#DDEAF8", true);
        var back = Icon("caret-left", UiStrings.PreviousSong, () => Step(-1), night: true);
        var forward = Icon("caret-right", UiStrings.NextSong, () => Step(1), night: true);
        updateNavigation = () =>
        {
            prev.Text = list.Items.ElementAtOrDefault(list.Index - 1)?.Song.Chart.Title ?? "";
            next.Text = list.Items.ElementAtOrDefault(list.NextIndex)?.Song.Chart.Title ?? "";
            back.IsEnabled = list.Index > 0;
            forward.IsEnabled = list.NextIndex < list.Items.Length;
        };
        updateNavigation();
        var controls = Row(back, forward);
        controls.Margin = new(12, 0);
        var time = Row(Glyph("clock", 20, "#76E6D1"), timerPanel);
        time.Margin = new(0, 0, 12, 0);
        return new Border
        {
            Background = Brush.Parse("#E5102036"),
            CornerRadius = new(12),
            Padding = new(14, 3),
            Child = Layout("*", "Auto,*,Auto,*", (time, 0, 0), (prev, 0, 1), (controls, 0, 2), (next, 0, 3)),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void UpdatePlaylistLabel(TextBlock label)
    {
        var active = library.Playlists.Active(named);
        label.Text = active == null ? UiStrings.PlaylistHeading : (active.LocalOnly ? UiStrings.Private + "  •  " : "") + active.List.Name;
        label.FontSize = active == null ? 12 : 14;
        label.Foreground = Brush.Parse(active == null ? "#B3C7DB" : "#81E9D7");
        label.LetterSpacing = active == null ? 1.5 : 0;
        HoverHint.SetTip(label, active == null ? null : label.Text);
    }

    private Control Sidebar()
    {
        var brand = Text(sidebar < MinSingleLineBrandWidth ? "Worship\nInc" : "Worship Inc", sidebar < MinSingleLineBrandWidth ? 15 : sidebar < MinFullToolbarWidth ? 17 : 21, "#FFFFFF", true);
        var settings = Icon("gear-six", UiStrings.Settings, Settings, night: true);
        var playlists = Icon("playlists", UiStrings.Playlists, PlaylistDialog, night: true);
        var paste = Icon("clipboard-plus", UiStrings.PasteSong, async () => await PasteSong(), night: true);
        HoverHint.SetTip(paste, UiStrings.AddANewSongFromTheClipboard);
        var shortcuts = Row(playlists, paste, settings);
        shortcuts.Spacing = 5;
        if (sidebar < MinFullToolbarWidth)
        {
            foreach (var button in shortcuts.Children.OfType<Button>())
            {
                button.Width = button.MinWidth = 38;
            }
        }

        var logo = Layout("*", "*,Auto", (brand, 0, 0), (shortcuts, 0, 1));
        var up = Icon("arrow-up", UiStrings.MoveUp, () => ModifyPlaylist(PlaylistAction.Up), night: true);
        var down = Icon("arrow-down", UiStrings.MoveDown, () => ModifyPlaylist(PlaylistAction.Down), night: true);
        var tools = Row(Icon("minus", UiStrings.RemoveSong, () => ModifyPlaylist(PlaylistAction.Remove), list.Held == null && list.Current != null, night: true),
            Icon("plus", UiStrings.AddSong, LibraryDialog, night: true),
            up, down,
            Icon("trash", UiStrings.ClearPlaylist, ConfirmClear, list.Items.Length > 0, night: true));
        tools.Spacing = 5;
        foreach (var b in tools.Children.OfType<Button>())
        {
            b.Width = b.MinWidth = (sidebar - 44) / 5;
        }

        var songs = new StackPanel { Spacing = 4 };
        var highlight = new List<Action<bool>>();
        for (int i = 0; i < list.Items.Length; i++)
        {
            int index = i;
            var entry = list.Items[i];
            var b = Btn(entry.Song.Chart.Title, () => Select(index), entry.Song.Chart.Title);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Classes.Add("track");
            b.Padding = new(9, 5);
            var key = entry.Song.Chart.Key.Length == 0 && entry.Shift == 0 ? "–" : new Tuning(entry.Shift).Concert(entry.Song.Chart.Key);
            var keyText = Text(key, 15, "#FFFFFF", true);
            keyText.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = new Border
            {
                Child = keyText,
                MinWidth = 40,
                Padding = new(4, 2),
                CornerRadius = new(6),
                Background = Brush.Parse("#344E68"),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(badge, UiStrings.PlaylistKey + " " + key);
            var note = Glyph(entry.Song.IsPrivate ? "key" : "music-note", 19, "#A8BDCF");
            note.HorizontalAlignment = HorizontalAlignment.Left;
            var title = Text(entry.Song.Chart.Title, 15, "#F5FAFF");
            b.Content = Layout("*", "27,*,Auto", (note, 0, 0), (title, 0, 1), (badge, 0, 2));
            songs.Children.Add(b);
            highlight.Add(current =>
            {
                b.Classes.Set("current", current);
                title.FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal;
                note.Foreground = Brush.Parse(current ? "#72F6DB" : "#A8BDCF");
                if (!entry.Song.IsPrivate)
                {
                    note.Data = (Geometry)Application.Current!.FindResource(current ? "ph-equalizer" : "ph-music-note")!;
                }

                keyText.Foreground = Brush.Parse(current ? "#093A3A" : "#FFFFFF");
                badge.Background = Brush.Parse(current ? "#65E4CC" : "#344E68");
            });
        }

        int selected = -1;
        updateTracks = () =>
        {
            up.IsEnabled = list.Held == null && list.Index > 0;
            down.IsEnabled = list.Held == null && list.Index + 1 < list.Items.Length;
            if (list.Held != null || list.Current == null || selected == list.Index)
            {
                return;
            }

            if (selected >= 0)
            {
                highlight[selected](false);
            }

            selected = list.Index;
            highlight[selected](true);
            var row = songs.Children[selected];
            Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Loaded);
        };
        updateTracks();
        var label = playlistLabel = Text("", 12, bold: true);
        UpdatePlaylistLabel(label);
        var count = Text(Ui.Songs(list.Items.Length), 13, "#B3C7DB");
        var keyLabel = Text(UiStrings.Key.ToUpperInvariant(), 12, "#B3C7DB", true);
        keyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        var playlistHeading = Layout("*", "*,8,Auto,Auto", (label, 0, 0), (count, 0, 2), (keyLabel, 0, 3));
        keyLabel.MinWidth = 52;
        keyLabel.Margin = new(5, 0, 0, 0);
        playlistHeading.Margin = new(4, 0);
        var group = Scroll(Connected ? GroupBar() : GroupPanel());
        var box = Layout("58,50,42,*,Auto", "*", (logo, 0, 0), (tools, 1, 0), (playlistHeading, 2, 0),
            (Scroll(songs), 3, 0), (group, 4, 0));
        // Leave at least one playlist row accessible on shorter displays.
        box.SizeChanged += (_, e) => group.MaxHeight = Math.Max(100, e.NewSize.Height - 200);
        return new Border { Background = Brush.Parse("#E40E1C30"), Padding = new(12, 4, 12, 12), Child = box };
    }

    private void Step(int delta) => Select(delta > 0 ? list.NextIndex : list.Index - 1);

    private void Select(int index)
    {
        if (index >= 0 && index < list.Items.Length)
        {
            Change(list.Held == null && index == list.Index ? list : list.Select(index), NavigationAction.Song);
        }
    }

    private int LastLineStart(Playlist selection)
    {
        int count = display.LinesPerSlide;
        if (count == 0 || selection.Section is not { } section)
        {
            return 0;
        }

        return section.Lyrics.Count(c => c == '\n') / count * count;
    }

    private bool HasSlide(int direction)
    {
        if (display.LinesPerSlide > 0 && list.Section != null)
        {
            if (!HighlightSection)
            {
                return direction > 0 || list.Position > 0;
            }

            int start = OutputCue!.LineStart;
            if (direction < 0 ? start > 0 : start < LastLineStart(list))
            {
                return true;
            }
        }

        return direction < 0 ? list.Position > 0 : list.Position + 1 < list.Current?.Song.Chart.Sequence.Length;
    }

    private void MoveSlide(int direction)
    {
        if (!CanSelectVerse || !HasSlide(direction))
        {
            return;
        }

        if (display.LinesPerSlide > 0)
        {
            int start = HighlightSection ? OutputCue!.LineStart + direction * display.LinesPerSlide : direction > 0 ? 0 : -1;
            if (start >= 0 && start <= LastLineStart(list))
            {
                Change(list, NavigationAction.Verse, start);
                return;
            }

            var next = list.AtStep(list.Position + direction);
            Change(next, NavigationAction.Verse, direction < 0 ? LastLineStart(next) : 0);
            return;
        }

        ChooseStep(list.Position + direction);
    }

    private void ChooseStep(int step)
    {
        if (CanSelectVerse && step >= 0 && step < list.Current?.Song.Chart.Sequence.Length)
        {
            Change(list.AtStep(step), NavigationAction.Verse);
        }
    }

    private void DesktopEscape(object? sender, KeyEventArgs e)
    {
        if (disposed || e.Key != Key.Escape || modal.IsVisible || denyJoin != null || sender is not Window window)
        {
            return;
        }

        if (full)
        {
            Fullscreen();
        }
        else if (window.WindowState == WindowState.FullScreen)
        {
            window.WindowState = WindowState.Normal;
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    private void Fullscreen()
    {
        full = !full;
        if (Main is { } window)
        {
            if (full)
            {
                previous = window.WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            }

            window.WindowState = full ? WindowState.FullScreen : previous;
        }

        Draw();
        if (!SingleView)
        {
            Focus();
        }
    }

    private void DetachWindow()
    {
        WindowsAwake?.Dispose();
        WindowsAwake = null;
        TabletAwake?.SetEnabled(false);
        DetachScreens();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        DetachWindow();
        closing.Cancel();
        timer.Stop();
        dialogCleanup?.Invoke();
        StopGroup();
        StopOutput();
        projectionPictures.Dispose();
        backgrounds.Dispose();
    }
}
