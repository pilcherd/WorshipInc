using System.Net;
using System.Net.NetworkInformation;

namespace Worship;

internal sealed class NearbyPublishers
{
    internal static readonly string ThisDevice = new(Environment.MachineName
        .Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(25).ToArray());

    private readonly Dictionary<string, (Room Room, int Seen)> devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<IPAddress> own = [];
    private LanAddress[] networks = [];
    private int sweep;

    public IEnumerable<Room> Rooms => devices.Values.Select(d => d.Room).OrderBy(r => r.Device, StringComparer.OrdinalIgnoreCase);

    // Native browsers normally send a goodbye. Age out publishers that disappear
    // without sending one, allowing a missed refresh during Wi-Fi reconnection.
    public void BeginSweep(LanAddress[] adapters)
    {
        networks = adapters;
        own.Clear();
        foreach (var lan in adapters)
        {
            own.Add(lan.Address);
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var local in nic.GetIPProperties().UnicastAddresses)
                {
                    own.Add(local.Address);
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { }
        sweep++;
        foreach (var pair in devices.ToArray())
        {
            if (pair.Value.Seen < sweep - 2 || IsSelf(pair.Value.Room))
            {
                devices.Remove(pair.Key);
            }
        }
    }

    private bool IsSelf(Room room)
    {
        if (room.Device.Equals(ThisDevice, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(room.Host, out var address))
        {
            return IPAddress.IsLoopback(address) || own.Contains(address) ||
                (address.IsIPv4MappedToIPv6 && own.Contains(address.MapToIPv4()));
        }

        var host = room.Host.TrimEnd('.');
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals(Environment.MachineName + ".local", StringComparison.OrdinalIgnoreCase);
    }

    public bool Found(Room room)
    {
        if (room.Fingerprint == null || room.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(room.Device) ||
            string.IsNullOrWhiteSpace(room.Host) || IsSelf(room))
        {
            return false;
        }

        bool OnLan(Room r) => IPAddress.TryParse(r.Host, out var ip) && networks.Any(n => n.Contains(ip));
        if (devices.TryGetValue(room.Device, out var previous))
        {
            if (previous.Seen == sweep && OnLan(previous.Room) && !OnLan(room))
            {
                return false;
            }
        }
        else if (devices.Count >= 64)
        {
            return false;
        }

        devices[room.Device] = (room, sweep);
        return previous.Room != room;
    }

    public bool Removed(string name)
    {
        var key = new Room(name, "", 0).Device;
        return devices.TryGetValue(key, out var current) &&
            current.Room.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && devices.Remove(key);
    }
}
