using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Worship;

// The publisher arbitrates all updates. A leadership change invalidates outstanding edits.
public record Request(string? Device, long Version, bool Take = false, Playlist? Edit = null, LocalRequest? Sync = null,
    bool? ControlProjector = null, ProjectionCue? Cue = null, bool Release = false, bool Live = false, Selection? Select = null,
    PlaylistChange? Modify = null);

// These identifiers are also stored in approvals or exchanged with older clients.
internal static class GroupWire
{
    internal const int ConnectionTimeoutSeconds = 12;
    internal const int ApprovalTimeoutSeconds = 60;
    internal const int ApprovalGraceSeconds = 10;

    internal const string Editor = "Playlist and Azure editor access";
    internal const string Reader = "Playlist and Azure read access";
    internal const string Library = "Two-way local song sync only";
    internal const string Everything = "Playlist and two-way local library sync";
    internal const string Playlist = "Playlist only";
    internal const string Device = "Nearby device";
    internal const string Declined = "The publisher declined your request.";
    internal const string RetryLead = "The playlist changed. Try taking the lead again.";
    internal const string Changed = "The leader or playlist changed. Try again.";
    internal const string Review = "The playlist changed. Review it before clearing.";
    internal const string LeaderKeyOnly = "Only the leader can change the current song’s key.";
    internal const string CannotShareSong = "Cannot add this song to the shared playlist.";
    internal const string SongRemoved = "That song is no longer in the playlist.";
    internal const string Host = "Publisher";
    internal const string PlayerPrefix = "Player ";
}

public record JoinRequest(string Device, string Address, string Access, string? Fingerprint = null, string? Container = null);

public record Reply(long Version, bool Leading, string Leader, Playlist? List, string? Error = null, LocalPage? Sync = null,
    ProjectorState? Projector = null, bool Live = false, Selection? Selection = null, bool Wake = false, bool SharedEditing = false);

// A cursor is meaningful only against the same playlist revision.
public record Selection(int Index, int Part, int? SequenceStep, Guid RowId = default, bool Holding = false)
{
    public static Selection From(Playlist list) => new(list.Index, list.Part, list.SequenceStep, list.Current?.RowId ?? Guid.Empty, list.Held != null);

    public Playlist Apply(Playlist list)
    {
        var held = Holding ? list.Held : null;
        var next = new Playlist(list.Items, Index, Part, SequenceStep) { Held = held };
        if (RowId != Guid.Empty && next.Current?.RowId != RowId)
        {
            if (list.Held?.RowId == RowId)
            {
                next = next with
                {
                    Index = list.Index,
                    Held = list.Held
                };
            }
            else
            {
                next = next with
                {
                    Index = Array.FindIndex(list.Items, e => e.RowId == RowId),
                    Held = null
                };
            }
        }

        if (next.Clamp() != next)
        {
            throw new InvalidDataException("Invalid playlist selection.");
        }

        return next;
    }
}

public record ProjectorState(string? Controller, bool Mine, ProjectionCue? Cue);

// Only reference a section in the shared playlist. Never send local lyrics or display settings.
public record ProjectionCue(Guid SongId, int Part, bool WholeSong = false)
{
    // A display-only lyric range, independent of the song and playlist position.
    public int LineStart
    {
        get; init;
    }

    public int LineCount
    {
        get; init;
    }

    public static ProjectionCue? From(Playlist list, bool wholeSong = false) => list.Current?.Song is { IsPrivate: false } song
        ? new(song.Id, list.Part, wholeSong) : null;

    public Playlist? Resolve(Playlist list)
    {
        if (list.Held is { } held && held.Song.Id == SongId && !held.Song.IsPrivate &&
            Part >= 0 && Part < held.Song.Chart.Sections.Length)
        {
            return list with
            {
                Part = Part,
                SequenceStep = null
            };
        }

        int index = Array.FindIndex(list.Items, e => e.Song.Id == SongId && !e.Song.IsPrivate);
        if (index < 0 || Part < 0 || Part >= list.Items[index].Song.Chart.Sections.Length)
        {
            return null;
        }

        return list with
        {
            Index = index,
            Part = Part,
            SequenceStep = null,
            Held = null
        };
    }
}

public sealed class Publisher : IDisposable
{
    private const int MaxConnections = 32;
    private const int MaxDeviceNameLength = 48;
    private const int ApprovalPollMilliseconds = 250;
    private const int AcceptRetryMilliseconds = 1_000;

