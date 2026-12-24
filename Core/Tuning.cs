using System.Text.RegularExpressions;

namespace Worship;

// Shift is the band's concert transposition. Capo only changes this musician's shapes.
public record Tuning(int Shift = 0, int Capo = 0)
{
    public const int SemitonesPerOctave = 12;
    public const int MaxShift = SemitonesPerOctave - 1;
    public const int MaxCapo = SemitonesPerOctave - 1;

    private const string Letters = "CDEFGAB";
    private static readonly int[] Naturals = [0, 2, 4, 5, 7, 9, 11];
    private static readonly string[] Sharps = "C C# D D# E F F# G G# A A# B".Split();
    private static readonly string[] Flats = "C Db D Eb E F Gb G Ab A Bb B".Split();
    private static readonly int[] MajorDegree = [0, -1, 1, -1, 2, 3, -1, 4, -1, 5, -1, 6];

    private static readonly Regex KeyName = new(
        @"\A\s*(?<root>[A-Ga-g][#b♯♭]?)\s*(?<mode>m|M|-|(?i:maj(?:or)?|min(?:or)?))?\s*\z",
        RegexOptions.CultureInvariant);

    // Match complete chord symbols, including bass-only changes and runs like (G/B)-Am7.
    // Leave the suffix (including altered extensions), separators and annotations intact.
    private static readonly Regex ChordNote = new(
        @"(?<![\p{L}\d#♯♭.])(?<note>(?:[A-G]|(?<=/)[a-g])(?:##|bb|[#b♯♭])?)" +
        @"(?:(?i:maj|min|dim|aug|sus|add|alt|omit|no|dom)|[mMo0-9b#♭♯+°øΔ])*(?![\p{L}\d#♯♭])",
        RegexOptions.CultureInvariant);

    private static int Mod12(int value) => (value % SemitonesPerOctave + SemitonesPerOctave) % SemitonesPerOctave;

    private static int Letter(string note) => Letters.IndexOf(char.ToUpperInvariant(note[0]));

    internal static int Pitch(string note) => Mod12(Naturals[Letter(note)] + (note.AsSpan(1) switch
    {
        "bb" => -2,
        "b" or "♭" => -1,
        "#" or "♯" => 1,
        "##" => 2,
        _ => 0
    }));

    private static bool Minor(Match key) => key.Groups["mode"].Value is "m" or "-" ||
        key.Groups["mode"].Value.StartsWith("min", StringComparison.OrdinalIgnoreCase);

    public static int? Distance(string from, string to)
    {
        var source = KeyName.Match(from);
        var target = KeyName.Match(to);
        if (!source.Success || !target.Success || Minor(source) != Minor(target))
        {
            return null;
        }

        return Mod12(Pitch(target.Groups["root"].Value) - Pitch(source.Groups["root"].Value) + 6) - 6;
    }

    private readonly record struct Interval(int Steps, int LettersMoved, int MajorPitch, int MajorLetter, bool Flat)
    {
        public static Interval For(Match key, int amount)
        {
            int steps = Mod12(amount);
            if (!key.Success)
            {
                return new(steps, 0, -1, 0, amount < 0);
            }

            string root = key.Groups["root"].Value;
            int tonic = Mod12(Pitch(root) + steps);
            bool minor = Minor(key);
            // A minor key shares its signature with the major a minor third above it.
            int major = Mod12(tonic + (minor ? 3 : 0));
            // Prefer the simpler signature. For the six-accidental tie, use the
            // shortest movement so octave-equivalent shifts agree on F# or Gb.
            bool flat = major is 1 or 3 or 5 or 8 or 10 || (major == 6 && steps > 6);
            int target = Letter((flat ? Flats : Sharps)[tonic]);
            return new(steps, target - Letter(root), major, (target + (minor ? 2 : 0)) % 7, flat);
        }

        public string Move(string note)
        {
            int pitch = Mod12(Pitch(note) + Steps);
            string fallback = (Flat ? Flats : Sharps)[pitch];
            if (MajorPitch < 0)
            {
                return fallback;
            }

            // Every scale degree has its own letter, even E# in F# or Cb in Gb.
            // For borrowed chords and secondary dominants, carry the written
            // interval across too, e.g. E7/G# in C becomes A7/C# in F.
            int degree = MajorDegree[Mod12(pitch - MajorPitch)];
            int letter = degree >= 0 ? (MajorLetter + degree) % 7 : (Letter(note) + LettersMoved + 7) % 7;
            return Mod12(pitch - Naturals[letter]) switch
            {
                0 => Letters[letter].ToString(),
                1 => Letters[letter] + "#",
                11 => Letters[letter] + "b",
                _ => fallback // Prefer a simple enharmonic to a double accidental.
            };
        }
    }

    public string Concert(string key) => KeyAt(key, Shift);

    public string ShapeKey(string key) => KeyAt(key, Shift - Capo);

    private static string KeyAt(string key, int amount)
    {
        if (key.Length == 0)
        {
            return $"{amount:+0;-0;0}";
        }

        if (amount % SemitonesPerOctave == 0)
        {
            return key;
        }

        var match = KeyName.Match(key);
        if (!match.Success)
        {
            return key;
        }

        var root = match.Groups["root"];
        return Interval.For(match, amount).Move(root.Value) + key[(root.Index + root.Length)..];
    }

    public string Shape(string chord, string key)
    {
        int amount = Shift - Capo;
        if (amount % SemitonesPerOctave == 0 || chord.Length == 0 || chord.TrimStart().StartsWith('*'))
        {
            return chord;
        }

        // Don't partially transpose a malformed slash accidental such as A/C/#.
        if (chord.Contains("/#") || chord.Contains("/♯") || chord.Contains("/♭"))
        {
            return chord;
        }

        var first = ChordNote.Match(chord);
        if (!first.Success)
        {
            return chord;
        }

        // A single letter after prose can be a section label ("Verse A").
        // A qualified chord in a cue such as "(last time Bm)" still moves.
        if (first.Length == 1 && chord[..first.Index].Any(char.IsLetter))
        {
            return chord;
        }

        var move = Interval.For(KeyName.Match(key), amount);
        return ChordNote.Replace(chord, match =>
        {
            var note = match.Groups["note"].Value;
            return move.Move(note) + match.Value[note.Length..];
        });
    }
}
