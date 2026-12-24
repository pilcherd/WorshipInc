using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;

namespace Worship;

[SupportedOSPlatform("macos")]
internal static class MacProjection
{
    // NSWindow and NSScreen both use AppKit points. Taking the frame directly
    // from NSScreen avoids mixing backing pixels, points and inverted Y axes.
    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public double X, Y, Width, Height;
    }

    internal static bool Fill(Window window)
    {
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "NSWindow", Handle: var handle } || handle == 0)
        {
            return false;
        }

        var screen = Get(handle, Selector("screen"));
        if (screen == 0)
        {
            return false;
        }

        var bounds = ReadFrame(screen);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        const int joinAllSpaces = 1, ignoresCycle = 1 << 6, fullScreenAuxiliary = 1 << 8;
        Set(handle, Selector("setCollectionBehavior:"), joinAllSpaces | ignoresCycle | fullScreenAuxiliary);
        Set(handle, Selector("setLevel:"), 26); // One level above the main menu.
        SetFrame(handle, Selector("setFrame:display:"), bounds, 1);
        return ReadFrame(handle).Equals(bounds);
    }

    private static Frame ReadFrame(nint target)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            return GetFrame(target, Selector("frame"));
        }

        GetFrameIntel(out var bounds, target, Selector("frame"));
        return bounds;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Selector(string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Get(nint target, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Set(nint target, nint selector, nint value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Frame GetFrame(nint target, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void GetFrameIntel(out Frame frame, nint target, nint selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetFrame(nint target, nint selector, Frame frame, byte display);
}
