using System.Globalization;
using System.Security.Cryptography;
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
    public async Task<Result> ValidateIngestFileAsync(
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
            return new Error("Vault.EmptyPath", "Source file path cannot be empty.", ErrorType.Validation);

        var fullSource = Path.GetFullPath(sourceFilePath.Trim());
        if (Directory.Exists(fullSource))
            return new Error("Cli.InvalidPath", $"Expected a file path, but '{sourceFilePath}' is a directory.", ErrorType.Validation);
        if (!File.Exists(fullSource))
            return new Error("Vault.FileNotFound", $"File '{sourceFilePath}' was not found.", ErrorType.NotFound);

        var info = new FileInfo(fullSource);
        if (info.Length == 0)
            return new Error("Vault.EmptyFile", $"File '{fullSource}' is empty.", ErrorType.Validation);

        var probeRes = await InspectAndHashAsync(fullSource, info.Length, cancellationToken);
        return probeRes.IsSuccess ? Result.Success() : probeRes.Error!;
    }

    public async Task<Result<VaultIngestResult>> IngestFileAsync(
        string sourceFilePath,
        string? sessionId = null,
        string role = "source",
        bool isStandalone = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return new Error("Vault.FileNotFound", $"File '{sourceFilePath}' was not found.", ErrorType.NotFound);

        var normalizedRole = string.IsNullOrWhiteSpace(role) ? "source" : role.Trim().ToLowerInvariant();
        if (normalizedRole is not ("source" or "asset" or "library"))
            return new Error("Media.InvalidRole", $"Invalid upload role '{role}'. Allowed values: 'source', 'asset', 'library'.", ErrorType.Validation);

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

        var displayName = MediaFileProbe.SanitizeDisplayName(Path.GetFileName(fullSource), canonicalExt, mediaKind);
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
                INSERT OR IGNORE INTO VaultAssets (Sha256, Extension, MediaKind, ByteLength, CreatedAtUtc, PdfCacheKey, IsStandalone)
                VALUES ($sha, $ext, $kind, $len, $ts, NULL, $standalone);
                """;
            insAsset.Parameters.AddWithValue("$sha", sha256);
            insAsset.Parameters.AddWithValue("$ext", canonicalExt);
            insAsset.Parameters.AddWithValue("$kind", mediaKind);
            insAsset.Parameters.AddWithValue("$len", byteLength);
            insAsset.Parameters.AddWithValue("$ts", nowIso);
            insAsset.Parameters.AddWithValue("$standalone", isStandalone ? 1 : 0);
            await insAsset.ExecuteNonQueryAsync(cancellationToken);
        }
        else if (isStandalone)
        {
            await using var markCmd = conn.CreateCommand();
            markCmd.Transaction = tx;
            markCmd.CommandText = "UPDATE VaultAssets SET IsStandalone = 1 WHERE Sha256 = $sha;";
            markCmd.Parameters.AddWithValue("$sha", sha256);
            await markCmd.ExecuteNonQueryAsync(cancellationToken);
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

    public async Task<VaultAssetRecord?> FindAssetBySha256Async(
        string sha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        var normSha = sha256.Trim().ToLowerInvariant();
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Sha256, Extension, MediaKind, ByteLength, CreatedAtUtc, PdfCacheKey, IsStandalone
            FROM VaultAssets
            WHERE Sha256 = $sha
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$sha", normSha);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await r.ReadAsync(cancellationToken))
            return null;

        return ReadVaultAsset(r);
    }

    public async Task<VaultAssetRecord?> FindAssetByFileHashAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        // Fast path: if file lives directly in UploadsDirectory with a 64-char hex stem, check DB first
        var full = Path.GetFullPath(filePath);
        var uploadsRoot = Path.GetFullPath(storageOptions.UploadsDirectory);
        if (full.StartsWith(uploadsRoot, StringComparison.OrdinalIgnoreCase))
        {
            var stem = Path.GetFileNameWithoutExtension(full);
            if (stem.Length == 64 && stem.All(Uri.IsHexDigit))
            {
                var direct = await FindAssetBySha256Async(stem, cancellationToken);
                if (direct is not null)
                    return direct;
            }
        }

        string sha256;
        try
        {
            await using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hash = await SHA256.HashDataAsync(fs, cancellationToken);
            sha256 = Convert.ToHexStringLower(hash);
        }
        catch (IOException)
        {
            return null;
        }

        return await FindAssetBySha256Async(sha256, cancellationToken);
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
                   COALESCE(v.MediaKind, 'unknown'), COALESCE(v.ByteLength, 0), l.LinkedAtUtc, v.PdfCacheKey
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
            results.Add(new SessionUploadLink(
                SessionId: r.GetString(0),
                AssetAlias: r.GetString(1),
                Sha256: r.GetString(2),
                DisplayName: r.GetString(3),
                Role: r.GetString(4),
                MediaKind: r.GetString(5),
                ByteLength: r.GetInt64(6),
                LinkedAtUtc: ParseTimestamp(r.GetString(7)),
                PdfCacheKey: r.IsDBNull(8) ? null : r.GetString(8)));
        }

        return results;
    }

    public async Task<MediaLibraryOverviewDto> GetLibraryOverviewAsync(
        string? mediaKindFilter = null,
        string? sessionIdFilter = null,
        CancellationToken cancellationToken = default)
    {
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);

        var normKind = string.IsNullOrWhiteSpace(mediaKindFilter) ? null : mediaKindFilter.Trim().ToLowerInvariant();
        var normSession = string.IsNullOrWhiteSpace(sessionIdFilter) ? null : sessionIdFilter.Trim();

        var assets = new List<VaultAssetRecord>();
        await using (var assetCmd = conn.CreateCommand())
        {
            assetCmd.CommandText = """
                SELECT Sha256, Extension, MediaKind, ByteLength, CreatedAtUtc, PdfCacheKey, IsStandalone
                FROM VaultAssets
                ORDER BY CreatedAtUtc DESC, Sha256 ASC;
                """;
            await using var r = await assetCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
                assets.Add(ReadVaultAsset(r));
        }

        var refsBySha = new Dictionary<string, List<VaultAssetSessionRef>>(StringComparer.OrdinalIgnoreCase);
        await using (var linkCmd = conn.CreateCommand())
        {
            linkCmd.CommandText = """
                SELECT l.Sha256, l.SessionId, w.Title, l.AssetAlias, l.DisplayName, l.Role, l.LinkedAtUtc
                FROM SessionAssetLinks l
                LEFT JOIN WorkspaceRegistry w ON w.WorkspaceId = l.SessionId
                ORDER BY l.LinkedAtUtc DESC, l.SessionId ASC;
                """;
            await using var r = await linkCmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var sha = r.GetString(0);
                if (!refsBySha.TryGetValue(sha, out var list))
                {
                    list = [];
                    refsBySha[sha] = list;
                }
                list.Add(new VaultAssetSessionRef(
                    SessionId: r.GetString(1),
                    AssetAlias: r.GetString(3),
                    DisplayName: r.GetString(4),
                    Role: r.GetString(5),
                    LinkedAtUtc: ParseTimestamp(r.GetString(6)),
                    SessionTitle: r.IsDBNull(2) ? null : r.GetString(2)));
            }
        }

        var resultItems = new List<MediaLibraryAssetDto>(assets.Count);
        int totalLinks = 0;
        int orphanCount = 0;
        long storedBytes = 0;
        long logicalBytes = 0;

        foreach (var a in assets)
        {
            if (normKind is not null && !string.Equals(a.MediaKind, normKind, StringComparison.OrdinalIgnoreCase))
                continue;

            var sessionRefs = refsBySha.TryGetValue(a.Sha256, out var list) ? list : [];
            if (normSession is not null && !sessionRefs.Any(s => string.Equals(s.SessionId, normSession, StringComparison.OrdinalIgnoreCase)))
                continue;

            var fullPath = Path.Combine(storageOptions.UploadsDirectory, $"{a.Sha256}{a.Extension}");
            bool existsOnDisk = File.Exists(fullPath);
            int? pixelW = null;
            int? pixelH = null;
            if (existsOnDisk &&
                string.Equals(a.MediaKind, "image", StringComparison.OrdinalIgnoreCase) &&
                MediaFileProbe.TryProbeRasterDimensions(fullPath, out int pw, out int ph))
            {
                pixelW = pw;
                pixelH = ph;
            }

            storedBytes += a.ByteLength;
            int refCount = sessionRefs.Count;
            totalLinks += refCount;
            if (refCount == 0 && !a.IsStandalone)
                orphanCount++;
            logicalBytes += a.ByteLength * Math.Max(1, refCount);

            resultItems.Add(new MediaLibraryAssetDto(
                Sha256: a.Sha256,
                Extension: a.Extension,
                MediaKind: a.MediaKind,
                ByteLength: a.ByteLength,
                CreatedAtUtc: a.CreatedAtUtc,
                PdfCacheKey: a.PdfCacheKey,
                VaultFilePath: fullPath,
                PixelWidth: pixelW,
                PixelHeight: pixelH,
                ReferenceCount: refCount,
                Sessions: sessionRefs,
                FileExistsOnDisk: existsOnDisk,
                IsStandalone: a.IsStandalone));
        }

        return new MediaLibraryOverviewDto(
            UniqueAssetCount: resultItems.Count,
            TotalReferenceCount: totalLinks,
            UniqueBytes: storedBytes,
            LogicalReferencedBytes: logicalBytes,
            SavedBytes: Math.Max(0, logicalBytes - storedBytes),
            OrphanedAssetCount: orphanCount,
            Assets: resultItems);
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

    public async Task<VaultCleanupResult> UnlinkSessionAssetAsync(
        string sessionId,
        string sha256,
        bool pruneOrphans = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(sha256))
            return new VaultCleanupResult(0, 0);

        var trimmedSid = sessionId.Trim();
        var needle = sha256.Trim();

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        int affected;
        await using (var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken))
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM SessionAssetLinks
                WHERE SessionId = $sid AND (AssetAlias = $needle OR LOWER(Sha256) = LOWER($needle));
                """;
            cmd.Parameters.AddWithValue("$sid", trimmedSid);
            cmd.Parameters.AddWithValue("$needle", needle);
            affected = await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return affected > 0 && pruneOrphans
            ? await PruneOrphanedAssetsAsync(cancellationToken)
            : new VaultCleanupResult(0, 0);
    }

    public async Task<Result<VaultCleanupResult>> DeleteAssetAsync(
        string sha256,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256))
            return new Error("Vault.InvalidSha", "Asset SHA-256 is required.", ErrorType.Validation);

        var normSha = sha256.Trim().ToLowerInvariant();
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);

        string? ext = null;
        long byteLen = 0;

        await using (var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken))
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);
            await using (var getCmd = conn.CreateCommand())
            {
                getCmd.Transaction = tx;
                getCmd.CommandText = "SELECT Extension, ByteLength FROM VaultAssets WHERE Sha256 = $sha LIMIT 1;";
                getCmd.Parameters.AddWithValue("$sha", normSha);
                await using var r = await getCmd.ExecuteReaderAsync(cancellationToken);
                if (await r.ReadAsync(cancellationToken))
                {
                    ext = r.GetString(0);
                    byteLen = r.GetInt64(1);
                }
            }

            if (ext is null)
                return new Error("Vault.NotFound", $"Vault asset '{normSha}' was not found.", ErrorType.NotFound);

            await using (var delLinks = conn.CreateCommand())
            {
                delLinks.Transaction = tx;
                delLinks.CommandText = "DELETE FROM SessionAssetLinks WHERE Sha256 = $sha;";
                delLinks.Parameters.AddWithValue("$sha", normSha);
                await delLinks.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var delAsset = conn.CreateCommand())
            {
                delAsset.Transaction = tx;
                delAsset.CommandText = "DELETE FROM VaultAssets WHERE Sha256 = $sha;";
                delAsset.Parameters.AddWithValue("$sha", normSha);
                await delAsset.ExecuteNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
        }

        int removed = 1;
        long reclaimed = 0;
        var fullPath = Path.Combine(storageOptions.UploadsDirectory, $"{normSha}{ext}");
        if (TryDeleteFile(fullPath))
            reclaimed = byteLen;

        DeleteThumbnailsForSha(normSha);
        return new VaultCleanupResult(removed, reclaimed);
    }

    public async Task<VaultCleanupResult> PruneOrphanedAssetsAsync(
        CancellationToken cancellationToken = default)
    {
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        var orphans = new List<(string Sha256, string Extension, long ByteLength)>();
        var activeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeShas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using (var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken))
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

            await using (var findCmd = conn.CreateCommand())
            {
                findCmd.Transaction = tx;
                findCmd.CommandText = """
                    SELECT v.Sha256, v.Extension, v.ByteLength
                    FROM VaultAssets v
                    WHERE v.IsStandalone = 0
                      AND NOT EXISTS (SELECT 1 FROM SessionAssetLinks l WHERE l.Sha256 = v.Sha256);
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
                {
                    var sha = r.GetString(0);
                    activeShas.Add(sha);
                    activeFiles.Add($"{sha}{r.GetString(1)}");
                }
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
            DeleteThumbnailsForSha(sha);
        }

        if (Directory.Exists(storageOptions.UploadsDirectory))
        {
            foreach (var filePath in Directory.EnumerateFiles(storageOptions.UploadsDirectory))
            {
                var name = Path.GetFileName(filePath);
                if (name.StartsWith(".tmp_", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(".opt_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (activeFiles.Contains(name)) continue;

                long len = 0;
                try { len = new FileInfo(filePath).Length; } catch { }
                if (TryDeleteFile(filePath))
                {
                    removedCount++;
                    reclaimedBytes += len;
                }
            }

            var thumbsDir = Path.Combine(storageOptions.UploadsDirectory, ".thumbs");
            if (Directory.Exists(thumbsDir))
            {
                foreach (var thumbPath in Directory.EnumerateFiles(thumbsDir))
                {
                    var thumbName = Path.GetFileName(thumbPath);
                    if (thumbName.StartsWith(".tmp_", StringComparison.OrdinalIgnoreCase)) continue;
                    int us = thumbName.IndexOf('_');
                    if (us == 64 && !activeShas.Contains(thumbName[..64]))
                        TryDeleteFile(thumbPath);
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

    public async Task<string?> GetPdfCacheKeyAsync(string sha256, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT PdfCacheKey FROM VaultAssets WHERE Sha256 = $sha LIMIT 1;";
        cmd.Parameters.AddWithValue("$sha", sha256.Trim().ToLowerInvariant());
        var val = await cmd.ExecuteScalarAsync(cancellationToken);
        return val is DBNull or null ? null : val.ToString();
    }

    public async Task SetPdfCacheKeyAsync(string sha256, string cacheKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return;
        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE VaultAssets SET PdfCacheKey = $key WHERE Sha256 = $sha;";
        cmd.Parameters.AddWithValue("$sha", sha256.Trim().ToLowerInvariant());
        cmd.Parameters.AddWithValue("$key", string.IsNullOrWhiteSpace(cacheKey) ? DBNull.Value : cacheKey.Trim());
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<Result<VaultAssetRecord>> ReplaceAssetContentAsync(
        string oldSha256,
        string replacementFilePath,
        string canonicalExtension,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(oldSha256))
            return new Error("Vault.InvalidSha", "Original asset SHA-256 is required.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(replacementFilePath) || !File.Exists(replacementFilePath))
            return new Error("Vault.FileNotFound", $"Optimized file '{replacementFilePath}' was not found.", ErrorType.NotFound);

        var normOld = oldSha256.Trim().ToLowerInvariant();
        var existing = await FindAssetBySha256Async(normOld, cancellationToken);
        if (existing is null)
            return new Error("Vault.AssetNotFound", $"Vault asset '{normOld}' was not found.", ErrorType.NotFound);

        var info = new FileInfo(replacementFilePath);
        if (info.Length == 0)
            return new Error("Vault.EmptyFile", "Optimized file is empty.", ErrorType.Validation);

        string newSha;
        await using (var fs = new FileStream(replacementFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            newSha = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, cancellationToken));

        var normExt = string.IsNullOrWhiteSpace(canonicalExtension) ? existing.Extension : canonicalExtension.Trim().ToLowerInvariant();
        if (!normExt.StartsWith('.')) normExt = "." + normExt;

        Directory.CreateDirectory(storageOptions.UploadsDirectory);
        var newVaultPath = Path.Combine(storageOptions.UploadsDirectory, $"{newSha}{normExt}");
        if (!File.Exists(newVaultPath))
            File.Move(replacementFilePath, newVaultPath);
        else
            TryDeleteFile(replacementFilePath);

        var nowIso = DateTimeOffset.UtcNow.ToString("O");
        bool extensionChanged = !string.Equals(existing.Extension, normExt, StringComparison.OrdinalIgnoreCase);
        var affectedSessionLinks = new List<(string SessionId, string OldAlias, string NewAlias)>();

        await appSettingsStore.EnsureInitializedAsync(cancellationToken);
        await using (var conn = await appSettingsStore.OpenConfiguredAppConnectionAsync(cancellationToken))
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

            await using (var insCmd = conn.CreateCommand())
            {
                insCmd.Transaction = tx;
                insCmd.CommandText = """
                    INSERT INTO VaultAssets (Sha256, Extension, MediaKind, ByteLength, CreatedAtUtc, PdfCacheKey, IsStandalone)
                    VALUES ($sha, $ext, $kind, $len, $ts, $cache, $standalone)
                    ON CONFLICT(Sha256) DO UPDATE SET
                        Extension = excluded.Extension,
                        ByteLength = excluded.ByteLength,
                        PdfCacheKey = COALESCE(VaultAssets.PdfCacheKey, excluded.PdfCacheKey),
                        IsStandalone = CASE WHEN excluded.IsStandalone = 1 THEN 1 ELSE VaultAssets.IsStandalone END;
                    """;
                insCmd.Parameters.AddWithValue("$sha", newSha);
                insCmd.Parameters.AddWithValue("$ext", normExt);
                insCmd.Parameters.AddWithValue("$kind", existing.MediaKind);
                insCmd.Parameters.AddWithValue("$len", info.Length);
                insCmd.Parameters.AddWithValue("$ts", nowIso);
                insCmd.Parameters.AddWithValue("$cache", (object?)existing.PdfCacheKey ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("$standalone", existing.IsStandalone ? 1 : 0);
                await insCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            if (!string.Equals(normOld, newSha, StringComparison.OrdinalIgnoreCase) || extensionChanged)
            {
                var existingLinks = new List<(string SessionId, string AssetAlias, string DisplayName)>();
                await using (var selLinks = conn.CreateCommand())
                {
                    selLinks.Transaction = tx;
                    selLinks.CommandText = "SELECT SessionId, AssetAlias, DisplayName FROM SessionAssetLinks WHERE Sha256 = $oldSha;";
                    selLinks.Parameters.AddWithValue("$oldSha", normOld);
                    await using var reader = await selLinks.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                        existingLinks.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                }

                foreach (var (sid, oldAlias, oldDisplay) in existingLinks)
                {
                    string newDisplay = extensionChanged
                        ? MediaFileProbe.SanitizeDisplayName(oldDisplay, normExt, existing.MediaKind)
                        : oldDisplay;
                    string candidateAlias = extensionChanged
                        ? MediaFileProbe.SanitizeDisplayName(oldAlias, normExt, existing.MediaKind)
                        : oldAlias;
                    string newAlias = extensionChanged && !string.Equals(candidateAlias, oldAlias, StringComparison.OrdinalIgnoreCase)
                        ? await ResolveUniqueAliasAsync(conn, tx, sid, candidateAlias, newSha, cancellationToken)
                        : oldAlias;

                    await using var updLink = conn.CreateCommand();
                    updLink.Transaction = tx;
                    updLink.CommandText = """
                        UPDATE SessionAssetLinks
                        SET Sha256 = $newSha, AssetAlias = $newAlias, DisplayName = $newDisplay
                        WHERE SessionId = $sid AND AssetAlias = $oldAlias;
                        """;
                    updLink.Parameters.AddWithValue("$newSha", newSha);
                    updLink.Parameters.AddWithValue("$newAlias", newAlias);
                    updLink.Parameters.AddWithValue("$newDisplay", newDisplay);
                    updLink.Parameters.AddWithValue("$sid", sid);
                    updLink.Parameters.AddWithValue("$oldAlias", oldAlias);
                    await updLink.ExecuteNonQueryAsync(cancellationToken);

                    affectedSessionLinks.Add((sid, oldAlias, newAlias));
                }

                if (!string.Equals(normOld, newSha, StringComparison.OrdinalIgnoreCase))
                {
                    await using var delOld = conn.CreateCommand();
                    delOld.Transaction = tx;
                    delOld.CommandText = "DELETE FROM VaultAssets WHERE Sha256 = $oldSha;";
                    delOld.Parameters.AddWithValue("$oldSha", normOld);
                    await delOld.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            await tx.CommitAsync(cancellationToken);
        }

        // Synchronize any copied session storage assets so sessions/<id>/assets/ stays consistent with Vault
        foreach (var (sid, oldAlias, newAlias) in affectedSessionLinks)
        {
            var sessionAssetsDir = Path.Combine(storageOptions.SessionsDirectory, sid, "assets");
            if (!Directory.Exists(sessionAssetsDir))
                continue;

            var oldAssetPath = Path.Combine(sessionAssetsDir, oldAlias);
            var newAssetPath = Path.Combine(sessionAssetsDir, newAlias);
            if (File.Exists(oldAssetPath) && File.Exists(newVaultPath))
            {
                try
                {
                    File.Copy(newVaultPath, newAssetPath, overwrite: true);
                    if (!string.Equals(oldAssetPath, newAssetPath, StringComparison.OrdinalIgnoreCase))
                        TryDeleteFile(oldAssetPath);
                }
                catch { }
            }
        }

        if (!string.Equals(normOld, newSha, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(Path.Combine(storageOptions.UploadsDirectory, $"{normOld}{existing.Extension}"));
            DeleteThumbnailsForSha(normOld);
        }

        return new VaultAssetRecord(newSha, normExt, existing.MediaKind, info.Length, DateTimeOffset.UtcNow, existing.PdfCacheKey, existing.IsStandalone);
    }

    private static async Task<Result<(string Sha256, string Extension, string MediaKind, long ByteLength)>> InspectAndHashAsync(
        string fullPath, long length, CancellationToken ct)
    {
        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var header = new byte[MediaFileProbe.HeaderProbeBytes];
        int headerRead = await MediaFileProbe.ReadHeaderBytesAsync(fs, header, ct);
        var headerSpan = header.AsSpan(0, headerRead);

        string canonicalExt;
        string mediaKind;

        if (MediaFileProbe.TryDetectPdfHeader(headerSpan))
        {
            canonicalExt = ".pdf";
            mediaKind = "pdf";
        }
        else if (MediaFileProbe.TryDetectRasterImageExtension(headerSpan, out var rasterExt))
        {
            if (!MediaFileProbe.TryValidateRasterImageFile(fullPath, rasterExt, out _, out _))
                return new Error("Vault.UnsupportedFile", $"File '{Path.GetFileName(fullPath)}' is a corrupt or truncated {rasterExt} image.", ErrorType.Validation);

            canonicalExt = rasterExt;
            mediaKind = "image";
        }
        else
        {
            var rawExt = Path.GetExtension(fullPath).ToLowerInvariant();
            if (length > MediaFileProbe.MaxMarkdownNoteBytes)
                return new Error("Vault.UnsupportedFile", $"File '{Path.GetFileName(fullPath)}' is not a supported PDF, image, or UTF-8 text/Markdown note (max 10 MB for text).", ErrorType.Validation);

            fs.Position = 0;
            var allBytes = new byte[length];
            await fs.ReadExactlyAsync(allBytes, ct);

            if (MediaFileProbe.TryDetectImageExtension(allBytes, out var imgExt))
            {
                canonicalExt = imgExt;
                mediaKind = "image";
            }
            else if (rawExt is ".md" or ".markdown" or ".txt" && MediaFileProbe.TryDecodeStrictUtf8Text(allBytes, out _))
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

    private static VaultAssetRecord ReadVaultAsset(SqliteDataReader r) => new(
        Sha256: r.GetString(0),
        Extension: r.GetString(1),
        MediaKind: r.GetString(2),
        ByteLength: r.GetInt64(3),
        CreatedAtUtc: ParseTimestamp(r.GetString(4)),
        PdfCacheKey: r.IsDBNull(5) ? null : r.GetString(5),
        IsStandalone: r.FieldCount > 6 && !r.IsDBNull(6) && r.GetInt32(6) != 0);

    private static DateTimeOffset ParseTimestamp(string raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            ? dto
            : DateTimeOffset.UtcNow;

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

    private void DeleteThumbnailsForSha(string sha256)
    {
        var thumbsDir = Path.Combine(storageOptions.UploadsDirectory, ".thumbs");
        if (!Directory.Exists(thumbsDir)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(thumbsDir, $"{sha256}_*"))
                TryDeleteFile(f);
        }
        catch { }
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
