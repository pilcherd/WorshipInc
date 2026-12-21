using System.Net;
using System.Runtime.InteropServices;

namespace Worship;

// Both macOS and iPadOS provide the DNS-SD C API through libSystem.
// The worker owns the service references and releases them only outside callbacks.
internal sealed unsafe class AppleDiscovery : Discovery
{
    private volatile bool stopped;
    private readonly List<nint> services = [];
    private readonly HashSet<nint> resolved = [];
    private GCHandle handle;
    public override void Browse() => Start(null, 0);
    public override void Publish(string name, int port) => Start(name, port);
    public override void Dispose() => stopped = true;

    private void Start(string? name, int port) => Task.Run(() =>
    {
        handle = GCHandle.Alloc(this);
        try
        {
            nint service;
            int status = name == null
                ? DNSServiceBrowse(out service, 0, 0, Type, "local.", &OnBrowse, GCHandle.ToIntPtr(handle))
                : DNSServiceRegister(out service, 0, 0, name, Type, "local.", 0,
                    (ushort)IPAddress.HostToNetworkOrder((short)port), 0, 0, &OnRegister, GCHandle.ToIntPtr(handle));
            if (status != 0) { Error(status); return; }
            services.Add(service);
            while (!stopped && services.Count > 0)
            {
                var fds = services.Select(s => new Descriptor { Socket = DNSServiceRefSockFD(s), Events = 1 }).ToArray();
                int count;
                fixed (Descriptor* first = fds) count = poll(first, (uint)fds.Length, 200);
                if (count <= 0) continue;
                for (int i = fds.Length - 1; i >= 0; i--)
                {
                    if (fds[i].Returned == 0) continue;
                    var current = services[i];
                    status = DNSServiceProcessResult(current);
                    if (status != 0) Error(status);
                    if (resolved.Remove(current) || status != 0)
                    {
                        services.RemoveAt(i);
                        DNSServiceRefDeallocate(current);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Error(-1); }
        finally
        {
            foreach (var s in services) DNSServiceRefDeallocate(s);
            handle.Free();
        }
    });

    private static AppleDiscovery Owner(nint ctx) => (AppleDiscovery)GCHandle.FromIntPtr(ctx).Target!;
    [UnmanagedCallersOnly]
    private static void OnRegister(nint sd, uint flags, int status, nint name, nint type, nint domain, nint context)
    {
        if (status == 0) Owner(context).ConfirmRegistration();
        else Owner(context).Error(status);
    }

    [UnmanagedCallersOnly]
    private static void OnBrowse(nint sd, uint flags, uint index, int status, nint name, nint type, nint domain, nint context)
    {
        var owner = Owner(context);
        if (status != 0) { owner.Error(status); return; }
        if ((flags & 2) == 0)
        {
            if (Marshal.PtrToStringUTF8(name) is {} removed) owner.Withdraw(removed);
            return;
        }
        if (owner.services.Count >= 64) return;
        status = DNSServiceResolve(out var query, 0, index, name, type, domain, &OnResolve, context);
        if (status == 0) owner.services.Add(query);
        else owner.Error(status);
    }

    [UnmanagedCallersOnly]
    private static void OnResolve(nint sd, uint flags, uint index, int status, nint full, nint host, ushort port,
        ushort size, nint txt, nint context)
    {
        var owner = Owner(context);
        owner.resolved.Add(sd);
        if (status != 0) { owner.Error(status); return; }
        var name = Marshal.PtrToStringUTF8(full)?.Split('.')[0].Replace(@"\032", " ") ?? "Worship Inc";
        if (Marshal.PtrToStringUTF8(host) is {} target)
            owner.Report(new(name, target.TrimEnd('.'), (ushort)IPAddress.NetworkToHostOrder((short)port)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor { public int Socket; public short Events, Returned; }
    private const string Lib = "/usr/lib/libSystem.dylib";
    [DllImport(Lib)] private static extern int poll(Descriptor* list, uint count, int timeout);
    [DllImport(Lib)] private static extern int DNSServiceRefSockFD(nint service);
    [DllImport(Lib)] private static extern int DNSServiceProcessResult(nint service);
    [DllImport(Lib)] private static extern void DNSServiceRefDeallocate(nint service);
    [DllImport(Lib)] private static extern int DNSServiceRegister(out nint sd, uint flags, uint index,
        string name, string type, string domain, nint host, ushort port, ushort size, nint txt,
        delegate* unmanaged<nint,uint,int,nint,nint,nint,nint,void> reply, nint context);
    [DllImport(Lib)] private static extern int DNSServiceBrowse(out nint sd, uint flags, uint index,
        string type, string domain, delegate* unmanaged<nint,uint,uint,int,nint,nint,nint,nint,void> reply, nint context);
    [DllImport(Lib)] private static extern int DNSServiceResolve(out nint sd, uint flags, uint index, nint name,
        nint type, nint domain, delegate* unmanaged<nint,uint,uint,int,nint,nint,ushort,ushort,nint,nint,void> reply, nint context);
}
