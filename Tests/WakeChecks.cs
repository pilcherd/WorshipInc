using System.Net;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static bool WaitUntil(Func<bool> done, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < end)
        {
            using var tick = new CancellationTokenSource(40);
            Dispatcher.UIThread.MainLoop(tick.Token);
        }

        return done();
    }

    private sealed class TestAnnouncement : Discovery
    {
        public bool Closed
        {
            get; private set;
        }

        public (string Name, int Port) Session
        {
            get; private set;
        }

        public override void Publish(string name, int port) => Session = (name, port);

        public override void Browse()
        {
        }

        public void Announce(Room room) => Report(room);

        public void Remove(Room room) => Withdraw(room.Name);

        public override void Dispose() => Closed = true;

        public void Success() => ConfirmRegistration();

        public void Failure() => Error(123);
    }

    private static void CheckLiveBrowser(string path)
    {
        var nearby = new NearbyPublishers();
        nearby.BeginSweep([new LanAddress("Wi-Fi", IPAddress.Parse("192.0.2.11"), 24)]);
        var service = new Room("Worship Inc MUSIC-PC-0123456789ABCDEF", "", 61945);
        var wifi = AppleDiscovery.WithAddress(service, [16, 2, 0, 0, 192, 0, 2, 118, 0, 0, 0, 0, 0, 0, 0, 0]);
        var vpn = AppleDiscovery.WithAddress(service, [16, 2, 0, 0, 198, 51, 100, 2, 0, 0, 0, 0, 0, 0, 0, 0]);
        Check(wifi == service with
        {
            Host = "192.0.2.118"
        } &&
            vpn == service with
            {
                Host = "198.51.100.2"
            },
            "Apple address conversion keeps the service port and certificate pin");
        Check(nearby.Found(vpn!) && nearby.Found(wifi!) && !nearby.Found(vpn!) && nearby.Rooms.Single() == wifi,
            "Bonjour keeps the IPv4 Wi-Fi endpoint across VPN answers");
        Check(AppleDiscovery.WithAddress(service, [28, 30, 0, 0, 0, 0, 0, 0]) == null &&
            AppleDiscovery.WithAddress(service, [4, 2, 0, 0]) == null, "ignore IPv6 and truncated Apple addresses");

        var browsers = new List<TestAnnouncement>();
        TestAnnouncement Create()
        {
            var browser = new TestAnnouncement();
            browsers.Add(browser);
            return browser;
        }

        using var stage = new Stage(path) { CreateBrowser = Create };
        var window = new Window { Content = stage, Width = 1230, Height = 780 };
        IEnumerable<Button> Buttons(string name) => stage.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);
        void Click(string name)
        {
            Buttons(name).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Click("Join");
            var remote = new Room("Worship Inc MUSIC-PC-0123456789ABCDEF", "192.0.2.55", 53333);
            var current = new Room("Worship Inc MUSIC-PC-1123456789ABCDEF", "192.0.2.55", 56123);
            var self = new Room($"Worship Inc {NearbyPublishers.ThisDevice}-2123456789ABCDEF", "192.0.2.57", 56124);
            var local = new Room("Worship Inc 24540-3123456789ABCDEF", "127.0.0.1", 56125);
            foreach (var room in new[] { self, local, remote, current })
            {
                browsers[0].Announce(room);
            }

            browsers[0].Remove(remote);
            Dispatcher.UIThread.RunJobs();
            Check(Buttons("MUSIC-PC").Single().Tag as Room == current && !Buttons("24540").Any() &&
                !Buttons(NearbyPublishers.ThisDevice).Any() && !Buttons("Search again").Any(),
                "Join hides local instances and keeps one current entry per remote computer");
            Click("Enter address");
            var input = stage.GetVisualDescendants().OfType<TextBox>().Single(c => c.IsEffectivelyVisible);
            input.Text = "192.0.2.55:56123";
            Check(WaitUntil(() => browsers.Count > 1, 13) && browsers[0].Closed && input.Text == "192.0.2.55:56123",
                "Join refreshes discovery automatically and keeps manual input");
            browsers[^1].Remove(current);
            browsers[0].Announce(remote);
            Dispatcher.UIThread.RunJobs();
            Check(!Buttons("MUSIC-PC").Any(), "withdrawn publisher disappears and late callbacks stay ignored");
            browsers[^1].Announce(current);
            Dispatcher.UIThread.RunJobs();
            Check(Buttons("MUSIC-PC").Count() == 1, "resumed publisher returns while Join remains open");

            // Simulate a second computer by advertising a distinct device name.
            // Keep the test connection and approval on this machine.
            var addresses = Dns.GetHostAddresses(Environment.MachineName);
            int requests = 0;
            var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var publisher = new Publisher(new Playlist([]), approve: (request, token) =>
            {
                if (!addresses.Contains(IPAddress.Parse(request.Address)))
                {
                    return Task.FromResult(false);
                }

                Interlocked.Increment(ref requests);
                return approval.Task.WaitAsync(token);
            });
            browsers[^1].Announce(new Room($"Worship Inc STAGE-PC-{publisher.Fingerprint}", Environment.MachineName, publisher.Port));
            Dispatcher.UIThread.RunJobs();
            Click("STAGE-PC");
            Check(WaitUntil(() => Volatile.Read(ref requests) == 1, 5) && !input.IsEffectivelyVisible &&
                input.Text == "192.0.2.55:56123" && !Buttons("Request to join").Any() && !Buttons("Leave").Any(),
                "one publisher click sends a join request directly and waits for approval without changing the manual address");
            approval.SetResult(true);
            Check(WaitUntil(() => Buttons("Leave").Any(), 5) && requests == 1 && browsers.All(b => b.Closed),
                "approval completes the join without another click and stops discovery");
            Click("Leave");
            Click("Join");
            Click("Close");
            Check(browsers.All(b => b.Closed), "closing Join stops discovery");
        }
        finally { window.Close(); }
    }

    private static void CheckWindowsBrowseAnswer()
    {
        var service = new Room("Worship Inc MUSIC-PC-0123456789ABCDEF", "", 61945);
        var answer = new WindowsDiscovery.BrowseAnswer(new LanAddress("Wi-Fi", IPAddress.Parse("192.0.2.11"), 24));
        var instance = service.Name + "." + Discovery.Type + ".local";
        answer.AddressRecord("Other.local", IPAddress.Parse("192.0.2.99"));
        answer.ServiceRecord(instance, "MUSIC-PC.local", service.Port);
        Check(answer.Find(instance) == null, "unrelated addresses leave WinDNS resolution enabled");
        answer.AddressRecord("Music-PC.local.", IPAddress.Parse("192.0.2.118"));
        answer.AddressRecord("music-pc.local", IPAddress.Parse("198.51.100.2"));
        Check(answer.Find(instance + ".") == service with
        {
            Host = "192.0.2.118"
        },
            "Windows browse matches SRV and A despite case, preserving the LAN address, high port and pin");
        Check(answer.Find("Other." + Discovery.Type + ".local") == null, "never reuse another instance's endpoint");
    }

    private static void CheckAdvertisementRecovery()
    {
        CheckWindowsBrowseAnswer();
        var time = new ManualClock();
        var wifi = new LanAddress("Wi-Fi", IPAddress.Parse("192.168.10.20"), 24, 6);
        LanAddress[] network = [wifi];
        List<TestAnnouncement> services = [];
        TestAnnouncement Create()
        {
            var next = new TestAnnouncement();
            services.Add(next);
            return next;
        }

        using var advert = new PlaylistAdvertisement("Test", 51234, time, Create, () => network);
        void Tick(double seconds)
        {
            time.Advance(seconds);
            advert.Tick();
            Dispatcher.UIThread.RunJobs();
        }

        advert.Start();
        services[0].Success();
        Tick(1);
        Tick(60);
        Check(services[0].Closed && advert.Status != null, "a sleep gap invalidates the old Bonjour registration");
        if (OperatingSystem.IsWindows())
        {
            network = [];
            Tick(2);
            Check(services.Count == 1 && advert.Status == "Waiting for LAN…", "wait for Wi-Fi to recover before advertising");
            network = [wifi];
        }

        Tick(2);
        services[0].Success();
        services[1].Failure();
        Tick(0);
        Check(services[1].Closed && advert.Status == "Retrying Bonjour…", "ignore late callbacks and retry a failed wake registration");
        Tick(2);
        services[2].Success();
        Tick(0);
        Check(advert.Status == null && services.All(s => s.Session == ("Test", 51234)), "resume with the same identity and port");
        network = [wifi with { Address = IPAddress.Parse("192.168.10.21") }];
        Tick(5);
        Tick(2);
        Check(services[2].Closed && services.Count == 4, "refresh Bonjour after an address change");
        Tick(6);
        Tick(6);
        Check(services[3].Closed && advert.Status != null, "retry a registration that never completes");
        advert.Dispose();
        services[3].Failure();
        Tick(5);
        Check(services.Count == 4, "stopping sharing cancels queued registration retries");
    }
}
