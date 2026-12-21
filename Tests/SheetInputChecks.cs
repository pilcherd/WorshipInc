using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Worship;

internal static partial class Program
{
    private static void CheckSheetInput(string path)
    {
        var library=new Library(path);
        var last=library.Last.Items.Length-1;
        library.Save(library.Last.Select(last),true);
        var display=new TestDisplay();
        display.Connect(true);
        new DisplaySettings("").Save(path);
        using var stage=new Stage(path,library) { TabletDisplay=display };
        var window=new Window { Content=stage,Width=1450,Height=810 };
        window.Show();
        // Avalonia.Headless exposes mouse helpers only. Drive the touch device
        // through the same raw input callback as the platform backend.
        using var device=(TouchDevice)Activator.CreateInstance(typeof(TouchDevice))!;
        var input=(Action<RawInputEventArgs>)typeof(Avalonia.Platform.ITopLevelImpl)
            .GetProperty("Input")!.GetValue(window.PlatformImpl)!;
        ulong time=100;
        long id=0;
        void Click(string name)
        {
            var button=stage.GetVisualDescendants().OfType<Button>().First(b=>b.IsEffectivelyVisible && AutomationProperties.GetName(b)==name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Point OnLyric(int? section=null)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // A song or mode change replaces the chart. Flush the frame so
            // hit testing sees the new lyrics before sending raw touches.
            using var frame=window.CaptureRenderedFrame();
            var sheet=stage.GetVisualDescendants().OfType<FittedChart>().Single();
            Control area=section is int i ? sheet.Children[i] : sheet;
            var words=area.GetVisualDescendants().OfType<ChordWord>();
            var word=words.OrderBy(w=>Math.Abs(w.TranslatePoint(default,sheet)!.Value.X-sheet.Bounds.Width/2)).First();
            var text=word.Children[0];
            return text.TranslatePoint(new Point(text.Bounds.Width/2,text.Bounds.Height/2),window)!.Value;
        }
        void Touch(RawPointerEventType kind,Point point)
        {
            input((RawTouchEventArgs)Activator.CreateInstance(typeof(RawTouchEventArgs),
                device,time+=16,window,kind,point,RawInputModifiers.None,id)!);
            Dispatcher.UIThread.RunJobs();
        }
        void Swipe(double dx,double dy,int expected)
        {
            var start=OnLyric();
            id++;
            Touch(RawPointerEventType.TouchBegin,start);
            Touch(RawPointerEventType.TouchUpdate,start+new Point(dx/2,dy/2));
            Check(library.Last.Index==expected,"one-finger swipe changes song before lift-off");
            Touch(RawPointerEventType.TouchUpdate,start+new Point(dx,dy));
            Touch(RawPointerEventType.TouchEnd,start+new Point(dx,dy));
        }
        try
        {
            Swipe(310,10,last-1);
            Check(library.Last.Index==last-1,"touchscreen swipe right across lyrics leaves the last song");
            Swipe(-310,5,last);
            Check(library.Last.Index==last,"touchscreen swipe left across lyrics advances one song");
            void TapVerse()
            {
                var point=OnLyric(1);
                id++;
                Touch(RawPointerEventType.TouchBegin,point);
                Touch(RawPointerEventType.TouchEnd,point);
            }
            TapVerse();
            Check(library.Last.Part==0 && display.Blank,"a lyric tap without control cannot select or project a verse");
            Click("Control projector");
            TapVerse();
            Check(library.Last.Part==0 && display.Lyrics==new DisplaySettings().Slide(library.Last,null,null,true).Lyrics,
                "a chart tap in whole-song mode projects all lyrics without selecting the tapped verse");
            Click("Enable verse selection");
            TapVerse();
            Check(library.Last.Part==1 && display.Lyrics==library.Last.Section!.Lyrics,"one-finger tap projects a verse only in controller verse mode");
            var start=OnLyric(0);
            id++;
            Touch(RawPointerEventType.TouchBegin,start);
            Touch(RawPointerEventType.TouchUpdate,start+new Point(12,95));
            Touch(RawPointerEventType.TouchEnd,start+new Point(12,95));
            Check(library.Last.Index==last && library.Last.Part==1,"vertical touch drag changes neither song nor verse");
            id++;
            Touch(RawPointerEventType.TouchBegin,start);
            Touch(RawPointerEventType.TouchUpdate,start+new Point(-95,5));
            Touch(RawPointerEventType.TouchEnd,start+new Point(-95,5));
            Check(library.Last.Index==last && library.Last.Part==1,"swiping past the end cannot cue a verse");
            Swipe(160,5,last-1);
            Check(display.Blank,"swiping to a different song clears the projected verse");
            Swipe(-160,5,last);
            Check(display.Blank,"swiping back does not restore the old verse");
            Click("Project whole song");
            Check(display.Lyrics==new DisplaySettings().Slide(library.Last,null,null,true).Lyrics,
                "switching to whole song while blank projects the current song");
            Click("Full screen");
            Swipe(160,-15,last-1);
            Check(library.Last.Index==last-1,"full screen whole song touch swipe changes exactly once");
            start=OnLyric();
            id++;
            Touch(RawPointerEventType.TouchBegin,start);
            Touch(RawPointerEventType.TouchEnd,start+new Point(-100,6));
            Check(library.Last.Index==last,"quick touch swipe works with no intermediate motion event");
        }
        finally { window.Close(); }
    }
}
