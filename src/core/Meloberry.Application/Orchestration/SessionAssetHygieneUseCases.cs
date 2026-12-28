using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record ScanUnusedSessionAssetsCommand(
    string? SessionId = null,
    string? WorkspaceDirectory = null);

public sealed record UnusedSessionAssetDto(
    string RelativePath,
    string FullPath,
    long ByteLength,
    DateTimeOffset LastWriteTimeUtc,
    IReadOnlyList<string> CompanionPaths);

public sealed record SessionAssetHygieneReportDto(
    string? SessionId,
    string StorageDirectory,
    int TotalAssetFileCount,
    int ReferencedAssetCount,
    int UnusedAssetCount,
    long TotalAssetBytes,
    long UnusedAssetBytes,
    IReadOnlyList<UnusedSessionAssetDto> UnusedAssets);

public sealed record PruneUnusedSessionAssetsCommand(
    string? SessionId = null,
    string? WorkspaceDirectory = null,
    IReadOnlyList<string>? RelativePaths = null,
    bool PruneVaultOrphans = true,
    string Source = "cli");

public sealed record PruneUnusedSessionAssetsResponse(
    string? SessionId,
    string StorageDirectory,
    int RemovedFileCount,
    long ReclaimedBytes,
    int VaultOrphansRemoved,
    long VaultReclaimedBytes,
    IReadOnlyList<string> RemovedRelativePaths);

