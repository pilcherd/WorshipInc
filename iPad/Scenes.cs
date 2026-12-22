using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.iOS;
using Foundation;
using ObjCRuntime;
using UIKit;
using Worship;

// The keyboard's Paste action travels up UIKit's responder chain from
// Avalonia's text input responder. Only the operator view handles edits.
internal sealed class OperatorView : AvaloniaView
{
    private TextBox? PasteTarget => (Content as Border)?.Child is TabletViewport viewport
        ? viewport.PasteTarget : null;

    public override bool CanPerform(Selector action, NSObject? withSender) =>
        action.Name == "paste:"
            ? PasteTarget != null && UIPasteboard.General.HasStrings
            : base.CanPerform(action, withSender);

    public override void Paste(NSObject? sender) => PasteTarget?.Paste();
}

[Register("WorshipOperatorScene")]
public sealed class OperatorScene : UIWindowSceneDelegate
{
    public override UIWindow? Window { get; set; }
    private AvaloniaView? view;
    private NSObject? registration;
    private NSObject? keyboardFrame, keyboardHide;

    private void SetKeyboard(Avalonia.Rect frame)
    {
        if (view?.Content is Border { Child: TabletViewport viewport })
            viewport.SetKeyboard(frame);
    }

    public override void WillConnect(UIScene scene,UISceneSession session,UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene screen) return;
        var app=AppDelegate.Current;
        if (app.Window!=null)
        {
            // Only one scene may edit the live playlist or write the local database.
            UIApplication.SharedApplication.RequestSceneSessionDestruction(session,null,null);
            return;
        }
        view=new OperatorView();
        var controller=new DefaultAvaloniaViewController { View=view };
        view.InitWithController(controller);
        Window=app.Window=new UIWindow(screen) { RootViewController=controller };
        view.Content=app.MainView ??= App.MobileView(Stage.DataPath,app.Output,app.Awake);
        // Keyboard frames are screen-relative, including in Split View and Stage Manager.
        var center=NSNotificationCenter.DefaultCenter;
        keyboardFrame=center.AddObserver(UIKeyboard.WillChangeFrameNotification,notification=>
        {
            if (view==null) return;
            var frame=view.ConvertRectFromCoordinateSpace(UIKeyboard.FrameEndFromNotification(notification),
                screen.Screen.CoordinateSpace);
            SetKeyboard(new Avalonia.Rect(frame.X,frame.Y,frame.Width,frame.Height));
        });
        keyboardHide=center.AddObserver(UIKeyboard.WillHideNotification,_=>SetKeyboard(default));
        Window.MakeKeyAndVisible();
        if (OperatingSystem.IsIOSVersionAtLeast(27))
            registration=RegisterDisplay(controller);
    }

    public override void DidBecomeActive(UIScene scene)
    {
        if (Window!=null) AppDelegate.Current.Awake.SetActive(true);
    }
    public override void WillResignActive(UIScene scene)
    {
        if (Window!=null) AppDelegate.Current.Awake.SetActive(false);
    }
    public override void DidEnterBackground(UIScene scene)
    {
        if (Window==null) return;
        AppDelegate.Current.Awake.SetActive(false);
        AppDelegate.Current.Foreground(false);
    }
    public override void WillEnterForeground(UIScene scene) => AppDelegate.Current.Foreground(true);

    public override void DidDisconnect(UIScene scene)
    {
        if (view==null || Window==null) return;
        AppDelegate.Current.Awake.SetActive(false);
        keyboardFrame?.Dispose();
        keyboardHide?.Dispose();
        keyboardFrame=keyboardHide=null;
        SetKeyboard(default);
        if (registration!=null)
        {
            Window.RootViewController?.PerformSelector(new Selector("unregisterSceneAccessory:"),registration);
            registration.Dispose();
            registration=null;
        }
        view.Content=null;
        AppDelegate.Current.Window=null;
        Window.Hidden=true;
        Window.RootViewController=null;
        Window.Dispose();
        Window=null;
        view.Dispose();
        view=null;
    }

    // iPadOS 27 requires a registered scene accessory. Use its public Objective-C
    // selectors because our .NET 10 UIKit reference assembly targets iOS 26.
    [DllImport("/usr/lib/libobjc.A.dylib",EntryPoint="objc_msgSend")]
    private static extern nint Send(nint receiver,nint selector,nint argument);

    [System.Runtime.Versioning.SupportedOSPlatform("ios27.0")]
    private static NSObject? RegisterDisplay(UIViewController controller)
    {
        var type=Class.GetHandle("UISceneAccessory");
        var register=new Selector("registerSceneAccessory:");
        if (type==IntPtr.Zero || !controller.RespondsToSelector(register)) return null;
        using var configuration=new UISceneConfiguration("Lyrics",UIWindowSceneSessionRole.ExternalDisplayNonInteractive)
        {
            DelegateClass=new Class(typeof(LyricsScene))
        };
        var create=Selector.GetHandle("externalNonInteractiveSceneAccessoryWithConfiguration:");
        var accessory=Send(type,create,configuration.Handle);
        return accessory==0 ? null : Runtime.GetNSObject(Send(controller.Handle,register.Handle,accessory));
    }
}