    private readonly TcpListener listener;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object gate = new();
    private readonly SemaphoreSlim slots = new(MaxConnections);
    private Playlist list;
    private long version = 1;
    private long contentVersion = 1;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action? Changed;

    private void Notify(int peer)
    {
        changed.TrySetResult();
        changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (peer != 0)
        {
            Changed?.Invoke();
        }
    }

    private int? leader = 0; // Local publisher starts as leader. Release leaves the role open.
    private int lastPeer;
    private int? controller;
    private ProjectionCue? cue;
    private readonly LibraryAccess? grant;
    private readonly LocalCatalog? catalog;
    private readonly bool songsOnly;
    private readonly X509Certificate2 certificate;
    private readonly ApprovedDevices? approvals;
    private readonly Func<JoinRequest, CancellationToken, Task<bool>>? approve;
    private readonly SemaphoreSlim approvalQueue = new(1);

    public string Fingerprint => Pairing.Pin(certificate);

    public bool SharesLibrary => grant != null || catalog != null;

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public Publisher(Playlist initial, IPAddress? address = null, LibraryAccess? access = null,
        IEnumerable<Song>? localSongs = null, IEnumerable<NamedPlaylist>? localPlaylists = null,
        Func<JoinRequest, CancellationToken, Task<bool>>? approve = null, ApprovedDevices? approvals = null, bool songsOnly = false)
    {
        if (access != null && localSongs != null)
        {
            throw new ArgumentException("Choose one library mode.");
        }

        if (songsOnly && localSongs == null)
        {
            throw new ArgumentException("A local library is required.");
        }

        this.songsOnly = songsOnly;
        list = songsOnly ? new([]) : initial.ForGroup().IdentifyRows();
        list.Validate();
        grant = access;
        if (localSongs != null)
        {
            catalog = new LocalCatalog(localSongs, songsOnly ? null : localPlaylists);
        }

        this.approve = approve;
        this.approvals = approvals;
        certificate = approvals == null ? Pairing.CreateCertificate() : JoinIdentity.Open(approvals.Profile, true);
        listener = new(address ?? IPAddress.Any, 0);
        listener.Start();
        _ = Accept(lifetime.Token);
    }

    public Reply Local(Request request) => Apply(0, request);

    private async Task<bool> Admit(TcpClient socket, string? device, string? identity, CancellationToken token)
    {
        if (socket.Client.RemoteEndPoint is not IPEndPoint remote)
        {
            return false;
        }

        string name = new((device ?? "").Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '\'' or '’').Take(MaxDeviceNameLength).ToArray());
        string access = grant != null ? grant.Editor ? GroupWire.Editor : GroupWire.Reader
            : songsOnly ? GroupWire.Library
            : catalog != null ? GroupWire.Everything : GroupWire.Playlist;
        var join = new JoinRequest(string.IsNullOrWhiteSpace(name) ? GroupWire.Device : name,
            remote.Address.ToString(), access, identity, grant?.Container);
        if (approvals?.Allows(join) == true)
        {
            return true;
        }

        if (approve == null)
        {
            return false;
        }

        await approvalQueue.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Guests send no more frames until admitted. Dismiss an abandoned request
            // promptly so the next guest need not wait for the full timeout.
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            bool Withdrawn() => socket.Client.Poll(0, SelectMode.SelectRead);
            if (Withdrawn())
            {
                return false;
            }

            if (approvals?.Allows(join) == true)
            {
                return true;
            }

            var decision = approve(join, waiting.Token);
            try
            {
                while (!decision.IsCompleted)
                {
                    await Task.WhenAny(decision, Task.Delay(ApprovalPollMilliseconds, token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (Withdrawn())
                    {
                        return false;
                    }
                }

                return await decision.ConfigureAwait(false);
            }
            finally { waiting.Cancel(); }
        }
        finally { approvalQueue.Release(); }
    }

