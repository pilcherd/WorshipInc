using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    // Optional --chart check renders a copy in the temporary test profile.
    // Do not save screenshots or log the musician's lyrics.
    private static void CheckSongFile(string path, string file)
    {
        var library = new Library(path);
        var song = Song.FromFile(Guid.NewGuid(), File.ReadAllText(file));
        library.Store(song);
        library.Save(new([new(song)]), true);
        using var stage = new Stage(path, library);
        var window = new Window { Width = 820, Height = 800, Content = stage };
        window.Show();
        try
        {
            var expected = song.Chart.Sections.SelectMany(s => s.DisplayLines())
                .Where(l => Chart.Chord.IsMatch(l) && Chart.Words(l).Length > 0)
                .SelectMany(l => Chart.Words(l).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)).ToArray();
            foreach (int width in new[] { 820, 1150, 1440, 1920 })
            {
                window.Width = width;
                CheckChartFit(window, $"supplied song fits at {width}");
                var words = window.GetVisualDescendants().OfType<ChordWord>().ToArray();
                var lyrics = words.Select(w => (TextBlock)w.Children[0]).ToArray();
                Check(lyrics.Select(l => l.Text!.Trim(' ', '\t')).Where(t => t.Length > 0).SequenceEqual(expected) &&
                    lyrics.All(l => l.TextLayout.TextLines.Count == 1 && l.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                    $"all {expected.Length} chorded words remain intact at {width}");
            }
        }
        finally { window.Close(); }
    }

    private static void CheckChordWrapping(string path)
    {
        var library = new Library(path);
        var song = new Song(Guid.NewGuid(), """
            {title: Word wrapping}
            {key: D}
            {comment: Verse 1}
            [A]Through the quiet h[Bm]our I waited, only f[G]or you
            We [D]sing to[Em]geth[A]er through the [G]night
            [A][Bm] [G] [D]
            """);
        library.Store(song);
        library.Save(new([new(song)]), true);
        using var stage = new Stage(path, library);
        var window = new Window { Width = 630, Height = 620, Content = stage };
        window.Show();
        try
        {
            foreach (int width in new[] { 630, 1120 })
            {
                window.Width = width;
                CheckChartFit(window, $"chorded words fit the song panel at {width}");
                var sheet = window.GetVisualDescendants().OfType<FittedChart>().Single();
                var words = sheet.GetVisualDescendants().OfType<ChordWord>().ToArray();
                ChordWord Word(string text) => words.Single(w => ((TextBlock)w.Children[0]).Text?.Trim() == text);
                var word = Word("for");
                var lyric = (TextBlock)word.Children[0];
                var chord = (TextBlock)word.Children[1];
                Check(chord.Text == "G" && Math.Abs(chord.Bounds.X - lyric.TextLayout.HitTestTextPosition(1).X) <= 1 &&
                    chord.Bounds.Bottom <= lyric.Bounds.Top && lyric.TextLayout.TextLines.Count == 1,
                    "a mid-word chord stays above its letter with the word intact");
                Check(Word("together").Children.Count == 3 && Word("hour").Children.Count == 2,
                    "multiple chords inside a word stay with the lyrics");
                if (width == 630)
                {
                    using var frame = window.CaptureRenderedFrame();
                    frame!.Save(Path.Combine(AppContext.BaseDirectory, "word-wrap.png"));
                }

                Check((Word("Through").Bounds.Y < word.Bounds.Y) == (width == 630),
                    "lyrics wrap at spaces and rejoin on resize");
            }
        }
        finally { window.Close(); }
    }

    private static void CheckVariableColumns(string path)
    {
        var library = new Library(path);
        var song = new Song(Guid.NewGuid(), """
            {title: Morning Light}
            {key: D}

            {comment: Intro}
            [D] [A] [G]

            {comment: Verse 1}
            [D]Morning [A]light
            [G]Over the [D]water
            [D]Dawn is [A]breaking
            [G]Clear and [D]bright
            [Bm]A new be[G]ginning
            [D]With the [A]sunrise
            [G]Every [D]morning

            {comment: Verse 2}
            [D]Open the [A]windows
            [G]Let the [D]light in
            [Bm]Every [G]voice
            [D]Begins to [A]sing

            {comment: Chorus 1}
            [D] [A] [G] [D]
            [D]Morning light across the water, [A]shining on the harbour
            [G]All the quiet streets around us [D]come alive again

            {comment: Verse 3}
            [D]The morning light has [A]found us on the shore
            [G]And every open window [D]frames the sunrise
            [Bm]There is music on the [G]breeze
            [A]There is colour in the [D]sky

            {comment: Chorus 2}
            [D]Morning light across the water, [A]shining on the harbour
            [G]All the quiet streets around us [D]come alive again

            {comment: Chorus 3}
            [D]Morning light across the water, [A]shining on the harbour

            {comment: Bridge 1}
            [G]Sing a little [D]louder
            [G]Hear the valley [D]answer
            [G]Sing a little [D]louder
            [G]Hear the valley [D]answer
            [G]Sing a little [D]louder
            [G]Hear the valley [D]answer

            {comment: Bridge 2}
            [D]Sing until the [A]morning
            [G]Every heart [D]awake

            {comment: Bridge 3}
            [G]A new beginning [D]every day
            [D]The light is here to [A]stay
            """);
        library.Store(song);
        library.Save(new([new(song)]), true);
        using var stage = new Stage(path, library);
        var window = new Window { Width = 1780, Height = 930, Content = stage };
        window.Show();
        CheckChartFit(window, "variable-width sections fit without overlap");
        var sheet = window.GetVisualDescendants().OfType<FittedChart>().Single();
        var columns = sheet.Children.GroupBy(c => c.Bounds.X).ToArray();
        var widths = columns.Select(c => c.First().Bounds.Width).ToArray();
        Console.WriteLine("Column widths " + string.Join(", ", widths));
        using (var frame = window.CaptureRenderedFrame())
        {
            frame!.Save(Path.Combine(AppContext.BaseDirectory, "variable-columns.png"));
        }

        Check(columns.Length == 3 && widths[1] > widths[0] * 1.15 && widths[1] > widths[2] * 1.15,
            "the long chorus gets a wider middle column");
        Check(columns.SelectMany(c => c.OrderBy(tile => tile.Bounds.Y)).SequenceEqual(sheet.Children),
            "uneven columns retain section reading order");
        window.Width = 1120;
        window.Height = 690;
        CheckChartFit(window, "uneven columns refit on a smaller window");
        window.Close();
    }
}