[Register("WorshipLyricsScene")]
public sealed class LyricsScene : UIWindowSceneDelegate
{
    public override UIWindow? Window { get; set; }
    private AvaloniaView? view;
    internal UIWindowScene? DisplayScene { get; private set; }
    private static IPadDisplay Output => AppDelegate.Current.Output;

    public override void WillConnect(UIScene scene,UISceneSession session,UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene display) return;
        DisplayScene=display;
        Output.Connect(this);
    }

    public override void DidDisconnect(UIScene scene)
    {
        Output.Disconnect(this);
        DisplayScene=null;
    }

    public override void DidBecomeActive(UIScene scene) => Output.ActivityChanged(this);
    public override void DidEnterBackground(UIScene scene) => Output.ActivityChanged(this);

    internal void Show(ProjectionSlide slide)
    {
        if (DisplayScene==null || Window!=null) return;
        TopLevel.SetAutoSafeAreaPadding(slide,false);
        view=new AvaloniaView { UserInteractionEnabled=false,BackgroundColor=UIColor.Black };
        var controller=new DefaultAvaloniaViewController { View=view };
        view.InitWithController(controller);
        view.Content=slide;
        // This window never becomes key. Keyboard and touch stay with the operator.
        Window=new UIWindow(DisplayScene)
        {
            BackgroundColor=UIColor.Black,RootViewController=controller,
            UserInteractionEnabled=false,Hidden=false
        };
    }

    internal void Hide()
    {
        if (Window==null) return;
        Window.Hidden=true;
        if (view!=null) view.Content=null;
        Window.RootViewController=null;
        Window.Dispose();
        Window=null;
        view?.Dispose();
        view=null;
    }
}

internal sealed class IPadDisplay : ITabletDisplay
{
    private LyricsScene? current;
    public event Action? Changed;
    public ProjectionSlide? Slide { get; private set; }
    public bool Visible => current?.Window is { Hidden:false } &&
        current.DisplayScene?.ActivationState==UISceneActivationState.ForegroundActive;

    public OutputScreen? Screen
    {
        get
        {
            if (current?.DisplayScene is not {} scene) return null;
            var space=OperatingSystem.IsIOSVersionAtLeast(26) || OperatingSystem.IsMacCatalystVersionAtLeast(26)
                ? scene.EffectiveGeometry.CoordinateSpace : scene.CoordinateSpace;
            var size=space.Bounds.Size;
            if (size.Width<=0 || size.Height<=0) return null;
            return new("iPad external display",$"External display   •   {size.Width:0} × {size.Height:0}",
                (double)size.Width/(double)size.Height);
        }
    }

    public void Connect(LyricsScene scene)
    {
        if (current!=null) Disconnect(current);
        current=scene;
        if (Changed==null) SetOutput(this.Selected(DisplaySettings.Load(Stage.DataPath).Monitor));
        Changed?.Invoke();
    }

    public void ActivityChanged(LyricsScene scene)
    {
        if (current==scene) Changed?.Invoke();
    }

    public void Disconnect(LyricsScene scene)
    {
        if (current!=scene) return;
        SetOutput(false);
        current=null;
        Changed?.Invoke();
    }

    public void SetOutput(bool enabled)
    {
        if (!enabled)
        {
            current?.Hide();
            Slide=null;
        }
        else if (current!=null && Slide==null)
        {
            Slide=new ProjectionSlide();
            Slide.Present(new("",""));
            current.Show(Slide);
        }
    }
}
