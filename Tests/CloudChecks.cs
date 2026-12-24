using Azure;
using System.Net;
using System.Security.Authentication;
using System.Text;
using Worship;

internal static partial class Program
{
    private const string Root = "https://demo123.blob.core.windows.net/charts";
    private const string Signature = "fakeSignatureOnly%2B%2F%3D";
    private const string ReadUrl = Root + "?sv=2023-11-03&sr=c&sp=rl&sig=" + Signature;
    private const string EditUrl = Root + "?sv=2023-11-03&sr=c&sp=rcwl&sig=" + Signature;

    private static async Task CloudChecks(string folder)
    {
        var keys = new LibraryKeys(EditUrl, ReadUrl);
        var editor = keys.Editor!;
        var reader = keys.Reader!;
        Check(editor.ToString() == Root && editor.Editor && !reader.Editor, "parse and redact container credentials");
        foreach (string bad in new[] { EditUrl,ReadUrl.Replace("https:","http:"),ReadUrl.Replace("sr=c","sr=b"),
            ReadUrl.Replace("windows.net","windows.net.example.org"),ReadUrl.Replace("sp=rl","sp=rld") })
        {
            try
            {
                _ = new LibraryAccess(bad, false);
                throw new Exception("Unsafe credential accepted");
            }
            catch (InvalidDataException) { }
        }

        Check(true, "reject over-privileged reader, insecure or non-container URLs");
        if (OperatingSystem.IsWindows())
        {
            var vault = new LibrarySecrets(folder);
            vault.Save(keys);
            Check(vault.Load()!.Reader!.Container == Root && !Encoding.UTF8.GetString(File.ReadAllBytes(
                Path.Combine(folder, "azure.credential"))).Contains(Signature), "DPAPI save and reopen");
            vault.Remove();
            Check(vault.Load() == null, "disconnect removes local credential");
        }

        using (var host = new Publisher(new([]), IPAddress.Loopback, reader, approve: AllowTestJoin))
        {
            using var guest = new Peer();
            var response = await guest.Join("127.0.0.1", host.Port, host.Fingerprint);
            Check(response.List != null && guest.Invitation?.Editor == false && guest.Invitation.Container == Root,
                "encrypted library invitation with publisher pin");
            Check((await guest.Exchange(new(null, response.Version, true))).Leading, "playlist continues over TLS");
            using var bad = new Peer();
            using var locked = new Publisher(new([]), IPAddress.Loopback, reader, approve: (_, _) => Task.FromResult(false));
            var denied = await bad.Join("127.0.0.1", locked.Port, locked.Fingerprint);
            Check(denied.Error != null && denied.List == null && bad.Invitation == null, "denial releases neither playlist nor SAS");
            using var impostor = new Peer();
            try
            {
                await impostor.Join("127.0.0.1", host.Port, (host.Fingerprint[0] == 'F' ? "E" : "F") + host.Fingerprint[1..]);
                throw new Exception("Invalid pin accepted");
            }
            catch (AuthenticationException) { Check(impostor.Invitation == null, "reject mismatched publisher pin"); }
        }

        var server = new FakeLibrary();
        var pa = Path.Combine(folder, "A");
        var pb = Path.Combine(folder, "B");
        var a = new Library(pa);
        var b = new Library(pb);
        var me = new CloudLibrary(pa, a, editor, server);
        var you = new CloudLibrary(pb, b, editor, server);
        var id = Guid.NewGuid();
        Song Make(string lyric) => new(id, "{title: Demo}\n{key: C}\n[C]" + lyric);
        a.Store(Make("First"));
        await me.Sync();
        Check(server.Files.Count == 0, "connect never uploads personal songs");
        me.Share([id]);
        await me.Sync();
        await you.Sync();
        Check(b.Songs[id].Source == Make("First").Source && server.Files.Count == 1, "share one song and download it");
        me.Edit(Make("Alice"));
        you.Edit(Make("Bob"));
        server.Offline = true;
        try
        {
            await you.Sync();
        }
        catch (IOException) { }
        b = new Library(pb);
        you = new CloudLibrary(pb, b, editor, server);
        Check(you.Pending == 1 && b.Songs[id].Source == Make("Bob").Source, "offline edits survive restart");
        server.Offline = false;
        await me.Sync();
        await you.Sync();
        var conflict = you.Find(id)!;
        Check(you.Conflicts == 1 && server.Files[id].Text == Make("Alice").Source, "stale editor cannot overwrite another member");
        you.Resolve(conflict, Resolution.KeepBoth, await you.Preview(conflict.Conflict!));
        Check(b.Songs[id].Source == Make("Alice").Source && b.Songs.Values.Any(s => s.IsPrivate && s.Source.EndsWith("[C]Bob")),
            "keep both preserves personal draft");
        you.Edit(Make("Newer"));
        server.Race = true;
        await you.Sync();
        Check(you.Conflicts == 1 && you.Pending == 1, "412 during upload retains pending version");
        you.Resolve(you.Find(id)!, Resolution.ReplaceShared);
        await you.Sync();
        Check(server.Files[id].Text == Make("Newer").Source, "explicit replacement uses reviewed ETag");
        var first = (await you.History(id)).First();
        you.Restore(you.Find(id)!, first, await you.Preview(first));
        await you.Sync();
        Check(server.Files[id].Text == Make("First").Source, "version restore is a conditional new revision");
        you.Archive(id, true);
        await you.Sync();
        await me.Sync();
        Check(me.Find(id)!.Archived && server.Files.ContainsKey(id), "archive without deleting");
        var readOnly = new CloudLibrary(pa, a, reader, server);
        try
        {
            readOnly.Edit(Make("Forbidden"));
            throw new Exception("Reader changed shared song");
        }
        catch (InvalidOperationException) { Check(readOnly.Pending == 0, "reader cannot write"); }
        await server.Write(new Song(Guid.NewGuid(), "Not a chart"), false, null, "", default);
        you.Edit(Make("Editing"));
        server.OnWrite = () => you.Edit(Make("Later edit"));
        await you.Sync();
        Check(you.Skipped == 1 && server.Files[id].Text == Make("Editing").Source && you.Pending == 1,
            "unreadable chart does not block other uploads or drop edits during a save");
        await you.Sync();
        Check(you.Pending == 0 && server.Files[id].Text == Make("Later edit").Source, "upload later edit on the next pass");
        var transport = new BlobHttp(id);
        var azure = new AzureSongs(editor, transport);
        var item = (await azure.List(null, default)).Single();
        Check((await azure.Read(item, default)) == BlobHttp.Source && item.Tag == "\"abc\"", "Azure SDK list and conditional download");
        var historical = (await azure.List(id, default)).Single();
        Check(historical.Version != null && await azure.Read(historical, default) == BlobHttp.Source && transport.ReadVersion,
            "Azure SDK reads historical blobs by version ID");
        await azure.Write(Make("Test"), false, null, "Test", default);
        await azure.Write(Make("New"), false, item.Tag, "Test", default);
        Check(transport.Created && transport.Updated && transport.Signed, "Azure SDK SAS and conditional creation and update");
        transport.Created = transport.Updated = false;
        var playlist = (await azure.ListPlaylists(default)).Single();
        await azure.WritePlaylist(id, "{}", null, default);
        await azure.WritePlaylist(id, "{}", playlist.Tag, default);
        Check(await azure.ReadPlaylist(playlist, default) == "{}" && transport.Created && transport.Updated &&
            transport.Signed, "Azure SDK lists, conditionally writes and reads playlists in their own folder");
    }

