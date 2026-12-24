using System.Text;
using System.Text.RegularExpressions;
using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Worship;

// This is a bearer credential. Never put it in the catalogue, playlist, diagnostics or discovery.
public sealed class LibraryAccess
{
    public const int MaxUrlLength = 8_192;

    internal string Secret
    {
        get;
    }

    public string Container
    {
        get;
    }

    public bool Editor
    {
        get;
    }

    public bool Policy
    {
        get;
    }

    public bool Matches(LibraryAccess? other) => other?.Secret == Secret && other.Editor == Editor;

    public override string ToString() => Container;

    public LibraryAccess(string input, bool editor)
    {
        var invalid = Messages.InvalidSas;
        if (input.Length > MaxUrlLength || !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo != "" || url.Fragment != ""
            || !Regex.IsMatch(url.Host, @"\A[a-z0-9]{3,24}\.blob\.core\.windows\.net\z")
            || !Regex.IsMatch(url.AbsolutePath, @"\A/[a-z0-9][a-z0-9-]{1,61}[a-z0-9]/?\z"))
        {
            throw new InvalidDataException(invalid);
        }

        Dictionary<string, string> parameters = new(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in url.Query.TrimStart('?').Split('&'))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2 || !parameters.TryAdd(parts[0], Uri.UnescapeDataString(parts[1])))
            {
                throw new InvalidDataException(invalid);
            }
        }

        if (parameters.GetValueOrDefault("sr") != "c" || string.IsNullOrEmpty(parameters.GetValueOrDefault("sig"))
            || !parameters.ContainsKey("sv") || parameters.ContainsKey("ss") || parameters.ContainsKey("srt")
            || parameters.Keys.Any(k => k.ToLowerInvariant() is "comp" or "restype" or "versionid" or "snapshot"))
        {
            throw new InvalidDataException(invalid);
        }

        Policy = !string.IsNullOrWhiteSpace(parameters.GetValueOrDefault("si"));
        string permissions = parameters.GetValueOrDefault("sp") ?? "";
        if (permissions.Length > 0 || !Policy)
        {
            if (!permissions.Contains('r') || !permissions.Contains('l') ||
                permissions.Any(c => !(editor ? "rcwl" : "rl").Contains(c)) || editor != permissions.Contains('w'))
            {
                throw new InvalidDataException(editor
                    ? Messages.EditorPermissions
                    : Messages.ReaderPermissions);
            }
        }

        Editor = editor;
        Container = url.GetLeftPart(UriPartial.Path).TrimEnd('/');
        Secret = Container + url.Query;
    }
}

public record RemoteSong(Guid Id, string Tag, bool Archived, string Editor, DateTimeOffset? Modified, string? Version = null);

public interface ICloudSongs
{
    Task<List<RemoteSong>> ListPlaylists(CancellationToken token);

    Task<string> ReadPlaylist(RemoteSong item, CancellationToken token);

    Task<string> WritePlaylist(Guid id, string json, string? ifMatch, CancellationToken token);

    Task<List<RemoteSong>> List(Guid? historyFor, CancellationToken token);

    Task<string> Read(RemoteSong item, CancellationToken token);

    Task<string> Write(Song song, bool archived, string? ifMatch, string editor, CancellationToken token);
}

public sealed class AzureSongs : ICloudSongs
{
    private const int NetworkTimeoutSeconds = 20;

    private readonly BlobContainerClient container;
    private readonly bool editor;
    private const string Prefix = "songs/";

    private static string Name(Guid id) => $"{Prefix}{id:D}.cho";

    private const string PlaylistPrefix = "playlists/";

    private static string PlaylistName(Guid id) => $"{PlaylistPrefix}{id:D}.json";

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public AzureSongs(LibraryAccess access, HttpMessageHandler? testTransport = null)
    {
        editor = access.Editor;
        var options = new BlobClientOptions
        {
            Transport = new HttpClientTransport(testTransport == null ? Http : new HttpClient(testTransport)),
            Retry = { MaxRetries = 1, NetworkTimeout = TimeSpan.FromSeconds(NetworkTimeoutSeconds) },
            Diagnostics = { IsLoggingEnabled = false, IsDistributedTracingEnabled = false }
        };
        container = new BlobContainerClient(new Uri(access.Container),
            new AzureSasCredential(new Uri(access.Secret).Query.TrimStart('?')), options);
    }

    public Task<List<RemoteSong>> List(Guid? historyFor, CancellationToken token) => ListFiles(historyFor, false, token);

    public Task<List<RemoteSong>> ListPlaylists(CancellationToken token) => ListFiles(null, true, token);