/// <summary>
/// Cross-domain session asset hygiene scanner that compares files under <c>&lt;session&gt;/assets/</c>
/// against all asset paths referenced by <see cref="Meloberry.Domain.ContentSpecs.Ir.StudySession"/>
/// and its <see cref="PendingSpecItem"/> rows inside <c>&lt;SessionId&gt;.db</c>, preserving companion
/// sidecar files (<c>.meta.json</c>, <c>.coords.json</c>, <c>.svg</c>, <c>.md</c>) of active images.
/// </summary>
public sealed class ScanUnusedSessionAssetsHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    ManagedSessionResolver sessionResolver,
    IWorkspaceRepository workspaceRepository)
{
    private static readonly string[] CompanionSuffixes = [".meta.json", ".coords.json", ".svg", ".md"];
    private static readonly HashSet<string> RecognizedAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"
    };

    public async Task<Result<SessionAssetHygieneReportDto>> HandleAsync(
        ScanUnusedSessionAssetsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var targetRes = await ResolveTargetDirectoryAsync(command.SessionId, command.WorkspaceDirectory, cancellationToken);
        if (!targetRes.IsSuccess) return targetRes.Error!;
        var (sessionId, storageDir) = targetRes.Value;

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Collect references from unified <SessionId>.db (StudySession + PendingSpecs)
        SessionDocumentContext? doc = !string.IsNullOrWhiteSpace(sessionId)
            ? await workspaceRepository.LoadSessionDocumentAsync(sessionId, cancellationToken)
            : await workspaceRepository.LoadSessionDocumentByDirectoryAsync(storageDir, cancellationToken);

        if (doc is not null)
        {
            foreach (var p in WorkspaceAssetCollector.CollectSessionAssets(doc.Session))
                AddNormalizedReference(referenced, p);

            CollectPendingReferencedPaths(doc.PendingSpecs, storageDir, referenced);
        }
        else
        {
            CollectSessionJsonReferencedPaths(storageDir, referenced);
        }

        // 2. Always protect placeholder.png if present
        referenced.Add("assets/placeholder.png");

        var assetsRoot = Path.Combine(storageDir, "assets");
        if (!Directory.Exists(assetsRoot))
        {
            return new SessionAssetHygieneReportDto(
                SessionId: sessionId,
                StorageDirectory: storageDir,
                TotalAssetFileCount: 0,
                ReferencedAssetCount: referenced.Count(r => !string.Equals(r, "assets/placeholder.png", StringComparison.OrdinalIgnoreCase)),
                UnusedAssetCount: 0,
                TotalAssetBytes: 0,
                UnusedAssetBytes: 0,
                UnusedAssets: []);
        }

        var allFiles = EnumerateConfinedAssetFiles(assetsRoot, storageDir)
            .Select(full =>
            {
                var rel = PathConfinement.NormalizeRelativeAssetPath(Path.GetRelativePath(storageDir, full))
                    ?? Path.GetRelativePath(storageDir, full).Replace('\\', '/');
                var info = new FileInfo(full);
                return (FullPath: Path.GetFullPath(full), RelativePath: rel, Length: info.Length, LastWriteUtc: new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
            })
            .Where(x => IsManagedAssetOrCompanion(x.RelativePath))
            .OrderBy(x => x.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Build set of base stems belonging to referenced assets so their companion sidecars are protected
        var referencedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var refPath in referenced)
        {
            if (TryGetAssetStem(refPath, out var stem))
                referencedStems.Add(stem);
        }

        var unusedPrimary = new List<(string FullPath, string RelativePath, long Length, DateTimeOffset LastWriteUtc)>();
        var unusedCompanionsByStem = new Dictionary<string, List<(string RelativePath, long Length)>>(StringComparer.OrdinalIgnoreCase);
        var primaryStemsPresent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        long totalBytes = 0;
        foreach (var f in allFiles)
            totalBytes += f.Length;

        foreach (var f in allFiles)
        {
            if (referenced.Contains(f.RelativePath))
                continue;

            bool isCompanion = TryMatchCompanionStem(f.RelativePath, out var companionStem);
            if (isCompanion && referencedStems.Contains(companionStem))
                continue;

            if (!isCompanion)
            {
                unusedPrimary.Add(f);
                if (TryGetAssetStem(f.RelativePath, out var stem))
                    primaryStemsPresent.Add(stem);
            }
            else
            {
                if (!unusedCompanionsByStem.TryGetValue(companionStem, out var list))
                {
                    list = [];
                    unusedCompanionsByStem[companionStem] = list;
                }
                list.Add((f.RelativePath, f.Length));
            }
        }

        var unusedDtos = new List<UnusedSessionAssetDto>();
        long unusedBytes = 0;

        foreach (var item in unusedPrimary)
        {
            var companions = new List<string>();
            long itemTotalBytes = item.Length;

            if (TryGetAssetStem(item.RelativePath, out var stem) &&
                unusedCompanionsByStem.TryGetValue(stem, out var compList))
            {
                foreach (var (compRel, compLen) in compList)
                {
                    companions.Add(compRel);
                    itemTotalBytes += compLen;
                }
                unusedCompanionsByStem.Remove(stem);
            }

            unusedBytes += itemTotalBytes;
            unusedDtos.Add(new UnusedSessionAssetDto(
                RelativePath: item.RelativePath,
                FullPath: item.FullPath,
                ByteLength: itemTotalBytes,
                LastWriteTimeUtc: item.LastWriteUtc,
                CompanionPaths: companions));
        }

        // Any orphaned sidecars whose primary image was already deleted also surface as unused
        foreach (var remaining in unusedCompanionsByStem.Values.SelectMany(v => v))
        {
            var full = Path.Combine(storageDir, remaining.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var lastWrite = File.Exists(full) ? new DateTimeOffset(File.GetLastWriteTimeUtc(full), TimeSpan.Zero) : DateTimeOffset.UtcNow;
            unusedBytes += remaining.Length;
            unusedDtos.Add(new UnusedSessionAssetDto(
                RelativePath: remaining.RelativePath,
                FullPath: full,
                ByteLength: remaining.Length,
                LastWriteTimeUtc: lastWrite,
                CompanionPaths: []));
        }

        unusedDtos.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));

        int usedCount = allFiles.Count - unusedDtos.Sum(u => 1 + u.CompanionPaths.Count);
        return new SessionAssetHygieneReportDto(
            SessionId: sessionId,
            StorageDirectory: storageDir,
            TotalAssetFileCount: allFiles.Count,
            ReferencedAssetCount: Math.Max(0, usedCount),
            UnusedAssetCount: unusedDtos.Count,
            TotalAssetBytes: totalBytes,
            UnusedAssetBytes: unusedBytes,
            UnusedAssets: unusedDtos);
    }

    internal async Task<Result<(string? SessionId, string StorageDirectory)>> ResolveTargetDirectoryAsync(
        string? explicitSessionId,
        string? workspaceDirectory,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(explicitSessionId))
        {
            var resolved = await sessionResolver.ResolveTargetSessionAsync(explicitSessionId, null, cancellationToken);
            if (!resolved.IsSuccess) return resolved.Error!;
            var entry = await workspaceRepository.GetCatalogEntryAsync(resolved.Value.SessionId, cancellationToken);
            if (entry is null && !File.Exists(Path.Combine(resolved.Value.StorageDirectory, $"{resolved.Value.SessionId}.db")))
                return SessionErrors.NotFound(resolved.Value.SessionId);
            return (resolved.Value.SessionId, resolved.Value.StorageDirectory);
        }

        if (!string.IsNullOrWhiteSpace(workspaceDirectory))
        {
            var fullWs = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(workspaceDirectory));
            if (!workingDirectoryProvider.DirectoryExists(fullWs))
                return new Error("Session.WorkspaceNotFound", $"Workspace '{fullWs}' does not exist.", ErrorType.NotFound);

            var dirName = Path.GetFileName(fullWs);
            string? inferredSessionId = null;
            if (!string.IsNullOrWhiteSpace(dirName))
            {
                var entry = await workspaceRepository.GetCatalogEntryAsync(dirName, cancellationToken);
                if (entry is not null) inferredSessionId = entry.Id;
            }
            return (inferredSessionId, fullWs);
        }

        var autoResolved = await sessionResolver.ResolveTargetSessionAsync(null, null, cancellationToken);
        if (autoResolved.IsSuccess)
        {
            var entry = await workspaceRepository.GetCatalogEntryAsync(autoResolved.Value.SessionId, cancellationToken);
            if (entry is null && !File.Exists(Path.Combine(autoResolved.Value.StorageDirectory, $"{autoResolved.Value.SessionId}.db")))
                return SessionErrors.NotFound(autoResolved.Value.SessionId);
            return (autoResolved.Value.SessionId, autoResolved.Value.StorageDirectory);
        }

        return new Error(
            "Session.TargetRequired",
            "No target session or workspace could be resolved from the current directory. Pass a Session ID or run inside a linked workbench containing '.meloberry-session'.",
            ErrorType.Validation,
            Hint: "Pass '<SessionId>' or '--workspace <dir>'.");
    }

    private static void CollectPendingReferencedPaths(
        IReadOnlyList<PendingSpecItem> pendingSpecs,
        string storageDirectory,
        HashSet<string> referenced)
    {
        var collected = new List<string>();
        foreach (var spec in pendingSpecs)
        {
            if (!string.IsNullOrWhiteSpace(spec.BodyFile))
            {
                AddNormalizedReference(referenced, spec.BodyFile);
                if (PathConfinement.TryResolveInside(storageDirectory, spec.BodyFile, out var bodyFullPath) &&
                    File.Exists(bodyFullPath))
                {
                    try
                    {
                        var bodyText = File.ReadAllText(bodyFullPath);
                        collected.Clear();
                        MarkdownAssetReferenceExtractor.ExtractAssetPaths(bodyText, collected);
                        foreach (var p in collected)
                            AddNormalizedReference(referenced, p);
                    }
                    catch { }
                }
            }

            if (!string.IsNullOrWhiteSpace(spec.RawDataJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(spec.RawDataJson);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        collected.Clear();
                        MarkdownAssetReferenceExtractor.ExtractAssetPathsFromJsonElement(doc.RootElement, collected, includeUnprefixedImageFields: true);
                        foreach (var p in collected)
                            AddNormalizedReference(referenced, p);
                    }
                }
                catch { }
            }
        }
    }

    private static void CollectSessionJsonReferencedPaths(string storageDirectory, HashSet<string> referenced)
    {
        var sessionJsonPath = Path.Combine(storageDirectory, "session.json");
        if (!File.Exists(sessionJsonPath))
            return;

        try
        {
            var rawJson = File.ReadAllText(sessionJsonPath);
            using var jsonDoc = JsonDocument.Parse(rawJson);
            var collected = new List<string>();
            MarkdownAssetReferenceExtractor.ExtractAssetPathsFromJsonElement(
                jsonDoc.RootElement,
                collected,
                includeUnprefixedImageFields: true);
            foreach (var p in collected)
                AddNormalizedReference(referenced, p);

            var bodyFiles = new List<string>();
            CollectBodyFileProperties(jsonDoc.RootElement, bodyFiles);
            foreach (var bodyFile in bodyFiles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                AddNormalizedReference(referenced, bodyFile);
                if (PathConfinement.TryResolveInside(storageDirectory, bodyFile, out var bodyFullPath) &&
                    File.Exists(bodyFullPath))
                {
                    try
                    {
                        var bodyText = File.ReadAllText(bodyFullPath);
                        collected.Clear();
                        MarkdownAssetReferenceExtractor.ExtractAssetPaths(bodyText, collected);
                        foreach (var p in collected)
                            AddNormalizedReference(referenced, p);
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    private static void CollectBodyFileProperties(JsonElement element, List<string> bodyFiles)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "bodyFile", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            bodyFiles.Add(val.Trim());
                    }
                    else if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        CollectBodyFileProperties(prop.Value, bodyFiles);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    CollectBodyFileProperties(item, bodyFiles);
                break;
        }
    }

    private static void AddNormalizedReference(HashSet<string> referenced, string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return;
        var norm = PathConfinement.NormalizeRelativeAssetPath(rawPath);
        if (!string.IsNullOrWhiteSpace(norm))
            referenced.Add(norm);
    }

    internal static IEnumerable<string> EnumerateConfinedAssetFiles(string assetsRoot, string storageDir)
    {
        if (!Directory.Exists(assetsRoot))
            yield break;

        if (IsReparsePoint(assetsRoot) || !PathConfinement.TryResolveInside(storageDir, "assets", out var confinedAssetsRoot))
            yield break;

        var pendingDirs = new Stack<string>();
        pendingDirs.Push(confinedAssetsRoot);

        while (pendingDirs.Count > 0)
        {
            var currentDir = pendingDirs.Pop();

            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(currentDir); }
            catch { continue; }

            foreach (var file in files)
            {
                if (IsReparsePoint(file))
                    continue;
                if (!PathConfinement.TryResolveInsideAllowingAbsolute(confinedAssetsRoot, file, out var safeFile))
                    continue;
                yield return safeFile;
            }

            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(currentDir); }
            catch { continue; }

            foreach (var subDir in subDirs)
            {
                if (IsReparsePoint(subDir))
                    continue;
                if (!PathConfinement.TryResolveInsideAllowingAbsolute(confinedAssetsRoot, subDir, out var safeSubDir))
                    continue;
                pendingDirs.Push(safeSubDir);
            }
        }
    }

    internal static IReadOnlyList<string> EnumerateConfinedSubdirectories(string assetsRoot, string storageDir)
    {
        var result = new List<string>();
        if (!Directory.Exists(assetsRoot))
            return result;

        if (IsReparsePoint(assetsRoot) || !PathConfinement.TryResolveInside(storageDir, "assets", out var confinedAssetsRoot))
            return result;

        var pendingDirs = new Stack<string>();
        pendingDirs.Push(confinedAssetsRoot);

        while (pendingDirs.Count > 0)
        {
            var currentDir = pendingDirs.Pop();
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(currentDir); }
            catch { continue; }

            foreach (var subDir in subDirs)
            {
                if (IsReparsePoint(subDir))
                    continue;
                if (!PathConfinement.TryResolveInsideAllowingAbsolute(confinedAssetsRoot, subDir, out var safeSubDir))
                    continue;
                result.Add(safeSubDir);
                pendingDirs.Push(safeSubDir);
            }
        }

        return result;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static bool IsManagedAssetOrCompanion(string relativePath)
    {
        var ext = Path.GetExtension(relativePath);
        if (RecognizedAssetExtensions.Contains(ext))
            return true;

        return TryMatchCompanionStem(relativePath, out _);
    }

    private static bool TryMatchCompanionStem(string relativePath, out string stem)
    {
        foreach (var suffix in CompanionSuffixes)
        {
            if (relativePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && relativePath.Length > suffix.Length)
            {
                stem = relativePath[..^suffix.Length];
                return true;
            }
        }
        stem = string.Empty;
        return false;
    }

    private static bool TryGetAssetStem(string relativePath, out string stem)
    {
        if (TryMatchCompanionStem(relativePath, out stem))
            return true;
        var ext = Path.GetExtension(relativePath);
        if (string.IsNullOrEmpty(ext))
        {
            stem = relativePath;
            return true;
        }
        stem = relativePath[..^ext.Length];
        return !string.IsNullOrWhiteSpace(stem);
    }
}

