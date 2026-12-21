using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace Worship;

public sealed partial class Stage
{
    private DisplaySettings display;

    private string ProjectorStatus => projectorState switch
    {
        { Mine:true } => "You control the projector",
        { Controller: {} name } => "Projector • " + name,
        _ => "No projector controller"
    };

    private static Screen[] OtherScreens(Window window)
    {
        var current = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        return window.Screens.All.Where(s=>s.Bounds != current?.Bounds).ToArray();
    }

    private static string MonitorId(Screen screen) => $"{screen.DisplayName} @ {screen.Bounds.X},{screen.Bounds.Y}";

    internal static Screen? TargetScreen(Window window, string monitor) =>
        monitor==DisplaySettings.NoMonitor ? null :
            OtherScreens(window).FirstOrDefault(s=>monitor.Length==0 || MonitorId(s)==monitor);

    private bool HasOutput(string monitor) => TabletDisplay?.Selected(monitor) ??
        (Main is {} main && TargetScreen(main,monitor)!=null);

    private OutputScreen[] OutputScreens()
    {
        if (TabletDisplay is {} tablet) return tablet.Screen is {} output ? [output] : [];
        if (Main is not {} window) return [];
        return OtherScreens(window).Select((s,i)=>new OutputScreen(MonitorId(s),
            $"{s.DisplayName ?? "Screen "+(i+1)}   •   {s.Bounds.Width} × {s.Bounds.Height}   ({s.Bounds.X}, {s.Bounds.Y})",
            (double)s.Bounds.Width/Math.Max(1,s.Bounds.Height))).ToArray();
    }

    private void ExternalDisplay() => ExternalDisplay(false);

