using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.LanSync;

public sealed class PairedCompanionDevice
{
    private PairedCompanionDevice(
        string deviceId,
        string deviceName,
        string platform,
        string tokenHashSha256,
        DateTimeOffset pairedAtUtc,
        DateTimeOffset? lastSeenAtUtc,
        bool isRevoked)
    {
        DeviceId = deviceId;
        DeviceName = deviceName;
        Platform = platform;
        TokenHashSha256 = tokenHashSha256;
        PairedAtUtc = pairedAtUtc;
        LastSeenAtUtc = lastSeenAtUtc;
        IsRevoked = isRevoked;
    }

    public string DeviceId { get; private set; }
    public string DeviceName { get; private set; }
    public string Platform { get; private set; }
    public string TokenHashSha256 { get; private set; }
    public DateTimeOffset PairedAtUtc { get; private set; }
    public DateTimeOffset? LastSeenAtUtc { get; private set; }
    public bool IsRevoked { get; private set; }

    public static Result<PairedCompanionDevice> Create(
        string deviceId,
        string deviceName,
        string platform,
        string tokenHashSha256,
        DateTimeOffset pairedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return LanSyncErrors.InvalidInput("Device ID is required.");
        if (string.IsNullOrWhiteSpace(deviceName))
            return LanSyncErrors.InvalidInput("Device name is required.");
        if (string.IsNullOrWhiteSpace(platform))
            return LanSyncErrors.InvalidInput("Device platform is required.");
        if (string.IsNullOrWhiteSpace(tokenHashSha256) || tokenHashSha256.Trim().Length != 64)
            return LanSyncErrors.InvalidInput("Token SHA-256 hash must be a 64-character hex string.");

        return new PairedCompanionDevice(
            deviceId.Trim(),
            deviceName.Trim(),
            platform.Trim().ToLowerInvariant(),
            tokenHashSha256.Trim().ToLowerInvariant(),
            pairedAtUtc.ToUniversalTime(),
            lastSeenAtUtc: pairedAtUtc.ToUniversalTime(),
            isRevoked: false);
    }

    public static PairedCompanionDevice Restore(
        string deviceId,
        string deviceName,
        string platform,
        string tokenHashSha256,
        DateTimeOffset pairedAtUtc,
        DateTimeOffset? lastSeenAtUtc,
        bool isRevoked) =>
        new(
            deviceId,
            deviceName,
            platform,
            tokenHashSha256,
            pairedAtUtc.ToUniversalTime(),
            lastSeenAtUtc?.ToUniversalTime(),
            isRevoked);

    public void MarkSeen(DateTimeOffset seenAtUtc) =>
        LastSeenAtUtc = seenAtUtc.ToUniversalTime();

    public void Revoke() =>
        IsRevoked = true;
}

public sealed class LanSyncConfiguration
{
    public const int DefaultPort = 47821;

    private LanSyncConfiguration(
        bool enabled,
        int port,
        string serverName,
        string certFingerprintSha256)
    {
        Enabled = enabled;
        Port = port;
        ServerName = serverName;
        CertFingerprintSha256 = certFingerprintSha256;
    }

    public bool Enabled { get; private set; }
    public int Port { get; private set; }
    public string ServerName { get; private set; }
    public string CertFingerprintSha256 { get; private set; }

    public static Result<LanSyncConfiguration> Create(
        bool enabled = false,
        int port = DefaultPort,
        string serverName = "Meloberry Studio",
        string certFingerprintSha256 = "")
    {
        if (port < 0 || port > 65535)
            return LanSyncErrors.InvalidInput($"Port must be between 0 and 65535 (received {port}).");

        var resolvedName = string.IsNullOrWhiteSpace(serverName) ? "Meloberry Studio" : serverName.Trim();
        var resolvedFp = string.IsNullOrWhiteSpace(certFingerprintSha256)
            ? string.Empty
            : certFingerprintSha256.Trim().ToLowerInvariant();

        return new LanSyncConfiguration(enabled, port, resolvedName, resolvedFp);
    }

