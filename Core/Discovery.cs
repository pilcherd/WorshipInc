using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Worship;

public record Room(string Name, string Host, int Port)
{
    internal const int PinHexLength = 16;
    private const int PinSuffixLength = PinHexLength + 1;

    public override string ToString() => Name;

    public string? Fingerprint => Name.Length > PinSuffixLength && Name[^PinSuffixLength] == '-' && Name[^PinHexLength..].All(char.IsAsciiHexDigit)
        ? Name[^PinHexLength..] : null;

    public string Device
    {
        get
        {
            const string prefix = "Worship Inc ";
            var label = Fingerprint == null ? Name : Name[..^PinSuffixLength];
            return (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? label[prefix.Length..] : label).Trim();
        }
    }
}

public abstract class Discovery : IDisposable
{
    // Integration tests exercise native Bonjour in a separate service namespace.
    public static readonly string Type = AppContext.TryGetSwitch("WorshipInc.TestDiscovery", out var test) && test
        ? "_winc-test._tcp" : "_worshipinc._tcp";

    public static Discovery Create() => OperatingSystem.IsWindows() ? new WindowsDiscovery() : new AppleDiscovery();

    public event Action<Room>? Found;

    public event Action<string>? Removed;

    public event Action<string>? Failed;

    public event Action? Registered;

    protected void ConfirmRegistration() => Registered?.Invoke();

    protected void Report(Room room) => Found?.Invoke(room);

    protected void Withdraw(string name) => Removed?.Invoke(name);

    protected void Error(int status) => Failed?.Invoke($"Bonjour error {status}. Use the manual address.");

    public abstract void Browse();

    public abstract void Publish(string name, int port);

    public abstract void Dispose();
}

// WinDNS callbacks can arrive after cancellation. Opaque numeric contexts never dereference freed handles.
internal sealed class WindowsDiscovery : Discovery
{
    private const int AddressRecordType = 1;
    private const int PointerRecordType = 12;
    private const int ServiceRecordType = 33;
    private const int ResolveCooldownMilliseconds = 3_000;

    private static readonly string Service = Type + ".local";
    private const int Pending = 9506;
    private static int serial;
    private static readonly ConcurrentDictionary<nint, WindowsDiscovery> Active = new();
    private readonly nint id = Interlocked.Increment(ref serial);
    // On VPN-connected PCs Windows may otherwise resolve the VPN address first.
    // Leave WinDNS on all interfaces when there are multiple physical LANs.
    private readonly LanAddress? lan = LanAddress.Current() is [var only] ? only : null;
    // WinDNS retains the address of DNS_SERVICE_CANCEL for the asynchronous query.
    // Keep each address stable even when a collection moves the discovery object.
    private readonly nint[] browseCancel = GC.AllocateArray<nint>(1, pinned: true);
    private static readonly ConcurrentDictionary<nint, (nint Browser, nint[] Cancel)> Resolving = new();
    private nint instance;
    private readonly ConcurrentDictionary<string, long> lastResolve = new(StringComparer.OrdinalIgnoreCase);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void Callback(int status, nint context, nint result);

    private static readonly Callback BrowseResult = OnBrowse, ResolveResult = OnResolve, RegisterResult = OnRegister;

