using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static void CheckLanguages(string path, Window window, Action<string> click, Func<string,bool> shows)
    {
        Check(Ui.Resolve("es-MX")=="es" && Ui.Resolve("pt-PT")=="pt-BR" &&
            Ui.Resolve("fil-PH")=="fil" && Ui.Resolve("tl")=="fil" && Ui.Resolve("ja-JP")=="en",
            "regional language matching and English fallback");
        var before=new Library(path).Last.Items.Select(i=>(i.Song.Id,i.Song.Source,i.Shift)).ToArray();
        var keys=Ui.Read("es").Keys.ToHashSet();
        Check(keys.Contains("Language"),"embedded translation resources");
        var manifest=Path.Combine(AppContext.BaseDirectory,"../../../../iPad/Info.plist");
        var locales=System.Xml.Linq.XDocument.Load(manifest).Descendants("key")
            .Single(k=>k.Value=="CFBundleLocalizations").ElementsAfterSelf().First()
            .Elements("string").Select(s=>s.Value);
        Check(locales.SequenceEqual(Ui.Codes.Skip(1)),"iPad and app language lists match");
        void Select(string code)
        {
            var selector=window.GetVisualDescendants().OfType<ComboBox>().Single(c=>
                c.IsEffectivelyVisible && AutomationProperties.GetName(c)==Ui.T("Language"));
            var scroll=selector.GetVisualAncestors().OfType<ScrollViewer>().First();
            var right=selector.TranslatePoint(new Point(selector.Bounds.Width,0),scroll);
            Check(right.HasValue && right.Value.X<=scroll.Bounds.Width-15 &&
                !shows(Ui.T("CURRENT SONG")), "settings reserve scrollbar space and omit duplicate song editing");
            selector.SelectedIndex=Array.IndexOf(Ui.Codes,code);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
        click("Settings");
        foreach (var code in Ui.Codes.Skip(2))
        {
            var catalog=Ui.Read(code);
            Check(keys.SetEquals(catalog.Keys) && catalog.Values.All(v=>!string.IsNullOrWhiteSpace(v)),
                code+" catalog complete");
            foreach (var (key,value) in catalog)
            {
                if (!key.Contains('{')) continue;
                var original=System.Text.CompositeFormat.Parse(key);
                var translated=System.Text.CompositeFormat.Parse(value);
                Check(original.MinimumArgumentCount==translated.MinimumArgumentCount,code+" format "+key);
            }
            Select(code);
            Check(Ui.Language==code && shows(catalog["Settings"]) && Ui.T("Unknown label")=="Unknown label",
                code+" settings refresh and missing-key fallback");
            click(Ui.T("Close"));
            click(Ui.T("Edit"));
            Check(window.GetVisualDescendants().OfType<TextBox>().Any(box=>
                AutomationProperties.GetName(box)==catalog["Song title"] && box.IsEffectivelyVisible),
                code+" translated visual editor");
            click(Ui.T("Cancel edit"));
            click(Ui.T("Settings"));
        }
        Select("es");
        Ui.Load(Path.Combine(path,"other-device"));
        Check(Ui.Preference=="","language remains local to the profile");
        Ui.Load(path);
        Check(Ui.Preference=="es" && Ui.Language=="es","explicit language survives reload");
        Select("");
        Check(Ui.Preference=="","restore device language");
        if (Ui.Language!="en") Select("en");
        click("Close");
        Check(before.SequenceEqual(new Library(path).Last.Items.Select(i=>(i.Song.Id,i.Song.Source,i.Shift))),
            "changing language preserves playlist songs");
    }
}
