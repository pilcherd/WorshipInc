using System.Net;
using Worship;

internal static partial class Program
{
    private static async Task PlaylistChecks(string folder)
    {
        string path = Path.Combine(folder, "publisher");
        var host = new Library(path);
        var guest = new Library(Path.Combine(folder, "guest"));
        var song = host.Last.Current!.Song;
        var list = host.Last.Add(song).Transpose(2).Move(-1) with
        {
            Part = 1
        };
        var saved = host.Playlists.Save("Morning", list);
        var second = host.Playlists.Save("Evening", host.Last);
        host.Save(list, true, saved.Reference);
        host = new Library(path);
        var restored = host.Playlists.Open(saved.Reference);
        Check(host.LastNamed == saved.Reference && restored.Index == 2 && restored.Part == 1 &&
            restored.Items[0].Shift == 2 && restored.Current!.Song.Id == song.Id &&
            host.Playlists.Recent.First().List.Id == second.Id, "named lists restore repeats, keys, selected section and latest-first order");
        saved = host.Playlists.Save("Morning", list.Move(1), saved.Reference);
        Check(host.Playlists.Recent.First().List.Id == saved.Id && host.Playlists.Recent.Count() == 2,
            "updating a named list moves it to the top without duplicating it");
        try
        {
            host.Playlists.Save(" morning ", list);
            throw new Exception("duplicate name accepted");
        }
        catch (InvalidOperationException) { Check(true, "avoid duplicate names and accidental overwrite"); }
        var secret = host.PrivateCopy(song, "Private");
        var hidden = host.Playlists.Save("Secret", list.Add(secret));
        var rehearsal = host.Playlists.Save("Rehearsal", list, isPrivate: true);
        rehearsal = host.Playlists.Save("Rehearsal", list.Move(1), rehearsal.Reference);
        var reopened = new Library(path);
        Check(reopened.Playlists.Active(rehearsal.Reference)?.LocalOnly == true &&
            reopened.Playlists.Open(rehearsal.Reference).Index == 3 && list.Items.All(i => !i.Song.IsPrivate),
            "private playlist of public songs stays private through edits and restart");
        try
        {
            reopened.Playlists.Open(rehearsal.Reference, forGroup: true);
            throw new Exception("private playlist opened live");
        }
        catch (InvalidOperationException) { Check(true, "a private playlist cannot replace a live playlist"); }
        for (int i = 0; i < 6; i++)
        {
            host.Playlists.Save($"Service {i}", list);
        }

        using var a = new LocalSync(host);
        using var b = new LocalSync(guest);
        using var publisher = new Publisher(list, IPAddress.Loopback, localSongs: a.PublicSongs, localPlaylists: a.PublicPlaylists, approve: AllowTestJoin);
        using var peer = new Peer();
        await peer.Join("127.0.0.1", publisher.Port, publisher.Fingerprint);
        async Task Drain(LocalSync sync)
        {
            for (int i = 0; i < 20; i++)
            {
                var req = new Request(null, 1, Sync: sync.Request());
                var page = sync == a ? publisher.Local(req) : await peer.Exchange(req);
                sync.Receive(page.Sync!);
                if (sync.Ready)
                {
                    return;
                }
            }

            throw new Exception("Playlist sync did not complete.");
        }

        await Drain(b);
        Check(guest.Playlists.Recent.Count() == 8 && guest.Playlists.Find(hidden.Id) == null &&
            guest.Playlists.Find(rehearsal.Id) == null && guest.Playlists.Open(saved.Reference).Index == 3,
            "LAN excludes private playlists and playlists containing private songs");
        var draft = guest.Playlists.Save("Guest draft", guest.Last, isPrivate: true);
        await Drain(b);
        await Drain(a);
        Check(host.Playlists.Find(draft.Id) == null, "a guest's private playlist stays off the publisher");
        draft = guest.Playlists.Save("Guest draft", guest.Last, draft.Reference, isPrivate: false);
        await Drain(b);
        await Drain(a);
        Check(host.Playlists.Active(draft.Reference)?.List.Change == draft.Change, "clearing Private allows playlist sync");
        var prior = draft;
        draft = guest.Playlists.Save("Guest draft", guest.Last.Select(1), prior.Reference, isPrivate: true);
        await Drain(b);
        await Drain(a);
        Check(host.Playlists.Active(prior.Reference)?.List.Change == prior.Change &&
            guest.Playlists.Find(draft.Id)?.LocalOnly == true, "switching to private keeps edits local and leaves prior copies alone");
        var revision = guest.Playlists.Save("Morning", guest.Last, saved.Reference);
        guest.Playlists.Delete(second.Reference);
        await Drain(b);
        await Drain(a);
        Check(host.Playlists.Open(revision.Reference).Items.Length == 3 && host.Playlists.Find(second.Id)!.List.Deleted &&
            publisher.Local(new(null, 0)).List!.Items.Length == 4, "LAN syncs updates and deletion without changing the live playlist");
        var server = new FakeLibrary();
        var one = Path.Combine(folder, "one");
        var two = Path.Combine(folder, "two");
        var x = new Library(one);
        var y = new Library(two);
        var edit = new LibraryAccess(EditUrl, true);
        var cloud = new CloudLibrary(one, x, edit, server);
        var reader = new CloudLibrary(two, y, new LibraryAccess(ReadUrl, false), server);
        var personal = x.Playlists.Save("Azure service", list);
        var offline = x.Playlists.Save("Personal practice", list, isPrivate: true);
        try
        {
            cloud.SharePlaylist(offline.Reference);
            throw new Exception("private playlist queued for Azure");
        }
        catch (InvalidOperationException) { Check(cloud.Pending == 0, "private playlist cannot queue Azure uploads"); }
        await cloud.Sync();
        Check(server.Playlists.Count == 0, "connecting to Azure leaves personal lists local");
        cloud.SharePlaylist(personal.Reference);
        await cloud.Sync();
        await reader.Sync();
        var downloaded = y.Playlists.Recent.Single().List;
        Check(downloaded.Open(y).Items.Length == 4 && downloaded.Items[0].Song != song.Id &&
            downloaded.Open(y).Current!.Shift == 2 && server.Files.Count == 3 && server.Playlists.Count == 1,
            "Azure playlist sharing maps blob IDs to local charts and preserves keys and repeats");
        try
        {
            reader.DeletePlaylist(downloaded.Reference);
            throw new Exception("read-only delete allowed");
        }
        catch (InvalidOperationException) { Check(true, "read-only playlist cannot be deleted"); }
        var other = new CloudLibrary(two, y, edit, server);
        other.UpdatePlaylist(downloaded.Reference, downloaded.Open(y).Move(-1));
        var updated = cloud.UpdatePlaylist(personal.Reference, list.Move(1));
        cloud = new CloudLibrary(one, new Library(one), edit, server);
        Check(cloud.Pending == 1, "pending Azure playlist survives restart");
        await cloud.Sync();
        await other.Sync();
        Check(other.RecoveredPlaylists == 1 && y.Playlists.Recent.Any(r => r.LocalOnly && r.List.Index == 1) &&
            other.SharedPlaylists.Single().List.Index == 3, "concurrent Azure saves preserve the losing arrangement as a local copy");
        cloud.DeletePlaylist(updated.Reference);
        await cloud.Sync();
        await other.Sync();
        Check(other.SharedPlaylists.Single().List.Deleted && y.Playlists.Recent.Count() == 1 && server.Files.Count == 3,
            "Azure deletion hides the shared playlist without deleting songs");
    }
}
