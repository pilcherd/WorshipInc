using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static void CheckRememberedDevices(string root)
    {
        string hostPath = Path.Combine(root, "host"), guestPath = Path.Combine(root, "guest");
        string other = Path.Combine(root, "other");
        bool Shows(Stage stage, string text) => stage.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == text);
        Button? Find(Stage stage, string label) => stage.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == label);
        void CheckFollowContrast(Stage leader)
        {
            var follow = Find(leader, "Follow")!;
            var label = follow.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Follow");
            var icon = follow.GetVisualDescendants().OfType<PathIcon>().Single();
            Check(!follow.IsEffectivelyEnabled &&
                label.Foreground is Avalonia.Media.ISolidColorBrush { Color: { A: 255, R: > 150, G: > 150, B: > 150 } } text &&
                icon.Foreground is Avalonia.Media.ISolidColorBrush symbol && symbol.Color == text.Color,
                "disabled Follow label and icon stay light and match after a leadership handoff");
        }

        void Click(Stage stage, string label)
        {
            var button = Find(stage, label) ?? throw new Exception("Missing " + label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        void Session(string publisherPath, string clientPath, bool askHost, bool? syncChoice, bool sync, bool forget = false)
        {
            using var host = new Stage(publisherPath);
            using var guest = new Stage(clientPath);
            var left = new Window { Content = host, Width = 1200, Height = 830 };
            var right = new Window { Content = guest, Width = 1200, Height = 830 };
            left.Show();
            right.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                if (new ApprovedDevices(publisherPath).Mode == PublishMode.Playlist)
                {
                    Click(host, "Settings");
                    Click(host, "Publishing");
                    Click(host, "Playlist + local library");
                    Click(host, "Close");
                }

                Click(host, "Publish");
                Click(guest, "Join");
                Click(guest, "Enter address");
                guest.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible).Text = $"127.0.0.1:{host.PublisherPort}";
                Click(guest, "Request to join");
                if (askHost)
                {
                    Check(WaitUntil(() => Find(host, "Allow join") != null, 4), "new identity needs approval even on the same PC");
                    Click(host, "Allow join");
                }

                Check(WaitUntil(() => Find(guest, "Leave") != null, 4) && Find(host, "Allow join") == null,
                    askHost ? "approved device joins" : "remembered device automatically rejoins after both apps restart");
                if (syncChoice is bool answer)
                {
                    Check(Shows(guest, "Sync local library?"), "first visit to this publisher asks for library choice");
                    Click(guest, answer ? "Sync local library" : "Playlist only");
                }

                Click(guest, "Group details");
                Check(!Shows(guest, "Sync local library?") && guest.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t => t.IsEffectivelyVisible && (t.Text?.StartsWith("Local library •") == true ||
                        t.Text?.StartsWith("Syncing library") == true || t.Text == "Connecting local library…")) == sync,
                    sync ? "remember sync local library for this publisher" : "remember playlist only for this publisher");
                Click(guest, "Close");
                if (forget)
                {
                    Click(guest, "Next song");
                    Click(guest, "Take lead");
                    bool Swapped(Stage leader, Stage follower, string position) =>
                        Find(leader, "Release lead") != null && Find(leader, "Follow") is { IsEnabled: false } &&
                        Find(follower, "Unfollow") is Avalonia.Controls.Primitives.ToggleButton { IsChecked: true } &&
                        Shows(follower, position) && Find(follower, "Close") == null;
                    Check(WaitUntil(() => Swapped(guest, host, "2 / 3"), 4),
                        "publisher follows a joined musician taking the lead on a different song");
                    CheckFollowContrast(guest);
                    Click(host, "Previous song");
                    Click(host, "Take lead");
                    Check(WaitUntil(() => Swapped(host, guest, "1 / 3"), 4),
                        "handoff back to the publisher swaps Lead and Follow in both windows");
                    CheckFollowContrast(host);
                    Click(host, "Settings");
                    Click(host, "Remembered devices");
                    Click(host, "Forget " + Environment.MachineName);
                    Check(new ApprovedDevices(publisherPath).All.Length == 0, "forget all approvals for the selected device");
                    Click(guest, "Settings");
                    Click(guest, "Remembered devices");
                    guest.GetVisualDescendants().OfType<ComboBox>().Single(b => b.IsEffectivelyVisible).SelectedIndex = 0;
                    Dispatcher.UIThread.RunJobs();
                    Check(new ApprovedDevices(clientPath).Publishers.Length == 0, "ask next time removes the saved choice");
                }
            }
            finally { right.Close(); left.Close(); }
        }

        Session(hostPath, guestPath, true, true, true);
        var saved = new ApprovedDevices(hostPath);
        var device = saved.All.Single();
        var join = new JoinRequest(device.Device, "192.0.2.11", device.Access, device.Fingerprint);
        Check(saved.Allows(join) && !saved.Allows(join with
        {
            Fingerprint = null
        }) &&
            !saved.Allows(join with
            {
                Access = "Playlist and Azure editor access"
            }),
            "approval follows the TLS identity across addresses and never upgrades access");
        Session(hostPath, guestPath, false, null, true, true);
        Session(hostPath, guestPath, true, false, false);
        Session(hostPath, guestPath, false, null, false);
        Session(hostPath, other, true, false, false);
        Session(Path.Combine(root, "second-host"), guestPath, true, true, true);

        var source = Path.Combine(root, "songs-host");
        var target = Path.Combine(root, "songs-guest");
        var a = new Library(source);
        var b = new Library(target);
        var original = new Song(Guid.NewGuid(), "{title: Local A}\n[G]First");
        var otherSong = new Song(Guid.NewGuid(), "{title: Local B}\n[D]Second");
        a.Store(original);
        b.Store(otherSong);
        a.Save(new([new(original)]), true);
        b.Save(new([new(otherSong)]), true);
        a.Playlists.Save("Host arrangement", a.Last);
        b.Playlists.Save("Guest arrangement", b.Last);
        using var sender = new Stage(source, a);
        using var receiver = new Stage(target, b);
        var first = new Window { Content = sender, Width = 1200, Height = 830 };
        var second = new Window { Content = receiver, Width = 1200, Height = 830 };
        first.Show();
        second.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Click(sender, "Settings");
            Click(sender, "Publishing");
            Click(sender, "Library only");
            Click(sender, "Close");
            Click(sender, "Publish");
            Click(receiver, "Join");
            Click(receiver, "Enter address");
            receiver.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible).Text = $"127.0.0.1:{sender.PublisherPort}";
            Click(receiver, "Request to join");
            Check(WaitUntil(() => Find(sender, "Allow join") != null, 4), "library only requires approval");
            Click(sender, "Allow join");
            Check(WaitUntil(() => Shows(receiver, "Sync local library?"), 4), "library only waits for consent");
            Click(receiver, "Sync local library");
            Check(WaitUntil(() => a.Songs.ContainsKey(otherSong.Id) && b.Songs.ContainsKey(original.Id), 6),
                "library only exchanges songs both ways");
            Check(a.Playlists.Recent.Count() == 1 && b.Playlists.Recent.Count() == 1 &&
                Find(sender, "Release lead") == null && Find(receiver, "Follow") == null &&
                Shows(sender, "Local A") && Shows(receiver, "Local B"), "library only keeps playlists and navigation independent");
            Click(receiver, "Remove song");
            Click(receiver, "Leave");
            Click(sender, "Stop sharing");
            Check(new Library(target).Last.Items.Length == 0 && new Library(source).Last.Current?.Song.Id == original.Id,
                "library only preserves each musician's local playlist edits on exit");
        }
        finally { second.Close(); first.Close(); }
    }
}
