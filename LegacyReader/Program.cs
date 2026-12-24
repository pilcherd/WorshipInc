using System;
using System.Data.SqlServerCe;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Windows.Media;
using System.Windows;
using System.Globalization;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var connection = new SqlCeConnectionStringBuilder { DataSource = args[0], FileMode = "Read Only" };
            connection["Temp File Directory"] = System.IO.Path.GetTempPath();
            using var db = new SqlCeConnection(connection.ConnectionString);
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = "SELECT SongID, SongName, SongArtist, OriginalKey, SongMusic, SongVersion, CCLI, Copyright FROM [Song] WHERE IsDeleted = 0";
            using var rows = query.ExecuteReader();
            using var xml = XmlWriter.Create(Console.OpenStandardOutput(), new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
            xml.WriteStartElement("Library");
            while (rows.Read())
            {
                xml.WriteStartElement("Song");
                for (int i = 0; i < rows.FieldCount; i++)
                {
                    if (rows.IsDBNull(i))
                    {
                        continue;
                    }

                    var value = rows.GetValue(i).ToString();
                    if (rows.GetName(i) == "SongMusic" && rows.GetDecimal(5) == 1)
                    {
                        try
                        {
                            value = Upgrade(value);
                        }
                        catch (Exception ex) when (ex is XmlException or FormatException or OverflowException)
                        {
                            // Leave the invalid row for the importer to report by ID.
                        }
                    }

                    xml.WriteElementString(rows.GetName(i), value);
                }

                xml.WriteEndElement();
            }

            xml.WriteEndElement();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().Message);
            return 1;
        }
    }

    // V1 stored horizontal offsets in WPF units, measured in 20-unit Verdana.
    private static readonly Typeface Face = new Typeface("Verdana");

    private static double Width(string text) =>
        new FormattedText(text, CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight,
            Face, 20, Brushes.Black, 1).WidthIncludingTrailingWhitespace;

    private static string Upgrade(string source)
    {
        var sections = new XElement("Sections");
        XElement? lines = null;
        foreach (var item in XElement.Parse(source).Descendants("MusicLineData"))
        {
            bool heading = (bool?)item.Element("IsSectionHeader") == true;
            if (heading || lines == null)
            {
                var name = (string?)item.Element("DividerHeader");
                lines = new XElement("Lines");
                sections.Add(new XElement("SongSection", new XElement("Header",
                    string.IsNullOrWhiteSpace(name) ? "Verse" : name), lines));
                if (heading)
                {
                    continue;
                }
            }

            var lyrics = (string?)item.Element("Lyrics") ?? "";
            var chords = new XElement("Chords");
            foreach (var mark in item.Descendants("ChordData"))
            {
                double offset = (double?)mark.Element("Position") ?? 0;
                if (offset > 100000)
                {
                    throw new FormatException();
                }

                int start = 0, end = lyrics.Length;
                while (start < end)
                {
                    int mid = (start + end + 1) / 2;
                    if (Width(lyrics.Substring(0, mid)) <= offset)
                    {
                        start = mid;
                    }
                    else
                    {
                        end = mid - 1;
                    }
                }

                if (start == lyrics.Length)
                {
                    start += (int)((offset - Width(lyrics)) / Width(" "));
                }

                chords.Add(new XElement("Chord", new XElement("Value", (string?)mark.Element("ChordValue")),
                    new XElement("Position", Math.Max(0, start))));
            }

            lines.Add(new XElement("SongLine", new XElement("Lyrics", lyrics), chords));
        }

        return new XElement("Song", sections).ToString(SaveOptions.DisableFormatting);
    }
}
