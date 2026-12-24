using System.Diagnostics;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static void CheckLiveSelection(string path)
    {
        var library = new Library(path);
        var set = library.Last.Select(0);
        var screen = new TestDisplay();
        screen.Connect(true);
        new DisplaySettings("") { Style = new() { Outline = true, Shadow = true } }.Save(path);
        using var host = new Publisher(set, IPAddress.Loopback, approve: AllowTestJoin);
        var state = host.Local(new(null, 0, ControlProjector: true));
        using var stage = new Stage(path, library) { TabletDisplay = screen };
        var window = new Window { Content = stage, Width = 1340, Height = 790 };
        IEnumerable<Button> Buttons() => stage.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
        Button Find(string name) => Buttons().First(b => AutomationProperties.GetName(b) == name);
        void Click(string name)
        {
            Find(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        FittedChart Sheet() => stage.GetVisualDescendants().OfType<FittedChart>().Single();
        bool NoHighlight() => Sheet().Children.Cast<Border>().All(tile =>
            tile.BorderBrush is not Avalonia.Media.ISolidColorBrush { Color.A: 255 });
        Button[] Rows() => Buttons().Where(b => b.Classes.Contains("track")).ToArray();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        void Join(int port)
        {
            Click("Join");
            Click("Enter address");
            stage.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible).Text = $"127.0.0.1:{port}";
            Click("Request to join");
            Check(WaitUntil(() => Buttons().Any(b => AutomationProperties.GetName(b) == "Unfollow"), 4), "live follower joins");
        }

        try
        {
            Join(host.Port);
            bool VerseControlsOff() => NoHighlight() && !Find("Enable verse selection").IsEffectivelyEnabled &&
                !Buttons().Any(b => AutomationProperties.GetName(b) == "Next section");
            Check(VerseControlsOff(), "joining with another controller leaves verse selection disabled");
            var rows = Rows();
            var sheet = Sheet();
            var tiles = sheet.Children.Cast<Border>().ToArray();
            var steps = new List<double>();
            var cues = new List<double>();
            Control[]? layers = null;
            for (int i = 0; i < 12; i++)
            {
                bool slideOnly = i >= 6;
                var target = set.AtStep(1 - i % 2);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var lyrics = (TextBlock)screen.Slide!.Children[0];
                void Updated(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs args)
                {
                    if (args.Property == TextBlock.TextProperty && lyrics.Text == target.Section!.Lyrics)
                    {
                        timeout.Cancel();
                    }
                }

                lyrics.PropertyChanged += Updated;
                var timer = Stopwatch.StartNew();
                state = host.Local(new(null, state.Version, Live: true, Select: slideOnly ? null : Selection.From(target),
                    Cue: ProjectionCue.From(target)));
                if (state.Error != null || state.List != null)
                {
                    throw new Exception("Expected only a live selection");
                }

                Dispatcher.UIThread.MainLoop(timeout.Token);
                lyrics.PropertyChanged -= Updated;
                (slideOnly ? cues : steps).Add(timer.Elapsed.TotalMilliseconds);
                if (screen.Lyrics != target.Section!.Lyrics)
                {
                    throw new Exception("Missed projection cue");
                }

                layers ??= screen.Slide!.Children.ToArray();
                if (Sheet() != sheet || !tiles.SequenceEqual(sheet.Children) || !rows.SequenceEqual(Rows()) ||
                    !layers.SequenceEqual(screen.Slide!.Children) || !VerseControlsOff())
                {
                    throw new Exception("Remote cue rebuilt the display or enabled local verse selection");
                }
            }

            Check(true, "leader and projector clicks reuse the song, playlist and slide controls without local verse highlights");
            foreach (var (label, times) in new[] { ("leader", steps), ("projector", cues) })
            {
                double median = times.Order().ElementAt(times.Count / 2);
                Check(median < 200, $"{label} latency on loopback, upper median {median:F1} ms, max {times.Max():F1} ms");
            }

            // Even a stale invocation of the disabled toggle must be harmless.
            Click("Enable verse selection");
            Check(VerseControlsOff() && screen.Lyrics == set.Section!.Lyrics,
                "a follower cannot enable verse selection or change the remote projector");
            state = host.Local(new(null, state.Version, Live: true, Select: Selection.From(set.AtStep(1)), Cue: ProjectionCue.From(set.AtStep(1))));
            Check(WaitUntil(() => stage.GroupVersion == state.Version && screen.Lyrics == set.AtStep(1).Section!.Lyrics, 3) &&
                NoHighlight(), "leader verse changes leave the follower's whole-song sheet unselected");
            state = host.Local(new(null, state.Version, Live: true, Cue: ProjectionCue.From(set, true)));
            var projected = new DisplaySettings().Slide(set, null, null, true).Lyrics;
            Check(WaitUntil(() => screen.Lyrics == projected, 3), "remote full lyrics reach the display");
            Check(VerseControlsOff() && screen.Lyrics == projected &&
                host.Local(new(null, 0)).Projector is { Controller: "Publisher", Cue.WholeSong: true },
                "a remote whole-song cue keeps local verse selection off");
            state = host.Local(new(null, state.Version, Live: true, Select: Selection.From(set.Select(1)), Cue: ProjectionCue.From(set)));
            Check(WaitUntil(() => rows[1].Classes.Contains("current"), 3) && !rows[0].Classes.Contains("current") &&
                Rows().SequenceEqual(rows) && Sheet() != sheet, "new song keeps the original playlist rows");
            Click("Unfollow");
            var browsing = Sheet();
            var groupTitle = Find("Group details").GetVisualDescendants().OfType<TextBlock>().Single();
            Check(groupTitle.Text == set.Items[1].Song.Chart.Title, "browsing starts with the leader's current song title");
            state = host.Local(new(null, state.Version, Live: true, Select: Selection.From(set)));
            Check(WaitUntil(() => screen.Blank && groupTitle.Text == set.Current!.Song.Chart.Title, 3) &&
                browsing == Sheet() && rows[1].Classes.Contains("current"),
                "unfollow updates the leader title in place without moving the local selection");
            Click("Follow");
            Check(rows[0].Classes.Contains("current") && rows.SequenceEqual(Rows()), "following resumes in place");
            Click("Next song");
            Check(Find("Unfollow") is Avalonia.Controls.Primitives.ToggleButton { IsChecked: true } &&
                rows[1].Classes.Contains("current"), "local browsing keeps Follow checked");
            state = host.Local(new(null, state.Version, Live: true, Select: Selection.From(set.AtStep(1))));
            Check(WaitUntil(() => rows[0].Classes.Contains("current") && VerseControlsOff(), 3),
                "the next leader cue restores the live song without selecting a verse");
            Click("Take lead");
            Check(WaitUntil(() => Buttons().Any(b => AutomationProperties.GetName(b) == "Release lead"), 3), "joined musician takes lead");
            Check(Find("Follow") is Avalonia.Controls.Primitives.ToggleButton { IsChecked: false, IsEnabled: false },
                "taking the lead switches Follow off");
            Check(host.Local(new(null, 0)).List?.Part == 1 && VerseControlsOff(),
                "taking the lead alone cannot enable verse selection");
            Click("Control projector");
            Check(WaitUntil(() => Find("Enable verse selection").IsEffectivelyEnabled && stage.ExchangeIdle, 3) &&
                NoHighlight() && screen.Lyrics == projected && host.Local(new(null, 0)).Projector?.Cue?.WholeSong == true,
                "leader immediately projects the current song without highlighting a verse");
            Click("Enable verse selection");
            Click("Previous section");
            Check(WaitUntil(() => stage.ExchangeIdle && host.Local(new(null, 0)).List?.Part == 0, 3),
                "a leader with projector control can select a verse");
            var leadingSheet = Sheet();
            Click("Next section");
            Click("Previous section");
            Click("Next section");
            Click("Previous section");
            bool Settled()
            {
                var current = host.Local(new(null, 0));
                return stage.ExchangeIdle && current.Version >= state.Version + 2 && current.List?.Part == 0 &&
                    leadingSheet == Sheet() && !Find("Previous section").IsEnabled;
            }

            bool settled = WaitUntil(Settled, 3);
            if (!settled)
            {
                var result = host.Local(new(null, 0));
                Console.WriteLine($"Leader burst v{state.Version} to v{result.Version} part {result.List?.Part}, same sheet {leadingSheet == Sheet()}, previous enabled {Find("Previous section").IsEnabled}");
            }

            Check(settled,
                "rapid leader clicks settle on the last verse without reverting the chart");
            Click("Next song");
            Check(screen.Blank && NoHighlight() && WaitUntil(() => stage.ExchangeIdle &&
                host.Local(new(null, 0)) is { List.Index: 1, Projector: { Controller: not null, Cue: null } }, 3),
                "a leader who controls projection changes song without projecting its first verse");
            Click("Chorus");
            Check(WaitUntil(() => stage.ExchangeIdle && screen.Lyrics == set.Select(1).AtStep(1).Section!.Lyrics, 3),
                "an explicit verse starts projection again after a leader song change");
            Click("Previous song");
            Check(WaitUntil(() => stage.ExchangeIdle && screen.Blank && NoHighlight() &&
                host.Local(new(null, 0)).Projector?.Cue == null, 3), "going back also waits for a fresh verse");
            Click(set.Section!.Label);
            Check(WaitUntil(() => stage.ExchangeIdle && screen.Lyrics == set.Section.Lyrics, 3),
                "the first verse goes live only when explicitly selected");
            using var controller = new Peer();
            var join = controller.Join("127.0.0.1", host.Port, host.Fingerprint);
            Check(WaitUntil(() => join.IsCompleted, 4) && join.Result.List != null, "independent projector controller joins");
            var claim = controller.Exchange(new(null, join.Result.Version, ControlProjector: true));
            Check(WaitUntil(() => claim.IsCompleted && screen.Blank && VerseControlsOff(), 3) && claim.Result.Projector?.Mine == true,
                "a takeover immediately removes verse controls and highlights from the former controller");
            var timerRemote = Stopwatch.StartNew();
            var command = controller.Exchange(new(null, join.Result.Version, Cue: ProjectionCue.From(set.AtStep(1))));
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            {
                var label = (TextBlock)screen.Slide!.Children[0];
                void OnText(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
                {
                    if (e.Property == TextBlock.TextProperty && label.Text == set.AtStep(1).Section!.Lyrics)
                    {
                        timeout.Cancel();
                    }
                }

                label.PropertyChanged += OnText;
                Dispatcher.UIThread.MainLoop(timeout.Token);
                label.PropertyChanged -= OnText;
            }

            timerRemote.Stop();
            Check(WaitUntil(() => command.IsCompleted, 3) && command.Result.Error == null &&
                screen.Lyrics == set.AtStep(1).Section!.Lyrics && VerseControlsOff(),
                $"remote controller via publisher to separate display, loopback latency {timerRemote.Elapsed.TotalMilliseconds:F1} ms");
            // Transfer leadership before dispatching the wake. The outgoing
            // leader still has the old version when these last clicks are sent.
            Check(WaitUntil(() => stage.ExchangeIdle, 3), "ready for a simultaneous handoff and song click");
            var takeover = host.Local(new(null, 0));
            var handoff = host.Local(new(null, takeover.Version, Take: true, Select: Selection.From(takeover.List!.Select(1))));
            Find("Next song").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find("Previous song").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(WaitUntil(() => stage.ExchangeIdle && stage.GroupVersion == handoff.Version &&
                Buttons().Any(b => AutomationProperties.GetName(b) == "Take lead"), 3) &&
                Find("Unfollow") is Avalonia.Controls.Primitives.ToggleButton { IsChecked: true, IsEffectivelyEnabled: true } &&
                Rows()[1].Classes.Contains("current") && !Buttons().Any(b => AutomationProperties.GetName(b) == "Close") &&
                host.Local(new(null, 0)).List?.Index == 1 &&
                screen.Lyrics == set.AtStep(1).Section!.Lyrics,
                "handoff follows the new leader without a stale click popup or projector takeover");
            host.Local(new(null, handoff.Version, Select: Selection.From(takeover.List)));
            Check(WaitUntil(() => Rows()[0].Classes.Contains("current"), 3), "former leader follows subsequent song changes");
            Click("Unfollow");
            var active = host.Local(new(null, 0)).List!.Current!.RowId;
            Click("Next song");
            Click("Move up");
            Check(WaitUntil(() => stage.ExchangeIdle && host.Local(new(null, 0)).List?.Index == 1, 3) &&
                host.Local(new(null, 0)).List?.Current?.RowId == active && Rows()[0].Classes.Contains("current"),
                "guest moves a song across the live row without changing the leader's selection");
            Click("Remove song");
            Check(WaitUntil(() => stage.ExchangeIdle && Rows().Length == 2, 3) &&
                host.Local(new(null, 0)).List?.Current?.RowId == active, "guest removes a different row without taking lead");
            Click("Add song");
            var search = stage.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Search songs");
            var title = set.Items[1].Song.Chart.Title;
            search.Text = title;
            Dispatcher.UIThread.RunJobs();
            var results = stage.GetVisualDescendants().OfType<ListBox>().Single(b => AutomationProperties.GetName(b) == "Song results");
            var row = results.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == title);
            var point = row.TranslatePoint(new Avalonia.Point(8, 8), window)!.Value;
            window.MouseMove(point);
            for (int tap = 0; tap < 2; tap++)
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            Check(WaitUntil(() => stage.ExchangeIdle && Rows().Length == 3 && string.IsNullOrEmpty(search.Text), 3) &&
                search.IsEffectivelyVisible && search.IsFocused, "double-click adds one row, clears the query and focuses search");
            search.Text = title;
            Dispatcher.UIThread.RunJobs();
            Click("Add");
            Check(WaitUntil(() => stage.ExchangeIdle && Rows().Length == 4 && string.IsNullOrEmpty(search.Text), 3) &&
                search.IsFocused && stage.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Added 2   •   " + title),
                "the Add button keeps the same dialog open and clears the next search");
            Click("Close");
            var changed = host.Local(new(null, 0)).List!;
            Check(changed.Current?.RowId == active && changed.Items[2].Song.Id == changed.Items[3].Song.Id &&
                changed.Items[2].RowId != changed.Items[3].RowId, "repeated songs have separate live row identities");
            Click("Follow");
            Click("Remove song");
            Check(WaitUntil(() => stage.ExchangeIdle && Rows().Length == 3, 3) &&
                host.Local(new(null, 0)).List is { Held: { } held, Part: 0 } && held.RowId == active &&
                screen.Lyrics == set.AtStep(1).Section!.Lyrics && !Rows().Any(b => b.Classes.Contains("current")),
                "removing the live song holds the leader's chart and separate projector cue");
            var heldState = host.Local(new(null, 0));
            host.Local(new(null, heldState.Version, Select: Selection.From(heldState.List!.Select(0))));
            Check(WaitUntil(() => Rows()[0].Classes.Contains("current"), 3) && host.Local(new(null, 0)).List!.Held == null,
                "selecting another song finishes the removed live chart");
            Click("Leave");
            using (var temporary = new Publisher(set, IPAddress.Loopback, approve: AllowTestJoin))
            {
                Join(temporary.Port);
                Reply Status() => temporary.Local(new(null, 0));
                void Lead(Playlist target)
                {
                    var reply = temporary.Local(new(null, Status().Version, Live: true, Select: Selection.From(target)));
                    if (reply.Error != null || !WaitUntil(() => stage.GroupVersion == reply.Version && stage.ExchangeIdle, 3))
                    {
                        throw new Exception("Controller missed the leader's selection");
                    }
                }

                bool Projecting(Playlist target, bool whole = false)
                {
                    var status = Status();
                    var expected = new DisplaySettings().Slide(target, null, null, whole);
                    var remote = new DisplaySettings().Slide(set, status.List, status.Projector);
                    return stage.ExchangeIdle && status.Projector?.Cue?.WholeSong == whole &&
                        remote.Lyrics == expected.Lyrics && screen.Lyrics == expected.Lyrics;
                }

                bool Blank() => stage.ExchangeIdle && Status().Projector is { Controller: not null, Cue: null } &&
                    screen.Blank && NoHighlight();
                Click("Control projector");
                Check(WaitUntil(() => Projecting(set, true) && NoHighlight(), 3), "taking control while following projects the whole song without selecting a verse");
                Click("Enable verse selection");
                Check(WaitUntil(Blank, 3), "enabling verse selection waits for an explicit choice");
                Click("Chorus");
                Check(WaitUntil(() => Projecting(set.AtStep(1)), 3), "controller selects a verse before the song changes");
                var second = set.Select(1);
                Lead(second.AtStep(1));
                Check(WaitUntil(() => Rows()[1].Classes.Contains("current") && Blank(), 3),
                    "follow changes songs and blanks both local and network projection until a verse is chosen");
                foreach (int index in new[] { 2, 0, 1, 1 })
                {
                    Rows()[index].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(screen.Blank && NoHighlight() && WaitUntil(() => Rows()[index].Classes.Contains("current") && Blank(), 3),
                        $"clicking playlist row {index + 1} after a followed change keeps all screens blank");
                }

                Lead(second);
                Check(WaitUntil(() => stage.ExchangeIdle && Blank(), 3), "the leader cannot select a verse on a waiting projector");
                Click("Chorus");
                Check(WaitUntil(() => Projecting(second.AtStep(1)), 3), "a manual verse goes live after a followed song change");
                Lead(second.AtStep(1));
                Lead(second);
                Check(WaitUntil(() => Projecting(second.AtStep(1)) && Find("Previous section").IsEnabled, 3),
                    "the controller retains their verse on same-song leader changes");
                Click("Project whole song");
                Check(WaitUntil(() => Projecting(second, true), 3), "controller enters whole-song mode");
                Lead(set.AtStep(2));
                Check(WaitUntil(() => Rows()[0].Classes.Contains("current") && Projecting(set, true) && NoHighlight(), 3),
                    "whole song follows the leader immediately on local and network projection");
                Click("Unfollow");
                Lead(second);
                Check(WaitUntil(() => Projecting(set, true), 3), "unfollowing leaves the projected song alone");
                Click("Follow");
                Check(WaitUntil(() => Rows()[1].Classes.Contains("current") && Projecting(second, true), 3),
                    "enabling Follow projects the leader's full song immediately");
                Click("Enable verse selection");
                Check(WaitUntil(Blank, 3), "returning from an automatically projected song waits for a verse");
                Click("Project whole song");
                Check(WaitUntil(() => Projecting(second, true), 3), "switching from blank to whole song projects the followed song");
                Click("Enable verse selection");
                Click("Verse");
                Check(WaitUntil(() => Projecting(second), 3), "first verse can be selected after automatic whole-song projection");
                Click("Unfollow");
                Lead(set);
                Click("Follow");
                Check(WaitUntil(() => Rows()[0].Classes.Contains("current") && Blank(), 3),
                    "enabling Follow on a different song clears the previous verse");
            }

            Check(WaitUntil(() => Buttons().Any(b => AutomationProperties.GetName(b) == "Join" && b.IsEffectivelyEnabled), 5)
                && Find("Publish").IsEffectivelyEnabled && !Buttons().Any(b => AutomationProperties.GetName(b) == "Close")
                && stage.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Play together"),
                "publisher disconnect restores Play together without a popup");
        }
        finally { window.Close(); }
    }
}
