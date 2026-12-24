using System.Net;
using Worship;

internal static partial class Program
{
    private static async Task LocalChecks(string root)
    {
        var a = new Library(Path.Combine(root, "host"));
        var guestPath = Path.Combine(root, "guest");
        var b = new Library(guestPath);
        var c = new Library(Path.Combine(root, "third"));
        var song = a.Last.Items[0].Song;
        var mine = a.PrivateCopy(song, "My alternate chart");
        var secret = new Song(Guid.NewGuid(), "{title: Private original}\nMy own words") { IsPrivate = true };
        b.Store(secret);
        var again = new Library(guestPath).Songs[secret.Id];
        Check(again.IsPrivate && again.Source == secret.Source && mine.Id != song.Id && mine.Chart.Title == "My alternate chart" &&
            mine.IsPrivate && mine.Chart.Sections.Length == song.Chart.Sections.Length, "named private copies and private originals persist");
        try
        {
            a.PrivateCopy(song, song.Chart.Title);
            throw new Exception("Duplicate private title");
        }
        catch (InvalidDataException) { Check(true, "require a different copy title"); }
        var mixed = a.Last.Add(mine);
        using var plain = new Publisher(mixed, IPAddress.Loopback, approve: AllowTestJoin);
        Check(plain.Local(new(null, 0)).List!.Items.All(i => i.Song.Id != mine.Id), "exclude private songs from playlist-only publishing");
        var server = new FakeLibrary();
        var cloud = new CloudLibrary(guestPath, b, new LibraryAccess(EditUrl, true), server);
        cloud.Share([secret.Id]);
        await cloud.Sync();
        Check(server.Files.Count == 0 && cloud.Pending == 0, "Azure bulk sharing excludes private songs");

        var original = new Song(Guid.NewGuid(), "{title: Addition}\n[G]New chart from a guest");
        b.Store(original);
        for (int i = 0; i < 135; i++)
        {
            a.Store(new(Guid.NewGuid(), $"{{title: Song {i}}}\n[C]Test"));
        }

        using var hostSync = new LocalSync(a);
        using var publisher = new Publisher(mixed, IPAddress.Loopback, localSongs: hostSync.PublicSongs, approve: AllowTestJoin);
        using var first = new Peer();
        using var second = new Peer();
        var joined = await first.Join("127.0.0.1", publisher.Port, publisher.Fingerprint);
        await second.Join("127.0.0.1", publisher.Port, publisher.Fingerprint);
        Check(first.OffersLocalSync && first.Invitation == null && joined.List!.Items.Length == 3 &&
            joined.Sync == null, "encrypted local invitation sends no SAS or library before opt-in");
        try
        {
            await first.Exchange(new(null, 0, Edit: mixed));
            throw new Exception("Private playlist was sent");
        }
        catch (InvalidDataException) { Check(true, "reject private playlist updates before transmission"); }
        using var guestSync = new LocalSync(b);
        using var thirdSync = new LocalSync(c);
        async Task Cycle(LocalSync sync, Peer? connection = null)
        {
            var request = new Request(null, 0, Sync: sync.Request());
            var reply = connection == null ? publisher.Local(request) : await connection.Exchange(request);
            if (reply.Sync == null || reply.Sync.Changes.Length > 64 ||
                reply.Sync.Changes.Any(r => r.Song.Id == secret.Id || r.Song.Id == mine.Id))
            {
                throw new Exception("Invalid library batch");
            }

            sync.Receive(reply.Sync);
        }

        async Task Drain(LocalSync sync, Peer? connection = null)
        {
            for (int i = 0; i < 16; i++)
            {
                await Cycle(sync, connection);
                if (sync.Ready)
                {
                    return;
                }
            }

            throw new Exception("Sync stalled");
        }

        await Drain(guestSync, first);
        await Drain(thirdSync, second);
        await Drain(hostSync);
        Check(a.Songs.ContainsKey(original.Id) && c.Songs.ContainsKey(original.Id) && c.Songs.Count == 139 &&
            b.Songs.Count == 140 && !a.Songs.ContainsKey(secret.Id) && !b.Songs.ContainsKey(mine.Id),
            "three devices merge multiple pages, including non-playlist songs, and keep private songs local");
        b.Store(song);
        Check(guestSync.Ready && guestSync.Request().Changes.Length == 0, "unchanged saves leave no pending upload");
        b.Store(new(song.Id, "{title: From guest}\n[D]Together"));
        await Drain(guestSync, first);
        await Drain(hostSync);
        await Drain(thirdSync, second);
        Check(a.Songs[song.Id].Chart.Title == "From guest" && c.Songs[song.Id].Chart.Title == "From guest" &&
            publisher.Local(new(null, 0)).List!.Items[0].Song.Chart.Title == "From guest",
            "non-leader edit reaches the host, another peer and the live playlist");
        b.Store(new(song.Id, "{title: First edit}\n[C]First"));
        c.Store(new(song.Id, "{title: Second edit}\n[D]Second"));
        await Drain(guestSync, first);
        await Drain(thirdSync, second);
        Check(thirdSync.Conflicts == 1 && c.Songs[song.Id].Chart.Title == "First edit" &&
            c.Songs.Values.Any(s => s.IsPrivate && s.Source.EndsWith("[D]Second")), "preserve concurrent draft as renamed private copy");
        guestSync.Dispose();
        var reopened = new Library(guestPath);
        reopened.Store(new(song.Id, "{title: Offline}\n[G]Saved"));
        using var resumed = new LocalSync(reopened);
        await Drain(resumed, first);
        await Drain(hostSync);
        Check(a.Songs[song.Id].Chart.Title == "Offline" && resumed.Conflicts == 0,
            "reconnect and push a non-conflicting offline edit");
        Check((await first.Exchange(new(null, 0, Sync: resumed.Request()))).Sync!.Changes.Length == 0,
            "idle library polls omit unchanged charts");
    }

    private static async Task CheckLargeLibrary(Library source, string target)
    {
        var receiver = new Library(target);
        using var sync = new LocalSync(receiver);
        using var host = new Publisher(new([]), IPAddress.Loopback, localSongs: source.Songs.Values, approve: AllowTestJoin);
        using var peer = new Peer();
        await peer.Join("127.0.0.1", host.Port, host.Fingerprint);
        for (int i = 0; i < source.Songs.Count + 10 && !sync.Ready; i++)
        {
            var reply = await peer.Exchange(new(null, 1, Sync: sync.Request()));
            sync.Receive(reply.Sync!);
        }

        var saved = new Library(target);
        Check(sync.Ready && source.Songs.Values.All(s => saved.Songs[s.Id].Source == s.Source),
            "complete legacy library survives encrypted local transfer and restart");
    }
}
