using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Runtime.InteropServices;
using Worship;

internal static partial class Program
{
    private static async Task CheckRemoteProjection(Publisher server, Peer leader, Peer driver, long version, Playlist list)
    {
        var display = new DisplaySettings(Monitor:"",Ccli:"123456");
        var idle=await leader.Exchange(new(null,version,ControlProjector:true));
        Check(idle.Projector is { Mine:true, Cue:null } && server.Local(new(null,version)).Projector?.Cue==null,
            "taking control as playlist leader does not project the restored song");
        var selected = list.Select(1);
        var claim = await driver.Exchange(new(null,version,ControlProjector:true,Cue:ProjectionCue.From(selected)));
        var host = server.Local(new(null,version));
        Check(claim.Projector?.Mine==true && !claim.Leading && host.List==null && host.Version==version &&
            display.Slide(list,list,host.Projector).Lyrics==selected.Section!.Lyrics,
            "a non-leader can drive the publisher's screen without a playlist edit");
        selected = list.Select(0) with { Part=2 };
        await driver.Exchange(new(null,version,Cue:ProjectionCue.From(selected)));
        var other = await leader.Exchange(new(null,version));
        Check(other.Leading && other.List==null &&
            display.Slide(list.Select(1),list,other.Projector).Lyrics==selected.Section!.Lyrics,
            "another joined projector receives a new verse even without playlist changes");
        var browse = list.Select(1);
        await driver.Exchange(new(null,version,Cue:ProjectionCue.From(selected,true)));
        var full=await leader.Exchange(new(null,version));
        var hostView=server.Local(new(null,version));
        var song=display.Slide(browse,list,full.Projector);
        Check(full.List==null && hostView.List==null && full.Leading &&
            song==display.Slide(list,list,hostView.Projector) &&
            selected.Current!.Song.Chart.Sections.All(s=>song.Lyrics.Contains(s.Lyrics)) &&
            song.Lyrics.Length>selected.Section!.Lyrics.Length && !song.Lyrics.Contains('['),
            "all receivers follow whole-song mode independently of local selection and playlist leadership");
        Check(display.Slide(browse,null,null).Lyrics==browse.Section!.Lyrics &&
            display.Slide(selected,null,null,true)==song,"standalone projector can toggle between a section and the whole song");
        await driver.Exchange(new(null,version,Cue:new(Guid.NewGuid(),-1)));
        Check(server.Local(new(null,version)).Projector?.Cue==null,"reject cues outside the public playlist");
        server.Local(new(null,version,ControlProjector:true,Cue:ProjectionCue.From(browse)));
        var stale = await driver.Exchange(new(null,version,ControlProjector:false));
        Check(stale.Projector is { Mine:false, Controller:"Publisher" } && stale.Projector.Cue==ProjectionCue.From(browse),
            "a previous driver cannot release another device's control");
        await driver.Exchange(new(null,version,ControlProjector:true,Cue:ProjectionCue.From(selected)));
        driver.Dispose();
        for (int i=0;i<40 && server.Local(new(null,version)).Projector?.Controller!=null;i++) await Task.Delay(25);
        Check(display.Slide(browse,list,server.Local(new(null,version)).Projector)==new SlideContent("",""),
            "disconnected controller blanks lyrics and credits");
        await leader.Exchange(new(null,version,ControlProjector:true,Cue:ProjectionCue.From(list,true)));
        Check(server.Local(new(null,version)).Projector?.Cue?.WholeSong==true,
            "another client's poll preserves the leader's whole-song selection");
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd,out NativeRect rect);
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    // Opt-in check for an extended desktop. No user profile or live playlist is opened.
    private static void NativeProjection()
    {
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().SetupWithoutStarting();
        var window = new ProjectionWindow { Opacity=0, IsHitTestVisible=false };
        var screen = window.Screens.All.FirstOrDefault(s=>!s.IsPrimary)
            ?? throw new InvalidOperationException("An extended desktop is required for this test.");
        try
        {
            window.ShowOn(screen);
            using var delay = new CancellationTokenSource(750);
            Dispatcher.UIThread.MainLoop(delay.Token);
            var actual = new PixelRect(window.Position,PixelSize.FromSize(window.ClientSize,window.RenderScaling));
            Console.WriteLine($"Target {screen.Bounds} / {screen.Scaling}x. Actual {actual} / {window.RenderScaling}x");
            if (OperatingSystem.IsWindows())
            {
                var handle = window.TryGetPlatformHandle()!.Handle;
                Check(GetWindowRect(handle,out var rect) && new PixelRect(rect.Left,rect.Top,
                    rect.Right-rect.Left,rect.Bottom-rect.Top)==screen.Bounds, "native frame matches the extended desktop");
            }
            bool coversScreen=OperatingSystem.IsMacOS()
                ? window.Screens.ScreenFromWindow(window)?.Bounds==screen.Bounds &&
                  (actual==screen.Bounds || window.ClientSize==screen.Bounds.Size.ToSize(1))
                : actual==screen.Bounds;
            Check(window.IsPresenting && coversScreen && window.Opacity==0,
                "projector covers all pixels of the secondary display");
            Check(((ProjectionSlide)window.Content!).Bounds.Size == window.ClientSize,
                "slide fills the full-screen window");
        }
        finally { window.Close(); }
        var folder=Directory.CreateTempSubdirectory("worship-screen-");
        try { NativeRemoteOutput(folder.FullName); }
        finally { folder.Delete(true); }
    }

