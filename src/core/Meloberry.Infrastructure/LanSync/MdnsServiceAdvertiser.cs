using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Meloberry.Application.Kernel;
using Meloberry.Application.LanSync;

namespace Meloberry.Infrastructure.LanSync;

[Flags]
internal enum MdnsQueryMatch
{
    None = 0,
    ServiceInstance = 1,
    ServiceEnumeration = 2
}

public sealed class MdnsServiceAdvertiser(IKernelDiagnostics? diagnostics = null) : IMdnsAdvertiser, IDisposable
{
    public const string ServiceType = "_meloberry._tcp.local";
    public const string ServiceEnumerationName = "_services._dns-sd._udp.local";
    private const string MulticastIp = "224.0.0.251";
    private const int MdnsPort = 5353;

    private readonly Lock _gate = new();
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private IPEndPoint? _multicastEndpoint;
    private byte[]? _goodbyePacket;
    private bool _isAdvertising;

    public bool IsAdvertising
    {
        get
        {
            lock (_gate) return _isAdvertising;
        }
    }

    public void Start(int port, string serverName, string certFingerprintSha256, IReadOnlyList<string> ipv4Addresses)
    {
        Stop();

        var parsedIps = ipv4Addresses
            .Select(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? ip : null)
            .Where(ip => ip is not null)
            .Select(ip => ip!)
            .ToList();

        if (parsedIps.Count == 0 || port <= 0)
            return;

        var safeInstance = SanitizeDnsLabel(string.IsNullOrWhiteSpace(serverName) ? "Meloberry Studio" : serverName);
        var hostLabel = SanitizeHostLabel(safeInstance);
        var fpPrefix = certFingerprintSha256.Length >= 16
            ? certFingerprintSha256[..16].ToLowerInvariant()
            : certFingerprintSha256.ToLowerInvariant();
        var displayServerName = string.IsNullOrWhiteSpace(serverName) ? "Meloberry Studio" : serverName.Trim();

        UdpClient? udp = null;
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.MulticastLoopback = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));

            var multicastAddr = IPAddress.Parse(MulticastIp);
            bool joinedAny = false;
            foreach (var localIp in parsedIps)
            {
                try
                {
                    udp.JoinMulticastGroup(multicastAddr, localIp);
                    joinedAny = true;
                }
                catch (SocketException)
                {
                    // Skip interfaces that reject multicast membership and try others.
                }
            }
            if (!joinedAny)
            {
                udp.JoinMulticastGroup(multicastAddr);
            }

            var responsePacket = BuildAnnouncementPacket(safeInstance, hostLabel, port, displayServerName, fpPrefix, parsedIps, ttl: 120);
            var goodbyePacket = BuildAnnouncementPacket(safeInstance, hostLabel, port, displayServerName, fpPrefix, parsedIps, ttl: 0);
            var enumerationPacket = BuildServiceEnumerationPacket(ttl: 120);
            var cts = new CancellationTokenSource();
            var multicastEndpoint = new IPEndPoint(multicastAddr, MdnsPort);

            lock (_gate)
            {
                _udpClient = udp;
                _cts = cts;
                _multicastEndpoint = multicastEndpoint;
                _goodbyePacket = goodbyePacket;
                _isAdvertising = true;
                _listenTask = Task.Run(
                    () => RunResponderLoopAsync(udp, multicastEndpoint, responsePacket, enumerationPacket, cts.Token),
                    CancellationToken.None);
            }

            try
            {
                _ = udp.Send(responsePacket, responsePacket.Length, multicastEndpoint);
            }
            catch
            {
                // Best-effort initial multicast announcement.
            }
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException or ObjectDisposedException or UnauthorizedAccessException)
        {
            udp?.Dispose();
            diagnostics?.Record(
                KernelDiagnosticSeverity.Info,
                nameof(MdnsServiceAdvertiser),
                $"mDNS advertisement skipped (multicast unavailable): {ex.Message}");
        }
    }

    public void Stop()
    {
        UdpClient? udp;
        CancellationTokenSource? cts;
        Task? task;
        IPEndPoint? multicastEndpoint;
        byte[]? goodbyePacket;

        lock (_gate)
        {
            udp = _udpClient;
            cts = _cts;
            task = _listenTask;
            multicastEndpoint = _multicastEndpoint;
            goodbyePacket = _goodbyePacket;
            _udpClient = null;
            _cts = null;
            _listenTask = null;
            _multicastEndpoint = null;
            _goodbyePacket = null;
            _isAdvertising = false;
        }

        if (udp is not null && multicastEndpoint is not null && goodbyePacket is not null)
        {
            try
            {
                _ = udp.Send(goodbyePacket, goodbyePacket.Length, multicastEndpoint);
            }
            catch
            {
                // Best-effort TTL=0 goodbye announcement before socket teardown.
            }
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        udp?.Dispose();
        if (task is not null)
        {
            try { task.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        }
        cts?.Dispose();
    }

    public void Dispose() => Stop();

    private static async Task RunResponderLoopAsync(
        UdpClient udp,
        IPEndPoint multicastEndpoint,
        byte[] responsePacket,
        byte[] enumerationPacket,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var received = await udp.ReceiveAsync(cancellationToken);
                var match = ClassifyQuery(received.Buffer);
                if (match.HasFlag(MdnsQueryMatch.ServiceEnumeration))
                {
                    await udp.SendAsync(enumerationPacket, multicastEndpoint, cancellationToken);
                }
                if (match.HasFlag(MdnsQueryMatch.ServiceInstance))
                {
                    await udp.SendAsync(responsePacket, multicastEndpoint, cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Normal shutdown or transient multicast close.
        }
    }

    internal static bool IsQueryForMeloberry(byte[] buffer) =>
        ClassifyQuery(buffer) != MdnsQueryMatch.None;

    internal static MdnsQueryMatch ClassifyQuery(byte[] buffer)
    {
        if (buffer.Length < 12)
            return MdnsQueryMatch.None;

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2, 2));
        if ((flags & 0x8000) != 0) // Ignore DNS responses (QR=1).
            return MdnsQueryMatch.None;

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(4, 2));
        int offset = 12;
        var match = MdnsQueryMatch.None;
        for (int i = 0; i < Math.Min(qdCount, (ushort)16); i++)
        {
            var qName = ReadDnsName(buffer, ref offset);
            if (qName is null || offset + 4 > buffer.Length)
                return match;

            offset += 4; // QTYPE + QCLASS
            if (string.Equals(qName, ServiceEnumerationName, StringComparison.OrdinalIgnoreCase))
            {
                match |= MdnsQueryMatch.ServiceEnumeration;
            }
            else if (string.Equals(qName, ServiceType, StringComparison.OrdinalIgnoreCase) ||
                     qName.EndsWith("." + ServiceType, StringComparison.OrdinalIgnoreCase))
            {
                match |= MdnsQueryMatch.ServiceInstance;
            }
        }

        return match;
    }

    private static string? ReadDnsName(byte[] buffer, ref int offset)
    {
        var labels = new List<string>();
        int current = offset;
        bool jumped = false;
        int jumps = 0;
        int guard = 0;

        while (current < buffer.Length && guard++ < 128)
        {
            byte len = buffer[current++];
            if (len == 0)
            {
                if (!jumped)
                    offset = current;
                return string.Join('.', labels);
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (current >= buffer.Length)
                    return null;
                int ptr = ((len & 0x3F) << 8) | buffer[current++];
                if (ptr >= buffer.Length || ++jumps > 16)
                    return null;
                if (!jumped)
                {
                    offset = current;
                    jumped = true;
                }
                current = ptr;
                continue;
            }

            if ((len & 0xC0) != 0)
                return null;

            if (current + len > buffer.Length)
                return null;

            labels.Add(Encoding.UTF8.GetString(buffer, current, len));
            current += len;
        }

        return null;
    }

    internal static byte[] BuildServiceEnumerationPacket(uint ttl = 120)
    {
        using var ms = new MemoryStream(128);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], 0x8400);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..8], 1);
        ms.Write(header);

        WriteRecord(ms, ServiceEnumerationName, type: 12, cacheFlush: false, ttl: ttl, rdata =>
            WriteDnsName(rdata, ServiceType));

        return ms.ToArray();
    }

    internal static byte[] BuildAnnouncementPacket(
        string instanceLabel,
        string hostLabel,
        int port,
        string serverName,
        string fpPrefix,
        IReadOnlyList<IPAddress> ipv4Addresses,
        uint ttl = 120)
    {
        var instanceFqdn = $"{instanceLabel}.{ServiceType}";
        var hostFqdn = $"{hostLabel}.local";

        using var ms = new MemoryStream(512);
        // Header: ID=0, Flags=0x8400 (QR=1, AA=1), QDCOUNT=0, ANCOUNT=..., NSCOUNT=0, ARCOUNT=0
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header[2..4], 0x8400);
        int answerCount = 3 + ipv4Addresses.Count;
        BinaryPrimitives.WriteUInt16BigEndian(header[6..8], (ushort)answerCount);
        ms.Write(header);

        // PTR record: _meloberry._tcp.local -> <instance>._meloberry._tcp.local
        WriteRecord(ms, ServiceType, type: 12, cacheFlush: false, ttl: ttl, rdata =>
            WriteDnsName(rdata, instanceFqdn));

        // SRV record: <instance>._meloberry._tcp.local -> <host>.local:port
        WriteRecord(ms, instanceFqdn, type: 33, cacheFlush: true, ttl: ttl, rdata =>
        {
            Span<byte> srvHead = stackalloc byte[6];
            BinaryPrimitives.WriteUInt16BigEndian(srvHead[4..6], (ushort)port);
            rdata.Write(srvHead);
            WriteDnsName(rdata, hostFqdn);
        });

        // TXT record: v=1, fp=<first16hex>, name=<serverName>
        WriteRecord(ms, instanceFqdn, type: 16, cacheFlush: true, ttl: ttl, rdata =>
        {
            WriteTxtEntry(rdata, "v=1");
            WriteTxtEntry(rdata, $"fp={fpPrefix}");
            WriteTxtEntry(rdata, $"name={serverName}");
        });

        // A records for each LAN IPv4 address
        foreach (var ip in ipv4Addresses)
        {
            var bytes = ip.GetAddressBytes();
            WriteRecord(ms, hostFqdn, type: 1, cacheFlush: true, ttl: ttl, rdata =>
                rdata.Write(bytes, 0, 4));
        }

        return ms.ToArray();
    }

    private static void WriteRecord(
        MemoryStream target,
        string name,
        ushort type,
        bool cacheFlush,
        uint ttl,
        Action<MemoryStream> writeRdata)
    {
        WriteDnsName(target, name);
        using var rdata = new MemoryStream(128);
        writeRdata(rdata);
        var rdataBytes = rdata.ToArray();

        Span<byte> meta = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(meta[0..2], type);
        BinaryPrimitives.WriteUInt16BigEndian(meta[2..4], (ushort)(cacheFlush ? 0x8001 : 0x0001));
        BinaryPrimitives.WriteUInt32BigEndian(meta[4..8], ttl);
        BinaryPrimitives.WriteUInt16BigEndian(meta[8..10], (ushort)rdataBytes.Length);
        target.Write(meta);
        target.Write(rdataBytes);
    }

    private static void WriteDnsName(MemoryStream target, string name)
    {
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length > 63)
                bytes = bytes[..63];
            target.WriteByte((byte)bytes.Length);
            target.Write(bytes);
        }
        target.WriteByte(0);
    }

    private static void WriteTxtEntry(MemoryStream target, string entry)
    {
        var bytes = Encoding.UTF8.GetBytes(entry);
        if (bytes.Length > 255)
            bytes = bytes[..255];
        target.WriteByte((byte)bytes.Length);
        target.Write(bytes);
    }

    private static string SanitizeDnsLabel(string value)
    {
        var trimmed = value.Trim();
        var sb = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if (ch != '.' && !char.IsControl(ch))
                sb.Append(ch);
        }
        var label = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(label) ? "Meloberry Studio" : label;
    }

    private static string SanitizeHostLabel(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.ToLowerInvariant())
        {
            if (ch is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
                sb.Append(ch);
            else if (ch is '-' or ' ' or '_')
                sb.Append('-');
        }
        var clean = sb.ToString().Trim('-');
        if (string.IsNullOrWhiteSpace(clean))
            return "meloberry-studio";
        return clean.Length > 48 ? clean[..48].TrimEnd('-') : clean;
    }
}
