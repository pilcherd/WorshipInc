using Worship;

internal static partial class Program
{
    private static void CheckTuning()
    {
        // Independent scale spellings. Rotate to degree six for the relative natural minor.
        var scales = new[]
        {
            "Cb Db Eb Fb Gb Ab Bb", "Gb Ab Bb Cb Db Eb F", "Db Eb F Gb Ab Bb C",
            "Ab Bb C Db Eb F G", "Eb F G Ab Bb C D", "Bb C D Eb F G A", "F G A Bb C D E",
            "C D E F G A B", "G A B C D E F#", "D E F# G A B C#", "A B C# D E F# G#",
            "E F# G# A B C# D#", "B C# D# E F# G# A#", "F# G# A# B C# D# E#", "C# D# E# F# G# A# B#"
        }.Select(s => s.Split()).ToArray();
        int[] tonics = [11, 6, 1, 8, 3, 10, 5, 0, 7, 2, 9, 4, 11, 6, 1];
        int cases = 0;
        foreach (bool minor in new[] { false, true })
        {
            string Key(int i) => minor ? scales[i][5] + "m" : scales[i][0];
            for (int i = 0; i < scales.Length; i++)
            {
                for (int shift = -11; shift <= 11; shift++)
                {
                    for (int capo = 0; capo <= 11; capo++)
                    {
                        var tune = new Tuning(shift, capo);
                        string original = Key(i);
                        int Target(string key, int steps)
                        {
                            int target = Enumerable.Range(0, scales.Length).Single(j => Key(j) == key);
                            if (tonics[target] != (tonics[i] + steps + 24) % 12)
                            {
                                throw new Exception($"Incorrect pitch from {original} to {key} by {steps}");
                            }

                            return target;
                        }

                        Target(tune.Concert(original), shift);
                        int dest = Target(tune.ShapeKey(original), shift - capo);
                        string result = tune.Shape(string.Join(' ', scales[i]), original);
                        if (result != string.Join(' ', scales[dest]))
                        {
                            throw new Exception($"Wrong spelling in {Key(dest)} from {original} by {shift} with capo {capo}: {result}");
                        }

                        cases++;
                    }
                }
            }
        }

        Check(cases == 8280, "all seven degrees across 15 major and 15 minor keys, 23 shifts and 12 capo positions");
        Check(new Tuning(1).Shape("C/E G/B Am7 Fadd9", "C") == "Db/F Ab/C Bbm7 Gbadd9" &&
            new Tuning(-1).Shape("C/E D/F#", "G") == "Cb/Eb Db/F" &&
            new Tuning(1).Shape("C/E E°", "F") == "C#/E# E#°",
            "diatonic inversions include Cb in Gb major and E# in F# major");
        Check(new Tuning(5).Shape("E7/G# Bbmaj7 F#m7b5", "C") == "A7/C# Ebmaj7 Bm7b5" &&
            new Tuning(1).Shape("E7/G# Am Bb", "A minor") == "F7/A Bbm Cb" &&
            new Tuning(2).Shape("D/Gb", "D") == "E/G#",
            "secondary dominants, borrowed chords, raised minor leading tones and enharmonic bass notes");
        Check(new Tuning(2).Shape("C#m-B-A (G/B) /F# D* A (hold)", "A") == "D#m-C#-B (A/C#) /G# E* B (hold)" &&
            new Tuning(2).Shape("|A///|Asus///|F#m///|", "A") == "|B///|Bsus///|G#m///|" &&
            new Tuning(2).Shape("G C Em C", "G") == "A D F#m D" &&
            new Tuning(2).Shape("(last time Bm)", "A") == "(last time C#m)",
            "transpose every chord in grouped, parenthesized, bass-only and bar-separated labels");
        Check(new Tuning(2).Shape("C6/9/E G7(b9,#11) Am(maj7) Bø7 CΔ9 C/b", "C") ==
            "D6/9/F# A7(b9,#11) Bm(maj7) C#ø7 DΔ9 D/C#" &&
            new Tuning(2).Shape("B♭maj7/D Fsus4/A", "B♭") == "Cmaj7/E Gsus4/B",
            "retain chord quality, extension numbers and altered tensions while moving the bass");
        Check(new Tuning(2).Concert("F♯min") == "G#min" && new Tuning(-2).Concert("A minor") == "G minor" &&
            new Tuning(1).Concert("B major") == "C major" && Tuning.Distance("B#", "D") == 2 &&
            Tuning.Distance("Db", "C♯") == 0 && Tuning.Distance("Am", "A") == null &&
            Tuning.Distance("Chorus", "A") == null, "parse the complete key including mode, accidental and enharmonic equivalents");
        string[] annotations = ["N.C.", "Verse A", "Chorus", "Bridge", "Amazing", "*A", "1 4 5", "(x2)", "Coda", "A/C/#", "DE"];
        Check(annotations.All(s => new Tuning(1).Shape(s, "C") == s) &&
            new Tuning(3, 3).Shape("D/G♭ (B#)", "D") == "D/G♭ (B#)" &&
            new Tuning(11).Shape("G/B", "G") == new Tuning(-1).Shape("G/B", "G"),
            "leave annotations and unshifted charts intact and spell octave-equivalent shifts consistently");
    }
}
