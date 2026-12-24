using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static void CheckVerseGroups(string path)
    {
        var library = new Library(path);
        var song = new Song(Guid.NewGuid(), "{title: Morning Light}\n{sov: Verse 1}\n[C]Morning light*\n[G]\nAcross the water\n[Am]Quiet streets\nBegin to sing\nA new day\n{eov}\n{soc: Chorus}\n[G]We sing\nTogether\nForever\n{eoc}");
        library.Store(song);
        library.Save(new Playlist([new(song)]), true);
        var screen = new TestDisplay();
        screen.Connect(true);
        new DisplaySettings("").Save(path);
        using var stage = new Stage(path, library) { TabletDisplay = screen };
        var window = new Window { Content = stage, Width = 1440, Height = 850 };
        window.Show();
        void Click(string name)
        {
            var button = stage.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);
            Check(button.IsEffectivelyEnabled, "enabled " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        void Capture(string name)
        {
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        }

        Border[] Groups() => stage.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is Stage.LyricGroup).ToArray();
        try
        {
            Click("Settings");
            Click("External display");
            Click("Output & CCLI");
            ComboBox? Picker() => stage.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Lines per slide");
            var picker = Picker()!;
            Check(picker.ItemCount == 6 && picker.SelectedIndex == 0, "six options default to whole verse");
            for (int limit = 1; limit <= 5; limit++)
            {
                picker.SelectedIndex = limit;
                var preview = stage.GetVisualDescendants().OfType<ProjectionSlide>().Single();
                Check(((TextBlock)preview.Children[0]).Text!.Replace("   ", "\n").Split('\n').Length == limit,
                    $"preview uses {limit} lyric lines");
            }

            picker.SelectedIndex = 2;
            var uniform = stage.GetVisualDescendants().OfType<CheckBox>().Single(b => AutomationProperties.GetName(b) == "Keep the same verse font size throughout each song");
            Check(uniform.IsChecked == false, "uniform sizing is opt-in");
            uniform.IsChecked = true;
            Capture("line-settings");
            Click("Save settings");
            Click("Control projector");
            Check(Groups().Length == 0 && screen.Lyrics!.Contains("Forever"), "whole song ignores group limit");
            Click("Enable verse selection");
            Check(DisplaySettings.Load(path).UniformVerseSize, "uniform verse size persists across sessions");
            Check(Groups().Length == 5 && screen.Blank && DisplaySettings.Load(path).LinesPerSlide == 2,
                "split each section separately and ignore chord-only rows");
            Click("Next section");
            Check(screen.Lyrics == "Morning light\nAcross the water", "first group contains two lyrics");
            Click("Next section");
            Check(screen.Lyrics == "Quiet streets\nBegin to sing", "advance within the same verse");
            Check(Groups()[0].Background == Avalonia.Media.Brushes.Transparent &&
                Groups()[1].Background != Avalonia.Media.Brushes.Transparent, "highlight follows the current group");
            Capture("line-groups");
            Click("Next section");
            Check(screen.Lyrics == "A new day", "short final group does not borrow chorus lyrics");
            Click("Next section");
            Check(screen.Lyrics == "We sing\nTogether", "next section starts at the first group");
            Click("Previous section");
            Check(screen.Lyrics == "A new day", "previous returns to final group");
            var target = Groups()[1];
            var point = target.TranslatePoint(new Point(12, 12), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(screen.Lyrics == "Quiet streets\nBegin to sing", "direct group tap projects only its lyrics");
            var cue = ProjectionCue.From(library.Last)! with
            {
                LineStart = 2,
                LineCount = 2
            };
            Check(new DisplaySettings().Slide(library.Last, library.Last, new("Leader", false, cue)).Lyrics == screen.Lyrics,
                "receiver uses the controller's range");
            Check(Picker() is { ItemCount: 6, SelectedIndex: 2 }, "toolbar reflects saved line count");
            Picker()!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Check(screen.Lyrics == "Morning light\nAcross the water\nQuiet streets" &&
                DisplaySettings.Load(path).LinesPerSlide == 3, "toolbar regroups around the current line and saves");
            Capture("verse-toolbar");
            Picker()!.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Check(screen.Lyrics == song.Chart.Sections[0].Lyrics && Groups().Length == 0, "restore whole verse from toolbar");
            Click("Project whole song");
            Check(Picker() == null, "hide line picker for whole song");
            Check(Groups().Length == 0 && screen.Lyrics!.Contains("Forever") && new Library(path).Songs[song.Id].Source == song.Source,
                "whole song restores the normal chart and leaves source untouched");
        }
        finally { window.Close(); }
    }

    private static void CheckSheetInput(string path)
    {
        var library = new Library(path);
        var last = library.Last.Items.Length - 1;
        library.Save(library.Last.Select(last), true);
        var display = new TestDisplay();
        display.Connect(true);
        new DisplaySettings("").Save(path);
        using var stage = new Stage(path, library) { TabletDisplay = display };
        var window = new Window { Content = stage, Width = 1450, Height = 810 };
        window.Show();
        // Avalonia.Headless exposes mouse helpers only. Drive the touch device
        // through the same raw input callback as the platform backend.
        using var device = (TouchDevice)Activator.CreateInstance(typeof(TouchDevice))!;
        var input = (Action<RawInputEventArgs>)typeof(Avalonia.Platform.ITopLevelImpl)
            .GetProperty("Input")!.GetValue(window.PlatformImpl)!;
        ulong time = 100;
        long id = 0;
        void Click(string name)
        {
            var button = stage.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        Point OnLyric(int? section = null)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // A song or mode change replaces the chart. Flush the frame so
            // hit testing sees the new lyrics before sending raw touches.
            using var frame = window.CaptureRenderedFrame();
            var sheet = stage.GetVisualDescendants().OfType<FittedChart>().Single();
            Control area = section is int i ? sheet.Children[i] : sheet;
            var words = area.GetVisualDescendants().OfType<ChordWord>();
            var word = words.OrderBy(w => Math.Abs(w.TranslatePoint(default, sheet)!.Value.X - sheet.Bounds.Width / 2)).First();
            var text = word.Children[0];
            return text.TranslatePoint(new Point(text.Bounds.Width / 2, text.Bounds.Height / 2), window)!.Value;
        }

        void Touch(RawPointerEventType kind, Point point)
        {
            input((RawTouchEventArgs)Activator.CreateInstance(typeof(RawTouchEventArgs),
                device, time += 16, window, kind, point, RawInputModifiers.None, id)!);
            Dispatcher.UIThread.RunJobs();
        }

        void Swipe(double dx, double dy, int expected)
        {
            var start = OnLyric();
            id++;
            Touch(RawPointerEventType.TouchBegin, start);
            Touch(RawPointerEventType.TouchUpdate, start + new Point(dx / 2, dy / 2));
            Check(library.Last.Index == expected, "one-finger swipe changes song before lift-off");
            Touch(RawPointerEventType.TouchUpdate, start + new Point(dx, dy));
            Touch(RawPointerEventType.TouchEnd, start + new Point(dx, dy));
        }

        try
        {
            Swipe(310, 10, last - 1);
            Check(library.Last.Index == last - 1, "touchscreen swipe right across lyrics leaves the last song");
            Swipe(-310, 5, last);
            Check(library.Last.Index == last, "touchscreen swipe left across lyrics advances one song");
            void TapVerse()
            {
                var point = OnLyric(1);
                id++;
                Touch(RawPointerEventType.TouchBegin, point);
                Touch(RawPointerEventType.TouchEnd, point);
            }

            TapVerse();
            Check(library.Last.Part == 0 && !display.Visible, "a lyric tap without control cannot select or project a verse");
            Click("Control projector");
            Check(display.Lyrics == new DisplaySettings().Slide(library.Last, null, null, true).Lyrics,
                "projector shows current whole song before any tap");
            TapVerse();
            Check(library.Last.Part == 0 && display.Lyrics == new DisplaySettings().Slide(library.Last, null, null, true).Lyrics,
                "a chart tap in whole-song mode projects all lyrics without selecting the tapped verse");
            Click("Enable verse selection");
            TapVerse();
            Check(library.Last.Part == 1 && display.Lyrics == library.Last.Section!.Lyrics, "one-finger tap projects a verse only in controller verse mode");
            var start = OnLyric(0);
            id++;
            Touch(RawPointerEventType.TouchBegin, start);
            Touch(RawPointerEventType.TouchUpdate, start + new Point(12, 95));
            Touch(RawPointerEventType.TouchEnd, start + new Point(12, 95));
            Check(library.Last.Index == last && library.Last.Part == 1, "vertical touch drag changes neither song nor verse");
            id++;
            Touch(RawPointerEventType.TouchBegin, start);
            Touch(RawPointerEventType.TouchUpdate, start + new Point(-95, 5));
            Touch(RawPointerEventType.TouchEnd, start + new Point(-95, 5));
            Check(library.Last.Index == last && library.Last.Part == 1, "swiping past the end cannot cue a verse");
            Swipe(160, 5, last - 1);
            Check(display.Blank, "swiping to a different song clears the projected verse");
            Swipe(-160, 5, last);
            Check(display.Blank, "swiping back does not restore the old verse");
            Click("Project whole song");
            Check(display.Lyrics == new DisplaySettings().Slide(library.Last, null, null, true).Lyrics,
                "switching to whole song while blank projects the current song");
            Click("Full screen");
            Swipe(160, -15, last - 1);
            Check(library.Last.Index == last - 1, "full screen whole song touch swipe changes exactly once");
            start = OnLyric();
            id++;
            Touch(RawPointerEventType.TouchBegin, start);
            Touch(RawPointerEventType.TouchEnd, start + new Point(-100, 6));
            Check(library.Last.Index == last, "quick touch swipe works with no intermediate motion event");
        }
        finally { window.Close(); }
    }
}