    private async Task<List<RemoteSong>> ListFiles(Guid? historyFor, bool playlists, CancellationToken token)
    {
        var prefix = playlists ? PlaylistPrefix : Prefix;
        var options = new GetBlobsOptions
        {
            Prefix = historyFor is { } id ? Name(id) : prefix,
            Traits = BlobTraits.Metadata,
            States = historyFor.HasValue ? BlobStates.Version : BlobStates.None
        };
        List<RemoteSong> result = [];
        await foreach (var item in container.GetBlobsAsync(options, token))
        {
            if (item.Deleted || item.Name.Length != prefix.Length + (playlists ? 41 : 40) ||
                !Guid.TryParseExact(item.Name.AsSpan(prefix.Length, 36), "D", out var guid) ||
                guid == Guid.Empty || item.Name != (playlists ? PlaylistName(guid) : Name(guid)) || item.Properties.ETag == null)
            {
                continue;
            }

            string author = "";
            if (item.Metadata.TryGetValue("editor", out var encoded))
            {
                try
                {
                    author = Uri.UnescapeDataString(encoded).ReplaceLineEndings(" ");
                }
                catch (UriFormatException) { author = ""; }
            }

            // List Blobs XML may omit the quotes used in the HTTP ETag header.
            var tag = item.Properties.ETag.Value.ToString();
            if (!tag.StartsWith('"'))
            {
                tag = $"\"{tag}\"";
            }

            result.Add(new(guid, tag,
                item.Metadata.TryGetValue("archived", out var flag) && flag == "1", author,
                item.Properties.LastModified, item.VersionId));
        }

        return result;
    }

    public Task<string> Read(RemoteSong item, CancellationToken token) => ReadFile(Name(item.Id), item, token);

    public Task<string> ReadPlaylist(RemoteSong item, CancellationToken token) => ReadFile(PlaylistName(item.Id), item, token);

    private async Task<string> ReadFile(string name, RemoteSong item, CancellationToken token)
    {
        var blob = container.GetBlobClient(name);
        if (item.Version != null)
        {
            blob = blob.WithVersion(item.Version);
        }

        var options = new BlobDownloadOptions { Conditions = new() { IfMatch = new ETag(item.Tag) } };
        var response = await blob.DownloadStreamingAsync(options, token);
        await using var data = response.Value.Content;
        using var reader = new StreamReader(data, new UTF8Encoding(false, true));
        char[] buffer = new char[Chart.MaxSourceLength + 1];
        int length = await reader.ReadBlockAsync(buffer, token);
        if (length == buffer.Length)
        {
            throw new InvalidDataException("Shared chart is too large.");
        }

        return new string(buffer, 0, length);
    }

    public async Task<string> WritePlaylist(Guid id, string json, string? ifMatch, CancellationToken token)
    {
        if (!editor)
        {
            throw new InvalidOperationException(Messages.ReadOnly);
        }

        var options = new BlobUploadOptions
        {
            Conditions = ifMatch == null ? new() { IfNoneMatch = ETag.All } : new() { IfMatch = new ETag(ifMatch) },
            HttpHeaders = new() { ContentType = "application/json; charset=utf-8" }
        };
        var response = await container.GetBlobClient(PlaylistName(id)).UploadAsync(BinaryData.FromString(json), options, token);
        return response.Value.ETag.ToString();
    }

    public async Task<string> Write(Song song, bool archived, string? ifMatch, string editorName, CancellationToken token)
    {
        if (!editor)
        {
            throw new InvalidOperationException(Messages.ReadOnly);
        }

        if (song.IsPrivate)
        {
            throw new InvalidOperationException(Messages.PrivateSong);
        }

        static string Encode(string value) => Uri.EscapeDataString(string.Concat(value.EnumerateRunes().Take(80)));
        var chart = song.Chart;
        var options = new BlobUploadOptions
        {
            Conditions = ifMatch == null ? new() { IfNoneMatch = ETag.All } : new() { IfMatch = new ETag(ifMatch) },
            HttpHeaders = new() { ContentType = "text/plain; charset=utf-8" },
            Metadata = new Dictionary<string, string>
            {
                ["title"] = Encode(chart.Title),
                ["artist"] = Encode(chart.Author),
                ["songkey"] = Encode(chart.Key),
                ["editor"] = Encode(editorName),
                ["archived"] = archived ? "1" : "0"
            }
        };
        var response = await container.GetBlobClient(Name(song.Id)).UploadAsync(BinaryData.FromString(song.Source), options, token);
        return response.Value.ETag.ToString();
    }

    // Azure exceptions may contain request URLs. Never present their raw messages.
    public static string Explain(Exception error) => error switch
    {
        RequestFailedException { Status: 401 or 403 } => Messages.AzureDenied,
        RequestFailedException { Status: 404 } => Messages.AzureUnavailable,
        RequestFailedException { Status: 409 or 412 } => Messages.AzureChanged,
        OperationCanceledException => Messages.SyncPaused,
        _ => Messages.SyncFailed
    };
}