    public static LanSyncConfiguration Restore(
        bool enabled,
        int port,
        string serverName,
        string certFingerprintSha256) =>
        new(
            enabled,
            port is >= 0 and <= 65535 ? port : DefaultPort,
            string.IsNullOrWhiteSpace(serverName) ? "Meloberry Studio" : serverName.Trim(),
            string.IsNullOrWhiteSpace(certFingerprintSha256) ? string.Empty : certFingerprintSha256.Trim().ToLowerInvariant());

    public void SetEnabled(bool enabled) => Enabled = enabled;

    public Result SetPort(int port)
    {
        if (port < 0 || port > 65535)
            return LanSyncErrors.InvalidInput($"Port must be between 0 and 65535 (received {port}).");

        Port = port;
        return Result.Success();
    }

    public void UpdateServerInfo(string serverName, string certFingerprintSha256)
    {
        if (!string.IsNullOrWhiteSpace(serverName))
            ServerName = serverName.Trim();
        CertFingerprintSha256 = string.IsNullOrWhiteSpace(certFingerprintSha256)
            ? string.Empty
            : certFingerprintSha256.Trim().ToLowerInvariant();
    }
}

public sealed class PairingTicket
{
    public const int MaxFailedAttempts = 5;
    public const int MaxQrServerNameLength = 32;
    public const int MaxQrEscapedNameBytes = 96;
    public static readonly TimeSpan DefaultExpiry = TimeSpan.FromSeconds(120);

    private PairingTicket(
        string ticketId,
        string pin,
        string host,
        int port,
        string certFingerprintSha256,
        string serverName,
        string qrUri,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        int failedAttempts,
        bool isConsumed)
    {
        TicketId = ticketId;
        Pin = pin;
        Host = host;
        Port = port;
        CertFingerprintSha256 = certFingerprintSha256;
        ServerName = serverName;
        QrUri = qrUri;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        FailedAttempts = failedAttempts;
        IsConsumed = isConsumed;
    }