    [StructLayout(LayoutKind.Sequential)]
    private struct Query
    {
        public int Version, Interface;
        public nint Name, Handler, Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public Query Query;
        public nint Credentials;
        public int Unicast;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Record
    {
        public nint Next, Name;
        public ushort Kind, Size;
        public uint Flags, Ttl, Reserved;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceInfo
    {
        public nint Name, Host, IPv4, IPv6;
        public ushort Port;
    }

    private Query CreateQuery(nint data, Callback handler) => new()
    {
        Version = 1,
        Interface = lan?.InterfaceIndex ?? 0,
        Name = data,
        Handler = Marshal.GetFunctionPointerForDelegate(handler),
        Context = id
    };

    public override void Browse()
    {
        Active[id] = this;
        QueryService(Service, true);
    }

    private void QueryService(string name, bool browse)
    {
        var ptr = Marshal.StringToHGlobalUni(name);
        try
        {
            var q = CreateQuery(ptr, browse ? BrowseResult : ResolveResult);
            int status;
            if (browse)
            {
                status = DnsServiceBrowse(ref q, ref browseCancel[0]);
            }
            else
            {
                // Resolutions may finish after the Join dialog has closed.
                var cancel = GC.AllocateArray<nint>(1, pinned: true);
                q.Context = Interlocked.Increment(ref serial);
                Resolving[q.Context] = (id, cancel);
                status = DnsServiceResolve(ref q, ref cancel[0]);
                if (status != Pending)
                {
                    Resolving.TryRemove(q.Context, out _);
                }
            }

            if (status is not (Pending or 0))
            {
                Error(status);
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    // WinDNS can return a complete browse answer even when DnsServiceResolve
    // never completes for the remote Windows publisher. Match within one reply.
    internal sealed class BrowseAnswer(LanAddress? lan = null)
    {
        private readonly Dictionary<string, (string Host, int Port)> services = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> addresses = new(StringComparer.OrdinalIgnoreCase);

        internal void ServiceRecord(string name, string host, int port) =>
            services[name.TrimEnd('.')] = (host.TrimEnd('.'), port);

        internal void AddressRecord(string host, System.Net.IPAddress ip)
        {
            host = host.TrimEnd('.');
            if (lan?.Contains(ip) == true || !addresses.ContainsKey(host))
            {
                addresses[host] = ip.ToString();
            }
        }

        internal Room? Find(string instance)
        {
            if (!services.TryGetValue(instance.TrimEnd('.'), out var service) || service.Port == 0 ||
                !addresses.TryGetValue(service.Host, out var ip))
            {
                return null;
            }

            return new Room(instance.Split('.')[0].Replace(@"\032", " "), ip, service.Port);
        }
    }

    private BrowseAnswer ReadAnswer(nint result)
    {
        var answer = new BrowseAnswer(lan);
        for (var p = result; p != 0;)
        {
            var rr = Marshal.PtrToStructure<Record>(p);
            if (rr.Ttl != 0 && rr.Kind is AddressRecordType or ServiceRecordType && Marshal.PtrToStringUni(rr.Name) is { } owner)
            {
                if (rr.Kind == AddressRecordType && rr.Size >= 4)
                {
                    answer.AddressRecord(owner, new System.Net.IPAddress((uint)rr.Target));
                }
                else if (rr.Kind == ServiceRecordType && rr.Size >= IntPtr.Size + 6 && Marshal.PtrToStringUni(rr.Target) is { } host)
                {
                    // DNS_SRV_DATAW is a target pointer, priority, weight, then port.
                    int offset = Marshal.SizeOf<Record>() + 2 * sizeof(ushort);
                    answer.ServiceRecord(owner, host, unchecked((ushort)Marshal.ReadInt16(p, offset)));
                }
            }

            p = rr.Next;
        }

        return answer;
    }

    private static void OnBrowse(int status, nint context, nint result)
    {
        try
        {
            if (!Active.TryGetValue(context, out var browser))
            {
                return;
            }

            if (status != 0)
            {
                browser.Error(status);
                return;
            }

            var answer = browser.ReadAnswer(result);
            for (var p = result; p != 0;)
            {
                var rr = Marshal.PtrToStructure<Record>(p);
                p = rr.Next;
                if (rr.Kind != PointerRecordType || Marshal.PtrToStringUni(rr.Target) is not { } name)
                {
                    continue;
                }

                if (rr.Ttl == 0)
                {
                    browser.lastResolve.TryRemove(name, out _);
                    browser.Withdraw(name.Split('.')[0].Replace(@"\032", " "));
                    continue;
                }

                if (answer.Find(name) is { } room)
                {
                    browser.Report(room);
                    continue;
                }

                // Suppress duplicate replies briefly. A publisher moving to another Wi-Fi
                // network can announce the same instance again with a different address.
                long now = Environment.TickCount64;
                if (browser.lastResolve.TryGetValue(name, out var last) && now - last < ResolveCooldownMilliseconds)
                {
                    continue;
                }

                browser.lastResolve[name] = now;
                browser.QueryService(name, false);
            }
        }
        finally
        {
            if (result != 0)
            {
                DnsFree(result, 1);
            }
        }
    }

    private static void OnResolve(int status, nint context, nint result)
    {
        try
        {
            if (!Resolving.TryGetValue(context, out var query) || !Active.TryGetValue(query.Browser, out var browser))
            {
                return;
            }

            if (status != 0 || result == 0)
            {
                browser.Error(status);
                return;
            }

            var data = Marshal.PtrToStructure<ServiceInfo>(result);
            var name = Marshal.PtrToStringUni(data.Name)?.Split('.')[0].Replace(@"\032", " ") ?? "Worship Inc";
            var host = data.IPv4 != 0 ? new System.Net.IPAddress((uint)Marshal.ReadInt32(data.IPv4)).ToString()
                : Marshal.PtrToStringUni(data.Host)?.TrimEnd('.');
            if (host != null)
            {
                browser.Report(new(name, host, data.Port));
            }
        }
        finally
        {
            if (result != 0)
            {
                DnsServiceFreeInstance(result);
            }

            Resolving.TryRemove(context, out _);
        }
    }

    private static void OnRegister(int status, nint context, nint result)
    {
        if (result != 0)
        {
            DnsServiceFreeInstance(result);
        }

        if (!Active.TryGetValue(context, out var owner))
        {
            return;
        }

        if (status == 0)
        {
            owner.ConfirmRegistration();
        }
        else
        {
            owner.Error(status);
        }
    }

    public override unsafe void Publish(string name, int port)
    {
        Active[id] = this;
        uint ip = lan == null ? 0 : BitConverter.ToUInt32(lan.Address.GetAddressBytes());
        instance = DnsServiceConstructInstance(name + "." + Service, Environment.MachineName + ".local",
            ip == 0 ? 0 : (nint)(&ip), 0, (ushort)port, 0, 0, 0, 0, 0);
        if (instance == 0)
        {
            Error(-1);
            return;
        }

        var reg = new Registration { Query = CreateQuery(instance, RegisterResult) };
        int status = DnsServiceRegister(ref reg, 0);
        if (status is not (0 or Pending))
        {
            Error(status);
        }
    }

    public override void Dispose()
    {
        if (!Active.TryRemove(id, out _))
        {
            return;
        }

        if (browseCancel[0] != 0)
        {
            DnsServiceBrowseCancel(ref browseCancel[0]);
        }

        if (instance != 0)
        {
            var reg = new Registration { Query = CreateQuery(instance, RegisterResult) };
            DnsServiceDeRegister(ref reg, 0);
            DnsServiceFreeInstance(instance);
        }
    }

    private const string Dns = "dnsapi.dll";

    [DllImport(Dns)] private static extern int DnsServiceBrowse(ref Query query, ref nint cancel);

    [DllImport(Dns)] private static extern int DnsServiceBrowseCancel(ref nint cancel);

    [DllImport(Dns)] private static extern int DnsServiceResolve(ref Query query, ref nint cancel);

    [DllImport(Dns)] private static extern int DnsServiceRegister(ref Registration request, nint cancel);

    [DllImport(Dns)] private static extern int DnsServiceDeRegister(ref Registration request, nint cancel);

    [DllImport(Dns)] private static extern void DnsServiceFreeInstance(nint instance);

    [DllImport(Dns)] private static extern void DnsFree(nint records, int type);

    [DllImport(Dns, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint DnsServiceConstructInstance(string name, string host, nint ip4, nint ip6,
        ushort port, ushort priority, ushort weight, int count, nint keys, nint values);
}
