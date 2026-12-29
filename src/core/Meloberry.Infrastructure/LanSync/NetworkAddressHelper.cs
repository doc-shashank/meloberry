using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Meloberry.Infrastructure.LanSync;

internal sealed record LanInterfaceCandidate(
    IPAddress Address,
    string InterfaceName,
    string InterfaceDescription,
    NetworkInterfaceType InterfaceType,
    bool HasDefaultGateway);

internal static class NetworkAddressHelper
{
    private static readonly string[] VirtualOrVpnMarkers =
    [
        "wsl",
        "vethernet",
        "hyper-v",
        "docker",
        "vmware",
        "virtualbox",
        "vbox",
        "tailscale",
        "zerotier",
        "wireguard",
        "openvpn",
        "wintun",
        "vpn",
        "tap-",
        "bluetooth",
        "npcap",
        "loopback",
        "virtual"
    ];

    public static IReadOnlyList<IPAddress> GetLocalLanIpv4Addresses()
    {
        var candidates = new List<LanInterfaceCandidate>();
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

                bool hasDefaultGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    candidates.Add(new LanInterfaceCandidate(
                        uni.Address,
                        ni.Name ?? string.Empty,
                        ni.Description ?? string.Empty,
                        ni.NetworkInterfaceType,
                        hasDefaultGateway));
                }
            }
        }
        catch
        {
            // Ignore interface enumeration errors on restricted environments.
        }

        return RankCandidates(candidates);
    }

    internal static IReadOnlyList<IPAddress> RankCandidates(IEnumerable<LanInterfaceCandidate> candidates)
    {
        var ranked = candidates
            .Where(IsUsableLanCandidate)
            .OrderBy(c => IsVirtualOrVpnAdapter(c.InterfaceName, c.InterfaceDescription) ? 1 : 0)
            .ThenBy(c => c.HasDefaultGateway ? 0 : 1)
            .ThenBy(c => GetPrivateRangeTier(c.Address))
            .ThenBy(c => c.InterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet ? 0 : 1)
            .ThenBy(c => c.Address.ToString(), StringComparer.Ordinal);

        var result = new List<IPAddress>();
        var seen = new HashSet<IPAddress>();
        foreach (var candidate in ranked)
        {
            if (seen.Add(candidate.Address))
                result.Add(candidate.Address);
        }
        return result;
    }

    public static IReadOnlyList<string> GetLocalLanIpv4Strings() =>
        GetLocalLanIpv4Addresses().Select(ip => ip.ToString()).ToList();

    private static bool IsUsableLanCandidate(LanInterfaceCandidate c)
    {
        if (c.Address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        if (c.InterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            return false;
        if (IPAddress.IsLoopback(c.Address) || IPAddress.Any.Equals(c.Address))
            return false;
        var bytes = c.Address.GetAddressBytes();
        // Skip link-local 169.254.x.x addresses
        if (bytes[0] == 169 && bytes[1] == 254)
            return false;
        return true;
    }

    private static bool IsVirtualOrVpnAdapter(string name, string description)
    {
        foreach (var marker in VirtualOrVpnMarkers)
        {
            if (name.Contains(marker, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return ContainsWord(name, "tun") || ContainsWord(description, "tun");
    }

    private static bool ContainsWord(string text, string word)
    {
        int start = 0;
        while (start < text.Length)
        {
            int idx = text.IndexOf(word, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;
            bool leftOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
            int end = idx + word.Length;
            bool rightOk = end == text.Length || !char.IsLetterOrDigit(text[end]);
            if (leftOk && rightOk)
                return true;
            start = idx + 1;
        }
        return false;
    }

    private static int GetPrivateRangeTier(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b[0] == 192 && b[1] == 168)
            return 0;
        if (b[0] == 10)
            return 1;
        if (b[0] == 172 && b[1] is >= 16 and <= 31)
            return 2;
        return 3;
    }
}
