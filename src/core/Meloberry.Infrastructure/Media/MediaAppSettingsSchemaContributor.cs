using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Media;

public sealed class MediaAppSettingsSchemaContributor : IAppSettingsSchemaContributor
{
    public async Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
    {
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(VaultAssets);";
            bool hasRows = false;
            bool hasPdfCacheKey = false;
            await using (var r = await cmd.ExecuteReaderAsync(cancellationToken))
            {
                while (await r.ReadAsync(cancellationToken))
                {
                    hasRows = true;
                    if (!r.IsDBNull(1) && string.Equals(r.GetString(1), "PdfCacheKey", StringComparison.OrdinalIgnoreCase))
                        hasPdfCacheKey = true;
                }
            }

            if (hasRows && !hasPdfCacheKey)
            {
                await using var drop = conn.CreateCommand();
                drop.CommandText = "DROP TABLE IF EXISTS VaultAssets;";
                await drop.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS VaultAssets (
                    Sha256 TEXT PRIMARY KEY,
                    Extension TEXT NOT NULL,
                    MediaKind TEXT NOT NULL,
                    ByteLength INTEGER NOT NULL,
                    CreatedAtUtc TEXT NOT NULL,
                    PdfCacheKey TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS SessionAssetLinks (
                    SessionId TEXT NOT NULL,
                    AssetAlias TEXT NOT NULL,
                    Sha256 TEXT NOT NULL,
                    DisplayName TEXT NOT NULL,
                    Role TEXT NOT NULL DEFAULT 'asset',
                    LinkedAtUtc TEXT NOT NULL,
                    PRIMARY KEY (SessionId, AssetAlias)
                );
                CREATE INDEX IF NOT EXISTS IX_SessionAssetLinks_Sha256 ON SessionAssetLinks(Sha256);
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
