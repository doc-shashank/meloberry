using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Meloberry.Infrastructure.LanSync;

internal static class NetworkAddressHelper
{
    public static IReadOnlyList<IPAddress> GetLocalLanIpv4Addresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties props;
                try
                {
                    props = ni.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    if (IPAddress.IsLoopback(uni.Address))
                        continue;
                    var bytes = uni.Address.GetAddressBytes();
                    // Skip link-local 169.254.x.x addresses
                    if (bytes[0] == 169 && bytes[1] == 254)
                        continue;

                    if (!result.Contains(uni.Address))
                        result.Add(uni.Address);
                }
            }
        }
        catch
        {
            // Ignore interface enumeration errors on restricted environments.
        }

        // Prefer RFC1918 private LAN addresses first for QR pairing usability.
        return result
            .OrderByDescending(IsPrivateLanAddress)
            .ThenBy(ip => ip.ToString(), StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlyList<string> GetLocalLanIpv4Strings() =>
        GetLocalLanIpv4Addresses().Select(ip => ip.ToString()).ToList();

    private static bool IsPrivateLanAddress(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] is >= 16 and <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }
}
