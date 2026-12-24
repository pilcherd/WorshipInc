using System.Text.Json;

namespace Worship;

public record SongPlays(int Count, DateOnly LastPlayed);

// Stored separately from charts so recording a play never edits or syncs the song.
public sealed class PlayHistory
{
    private const int PlayThresholdSeconds = 60;

    private readonly string file;
    private readonly TimeProvider clock;
    private readonly Dictionary<Guid, SongPlays> plays;
    private Guid? current;
    private long start;
    private bool counted;
    private bool dirty;

    public string? Warning
    {
        get;
    }

    public SongPlays? For(Guid id) => plays.GetValueOrDefault(id);

    public PlayHistory(string folder, TimeProvider? timeProvider = null)
    {
        file = Path.Combine(folder, "play-history.json");
        clock = timeProvider ?? TimeProvider.System;
        plays = [];
        if (!File.Exists(file))
        {
            return;
        }

        try
        {
            plays = JsonSerializer.Deserialize(File.ReadAllText(file), WireJson.Default.DictionaryGuidSongPlays)
                ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Warning = Messages.HistoryWarning;
        }
    }

    public bool Observe(Guid? projectedSong)
    {
        // Check the outgoing song too, in case its last fraction of a second
        // crossed the threshold between timer ticks.
        long now = clock.GetTimestamp();
        bool changed = false;
        if (Warning == null && current is Guid id && !counted &&
            clock.GetElapsedTime(start, now) > TimeSpan.FromSeconds(PlayThresholdSeconds))
        {
            plays[id] = new((For(id)?.Count ?? 0) + 1, DateOnly.FromDateTime(clock.GetLocalNow().Date));
            counted = dirty = changed = true;
        }

        if (projectedSong != current)
        {
            current = projectedSong;
            start = now;
            counted = false;
        }

        if (dirty)
        {
            Library.Write(file, JsonSerializer.Serialize(plays, WireJson.Default.DictionaryGuidSongPlays));
            dirty = false;
        }

        return changed;
    }
}
