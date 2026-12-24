using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Worship;

public sealed record LanAddress(string Adapter, IPAddress Address, int Prefix, int InterfaceIndex = 0)
{
    private static uint Bits(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());

    private uint Mask => uint.MaxValue << (32 - Prefix);

    public bool Contains(IPAddress other) => other.AddressFamily == AddressFamily.InterNetwork &&
        (Bits(Address) & Mask) == (Bits(other) & Mask);

    public static LanAddress[] Current()
    {
        List<(LanAddress Lan, bool Preferred)> result = [];
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is not
                    (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or
                     NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT))
                {
                    continue;
                }

                var ip = nic.GetIPProperties();
                foreach (var item in ip.UnicastAddresses)
                {
                    if (item.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(item.Address)
                        || item.PrefixLength is < 8 or > 30 || item.Address.ToString().StartsWith("169.254."))
                    {
                        continue;
                    }

                    var preferred = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                        OperatingSystem.IsIOS() || ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                    var index = OperatingSystem.IsWindows() ? ip.GetIPv4Properties()?.Index ?? 0 : 0;
                    result.Add((new(nic.Name, item.Address, item.PrefixLength, index), preferred));
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { }
        // A machine may also have host-only adapters for virtual machines.
        // Keep isolated Ethernet networks available when there is no default gateway.
        bool hasPreferred = result.Any(r => r.Preferred);
        return result.Where(r => !hasPreferred || r.Preferred).Select(r => r.Lan).DistinctBy(l => l.Address).ToArray();
    }
}