    private sealed class FakeLibrary : ICloudSongs
    {
        public readonly Dictionary<Guid, (RemoteSong Info, string Text)> Files = [];
        public readonly Dictionary<Guid, (RemoteSong Info, string Text)> Playlists = [];

        public Task<List<RemoteSong>> ListPlaylists(CancellationToken token) =>
            Task.FromResult(Playlists.Values.Select(s => s.Info).ToList());

        public Task<string> ReadPlaylist(RemoteSong item, CancellationToken token) =>
            Task.FromResult(Playlists[item.Id].Text);

        public Task<string> WritePlaylist(Guid id, string json, string? ifMatch, CancellationToken token)
        {
            if (Playlists.GetValueOrDefault(id).Info?.Tag != ifMatch)
            {
                throw new RequestFailedException(412, "Conflict");
            }

            var tag = Guid.NewGuid().ToString();
            Playlists[id] = (new(id, tag, false, "Test", DateTimeOffset.UtcNow), json);
            return Task.FromResult(tag);
        }

        private readonly List<(RemoteSong Info, string Text)> versions = [];
        public bool Offline, Race;
        public Action? OnWrite;

        public Task<List<RemoteSong>> List(Guid? historyFor, CancellationToken token)
        {
            if (Offline)
            {
                throw new IOException();
            }

            return Task.FromResult(historyFor == null ? Files.Values.Select(s => s.Info).ToList() :
                versions.Where(s => s.Info.Id == historyFor).Select(s => s.Info).ToList());
        }