    private Reply Apply(int peer, Request request)
    {
        lock (gate)
        {
            // Library-only sessions never accept playlist edits, leadership or projector cues.
            if (songsOnly)
            {
                var songs = request.Sync is { } batch
                    ? catalog!.Exchange(batch with
                    {
                        Playlists = new(0, [])
                    }, _ => { }) : null;
                return new(version, false, "", request.Version == 0 ? list : null, Sync: songs, Live: request.Live);
            }

            var previous = (version, controller, cue);
            string? error = null;
            LocalPage? page = null;
            if (request.Sync is { } update && catalog != null)
            {
                page = catalog.Exchange(update, song =>
                {
                    if (!list.Items.Any(e => e.Song.Id == song.Id && e.Song.Source != song.Source))
                    {
                        return;
                    }

                    list = list.Replace(song);
                    contentVersion = ++version;
                });
            }

            if (request.Modify is { } change)
            {
                try
                {
                    if (change.Kind == PlaylistAction.Clear && request.Version < contentVersion)
                    {
                        throw new InvalidDataException(GroupWire.Review);
                    }

                    var next = change.Apply(list, leader != null, leader == peer);
                    next.Validate();
                    if (next != list)
                    {
                        list = next;
                        contentVersion = ++version;
                    }
                }
                catch (InvalidDataException ex) { error = ex.Message; }
            }
            else if (request.Take)
            {
                // Taking the lead publishes the musician's current position, even
                // if they were browsing a different song from the former leader.
                if (request.Select != null && (request.Version < contentVersion || request.Version > version))
                {
                    error = GroupWire.RetryLead;
                }
                else
                {
                    if (request.Select != null)
                    {
                        list = request.Select.Apply(list);
                    }

                    leader = peer;
                    version++;
                }
            }
            else if (request.Release && leader == peer)
            {
                leader = null;
                version++;
            }
            else if (request.Edit != null || request.Select != null)
            {
                if (peer != leader || request.Version != version)
                {
                    error = GroupWire.Changed;
                }
                else if (request.Select is { } selection)
                {
                    list = selection.Apply(list);
                    version++;
                }
                else
                {
                    request.Edit!.Validate();
                    list = request.Edit.IdentifyRows();
                    contentVersion = ++version;
                }
            }

            // Independent of playlist leadership and version. Polls can carry a new cue
            // without retransmitting charts or invalidating pending playlist edits.
            if (request.ControlProjector == true)
            {
                controller = peer;
                cue = null;
            }

            if (request.ControlProjector == false && controller == peer)
            {
                controller = null;
            }

            if (controller == null)
            {
                cue = null;
            }

            // Never infer a cue from the leader's restored/current playlist position.
            // An accepted edit can carry an explicit selection for the new version.
            else if (controller == peer && (request.Version == version || ((request.Edit != null || request.Select != null) && error == null)))
            {
                cue = request.Cue;
            }

            if (cue?.Resolve(list) == null)
            {
                cue = null;
            }

            static string Name(int id) => id == 0 ? GroupWire.Host : GroupWire.PlayerPrefix + id;
            if (previous != (version, controller, cue))
            {
                Notify(peer);
            }

            bool sendList = version != request.Version || error != null;
            bool cursor = sendList && request.Live && request.Version >= contentVersion && request.Version <= version;
            return new(version, peer == leader, leader is int idLeader ? Name(idLeader) : "",
                sendList && !cursor ? list : null, error, page,
                new(controller is int id ? Name(id) : null, controller == peer, cue),
                request.Live, cursor ? Selection.From(list) : null, SharedEditing: true);
        }
    }

