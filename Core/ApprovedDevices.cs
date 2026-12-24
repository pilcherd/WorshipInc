using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Worship;

// This certificate belongs to the local app profile. It is never part of
// discovery, the song database, a playlist or a library sync operation.
internal static class JoinIdentity
{
    public static string Id(X509Certificate2 certificate) =>
        Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    // Rotate the session certificate and discovery pin on each start. Remember
    // the public key proven by TLS, independent of the advertised name or port.
    public static X509Certificate2 Open(string profile, bool publisher)
    {
        var storage = new ProfileSecret(profile, publisher ? "publish.credential" : "join.credential");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = storage.Read();
        if (bytes != null)
        {
            try
            {
                key.ImportPkcs8PrivateKey(bytes, out _);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        else
        {
            storage.Write(key.ExportPkcs8PrivateKey());
        }

        return Pairing.CreateCertificate(key, publisher);
    }
}

public record ApprovedDevice(string Fingerprint, string Device, string Access, string? Container);

public record SavedPublisher(string Fingerprint, string Name, bool Sync, bool SongsOnly = false);

public enum PublishMode
{
    Playlist, Library, Everything, Musician, Editor
}

internal record SharingPreferences(ApprovedDevice[] Devices, SavedPublisher[] Publishers,
    PublishMode Mode = PublishMode.Playlist, string? Container = null, string? TabletName = null);

public sealed class ApprovedDevices
{
    private const int FingerprintHexLength = 64;

    public const int MaxPublisherNameBytes = 34;

    private readonly string path;
    private readonly object gate = new();
    private ApprovedDevice[] entries = [];
    private SavedPublisher[] publishers = [];

    internal string Profile
    {
        get;
    }

    public string? Warning
    {
        get; private set;
    }

    public PublishMode Mode
    {
        get; private set;
    }

    public string? Container
    {
        get; private set;
    }

    private string? tabletName;

    public ApprovedDevice[] All
    {
        get
        {
            lock (gate)
            {
                return [.. entries];
            }
        }
    }

    public SavedPublisher[] Publishers
    {
        get
        {
            lock (gate)
            {
                return [.. publishers];
            }
        }
    }

    public ApprovedDevices(string profile)
    {
        Profile = profile;
        path = Path.Combine(profile, "sharing-preferences.json");
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(path), WireJson.Default.SharingPreferences);
            if (saved?.Devices == null || saved.Publishers == null ||
                saved.Devices.Any(e => e is not { Fingerprint.Length: FingerprintHexLength, Device.Length: > 0, Access.Length: > 0 }) ||
                saved.Publishers.Any(e => e is not { Fingerprint.Length: FingerprintHexLength, Name.Length: > 0 }))
            {
                throw new JsonException();
            }

            entries = saved.Devices;
            publishers = saved.Publishers;
            Mode = saved.Mode;
            Container = saved.Container;
            tabletName = saved.TabletName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Warning = Messages.ApprovalWarning;
        }
    }

    public bool Allows(JoinRequest request)
    {
        lock (gate)
        {
            return request.Fingerprint != null && entries.Any(e =>
            e.Fingerprint == request.Fingerprint && e.Access == request.Access && e.Container == request.Container);
        }
    }

    public void Remember(JoinRequest request)
    {
        if (request.Fingerprint is not { Length: FingerprintHexLength } id)
        {
            return;
        }

        lock (gate)
        {
            if (!Allows(request))
            {
                Save([.. entries, new(id, request.Device, request.Access, request.Container)], publishers);
            }
        }
    }

    public void Forget(string fingerprint)
    {
        lock (gate)
        {
            Save(entries.Where(e => e.Fingerprint != fingerprint).ToArray(), publishers);
        }
    }

    public void SetChoice(string fingerprint, string name, bool? sync, bool songsOnly = false)
    {
        lock (gate)
        {
            var choices = publishers.Where(p => p.Fingerprint != fingerprint || p.SongsOnly != songsOnly).ToList();
            if (sync is bool enabled)
            {
                choices.Add(new(fingerprint, name, enabled, songsOnly));
            }

            Save(entries, choices.ToArray());
        }
    }

    public void SetPublishing(PublishMode mode, string? container = null)
    {
        lock (gate)
        {
            Save(entries, publishers, mode, container);
        }
    }

    public string TabletName()
    {
        lock (gate)
        {
            if (tabletName != null)
            {
                return tabletName;
            }

            var name = "iPad " + Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();
            Save(entries, publishers, Mode, Container, name);
            return name;
        }
    }

    public void RenameTablet(string name)
    {
        name = name.Trim();
        // A Bonjour instance label has 63 bytes including our prefix and certificate pin.
        if (name.Length == 0 || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            name.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-' or '_' or '\'' or '’')))
        {
            throw new ArgumentException(Messages.InvalidDeviceName);
        }

        if (System.Text.Encoding.UTF8.GetByteCount(name) > MaxPublisherNameBytes)
        {
            throw new ArgumentException(Messages.ShorterDeviceName);
        }

        lock (gate)
        {
            Save(entries, publishers, Mode, Container, name);
        }
    }

    private void Save(ApprovedDevice[] next, SavedPublisher[] choices) => Save(next, choices, Mode, Container);

    private void Save(ApprovedDevice[] next, SavedPublisher[] choices, PublishMode mode, string? container, string? name = null)
    {
        name ??= tabletName;
        Library.Write(path, JsonSerializer.Serialize(new SharingPreferences(next, choices, mode, container, name), WireJson.Default.SharingPreferences));
        tabletName = name;
        entries = next;
        publishers = choices;
        Mode = mode;
        Container = container;
        Warning = null;
    }
}
