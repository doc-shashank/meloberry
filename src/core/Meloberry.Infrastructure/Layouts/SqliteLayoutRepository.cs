using System.Text.Json;
using Meloberry.Application.Layouts;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Layouts;

public sealed class SqliteLayoutRepository(SqliteAppSettingsStore appSettingsStore) : ILayoutRepository
{
    public async Task<IReadOnlyDictionary<string, LayoutProfile>> GetAllProfilesAsync(CancellationToken cancellationToken = default)
    {
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        var profiles = new Dictionary<string, LayoutProfile>(StringComparer.OrdinalIgnoreCase)
        {
            [LayoutBoundsCatalog.GlobalTarget] = LayoutProfile.CreateDefault(LayoutBoundsCatalog.GlobalTarget).Value
        };
        foreach (var t in LayoutBoundsCatalog.SupportedTargets)
            profiles[t] = LayoutProfile.CreateDefault(t).Value;

        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT TargetType, PropertiesJson FROM LayoutProfiles;";

        var rawRows = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var targetType = reader.GetString(0);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(1));
            if (dict is not null && LayoutBoundsCatalog.IsValidTargetType(targetType))
                rawRows[targetType.ToLowerInvariant()] = dict;
        }

        if (rawRows.TryGetValue(LayoutBoundsCatalog.GlobalTarget, out var globalDict))
            profiles[LayoutBoundsCatalog.GlobalTarget] = LayoutProfile.Rehydrate(LayoutBoundsCatalog.GlobalTarget, globalDict);

        // First rehydrate Tier 1 base profiles, then Tier 2 per-spec profiles inheriting from their base.
        foreach (var baseTarget in LayoutBoundsCatalog.SupportedTargets)
        {
            if (rawRows.TryGetValue(baseTarget, out var dict))
                profiles[baseTarget] = LayoutProfile.Rehydrate(baseTarget, dict);
        }

        foreach (var (targetType, dict) in rawRows)
        {
            if (LayoutBoundsCatalog.IsGlobalTarget(targetType) || LayoutBoundsCatalog.IsBaseProfileTarget(targetType))
                continue;
            var baseTarget = LayoutBoundsCatalog.GetBaseProfileForTarget(targetType);
            profiles.TryGetValue(baseTarget, out var baseProfile);
            profiles[targetType] = LayoutProfile.Rehydrate(targetType, dict, baseProfile);
        }
        return profiles;
    }

    public async Task SaveProfilesAsync(IReadOnlyCollection<LayoutProfile> profiles, CancellationToken cancellationToken = default)
    {
        if (profiles.Count == 0) return;

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA synchronous = NORMAL;";
            await pragma.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var tx = await conn.BeginTransactionAsync(cancellationToken);
        await using var upsertCmd = conn.CreateCommand();
        upsertCmd.Transaction = (SqliteTransaction)tx;
        upsertCmd.CommandText = """
            INSERT INTO LayoutProfiles (TargetType, PropertiesJson, UpdatedAtUtc, IsSparse)
            VALUES ($targetType, $json, $updatedAt, 1)
            ON CONFLICT(TargetType) DO UPDATE SET PropertiesJson = excluded.PropertiesJson, UpdatedAtUtc = excluded.UpdatedAtUtc, IsSparse = 1;
            """;

        var targetParam = upsertCmd.Parameters.Add("$targetType", SqliteType.Text);
        var jsonParam = upsertCmd.Parameters.Add("$json", SqliteType.Text);
        var updatedParam = upsertCmd.Parameters.Add("$updatedAt", SqliteType.Text);

        await using var deleteCmd = conn.CreateCommand();
        deleteCmd.Transaction = (SqliteTransaction)tx;
        deleteCmd.CommandText = "DELETE FROM LayoutProfiles WHERE LOWER(TargetType) = LOWER($targetType);";
        var deleteTargetParam = deleteCmd.Parameters.Add("$targetType", SqliteType.Text);

        var now = DateTimeOffset.UtcNow.ToString("O");

        foreach (var profile in profiles)
        {
            if (profile.ExplicitOverrides.Count == 0)
            {
                deleteTargetParam.Value = profile.TargetType;
                await deleteCmd.ExecuteNonQueryAsync(cancellationToken);
                continue;
            }

            targetParam.Value = profile.TargetType;
            jsonParam.Value = JsonSerializer.Serialize(profile.ExplicitOverrides);
            updatedParam.Value = now;
            await upsertCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    public async Task DeleteProfileAsync(string targetType, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetType))
            return;

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM LayoutProfiles WHERE LOWER(TargetType) = LOWER($targetType);";
        cmd.Parameters.AddWithValue("$targetType", targetType.Trim().ToLowerInvariant());
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
