using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meloberry.Application.LanSync;
using Meloberry.Domain.LanSync;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.LanSync;

public sealed class SqliteLanSyncDeviceStore(
    SqliteAppSettingsStore appSettingsStore,
    TimeProvider? timeProvider = null) : ILanSyncDeviceStore
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;

    public async Task<LanSyncConfiguration> GetConfigurationAsync(CancellationToken cancellationToken = default)
    {
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Enabled, Port, ServerName FROM LanSyncConfig WHERE Id = 1;";

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            var enabled = reader.GetInt64(0) != 0;
            var port = reader.GetInt32(1);
            var serverName = reader.GetString(2);
            return LanSyncConfiguration.Restore(enabled, port, serverName, string.Empty);
        }

        return LanSyncConfiguration.Restore(
            enabled: false,
            port: LanSyncConfiguration.DefaultPort,
            serverName: GetDefaultServerName(),
            certFingerprintSha256: string.Empty);
    }

    public async Task SaveConfigurationAsync(LanSyncConfiguration config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO LanSyncConfig (Id, Enabled, Port, ServerName, UpdatedAtUtc)
            VALUES (1, $enabled, $port, $serverName, $updatedAt)
            ON CONFLICT(Id) DO UPDATE SET
                Enabled = excluded.Enabled,
                Port = excluded.Port,
                ServerName = excluded.ServerName,
                UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;
        cmd.Parameters.AddWithValue("$enabled", config.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$port", config.Port);
        cmd.Parameters.AddWithValue("$serverName", string.IsNullOrWhiteSpace(config.ServerName) ? GetDefaultServerName() : config.ServerName.Trim());
        cmd.Parameters.AddWithValue("$updatedAt", _clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<PairedCompanionDevice> RegisterDeviceAsync(
        string deviceName,
        string platform,
        string plaintextBearerToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextBearerToken);
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);

        var now = _clock.GetUtcNow().ToUniversalTime();
        var deviceId = "dev_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var tokenHash = HashTokenSha256(plaintextBearerToken);
        var normalizedName = string.IsNullOrWhiteSpace(deviceName) ? "Android Companion" : deviceName.Trim();
        var normalizedPlatform = string.IsNullOrWhiteSpace(platform) ? "android" : platform.Trim().ToLowerInvariant();

        var created = PairedCompanionDevice.Create(deviceId, normalizedName, normalizedPlatform, tokenHash, now);
        if (!created.IsSuccess)
            throw new InvalidOperationException(created.Error!.Description);

        var device = created.Value;
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO LanSyncDevices (DeviceId, DeviceName, Platform, TokenHashSha256, PairedAtUtc, LastSeenAtUtc, IsRevoked)
            VALUES ($id, $name, $platform, $hash, $pairedAt, $lastSeenAt, 0);
            """;
        cmd.Parameters.AddWithValue("$id", device.DeviceId);
        cmd.Parameters.AddWithValue("$name", device.DeviceName);
        cmd.Parameters.AddWithValue("$platform", device.Platform);
        cmd.Parameters.AddWithValue("$hash", device.TokenHashSha256);
        cmd.Parameters.AddWithValue("$pairedAt", device.PairedAtUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$lastSeenAt", device.LastSeenAtUtc!.Value.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return device;
    }

    public async Task<PairedCompanionDevice?> ValidateTokenAsync(
        string plaintextBearerToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(plaintextBearerToken))
            return null;

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        var computedHash = HashTokenSha256(plaintextBearerToken);
        var computedBytes = Encoding.UTF8.GetBytes(computedHash);

        PairedCompanionDevice? matched = null;
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT DeviceId, DeviceName, Platform, TokenHashSha256, PairedAtUtc, LastSeenAtUtc, IsRevoked
                FROM LanSyncDevices
                WHERE TokenHashSha256 = $hash AND IsRevoked = 0
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$hash", computedHash);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var storedHash = reader.GetString(3);
                var storedBytes = Encoding.UTF8.GetBytes(storedHash);
                if (storedBytes.Length == computedBytes.Length &&
                    CryptographicOperations.FixedTimeEquals(storedBytes, computedBytes))
                {
                    matched = ReadDevice(reader);
                }
            }
        }

        if (matched is null)
            return null;

        var now = _clock.GetUtcNow().ToUniversalTime();
        matched.MarkSeen(now);
        await using (var updateCmd = conn.CreateCommand())
        {
            updateCmd.CommandText = "UPDATE LanSyncDevices SET LastSeenAtUtc = $now WHERE DeviceId = $id;";
            updateCmd.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            updateCmd.Parameters.AddWithValue("$id", matched.DeviceId);
            await updateCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return matched;
    }

    public async Task<IReadOnlyList<PairedCompanionDevice>> ListDevicesAsync(
        bool includeRevoked = false,
        CancellationToken cancellationToken = default)
    {
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = includeRevoked
            ? """
              SELECT DeviceId, DeviceName, Platform, TokenHashSha256, PairedAtUtc, LastSeenAtUtc, IsRevoked
              FROM LanSyncDevices
              ORDER BY PairedAtUtc DESC;
              """
            : """
              SELECT DeviceId, DeviceName, Platform, TokenHashSha256, PairedAtUtc, LastSeenAtUtc, IsRevoked
              FROM LanSyncDevices
              WHERE IsRevoked = 0
              ORDER BY PairedAtUtc DESC;
              """;

        var list = new List<PairedCompanionDevice>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(ReadDevice(reader));
        }
        return list;
    }

    public async Task<bool> RevokeDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE LanSyncDevices SET IsRevoked = 1 WHERE DeviceId = $id AND IsRevoked = 0;";
        cmd.Parameters.AddWithValue("$id", deviceId.Trim());
        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken);
        return rows > 0;
    }

    private static PairedCompanionDevice ReadDevice(SqliteDataReader reader)
    {
        var deviceId = reader.GetString(0);
        var deviceName = reader.GetString(1);
        var platform = reader.GetString(2);
        var hash = reader.GetString(3);
        var pairedAt = ParseUtc(reader.GetString(4)) ?? DateTimeOffset.UtcNow;
        DateTimeOffset? lastSeen = reader.IsDBNull(5) ? null : ParseUtc(reader.GetString(5));
        var isRevoked = reader.GetInt64(6) != 0;
        return PairedCompanionDevice.Restore(deviceId, deviceName, platform, hash, pairedAt, lastSeen, isRevoked);
    }

    private static DateTimeOffset? ParseUtc(string raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;

    private static string HashTokenSha256(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string GetDefaultServerName()
    {
        var machine = Environment.MachineName;
        return string.IsNullOrWhiteSpace(machine) ? "Meloberry Studio" : machine.Trim();
    }
}
