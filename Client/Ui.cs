using System.Globalization;

namespace Worship;

// One interface language per running app. Song data and network messages never use this catalog.
internal static class Ui
{
    internal static readonly string[] Codes = ["", "en", "es", "fr", "pt-BR", "de", "id", "fil", "sw", "it", "nl", "pl"];
    internal static string[] Names => [T("Device language"), "English", "Español", "Français", "Português (Brasil)",
        "Deutsch", "Bahasa Indonesia", "Filipino", "Kiswahili", "Italiano", "Nederlands", "Polski"];
    internal static string Preference { get; private set; } = "";
    internal static string Language { get; private set; } = "en";
    private static Dictionary<string,string> translations = new();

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

    internal static Dictionary<string,string> Read(string language)
    {
        var table = new Dictionary<string,string>(StringComparer.Ordinal);
        if (language == "en") return table;
        using var stream = typeof(Ui).Assembly.GetManifestResourceStream($"Languages/{language}.txt");
        if (stream == null) return table;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is {} line)
        {
            var tab = line.IndexOf('\t');
            if (tab > 0 && tab < line.Length-1) table.Add(line[..tab],line[(tab+1)..]);
        }
        return table;
    }

    internal static string T(string english) => translations.GetValueOrDefault(english,english);

    private static void Apply(string preference)
    {
        Preference = Codes.Contains(preference) ? preference : "";
        var language = Preference.Length == 0 ? Resolve(CultureInfo.CurrentUICulture.Name) : Preference;
        if (language == Language) return;
        translations = Read(language);
        Language = language;
    }

    private static string FileName(string path) => Path.Combine(path,"language.txt");
    internal static void Load(string path)
    {
        try { Apply(File.Exists(FileName(path)) ? File.ReadAllText(FileName(path)).Trim() : ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Apply(""); }
    }

    internal static void Save(string path,string preference)
    {
        if (!Codes.Contains(preference)) throw new ArgumentException(nameof(preference));
        Directory.CreateDirectory(path);
        var file = FileName(path);
        File.WriteAllText(file+".tmp",preference);
        File.Move(file+".tmp",file,true);
        Apply(preference);
    }

    internal static string Songs(int count)
    {
        var noun = count == 1 ? T("song") : T("songs");
        return Language == "sw" ? $"{noun} {count}" : $"{count} {noun}";
    }
}
