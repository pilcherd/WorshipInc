using Worship;

internal static partial class Program
{
    private sealed class ManualClock : TimeProvider
    {
        private TimeSpan elapsed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => elapsed.Ticks;

        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero) + elapsed;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public void Advance(double seconds) => elapsed += TimeSpan.FromSeconds(seconds);
    }

    private static void CheckSongTools(string folder)
    {
        var clock = new ManualClock();
        var plays = new PlayHistory(folder, clock);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        plays.Observe(a);
        clock.Advance(60);
        plays.Observe(a);
        Check(plays.For(a) == null, "exactly 60 seconds does not count");
        clock.Advance(0.001);
        plays.Observe(a);
        clock.Advance(500);
        plays.Observe(a);
        plays.Observe(null);
        Check(new PlayHistory(folder).For(a) == new SongPlays(1, new(2026, 1, 1)), "one persistent play per continuous projection");
        plays.Observe(b);
        clock.Advance(45);
        plays.Observe(null);
        clock.Advance(100);
        plays.Observe(b);
        clock.Advance(30);
        plays.Observe(a);
        Check(plays.For(b) == null, "blank output separates short projections");
        clock.Advance(86400);
        plays.Observe(b);
        Check(new PlayHistory(folder).For(a) == new SongPlays(2, new(2026, 1, 2)), "song switch finalizes outgoing play and updates last date");

        const string chordPro = "{t: Water Song}\r\n{key: G}\r\n{soc}\r\n[G]Over water\r\n{eoc}";
        var title = SongPaste.Parse(chordPro);
        var copy = SongPaste.Parse("# WorshipInc: private\n" + chordPro);
        Check(title.Source == chordPro && copy.Source == chordPro && copy.IsPrivate && copy.Id != title.Id,
            "paste preserves ChordPro and privacy in a fresh song");
        var lyric = SongPaste.Parse("A river\nAuthor: Sam\nKey: G\n\n[Verse 1]\nG    D/F#\nDeep waters\nChorus:\n[Em]We sing");
        Check(lyric.Chart is { Title: "A river", Author: "Sam", Key: "G" } &&
            lyric.Chart.Sections[0].Lines[0] == "[G]Deep [D/F#]waters" && lyric.Chart.Sections[1].Label == "Chorus",
            "chord sheet paste converts headings and positions chords over words");
        var plain = SongPaste.Parse("First line\nSecond line\n\nLast part");
        Check(plain.Chart.Key == "" && SongPaste.Parse("Test\n\n[Verse 1]\n[N.C.]Words [*cue]").Chart.Key == "",
            "pasting lyrics or annotations alone leaves the key empty");
        Check(SongPaste.Parse("Chords\nD A/C# Bm7 G D").Chart.Key == "D" &&
            SongPaste.Parse("Intro\n| B♭ F/A Gm7 E♭ | B♭ |").Chart.Key == "Bb",
            "guess major keys from plain chords, bar lines, flats and inversions");
        Check(SongPaste.Parse("Intro\nAm F C G").Chart.Key == "Am" &&
            SongPaste.Parse("Intro\nF#m Bm C#7 F#m").Chart.Key == "F#m",
            "guess minor keys with both natural and raised leading tones");
        Check(SongPaste.Parse("{title: Cue}\n[Dm7][G7][Cmaj7]").Chart.Key == "C" &&
            SongPaste.Parse("Title: Cue\nKey: Eb\nDm7 G7 Cmaj7").Chart.Key == "Eb",
            "guess from a cadence and always prefer the written key");
        var guessed = SongPaste.Parse("# WorshipInc: private\n{t: Loop}\r\n{key: }\r\n[Em][C][G][D][Em]");
        Check(guessed.IsPrivate && guessed.Chart.Key == "Em" &&
            guessed.Source == "{t: Loop}\r\n{key: Em}\r\n[Em][C][G][D][Em]",
            "fill an empty ChordPro key while preserving line endings, chords and privacy");
        Check(plain.Chart.Title == "First line" && plain.Chart.Sections.Length == 2 &&
            plain.Chart.Sections[0].Lyrics == "First line\nSecond line", "plain lyrics keep the first line and stanza breaks");
        var author = SongPaste.Parse("Title: A day\nAuthor: Waters\nHere we are");
        var matches = SongSearch.Find([author, lyric, title], "Water");
        Check(matches.Select(m => m.Song.Id).SequenceEqual([title.Id, lyric.Id, author.Id]) &&
            matches[1].Excerpt!.Contains("Deep waters") && matches[0].Excerpt == null,
            "search ranks titles then lyrics then authors without duplicate songs");
        Check(SongSearch.Find([lyric], "deep   WATERS we").Count == 1 && SongSearch.Find([lyric], "D/F#").Count == 0,
            "lyric search crosses chords, newlines and section boundaries");
    }
}
