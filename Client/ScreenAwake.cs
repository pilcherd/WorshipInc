using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Worship;

// Like PowerToys Awake, keep the execution state on one dedicated thread.
// No power-plan changes, simulated input, or dependency on PowerToys.
internal sealed class ScreenAwake : IDisposable
{
    [Flags]
    internal enum ExecutionState : uint
    {
        SystemRequired = 1, DisplayRequired = 2, Continuous = 0x80000000
    }

    private const ExecutionState Passive = ExecutionState.Continuous;
    private readonly Window window;
    private readonly Action<Exception> report;
    private readonly BlockingCollection<ExecutionState> requests = new();
    private Thread? worker;
    private ExecutionState requested = Passive;
    private volatile ExecutionState applied = Passive;
    private nint sessionWindow;
    private bool locked;
    private bool enabled;
    private bool disposed;

    internal ExecutionState Applied => applied;

    public ScreenAwake(Window window, bool enabled, Action<Exception> report)
    {
        this.window = window;
        this.report = report;
        window.PropertyChanged += WindowChanged;
        window.Closed += Closed;
        SetEnabled(enabled);
    }

    public void SetEnabled(bool value)
    {
        enabled = value;
        if (enabled)
        {
            if (sessionWindow == 0 && window.TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var hwnd } &&
                WTSRegisterSessionNotification(hwnd, 0))
            {
                sessionWindow = hwnd;
            }

            locked = IsLocked();
        }
        else
        {
            StopSessionNotifications();
        }

        Refresh();
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowBase.IsActiveProperty || e.Property == Window.WindowStateProperty ||
            e.Property == Visual.IsVisibleProperty)
        {
            Refresh();
        }
    }

    public void SessionChanged(bool isLocked)
    {
        locked = isLocked;
        Refresh();
    }

    public void Refresh(bool powerChanged = false)
    {
        if (disposed)
        {
            return;
        }

        var next = Passive;
        if (enabled && window.IsActive && window.IsVisible && window.WindowState != WindowState.Minimized)
        {
            next |= ExecutionState.SystemRequired;
            if (!locked)
            {
                next |= ExecutionState.DisplayRequired;
            }
        }

        if (next == requested && !(powerChanged && next != Passive))
        {
            return;
        }

        requested = next;
        if (worker == null)
        {
            worker = new Thread(Run) { Name = "Worship Inc Awake", IsBackground = true };
            worker.Start();
        }

        requests.Add(next);
    }

    private void Run()
    {
        try
        {
            foreach (var state in requests.GetConsumingEnumerable())
            {
                if (SetThreadExecutionState(state) != 0)
                {
                    applied = state;
                    continue;
                }

                SetThreadExecutionState(Passive);
                applied = Passive;
                Dispatcher.UIThread.Post(() =>
                {
                    if (disposed || requested != state)
                    {
                        return;
                    }

                    requested = Passive;
                    report(new InvalidOperationException(UiStrings.KeepAwakeFailed));
                });
            }
        }
        finally
        {
            SetThreadExecutionState(Passive);
            applied = Passive;
        }
    }

    private static bool IsLocked()
    {
        // Current session, WTSSessionInfoEx. In WTSINFOEXW the level-one
        // structure starts at byte 8, followed by ID, connection state and flags.
        if (!WTSQuerySessionInformationW(0, -1, 25, out var buffer, out var length))
        {
            return false;
        }

        try
        {
            return length >= 20 && Marshal.ReadInt32(buffer) == 1 && Marshal.ReadInt32(buffer, 16) == 0;
        }
        finally { WTSFreeMemory(buffer); }
    }

    private void StopSessionNotifications()
    {
        if (sessionWindow == 0)
        {
            return;
        }

        WTSUnRegisterSessionNotification(sessionWindow);
        sessionWindow = 0;
    }

    private void Closed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        window.PropertyChanged -= WindowChanged;
        window.Closed -= Closed;
        StopSessionNotifications();
        requests.CompleteAdding();
        worker?.Join();
        requests.Dispose();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ExecutionState SetThreadExecutionState(ExecutionState flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSRegisterSessionNotification(nint window, uint flags);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSUnRegisterSessionNotification(nint window);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern bool WTSQuerySessionInformationW(nint server, int session, int kind, out nint buffer, out int length);

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(nint buffer);
}
