using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;

namespace Meloberry.Application.LanSync;

public sealed record SetLanSyncEnabledCommand(bool Enabled);

public sealed record StartPairingTicketCommand(
    string? Host = null,
    int? Port = null,
    string? ServerName = null);

public sealed record ExchangePairingPinCommand(
    string Pin,
    string DeviceName,
    string Platform = "android");

public sealed record RevokePairedDeviceCommand(string DeviceId);

public sealed class InMemoryLanSyncPairingTicketStore : ILanSyncPairingTicketStore
{
    private readonly Lock _gate = new();
    private PairingTicket? _activeTicket;

    public void SetActiveTicket(PairingTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        lock (_gate)
        {
            _activeTicket = ticket;
        }
    }

    public PairingTicket? GetActiveTicket()
    {
        lock (_gate)
        {
            return _activeTicket;
        }
    }

    public Result<PairingTicket> TryConsumePin(string pin, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            if (_activeTicket is null)
                return LanSyncErrors.PinExpired();

            if (_activeTicket.IsRateLimited)
                return LanSyncErrors.RateLimited();

            if (_activeTicket.IsConsumed || _activeTicket.IsExpired(nowUtc))
                return LanSyncErrors.PinExpired();

            var candidate = (pin ?? string.Empty).Trim();
            var expectedBytes = Encoding.UTF8.GetBytes(_activeTicket.Pin);
            var candidateBytes = Encoding.UTF8.GetBytes(candidate);
            bool matches = expectedBytes.Length == candidateBytes.Length &&
                           CryptographicOperations.FixedTimeEquals(expectedBytes, candidateBytes);

            if (!matches)
            {
                _activeTicket.RecordFailedAttempt();
                return LanSyncErrors.InvalidPin();
            }

            _activeTicket.Consume();
            return _activeTicket;
        }
    }
}

public sealed class GetLanSyncStatusHandler(
    ILanSyncDeviceStore deviceStore,
    ILanSyncCertificateProvider certificateProvider,
    ILanSyncHostService hostService)
{
    public async Task<Result<LanSyncHostStatus>> HandleAsync(CancellationToken cancellationToken = default)
    {
        var config = await deviceStore.GetConfigurationAsync(cancellationToken);
        var fp = await certificateProvider.GetFingerprintSha256Async(cancellationToken);
        var live = hostService.CurrentStatus;

        return new LanSyncHostStatus(
            IsRunning: live.IsRunning,
            Enabled: config.Enabled,
            Port: live.IsRunning ? live.Port : config.Port,
            BindAddress: live.BindAddress,
            LanAddresses: live.LanAddresses,
            ServerName: string.IsNullOrWhiteSpace(live.ServerName) ? config.ServerName : live.ServerName,
            CertFingerprintSha256: fp,
            LastError: live.LastError);
    }
}

public sealed class SetLanSyncEnabledHandler(ILanSyncDeviceStore deviceStore)
{
    public async Task<Result<LanSyncConfiguration>> HandleAsync(
        SetLanSyncEnabledCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var config = await deviceStore.GetConfigurationAsync(cancellationToken);
        config.SetEnabled(command.Enabled);
        await deviceStore.SaveConfigurationAsync(config, cancellationToken);
        return config;
    }
}

public sealed class StartPairingTicketHandler(
    ILanSyncDeviceStore deviceStore,
    ILanSyncCertificateProvider certificateProvider,
    ILanSyncPairingTicketStore ticketStore,
    ILanSyncHostService hostService,
    TimeProvider timeProvider)
{
    public async Task<Result<PairingTicket>> HandleAsync(
        StartPairingTicketCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var live = hostService.CurrentStatus;
        if (!live.IsRunning)
            return LanSyncErrors.NotRunning();

        var config = await deviceStore.GetConfigurationAsync(cancellationToken);
        var fp = await certificateProvider.GetFingerprintSha256Async(cancellationToken);

        var host = !string.IsNullOrWhiteSpace(command.Host)
            ? command.Host.Trim()
            : live.LanAddresses.FirstOrDefault() ?? "127.0.0.1";

        int port = command.Port is { } explicitPort && explicitPort > 0
            ? explicitPort
            : live.Port > 0
                ? live.Port
                : config.Port > 0
                    ? config.Port
                    : LanSyncConfiguration.DefaultPort;

        var serverName = !string.IsNullOrWhiteSpace(command.ServerName)
            ? command.ServerName.Trim()
            : string.IsNullOrWhiteSpace(live.ServerName)
                ? config.ServerName
                : live.ServerName;

        var pin = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        var ticketId = "pair_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

        var created = PairingTicket.Create(
            ticketId,
            pin,
            host,
            port,
            fp,
            serverName,
            timeProvider.GetUtcNow(),
            PairingTicket.DefaultExpiry);
        if (!created.IsSuccess)
            return created.Error!;

        ticketStore.SetActiveTicket(created.Value);
        return created.Value;
    }
}

public sealed class ExchangePairingPinHandler(
    ILanSyncDeviceStore deviceStore,
    ILanSyncCertificateProvider certificateProvider,
    ILanSyncPairingTicketStore ticketStore,
    TimeProvider timeProvider)
{
    public async Task<Result<PairingExchangeResult>> HandleAsync(
        ExchangePairingPinCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var consumeRes = ticketStore.TryConsumePin(command.Pin, timeProvider.GetUtcNow());
        if (!consumeRes.IsSuccess)
            return consumeRes.Error!;

        var deviceName = string.IsNullOrWhiteSpace(command.DeviceName)
            ? "Android Companion"
            : command.DeviceName.Trim();
        var platform = string.IsNullOrWhiteSpace(command.Platform)
            ? "android"
            : command.Platform.Trim().ToLowerInvariant();

        var bearerToken = "mby_lan_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var device = await deviceStore.RegisterDeviceAsync(deviceName, platform, bearerToken, cancellationToken);
        var config = await deviceStore.GetConfigurationAsync(cancellationToken);
        var fp = await certificateProvider.GetFingerprintSha256Async(cancellationToken);

        return new PairingExchangeResult(device, bearerToken, config.ServerName, fp);
    }
}

public sealed class ListPairedDevicesHandler(ILanSyncDeviceStore deviceStore)
{
    public async Task<Result<IReadOnlyList<PairedCompanionDevice>>> HandleAsync(
        bool includeRevoked = false,
        CancellationToken cancellationToken = default) =>
        Result<IReadOnlyList<PairedCompanionDevice>>.Success(
            await deviceStore.ListDevicesAsync(includeRevoked, cancellationToken));
}

public sealed class RevokePairedDeviceHandler(ILanSyncDeviceStore deviceStore)
{
    public async Task<Result<bool>> HandleAsync(
        RevokePairedDeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.DeviceId))
            return LanSyncErrors.InvalidInput("Device ID is required.");

        var revoked = await deviceStore.RevokeDeviceAsync(command.DeviceId.Trim(), cancellationToken);
        return revoked ? true : LanSyncErrors.DeviceNotFound(command.DeviceId.Trim());
    }
}
