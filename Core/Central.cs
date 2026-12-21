using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Worship;

public record Group(Guid GroupID, string GroupName)
{
    public override string ToString() => GroupName;
}
public record Hit(Guid SongID, string SongName, string? OriginalKey);
public record LegacySong(Guid SongID, string SongName, string? SongArtist, string? OriginalKey,
    LegacySong.LegacySection[] Sections, string? Copyright = null, JsonElement CCLI = default)
{
    private static readonly string[] Headers = ["Intro","Verse","Pre-Chorus","Chorus","Bridge","Tag","Other"];
    public Song Convert()
    {
        StringBuilder text = new();
        void Tag(string tag, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                text.AppendLine("{" + tag + ": " + value.ReplaceLineEndings(" ").Trim() + "}");
        }
        Tag("title", SongName);
        Tag("author", SongArtist);
        Tag("key", OriginalKey);
        Tag("copyright", Copyright);
        if (CCLI.ValueKind is JsonValueKind.String or JsonValueKind.Number) Tag("ccli", CCLI.ToString());
        if (Sections is null) throw new InvalidDataException("No music data returned by Central.");
        if (!Sections.Any(s => s.Lines is { Length: > 0 }))
            Tag("comment","Empty song");
        Dictionary<string,int> counts = [];
        foreach (var section in Sections)
        {
            var name = section.Name;
            int n = counts[name] = counts.GetValueOrDefault(name) + 1;
            var label = Sections.Count(s => s.Name == name) > 1 ? $"{name} {n}" : name;
            var kind = name switch { "Chorus" => "chorus", "Bridge" => "bridge", _ => "verse" };
            text.AppendLine();
            Tag("start_of_" + kind, label);
            foreach (var line in section.Lines ?? [])
            {
                var lyrics = line.Lyrics ?? "";
                int cursor = 0;
                foreach (var chord in (line.Chords ?? []).OrderBy(c => c.Position))
                {
                    if (string.IsNullOrWhiteSpace(chord.Value)) continue;
                    if (chord.Position is < 0 or > 16384) throw new InvalidDataException("Invalid chord position.");
                    var pos = Math.Min(lyrics.Length, chord.Position);
                    text.Append(lyrics.AsSpan(Math.Min(cursor, lyrics.Length), Math.Max(0, pos - cursor)));
                    text.Append(' ', Math.Max(0, chord.Position - Math.Max(cursor, lyrics.Length)));
                    text.Append('[').Append(chord.Value.Trim()).Append(']');
                    cursor = chord.Position;
                }
                text.AppendLine(lyrics[Math.Min(cursor, lyrics.Length)..]);
            }
            text.AppendLine("{end_of_" + kind + "}");
        }
        var song = new Song(SongID == Guid.Empty ? Guid.NewGuid() : SongID, text.ToString());
        _ = song.Chart;
        return song;
    }

    public static Song FromXml(string xml)
    {
        var root = XElement.Parse(xml);
        string? Get(string field) => root.Element(field)?.Value;
        return new LegacySong(Guid.TryParse(Get("SongID"), out var id) ? id : Guid.NewGuid(),
            Get("SongName") ?? "", Get("SongArtist"), Get("OriginalKey"),
            root.Descendants("SongSection").Select(s => new LegacySection(
                JsonSerializer.SerializeToElement(s.Element("Header")?.Value, WireJson.Default.String),
                s.Descendants("SongLine").Select(l => new LegacyLine(l.Element("Lyrics")?.Value,
                    l.Descendants("Chord").Select(c => new Mark((int?)c.Element("Position") ?? 0,
                        c.Element("Value")?.Value ?? "")).ToArray())).ToArray())).ToArray(), Get("Copyright"),
            JsonSerializer.SerializeToElement(Get("CCLI"), WireJson.Default.String)).Convert();
    }
    public record LegacySection(JsonElement Header, LegacySong.LegacyLine[] Lines)
    {
        public string Name => int.TryParse(Header.ToString(), out var index) ? Headers.ElementAtOrDefault(index) ?? "Other"
            : Header.ToString() switch { "PreChorus" => "Pre-Chorus", "" => "Other", var name => name };
    }
    public record LegacyLine(string? Lyrics, Mark[]? Chords);
    public record Mark(int Position, string Value);
}

// The MVC login issues a temporary forms-auth cookie. Never follow redirects to another site.
public sealed class Central : IDisposable
{
    private readonly HttpClient http;
    public Central(string address, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(address.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri)
            || !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)) || uri.UserInfo != "")
            throw new ArgumentException("Enter an HTTPS Central address or localhost development address.");
        http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = uri, Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8_000_000
        };
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }
    public async Task<Group[]> Login(string user, string password)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string,string>
        {
            ["UserName"] = user, ["Password"] = password, ["RememberMe"] = "false"
        });
        using var response = await http.PostAsync("Account/Login", form);
        if ((int)response.StatusCode is not (302 or 303))
            throw new InvalidDataException("Sign-in failed. Check the site and credentials.");
        return JsonSerializer.Deserialize(await http.GetStringAsync("api/Search/GetMyGroups"), WireJson.Default.GroupArray) ?? [];
    }
    public async Task<Hit[]> Search(Guid group, string query) =>
        JsonSerializer.Deserialize(await http.GetStringAsync($"api/Search/Search?groupID={group}&e={Uri.EscapeDataString(query)}&isApproved=true"),
            WireJson.Default.HitArray) ?? [];

    public async Task<Song> Import(Guid id) =>
        JsonSerializer.Deserialize(await http.GetStringAsync($"api/Song/SongByID?songID={id}"), WireJson.Default.LegacySong)?.Convert()
            ?? throw new InvalidDataException("Song unavailable.");
    public void Dispose() => http.Dispose();
}
