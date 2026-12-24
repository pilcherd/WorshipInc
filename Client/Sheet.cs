using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Worship;

public sealed partial class Stage
{
    private ProjectionWindow? projection;
    private Guid? projectedSong;
    private string? historyError;

    private void TrackOutput()
    {
        try
        {
            var id = projection?.IsPresenting == true || TabletDisplay?.Visible == true ? projectedSong : null;
            bool changed = history.Observe(id);
            bool recovered = historyError != null;
            historyError = null;
            if (!disposed && (changed || recovered))
            {
                refreshBrowser?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bool firstFailure = historyError == null;
            historyError = UiStrings.CouldNotSavePlayHistoryRetrying;
            if (!disposed && firstFailure)
            {
                refreshBrowser?.Invoke();
            }
        }
    }

    private string PlaySummary(Guid id) => historyError ?? history.Warning ?? (history.For(id) is { } stats
        ? (stats.Count == 1 ? UiStrings.OnePlay : string.Format(UiStrings.PlayCountFormat, stats.Count)) +
            $"   •   {UiStrings.LastPlayed} {stats.LastPlayed:d MMM yyyy}"
        : string.Format(UiStrings.PlayCountFormat, 0) + "   •   " + UiStrings.NeverPlayed);

    internal Func<ProjectionWindow> CreateProjection { get; init; } = () => new();

    private readonly ProjectionPictures projectionPictures;
    // This musician's sheet mode is independent of incoming projector cues.
    private bool showLogo, localProjecting;
    private bool wholeSong = true;

    private bool Driving => Online ? projectorState?.Mine == true : localProjecting;

    private bool CanSelectVerse => Driving && !wholeSong;

    // A song-only selection has no verse to show. Switching output modes
    // never picks a verse, and preserves one the operator already chose.
    private ProjectionCue? projectionSelection;

    private ProjectionCue? OutputCue => wholeSong
        ? ProjectionCue.From(list, true)
        : projectionSelection is { WholeSong: false } verse ? verse : null;

    private bool HighlightSection => CanSelectVerse && OutputCue is { } cue &&
        cue.SongId == list.Current?.Song.Id && cue.Part == list.Part;

    private bool RemoteDriver => projectorState is { Controller: not null, Mine: false };

    private Screens? desktopScreens;

    internal ITabletDisplay? TabletDisplay
    {
        get; init;
    }

    private Action? refreshScreenOptions;

    private void ScreensChanged(object? sender, EventArgs e) => OutputChanged();

    private void OutputChanged()
    {
        refreshScreenOptions?.Invoke();
        Draw();
    }

    private void DetachScreens()
    {
        if (TabletDisplay != null)
        {
            TabletDisplay.Changed -= OutputChanged;
        }

        if (desktopScreens != null)
        {
            desktopScreens.Changed -= ScreensChanged;
        }

        desktopScreens = null;
    }

    private Control Sheet()
    {
        updateSection = updateSequence = null;
        Button? logoButton = null;
        var toggle = Btn(UiStrings.Chords, () =>
        {
            chords = !chords;
            Persist();
            Draw();
        }, UiStrings.ShowOrHideChords, !chords, icon: "guitar");
        var tools = Row(toggle);
        if (Online && full)
        {
            tools.Children.Add(RoleButtons());
        }

        if ((projection != null || TabletDisplay?.Slide != null) && display.Logo != null && Driving)
        {
            tools.Children.Add(logoButton = Icon(showLogo ? "music-notes" : "image-square", showLogo ? UiStrings.ShowLyrics : UiStrings.ShowLogo, () => { showLogo = !showLogo; Draw(); }));
        }

        if (Main != null || TabletDisplay != null || Online)
        {
            var control = Icon("projector-screen", Driving ? UiStrings.ReleaseProjector : UiStrings.ControlProjector, Project,
                Driving || list.Current?.Song.IsPrivate != true);
            if (Driving)
            {
                control.Classes.Remove("light");
            }

            HoverHint.SetTip(control, (Driving ? UiStrings.ReleaseProjector :
                RemoteDriver ? ProjectorStatus + " • " + UiStrings.TakeControl : UiStrings.ControlProjector) + " (Ctrl+P)");
            tools.Children.Add(control);
        }

        var mode = Icon("whole-song", UiStrings.EnableVerseSelection, null, Driving);
        var lines = LinePicker(display.LinesPerSlide, count =>
        {
            if (!CanSelectVerse || count == display.LinesPerSlide)
            {
                return;
            }

            var next = display with
            {
                LinesPerSlide = count
            };
            try
            {
                next.Save(profile);
            }
            catch (Exception ex) { Draw(); Fail(ex); return; }
            display = next;
            RegroupVerse(count);
            Draw();
            if (Online)
            {
                RefreshLive();
            }
        });
        lines.MinWidth = 60;
        lines.MaxWidth = 160;
        lines.VerticalAlignment = VerticalAlignment.Center;
        HoverHint.SetTip(lines, UiStrings.LinesPerSlide);
        void UpdateMode()
        {
            lines.IsVisible = CanSelectVerse;
            mode.Classes.Set("light", !CanSelectVerse);
            mode.Content = Glyph(CanSelectVerse ? "verse-only" : "whole-song", 22);
            var action = CanSelectVerse ? UiStrings.ProjectWholeSong : UiStrings.EnableVerseSelection;
            Avalonia.Automation.AutomationProperties.SetName(mode, action);
            HoverHint.SetTip(mode, Driving ? action : UiStrings.VerseSelectionRequiresControl);
        }

        mode.Click += (_, _) =>
        {
            if (!Driving)
            {
                return;
            }

            wholeSong = !wholeSong;
            if (wholeSong)
            {
                showLogo = false;
            }

            if (display.LinesPerSlide > 0)
            {
                Draw();
            }
            else
            {
                UpdateMode();
                RefreshSelection(list);
            }

            if (Online)
            {
                RefreshLive();
            }
        };
        UpdateMode();
        tools.Children.Add(mode);
        tools.Children.Add(lines);
        tools.Children.Add(Icon(full ? "arrows-in" : "arrows-out", full ? UiStrings.ExitFullScreen : UiStrings.FullScreen, Fullscreen));
        if (full)
        {
            tools.Children.Add(Icon("gear-six", UiStrings.Settings, Settings));
        }

        if (list.Current is not { } entry)
        {
            var empty = new StackPanel { Spacing = 20, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(Text(UiStrings.ThePlaylistIsEmpty, 23, bold: true));
            empty.Children.Add(Btn(UiStrings.AddASong, LibraryDialog, icon: "plus"));
            tools.HorizontalAlignment = HorizontalAlignment.Right;
            return new Border { Padding = new(16), Child = Layout("Auto,*", "*", (tools, 0, 0), (empty, 1, 0)) };
        }

        var chart = entry.Song.Chart;
        var tune = player.For(entry);
        var key = tune.Concert(chart.Key);
        var title = Text(chart.Title, compact ? 19 : 25, bold: true);
        var capo = tune.Capo == 0 ? "" : "   •   " + UiStrings.Capo + " " + tune.Capo +
            (chart.Key.Length == 0 ? "" : "   •   " + string.Format(UiStrings.PlayShapesFormat, tune.ShapeKey(chart.Key)));
        var subtitle = Text((entry.Song.IsPrivate ? UiStrings.Private + "   •   " : "") + UiStrings.Key + " " + key + capo +
            (chart.Author.Length == 0 ? "" : "   /   " + chart.Author), 14, "#47627A");
        var songInfo = subtitle.Text;
        var name = new StackPanel { Spacing = 3, Margin = new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Children = { title, subtitle } };
        if (peer == null || songsOnly)
        {
            tools.Children.Insert(0, compact
                ? Icon("pencil-simple", UiStrings.Edit, () => Editor(entry.Song), CanEdit)
                : Btn(UiStrings.Edit, () => Editor(entry.Song), light: true, enabled: CanEdit, icon: "pencil-simple"));
        }

        var head = full
            ? Layout("*", "Auto,*,Auto", (new Border
            {
                Child = clock,
                Background = Brush.Parse("#182D45"),
                CornerRadius = new(8),
                Padding = new(9, 5),
                Margin = new(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            }, 0, 0),
                (name, 0, 1), (tools, 0, 2))
            : Layout("*", "*,Auto", (name, 0, 0), (tools, 0, 1));
        head.Margin = new(20, 6, 14, 6);
        var header = new Border { Child = head, BorderThickness = new(0, 0, 0, 1), BorderBrush = Brush.Parse("#E2E9EF") };

        var page = new FittedChart(font) { Margin = new(10), ClipToBounds = true, Background = Brushes.Transparent };
        var highlight = new List<Action<bool>>();
        for (int i = 0; i < chart.Sections.Length; i++)
        {
            var section = chart.Sections[i];
            var block = new StackPanel { Spacing = 3 };
            var caption = Text(section.Label, font + 1, "#192C41", true);
            var rule = new Border
            {
                Height = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new(12, 0, 0, 0),
                Background = Brush.Parse("#D6E3EB")
            };
            block.Children.Add(Layout("Auto", "Auto,*", (caption, 0, 0), (rule, 0, 1)));
            var groups = new List<Border>();
            StackPanel rows = block;
            int lyricIndex = 0;
            foreach (var line in section.DisplayLines())
            {
                bool lyric = Chart.Words(line).Length > 0;
                if (!chords && !lyric)
                {
                    continue;
                }

                if (CanSelectVerse && display.LinesPerSlide > 0 &&
                    (groups.Count == 0 || (lyric && lyricIndex == groups.Count * display.LinesPerSlide)))
                {
                    rows = new StackPanel { Spacing = 3 };
                    var group = new Border
                    {
                        Child = rows,
                        Tag = new LyricGroup(lyricIndex),
                        Background = Brushes.Transparent,
                        BorderBrush = Brush.Parse("#D6E3EB"),
                        BorderThickness = new(0, groups.Count == 0 ? 0 : 1, 0, 0),
                        Padding = new(5, 3),
                        CornerRadius = new(3)
                    };
                    groups.Add(group);
                    block.Children.Add(group);
                }

                rows.Children.Add(Line(line, tune, chart.Key));
                if (lyric)
                {
                    lyricIndex++;
                }
            }

            var tile = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new(4, 0, 0, 0),
                Padding = new(6, 5, 8, 8),
                CornerRadius = new(2, 8, 8, 2),
                Child = block
            };
            page.Children.Add(tile);
            highlight.Add(active =>
            {
                caption.Foreground = Brush.Parse(active ? "#08786E" : "#192C41");
                rule.Opacity = active ? 0 : 1;
                tile.Background = active && groups.Count == 0 ? Brush.Parse("#E2F7F2") : Brushes.Transparent;
                foreach (var group in groups)
                {
                    group.Background = active && group.Tag is LyricGroup range && range.Start == OutputCue?.LineStart
                        ? Brush.Parse("#BDEFE4") : Brushes.Transparent;
                }

                tile.BorderBrush = active ? Brush.Parse("#10B69F") : Brushes.Transparent;
            });
        }

        BindSheetGestures(page);
        int selected = -1;
        bool logoVisible = showLogo;
        updateSection = () =>
        {
            subtitle.Text = Driving && OutputCue == null && !showLogo
                ? wholeSong ? UiStrings.SelectASongOrTapTheChartToProject : UiStrings.SelectASectionToProject
                : songInfo;
            if (logoButton != null && logoVisible != showLogo)
            {
                logoVisible = showLogo;
                var tip = showLogo ? UiStrings.ShowLyrics : UiStrings.ShowLogo;
                logoButton.Content = Glyph(showLogo ? "music-notes" : "image-square", 22);
                Avalonia.Automation.AutomationProperties.SetName(logoButton, tip);
                HoverHint.SetTip(logoButton, tip);
            }

            int active = HighlightSection ? list.Part : -1;
            if (active >= highlight.Count || (selected == active && display.LinesPerSlide == 0))
            {
                return;
            }

            if (selected >= 0)
            {
                highlight[selected](false);
            }

            selected = active;
            if (selected >= 0)
            {
                highlight[selected](true);
            }
        };
        updateSection();
        page.Dividers.IsHitTestVisible = false;
        page.Dividers.Margin = page.Margin;
        var body = Layout("*", "*,Auto", (page, 0, 0), (page.Dividers, 0, 0));
        if (library.ShowSequence)
        {
            var rail = SequencePanel(entry.Song);
            Grid.SetColumn(rail, 1);
            body.Children.Add(rail);
        }

        Button TuningButton(string symbol, string label, string shortcut, Action change, bool enabled)
        {
            var button = Icon(symbol, label, change, enabled);
            HoverHint.SetTip(button, $"{label} ({shortcut})");
            return button;
        }

        var tuning = Row(TuningButton("♭", UiStrings.LowerKeyForPlaylist, UiStrings.PageDown, () => ChangeKey(-1), CanEdit),
            Text(UiStrings.Key + " " + key, 14, bold: true), TuningButton("♯", UiStrings.RaiseKeyForPlaylist, UiStrings.PageUp, () => ChangeKey(1), CanEdit),
            new Border { Background = Brush.Parse("#D9E2EB"), Width = 1, Height = 24, Margin = new(3, 0) },
            TuningButton("minus", UiStrings.LowerMyCapo, "Ctrl+" + UiStrings.PageDown, () => ChangeCapo(-1), tune.Capo > 0),
            Text(UiStrings.Capo + " " + tune.Capo, 14, bold: true), TuningButton("plus", UiStrings.RaiseMyCapo, "Ctrl+" + UiStrings.PageUp, () => ChangeCapo(1), tune.Capo < Tuning.MaxCapo));
        var paging = Row(compact ? Icon("caret-left", UiStrings.PreviousSong, () => Step(-1), list.Index > 0)
                : Btn(UiStrings.Previous, () => Step(-1), UiStrings.PreviousSong, light: true, enabled: list.Index > 0, icon: "caret-left"),
            Text(list.Held == null ? $"{list.Index + 1} / {list.Items.Length}" : UiStrings.OffList, 14, "#44556A", true),
            compact ? Icon("caret-right", UiStrings.NextSong, () => Step(1), list.NextIndex < list.Items.Length)
                : Btn(UiStrings.Next, () => Step(1), UiStrings.NextSong, enabled: list.NextIndex < list.Items.Length, icon: "caret-right", trailing: true));
        var bottom = new Border
        {
            BorderThickness = new(0, 1, 0, 0),
            BorderBrush = Brush.Parse("#DFE6ED"),
            Padding = new(14, 10),
            Child = Layout("*", "Auto,*,Auto", (tuning, 0, 0), (paging, 0, 2))
        };
        return Layout("76,*,Auto", "*", (header, 0, 0), (body, 1, 0), (bottom, 2, 0));
    }

    internal sealed record LyricGroup(int Start);

    private void BindSheetGestures(FittedChart page)
    {
        const int dragThreshold = 12;
        const int minSwipeDistance = 48;
        const double minHorizontalRatio = 1.5;

        IPointer? pointer = null;
        Point start = default;
        int section = -1, lineStart = 0;
        bool dragged = false;
        static bool IsDrag(Point offset) => offset.X * offset.X + offset.Y * offset.Y > dragThreshold * dragThreshold;

        // Take the press before the nested lyric/chord controls handle it.
        page.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (pointer != null || (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(page).Properties.IsLeftButtonPressed))
            {
                return;
            }

            start = e.GetPosition(page);
            var tile = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>()
                .FirstOrDefault(c => c.Parent == page);
            lineStart = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>()
                .Select(b => b.Tag).OfType<LyricGroup>().FirstOrDefault()?.Start ?? 0;
            section = tile == null ? -1 : page.Children.IndexOf(tile);
            dragged = false;
            e.Pointer.Capture(page);
            pointer = e.Pointer;
            e.PreventGestureRecognition();
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        page.PointerCaptureLost += (_, e) => { if (e.Pointer == pointer) { pointer = null; } };

        // Commit a touch swipe during motion, even if the OS later cancels
        // the contact. Also check release for flicks with no move event.
        void Track(object? sender, PointerEventArgs e)
        {
            if (e.Pointer != pointer)
            {
                return;
            }

            var delta = e.GetPosition(page) - start;
            dragged |= IsDrag(delta);
            bool swipe = Math.Abs(delta.X) >= minSwipeDistance && Math.Abs(delta.X) > Math.Abs(delta.Y) * minHorizontalRatio;
            if (e is not PointerReleasedEventArgs && !(swipe && e.Pointer.Type == PointerType.Touch))
            {
                return;
            }

            // Consume this contact before Step replaces the chart. Further
            // movement and lift-off must never advance again or cue a verse.
            pointer = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            if (swipe)
            {
                Step(delta.X < 0 ? 1 : -1);
            }
            else if (!dragged && section >= 0 && Driving)
            {
                if (CanSelectVerse)
                {
                    Change(display.LinesPerSlide > 0 && section == list.Part ? list : list.AtSection(section),
                    NavigationAction.Verse, lineStart);
                }
                else
                {
                    Change(list, NavigationAction.Song);
                }
            }
        }

        page.AddHandler(PointerMovedEvent, Track, RoutingStrategies.Tunnel, handledEventsToo: true);
        page.AddHandler(PointerReleasedEvent, Track, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void ChangeKey(int delta)
    {
        if (!CanEdit || list.Current == null)
        {
            return;
        }

        // Queue each semitone against the live row so rapid key presses accumulate.
        if (Online && sharedEditing)
        {
            ModifyPlaylist(delta > 0 ? PlaylistAction.RaiseKey : PlaylistAction.LowerKey);
        }
        else
        {
            Change(list.Transpose(delta));
        }
    }

    private void ChangeCapo(int delta)
    {
        if (list.Current is not { } entry || player.For(entry).Capo + delta is < 0 or > Tuning.MaxCapo)
        {
            return;
        }

        player.Adjust(entry, delta);
        Draw();
    }

    // ChordPro permits chords inside a syllable. Only whitespace in the
    // underlying lyrics can start a new run on the next row.
    private Control Line(string line, Tuning tune, string key)
    {
        if (!chords || !Chart.Chord.IsMatch(line))
        {
            var plain = Text(Chart.Words(line), font);
            plain.TextWrapping = TextWrapping.Wrap;
            return plain;
        }

        var parsed = new ChordLine(line);
        var wrap = new WrapPanel();
        TextBlock Label(ChordLine.Mark mark) => Text(tune.Shape(mark.Name, key), font * .87, "#086C72", true);
        if (string.IsNullOrWhiteSpace(parsed.Lyrics))
        {
            foreach (var mark in parsed.Marks)
            {
                var top = Label(mark);
                top.Margin = new(0, 0, 10, 0);
                top.TextWrapping = TextWrapping.Wrap;
                wrap.Children.Add(top);
            }

            return wrap;
        }

        int next = 0;
        foreach (var run in System.Text.RegularExpressions.Regex.EnumerateMatches(parsed.Lyrics, @"[^ \t]+[ \t]*|[ \t]+"))
        {
            int end = run.Index + run.Length;
            var word = new ChordWord(Text(parsed.Lyrics[run.Index..end], font));
            while (next < parsed.Marks.Count && (parsed.Marks[next].Offset < end || end == parsed.Lyrics.Length))
            {
                var mark = parsed.Marks[next++];
                word.AddChord(Label(mark), mark.Offset - run.Index);
            }

            wrap.Children.Add(word);
        }

        return wrap;
    }

    private void Project()
    {
        if (!Driving)
        {
            wholeSong = true;
        }

        projectionSelection = null;
        showLogo = false;
        if (Online)
        {
            if (projectorState == null)
            {
                Message(UiStrings.UpdatePublisherForProjection);
                return;
            }

            Send(new(null, version, ControlProjector: !Driving));
            return;
        }

        if (!localProjecting && !HasOutput(display.Monitor))
        {
            ExternalDisplay(true);
            return;
        }

        localProjecting = !localProjecting;
        Draw();
    }

    private void StopOutput()
    {
        projectedSong = null;
        TrackOutput();
        var old = projection;
        projection = null;
        TabletDisplay?.SetOutput(false);
        showLogo = false;
        old?.Close();
    }

    private void RefreshProjection()
    {
        if (disposed)
        {
            return;
        }

        // Remember the monitor preference, but only occupy it during active control.
        if (!Driving && !RemoteDriver)
        {
            StopOutput();
            return;
        }

        if (TabletDisplay is { } tablet)
        {
            if (!tablet.Selected(display.Monitor))
            {
                StopOutput();
                return;
            }

            tablet.SetOutput(true);
            if (tablet.Slide is { } slide)
            {
                Present(slide);
            }
            else
            {
                projectedSong = null;
            }

            TrackOutput();
            return;
        }

        if (Main is not { } main)
        {
            return;
        }

        var screen = TargetScreen(main, display.Monitor);
        if (screen == null)
        {
            StopOutput();
            return;
        }

        if (projection?.Target is { } previous &&
            (MonitorId(previous) != MonitorId(screen) || projection.TargetBounds != screen.Bounds))
        {
            StopOutput();
        }

        var window = projection ?? CreateProjection();
        Present(window.Slide);
        if (projection != null)
        {
            TrackOutput();
            return;
        }

        AdoptOutput(window);
        window.ShowOn(screen);
        Dispatcher.UIThread.Post(TrackOutput, DispatcherPriority.Background);
    }

    private void Present(ProjectionSlide slide)
    {
        if (!Driving)
        {
            showLogo = false;
        }

        SlideContent content = new("", "");
        if (Online && shared != null)
        {
            content = display.Slide(list, shared, projectorState is { Mine: true } mine
                ? mine with
                {
                    Cue = OutputCue
                } : projectorState);
        }
        else if (!Online && localProjecting && OutputCue is { } cue && cue.Resolve(list) is { } selected)
        {
            content = display.Slide(selected, null, null, cue.WholeSong, cue.LineStart);
        }

        projectedSong = null;
        if (showLogo && display.Logo is Guid logo)
        {
            var logoStyle = new ProjectionStyle { Background = Backdrop.Image, Picture = logo, Fit = display.LogoFit, Darken = 0 };
            slide.Present(new("", "", Guid.Empty), logoStyle, projectionPictures.Get(logoStyle, null));
        }
        else if (content.SongId is Guid id && !string.IsNullOrWhiteSpace(content.Lyrics))
        {
            var style = display.StyleFor(id);
            slide.Present(content, style, projectionPictures.Get(style, id));
            projectedSong = id;
        }
        else
        {
            slide.Present(new("", ""));
        }
    }

    internal void AdoptOutput(ProjectionWindow window)
    {
        projection = window;
        window.Closing += (_, e) =>
        {
            if (projection == window && !disposed && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
            }
        };
    }
}