        public Task<string> Read(RemoteSong item, CancellationToken token) =>
            Task.FromResult(versions.Single(s => s.Info.Tag == item.Tag).Text);

        public Task<string> Write(Song song, bool archived, string? ifMatch, string editor, CancellationToken token)
        {
            var notify = OnWrite;
            OnWrite = null;
            notify?.Invoke();
            if (Race)
            {
                Race = false;
                Add(new(song.Id, "{title: Another}\nChange"), false);
            }

            if (Files.GetValueOrDefault(song.Id).Info?.Tag != ifMatch)
            {
                throw new RequestFailedException(412, "Conflict");
            }

            return Task.FromResult(Add(song, archived));
        }

        private string Add(Song song, bool archived)
        {
            string rev = (versions.Count + 1).ToString();
            var item = new RemoteSong(song.Id, rev, archived, "Test", DateTimeOffset.UtcNow, rev);
            Files[song.Id] = (item, song.Source);
            versions.Add((item, song.Source));
            return rev;
        }
    }

    // Real Azure SDK, in-memory HTTP responses. No Azure account, DNS or network involved.
    private sealed class BlobHttp(Guid id) : HttpMessageHandler
    {
        public const string Source = "{title: Cloud}\n[G]Hello";
        public bool Created, Updated, ReadVersion, Signed = true;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            bool playlist = uri.AbsolutePath.Contains("/playlists/") || uri.Query.Contains("prefix=playlists");
            Signed &= uri.Query.Contains("sig=" + Signature, StringComparison.OrdinalIgnoreCase);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (request.Method == HttpMethod.Put)
            {
                if (playlist && (uri.AbsolutePath != $"/charts/playlists/{id}.json" ||
                    await request.Content!.ReadAsStringAsync(token) != "{}"))
                {
                    throw new Exception("Incorrect playlist path or body.");
                }

                Created |= request.Headers.IfNoneMatch.Any(t => t.Tag == "*");
                Updated |= request.Headers.IfMatch.Any(t => t.Tag == "\"abc\"");
                response.StatusCode = HttpStatusCode.Created;
            }
            else if (uri.Query.Contains("comp=list"))
            {
                var version = uri.Query.Contains("versions", StringComparison.OrdinalIgnoreCase) ?
                    "<VersionId>2026-12-20T12:00:00.0000000Z</VersionId>" : "";
                response.Content = new StringContent($"""
                <EnumerationResults ServiceEndpoint="{Root}" ContainerName="charts"><Blobs><Blob>
                <Name>{(playlist ? $"playlists/{id}.json" : $"songs/{id}.cho")}</Name>{version}<Properties><Last-Modified>Sun, 20 Dec 2026 12:00:00 GMT</Last-Modified>
                <Etag>abc</Etag><Content-Length>{Source.Length}</Content-Length><BlobType>BlockBlob</BlobType></Properties>
                <Metadata><archived>0</archived></Metadata></Blob></Blobs><NextMarker/></EnumerationResults>
                """, Encoding.UTF8, "application/xml");
            }
            else
            {
                ReadVersion |= uri.Query.Contains("versionid=2026-12-20", StringComparison.OrdinalIgnoreCase);
                if (!request.Headers.IfMatch.Any(t => t.Tag == "\"abc\""))
                {
                    throw new Exception("Expected If-Match");
                }

                response.Content = new StringContent(playlist ? "{}" : Source);
            }

            response.Headers.ETag = new("\"abc\"");
            response.Content.Headers.LastModified = DateTimeOffset.UtcNow;
            return response;
        }
    }
}
