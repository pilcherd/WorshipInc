using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static Task<bool> AllowTestJoin(JoinRequest request, CancellationToken token) => Task.FromResult(true);

    private static void Check(bool ok, string label)
    {
        if (!ok)
        {
            throw new Exception("Failed: " + label);
        }

        Console.WriteLine("PASS " + label);
    }

    [STAThread]
    public static void Main(string[] args)
    {
        AppContext.SetSwitch("WorshipInc.TestDiscovery", true);
        if (args is ["--firewall", var exe])
        {
            var result = SharingFirewall.Inspect(Path.GetFullPath(exe)).GetAwaiter().GetResult();
            Console.WriteLine(result.Message);
            return;
        }

        if (args.Contains("--projector"))
        {
            NativeProjection();
            return;
        }

        var path = Directory.CreateTempSubdirectory("worship-test-");
        try
        {
            Test(path.FullName).GetAwaiter().GetResult();
            PlaylistChecks(Path.Combine(path.FullName, "saved-lists")).GetAwaiter().GetResult();
            CloudChecks(path.FullName).GetAwaiter().GetResult();
            LocalChecks(Path.Combine(path.FullName, "local-sync")).GetAwaiter().GetResult();
            if (args.Contains("--legacy"))
            {
                var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorshipInc", "Database");
                var target = Path.Combine(path.FullName, "import");
                var first = new Library(target, source);
                Console.WriteLine($"Imported {first.Songs.Count} songs, {first.Last.Items.Length} entries, selected #{first.Last.Index + 1}");
                Console.WriteLine("Playlist keys " + string.Join(", ", first.Last.Items.Select(e => new Tuning(e.Shift).Concert(e.Song.Chart.Key))));
                if (first.Warning != null)
                {
                    Console.WriteLine(first.Warning);
                }

                Check(first.Songs.Count > 0 && first.Warning == null, "imported all active songs");
                CheckLargeLibrary(first, Path.Combine(path.FullName, "local-receiver")).GetAwaiter().GetResult();
            }

            if (args.Contains("--discovery"))
            {
                Discover().GetAwaiter().GetResult();
            }

            int chart = Array.IndexOf(args, "--chart");
            Preview(Path.Combine(path.FullName, "view"), args.Contains("--discovery"),
                args.Contains("--legacy") ? Path.Combine(path.FullName, "import") : null,
                chart >= 0 ? args[chart + 1] : null);
        }
        finally { path.Delete(true); }
    }

    private static async Task Test(string folder)
    {
        CheckSongTools(folder);
        const string executable = @"C:\Worship Inc\WorshipInc.exe";
        var firewall = SharingFirewall.Evaluate(executable, "192.168.10.0/24", "Private", "Missing");
        Check(firewall.Registration is { Verb: "runas" } rule &&
              rule.ArgumentList.Contains("program=" + executable) && rule.ArgumentList.Contains("profile=Private") &&
              rule.ArgumentList.Contains("remoteip=192.168.10.0/24") && rule.ArgumentList.Contains("protocol=TCP") &&
              rule.ArgumentList.Contains("dir=in"), "firewall registration targets just this executable, subnet and profile");
        Check(new[] { "Ready", "Blocked", "Managed", "Unknown" }.All(state =>
            SharingFirewall.Evaluate(executable, "192.168.10.0/24", "Public", state).Registration == null),
            "skip elevation for existing permissions, explicit blocks and managed or unknown firewall policy");
        CheckTuning();
        var section = new Section("Verse", ["[C]First * ", "[G]", "[Am]second* [F]", "third", "Next line*"]);
        Check(section.Lyrics == "First\nsecond\nthird\nNext line" &&
            section.DisplayLines().SequenceEqual(["[C]First", "[G]", "[Am]second[F]", "third", "Next line"]) &&
            section.Lines[0] == "[C]First * ", "ignore legacy join markers, retain chord order and preserve the source");
        Check(new Section("Verse", ["a*b", "c"]).Lyrics == "a*b\nc", "keep asterisks inside words");
        var split = Chart.Parse("{title: Test}\n{sov: Verse}\n[A]End*\n{eov}\n{soc: Chorus}\n[B]Start\n{eoc}");
        Check(split.Sections[0].Lyrics == "End" && split.Sections[1].Lyrics == "Start", "never join across sections");
        var frame = new Size(16, 40);
        var desktop = App.StartupBounds(new PixelRect(0, 0, 2880, 1704), 2, frame);
        Check(desktop.Client == new Size(1320, 780) && desktop.Position == new PixelPoint(104, 32),
            "scaled window leaves room for the title bar and taskbar");
        var small = App.StartupBounds(new PixelRect(-1280, 60, 1280, 660), 1.25, frame);
        Check(small.Position == new PixelPoint(-1260, 80) && small.Client == new Size(976, 456),
            "fit a smaller secondary display with a top taskbar and negative origin");
        var large = App.StartupBounds(new PixelRect(0, 0, 1920, 1040), 1, frame);
        Check(large.Client == new Size(1320, 860) && large.Position == new PixelPoint(292, 70),
            "center the preferred window size on a larger desktop");
        var library = new Library(folder);
        var initial = library.Last;
        var song = initial.Items[0].Song;
        var draft = new ChordLine(" [G/B]One [A][Bm7]two [D] ");
        Check(draft.Serialize() == " [G/B]One [A][Bm7]two [D] ", "preserve adjacent chords and whitespace");
        draft.Edit(" With One two  ");
        Check(draft.Serialize() == " With [G/B]One [A][Bm7]two [D] ", "chords follow edited syllables");
        draft.Marks[0].Offset = 12;
        Check(draft.Serialize() == " With One [A][Bm7]tw[G/B]o [D] ", "reorder anchors by position");
        Check(draft.Serialize(until: 10) == " With One " && draft.Serialize(10) == "[A][Bm7]tw[G/B]o [D] ", "split line at chord");
        Check(new ChordLine("é👋🏼e\u0301").Stops.SequenceEqual([0, 1, 5, 7]), "never split a grapheme");
        Check(new Tuning(0, 2).Shape("A/C#", "A") == "G/B", "A with capo 2 uses G shapes, including bass");
        Check(new Tuning(2, 0).Shape("F#m7/B", "A") == "G#m7/C#", "transpose slash chords");
        Check(new Tuning(-1, 0).Shape("Bm7", "G") == "Bbm7", "flat spelling");
        var playlist = initial.Add(song).Transpose(2).Move(-1) with
        {
            Part = 1
        };
        Check(playlist.Index == 2 && playlist.Items[0].Shift == 2 && song.Chart.Key == "A", "reorder and shared key leave source intact");
        var player = new Musician();
        player.Adjust(playlist.Current!, 2);
        Check(player.For(playlist.Items[0]).Capo == 2 && new Musician().For(playlist.Current!).Capo == 0, "session-only per-song capo");
        library.Save(playlist, false);
        var restart = new Library(folder);
        Check(restart.Last.Current!.Shift == 2 && restart.Last.Section!.Label == "Chorus" && !restart.Chords, "restart selection, key, section and chord visibility");
        Check(playlist.Remove().Items.Length == 3, "remove occurrence");
        library.Save(new([]), true);
        Check(new Library(folder).Last.Items.Length == 0, "cleared playlist stays empty");
        var xml = LegacySong.FromXml("""
            <Song><SongName>Example</SongName><OriginalKey>D</OriginalKey><Sections>
              <SongSection><Header>Verse</Header><SongLine><Lyrics>Daylight</Lyrics>
                <Chord><Position>3</Position><Value>D</Value></Chord></SongLine></SongSection>
              <SongSection><Header>Chorus</Header><SongLine><Lyrics>Sing</Lyrics></SongLine></SongSection>
              <SongSection><Header>Verse</Header><SongLine><Lyrics>Evening</Lyrics></SongLine></SongSection>
              <SongSection><Header>Chorus</Header><SongLine><Lyrics>Sing</Lyrics></SongLine></SongSection>
            </Sections></Song>
            """);
        Check(xml.Chart.Sections.Length == 4 && xml.Chart.Sections[2].Label == "Verse 2" &&
            xml.Chart.Sections[0].Lines[0] == "Day[D]light", "Legacy XML conversion");
        var imported = LegacySong.FromXml("""
            <Song><SongName>Example</SongName><SongArtist>Writer</SongArtist><OriginalKey>G</OriginalKey>
              <SongSection><Header>3</Header><SongLine><Lyrics>Hi all</Lyrics>
                <Chord><Position>3</Position><Value>D</Value></Chord>
                <Chord><Position>0</Position><Value>G</Value></Chord>
                <Chord><Position>8</Position><Value>C</Value></Chord>
              </SongLine></SongSection>
            </Song>
            """);
        Check(imported.Source.Contains("{author: Writer}") && imported.Chart.Sections.Single().Label == "Chorus" &&
            imported.Chart.Sections[0].Lines.Single() == "[G]Hi [D]all  [C]" &&
            imported.Chart.Sections[0].Lyrics == "Hi all", "Legacy conversion, unsorted and trailing chords, projection");

        var wifi = new LanAddress("Wi-Fi", IPAddress.Parse("192.168.10.20"), 24);
        Check(Stage.NetworkHint("192.168.20.200:50001", [wifi]).Contains("outside") &&
              !Stage.NetworkHint("192.168.10.200:50002", [wifi]).Contains("outside") &&
              !Stage.NetworkHint("127.0.0.1:12345", [wifi]).Contains("outside"),
              "distinguish a publisher on a different network from local and loopback addresses");
        Check((wifi with
        {
            Prefix = 16
        }).Contains(IPAddress.Parse("192.168.20.200")) &&
              !(wifi with
              {
                  Prefix = 25
              }).Contains(IPAddress.Parse("192.168.10.200")),
              "use the adapter subnet mask for publisher hints");
        using var server = new Publisher(initial, IPAddress.Loopback, approve: AllowTestJoin);
        using var one = new Peer();
        using var two = new Peer();
        Check(server.Local(new(null, 0)) is { Leading: true, Leader: "Publisher", Projector.Controller: null },
            "sharing starts with the publisher leading and no projector controller");
        bool requested = false;
        var first = await one.Join("127.0.0.1", server.Port, server.Fingerprint, awaitingApproval: () => requested = true);
        Check(requested, "join reports approval stage after connecting and sending the request");
        await two.Join("127.0.0.1", server.Port, server.Fingerprint);
        Check(first.List?.Items.Length == 3 && !first.Leading && first.Leader == "Publisher", "join shared list following the publisher");
        var taken = await one.Exchange(new(null, first.Version, true));
        Check(taken.Leading && !server.Local(new(null, first.Version)).Leading, "take lead");
        var stale = server.Local(new(null, first.Version, Edit: initial));
        Check(stale.Error != null, "reject stale edits");
        var edited = await one.Exchange(new(null, taken.Version, Edit: playlist));
        var received = await two.Exchange(new(null, first.Version));
        Check(received.List?.Current?.Shift == 2 && received.List.Part == 1 && !received.Leading, "second peer receives key and section");
        Check((await two.Exchange(new(null, edited.Version))).List == null, "unchanged polls omit charts");
        var current = playlist.Current!.Song;
        var arranged = new Song(current.Id, SongSequence.Write(current.Source, current.Chart.Sections.Length, [1, 0, 1]));
        var live = playlist.Replace(arranged).AtStep(2);
        var sent = await one.Exchange(new(null, edited.Version, Edit: live));
        var synced = await two.Exchange(new(null, edited.Version));
        Check(sent.Error == null && synced.List is { Position: 2, Part: 1 } && synced.List.AtStep(1).Part == 0,
            "followers track the same repeat in the song sequence");
        var restored = await one.Exchange(new(null, sent.Version, Edit: playlist));
        await CheckRemoteProjection(server, one, two, restored.Version, playlist);
        one.Dispose();
        for (int i = 0; i < 40 && server.Local(new(null, 0)).Leader != ""; i++)
        {
            await Task.Delay(25);
        }

        Check(server.Local(new(null, 0)).Leader == "", "disconnect leaves leadership open");
    }

    private static async Task Discover()
    {
        var networks = LanAddress.Current();
        using var host = new Publisher(new Playlist([]), approve: (request, _) =>
            Task.FromResult(networks.Any(lan => lan.Address.ToString() == request.Address)));
        using var browse = Discovery.Create();
        using var announce = Discovery.Create();
        var found = new TaskCompletionSource<Room>(TaskCreationOptions.RunContinuationsAsynchronously);
        browse.Failed += Console.WriteLine;
        announce.Failed += Console.WriteLine;
        var name = $"Worship Inc {Environment.ProcessId}-{host.Fingerprint}";
        browse.Found += room => { Console.WriteLine($"{room.Name} {room.Host}:{room.Port}"); if (room.Name == name) { found.TrySetResult(room); } };
        browse.Browse();
        announce.Publish(name, host.Port);
        var room = await found.Task.WaitAsync(TimeSpan.FromSeconds(12));
        Check(room.Port == host.Port && room.Fingerprint == host.Fingerprint, "native discovery");
        if (OperatingSystem.IsWindows() && networks is [var lan])
        {
            Check(room.Host == lan.Address.ToString(), "Bonjour advertises the local adapter");
            using var guest = new Peer();
            var reply = await guest.Join(room.Host, room.Port, room.Fingerprint);
            Check(reply.List != null, "join a test publisher at the discovered LAN address over TLS");
        }
    }

    private static void CheckChartFit(Window window, string label)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        var page = window.GetVisualDescendants().OfType<FittedChart>().Single();
        var footer = window.GetVisualDescendants().OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == "Raise my capo");
        var area = page.Bounds;
        var tiles = page.Children.Select(section =>
        {
            var start = section.TranslatePoint(default, page)!.Value;
            var end = section.TranslatePoint(new Point(section.Bounds.Width, section.Bounds.Height), page)!.Value;
            return new Rect(start, end);
        }).ToList();
        Check(tiles.Count > 0 && tiles.All(r => r.Width > 0 && r.Height > 0 && r.Top >= 0 && r.Left >= 0 &&
                r.Right <= area.Width && r.Bottom <= area.Height) &&
            tiles.Select((a, i) => tiles.Skip(i + 1).All(b => !a.Intersects(b))).All(ok => ok) &&
            page.TranslatePoint(new Point(0, area.Height), window)!.Value.Y < footer.TranslatePoint(default, window)!.Value.Y,
            label);
        Console.WriteLine($"Chart {area.Size} • {tiles.Count} sections • {tiles.Select(t => t.X).Distinct().Count()} columns • {tiles[0].Width / page.Children[0].Bounds.Width:P0}");
    }

    private static void CheckSharingRedraws(string path)
    {
        var library = new Library(path);
        for (int i = 0; i < 150; i++)
        {
            library.Store(new Song(Guid.NewGuid(), $"{{title: Extra {i}}}\n[G]Test"));
        }

        using var stage = new Stage(path, library);
        var window = new Window { Content = stage, Width = 1300, Height = 780 };
        Button ButtonNamed(string name) => window.GetVisualDescendants().OfType<Button>()
            .First(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);
        void Click(string name)
        {
            ButtonNamed(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Click("Add song");
            var results = stage.GetVisualDescendants().OfType<ListBox>().Single(b => AutomationProperties.GetName(b) == "Song results");
            var search = stage.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Search songs");
            Check(results.ItemCount == library.Songs.Count && results.GetVisualDescendants().OfType<ListBoxItem>().Count() < 40,
                "continuous search exposes all songs and only creates visible rows");
            results.ScrollIntoView(results.ItemCount - 1);
            Dispatcher.UIThread.RunJobs();
            Check(results.ContainerFromIndex(results.ItemCount - 1) != null, "scroll directly to the final library song");
            search.Text = "Extra 149";
            Dispatcher.UIThread.RunJobs();
            Check(results.ItemCount == 1 && results.ContainerFromIndex(0) != null, "search from the bottom resets the scroll position");
            Click("Close");
            Click("Publish");
            Check(stage.PublisherPort != null && new ApprovedDevices(path).Mode == PublishMode.Playlist &&
                !window.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Close"),
                "Publish immediately starts a playlist-only session by default without a dialog");
            Click("Stop sharing");
            Click("Settings");
            Click("Publishing");
            Click("Playlist + local library");
            Click("Close");
            Check(stage.PublisherPort == null && new ApprovedDevices(path).Mode == PublishMode.Everything,
                "publishing preferences persist without starting a session");
            for (int pass = 0; pass < 2; pass++)
            {
                Click("Publish");
                var songButton = ButtonNamed(library.Last.Current!.Song.Chart.Title);
                var sheet = stage.GetVisualDescendants().OfType<FittedChart>().Single();
                Click("Group details");
                string status = $"Local library • {library.Songs.Count} songs";
                bool Complete() => stage.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == status);
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!Complete() && DateTime.UtcNow < deadline)
                {
                    using var tick = new CancellationTokenSource(40);
                    Dispatcher.UIThread.MainLoop(tick.Token);
                }

                Check(Complete() && songButton == ButtonNamed(library.Last.Current.Song.Chart.Title) &&
                    sheet == stage.GetVisualDescendants().OfType<FittedChart>().Single(),
                    $"sharing pass {pass + 1} syncs {library.Songs.Count} songs without rebuilding the playlist or sheet");
                if (pass == 0 && OperatingSystem.IsWindows() && LanAddress.Current() is [var lan])
                {
                    bool Shows(string value) => stage.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == value);
                    var port = stage.PublisherPort!.Value;
                    stage.ResumePublishing();
                    stage.ResumePublishing();
                    Check(WaitUntil(() => Shows("Reconnecting…"), 3), "wake changes the status while Bonjour is unavailable");
                    using var browser = Discovery.Create();
                    var found = new TaskCompletionSource<Room>(TaskCreationOptions.RunContinuationsAsynchronously);
                    browser.Found += r => { if (r.Port == port && r.Host == lan.Address.ToString()) { found.TrySetResult(r); } };
                    browser.Browse();
                    Check(WaitUntil(() => Shows("You’re leading") && found.Task.IsCompleted, 16) &&
                        stage.PublisherPort == port && songButton == ButtonNamed(library.Last.Current.Song.Chart.Title) &&
                        sheet == stage.GetVisualDescendants().OfType<FittedChart>().Single(),
                        "discover the actual publisher after simulated wake without rebuilding the song or changing ports");
                }

                Click("Close");
                Click("Stop sharing");
            }
        }
        finally { window.Close(); }
    }

    private static void Preview(string path, bool network, string? imported, string? chartFile)
    {
        AppBuilder.Configure<App>().WithInterFont().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false
        }).SetupWithoutStarting();
        foreach (bool guest in new[] { false, true })
        {
            var startup = App.CreateDesktopWindow(guest);
            startup.Show();
            Dispatcher.UIThread.RunJobs();
            Check(startup.WindowState == WindowState.Maximized, $"{startup.Title} starts maximized");
            startup.Close();
        }

        CheckAdvertisementRecovery();
        CheckVerseGroups(Path.Combine(path, "verse-groups"));
        CheckSheetInput(Path.Combine(path, "sheet-input"));
        CheckChordWrapping(Path.Combine(path, "word-wrap"));
        if (chartFile != null)
        {
            CheckSongFile(Path.Combine(path, "song-file"), chartFile);
        }

        if (OperatingSystem.IsWindows())
        {
            CheckScreenAwake(Path.Combine(path, "awake"));
        }

        if (network)
        {
            CheckLiveBrowser(Path.Combine(path, "live-browser"));
        }

        if (network)
        {
            CheckLiveSelection(Path.Combine(path, "live-selection"));
        }

        if (network)
        {
            CheckRememberedDevices(Path.Combine(path, "remembered"));
        }

        if (network)
        {
            CheckSharingRedraws(Path.Combine(path, "sharing-refresh"));
        }

        CheckTablet(Path.Combine(path, "tablet"), network);
        CheckProjectionSlides();
        CheckVariableColumns(Path.Combine(path, "layout"));
        if (imported != null)
        {
            var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorshipInc", "Database");
            var reopened = new Library(imported, source);
            using var real = new Stage(imported, reopened);
            var demo = new Window { Content = real, Width = 1350, Height = 810 };
            demo.Show();
            Dispatcher.UIThread.RunJobs();
            using var capture = demo.CaptureRenderedFrame();
            Check(capture != null && demo.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                t.Text == reopened.Last.Current?.Song.Chart.Title || (reopened.Last.Current == null && t.Text == "The playlist is empty")),
                "render migrated selection without writing a screenshot of private songs");
            if (reopened.Last.Current is { } current)
            {
                var edit = demo.GetVisualDescendants().OfType<Button>().First(b => AutomationProperties.GetName(b) == "Edit");
                edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                using var visual = demo.CaptureRenderedFrame();
                Check(visual != null && demo.GetVisualDescendants().OfType<Border>()
                    .Count(b => AutomationProperties.GetName(b)?.StartsWith("Chord ") == true) ==
                    Chart.Chord.Matches(current.Song.Source).Count, "render all chord labels in the imported selection");
            }

            demo.Close();
            var example = reopened.Songs.Values
                .Where(s => s.Chart.Title.Trim().Equals("Be Enthroned", StringComparison.OrdinalIgnoreCase))
                .MaxBy(s => s.Chart.Sections.Length);
            if (example != null)
            {
                reopened.Save(new([new Entry(example)]), true);
                using var fitted = new Stage(imported, reopened);
                var performance = new Window { Content = fitted, Width = 1433, Height = 799 };
                performance.Show();
                CheckChartFit(performance, "imported chart fits above the controls at the reported screen size");
                Check(performance.GetVisualDescendants().OfType<FittedChart>().Single().Children.Count == example.Chart.Sections.Length,
                    "every section of the imported arrangement is present");
                performance.Height = 620;
                CheckChartFit(performance, "imported chart fits after a height-only resize");
                performance.Width = 1320;
                performance.Height = 780;
                CheckChartFit(performance, "imported chart fits at the default desktop size");
                performance.Close();
            }

            var wide = reopened.Songs.Values.Where(s => s.Chart.Title.Trim().Equals("Find me here", StringComparison.OrdinalIgnoreCase))
                .MaxBy(s => s.Chart.Sections.Length);
            if (wide != null)
            {
                reopened.Save(new([new Entry(wide)]), true);
                using var fitted = new Stage(imported, reopened);
                var performance = new Window { Content = fitted, Width = 2048, Height = 1279 };
                performance.Show();
                Dispatcher.UIThread.RunJobs();
                performance.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Full screen")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CheckChartFit(performance, "reference song fits in full screen");
                var sheet = performance.GetVisualDescendants().OfType<FittedChart>().Single();
                var columns = sheet.Children.GroupBy(t => t.Bounds.X).ToArray();
                Console.WriteLine("Reference column widths " + string.Join(", ", columns.Select(c => $"{c.First().Bounds.Width} ({c.Count()} sections)")));
                Check(sheet.Children.Count == wide.Chart.Sections.Length, "reference song keeps every section");
                performance.Close();
            }

            reopened.Save(new([]), true);
            var again = new Library(imported, source);
            Check(again.Songs.Count == reopened.Songs.Count && again.Last.Items.Length == 0, "reopen does not repeat import");
        }

        var fake = new FakeLibrary();
        string? clipboard = "New from clipboard\n\nVerse 1\nC    G\nSing again";
        var screen = new TestDisplay();
        screen.Connect(true);
        using var stage = new Stage(path, cloudFactory: _ => fake) { TabletDisplay = screen, ReadSongClipboard = () => Task.FromResult<string?>(clipboard) };
        var window = new Window { Content = stage, Width = 1360, Height = 840 };
        void Capture(string name)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            if (frame == null)
            {
                throw new Exception("Could not render stage.");
            }

            frame.Save(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        }

        IEnumerable<Button> Buttons() => window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
        void Click(string name)
        {
            var button = Buttons().First(b => AutomationProperties.GetName(b) == name && b.IsEffectivelyEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        bool Shows(string text) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);
        window.Show();
        Check(window.Icon != null, "desktop window loads the original Worship Inc icon");
        CheckLanguages(path, window, Click, Shows);
        Capture("stage");
        Check(!Find<Button>("Enable verse selection").IsEffectivelyEnabled &&
            !Buttons().Any(b => AutomationProperties.GetName(b) == "Next section"),
            "verse selection is disabled before taking projector control");
        Check(Buttons().Count(b => AutomationProperties.GetName(b) == "Add song") == 1 &&
            !Buttons().Any(b => AutomationProperties.GetName(b) == "Shared library") &&
            Find<Button>("Paste song").Parent == Find<Button>("Playlists").Parent &&
            Find<Button>("Paste song").Parent == Find<Button>("Settings").Parent &&
            Find<Button>("Playlists").Bounds.Right <= Find<Button>("Paste song").Bounds.Left &&
            Find<Button>("Paste song").Bounds.Right <= Find<Button>("Settings").Bounds.Left,
            "sidebar has one add button and clipboard between Playlists and Settings");
        CheckChartFit(window, "all sections fit in the desktop chart");
        var settingsButton = Find<Button>("Settings");
        var hover = settingsButton.TranslatePoint(new Point(12, 12), window)!.Value;
        window.MouseMove(hover);
        using (var wait = new CancellationTokenSource(760))
        {
            Dispatcher.UIThread.MainLoop(wait.Token);
        }

        var hints = window.GetVisualDescendants().OfType<HoverHint>().Single();
        Check(!hints.IsHitTestVisible && hints.Children.Single().IsVisible, "hover hints are visible but transparent to clicks");
        Tap(hover);
        Check(Shows("Song sheet") && !hints.Children.Single().IsVisible, "first click opens Settings while a hint is shown");
        Click("Close");
        Click("Control projector");
        Find<ComboBox>("Projection screen").SelectedIndex = 1;
        Click("Save settings");
        Check(screen.Lyrics == new DisplaySettings().Slide(new Library(path).Last, null, null, true).Lyrics,
            "first projector setup immediately shows the current song");
        Click("Enable verse selection");
        Click("Edit sequence");
        Click("Append Chorus");
        Click("Append Verse 1");
        Click("Append Chorus");
        Capture("sequence");
        Click("Save sequence");
        var arrangement = new Library(path).Last;
        Check(arrangement.Position == 0 && arrangement.Part == 1 && arrangement.Current!.Song.Chart.Sequence.SequenceEqual([1, 0, 1]),
            "custom sequence starts on the first chosen section");
        Click("Next section");
        Click("Next section");
        var repeated = new Library(path).Last;
        Check(repeated.Position == 2 && repeated.Part == 1 && ProjectionCue.From(repeated)?.Part == 1,
            "reopening remembers which chorus and projects the actual section");
        Click("Settings");
        Click("Song sheet");
        Find<CheckBox>("Show sequence panel").IsChecked = false;
        Click("Close");
        Check(!Buttons().Any(b => AutomationProperties.GetName(b) == "Edit sequence") && !new Library(path).ShowSequence,
            "sequence panel preference persists globally");
        Click("Release projector");
        Click("Edit");
        Check(!Buttons().Any(b => AutomationProperties.GetName(b) == "Sequence"), "hidden panel also hides sequence editing");
        Click("Cancel edit");
        Click("Settings");
        Click("Song sheet");
        Find<CheckBox>("Show sequence panel").IsChecked = true;
        Click("Close");
        Click("Edit");
        Click("Sequence");
        Click("Clear sequence");
        Click("Apply sequence");
        Click("Save to library");
        Check(new Library(path).Last.Current!.Song.Chart.HasSequence == false, "editor restores written order");
        Click("Playlists");
        Find<TextBox>("Playlist name").Text = "Sunday morning";
        Find<CheckBox>("Private playlist").IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Click("Save playlist");
        var privateList = new Library(path);
        Check(privateList.Playlists.Active(privateList.LastNamed)?.LocalOnly == true &&
            Shows("Private  •  Sunday morning"), "save a private playlist and mark it in the sidebar");
        Check(!Find<Button>("Publish").IsEffectivelyEnabled && stage.PublisherPort == null,
            "private playlist cannot start a live session");
        Click("Playlists");
        Check(Find<CheckBox>("Private playlist").IsChecked == true, "the playlist dialog remembers Private");
        Capture("private-playlist");
        Find<CheckBox>("Private playlist").IsChecked = false;
        Click("Save playlist");
        Click("Next song");
        Click("Playlists");
        Check(Find<TextBox>("Playlist name").Text == "Sunday morning", "active playlist name is ready for updating");
        Find<TextBox>("Playlist name").Text = "Evening service";
        Dispatcher.UIThread.RunJobs();
        Click("Save playlist");
        Click("Playlists");
        Capture("playlists");
        Click("Open playlist Sunday morning");
        Check(new Library(path).Last.Index == 0 && Shows("Sunday morning"), "opening a saved playlist restores the selected song");
        Click("Playlists");
        Click("Delete playlist Sunday morning");
        Click("Cancel");
        Check(Shows("Sunday morning"), "cancel playlist deletion");
        Click("Delete playlist Sunday morning");
        Click("Delete playlist");
        Click("Close");
        var afterDelete = new Library(path);
        Check(afterDelete.Playlists.Recent.Single().List.Name == "Evening service" && afterDelete.LastNamed == null &&
            afterDelete.Last.Items.Length == 3 && afterDelete.Songs.Count == 3, "deleting a stored playlist keeps the working list and songs");
        Click("Paste song");
        Capture("pasted-song");
        Check(Find<TextBox>("Song title").Text == "New from clipboard" &&
            Buttons().Any(b => AutomationProperties.GetName(b) == "Save and add to playlist"),
            "sidebar paste opens a new editable song");
        Click("Cancel edit");
        Check(new Library(path).Songs.Values.All(s => s.Chart.Title != "New from clipboard"), "cancelled paste does not save");
        clipboard = null;
        var settingsIcon = (PathIcon)Buttons().Single(b => AutomationProperties.GetName(b) == "Settings").Content!;
        Check(settingsIcon.Data?.Bounds.Width > 0 && settingsIcon.Foreground is Avalonia.Media.ISolidColorBrush { Color.R: > 200 },
            "Phosphor settings icon has a visible path and light foreground on the dark sidebar");
        Check(Buttons().Where(b => b.Content is PathIcon).All(b => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(b))),
            "icon buttons have accessible names");
        Click("Settings");
        Click("External display");
        Capture("external-layout");
        Find<CheckBox>("Auto font size").IsChecked = false;
        Find<Slider>("Lyric font size").Value = 54;
        Find<ComboBox>("Horizontal alignment").SelectedIndex = 0;
        Click("Appearance");
        Find<CheckBox>("Outline").IsChecked = true;
        Find<CheckBox>("Shadow").IsChecked = true;
        Capture("external-appearance");
        Click("Background");
        Find<ComboBox>("Projection background").SelectedIndex = 1;
        Capture("external-background");
        Click("Output & CCLI");
        var licence = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == "CCLI licence number");
        licence.Text = "123456";
        Capture("external-display");
        Check(Shows("CCLI #123456   •   Morning Light   •   Worship Inc • Demo"), "preview uses one CCLI number and the song author");
        Click("Save settings");
        Check(DisplaySettings.Load(path).Ccli == "123456", "display settings persist on this device");
        Check(DisplaySettings.Load(path).Style is { AutoSize: false, FontSize: 54, Horizontal: 0, Outline: true, Shadow: true, Background: Backdrop.SongBackground },
            "external layout and effects persist separately from the musician's settings");
        Click("Settings");
        Click("External display");
        Find<CheckBox>("Custom style for this song").IsChecked = true;
        Find<Slider>("Lyric font size").Value = 40;
        Click("Save settings");
        var savedDisplay = DisplaySettings.Load(path);
        Check(savedDisplay.Style.FontSize == 54 && savedDisplay.StyleFor(new Library(path).Last.Current!.Song.Id).FontSize == 40,
            "custom projection style applies to just this song");
        Click("Settings");
        Click("External display");
        Click("Reset style");
        window.Width = 820;
        window.Height = 930;
        Capture("display-tablet");
        window.Width = 1360;
        window.Height = 840;
        Capture("display-resized");
        Click("Cancel");
        Check(DisplaySettings.Load(path).StyleFor(new Library(path).Last.Current!.Song.Id).FontSize == 40,
            "cancel discards adjustments and reset after a resize");
        if (OperatingSystem.IsWindows())
        {
            Click("Settings");
            Click("Azure SAS settings");
            Capture("cloud-setup");
            var fields = window.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible).ToArray();
            fields.Single(t => t.Watermark?.StartsWith("Editor SAS") == true).Text = EditUrl;
            fields.Single(t => t.Watermark?.StartsWith("Musician SAS") == true).Text = ReadUrl;
            Click("Test access");
            Click("Connect and sync");
            Capture("cloud");
            Check(fake.Files.Count == 0 && Shows(Root), "connect without automatic upload through UI");
            Click("Close");
            Click("Settings");
            Check(Shows("Shared library   /   Editor and musician"), "settings show configured Azure roles");
            Click("Azure SAS settings");
            Check(window.GetVisualDescendants().OfType<TextBox>().Count(t => t.IsEffectivelyVisible &&
                t.PasswordChar == '●' && string.IsNullOrEmpty(t.Text)) == 2, "settings keep saved SAS URLs hidden");
            Click("Close");
            Click("Settings");
            Click("Manage library");
            Click("Share songs");
            Click("Share");
            Click("Share and sync");
            Check(fake.Files.Count == 1, "share exactly one chart through UI");
            Click("Browse songs");
            Click("History & options");
            Click("Version history");
            Click("View");
            Click("Close");
            if (network)
            {
                Click("Settings");
                Click("Publishing");
                Click("Playlist + musician access");
                Click("Close");
                Click("Publish");
                Capture("cloud-share");
                Click("Stop sharing");
            }

            Click("Settings");
            Click("Manage library");
            Click("Disconnect");
            Click("Disconnect");
            Check(new LibrarySecrets(path).Load() == null, "disconnect through UI");
        }

        Click("Edit");
        Capture("editor");
        Click("ChordPro");
        var longChart = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.IsEffectivelyVisible);
        longChart.Text = "{title: Long test}\n{sov: Verse 1}\n" + string.Join("\n",
            Enumerable.Range(1, 21).Select(i => $"[A]Line {i} of this [E]verse")) + "\n{eov}";
        Click("Visual editor");
        Capture("long-section");
        var rows = window.GetVisualDescendants().OfType<TextBox>().Where(b => AutomationProperties.GetName(b) == "Lyrics").ToList();
        Check(rows.Count == 21 && rows.Select(b => b.TranslatePoint(default, window)!.Value.X).Distinct().Count() == 3 &&
            rows.All(b => b.TranslatePoint(default, window)!.Value.Y < 740), "long verse flows into three visible columns");
        Click("Cancel edit");
        void PressKey(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }

        PressKey(Key.PageUp);
        PressKey(Key.PageUp, RawInputModifiers.Control);
        Check(Shows("Key Bb") && Shows("Capo 1"), "Page Up raises the key and Ctrl+Page Up raises my capo");
        PressKey(Key.PageDown);
        PressKey(Key.PageDown, RawInputModifiers.Control);
        Check(Shows("Key A") && Shows("Capo 0"), "Page Down and Ctrl+Page Down lower the key and capo on the same song");
        Click("Raise my capo");
        Click("Raise my capo");
        Check(Shows("Capo 2") && Shows("G"), "capo changes shapes on screen");
        Check(window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Play G shapes") == true),
            "the chart shows the capo shape key separately from the concert key");
        Click("Raise key for playlist");
        Check(Shows("Key Bb") && Shows("Ab") && Shows("Capo 2"), "raising the band to Bb keeps capo 2 and displays Ab shapes");
        Click("Lower key for playlist");
        int originalPart = new Library(path).Last.Part;
        var unselected = window.GetVisualDescendants().OfType<FittedChart>().Single();
        Tap(unselected.Children[1].TranslatePoint(new Point(15, 15), window)!.Value);
        PressKey(Key.Down);
        Check(unselected.Children.Cast<Border>().All(t => t.BorderBrush is not Avalonia.Media.ISolidColorBrush { Color.A: 255 }) &&
            !Buttons().Any(b => AutomationProperties.GetName(b) == "Next section") &&
            new Library(path).Last.Part == originalPart && !screen.Visible,
            "after projector release neither taps nor arrow keys select a verse");
        Click("Control projector");
        Click("Enable verse selection");
        Click("Full screen");
        Click("Next song");
        Click("Previous song");
        Check(Shows("Capo 2") && !Shows("Worship Inc"), "full screen hides playlist and keeps song navigation");
        Capture("full");
        CheckChartFit(window, "full-screen chart fits with capo");
        Click("Settings");
        Click("Azure SAS settings");
        Check(Shows("Azure SAS settings"), "Azure settings available in full screen");
        PressKey(Key.Escape);
        Check(!Shows("Azure SAS settings") && !Shows("Worship Inc"), "Escape dismisses a dialog before leaving full screen");
        PressKey(Key.Escape);
        Check(Shows("Worship Inc") && window.WindowState == WindowState.Normal, "Escape restores the desktop playlist and window");
        window.WindowState = WindowState.Maximized;
        Dispatcher.UIThread.RunJobs();
        Tap(Find<Button>("Full screen").TranslatePoint(new Point(14, 14), window)!.Value);
        Check(!Shows("Worship Inc") && window.WindowState == WindowState.FullScreen, "click the desktop full-screen button");
        var tile = window.GetVisualDescendants().OfType<FittedChart>().Single().Children[0];
        Tap(tile.TranslatePoint(new Point(14, 14), window)!.Value);
        Tap(Find<Button>("Raise my capo").TranslatePoint(new Point(14, 14), window)!.Value);
        Check(Shows("Capo 3"), "full-screen toolbar click updates the sheet");
        PressKey(Key.Escape);
        Check(Shows("Worship Inc") && Shows("Capo 3") && window.WindowState == WindowState.Maximized,
            "Escape after song and toolbar clicks restores the maximized desktop");
        Click("Lower my capo");
        window.WindowState = WindowState.Normal;
        window.WindowState = WindowState.FullScreen;
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Check(window.WindowState == WindowState.Normal && Shows("Worship Inc"), "Escape exits native desktop full screen");
        if (network && OperatingSystem.IsWindows())
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Click("Join");
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                PressKey(Key.Escape);
                Check(!Shows("Join a playlist") && Find<Button>("Join").IsEffectivelyEnabled,
                    $"Escape closes native discovery after memory compaction, pass {attempt + 1}");
            }
        }

        window.Width = 820;
        window.Height = 1040;
        Capture("tablet");
        CheckChartFit(window, "tablet chart fits above the bottom bar");
        var portrait = window.GetVisualDescendants().OfType<FittedChart>().Single();
        Check(portrait.Children.All(c => c.Bounds.X == 0), "portrait chart keeps full-width lyric lines");
        var lastPart = portrait.Children.Count - 1;
        Tap(portrait.Children[lastPart].TranslatePoint(new Point(20, 20), window)!.Value);
        Check(new Library(path).Last.Part == lastPart, "tap the last scaled section above the footer");
        Click("Previous section");
        Click("Show or hide chords");
        CheckChartFit(window, "lyrics-only chart refits");
        Click("Next section");
        Click("Settings");
        Click("External display");
        Click("Output & CCLI");
        Find<ComboBox>("Projection screen").SelectedIndex = 0;
        Click("Save settings");
        Check(!screen.Visible && !Find<Button>("Enable verse selection").IsEffectivelyEnabled,
            "switching off local output also ends local verse selection");
        Click("Add song");
        Capture("library");
        Find<TextBox>("Search songs").Text = "across the water";
        PressKey(Key.PageUp);
        PressKey(Key.PageDown, RawInputModifiers.Control);
        Check(Shows("Key A") && Shows("Capo 2"), "search dialog blocks tuning shortcuts");
        Capture("lyric-search");
        Check(Shows("Morning Light") && Shows("0 plays   •   Never played") &&
            window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("across the water") == true),
            "library shows a lyric match and per-song play history");
        Click("Paste song");
        var pasteField = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible);
        pasteField.Text = "Manual paste\n\nA second draft";
        Click("Create draft");
        Check(Find<TextBox>("Song title").Text == "Manual paste", "empty clipboard offers manual paste");
        Click("Cancel edit");
        Click("Add song");
        Click("New song");
        Capture("new-song");
        Check(Find<TextBox>("Author").TranslatePoint(default, window)!.Value.X <
              Find<TextBox>("Copyright").TranslatePoint(default, window)!.Value.X &&
              !window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Watermark == "Artist"),
              "editor shows author then copyright instead of artist");
        Find<TextBox>("Author").Text = "A. Writer";
        Find<TextBox>("Copyright").Text = "© 2026 Example";
        Click("ChordPro");
        var box = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.IsEffectivelyVisible);
        Check(box.Text!.Contains("{author: A. Writer}") && box.Text.Contains("{copyright: © 2026 Example}"),
            "visual editor saves the song author and copyright in ChordPro");
        const string header = "{title: Test chart}\n{key: C}\n# arrangement\n{tempo: 90}\n{start_of_verse: Verse 1}\n";
        const string tail = "\n{end_of_verse}";
        box.Text = header + "[C]Test [G]these words" + tail;
        Click("Visual editor");
        Capture("edit-tablet");
        T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
            .First(t => t.IsEffectivelyVisible && AutomationProperties.GetName(t) == name);
        var firstChip = Find<Border>("Chord C");
        var words = Find<TextBox>("Lyrics").FindDescendantOfType<TextPresenter>()!;
        var start = firstChip.TranslatePoint(new Point(6, 12), window)!.Value;
        double x = words.TranslatePoint(new Point(words.TextLayout.HitTestTextPosition(11).X, 0), window)!.Value.X;
        var finish = new Point(x, start.Y);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(finish, RawInputModifiers.LeftMouseButton);
        window.MouseUp(finish, MouseButton.Left);
        Capture("edit-dragged");
        void Tap(Point where)
        {
            window.MouseMove(where);
            window.MouseDown(where, MouseButton.Left);
            window.MouseUp(where, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        Tap(start);
        var chordField = Find<TextBox>("Chord name");
        chordField.Text = "F#m7";
        Click("Move chord right");
        Capture("edit-add");
        Check(Find<Border>("Chord F#m7").TranslatePoint(default, window)!.Value.X > start.X, "add, rename and nudge a chord");
        var neighbours = Find<Border>("Chord G");
        var lane = (Canvas)neighbours.Parent!;
        Check(neighbours.Bounds.Y >= 0 && neighbours.Bounds.Bottom <= lane.Bounds.Height &&
            !neighbours.Bounds.Intersects(Find<Border>("Chord F#m7").Bounds), "close chords stay inside the lane without overlapping");
        Click("Remove chord");
        Click("ChordPro");
        Check(box.Text == header + "Test [G]these [C]words" + tail, "remove chord leaves the line intact");
        Click("Visual editor");
        Capture("edit-return");
        Tap(finish);
        Find<TextBox>("Chord name").Text = "Dm";
        Click("Done");
        // Undo the rename, removal, nudge, new name, addition and original drag.
        for (int i = 0; i < 6; i++)
        {
            Click("Undo");
        }

        Click("ChordPro");
        Check(box.Text == header + "[C]Test [G]these words" + tail, "undo pointer drag restores source");
        Click("Redo");
        Check(box.Text == header + "Test [G]these [C]words" + tail, "pointer drag snaps to word, preserving metadata");
        Click("Visual editor");
        Click("Save and add to playlist");
        Check(new Library(path).Last.Current!.Song.Source == header + "Test [G]these [C]words" + tail, "dragged chord persists after reopening");
        Click("Move up");
        Click("Remove song");
        Click("Settings");
        Capture("settings");
        Click("Song sheet");
        Check(Shows("General background") && Shows("Song background   /   Carry Peace"), "both background scopes available");
        Click("Close");
        Guid id = new Library(path).Last.Current!.Song.Id;
        using (var images = new Backgrounds(path))
        {
            using var source = new MemoryStream(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "stage.png")));
            images.Store(source, null).GetAwaiter().GetResult();
            using var second = new MemoryStream(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "tablet.png")));
            images.Store(second, id).GetAwaiter().GetResult();
        }

        using (var images = new Backgrounds(path))
        {
            Check(images.Get(id).PixelSize.Height > images.Get(null).PixelSize.Height, "per-song image overrides general after reopening");
            images.Reset(id);
            Check(images.Get(id) == images.Get(null), "removing override restores general background");
            images.Reset(null);
        }

        Click("Clear playlist");
        Click("Clear playlist");
        Check(new Library(path).Last.Items.Length == 0, "clear playlist through UI");
        Click("Add song");
        Click("Make private copy");
        window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Watermark == "Private song title").Text = "Rehearsal version";
        Click("Create private copy");
        Check(Find<CheckBox>("Private").IsChecked == true, "renamed copy opens in private mode");
        Click("Save to library");
        Click("Add song");
        Click("New song");
        Click("ChordPro");
        Find<TextBox>("ChordPro source").Text = "{title: My own song}\n[D]Private draft";
        Find<CheckBox>("Private").IsChecked = true;
        Click("Save and add to playlist");
        Check(new Library(path).Last.Current?.Song.IsPrivate == true, "create a private playlist entry in the editor");
        Click("Playlists");
        Check(Find<CheckBox>("Private playlist") is { IsChecked: true, IsEnabled: false },
            "private songs require a private saved playlist");
        Click("Close");
        Click("Add song");
        window.GetVisualDescendants().OfType<CheckBox>().Single(t => t.Content as string == "Private only").IsChecked = true;
        Capture("private-songs");
        Check(Shows("Rehearsal version") && Shows("My own song") && Shows("2 songs"), "filter the library to private songs");
        Click("Close");
        clipboard = "A new chart\nIntro\n| G D/F# Em7 Cadd9 G |\n\nVerse 1\nG    D\nStay here";
        Click("Paste song");
        void CheckIntro()
        {
            var intro = (Canvas)Find<Border>("Chord D/F#").Parent!;
            var marks = intro.Children.Cast<Border>().ToArray();
            Check(marks.Select(m => AutomationProperties.GetName(m)).SequenceEqual(
                new[] { "Chord G", "Chord D/F#", "Chord Em7", "Chord Cadd9", "Chord G" }) &&
                marks.Zip(marks.Skip(1)).All(pair => pair.First.Bounds.Y == pair.Second.Bounds.Y &&
                    pair.First.Bounds.Right < pair.Second.Bounds.Left),
                "instrumental chords sit side by side in the visual editor");
        }

        Capture("pasted-intro");
        CheckIntro();
        Check(Find<TextBox>("Key").Text == "G", "smart paste preselects the suggested key in the draft");
        Find<TextBox>("Key").Text = "Em";
        Click("Save and add to playlist");
        var pasted = new Library(path).Last.Current!.Song;
        Check(pasted.Chart.Title == "A new chart" && pasted.Chart.Key == "Em" &&
            pasted.Chart.Sections.First().Lines.Single() == "[G][D/F#][Em7][Cadd9][G]" &&
            pasted.Chart.Sections.Last().Lines.Single() == "[G]Stay [D]here",
            "pasted chart saves the key override, chord order and lyric alignment");
        Click("Edit");
        Capture("reopened-intro");
        CheckIntro();
        Click("Cancel edit");
        Click("Remove song");
        if (network)
        {
            void Until(Func<bool> condition, string label)
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!condition() && DateTime.UtcNow < deadline)
                {
                    using var delay = new CancellationTokenSource(20);
                    Dispatcher.UIThread.MainLoop(delay.Token);
                }

                Check(condition(), label);
            }

            Click("Settings");
            Click("Publishing");
            Click("Playlist + local library");
            Capture("publish-local");
            Click("Close");
            Click("Publish");
            Until(() => Shows("The playlist is empty"), "private entries stay outside the published playlist");
            Check(Shows("You’re leading") && Find<Avalonia.Controls.Primitives.ToggleButton>("Release lead").IsChecked == true,
                "sharing starts with Lead checked for the publisher");
            Capture("group-bar");
            Check(Find<Avalonia.Controls.Primitives.ToggleButton>("Follow") is { IsChecked: false, IsEnabled: false },
                "publisher starts with Follow off while leading");
            Click("Release lead");
            Check(Shows("Sharing"), "publisher releases leadership without ending sharing");
            using (var applicant = new Peer())
            {
                using var cancel = new CancellationTokenSource();
                var join = applicant.Join("127.0.0.1", stage.PublisherPort!.Value, cancellation: cancel.Token);
                Until(() => Shows("Allow this device to join?"), "pending request appears");
                cancel.Cancel();
                Until(() => join.IsCompleted, "guest cancels the pending request");
                applicant.Dispose();
                Until(() => !Shows("Allow this device to join?"), "withdrawn request dismisses the approval prompt");
            }

            using (var applicant = new Peer())
            {
                var join = applicant.Join("127.0.0.1", stage.PublisherPort!.Value);
                Until(() => Shows("Allow this device to join?"), "publisher approval prompt for manual address");
                Check(!join.IsCompleted, "no playlist before confirmation");
                Capture("join-approval");
                Click("Allow join");
                Until(() => join.IsCompleted, "approved guest receives a response");
                Check(join.GetAwaiter().GetResult().List != null && applicant.OffersLocalSync, "approval grants selected access");
            }

            Click("Group details");
            using (var applicant = new Peer())
            {
                var join = applicant.Join("127.0.0.1", stage.PublisherPort!.Value);
                Until(() => Shows("Allow this device to join?"), "approval overlays open dialogs");
                Click("Deny");
                Until(() => join.IsCompleted, "declined guest receives a response");
                Check(join.GetAwaiter().GetResult().List == null && !applicant.OffersLocalSync && Shows("Play together"),
                    "denial keeps the original dialog and grants no access");
            }

            Click("Close");
            Click("Stop sharing");
            Check(new Library(path).Last.Current?.Song.IsPrivate == true, "restore the personal playlist after sharing");
            Click("Clear playlist");
            Click("Clear playlist");
            var room = new Library(Path.Combine(path, "publisher"));
            var set = room.Last;
            using var host = new Publisher(set, IPAddress.Loopback, approve: AllowTestJoin);
            Click("Join");
            Click("Enter address");
            var inputs = window.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToArray();
            inputs[0].Text = $"127.0.0.1:{host.Port}";
            Click("Request to join");
            Until(() => Shows("Following Publisher"), "join through UI");
            void Shortcut(Key key)
            {
                stage.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Control });
                Dispatcher.UIThread.RunJobs();
            }

            var followButton = Find<Avalonia.Controls.Primitives.ToggleButton>("Unfollow");
            Check(followButton.IsChecked == true, "joining starts with Follow checked");
            Tap(followButton.TranslatePoint(new Point(20, 16), window)!.Value);
            string? GroupLabel() => Find<Button>("Group details").GetVisualDescendants().OfType<TextBlock>().Single().Text;
            Check(followButton.IsChecked == false && GroupLabel() == set.Current!.Song.Chart.Title,
                "turning Follow off shows the leader's song title in the group box");
            Shortcut(Key.F);
            Check(followButton.IsChecked == true && Shows("Following Publisher"), "Ctrl+F resumes following");
            Click("Full screen");
            Capture("full-roles");
            Check(Find<Avalonia.Controls.Primitives.ToggleButton>("Unfollow").IsChecked == true &&
                Find<Avalonia.Controls.Primitives.ToggleButton>("Take lead").IsChecked == false,
                "full screen keeps both role toggles");
            Click("Exit full screen");
            Click("Playlists");
            Check(!Buttons().Single(b => AutomationProperties.GetName(b) == "Open playlist Evening service").IsEnabled,
                "followers cannot replace a live playlist");
            Click("Close");
            Shortcut(Key.P);
            Until(() => Buttons().Any(b => AutomationProperties.GetName(b) == "Release projector" && b.Content is PathIcon)
                && Shows("Following Publisher"), "taking projector control preserves Follow");
            Click("Enable verse selection");
            Click("Next song");
            Until(() => stage.ExchangeIdle && host.Local(new(null, 0)).Projector is { Controller: not null, Cue: null } &&
                Shows(set.Items[1].Song.Chart.Title), "controller browsing keeps the projector blank in verse mode");
            Check(host.Local(new(null, 0)).List?.Index == 0, "remote controller leaves playlist leader on original song");
            Click("Previous song");
            Click("Next section");
            Until(() => host.Local(new(null, 2)).Projector?.Cue == new ProjectionCue(set.Items[0].Song.Id, 1),
                "controller changes the projected verse independently");
            Click("Project whole song");
            Until(() => host.Local(new(null, 2)).Projector?.Cue?.WholeSong == true, "toolbar sends whole song mode without a local screen");
            Capture("whole-song");
            var chartTiles = window.GetVisualDescendants().OfType<FittedChart>().Single().Children.Cast<Border>().ToArray();
            bool Highlighted(Border tile) => tile.BorderBrush is Avalonia.Media.ISolidColorBrush { Color.A: 255 };
            Check(!chartTiles.Any(Highlighted) && !Buttons().Any(b => AutomationProperties.GetName(b) == "Next section"),
                "whole song clears the highlighted verse and hides the sequence");
            Tap(chartTiles[0].TranslatePoint(new Point(15, 15), window)!.Value);
            Check(!chartTiles.Any(Highlighted), "tapping the whole chart keeps the section selection clear");
            Click("Enable verse selection");
            Until(() => host.Local(new(null, 2)).Projector?.Cue is { WholeSong: false, Part: 1 }, "return to the selected verse");
            Check(Highlighted(chartTiles[1]), "switching back restores the previous highlight");
            Click("Settings");
            Click("External display");
            Click("Output & CCLI");
            var output = Find<ComboBox>("Projection screen");
            Check(output.SelectedItem?.ToString() == "None", "new devices default to no local monitor");
            output.SelectedIndex = 1;
            Click("Save settings");
            Check(DisplaySettings.Load(path).Monitor == "", "save automatic external output");
            Click("Settings");
            Click("External display");
            Click("Output & CCLI");
            Find<ComboBox>("Projection screen").SelectedIndex = 0;
            Click("Save settings");
            Check(DisplaySettings.Load(path).Monitor == DisplaySettings.NoMonitor && host.Local(new(null, 2)).Projector?.Controller != null,
                "setting the monitor to None retains projector control");
            Click("Release projector");
            Until(() => Buttons().Any(b => AutomationProperties.GetName(b) == "Control projector") &&
                host.Local(new(null, 2)).Projector?.Controller == null, "release projector without leaving group");
            Click("Unfollow");
            var current = host.Local(new(null, 0));
            host.Local(new(null, current.Version, Edit: current.List!.Select(1).Transpose(2)));
            Until(() => Shows("Key A") && GroupLabel() == set.Items[1].Song.Chart.Title &&
                window.GetVisualDescendants().OfType<Border>().Count(t => AutomationProperties.GetName(t) == "Playlist key A") == 2,
                "unfollow keeps local selection while shared key updates");
            Click("Follow");
            Until(() => Shows("2 / 3"), "follow returns to leader selection");
            PressKey(Key.PageDown);
            PressKey(Key.PageUp, RawInputModifiers.Control);
            Check(Shows("Key A") && Shows("Capo 1") && host.Local(new(null, 0)).List!.Current!.Shift == 2,
                "a follower can change their capo while the shared key stays with the leader");
            PressKey(Key.PageDown, RawInputModifiers.Control);
            Shortcut(Key.L);
            Until(() => Shows("You’re leading"), "take lead through UI");
            Click("Playlists");
            Find<TextBox>("Playlist name").Text = "Personal notes";
            Find<CheckBox>("Private playlist").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Click("Save playlist");
            Click("Playlists");
            Check(!Find<Button>("Open playlist Personal notes").IsEnabled && Find<TextBox>("Playlist name").Text == "",
                "private snapshot stays separate from the live list even while leading");
            Click("Close");
            PressKey(Key.PageDown);
            Until(() => stage.ExchangeIdle && host.Local(new(null, 0)).List!.Current!.Shift == 1,
                "a joined leader can transpose the playlist with Page Down");
            PressKey(Key.PageUp);
            PressKey(Key.PageUp);
            PressKey(Key.PageUp);
            Until(() => stage.ExchangeIdle && host.Local(new(null, 0)).List!.Current!.Shift == 4,
                "rapid Page Up presses accumulate on the same live row");
            Click("Next song");
            Until(() => host.Local(new(null, 0)).List?.Index == 2, "new leader advances publisher");
            Click("Playlists");
            Click("Open playlist Evening service");
            Click("Open playlist");
            Until(() => host.Local(new(null, 0)).List?.Index == 1, "new leader opens a named playlist for the group");
            Click("Leave");
            Check(Shows("The playlist is empty"), "leave restores personal playlist");
            var outside = new Song(Guid.NewGuid(), "{title: Group original}\n[C]Test");
            room.Store(outside);
            using var localRoom = new Publisher(set, IPAddress.Loopback, localSongs: room.Songs.Values, approve: AllowTestJoin);
            Click("Join");
            Click("Enter address");
            inputs = window.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToArray();
            inputs[0].Text = $"127.0.0.1:{localRoom.Port}";
            Click("Request to join");
            Until(() => Shows("Sync local library?"), "ask before sending a guest library");
            Click("Sync local library");
            Until(() => new Library(path).Songs.ContainsKey(outside.Id), "complete two-way local sync while following");
            Click("Group details");
            Until(() => Shows("Local library • 6 songs"), "library count updates in group details");
            Click("Close");
            Click("Add song");
            Check(Shows("Group original"), "follower can browse songs outside the playlist");
            Click("Close");
            Click("Leave");
            Check(new Library(path).Songs.ContainsKey(outside.Id), "downloaded local library persists after leaving");
            if (OperatingSystem.IsWindows())
            {
                using var secured = new Publisher(set, IPAddress.Loopback, new LibraryAccess(ReadUrl, false), approve: AllowTestJoin);
                Click("Join");
                Click("Enter address");
                inputs = window.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible).ToArray();
                inputs[0].Text = $"127.0.0.1:{secured.Port}";
                Click("Request to join");
                Until(() => Shows("Join shared library?"), "prompt before retaining a musician invitation");
                Check(new LibrarySecrets(path).Load() == null, "invitation awaits consent");
                Click("Connect and sync");
                Click("Leave");
                Check(new LibrarySecrets(path).Load()?.Primary.Matches(new LibraryAccess(ReadUrl, false)) == true,
                    "accepted musician credential survives leaving the playlist");
            }
        }

        window.Close();
    }

}