    public string TicketId { get; private set; }
    public string Pin { get; private set; }
    public string Host { get; private set; }
    public int Port { get; private set; }
    public string CertFingerprintSha256 { get; private set; }
    public string ServerName { get; private set; }
    public string QrUri { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset ExpiresAtUtc { get; private set; }
    public int FailedAttempts { get; private set; }
    public bool IsConsumed { get; private set; }

    public bool IsRateLimited => FailedAttempts >= MaxFailedAttempts;

    public static Result<PairingTicket> Create(
        string ticketId,
        string pin,
        string host,
        int port,
        string certFingerprintSha256,
        string serverName,
        DateTimeOffset createdAtUtc,
        TimeSpan? ttl = null)
    {
        if (string.IsNullOrWhiteSpace(ticketId))
            return LanSyncErrors.InvalidInput("Ticket ID is required.");
        if (string.IsNullOrWhiteSpace(pin) || pin.Length != 6 || !pin.All(char.IsDigit))
            return LanSyncErrors.InvalidInput("Pairing PIN must be exactly 6 digits.");
        if (string.IsNullOrWhiteSpace(host))
            return LanSyncErrors.InvalidInput("Pairing host is required.");
        if (port <= 0 || port > 65535)
            return LanSyncErrors.InvalidInput($"Pairing port must be between 1 and 65535 (received {port}).");
        if (string.IsNullOrWhiteSpace(certFingerprintSha256) || certFingerprintSha256.Trim().Length != 64)
            return LanSyncErrors.InvalidInput("Certificate SHA-256 fingerprint must be a 64-character hex string.");

        var normalizedHost = host.Trim();
        var normalizedFp = certFingerprintSha256.Trim().ToLowerInvariant();
        var normalizedName = string.IsNullOrWhiteSpace(serverName) ? "Meloberry Studio" : serverName.Trim();
        var created = createdAtUtc.ToUniversalTime();
        var expires = created.Add(ttl is { } customTtl && customTtl > TimeSpan.Zero ? customTtl : DefaultExpiry);
        var qrUri = BuildQrUri(normalizedHost, port, pin, normalizedFp, normalizedName);

        return new PairingTicket(
            ticketId.Trim(),
            pin,
            normalizedHost,
            port,
            normalizedFp,
            normalizedName,
            qrUri,
            created,
            expires,
            failedAttempts: 0,
            isConsumed: false);
    }

    public static PairingTicket Restore(
        string ticketId,
        string pin,
        string host,
        int port,
        string certFingerprintSha256,
        string serverName,
        string qrUri,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        int failedAttempts,
        bool isConsumed) =>
        new(
            ticketId,
            pin,
            host,
            port,
            certFingerprintSha256,
            serverName,
            qrUri,
            createdAtUtc.ToUniversalTime(),
            expiresAtUtc.ToUniversalTime(),
            failedAttempts,
            isConsumed);

    public bool IsExpired(DateTimeOffset nowUtc) => nowUtc.ToUniversalTime() >= ExpiresAtUtc;

    public void RecordFailedAttempt() => FailedAttempts++;

    public void Consume() => IsConsumed = true;

    public static string BuildQrUri(
        string host,
        int port,
        string pin,
        string certFingerprintSha256,
        string serverName)
    {
        var cappedName = CapServerNameForQr(serverName);
        return $"meloberry://pair?v=1&host={Uri.EscapeDataString(host)}&port={port}&pin={pin}&fp={certFingerprintSha256}&name={Uri.EscapeDataString(cappedName)}";
    }

    private static string CapServerNameForQr(string serverName)
    {
        var trimmed = string.IsNullOrWhiteSpace(serverName) ? "Meloberry Studio" : serverName.Trim();
        var sb = new System.Text.StringBuilder(Math.Min(trimmed.Length, MaxQrServerNameLength));
        int runeCount = 0;
        int escapedBytes = 0;

        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (runeCount >= MaxQrServerNameLength)
                break;

            var piece = rune.ToString();
            int pieceEscapedLen = Uri.EscapeDataString(piece).Length;
            if (escapedBytes + pieceEscapedLen > MaxQrEscapedNameBytes)
                break;

            sb.Append(piece);
            runeCount++;
            escapedBytes += pieceEscapedLen;
        }

        return sb.Length > 0 ? sb.ToString() : "Meloberry Studio";
    }
}

public static class LanSyncErrors
{
    public static Error NotRunning() =>
        new("LanSync.NotRunning", "LAN Sync server is not currently running.", ErrorType.Failure);

    public static Error InvalidPin() =>
        new("LanSync.InvalidPin", "The pairing PIN is invalid.", ErrorType.Unauthorized);

    public static Error PinExpired() =>
        new("LanSync.PinExpired", "The pairing ticket has expired or was already used. Generate a new QR code in Studio Settings.", ErrorType.Unauthorized);

    public static Error RateLimited() =>
        new("LanSync.RateLimited", "Too many failed pairing attempts. Generate a new pairing ticket to try again.", ErrorType.Unauthorized);

    public static Error Unauthorized() =>
        new("LanSync.Unauthorized", "A valid companion bearer token is required.", ErrorType.Unauthorized);

    public static Error DeviceNotFound(string deviceId) =>
        new("LanSync.DeviceNotFound", $"Paired companion device '{deviceId}' was not found.", ErrorType.NotFound);

    public static Error InvalidInput(string message) =>
        new("LanSync.InvalidInput", message, ErrorType.Validation);

    public static Error StartFailed(string message) =>
        new("LanSync.StartFailed", $"Failed to start LAN Sync server: {message}", ErrorType.Failure);

    public static Error PayloadTooLarge() =>
        new("LanSync.PayloadTooLarge", "Request payload exceeds the maximum allowed size.", ErrorType.Validation);
}