    private static void NativeRemoteOutput(string folder)
    {
        var songs=new Library(folder);
        var list=songs.Last;
        using var host=new Publisher(list,System.Net.IPAddress.Loopback,approve:AllowTestJoin);
        new DisplaySettings(Monitor:"",Ccli:"123456") { Style=new() { BackgroundColor="#352040",
            Background=Backdrop.SongBackground } }.Save(folder);
        ProjectionWindow? output=null;
        var clock=new ManualClock();
        using var stage=new Stage(folder,songs,timeProvider:clock)
        {
            CreateProjection=()=>output=new ProjectionWindow { Opacity=0, IsHitTestVisible=false }
        };
        var main=new Window { Opacity=0, ShowActivated=false, ShowInTaskbar=false, Width=1100, Height=640, Content=stage,
            IsHitTestVisible=false, WindowStartupLocation=WindowStartupLocation.Manual };
        main.Position=main.Screens.Primary!.Bounds.Position;
        void Pump(int ms)
        {
            using var delay=new CancellationTokenSource(ms);
            Dispatcher.UIThread.MainLoop(delay.Token);
        }
        void Click(string label)
        {
            var button=stage.GetVisualDescendants().OfType<Button>().First(b=>
                b.IsEffectivelyVisible && AutomationProperties.GetName(b)==label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(70);
        }
        try
        {
            main.Show();
            Pump(750);
            var first=output;
            string? Lyrics()=>((TextBlock)((ProjectionSlide)output!.Content!).Children[0]).Text;
            bool Blank()
            {
                if (output is not { IsPresenting:true,Content:ProjectionSlide slide }) return false;
                return slide.Background is Avalonia.Media.ISolidColorBrush ink && ink.Color==Avalonia.Media.Colors.Black &&
                    slide.Children.OfType<TextBlock>().All(t=>string.IsNullOrEmpty(t.Text)) &&
                    slide.Children.OfType<Image>().All(i=>i.Source==null);
            }
            void Monitor(int index)
            {
                Click("Settings");
                Click("External display");
                Click("Output & CCLI");
                stage.GetVisualDescendants().OfType<ComboBox>().Single(b=>AutomationProperties.GetName(b)=="Projection screen").SelectedIndex=index;
                Click("Save settings");
                Pump(650);
            }
            Check(Blank(),"automatic output opens full-screen black with no background image, lyrics or credit");
            clock.Advance(90);
            Click("Control projector");
            Click("Enable verse selection");
            Check(Blank(),"taking local control keeps the output black until an explicit selection");
            Click("Next section");
            Check(Lyrics()==list.Current!.Song.Chart.Sections[1].Lyrics,"explicit section selection starts local projection");
            Check(new PlayHistory(folder).For(list.Current.Song.Id)==null,"black standby does not count a play");
            clock.Advance(35);
            Click("Previous section");
            Click("Edit");
            clock.Advance(26);
            Pump(500);
            Check(new PlayHistory(folder).For(list.Current.Song.Id)?.Count==1,"changing projected sections keeps the same play timer");
            Check(stage.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.StartsWith("1 play   •   Last played")==true),
                "the open song editor shows the new play and date");
            Click("Cancel edit");
            Click("Release projector");
            Check(output==first && Blank(),"release clears the same local window without exposing the desktop");
            Check(!stage.GetVisualDescendants().OfType<Button>().Any(b=>b.IsEffectivelyVisible &&
                AutomationProperties.GetName(b)=="Previous section") && Blank(),"idle screen has no verse controls");
            Click("Join"); Click("Enter address");
            var input=stage.GetVisualDescendants().OfType<TextBox>().Where(b=>b.IsEffectivelyVisible).ToArray();
            input[0].Text=$"127.0.0.1:{host.Port}";
            Click("Request to join");
            Pump(500);
            Check(output==first && Blank(),"joining an idle group preserves the black window");
            host.Local(new(null,1,ControlProjector:true));
            Pump(650);
            Check(Blank(),"a remote controller must select content before it is displayed");
            host.Local(new(null,1,Cue:ProjectionCue.From(list)));
            Pump(1100);
            Check(output==first && output is { IsPresenting:true, Opacity:0 } &&
                main.Screens.ScreenFromWindow(output)?.IsPrimary==false && Lyrics()==list.Section!.Lyrics,
                "a remote cue shows the selected section on the already open screen");
            clock.Advance(40);
            host.Local(new(null,1,Cue:ProjectionCue.From(list,true)));
            Pump(750);
            Check(Lyrics()==new DisplaySettings().Slide(list,null,null,true).Lyrics,
                "the native receiver switches to the complete song on a mode-only change");
            clock.Advance(21);
            host.Local(new(null,1,ControlProjector:false));
            Pump(550);
            Check(new PlayHistory(folder).For(list.Current.Song.Id)?.Count==2,"remote cues and whole-song mode count once on the actual output");
            Check(output==first && Blank(),"remote release clears lyrics, credit and custom background without closing");
            host.Local(new(null,1,ControlProjector:true,Cue:ProjectionCue.From(list)));
            Pump(650);
            Click("Leave");
            Check(output==first && Blank(),"leaving an active group keeps the same display black");
            Monitor(0);
            Check(!output!.IsVisible && host.Local(new(null,1)).Projector?.Mine==true,
                "None closes the native output without affecting the controller");
            Monitor(2);
            Check(output!=first && Blank(),"choosing a named screen immediately opens it full-screen black");
        }
        finally { main.Close(); }
    }