    private void ExternalDisplay(bool startOnSave)
    {
        var draft=display with { SongStyles=new(display.SongStyles) };
        var pictures=new ProjectionPictures(profile);
        bool closed=false;
        // Keep the style preview on the original song while the group changes cues.
        var example=display.Slide(list,shared,projectorState,wholeSong);
        if (example.SongId==null) example=display.Slide(list,null,null,wholeSong);
        var song=example.SongId;
        var selected=list.Items.FirstOrDefault(e=>e.Song.Id==song)?.Song;
        bool custom=song.HasValue && draft.SongStyles.ContainsKey(song.Value);
        int tab=0;
        var screenList=OutputScreens();

        var slide=new ProjectionSlide { Height=1080 };
        var miniature=new Viewbox { Child=slide,Stretch=Stretch.Uniform };
        var caption=Text("",14,bold:true);
        var preview=new Border { Background=Brush.Parse("#DFE8F0"),CornerRadius=new(8),Child=miniature,ClipToBounds=true };
        var fields=new StackPanel { Spacing=9,Margin=new(0,2,10,0) };
        var scroll=Scroll(fields);
        var tabs=new Grid { ColumnDefinitions=new("*,*,*,*") };
        var scope=Text("",13,"#47627A");
        var style=draft.StyleFor(song);
        var help=Explanation("");
        var fits=new[] { "Fill and crop","Fit inside","Stretch" };
        bool logoPreview=false;
        void Refresh()
        {
            var target=screenList.FirstOrDefault(s=>draft.Monitor=="" || s.Id==draft.Monitor);
            slide.Width=target==null ? 1920 : 1080d*target.Aspect;
            var content=tab==3 ? draft.Slide(list,shared,projectorState,wholeSong) : example;
            if (tab!=3 && selected!=null) content=content with { Credit=draft.Credit(selected) };
            var look=tab==3 ? draft.StyleFor(content.SongId) : style;
            if (content.SongId==null)
            {
                content=new("Morning light across the water\nQuiet streets begin to sing",
                    draft.Ccli.Length>0 ? $"CCLI #{draft.Ccli}   •   Morning Light   •   A. Writer" : "");
                caption.Text="Sample slide";
            }
            else caption.Text=content.SongId==song ? selected?.Chart.Title : list.Items.FirstOrDefault(e=>e.Song.Id==content.SongId)?.Song.Chart.Title;
            if (logoPreview && draft.Logo is Guid logo)
            {
                look=new() { Background=Backdrop.Image,Picture=logo,Fit=draft.LogoFit,Darken=0 };
                content=new("","",Guid.Empty);
                caption.Text="Logo preview";
            }
            slide.Present(content,look,pictures.Get(look,content.SongId));
            scope.Text=tab==3 ? "Output settings apply to this device." : custom ? "Only this song uses these changes." : "Default for songs without an override.";
            help.Text=draft.Monitor==DisplaySettings.NoMonitor
                ? "No screen on this device. You can still use the projector icon to control other screens in the group."
                : "This screen stays full-screen black until someone takes control with the projector icon and selects a song or section. Choose None to turn off this output.";
        }
        void ChangeStyle(ProjectionStyle next)
        {
            style=next;
            if (custom && song.HasValue) draft.SongStyles[song.Value]=style;
            else draft=draft with { Style=style };
            Refresh();
        }

        void TextPage()
        {
            var size=Adjust("Lyric font size",style.FontSize,1,180,n=>ChangeStyle(style with { FontSize=n }));
            size.IsEnabled=!style.AutoSize;
            var auto=Toggle("Auto font size",style.AutoSize,on=>
            {
                size.IsEnabled=!on;
                ChangeStyle(style with { AutoSize=on });
            });
            fields.Children.Add(auto);
            fields.Children.Add(Pair(size,Adjust("Credit font size",style.CreditSize,10,64,n=>ChangeStyle(style with { CreditSize=n }))));
            fields.Children.Add(Explanation("Turn off Auto to choose a size. Long sections still shrink to fit."));
            fields.Children.Add(Pair(
                Labeled("Horizontal",Choice("Horizontal alignment",["Left","Centre","Right"],style.Horizontal,n=>ChangeStyle(style with { Horizontal=n }))),
                Labeled("Vertical",Choice("Vertical alignment",["Top","Middle","Bottom"],style.Vertical,n=>ChangeStyle(style with { Vertical=n })))));
            fields.Children.Add(Adjust("Extra line spacing",style.LineSpacing,0,60,n=>ChangeStyle(style with { LineSpacing=n }),"%"));
            fields.Children.Add(Text("Screen margins",16,bold:true));
            fields.Children.Add(Pair(
                Adjust("Left",style.Left,0,35,n=>ChangeStyle(style with { Left=n }),"%"),
                Adjust("Right",style.Right,0,35,n=>ChangeStyle(style with { Right=n }),"%")));
            fields.Children.Add(Pair(
                Adjust("Top",style.Top,0,35,n=>ChangeStyle(style with { Top=n }),"%"),
                Adjust("Bottom",style.Bottom,0,35,n=>ChangeStyle(style with { Bottom=n }),"%")));
        }

        void AppearancePage()
        {
            var fonts=FontManager.Current.SystemFonts.Select(f=>f.Name).Append(style.Font)
                .Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().Order().Prepend("App default").ToArray();
            var fontPicker=Choice("Typeface",fonts,Math.Max(0,Array.IndexOf(fonts,style.Font)),
                n=>ChangeStyle(style with { Font=n==0 ? "" : fonts[n] }));
            fields.Children.Add(Labeled("Typeface",fontPicker));
            fields.Children.Add(Toggle("Bold lyrics",style.Bold,on=>ChangeStyle(style with { Bold=on })));
            fields.Children.Add(Toggle("Show credits when a CCLI number is set",style.ShowCredits,on=>ChangeStyle(style with { ShowCredits=on })));
            fields.Children.Add(Colour("Text colour",style.TextColor,c=>ChangeStyle(style with { TextColor=c })));
            fields.Children.Add(Pair(
                Toggle("Outline",style.Outline,on=>ChangeStyle(style with { Outline=on })),
                Toggle("Shadow",style.Shadow,on=>ChangeStyle(style with { Shadow=on }))));
            fields.Children.Add(Colour("Outline and shadow colour",style.EdgeColor,c=>ChangeStyle(style with { EdgeColor=c })));
            fields.Children.Add(Pair(
                Adjust("Shadow depth",style.ShadowDepth,0,10,n=>ChangeStyle(style with { ShadowDepth=n })),
                Adjust("Direction",style.ShadowDirection,0,360,n=>ChangeStyle(style with { ShadowDirection=n }),"°")));
        }

        async Task ChoosePicture(bool logo)
        {
            if (TopLevel.GetTopLevel(this) is not {} top) return;
            var id=await pictures.Choose(top.StorageProvider);
            if (closed) { pictures.Dispose(); return; }
            if (id==null) return;
            if (logo) draft=draft with { Logo=id };
            else ChangeStyle(style with { Picture=id,Background=Backdrop.Image });
            Build(tab);
            logoPreview=logo;
            Refresh();
        }
        void BackgroundPage()
        {
            fields.Children.Add(Labeled("Background",Choice("Projection background",["Solid colour","Use song sheet background","Custom image"],
                (int)style.Background,n=>{ ChangeStyle(style with { Background=(Backdrop)n }); Build(tab); })));
            fields.Children.Add(Colour("Background colour",style.BackgroundColor,c=>ChangeStyle(style with { BackgroundColor=c })));
            if (style.Background==Backdrop.Image)
                fields.Children.Add(TaskButton(style.Picture==null ? "Choose image" : "Change image",()=>ChoosePicture(false),"image-square"));
            if (style.Background!=Backdrop.Solid)
            {
                fields.Children.Add(Labeled("Image fit",Choice("Image fit",fits,(int)style.Fit,n=>ChangeStyle(style with { Fit=(PictureFit)n }))));
                fields.Children.Add(Adjust("Darken image",style.Darken,0,100,n=>ChangeStyle(style with { Darken=n }),"%"));
            }
            fields.Children.Add(Text("Standby logo",16,bold:true));
            fields.Children.Add(Explanation("Use the picture button beside Chords while projecting to switch between lyrics and a logo on this device."));
            var actions=Row(TaskButton(draft.Logo==null ? "Choose logo" : "Change logo",()=>ChoosePicture(true),"image-square"));
            if (draft.Logo!=null)
            {
                actions.Children.Add(Btn("Preview",()=>{ logoPreview=!logoPreview; Refresh(); },light:true));
                actions.Children.Add(Btn("Remove",()=>{ draft=draft with { Logo=null }; Build(tab); },light:true));
                fields.Children.Add(Choice("Logo fit",fits,(int)draft.LogoFit,n=>{ draft=draft with { LogoFit=(PictureFit)n }; logoPreview=true; Refresh(); }));
            }
            fields.Children.Add(actions);
        }

        void OutputPage()
        {
            if (Main!=null || TabletDisplay!=null)
            {
                var monitors=new List<string> { DisplaySettings.NoMonitor,"" };
                var labels=new List<string> { "None","Automatic • first other screen" };
                monitors.AddRange(screenList.Select(s=>s.Id));
                labels.AddRange(screenList.Select(s=>s.Label));
                if (!monitors.Contains(draft.Monitor))
                {
                    monitors.Add(draft.Monitor);
                    labels.Add("Unavailable • "+draft.Monitor);
                }
                fields.Children.Add(Labeled("Project lyrics on",Choice("Projection screen",labels.ToArray(),monitors.IndexOf(draft.Monitor),
                    n=>{ draft=draft with { Monitor=monitors[n] }; Refresh(); })));
                if (screenList.Length==0) fields.Children.Add(Explanation(TabletDisplay!=null
                    ? "Connect a display by cable or AirPlay. Automatic will start when iPadOS makes the display available."
                    : "No extended display detected."));
            }
            fields.Children.Add(help);
            if (Online) fields.Children.Add(Text(ProjectorStatus,14,"#08786E",true));
            var number=new TextBox { Text=draft.Ccli, Watermark="Leave blank to hide credits",MaxLength=32 };
            AutomationProperties.SetName(number,"CCLI licence number");
            number.TextChanging+=(_,_)=>{ draft=draft with { Ccli=(number.Text??"").Trim().TrimStart('#').Trim() }; Refresh(); };
            fields.Children.Add(Labeled("CCLI licence number",number));
            fields.Children.Add(Explanation("Displayed once at the bottom left with the title, author and any copyright notice."));
        }

        var reset=Btn("Reset style",null,light:true,icon:"arrows-clockwise");
        var active=new CheckBox { Content="Custom style for this song",IsChecked=custom };
        AutomationProperties.SetName(active,"Custom style for this song");
        reset.Click+=(_,_)=>{ ChangeStyle(new()); Build(tab); };
        active.IsCheckedChanged+=(_,_)=>
        {
            if (!song.HasValue) return;
            custom=active.IsChecked==true;
            if (custom) draft.SongStyles[song.Value]=style;
            else draft.SongStyles.Remove(song.Value);
            style=draft.StyleFor(song);
            Build(tab);
        };
        HoverHint.SetTip(active,selected?.Chart.Title);
        void Build(int page)
        {
            tab=page;
            active.IsVisible=selected!=null && tab!=3;
            reset.IsVisible=tab!=3;
            logoPreview=false;
            fields.Children.Clear();
            tabs.Children.Clear();
            scroll.Offset=default;
            string[] names=["Size & layout","Appearance","Background","Output & CCLI"];
            for (int i=0;i<names.Length;i++)
            {
                int index=i;
                var b=Btn(names[i],()=>Build(index),light:i!=tab);
                b.Margin=new(2,0);
                b.HorizontalAlignment=HorizontalAlignment.Stretch;
                b.Padding=new(3,4);
                Grid.SetColumn(b,i);
                tabs.Children.Add(b);
            }
            switch (tab)
            {
                case 0: TextPage(); break;
                case 1: AppearancePage(); break;
                case 2: BackgroundPage(); break;
                case 3: OutputPage(); break;
            }
            Refresh();
        }
        void Save()
        {
            if (draft.Ccli.Any(c=>!char.IsAsciiDigit(c)))
            {
                Build(3);
                error!.Text="Enter the CCLI number using digits only, or leave it blank.";
                return;
            }
            if (startOnSave && draft.Monitor!=DisplaySettings.NoMonitor && !HasOutput(draft.Monitor))
            {
                error!.Text="Choose a connected external display.";
                return;
            }
            try { pictures.Save(draft); draft.Save(profile); }
            catch (Exception ex) { Fail(ex); return; }
            display=draft;
            if (display.Monitor==DisplaySettings.NoMonitor) localProjecting=false;
            else if (startOnSave && !Online) localProjecting=true;
            if (display.Logo==null) showLogo=false;
            CloseDialog();
            Draw();
        }

        var scopeBox=Scroll(new StackPanel { Spacing=6,Children={caption,active,scope,reset} });
        var details=Layout("Auto,14,*","*",(tabs,0,0),(scroll,2,0));
        var footer=Row(Btn("Cancel",CloseDialog,light:true),Btn("Save settings",Save,icon:"floppy-disk"));
        footer.HorizontalAlignment=HorizontalAlignment.Right;
        footer.Margin=new(0,16,0,0);
        var previewBox=new Border { Padding=new(14),CornerRadius=new(12),Background=Brush.Parse("#F1F6FA") };
        var body=new Grid();
        bool? compactLayout=null;
        void Arrange()
        {
            bool narrow=width<930 && Bounds.Height>=610;
            body.Height=Math.Clamp(Bounds.Height-255,175,narrow ? 570 : 530);
            preview.Height=narrow ? 130 : Math.Clamp(body.Height-175,90,220);
            if (compactLayout==narrow) return;
            compactLayout=narrow;
            if (previewBox.Child is Grid old) old.Children.Clear();
            previewBox.Child=null;
            body.Children.Clear();
            body.RowDefinitions=new(narrow ? "Auto,14,*" : "*");
            body.ColumnDefinitions=new(narrow ? "*" : "4*,22,5*");
            previewBox.Child=narrow ? Layout("140","*,14,*",(preview,0,0),(scopeBox,0,2))
                : Layout("Auto,14,*","*",(preview,0,0),(scopeBox,2,0));
            Grid.SetRow(details,narrow ? 2 : 0);
            Grid.SetColumn(details,narrow ? 0 : 2);
            body.Children.AddRange([previewBox,details]);
        }
        void Resize(object? sender,SizeChangedEventArgs args) => Arrange();
        Arrange();
        SizeChanged+=Resize;
        Build(startOnSave ? 3 : 0);
        Dialog("External display",body,()=>
        {
            refreshScreenOptions=null;
            SizeChanged-=Resize;
            closed=true;
            pictures.Dispose();
        },back:Settings,footer:footer,maxWidth:1030,scroll:false);
        refreshScreenOptions=()=>
        {
            screenList=OutputScreens();
            if (tab==3) Build(tab);
            else Refresh();
        };
    }
}
