using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace Worship;

// Only the Windows desktop host opts into this importer. Never open the original SDF with SQL CE.
internal static class LegacyImport
{
    internal const string Database = "SongDatabase.sdf";
    internal const string Cache = "PlaylistCache2.wipl";

    public static bool Exists(string folder) =>
        File.Exists(Path.Combine(folder, Database)) || File.Exists(Path.Combine(folder, Cache));

    private static XElement ReadDatabase(string source)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(Messages.ReaderUnavailable);
        }

        var temp = Directory.CreateTempSubdirectory("WorshipInc-import-");
        try
        {
            var snapshot = Path.Combine(temp.FullName, Database);
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var output = File.Create(snapshot))
            {
                input.CopyTo(output);
            }

            string helper = Path.Combine(AppContext.BaseDirectory, "Legacy", "LegacyReader.exe");
            var start = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { snapshot }
            };
            using var process = Process.Start(start) ?? throw new IOException(Messages.ReaderUnavailable);
            var error = process.StandardError.ReadToEndAsync();
            using var xml = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(xml);
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidDataException(error.GetAwaiter().GetResult().Trim());
            }

            xml.Position = 0;
            return XElement.Load(xml);
        }
        finally { temp.Delete(true); }
    }

    private static Song Convert(XElement row, Guid id)
    {
        var source = (string?)row.Element("SongMusic") ?? (string?)row.Element("Music");
        XElement? chart = string.IsNullOrWhiteSpace(source) ? row.Element("SongEditObject") : XElement.Parse(source);
        if (chart == null || !chart.Descendants("SongSection").Any())
        {
            chart = row.Element("SongEditObject") ?? chart;
        }

        if (chart == null)
        {
            throw new InvalidDataException("No chart in this record.");
        }

        var xml = new XElement(chart);
        foreach (var field in new[] { "SongName", "SongArtist", "OriginalKey", "CCLI", "Copyright" })
        {
            var value = (string?)row.Element(field);
            if (!string.IsNullOrWhiteSpace(value) && (field != "OriginalKey" || string.IsNullOrEmpty((string?)xml.Element(field))))
            {
                xml.SetElementValue(field, value);
            }
        }

        xml.SetElementValue("SongID", id);
        return LegacySong.FromXml(xml.ToString(SaveOptions.DisableFormatting));
    }

    public static (List<Song> Songs, Playlist List, string[] Skipped) Load(string folder)
    {
        Dictionary<Guid, Song> songs = [];
        List<string> skipped = [];
        var db = Path.Combine(folder, Database);
        if (File.Exists(db))
        {
            foreach (var row in ReadDatabase(db).Elements("Song"))
            {
                if (!Guid.TryParse((string?)row.Element("SongID"), out var id))
                {
                    skipped.Add("Missing song ID");
                    continue;
                }

                try
                {
                    songs[id] = Convert(row, id);
                }
                catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException or OverflowException)
                {
                    skipped.Add($"{id}: {ex.Message}");
                }
            }
        }

        List<Entry> entries = [];
        int index = 0;
        var file = Path.Combine(folder, Cache);
        if (File.Exists(file))
        {
            foreach (var item in XElement.Load(file).Descendants("PlaylistItem"))
            {
                if (item.Element("PlaylistSong") is not { } cached ||
                    !Guid.TryParse((string?)cached.Element("SongID"), out var id))
                {
                    skipped.Add("Non-song playlist item");
                    continue;
                }

                if (!songs.TryGetValue(id, out var song))
                {
                    try
                    {
                        songs[id] = song = Convert(cached, id);
                    }
                    catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException or OverflowException)
                    {
                        skipped.Add($"Playlist item {id}: {ex.Message}");
                        continue;
                    }
                }

                var shift = Tuning.Distance(song.Chart.Key, (string?)cached.Element("OriginalKey") ?? "")
                    ?? ((int?)cached.Element("CurrentKey") ?? 0) % Tuning.SemitonesPerOctave;
                if ((bool?)item.Element("Selected") == true)
                {
                    index = entries.Count;
                }

                entries.Add(new(song, shift));
            }
        }

        if (songs.Count == 0 && skipped.Count > 0)
        {
            throw new InvalidDataException(Messages.NoReadableSongs);
        }

        return ([.. songs.Values], new([.. entries], index), [.. skipped]);
    }
}
