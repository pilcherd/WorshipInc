using System.Text.Json;

namespace Worship;

public enum Backdrop
{
    Solid, SongBackground, Image
}

public enum PictureFit
{
    Cover, Contain, Stretch
}

public record ProjectionStyle
{
    public bool AutoSize { get; init; } = true;

    public int FontSize { get; init; } = 72;

    public int CreditSize { get; init; } = 26;

    public bool ShowCredits { get; init; } = true;

    public string Font { get; init; } = "";

    public bool Bold { get; init; } = true;

    public int LineSpacing
    {
        get; init;
    }

    public int Horizontal { get; init; } = 1;

    public int Vertical { get; init; } = 1;

    public int Left { get; init; } = 2;

    public int Right { get; init; } = 2;

    public int Top { get; init; } = 2;

    public int Bottom { get; init; } = 2;

    public string TextColor { get; init; } = "#FFFFFF";

    public string EdgeColor { get; init; } = "#000000";

    public bool Outline
    {
        get; init;
    }

    public bool Shadow
    {
        get; init;
    }

    public int ShadowDepth { get; init; } = 3;

    public int ShadowDirection { get; init; } = 315;

    public string BackgroundColor { get; init; } = "#000000";

    public Backdrop Background
    {
        get; init;
    }

    public PictureFit Fit
    {
        get; init;
    }

    public Guid? Picture
    {
        get; init;
    }

    public int Darken { get; init; } = 35;

    internal bool Valid => FontSize is >= 1 and <= 180 && CreditSize is >= 10 and <= 64 &&
        Horizontal is >= 0 and <= 2 && Vertical is >= 0 and <= 2 && LineSpacing is >= 0 and <= 60 &&
        new[] { Left, Right, Top, Bottom }.All(m => m is >= 0 and <= 35) &&
        ShadowDepth is >= 0 and <= 10 && ShadowDirection is >= 0 and <= 360 && Darken is >= 0 and <= 100 &&
        Enum.IsDefined(Background) && Enum.IsDefined(Fit) && Font != null &&
        new[] { TextColor, EdgeColor, BackgroundColor }.All(c => c is { Length: 7 } && c[0] == '#' && c.Skip(1).All(char.IsAsciiHexDigit));
}

public record SlideContent(string Lyrics, string Credit, Guid? SongId = null, bool WholeSong = false)
{
    internal Chart? SizingChart
    {
        get; init;
    }

    internal int GroupSize
    {
        get; init;
    }
}

public record DisplaySettings(string Monitor = DisplaySettings.NoMonitor, string Ccli = "")
{
    public bool UniformVerseSize
    {
        get; init;
    }

    public int LinesPerSlide
    {
        get; init;
    }

    public const string NoMonitor = "none";

    public ProjectionStyle Style { get; init; } = new();

    public Dictionary<Guid, ProjectionStyle> SongStyles { get; init; } = [];

    public Guid? Logo
    {
        get; init;
    }

    public PictureFit LogoFit { get; init; } = PictureFit.Contain;

    public ProjectionStyle StyleFor(Guid? id) => id is Guid song && SongStyles.TryGetValue(song, out var custom) ? custom : Style;

    private static string FilePath(string profile) => Path.Combine(profile, "external-display.json");

    public static DisplaySettings Load(string profile)
    {
        var file = FilePath(profile);
        if (!File.Exists(file))
        {
            return new();
        }

        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(file), WireJson.Default.DisplaySettings);
            if (saved is { Monitor: not null, Ccli: not null })
            {
                return saved with
                {
                    LinesPerSlide = saved.LinesPerSlide is >= 1 and <= 5 ? saved.LinesPerSlide : 0,
                    Style = saved.Style is { Valid: true } ? saved.Style : new(),
                    SongStyles = (saved.SongStyles ?? []).Where(p => p.Value is { Valid: true }).ToDictionary(),
                    LogoFit = Enum.IsDefined(saved.LogoFit) ? saved.LogoFit : PictureFit.Contain
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    public void Save(string profile) =>
        Library.Write(FilePath(profile), JsonSerializer.Serialize(this, WireJson.Default.DisplaySettings));

    public SlideContent Slide(Playlist local, Playlist? group, ProjectorState? state, bool wholeSong = false, int lineStart = 0)
    {
        int count = LinesPerSlide;
        Playlist? target = local;
        if (group != null)
        {
            if (state is not { Controller: not null, Cue: { } cue })
            {
                return new("", "");
            }

            target = cue.Resolve(group);
            wholeSong = cue.WholeSong;
            count = cue.LineCount;
            lineStart = cue.LineStart;
        }

        if (target?.Current?.Song is not { IsPrivate: false } song || target.Section is not { } section)
        {
            return new("", "");
        }

        var lyrics = wholeSong
            ? string.Join("\n\n", song.Chart.Sections.Select(s => s.Lyrics).Where(s => !string.IsNullOrWhiteSpace(s)))
            : section.Lyrics;
        if (!wholeSong && count is >= 1 and <= 5)
        {
            lyrics = string.Join('\n', lyrics.Split('\n').Skip(Math.Max(0, lineStart)).Take(count));
        }

        return new(lyrics, Credit(song), song.Id, wholeSong)
        {
            SizingChart = UniformVerseSize && !wholeSong ? song.Chart : null,
            GroupSize = UniformVerseSize && !wholeSong && count is >= 1 and <= 5 ? count : 0
        };
    }

    public string Credit(Song song) =>
        song.IsPrivate || !StyleFor(song.Id).ShowCredits || string.IsNullOrWhiteSpace(Ccli) ? "" :
        string.Join("   •   ", new[] { "CCLI #" + Ccli.Trim(), song.Chart.Title, song.Chart.Author, song.Chart.Copyright }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
}