    private async Task Accept(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient socket;
                try
                {
                    socket = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (SocketException) when (!token.IsCancellationRequested)
                {
                    // A pending accept can fail when the adapter wakes. Keep the
                    // wildcard listener and its port alive for the next guest.
                    await Task.Delay(AcceptRetryMilliseconds, token).ConfigureAwait(false);
                    continue;
                }

                if (!slots.Wait(0))
                {
                    socket.Dispose();
                    continue;
                }

                _ = Serve(socket, ++lastPeer, token);
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task Serve(TcpClient socket, int peer, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            socket.NoDelay = true;
            linked.CancelAfter(TimeSpan.FromSeconds(GroupWire.ConnectionTimeoutSeconds));
            using var transport = socket.GetStream();
            using var stream = new SslStream(transport);
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                // Self-signed client identities are authorized in Admit, never
                // by display name. Older clients without one still get a prompt.
                ClientCertificateRequired = approvals != null,
                RemoteCertificateValidationCallback = (_, _, _, errors) => errors is SslPolicyErrors.None
                    or SslPolicyErrors.RemoteCertificateChainErrors or SslPolicyErrors.RemoteCertificateNotAvailable,
                AllowTlsResume = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, linked.Token).ConfigureAwait(false);
            string? identity = stream.RemoteCertificate is X509Certificate2 client ? JoinIdentity.Id(client) : null;
            bool joined = false;
            Task? wake = null;
            while (!token.IsCancellationRequested)
            {
                linked.CancelAfter(TimeSpan.FromSeconds(GroupWire.ConnectionTimeoutSeconds));
                var reading = Frame.Read(stream, WireJson.Default.Request, linked.Token);
                // One wake per outstanding read coalesces bursts. This loop remains
                // the only writer, so notifications cannot interleave with a reply.
                if (wake != null && await Task.WhenAny(reading, wake).ConfigureAwait(false) == wake && !reading.IsCompleted)
                {
                    await Frame.Send(stream, new Reply(0, false, "", null, Wake: true), WireJson.Default.Reply, linked.Token).ConfigureAwait(false);
                }

                var request = await reading.ConfigureAwait(false);
                if (!joined)
                {
                    linked.CancelAfter(TimeSpan.FromSeconds(GroupWire.ApprovalTimeoutSeconds));
                    if (!await Admit(socket, request.Device, identity, linked.Token).ConfigureAwait(false))
                    {
                        await Frame.Send(stream, new Reply(0, false, "", null, GroupWire.Declined), WireJson.Default.Reply, linked.Token);
                        return;
                    }

                    // The first frame identifies the device. Never apply edits from it.
                    request = new(null, 0, Live: request.Live);
                    linked.CancelAfter(TimeSpan.FromSeconds(GroupWire.ConnectionTimeoutSeconds));
                }

                Reply reply;
                lock (gate)
                {
                    reply = Apply(peer, request);
                    wake = request.Live ? changed.Task : null;
                }

                await Frame.Send(stream, reply, WireJson.Default.Reply, linked.Token).ConfigureAwait(false);
                if (!joined)
                {
                    var invitation = songsOnly ? "SONGS" : grant == null ? catalog == null ? "PLAYLIST" : "LOCAL" : (grant.Editor ? "E" : "R") + grant.Secret;
                    await Frame.Send(stream, invitation, WireJson.Default.String, linked.Token).ConfigureAwait(false);
                }

                joined = true;
            }
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException or OperationCanceledException or JsonException or InvalidDataException or ObjectDisposedException)
        {
            // One failed connection must not end the publication.
        }
        finally
        {
            socket.Dispose();
            slots.Release();
            lock (gate)
            {
                bool notify = controller == peer || leader == peer;
                if (controller == peer)
                {
                    controller = null;
                    cue = null;
                }

                if (leader == peer)
                {
                    leader = null;
                    version++;
                }

                if (notify)
                {
                    Notify(peer);
                }
            }
        }
    }

    public void Dispose()
    {
        lifetime.Cancel();
        listener.Stop();
        certificate.Dispose();
        lifetime.Dispose();
    }
}

public sealed class Peer(string? profile = null, string? deviceName = null) : IDisposable
{
    private const int ReplyTimeoutSeconds = 8;

    private readonly TcpClient socket = new() { NoDelay = true };
    private X509Certificate2? identity;

    public string? PublisherId
    {
        get; private set;
    }

    private Stream? channel;

    public event Action? Changed;

    private Task<Reply>? reading;

    private async Task<Reply> ReadLive(Stream stream)
    {
        while (true)
        {
            var reply = await Frame.Read(stream, WireJson.Default.Reply, CancellationToken.None).ConfigureAwait(false);
            if (!reply.Wake)
            {
                return reply;
            }

            Changed?.Invoke();
        }
    }

    public LibraryAccess? Invitation
    {
        get; private set;
    }

    public bool OffersLocalSync
    {
        get; private set;
    }

    public bool SongsOnly
    {
        get; private set;
    }

    public async Task<Reply> Join(string host, int port, string? fingerprint = null, CancellationToken cancellation = default,
        Action? awaitingApproval = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(GroupWire.ConnectionTimeoutSeconds));
        try
        {
            await socket.ConnectAsync(host, port, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException(Messages.PublisherTimeout);
        }

        var tls = new SslStream(socket.GetStream(), false, (_, cert, _, errors) =>
        {
            if (cert is not X509Certificate2 local || errors is not (SslPolicyErrors.RemoteCertificateChainErrors or SslPolicyErrors.None))
            {
                return false;
            }

            if (fingerprint != null)
            {
                return Pairing.Pin(local).Equals(fingerprint, StringComparison.OrdinalIgnoreCase);
            }

            // Manual address: trust the self-signed session certificate at the selected endpoint.
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(local);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return local.Subject == local.Issuer && chain.Build(local);
        });
        channel = tls;
        if (profile != null)
        {
            identity = JoinIdentity.Open(profile, false);
        }

        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "worshipinc.local",
            ClientCertificates = identity == null ? null : new X509CertificateCollection { identity },
            AllowTlsResume = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, timeout.Token);
        if (tls.RemoteCertificate is X509Certificate2 server)
        {
            PublisherId = JoinIdentity.Id(server);
        }