    private static void CheckProjectionSlides()
    {
        var window = new ProjectionWindow { Width=1280,Height=720 };
        var slide = (ProjectionSlide)window.Content!;
        var text = (TextBlock)slide.Children[0];
        void Verify(string lyrics,string label)
        {
            window.Present(new(lyrics,""));
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            var start = text.TranslatePoint(default,slide)!.Value;
            var end = text.TranslatePoint(new Point(text.Bounds.Width,text.Bounds.Height),slide)!.Value;
            var area = new Rect(start,end);
            var size = slide.Bounds.Size;
            Check(text.Text==lyrics && text.TextLayout.TextLines.Count==lyrics.Split('\n').Length &&
                area.Left>=0 && area.Top>=0 && area.Right<=size.Width && area.Bottom<=size.Height &&
                Math.Abs(area.Center.X-size.Width/2)<2 && Math.Abs(area.Center.Y-size.Height/2)<2 &&
                (area.Width>=size.Width*.91 || area.Height>=size.Height*.91),label);
        }
        window.Show();
        Verify(new Section("Verse",["[G]Morning light*","across the [D]water","[C]Quiet streets*","begin to sing"]).Lyrics,
            "joined lyrics fill the slide and stay centered");
        using (var frame = window.CaptureRenderedFrame())
            frame!.Save(Path.Combine(AppContext.BaseDirectory,"projection.png"));
        Verify("One short line","short lines grow to fit");
        var chart = new Song(Guid.NewGuid(),"{title: Morning Light}\n{artist: Group}\n{author: A. Writer}\n{ccli: 123456}\nMorning light across the water\nQuiet streets begin to sing");
        var list = new Playlist([new(chart)]);
        var settings = new DisplaySettings(Ccli:"123456");
        var slideData = settings.Slide(list,null,null);
        Check(slideData.Credit=="CCLI #123456   •   Morning Light   •   A. Writer" &&
            new DisplaySettings().Slide(list,null,null).Credit=="" &&
            settings.Slide(new([new(chart with { IsPrivate=true })]),null,null)==new SlideContent("",""),
            "a single optional CCLI footer uses the author and never reveals a private song");
        window.Present(slideData);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        var footer = (TextBlock)slide.Children[1];
        var top = footer.TranslatePoint(default,slide)!.Value;
        var bottom = footer.TranslatePoint(new Point(footer.Bounds.Width,footer.Bounds.Height),slide)!.Value;
        Check(top.X>0 && top.X<slide.Bounds.Width*.04 && top.Y>slide.Bounds.Height*.93 &&
            bottom.Y<=slide.Bounds.Height && bottom.X<=slide.Bounds.Width &&
            text.TranslatePoint(new Point(0,text.Bounds.Height),slide)!.Value.Y<top.Y,
            "footer fits at the lower left below the lyrics");
        using (var frame = window.CaptureRenderedFrame())
            frame!.Save(Path.Combine(AppContext.BaseDirectory,"projection-credit.png"));
        var style=new ProjectionStyle { AutoSize=false,FontSize=54,CreditSize=30,Top=10,Left=8,
            Horizontal=0,Vertical=0,TextColor="#FCE899",BackgroundColor="#10243C",LineSpacing=10 };
        window.Present(slideData,style);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        var origin=text.TranslatePoint(default,slide)!.Value;
        var em=text.TranslatePoint(new Point(0,text.FontSize),slide)!.Value;
        Check(Math.Abs(origin.X-slide.Bounds.Width*.08)<2 && Math.Abs(origin.Y-slide.Bounds.Height*.1)<2 &&
            Math.Abs(em.Y-origin.Y-slide.Bounds.Height*.05)<2,"projected font and margins use the actual output dimensions");
        window.Present(slideData,style with { ShowCredits=false,Outline=true,Shadow=true,Vertical=2,Horizontal=2 });
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        var edge=text.TranslatePoint(new Point(text.Bounds.Width,text.Bounds.Height),slide)!.Value;
        Check(!footer.IsVisible && edge.X>slide.Bounds.Width*.95 && edge.Y>slide.Bounds.Height*.95 &&
            edge.X<slide.Bounds.Width && edge.Y<slide.Bounds.Height,"right and bottom alignment, effects and hidden credits fit");
        Verify(string.Join("\n",Enumerable.Repeat("Morning light across the water",12)),"long sections fit without clipping");
        Check(!footer.IsVisible,"clearing the CCLI number restores the entire slide");
        window.Width=760;
        window.Height=1024;
        Verify("A longer phrase on a narrow screen\nAnother line","projected lyrics refit on a portrait display");
        window.Close();
    }
}
