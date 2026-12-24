using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Meloberry.Application.Media;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Microsoft.Data.Sqlite;

namespace Meloberry.Infrastructure.Media;

/// <summary>
/// SQLite + filesystem implementation of <see cref="IUploadVaultStore"/> storing deduplicated
/// uploads once under <c>{AppDataDirectory}/uploads/&lt;sha256&gt;&lt;ext&gt;</c>.
/// </summary>
public sealed class SqliteUploadVaultStore(
    SqliteAppSettingsStore appSettingsStore,
    MeloberryStorageOptions storageOptions) : IUploadVaultStore
{
    private const long MaxMarkdownNoteBytes = 10L * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async Task<Result<VaultIngestResult>> IngestFileAsync(
        string sourceFilePath,
        string? sessionId = null,
        string role = "source",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return new Error("Vault.FileNotFound", $"File '{sourceFilePath}' was not found.", ErrorType.NotFound);

        var fullSource = Path.GetFullPath(sourceFilePath.Trim());
        var info = new FileInfo(fullSource);
        if (info.Length == 0)
            return new Error("Vault.EmptyFile", $"File '{fullSource}' is empty.", ErrorType.Validation);

        var probeRes = await InspectAndHashAsync(fullSource, info.Length, cancellationToken);
        if (!probeRes.IsSuccess) return probeRes.Error!;
        var (sha256, canonicalExt, mediaKind, byteLength) = probeRes.Value;

        Directory.CreateDirectory(storageOptions.UploadsDirectory);
        var vaultFilePath = Path.Combine(storageOptions.UploadsDirectory, $"{sha256}{canonicalExt}");
        bool existedOnDisk = File.Exists(vaultFilePath);

        if (!existedOnDisk)
        {
            var tempPath = Path.Combine(storageOptions.UploadsDirectory, $".tmp_{Guid.NewGuid():N}{canonicalExt}");
            try
            {
                await using (var src = new FileStream(fullSource, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var dst = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await src.CopyToAsync(dst, 81920, cancellationToken);
                }

                if (!File.Exists(vaultFilePath))
                {
                    File.Move(tempPath, vaultFilePath);
                }
                else
                {
                    existedOnDisk = true;
                    TryDeleteFile(tempPath);
                }
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }
        }

        var displayName = SanitizeDisplayName(Path.GetFileName(fullSource), canonicalExt, mediaKind);
        var normalizedRole = string.IsNullOrWhiteSpace(role) ? "source" : role.Trim().ToLowerInvariant();
        var nowIso = DateTimeOffset.UtcNow.ToString("O");

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        bool existedInDb;
        await using (var checkCmd = conn.CreateCommand())
        {
            checkCmd.Transaction = tx;
            checkCmd.CommandText = "SELECT 1 FROM VaultAssets WHERE Sha256 = $sha LIMIT 1;";
            checkCmd.Parameters.AddWithValue("$sha", sha256);
            existedInDb = await checkCmd.ExecuteScalarAsync(cancellationToken) is not null;
        }

        if (!existedInDb)
        {
            await using var insAsset = conn.CreateCommand();
            insAsset.Transaction = tx;
            insAsset.CommandText = """
                INSERT OR IGNORE INTO VaultAssets (Sha256, Extension, MediaKind, ByteLength, CreatedAtUtc, MelomgCacheKey)
                VALUES ($sha, $ext, $kind, $len, $ts, NULL);
                """;
            insAsset.Parameters.AddWithValue("$sha", sha256);
            insAsset.Parameters.AddWithValue("$ext", canonicalExt);
            insAsset.Parameters.AddWithValue("$kind", mediaKind);
            insAsset.Parameters.AddWithValue("$len", byteLength);
            insAsset.Parameters.AddWithValue("$ts", nowIso);
            await insAsset.ExecuteNonQueryAsync(cancellationToken);
        }

        string alias = displayName;
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            var trimmedSessionId = sessionId.Trim();
            alias = await ResolveUniqueAliasAsync(conn, tx, trimmedSessionId, displayName, sha256, cancellationToken);
            await using var linkCmd = conn.CreateCommand();
            linkCmd.Transaction = tx;
            linkCmd.CommandText = """
                INSERT INTO SessionAssetLinks (SessionId, AssetAlias, Sha256, DisplayName, Role, LinkedAtUtc)
                VALUES ($sid, $alias, $sha, $name, $role, $ts)
                ON CONFLICT(SessionId, AssetAlias) DO UPDATE SET
                    Sha256 = excluded.Sha256,
                    DisplayName = excluded.DisplayName,
                    Role = excluded.Role,
                    LinkedAtUtc = excluded.LinkedAtUtc;
                """;
            linkCmd.Parameters.AddWithValue("$sid", trimmedSessionId);
            linkCmd.Parameters.AddWithValue("$alias", alias);
            linkCmd.Parameters.AddWithValue("$sha", sha256);
            linkCmd.Parameters.AddWithValue("$name", displayName);
            linkCmd.Parameters.AddWithValue("$role", normalizedRole);
            linkCmd.Parameters.AddWithValue("$ts", nowIso);
            await linkCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);

        return new VaultIngestResult(
            Sha256: sha256,
            VaultFilePath: vaultFilePath,
            AssetAlias: alias,
            DisplayName: displayName,
            MediaKind: mediaKind,
            ByteLength: byteLength,
            Deduplicated: existedOnDisk && existedInDb);
    }

    public async Task<string?> ResolveVaultFilePathAsync(
        string sha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        var normSha = sha256.Trim().ToLowerInvariant();
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Extension FROM VaultAssets WHERE Sha256 = $sha LIMIT 1;";
        cmd.Parameters.AddWithValue("$sha", normSha);
        var ext = (await cmd.ExecuteScalarAsync(cancellationToken))?.ToString();
        if (string.IsNullOrWhiteSpace(ext)) return null;

        var path = Path.Combine(storageOptions.UploadsDirectory, $"{normSha}{ext}");
        return File.Exists(path) ? path : null;
    }

    public async Task<IReadOnlyList<SessionUploadLink>> ListSessionUploadsAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return [];
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT l.SessionId, l.AssetAlias, l.Sha256, l.DisplayName, l.Role,
                   COALESCE(v.MediaKind, 'unknown'), COALESCE(v.ByteLength, 0), l.LinkedAtUtc
            FROM SessionAssetLinks l
            LEFT JOIN VaultAssets v ON v.Sha256 = l.Sha256
            WHERE l.SessionId = $sid
            ORDER BY l.LinkedAtUtc DESC, l.AssetAlias ASC;
            """;
        cmd.Parameters.AddWithValue("$sid", sessionId.Trim());

        var results = new List<SessionUploadLink>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            var linkedAt = DateTimeOffset.TryParse(r.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedTs)
                ? parsedTs
                : DateTimeOffset.UtcNow;
            results.Add(new SessionUploadLink(
                SessionId: r.GetString(0),
                AssetAlias: r.GetString(1),
                Sha256: r.GetString(2),
                DisplayName: r.GetString(3),
                Role: r.GetString(4),
                MediaKind: r.GetString(5),
                ByteLength: r.GetInt64(6),
                LinkedAtUtc: linkedAt));
        }

        return results;
    }

    public async Task<VaultCleanupResult> UnlinkSessionAsync(
        string sessionId,
        bool pruneOrphans = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return new VaultCleanupResult(0, 0);

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using (var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken))
        {
            await using var delCmd = conn.CreateCommand();
            delCmd.CommandText = "DELETE FROM SessionAssetLinks WHERE SessionId = $sid;";
            delCmd.Parameters.AddWithValue("$sid", sessionId.Trim());
            await delCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return pruneOrphans
            ? await PruneOrphanedAssetsAsync(cancellationToken)
            : new VaultCleanupResult(0, 0);
    }

    public async Task<VaultCleanupResult> PruneOrphanedAssetsAsync(
        CancellationToken cancellationToken = default)
    {
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        var orphans = new List<(string Sha256, string Extension, long ByteLength)>();
        var activeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using (var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken))
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

            await using (var findCmd = conn.CreateCommand())
            {
                findCmd.Transaction = tx;
                findCmd.CommandText = """
                    SELECT v.Sha256, v.Extension, v.ByteLength
                    FROM VaultAssets v
                    WHERE NOT EXISTS (SELECT 1 FROM SessionAssetLinks l WHERE l.Sha256 = v.Sha256);
                    """;
                await using var r = await findCmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                    orphans.Add((r.GetString(0), r.GetString(1), r.GetInt64(2)));
            }

            if (orphans.Count > 0)
            {
                await using var delCmd = conn.CreateCommand();
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM VaultAssets WHERE Sha256 = $sha;";
                var shaParam = delCmd.Parameters.Add("$sha", SqliteType.Text);
                foreach (var (sha, _, _) in orphans)
                {
                    shaParam.Value = sha;
                    await delCmd.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            await using (var activeCmd = conn.CreateCommand())
            {
                activeCmd.Transaction = tx;
                activeCmd.CommandText = "SELECT Sha256, Extension FROM VaultAssets;";
                await using var r = await activeCmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                    activeFiles.Add($"{r.GetString(0)}{r.GetString(1)}");
            }

            await tx.CommitAsync(cancellationToken);
        }

        int removedCount = 0;
        long reclaimedBytes = 0;

        foreach (var (sha, ext, byteLen) in orphans)
        {
            var path = Path.Combine(storageOptions.UploadsDirectory, $"{sha}{ext}");
            if (TryDeleteFile(path))
            {
                removedCount++;
                reclaimedBytes += byteLen;
            }
        }

        if (Directory.Exists(storageOptions.UploadsDirectory))
        {
            foreach (var filePath in Directory.EnumerateFiles(storageOptions.UploadsDirectory))
            {
                var name = Path.GetFileName(filePath);
                if (name.StartsWith(".tmp_", StringComparison.OrdinalIgnoreCase)) continue;
                if (activeFiles.Contains(name)) continue;

                long len = 0;
                try { len = new FileInfo(filePath).Length; } catch { }
                if (TryDeleteFile(filePath))
                {
                    removedCount++;
                    reclaimedBytes += len;
                }
            }
        }

        return new VaultCleanupResult(removedCount, reclaimedBytes);
    }

    public async Task<int> MaterializeSessionUploadsToDirectoryAsync(
        string sessionId,
        string targetDirectory,
        CancellationToken cancellationToken = default)
    {
        var links = await ListSessionUploadsAsync(sessionId, cancellationToken);
        if (links.Count == 0) return 0;

        Directory.CreateDirectory(targetDirectory);
        int copied = 0;
        foreach (var link in links)
        {
            var srcPath = await ResolveVaultFilePathAsync(link.Sha256, cancellationToken);
            if (srcPath is null || !File.Exists(srcPath)) continue;

            var destPath = Path.Combine(targetDirectory, link.AssetAlias);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            File.Copy(srcPath, destPath, overwrite: true);
            copied++;
        }

        return copied;
    }

    public async Task<string?> GetMelomgCacheKeyAsync(string sha256, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT MelomgCacheKey FROM VaultAssets WHERE Sha256 = $sha LIMIT 1;";
        cmd.Parameters.AddWithValue("$sha", sha256.Trim().ToLowerInvariant());
        var val = await cmd.ExecuteScalarAsync(cancellationToken);
        return val is DBNull or null ? null : val.ToString();
    }

    public async Task SetMelomgCacheKeyAsync(string sha256, string cacheKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return;
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE VaultAssets SET MelomgCacheKey = $key WHERE Sha256 = $sha;";
        cmd.Parameters.AddWithValue("$sha", sha256.Trim().ToLowerInvariant());
        cmd.Parameters.AddWithValue("$key", string.IsNullOrWhiteSpace(cacheKey) ? DBNull.Value : cacheKey.Trim());
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Result<(string Sha256, string Extension, string MediaKind, long ByteLength)>> InspectAndHashAsync(
        string fullPath, long length, CancellationToken ct)
    {
        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var header = new byte[16];
        int headerRead = 0;
        while (headerRead < header.Length)
        {
            int n = await fs.ReadAsync(header.AsMemory(headerRead, header.Length - headerRead), ct);
            if (n <= 0) break;
            headerRead += n;
        }
        var headerSpan = header.AsSpan(0, headerRead);

        string canonicalExt;
        string mediaKind;

        if (headerRead >= 5 && headerSpan[0] == '%' && headerSpan[1] == 'P' && headerSpan[2] == 'D' && headerSpan[3] == 'F' && headerSpan[4] == '-')
        {
            canonicalExt = ".pdf";
            mediaKind = "pdf";
        }
        else if (FileContentInspector.TryDetectRasterImageExtension(headerSpan, out var rasterExt))
        {
            canonicalExt = rasterExt;
            mediaKind = "image";
        }
        else
        {
            var rawExt = Path.GetExtension(fullPath).ToLowerInvariant();
            if (length > MaxMarkdownNoteBytes)
                return new Error("Vault.UnsupportedFile", $"File '{Path.GetFileName(fullPath)}' is not a supported PDF, image, or UTF-8 text/Markdown note (max 10 MB for text).", ErrorType.Validation);

            fs.Position = 0;
            var allBytes = new byte[length];
            await fs.ReadExactlyAsync(allBytes, ct);

            if (FileContentInspector.TryDetectImageExtension(allBytes, out var imgExt))
            {
                canonicalExt = imgExt;
                mediaKind = "image";
            }
            else if (rawExt is ".md" or ".markdown" or ".txt" && IsValidUtf8Text(allBytes))
            {
                canonicalExt = rawExt == ".markdown" ? ".md" : rawExt;
                mediaKind = rawExt == ".txt" ? "text" : "markdown";
            }
            else
            {
                return new Error("Vault.UnsupportedFile", $"File '{Path.GetFileName(fullPath)}' failed content verification. Supported types: PDF, PNG/JPEG/GIF/WebP/BMP/sanitized SVG, and UTF-8 Markdown/text.", ErrorType.Validation);
            }

            var memHash = Convert.ToHexStringLower(SHA256.HashData(allBytes));
            return (memHash, canonicalExt, mediaKind, length);
        }

        fs.Position = 0;
        var hashBytes = await SHA256.HashDataAsync(fs, ct);
        var sha256 = Convert.ToHexStringLower(hashBytes);
        return (sha256, canonicalExt, mediaKind, length);
    }

    private static bool IsValidUtf8Text(byte[] bytes)
    {
        if (bytes.AsSpan().Contains((byte)0)) return false;
        try
        {
            ReadOnlySpan<byte> payload = bytes;
            if (payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF)
                payload = payload[3..];
            _ = StrictUtf8.GetString(payload);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static async Task<string> ResolveUniqueAliasAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string sessionId,
        string displayName,
        string sha256,
        CancellationToken ct)
    {
        await using var checkCmd = conn.CreateCommand();
        checkCmd.Transaction = tx;
        checkCmd.CommandText = "SELECT Sha256 FROM SessionAssetLinks WHERE SessionId = $sid AND AssetAlias = $alias LIMIT 1;";
        checkCmd.Parameters.AddWithValue("$sid", sessionId);
        checkCmd.Parameters.AddWithValue("$alias", displayName);
        var existingSha = (await checkCmd.ExecuteScalarAsync(ct))?.ToString();
        if (existingSha is null || string.Equals(existingSha, sha256, StringComparison.OrdinalIgnoreCase))
            return displayName;

        var stem = Path.GetFileNameWithoutExtension(displayName);
        var ext = Path.GetExtension(displayName);
        return $"{stem}_{sha256[..8]}{ext}";
    }

    private static string SanitizeDisplayName(string rawFileName, string canonicalExt, string mediaKind)
    {
        var stem = Path.GetFileNameWithoutExtension(rawFileName);
        if (string.IsNullOrWhiteSpace(stem)) stem = mediaKind;
        foreach (char invalid in Path.GetInvalidFileNameChars())
            stem = stem.Replace(invalid, '_');
        while (stem.Contains("..", StringComparison.Ordinal))
            stem = stem.Replace("..", "_", StringComparison.Ordinal);
        stem = stem.Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(stem)) stem = mediaKind;
        return $"{stem}{canonicalExt}";
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
