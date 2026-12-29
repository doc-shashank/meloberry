using System.Text.Json;
using Meloberry.Application.LanSync;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.LanSync;

namespace Meloberry.Gui.Bridge.Controllers;

public sealed class LanSyncRpcController(
    GetLanSyncStatusHandler statusHandler,
    SetLanSyncEnabledHandler setEnabledHandler,
    StartPairingTicketHandler startPairingHandler,
    ListPairedDevicesHandler listDevicesHandler,
    RevokePairedDeviceHandler revokeDeviceHandler,
    ILanSyncHostService hostService,
    TimeProvider? timeProvider = null) : IRpcController
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public static readonly IReadOnlyList<string> SupportedMethods =
    [
        "lansync.status",
        "lansync.toggle",
        "lansync.pair.start",
        "lansync.devices.list",
        "lansync.devices.revoke"
    ];

    public Task<Result<object?>> InvokeAsync(string method, JsonElement? parameters, CancellationToken cancellationToken) =>
        method.ToLowerInvariant() switch
        {
            "lansync.status" => HandleStatusAsync(cancellationToken),
            "lansync.toggle" => HandleToggleAsync(parameters, cancellationToken),
            "lansync.pair.start" => HandlePairStartAsync(parameters, cancellationToken),
            "lansync.devices.list" => HandleDevicesListAsync(parameters, cancellationToken),
            "lansync.devices.revoke" => HandleDeviceRevokeAsync(parameters, cancellationToken),
            _ => Task.FromResult(Result<object?>.Failure(
                new Error("Rpc.MethodNotFound", $"Unsupported LAN Sync method '{method}'.", ErrorType.NotFound)))
        };

    private async Task<Result<object?>> HandleStatusAsync(CancellationToken cancellationToken)
    {
        var res = await statusHandler.HandleAsync(cancellationToken);
        if (!res.IsSuccess)
            return res.Error!;

        var s = res.Value;
        return Result<object?>.Success(new
        {
            isRunning = s.IsRunning,
            enabled = s.Enabled,
            port = s.Port,
            defaultPort = LanSyncConfiguration.DefaultPort,
            bindAddress = s.BindAddress,
            lanAddresses = s.LanAddresses,
            serverName = s.ServerName,
            certFingerprintSha256 = s.CertFingerprintSha256,
            lastError = s.LastError
        });
    }

    private async Task<Result<object?>> HandleToggleAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        var enabledNullable = RpcParams.GetNullableBool(parameters, "enabled");
        if (enabledNullable is null)
            return RpcParams.MissingParam("enabled");

        bool enabled = enabledNullable.Value;
        var setRes = await setEnabledHandler.HandleAsync(new SetLanSyncEnabledCommand(enabled), cancellationToken);
        if (!setRes.IsSuccess)
            return setRes.Error!;

        if (enabled)
        {
            if (!hostService.CurrentStatus.IsRunning)
            {
                var startRes = await hostService.StartAsync(
                    new LanSyncStartOptions(Port: setRes.Value.Port, EnableMdns: true, ServerName: setRes.Value.ServerName),
                    cancellationToken);
                if (!startRes.IsSuccess)
                    return startRes.Error!;
            }
        }
        else if (hostService.CurrentStatus.IsRunning)
        {
            await hostService.StopAsync(cancellationToken);
        }

        return await HandleStatusAsync(cancellationToken);
    }

    private async Task<Result<object?>> HandlePairStartAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        var host = RpcParams.GetString(parameters, "host");
        var port = RpcParams.GetNullableInt(parameters, "port");

        var ticketRes = await startPairingHandler.HandleAsync(new StartPairingTicketCommand(host, port), cancellationToken);
        if (!ticketRes.IsSuccess)
            return ticketRes.Error!;

        var t = ticketRes.Value;
        int expiresInSeconds = Math.Max(0, (int)Math.Ceiling((t.ExpiresAtUtc - _clock.GetUtcNow()).TotalSeconds));
        return Result<object?>.Success(new
        {
            ticketId = t.TicketId,
            pin = t.Pin,
            host = t.Host,
            port = t.Port,
            certFingerprintSha256 = t.CertFingerprintSha256,
            serverName = t.ServerName,
            qrUri = t.QrUri,
            expiresAtUtc = t.ExpiresAtUtc,
            expiresInSeconds
        });
    }

    private async Task<Result<object?>> HandleDevicesListAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        bool includeRevoked = RpcParams.GetBool(parameters, "includeRevoked", defaultValue: false);
        var res = await listDevicesHandler.HandleAsync(includeRevoked, cancellationToken);
        if (!res.IsSuccess)
            return res.Error!;

        var devices = res.Value.Select(d => new
        {
            deviceId = d.DeviceId,
            deviceName = d.DeviceName,
            platform = d.Platform,
            pairedAtUtc = d.PairedAtUtc,
            lastSeenAtUtc = d.LastSeenAtUtc,
            isRevoked = d.IsRevoked
        }).ToList();

        return Result<object?>.Success(new { devices });
    }

    private async Task<Result<object?>> HandleDeviceRevokeAsync(JsonElement? parameters, CancellationToken cancellationToken)
    {
        var deviceId = RpcParams.GetString(parameters, "deviceId");
        if (string.IsNullOrWhiteSpace(deviceId))
            return RpcParams.MissingParam("deviceId");

        var res = await revokeDeviceHandler.HandleAsync(new RevokePairedDeviceCommand(deviceId), cancellationToken);
        if (!res.IsSuccess)
            return res.Error!;

        return Result<object?>.Success(new { revoked = res.Value, deviceId = deviceId.Trim() });
    }
}
