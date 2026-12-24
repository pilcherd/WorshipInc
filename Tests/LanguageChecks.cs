using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static void CheckLanguages(string path, Window window, Action<string> click, Func<string, bool> shows)
    {
        Check(Ui.Resolve("es-MX") == "es" && Ui.Resolve("pt-PT") == "pt-BR" &&
            Ui.Resolve("fil-PH") == "fil" && Ui.Resolve("tl") == "fil" && Ui.Resolve("ja-JP") == "en",
            "regional language matching and English fallback");
        var before = new Library(path).Last.Items.Select(i => (i.Song.Id, i.Song.Source, i.Shift)).ToArray();
        static Dictionary<string, string> ReadCatalog(System.Globalization.CultureInfo culture)
        {
            var catalog = new Dictionary<string, string>();
            foreach (var manager in new[] { UiStrings.ResourceManager, Messages.ResourceManager })
            {
                var resources = manager.GetResourceSet(culture, true, false)
                    ?? throw new InvalidOperationException($"Missing {manager.BaseName} resources for {culture.Name}");
                foreach (System.Collections.DictionaryEntry entry in resources)
                {
                    var prefix = manager == Messages.ResourceManager ? "Core." : "";
                    catalog.Add(prefix + (string)entry.Key, (string)entry.Value!);
                }
            }

            return catalog;
        }

        var english = ReadCatalog(System.Globalization.CultureInfo.InvariantCulture);
        var keys = english.Keys.ToHashSet();
        Check(keys.Contains("Language"), "embedded translation resources");
        var manifest = Path.Combine(AppContext.BaseDirectory, "../../../../iPad/Info.plist");
        var locales = System.Xml.Linq.XDocument.Load(manifest).Descendants("key")
            .Single(k => k.Value == "CFBundleLocalizations").ElementsAfterSelf().First()
            .Elements("string").Select(s => s.Value);
        Check(locales.SequenceEqual(Ui.Codes.Skip(1)), "iPad and app language lists match");
        void Select(string code)
        {
            Check(shows("v" + App.BuildVersion), "Settings shows the running build in " + Ui.Language);
            var selector = window.GetVisualDescendants().OfType<ComboBox>().Single(c =>
                c.IsEffectivelyVisible && AutomationProperties.GetName(c) == UiStrings.Language);
            var scroll = selector.GetVisualAncestors().OfType<ScrollViewer>().First();
            var right = selector.TranslatePoint(new Point(selector.Bounds.Width, 0), scroll);
            Check(right.HasValue && right.Value.X <= scroll.Bounds.Width - 15 &&
                !shows(UiStrings.CurrentSongHeading), "settings reserve scrollbar space and omit duplicate song editing");
            selector.SelectedIndex = Array.IndexOf(Ui.Codes, code);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        Check(App.FormatVersion("1.2.34+0123456789abcdef0123456789abcdef01234567") == "1.2.34 (0123456)" &&
            App.FormatVersion("1.2.34") == "1.2.34", "desktop build label preserves package version and shortens Git revision");
        click("Settings");
        foreach (var code in Ui.Codes.Skip(2))
        {
            var catalog = ReadCatalog(System.Globalization.CultureInfo.GetCultureInfo(code));
            Check(keys.SetEquals(catalog.Keys) && catalog.Values.All(v => !string.IsNullOrWhiteSpace(v)),
                code + " catalog complete");
            foreach (var (key, value) in catalog)
            {
                if (!english[key].Contains('{'))
                {
                    continue;
                }

                var original = System.Text.CompositeFormat.Parse(english[key]);
                var translated = System.Text.CompositeFormat.Parse(value);
                Check(original.MinimumArgumentCount == translated.MinimumArgumentCount, code + " format " + key);
            }

            Select(code);
            Check(AzureSongs.Explain(new OperationCanceledException()) == catalog["Core.SyncPaused"] &&
                Ui.Access(GroupWire.Library) == catalog["TwoWaySync"] &&
                Ui.GroupError(GroupWire.Declined) == catalog["JoinDeclined"] &&
                SharingFirewall.Evaluate("app.exe", "192.168.1.0/24", "Private", "Ready").Message.Contains(catalog["FirewallReady"]),
                code + " live sync, access, join and firewall messages");
            try
            {
                SongPaste.Parse("");
                throw new Exception("Expected invalid paste");
            }
            catch (InvalidDataException ex) { Check(ex.Message == catalog["Core.SongLength"], code + " pasted song validation"); }
            Check(Ui.Language == code && shows(catalog["Settings"]) && UiStrings.Settings == catalog["Settings"],
                code + " settings refresh and typed translation");
            click(UiStrings.Close);
            click(UiStrings.Edit);
            Check(window.GetVisualDescendants().OfType<TextBox>().Any(box =>
                AutomationProperties.GetName(box) == catalog["SongTitle"] && box.IsEffectivelyVisible),
                code + " translated visual editor");
            click(UiStrings.CancelEdit);
            click(UiStrings.Settings);
        }

        Select("es");
        Ui.Load(Path.Combine(path, "other-device"));
        Check(Ui.Preference == "", "language remains local to the profile");
        Ui.Load(path);
        Check(Ui.Preference == "es" && Ui.Language == "es", "explicit language survives reload");
        Select("");
        Check(Ui.Preference == "", "restore device language");
        if (Ui.Language != "en")
        {
            Select("en");
        }

        Check(UiStrings.Settings == "Settings", "English resources restored after switching languages");
        click("Close");
        Check(before.SequenceEqual(new Library(path).Last.Items.Select(i => (i.Song.Id, i.Song.Source, i.Shift))),
            "changing language preserves playlist songs");
    }
}