        timeout.CancelAfter(TimeSpan.FromSeconds(GroupWire.ApprovalTimeoutSeconds + GroupWire.ApprovalGraceSeconds));
        await Frame.Send(channel, new Request(deviceName ?? Environment.MachineName, 0, Live: Changed != null), WireJson.Default.Request, timeout.Token);
        awaitingApproval?.Invoke();
        Reply result;
        try
        {
            result = await Frame.Read(channel, WireJson.Default.Reply, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new IOException(Messages.PublisherTimeout);
        }

        if (result.List != null)
        {
            result.List.Validate();
            var grant = await Frame.Read(channel, WireJson.Default.String, timeout.Token);
            if (result.Live)
            {
                reading = ReadLive(channel);
            }

            if (grant == "PLAYLIST")
            {
                return result;
            }

            if (grant is "LOCAL" or "SONGS")
            {
                OffersLocalSync = true;
                SongsOnly = grant == "SONGS";
                return result;
            }

            if (grant.Length < 2 || grant[0] is not ('E' or 'R'))
            {
                throw new InvalidDataException("Invalid library invitation.");
            }

            Invitation = new LibraryAccess(grant[1..], grant[0] == 'E');
        }

        return result;
    }

    // Callers serialize requests on this connection.
    public async Task<Reply> Exchange(Request request)
    {
        request.Edit?.Validate();
        if (request.Sync != null)
        {
            if (!OffersLocalSync)
            {
                throw new InvalidOperationException(Messages.NoLocalSync);
            }

            LocalCatalog.Validate(request.Sync.Changes);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ReplyTimeoutSeconds));
        var stream = channel ?? throw new InvalidOperationException(Messages.JoinFirst);
        await Frame.Send(stream, request with
        {
            Live = reading != null
        }, WireJson.Default.Request, timeout.Token);
        var reply = reading == null ? await Frame.Read(stream, WireJson.Default.Reply, timeout.Token)
            : await reading.WaitAsync(timeout.Token);
        if (reading != null)
        {
            reading = ReadLive(stream);
        }

        reply.List?.Validate();
        if (reply.Sync != null)
        {
            LocalCatalog.Validate(reply.Sync.Changes);
        }

        return reply;
    }

    public void Dispose()
    {
        channel?.Dispose();
        socket.Dispose();
        identity?.Dispose();
    }
}

internal static class Pairing
{
    public static string Pin(X509Certificate certificate) =>
        certificate.GetCertHashString(HashAlgorithmName.SHA256)[..Room.PinHexLength];

    public static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return CreateCertificate(key, true);
    }

    public static X509Certificate2 CreateCertificate(ECDsa key, bool publisher)
    {
        var request = new CertificateRequest(publisher ? "CN=worshipinc.local" : "CN=Worship Inc device", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        if (!publisher)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, false));
        }

        var now = DateTimeOffset.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
        // Schannel needs a key it can acquire through the Windows certificate provider.
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }
}

internal static class Frame
{
    private const int MaxCombinedPayloadBytes = 4_096;

    private const int Limit = 8 * 1024 * 1024;

    public static async Task Send<T>(Stream stream, T data, JsonTypeInfo<T> type, CancellationToken token)
    {
        var buffer = JsonSerializer.SerializeToUtf8Bytes(data, type);
        if (buffer.Length > Limit)
        {
            throw new InvalidDataException(Messages.PlaylistTooLarge);
        }

        // A small selection or cue should travel in one TLS record.
        bool combine = buffer.Length <= MaxCombinedPayloadBytes;
        var packet = new byte[combine ? 4 + buffer.Length : 4];
        BinaryPrimitives.WriteInt32BigEndian(packet, buffer.Length);
        if (combine)
        {
            buffer.CopyTo(packet, 4);
        }

        await stream.WriteAsync(packet, token).ConfigureAwait(false);
        if (!combine)
        {
            await stream.WriteAsync(buffer, token).ConfigureAwait(false);
        }
    }

    public static async Task<T> Read<T>(Stream stream, JsonTypeInfo<T> type, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length is < 1 or > Limit)
        {
            throw new InvalidDataException("Invalid packet.");
        }

        var buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize(buffer, type) ?? throw new InvalidDataException("Empty packet.");
    }
}
