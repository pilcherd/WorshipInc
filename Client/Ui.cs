using System.Globalization;

namespace Worship;

// One interface language per running app. Song data and network messages never use this catalog.
internal static class Ui
{
    internal static readonly string[] Codes = ["", "en", "es", "fr", "pt-BR", "de", "id", "fil", "sw", "it", "nl", "pl"];

    internal static string[] Names => [UiStrings.DeviceLanguage, "English", "Español", "Français", "Português (Brasil)",
        "Deutsch", "Bahasa Indonesia", "Filipino", "Kiswahili", "Italiano", "Nederlands", "Polski"];

    internal static string Preference { get; private set; } = "";

    internal static string Language { get; private set; } = "en";

    internal static string Resolve(string culture)
    {
        var primary = culture.Split('-', '_')[0].ToLowerInvariant();
        return primary switch
        {
            "pt" => "pt-BR",
            "tl" => "fil",
            "in" => "id",
            _ => primary.Length > 0 && Codes.Contains(primary) ? primary : "en"
        };
    }

    private static void Apply(string preference)
    {
        Preference = Codes.Contains(preference) ? preference : "";
        var language = Preference.Length == 0 ? Resolve(CultureInfo.CurrentUICulture.Name) : Preference;
        UiStrings.Culture = Messages.Culture = CultureInfo.GetCultureInfo(language);
        Language = language;
    }

    private static string FileName(string path) => Path.Combine(path, "language.txt");

    internal static void Load(string path)
    {
        try
        {
            Apply(File.Exists(FileName(path)) ? File.ReadAllText(FileName(path)).Trim() : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Apply(""); }
    }

    internal static void Save(string path, string preference)
    {
        if (!Codes.Contains(preference))
        {
            throw new ArgumentException(nameof(preference));
        }

        Directory.CreateDirectory(path);
        var file = FileName(path);
        File.WriteAllText(file + ".tmp", preference);
        File.Move(file + ".tmp", file, true);
        Apply(preference);
    }

    internal static string Access(string access) => access switch
    {
        GroupWire.Editor => "Azure • " + UiStrings.PlaylistEditorAccess,
        GroupWire.Reader => "Azure • " + UiStrings.PlaylistMusicianAccess,
        GroupWire.Library => UiStrings.TwoWaySync,
        GroupWire.Everything => UiStrings.PlaylistHeading + " + " + UiStrings.TwoWaySync,
        GroupWire.Playlist => UiStrings.PlaylistOnly,
        _ => access
    };

    internal static string Device(string name) => name == GroupWire.Device ? UiStrings.NearbyDevice : name;

    internal static string Leader(string name) => name == GroupWire.Host ? UiStrings.ThePublisher :
        name.StartsWith(GroupWire.PlayerPrefix, StringComparison.Ordinal) &&
        int.TryParse(name.AsSpan(GroupWire.PlayerPrefix.Length), out int id)
            ? string.Format(UiStrings.PlayerFormat, id) : name;

    internal static string GroupError(string error) => error switch
    {
        GroupWire.LeaderKeyOnly => UiStrings.LeaderKeyOnly,
        GroupWire.CannotShareSong => UiStrings.CannotShareSong,
        GroupWire.SongRemoved => UiStrings.SongRemoved,
        GroupWire.Declined => UiStrings.JoinDeclined,
        GroupWire.Changed or GroupWire.RetryLead or GroupWire.Review => UiStrings.GroupChanged,
        _ => error
    };

    internal static string Songs(int count)
    {
        var noun = count == 1 ? UiStrings.Song : UiStrings.Songs;
        return Language == "sw" ? $"{noun} {count}" : $"{count} {noun}";
    }
}
