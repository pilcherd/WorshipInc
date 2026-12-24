using Avalonia.Threading;

namespace Worship;

// The stage owns the TCP session. Only its DNS-SD registration is disposable
// when Wi-Fi goes away. Run all transitions on the stage's dispatcher.
internal sealed class PlaylistAdvertisement(string name, int port, TimeProvider clock,
    Func<Discovery> create, Func<LanAddress[]> addresses) : IDisposable
{
    private const int InitialRetrySeconds = 2;
    private const int MaxRetrySeconds = 30;
    private const int WakeGapSeconds = 8;
    private const int NetworkCheckSeconds = 5;
    private const int RegistrationTimeoutSeconds = 12;

    private Discovery? active;
    private LanAddress[] networks = [];
    private DateTimeOffset lastTick, checkNetwork, attempt, deadline;
    private bool disposed, registered, wakePending;
    private int retrySeconds = InitialRetrySeconds;

    public string? Status
    {
        get; private set;
    }

    public event Action? Changed;

    public void Start()
    {
        lastTick = clock.GetUtcNow();
        networks = addresses();
        Announce(lastTick);
    }

    // The Windows power notification may arrive before DHCP, and automatic
    // resume and user resume can arrive together. Coalesce them on the next tick.
    public void Resume() => wakePending = true;

    public void Tick()
    {
        if (disposed)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var elapsed = now - lastTick;
        lastTick = now;
        // Also cover suspended mobile apps and machines that miss the power event.
        if (wakePending || elapsed > TimeSpan.FromSeconds(WakeGapSeconds) || elapsed < TimeSpan.Zero)
        {
            wakePending = false;
            retrySeconds = InitialRetrySeconds;
            Reset(now, UiStrings.Reconnecting);
            return;
        }

        if (active == null)
        {
            if (now < attempt)
            {
                return;
            }

            networks = addresses();
            Announce(now);
            return;
        }

        if (!registered && now >= deadline)
        {
            Retry(now);
            return;
        }

        if (now < checkNetwork)
        {
            return;
        }

        checkNetwork = now.AddSeconds(NetworkCheckSeconds);
        if (!networks.ToHashSet().SetEquals(addresses()))
        {
            Reset(now, UiStrings.Reconnecting);
        }
    }

    private void Announce(DateTimeOffset now)
    {
        if (OperatingSystem.IsWindows() && networks.Length == 0)
        {
            Reset(now, UiStrings.WaitingForLAN);
            return;
        }

        var service = active = create();
        deadline = now.AddSeconds(RegistrationTimeoutSeconds);
        checkNetwork = now.AddSeconds(NetworkCheckSeconds);
        service.Registered += () => Dispatcher.UIThread.Post(() =>
        {
            if (active != service)
            {
                return;
            }

            registered = true;
            retrySeconds = InitialRetrySeconds;
            Status = null;
            Changed?.Invoke();
        });
        service.Failed += _ => Dispatcher.UIThread.Post(() =>
        {
            if (active == service)
            {
                Retry(clock.GetUtcNow());
            }
        });
        try
        {
            service.Publish(name, port);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or
            System.Net.NetworkInformation.NetworkInformationException or DllNotFoundException or EntryPointNotFoundException)
        {
            Retry(now);
        }
    }

    private void Retry(DateTimeOffset now)
    {
        Reset(now, UiStrings.RetryingBonjour);
        retrySeconds = Math.Min(MaxRetrySeconds, retrySeconds * 2);
    }

    private void Reset(DateTimeOffset now, string status)
    {
        Clear();
        attempt = now.AddSeconds(retrySeconds);
        if (Status == status)
        {
            return;
        }

        Status = status;
        Changed?.Invoke();
    }

    private void Clear()
    {
        var old = active;
        active = null;
        registered = false;
        old?.Dispose();
    }

    public void Dispose()
    {
        disposed = true;
        Clear();
    }
}
