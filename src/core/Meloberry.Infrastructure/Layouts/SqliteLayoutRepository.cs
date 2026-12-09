using System.Text.Json;
using Meloberry.Application.Layouts;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Layouts;

public sealed class SqliteLayoutRepository(MeloberryStorageOptions options) : ILayoutRepository
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public async Task<IReadOnlyDictionary<string, LayoutProfile>> GetAllProfilesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        var profiles = LayoutBoundsCatalog.SupportedTargets.ToDictionary(
            t => t, t => LayoutProfile.CreateDefault(t).Value, StringComparer.OrdinalIgnoreCase);

        await using var conn = OpenAppConnection();
        await conn.OpenAsync(cancellationToken);
        await ConfigureBusyTimeoutAsync(conn, cancellationToken);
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

        // First rehydrate Tier 1 base profiles, then Tier 2 per-spec profiles inheriting from their base.
        foreach (var baseTarget in LayoutBoundsCatalog.SupportedTargets)
        {
            if (rawRows.TryGetValue(baseTarget, out var dict))
                profiles[baseTarget] = LayoutProfile.Rehydrate(baseTarget, dict);
        }

        foreach (var (targetType, dict) in rawRows)
        {
            if (LayoutBoundsCatalog.IsBaseProfileTarget(targetType))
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

        await EnsureInitializedAsync(cancellationToken);
        await using var conn = OpenAppConnection();
        await conn.OpenAsync(cancellationToken);
        await ConfigureBusyTimeoutAsync(conn, cancellationToken);
        await using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA synchronous = NORMAL;";
            await pragma.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var tx = await conn.BeginTransactionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = (SqliteTransaction)tx;
        cmd.CommandText = """
            INSERT INTO LayoutProfiles (TargetType, PropertiesJson, UpdatedAtUtc)
            VALUES ($targetType, $json, $updatedAt)
            ON CONFLICT(TargetType) DO UPDATE SET PropertiesJson = excluded.PropertiesJson, UpdatedAtUtc = excluded.UpdatedAtUtc;
            """;

        var targetParam = cmd.Parameters.Add("$targetType", SqliteType.Text);
        var jsonParam = cmd.Parameters.Add("$json", SqliteType.Text);
        var updatedParam = cmd.Parameters.Add("$updatedAt", SqliteType.Text);
        var now = DateTimeOffset.UtcNow.ToString("O");

        foreach (var profile in profiles)
        {
            targetParam.Value = profile.TargetType;
            jsonParam.Value = JsonSerializer.Serialize(profile.Values);
            updatedParam.Value = now;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
    }

    internal async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized && File.Exists(options.AppSettingsDbPath)) return;
        await _initLock.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(options.AppDataDirectory);
            await using var conn = OpenAppConnection();
            await conn.OpenAsync(cancellationToken);
            await ConfigureBusyTimeoutAsync(conn, cancellationToken);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS LayoutProfiles (TargetType TEXT PRIMARY KEY, PropertiesJson TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS WorkspaceRegistry (WorkspaceId TEXT PRIMARY KEY, Kind TEXT NOT NULL, SubType TEXT NOT NULL, DbPath TEXT NOT NULL, StorageDirectory TEXT NOT NULL, UpdatedAtUtc TEXT NOT NULL, ItemCount INTEGER NULL, DbLastWriteUtc TEXT NULL);
                    CREATE TABLE IF NOT EXISTS EntityIndex (EntityId TEXT NOT NULL, WorkspaceId TEXT NOT NULL, PRIMARY KEY (EntityId, WorkspaceId));
                    CREATE INDEX IF NOT EXISTS IX_EntityIndex_EntityId ON EntityIndex(EntityId);
                    CREATE INDEX IF NOT EXISTS IX_EntityIndex_WorkspaceId ON EntityIndex(WorkspaceId);
                    """;
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
            await EnsureWorkspaceRegistryColumnsAsync(conn, cancellationToken);
            await EnsureEntityIndexCompositePrimaryKeyAsync(conn, cancellationToken);
            _initialized = true;
        }
        finally { _initLock.Release(); }
    }

    private static async Task EnsureEntityIndexCompositePrimaryKeyAsync(SqliteConnection conn, CancellationToken ct)
    {
        bool workspaceIdInPk = false;
        await using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.CommandText = "PRAGMA table_info(EntityIndex);";
            await using var reader = await infoCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var colName = reader.GetString(1);
                var pkOrdinal = reader.GetInt32(5);
                if (string.Equals(colName, "WorkspaceId", StringComparison.OrdinalIgnoreCase) && pkOrdinal > 0)
                {
                    workspaceIdInPk = true;
                    break;
                }
            }
        }

        if (workspaceIdInPk)
            return;

        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var migrate = conn.CreateCommand())
        {
            migrate.Transaction = (SqliteTransaction)tx;
            migrate.CommandText = """
                CREATE TABLE EntityIndex_v2 (EntityId TEXT NOT NULL, WorkspaceId TEXT NOT NULL, PRIMARY KEY (EntityId, WorkspaceId));
                INSERT OR IGNORE INTO EntityIndex_v2 (EntityId, WorkspaceId) SELECT EntityId, WorkspaceId FROM EntityIndex;
                DROP TABLE EntityIndex;
                ALTER TABLE EntityIndex_v2 RENAME TO EntityIndex;
                CREATE INDEX IF NOT EXISTS IX_EntityIndex_EntityId ON EntityIndex(EntityId);
                CREATE INDEX IF NOT EXISTS IX_EntityIndex_WorkspaceId ON EntityIndex(WorkspaceId);
                """;
            await migrate.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private static Task EnsureWorkspaceRegistryColumnsAsync(SqliteConnection conn, CancellationToken ct) =>
        SqliteSchemaHelper.EnsureColumnsAsync(
            conn,
            ct,
            "WorkspaceRegistry",
            ("ItemCount", "INTEGER NULL"),
            ("DbLastWriteUtc", "TEXT NULL"));

    private static async Task ConfigureBusyTimeoutAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync(ct);
    }

    internal async Task<SqliteConnection> OpenConfiguredAppConnectionAsync(CancellationToken ct = default)
    {
        var conn = OpenAppConnection();
        await conn.OpenAsync(ct);
        await ConfigureBusyTimeoutAsync(conn, ct);
        return conn;
    }

    internal SqliteConnection OpenAppConnection() => new($"Data Source={options.AppSettingsDbPath};Pooling=False");
}
