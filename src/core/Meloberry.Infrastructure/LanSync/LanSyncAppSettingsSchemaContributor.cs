using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.LanSync;

public sealed class LanSyncAppSettingsSchemaContributor : IAppSettingsSchemaContributor
{
    public async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS LanSyncConfig (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                Enabled INTEGER NOT NULL DEFAULT 1,
                Port INTEGER NOT NULL DEFAULT 47821,
                ServerName TEXT NOT NULL,
                UpdatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS LanSyncDevices (
                DeviceId TEXT PRIMARY KEY,
                DeviceName TEXT NOT NULL,
                Platform TEXT NOT NULL,
                TokenHashSha256 TEXT NOT NULL UNIQUE,
                PairedAtUtc TEXT NOT NULL,
                LastSeenAtUtc TEXT NULL,
                IsRevoked INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS IX_LanSyncDevices_TokenHash ON LanSyncDevices(TokenHashSha256);
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