public sealed class PruneUnusedSessionAssetsHandler(
    ScanUnusedSessionAssetsHandler scanHandler,
    IUploadVaultStore? uploadVaultStore = null,
    IChainTransactionManager? transactionManager = null)
{
    public async Task<Result<PruneUnusedSessionAssetsResponse>> HandleAsync(
        PruneUnusedSessionAssetsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var scanRes = await scanHandler.HandleAsync(
            new ScanUnusedSessionAssetsCommand(command.SessionId, command.WorkspaceDirectory),
            cancellationToken);
        if (!scanRes.IsSuccess) return scanRes.Error!;

        var report = scanRes.Value;
        HashSet<string>? selectedSet = command.RelativePaths is { Count: > 0 }
            ? command.RelativePaths
                .Select(PathConfinement.NormalizeRelativeAssetPath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        var targets = selectedSet is null
            ? report.UnusedAssets
            : report.UnusedAssets.Where(u => selectedSet.Contains(u.RelativePath)).ToList();

        if (targets.Count == 0)
        {
            int orphanCount = 0;
            long orphanBytes = 0;
            if (command.PruneVaultOrphans && uploadVaultStore is not null)
            {
                var cleanup = await uploadVaultStore.PruneOrphanedAssetsAsync(cancellationToken);
                orphanCount = cleanup.RemovedAssetCount;
                orphanBytes = cleanup.ReclaimedBytes;
            }

            return new PruneUnusedSessionAssetsResponse(
                SessionId: report.SessionId,
                StorageDirectory: report.StorageDirectory,
                RemovedFileCount: 0,
                ReclaimedBytes: 0,
                VaultOrphansRemoved: orphanCount,
                VaultReclaimedBytes: orphanBytes,
                RemovedRelativePaths: []);
        }

        using var tx = transactionManager?.Begin();
        transactionManager?.NotifyWorkspaceMutating(report.StorageDirectory);

        var removedPaths = new List<string>();
        long reclaimedBytes = 0;

        foreach (var item in targets)
        {
            var filesToRemove = new List<string> { item.RelativePath };
            filesToRemove.AddRange(item.CompanionPaths);

            foreach (var rel in filesToRemove)
            {
                if (!PathConfinement.TryResolveInside(report.StorageDirectory, rel, out var fullPath))
                    continue;
                if (!File.Exists(fullPath))
                    continue;

                long len = new FileInfo(fullPath).Length;
                transactionManager?.BackupFileForRollback(fullPath);
                File.Delete(fullPath);
                removedPaths.Add(rel);
                reclaimedBytes += len;

                // Unlink corresponding role='asset' Vault entry if this file matches a session alias
                if (uploadVaultStore is not null && !string.IsNullOrWhiteSpace(report.SessionId))
                {
                    var fileName = Path.GetFileName(rel);
                    await uploadVaultStore.UnlinkSessionAssetAsync(report.SessionId, fileName, pruneOrphans: false, cancellationToken);
                }
            }
        }

        // Remove any empty nested subdirectories under assets/ (skipping reparse points)
        var assetsRoot = Path.Combine(report.StorageDirectory, "assets");
        if (Directory.Exists(assetsRoot))
        {
            foreach (var subDir in ScanUnusedSessionAssetsHandler.EnumerateConfinedSubdirectories(assetsRoot, report.StorageDirectory)
                         .OrderByDescending(d => d.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(subDir).Any())
                        Directory.Delete(subDir, recursive: false);
                }
                catch { }
            }
        }

        tx?.Commit();

        int vaultOrphansRemoved = 0;
        long vaultReclaimed = 0;
        if (command.PruneVaultOrphans && uploadVaultStore is not null)
        {
            var cleanup = await uploadVaultStore.PruneOrphanedAssetsAsync(cancellationToken);
            vaultOrphansRemoved = cleanup.RemovedAssetCount;
            vaultReclaimed = cleanup.ReclaimedBytes;
        }

        return new PruneUnusedSessionAssetsResponse(
            SessionId: report.SessionId,
            StorageDirectory: report.StorageDirectory,
            RemovedFileCount: removedPaths.Count,
            ReclaimedBytes: reclaimedBytes,
            VaultOrphansRemoved: vaultOrphansRemoved,
            VaultReclaimedBytes: vaultReclaimed,
            RemovedRelativePaths: removedPaths);
    }
}
