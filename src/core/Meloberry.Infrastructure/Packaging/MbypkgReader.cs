using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Packaging;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Media;

namespace Meloberry.Infrastructure.Packaging;

internal static class MbypkgReader
{
    private const long MaxEntryBytes = 50L * 1024 * 1024;
    private const long MaxTotalBytes = 250L * 1024 * 1024;
    private const long MaxCoverThumbnailBytes = 2L * 1024 * 1024;
    private const int MaxArchiveEntries = 1000;
    private const string SupportedImportPackageVersion = "0.0";

    private sealed record ValidatedPackageManifest(
        PackageManifest Manifest,
        string Kind,
        string TargetPlatform,
        PackagePreviewMetadata Preview,
        IReadOnlyList<PackageSessionEntryInfo> Sessions,
        bool HasLayouts,
        long BytesRead);

    private sealed record IntegrityCheckOutcome(
        bool Verified,
        string Status,
        string? ErrorMessage,
        long BytesRead,
        Dictionary<string, ZipArchiveEntry> EntriesByNormalizedPath);

    private sealed record ValidatedSessionPayload(
        PackageSessionEntryInfo Entry,
        SessionPackageDto Dto);

    private sealed record ValidatedPackagePayload(
        ValidatedPackageManifest Manifest,
        Dictionary<string, LayoutProfile>? ValidatedLayouts,
        IReadOnlyList<ValidatedSessionPayload> Sessions,
        Dictionary<string, ZipArchiveEntry> EntriesByNormalizedPath,
        long TotalBytesRead);

    private static bool TryOpenPackageArchive(string? packagePath, out ZipArchive? archive, out Error? error)
    {
        archive = null;
        error = null;
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            error = new Error("Package.NotFound", $"Package '{packagePath}' was not found.", ErrorType.NotFound);
            return false;
        }

        if (Directory.Exists(packagePath))
        {
            error = new Error("Package.Invalid", $"Expected a .mbypkg file path, but '{packagePath}' is a directory.", ErrorType.Validation);
            return false;
        }

        if (!File.Exists(packagePath))
        {
            error = new Error("Package.NotFound", $"Package '{packagePath}' was not found.", ErrorType.NotFound);
            return false;
        }

        try
        {
            archive = ZipFile.OpenRead(packagePath);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            error = new Error("Package.Invalid", $"Package '{packagePath}' is not a valid .mbypkg archive: {ex.Message}", ErrorType.Validation);
            return false;
        }
    }

    private static bool TryPrepareDestinationDirectory(string directoryPath, out string fullDirectoryPath, out Error? error)
    {
        fullDirectoryPath = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            error = new Error("Package.InvalidDestination", "Destination directory cannot be empty.", ErrorType.Validation);
            return false;
        }

        fullDirectoryPath = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (File.Exists(fullDirectoryPath))
        {
            error = new Error("Package.InvalidDestination", $"Destination path '{directoryPath}' is an existing file, not a directory.", ErrorType.Validation);
            return false;
        }

        try
        {
            Directory.CreateDirectory(fullDirectoryPath);
            return true;
        }
        catch (IOException ex)
        {
            error = new Error("Package.InvalidDestination", $"Cannot create destination directory '{directoryPath}': {ex.Message}", ErrorType.Validation);
            return false;
        }
    }

    public static async Task<Result<PackageInspectionResult>> InspectPackageAsync(
        string packagePath,
        bool includeCoverThumbnail,
        bool checkConflicts,
        string? destinationDirectory,
        IPackageWorkspaceStore workspaceStore,
        CancellationToken cancellationToken)
    {
        if (!TryOpenPackageArchive(packagePath, out var archive, out var openErr))
            return openErr!;
        using var ownedArchive = archive!;
        var manifestRes = await ReadAndValidateManifestAsync(ownedArchive, cancellationToken);
        if (!manifestRes.IsSuccess) return manifestRes.Error!;
        var vm = manifestRes.Value;

        var integrityRes = await VerifyArchiveIntegrityAsync(ownedArchive, vm.Manifest, vm.BytesRead, cancellationToken);
        if (!integrityRes.IsSuccess) return integrityRes.Error!;
        var integrity = integrityRes.Value;

        if (integrity.Verified &&
            integrity.EntriesByNormalizedPath.TryGetValue("layouts.json", out var layoutsEntry))
        {
            var layoutsRes = await ValidateLayoutsEntryAsync(layoutsEntry, vm.BytesRead, cancellationToken);
            if (!layoutsRes.IsSuccess) return layoutsRes.Error!;
        }

        string? coverDataUri = null;
        if (includeCoverThumbnail &&
            integrity.Verified &&
            !string.IsNullOrWhiteSpace(vm.Preview.CoverImagePath) &&
            integrity.EntriesByNormalizedPath.TryGetValue(NormalizeEntryPath(vm.Preview.CoverImagePath), out var coverEntry) &&
            coverEntry.Length is > 0 and <= MaxCoverThumbnailBytes)
        {
            var coverBytesRes = await ReadEntryBytesBoundedAsync(coverEntry, 0, cancellationToken);
            if (coverBytesRes.IsSuccess &&
                coverBytesRes.Value.Length <= MaxCoverThumbnailBytes &&
                FileContentInspector.TryDetectImageExtension(coverBytesRes.Value, out var ext))
            {
                var mime = ext.ToLowerInvariant() switch
                {
                    ".png" => "image/png",
                    ".jpg" or ".jpeg" => "image/jpeg",
                    ".gif" => "image/gif",
                    ".webp" => "image/webp",
                    ".bmp" => "image/bmp",
                    ".svg" => "image/svg+xml",
                    _ => "application/octet-stream"
                };
                coverDataUri = $"data:{mime};base64,{Convert.ToBase64String(coverBytesRes.Value)}";
            }
        }

        List<string>? conflictingIds = null;
        if (checkConflicts)
        {
            conflictingIds = await DetectConflictingSessionIdsAsync(vm.Sessions, destinationDirectory, workspaceStore, cancellationToken);
        }

        var assets = vm.Manifest.Assets ?? [];
        return new PackageInspectionResult(
            PackageVersion: vm.Manifest.PackageVersion,
            Kind: vm.Kind,
            Id: vm.Manifest.Id,
            ExportedAtUtc: vm.Manifest.ExportedAtUtc,
            TargetPlatform: vm.TargetPlatform,
            AssetCount: assets.Count,
            IncludedLayout: vm.HasLayouts,
            Assets: assets,
            Preview: vm.Preview,
            Sessions: vm.Sessions,
            IntegrityVerified: integrity.Verified,
            IntegrityStatus: integrity.Status,
            IntegrityError: integrity.ErrorMessage,
            CoverThumbnailDataUri: coverDataUri,
            ConflictingSessionIds: conflictingIds);
    }

    public static async Task<Result<UnpackedPackageResult>> UnpackPackageAsync(
        string packagePath,
        string targetDirectory,
        CancellationToken cancellationToken,
        bool rejectCoursePack = false)
    {
        if (!TryOpenPackageArchive(packagePath, out var archive, out var openErr))
            return openErr!;
        using var ownedArchive = archive!;

        var payloadRes = await ReadAndVerifyPackagePayloadAsync(ownedArchive, cancellationToken);
        if (!payloadRes.IsSuccess) return payloadRes.Error!;
        var payload = payloadRes.Value;
        bool isCourse = string.Equals(payload.Manifest.Kind, "course", StringComparison.OrdinalIgnoreCase);

        if (rejectCoursePack && isCourse)
        {
            return new Error(
                "Package.CoursePackUnsupportedForSingleEdit",
                $"Course pack '{payload.Manifest.Manifest.Id}' contains {payload.Sessions.Count} session(s) and cannot be opened as a single editable draft workspace.",
                ErrorType.Validation,
                Hint: "Import the course pack via 'mby pkg import <file.mbypkg>' and open individual sessions for editing.");
        }

        if (!TryPrepareDestinationDirectory(targetDirectory, out var fullTargetDir, out var destErr))
            return destErr!;

        var stagingRoot = Path.Combine(fullTargetDir, $".unpack_staging_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingRoot);

        try
        {
            var unpackedSessions = new List<UnpackedSessionEntry>(payload.Sessions.Count);
            int totalAssets = 0;
            long runningBytes = payload.TotalBytesRead;

            foreach (var sessionPayload in payload.Sessions)
            {
                string sessionDestDir;
                if (isCourse)
                {
                    if (!PathConfinement.TryResolveInside(fullTargetDir, sessionPayload.Entry.Id, out sessionDestDir))
                        return new Error("Package.InvalidManifest", $"Session ID '{sessionPayload.Entry.Id}' escapes target directory.", ErrorType.Validation);
                }
                else
                {
                    sessionDestDir = fullTargetDir;
                }

                var sessionRes = RehydrateSessionSafe(sessionPayload.Dto, sessionDestDir);
                if (!sessionRes.IsSuccess) return sessionRes.Error!;

                var sessionStageDir = Path.Combine(stagingRoot, sessionPayload.Entry.Id);
                var sessionStageAssets = Path.Combine(sessionStageDir, "assets");
                Directory.CreateDirectory(sessionStageAssets);

                var extractRes = await ExtractVerifiedAssetsForPrefixAsync(
                    payload.EntriesByNormalizedPath,
                    sessionPayload.Entry.AssetPrefix,
                    sessionStageDir,
                    sessionStageAssets,
                    runningBytes,
                    cancellationToken);
                if (!extractRes.IsSuccess) return extractRes.Error!;
                runningBytes = extractRes.Value.TotalBytesRead;

                if (extractRes.Value.ExtractedCount > 0)
                {
                    Directory.CreateDirectory(sessionDestDir);
                    MoveStagedAssetsIntoTarget(sessionStageAssets, Path.Combine(sessionDestDir, "assets"), cleanExisting: false);
                }

                totalAssets += extractRes.Value.ExtractedCount;
                unpackedSessions.Add(new UnpackedSessionEntry(sessionRes.Value, sessionDestDir, extractRes.Value.ExtractedCount));
            }

            return new UnpackedPackageResult(
                Session: unpackedSessions[0].Session,
                StorageDirectory: unpackedSessions[0].StorageDirectory,
                TargetPlatform: payload.Manifest.TargetPlatform,
                IncludedLayout: payload.Manifest.HasLayouts,
                ImportedLayouts: payload.ValidatedLayouts,
                ExtractedAssetCount: totalAssets,
                Kind: payload.Manifest.Kind,
                PackageId: payload.Manifest.Manifest.Id,
                Sessions: unpackedSessions);
        }
        finally
        {
            if (Directory.Exists(stagingRoot))
                try { Directory.Delete(stagingRoot, recursive: true); } catch { }
        }
    }

    public static async Task<Result<PackageImportResult>> ImportPackageAsync(
        string packagePath,
        string destinationDirectory,
        bool applyGlobalLayouts,
        PackageConflictPolicy conflictPolicy,
        IPackageWorkspaceStore workspaceStore,
        ILayoutRepository layoutRepository,
        IIdGenerator idGenerator,
        ChainTransactionManager? transactionManager,
        CancellationToken cancellationToken)
    {
        if (!TryOpenPackageArchive(packagePath, out var archive, out var openErr))
            return openErr!;
        using var ownedArchive = archive!;

        if (!TryPrepareDestinationDirectory(destinationDirectory, out var destRootFull, out var destErr))
            return destErr!;

        var payloadRes = await ReadAndVerifyPackagePayloadAsync(ownedArchive, cancellationToken);
        if (!payloadRes.IsSuccess) return payloadRes.Error!;
        var payload = payloadRes.Value;

        var conflicts = await DetectConflictingSessionIdsAsync(payload.Manifest.Sessions, destRootFull, workspaceStore, cancellationToken);
        if (conflicts.Count > 0 && conflictPolicy == PackageConflictPolicy.Fail)
        {
            var conflictList = string.Join(", ", conflicts);
            return new Error(
                "Package.TargetExists",
                $"Import conflict: session(s) already exist ({conflictList}).",
                ErrorType.Conflict,
                Hint: "Pass --copy to import with fresh session IDs (preserving internal links) or --overwrite to atomically replace existing session(s).");
        }

        // Build session target plan (IDs, remap table, target directories)
        var idRemap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var targetPlans = new List<(ValidatedSessionPayload Payload, string EffectiveId, string TargetDir, bool IsOverwrite)>(payload.Sessions.Count);

        if (conflictPolicy == PackageConflictPolicy.Copy)
        {
            foreach (var sp in payload.Sessions)
            {
                string freshId;
                do
                {
                    freshId = idGenerator.NewSessionId();
                }
                while (Directory.Exists(Path.Combine(destRootFull, freshId)) ||
                       await workspaceStore.SessionExistsAsync(freshId, cancellationToken) ||
                       idRemap.Values.Contains(freshId, StringComparer.OrdinalIgnoreCase));

                idRemap[sp.Entry.Id] = freshId;
            }
        }

        foreach (var sp in payload.Sessions)
        {
            var effectiveId = conflictPolicy == PackageConflictPolicy.Copy
                ? idRemap[sp.Entry.Id]
                : sp.Entry.Id;

            if (!IsSafeSingleSegmentId(effectiveId))
                return new Error("Package.InvalidManifest", $"Unsafe workspace ID: '{effectiveId}'.", ErrorType.Validation);

            string targetStorageDir;
            bool isOverwrite = false;
            if (conflictPolicy == PackageConflictPolicy.Overwrite)
            {
                var existingDir = await workspaceStore.GetSessionStorageDirectoryAsync(effectiveId, cancellationToken);
                if (!string.IsNullOrWhiteSpace(existingDir))
                {
                    targetStorageDir = Path.GetFullPath(existingDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    isOverwrite = true;
                }
                else
                {
                    if (!PathConfinement.TryResolveInside(destRootFull, effectiveId, out targetStorageDir))
                        return new Error("Package.InvalidManifest", $"Workspace ID '{effectiveId}' escapes destination directory.", ErrorType.Validation);
                    isOverwrite = Directory.Exists(targetStorageDir);
                }
            }
            else
            {
                if (!PathConfinement.TryResolveInside(destRootFull, effectiveId, out targetStorageDir))
                    return new Error("Package.InvalidManifest", $"Workspace ID '{effectiveId}' escapes destination directory.", ErrorType.Validation);
                if (Directory.GetParent(targetStorageDir)?.FullName.Equals(destRootFull, StringComparison.OrdinalIgnoreCase) != true)
                    return new Error("Package.InvalidManifest", $"Workspace ID '{effectiveId}' escapes destination directory.", ErrorType.Validation);
                if (Directory.Exists(targetStorageDir))
                    return new Error("Package.TargetExists", $"Destination workspace '{targetStorageDir}' already exists.", ErrorType.Conflict);
            }

            targetPlans.Add((sp, effectiveId, targetStorageDir, isOverwrite));
        }

        // Rehydrate all sessions (applying cross-session link rewrites if Copy policy)
        var rehydratedPlans = new List<(StudySession Session, string TargetDir, string AssetPrefix, bool IsOverwrite)>(targetPlans.Count);
        foreach (var plan in targetPlans)
        {
            var dto = conflictPolicy == PackageConflictPolicy.Copy
                ? MbypkgLinkRewriter.RewriteSessionDto(plan.Payload.Dto, plan.EffectiveId, idRemap)
                : plan.Payload.Dto;

            var sessionRes = RehydrateSessionSafe(dto, plan.TargetDir);
            if (!sessionRes.IsSuccess) return sessionRes.Error!;
            rehydratedPlans.Add((sessionRes.Value, plan.TargetDir, plan.Payload.Entry.AssetPrefix, plan.IsOverwrite));
        }

        // Stage & verify all image assets before mutating target directories or database
        var stagingRoot = Path.Combine(destRootFull, $".import_staging_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingRoot);

        var createdNewTargetDirs = new List<string>();
        try
        {
            var stagedPerSession = new List<(StudySession Session, string TargetDir, string StageDir, string StageAssetsDir, bool IsOverwrite)>(rehydratedPlans.Count);
            long runningBytes = payload.TotalBytesRead;

            foreach (var rp in rehydratedPlans)
            {
                var sessionStageDir = Path.Combine(stagingRoot, rp.Session.Id);
                var sessionStageAssets = Path.Combine(sessionStageDir, "assets");
                Directory.CreateDirectory(sessionStageAssets);

                var assetsRes = await ExtractVerifiedAssetsForPrefixAsync(
                    payload.EntriesByNormalizedPath,
                    rp.AssetPrefix,
                    sessionStageDir,
                    sessionStageAssets,
                    runningBytes,
                    cancellationToken);
                if (!assetsRes.IsSuccess) return assetsRes.Error!;
                runningBytes = assetsRes.Value.TotalBytesRead;

                stagedPerSession.Add((rp.Session, rp.TargetDir, sessionStageDir, sessionStageAssets, rp.IsOverwrite));
            }

            // Commit atomically under ChainTransactionManager when overwriting or importing multi-session packs
            using var txScope = transactionManager?.Begin();
            var importedInfos = new List<ImportedWorkspaceInfo>(stagedPerSession.Count);

            foreach (var item in stagedPerSession)
            {
                if (item.IsOverwrite)
                {
                    transactionManager?.NotifyWorkspaceMutating(item.TargetDir);
                    transactionManager?.NotifyOutputDirectoryMutating(item.TargetDir);
                    SqlitePoolCleaner.ClearPoolsInDirectory(item.TargetDir);
                    Directory.CreateDirectory(item.TargetDir);
                    MoveStagedAssetsIntoTarget(item.StageAssetsDir, Path.Combine(item.TargetDir, "assets"), cleanExisting: true);
                }
                else
                {
                    if (Directory.Exists(item.TargetDir))
                        return new Error("Package.TargetExists", $"Destination workspace '{item.TargetDir}' already exists.", ErrorType.Conflict);

                    transactionManager?.NotifyWorkspaceMutating(item.TargetDir);
                    Directory.Move(item.StageDir, item.TargetDir);
                    createdNewTargetDirs.Add(item.TargetDir);
                }

                await workspaceStore.CreateSessionAsync(item.Session, cancellationToken);
                importedInfos.Add(new ImportedWorkspaceInfo(
                    item.Session.Id,
                    "session",
                    "session",
                    item.TargetDir,
                    item.Session.Components.Count));
            }

            if (applyGlobalLayouts && payload.ValidatedLayouts is { Count: > 0 })
            {
                var existingProfiles = new Dictionary<string, LayoutProfile>(
                    await layoutRepository.GetAllProfilesAsync(cancellationToken),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var (target, importedProfile) in payload.ValidatedLayouts)
                    existingProfiles[target] = importedProfile;

                await layoutRepository.SaveProfilesAsync(existingProfiles.Values.ToList(), cancellationToken);
            }

            txScope?.Commit();

            return new PackageImportResult(
                Workspace: importedInfos[0],
                TargetPlatform: payload.Manifest.TargetPlatform,
                IncludedLayout: payload.Manifest.HasLayouts,
                ImportedLayouts: payload.ValidatedLayouts,
                Kind: payload.Manifest.Kind,
                PackageId: payload.Manifest.Manifest.Id,
                Sessions: importedInfos,
                IdRemap: idRemap.Count > 0 ? idRemap : null);
        }
        catch
        {
            if (transactionManager is null)
            {
                foreach (var dir in createdNewTargetDirs)
                {
                    if (Directory.Exists(dir))
                        try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }
            throw;
        }
        finally
        {
            if (Directory.Exists(stagingRoot))
                try { Directory.Delete(stagingRoot, recursive: true); } catch { }
        }
    }

    private static async Task<List<string>> DetectConflictingSessionIdsAsync(
        IReadOnlyList<PackageSessionEntryInfo> sessions,
        string? destinationDirectory,
        IPackageWorkspaceStore workspaceStore,
        CancellationToken cancellationToken)
    {
        var conflicts = new List<string>();
        var destRoot = string.IsNullOrWhiteSpace(destinationDirectory)
            ? null
            : Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (var s in sessions)
        {
            bool existsInStore = await workspaceStore.SessionExistsAsync(s.Id, cancellationToken);
            bool existsOnDisk = destRoot is not null &&
                                PathConfinement.TryResolveInside(destRoot, s.Id, out var candidateDir) &&
                                Directory.Exists(candidateDir);
            if (existsInStore || existsOnDisk)
                conflicts.Add(s.Id);
        }

        return conflicts;
    }

    private static void MoveStagedAssetsIntoTarget(string stageAssetsDir, string targetAssetsDir, bool cleanExisting)
    {
        if (cleanExisting && Directory.Exists(targetAssetsDir))
            Directory.Delete(targetAssetsDir, recursive: true);

        if (!Directory.Exists(stageAssetsDir))
            return;

        Directory.CreateDirectory(targetAssetsDir);
        foreach (var srcFile in Directory.EnumerateFiles(stageAssetsDir, "*", SearchOption.AllDirectories))
        {
            var relPath = Path.GetRelativePath(stageAssetsDir, srcFile);
            var destFile = Path.Combine(targetAssetsDir, relPath);
            var destParent = Path.GetDirectoryName(destFile);
            if (!string.IsNullOrEmpty(destParent))
                Directory.CreateDirectory(destParent);
            File.Move(srcFile, destFile, overwrite: true);
        }
    }

    private static async Task<Result<ValidatedPackageManifest>> ReadAndValidateManifestAsync(
        ZipArchive archive,
        CancellationToken cancellationToken)
    {
        var manifestEntry = archive.GetEntry("manifest.json");
        if (manifestEntry is null)
            return new Error("Package.Invalid", "Invalid .mbypkg archive: missing manifest.json.", ErrorType.Validation);

        var manifestRes = await ReadBoundedJsonAsync<PackageManifest>(manifestEntry, "manifest.json", "Package.InvalidManifest", 0, cancellationToken);
        if (!manifestRes.IsSuccess) return manifestRes.Error!;
        var manifest = manifestRes.Value.Data;

        if (string.IsNullOrWhiteSpace(manifest.PackageVersion) || !string.Equals(manifest.PackageVersion.Trim(), SupportedImportPackageVersion, StringComparison.Ordinal))
            return new Error(
                "Package.UnsupportedVersion",
                $"Unsupported .mbypkg packageVersion '{manifest.PackageVersion ?? "<missing>"}'. Supported version: {SupportedImportPackageVersion}.",
                ErrorType.Validation,
                Hint: "Import a v0 (.mbypkg packageVersion 0.0) archive, or update mby.");

        if (string.IsNullOrWhiteSpace(manifest.TargetPlatform))
            return new Error("Package.InvalidManifest", "Package manifest.json is missing required 'targetPlatform'.", ErrorType.Validation);
        var targetPlatform = manifest.TargetPlatform.Trim().ToLowerInvariant();
        if (targetPlatform is not ("desktop" or "android"))
            return new Error("Package.InvalidManifest", $"Unsupported targetPlatform '{manifest.TargetPlatform}' in manifest.json. Use 'desktop' or 'android'.", ErrorType.Validation);

        if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Kind))
            return new Error("Package.InvalidManifest", "Package manifest.json is corrupted.", ErrorType.Validation);
        if (!IsSafeSingleSegmentId(manifest.Id))
            return new Error("Package.InvalidManifest", $"Unsafe workspace ID in manifest.json: '{manifest.Id}'.", ErrorType.Validation);

        var kind = manifest.Kind.Trim().ToLowerInvariant();
        if (kind is not ("session" or "course"))
            return new Error("Package.InvalidManifest", $"Unsupported package kind '{manifest.Kind}'. Expected 'session' or 'course'.", ErrorType.Validation);

        if (manifest.Sessions is not { Count: > 0 })
            return new Error("Package.InvalidManifest", "Package manifest.json is missing required 'sessions' entries.", ErrorType.Validation);

        if (kind == "session" && manifest.Sessions.Count != 1)
            return new Error("Package.InvalidManifest", "Single-session package manifest must declare exactly one session entry.", ErrorType.Validation);

        var sessions = new List<PackageSessionEntryInfo>(manifest.Sessions.Count);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in manifest.Sessions)
        {
            if (s is null || !IsSafeSingleSegmentId(s.Id))
                return new Error("Package.InvalidManifest", $"Invalid session entry ID '{s?.Id}' in manifest.json.", ErrorType.Validation);
            if (!seenIds.Add(s.Id))
                return new Error("Package.InvalidManifest", $"Duplicate session ID '{s.Id}' in manifest.json.", ErrorType.Validation);
            if (string.IsNullOrWhiteSpace(s.EntryPath) || !IsSafeArchiveRelativePath(s.EntryPath))
                return new Error("Package.InvalidManifest", $"Unsafe session entryPath '{s.EntryPath}' in manifest.json.", ErrorType.Validation);
            if (string.IsNullOrWhiteSpace(s.AssetPrefix) || !IsSafeArchiveRelativePath(s.AssetPrefix.TrimEnd('/')))
                return new Error("Package.InvalidManifest", $"Unsafe session assetPrefix '{s.AssetPrefix}' in manifest.json.", ErrorType.Validation);
            if (kind == "session" && !string.Equals(s.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
                return new Error("Package.InvalidManifest", $"Session entry ID '{s.Id}' must match manifest ID '{manifest.Id}'.", ErrorType.Validation);

            var normAssetPrefix = NormalizeEntryPath(s.AssetPrefix).TrimEnd('/') + "/";
            sessions.Add(new PackageSessionEntryInfo(
                s.Id,
                string.IsNullOrWhiteSpace(s.Title) ? s.Id : s.Title.Trim(),
                s.Description?.Trim() ?? string.Empty,
                NormalizeEntryPath(s.EntryPath),
                normAssetPrefix,
                Math.Max(0, s.ArticleCount),
                Math.Max(0, s.QuestionCount)));
        }

        if (manifest.Preview is null)
            return new Error("Package.InvalidManifest", "Package manifest.json is missing required 'preview' metadata.", ErrorType.Validation);

        if (!string.IsNullOrWhiteSpace(manifest.Preview.CoverImagePath) && !IsSafeArchiveRelativePath(manifest.Preview.CoverImagePath))
            return new Error("Package.InvalidManifest", $"Unsafe coverImagePath '{manifest.Preview.CoverImagePath}' in manifest.json.", ErrorType.Validation);

        var preview = new PackagePreviewMetadata(
            Title: string.IsNullOrWhiteSpace(manifest.Preview.Title) ? manifest.Id : manifest.Preview.Title.Trim(),
            Description: manifest.Preview.Description?.Trim() ?? string.Empty,
            SessionCount: manifest.Preview.SessionCount > 0 ? manifest.Preview.SessionCount : sessions.Count,
            ArticleCount: Math.Max(0, manifest.Preview.ArticleCount),
            QuestionCount: Math.Max(0, manifest.Preview.QuestionCount),
            AssetCount: Math.Max(0, manifest.Preview.AssetCount),
            TotalContentBytes: Math.Max(0, manifest.Preview.TotalContentBytes),
            CoverImagePath: string.IsNullOrWhiteSpace(manifest.Preview.CoverImagePath) ? null : NormalizeEntryPath(manifest.Preview.CoverImagePath));

        return new ValidatedPackageManifest(
            manifest,
            kind,
            targetPlatform,
            preview,
            sessions,
            archive.GetEntry("layouts.json") is not null,
            manifestRes.Value.BytesRead);
    }

    private static async Task<Result<IntegrityCheckOutcome>> VerifyArchiveIntegrityAsync(
        ZipArchive archive,
        PackageManifest manifest,
        long initialBytesRead,
        CancellationToken cancellationToken)
    {
        if (archive.Entries.Count > MaxArchiveEntries)
        {
            return new Error(
                "Package.TooManyEntries",
                $"Archive contains {archive.Entries.Count} entries, exceeding the maximum allowed limit of {MaxArchiveEntries}.",
                ErrorType.Validation);
        }

        var entriesByPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in archive.Entries)
        {
            var normName = NormalizeEntryPath(entry.FullName);
            if (!IsSafeArchiveRelativePath(normName.TrimEnd('/')))
                return new Error("Package.Invalid", $"Unsafe path in archive: '{entry.FullName}'.", ErrorType.Validation);

            if (string.IsNullOrEmpty(entry.Name) || normName.EndsWith('/'))
                continue;

            if (!entriesByPath.TryAdd(normName, entry))
                return new Error("Package.Invalid", $"Duplicate entry path in archive: '{entry.FullName}'.", ErrorType.Validation);
        }

        if (manifest.Integrity is null || manifest.Integrity.Count == 0)
        {
            return new IntegrityCheckOutcome(
                Verified: false,
                Status: "missing",
                ErrorMessage: "Package manifest.json is missing required SHA-256 'integrity' checksums.",
                BytesRead: initialBytesRead,
                EntriesByNormalizedPath: entriesByPath);
        }

        var expectedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, rawHash) in manifest.Integrity)
        {
            var normKey = NormalizeEntryPath(rawKey);
            if (!IsSafeArchiveRelativePath(normKey))
                return new Error("Package.Invalid", $"Unsafe integrity entry path in manifest.json: '{rawKey}'.", ErrorType.Validation);
            expectedMap[normKey] = rawHash?.Trim() ?? string.Empty;
        }

        long totalBytes = initialBytesRead;
        var verifiedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!expectedMap.TryGetValue("manifest.json", out var expectedManifestHash))
        {
            return new IntegrityCheckOutcome(
                Verified: false,
                Status: "tampered",
                ErrorMessage: "Package manifest.json is missing required manifest metadata integrity checksum.",
                BytesRead: totalBytes,
                EntriesByNormalizedPath: entriesByPath);
        }

        if (!IsValidSha256Hex(expectedManifestHash))
        {
            return new IntegrityCheckOutcome(
                Verified: false,
                Status: "tampered",
                ErrorMessage: "Invalid SHA-256 checksum format for 'manifest.json' metadata in manifest.json.",
                BytesRead: totalBytes,
                EntriesByNormalizedPath: entriesByPath);
        }

        var actualManifestHash = MbypkgWriter.ComputeManifestMetadataSha256(manifest);
        if (!string.Equals(actualManifestHash, expectedManifestHash, StringComparison.OrdinalIgnoreCase))
        {
            return new IntegrityCheckOutcome(
                Verified: false,
                Status: "tampered",
                ErrorMessage: "SHA-256 integrity mismatch for 'manifest.json' metadata: archive may be corrupted or tampered.",
                BytesRead: totalBytes,
                EntriesByNormalizedPath: entriesByPath);
        }
        verifiedKeys.Add("manifest.json");

        foreach (var (normPath, entry) in entriesByPath)
        {
            if (string.Equals(normPath, "manifest.json", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!expectedMap.TryGetValue(normPath, out var expectedHash))
            {
                return new IntegrityCheckOutcome(
                    Verified: false,
                    Status: "tampered",
                    ErrorMessage: $"Archive entry '{normPath}' is not covered by manifest.json integrity checksums.",
                    BytesRead: totalBytes,
                    EntriesByNormalizedPath: entriesByPath);
            }

            if (!IsValidSha256Hex(expectedHash))
            {
                return new IntegrityCheckOutcome(
                    Verified: false,
                    Status: "tampered",
                    ErrorMessage: $"Invalid SHA-256 checksum format for '{normPath}' in manifest.json.",
                    BytesRead: totalBytes,
                    EntriesByNormalizedPath: entriesByPath);
            }

            var bytesRes = await ReadEntryBytesBoundedAsync(entry, totalBytes, cancellationToken);
            if (!bytesRes.IsSuccess) return bytesRes.Error!;
            totalBytes += bytesRes.Value.Length;

            var actualHash = Convert.ToHexStringLower(SHA256.HashData(bytesRes.Value));
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                return new IntegrityCheckOutcome(
                    Verified: false,
                    Status: "tampered",
                    ErrorMessage: $"SHA-256 integrity mismatch for '{normPath}': archive may be corrupted or tampered.",
                    BytesRead: totalBytes,
                    EntriesByNormalizedPath: entriesByPath);
            }

            verifiedKeys.Add(normPath);
        }

        foreach (var expectedKey in expectedMap.Keys)
        {
            if (!verifiedKeys.Contains(expectedKey))
            {
                return new IntegrityCheckOutcome(
                    Verified: false,
                    Status: "tampered",
                    ErrorMessage: $"Archive is missing integrity-listed entry '{expectedKey}'.",
                    BytesRead: totalBytes,
                    EntriesByNormalizedPath: entriesByPath);
            }
        }

        return new IntegrityCheckOutcome(
            Verified: true,
            Status: "verified",
            ErrorMessage: null,
            BytesRead: totalBytes,
            EntriesByNormalizedPath: entriesByPath);
    }

    private static async Task<Result<ValidatedPackagePayload>> ReadAndVerifyPackagePayloadAsync(
        ZipArchive archive,
        CancellationToken cancellationToken)
    {
        var manifestRes = await ReadAndValidateManifestAsync(archive, cancellationToken);
        if (!manifestRes.IsSuccess) return manifestRes.Error!;
        var vm = manifestRes.Value;

        var integrityRes = await VerifyArchiveIntegrityAsync(archive, vm.Manifest, vm.BytesRead, cancellationToken);
        if (!integrityRes.IsSuccess) return integrityRes.Error!;
        if (!integrityRes.Value.Verified)
        {
            return new Error(
                "Package.IntegrityFailed",
                integrityRes.Value.ErrorMessage ?? "Package SHA-256 integrity verification failed.",
                ErrorType.Validation);
        }

        var entriesByPath = integrityRes.Value.EntriesByNormalizedPath;
        long totalBytesRead = vm.BytesRead;

        Dictionary<string, LayoutProfile>? validatedProfileMap = null;
        if (entriesByPath.TryGetValue("layouts.json", out var layoutsEntry))
        {
            var layoutsRes = await ValidateLayoutsEntryAsync(layoutsEntry, totalBytesRead, cancellationToken);
            if (!layoutsRes.IsSuccess) return layoutsRes.Error!;
            validatedProfileMap = layoutsRes.Value.Layouts;
            totalBytesRead += layoutsRes.Value.BytesRead;
        }

        var sessionPayloads = new List<ValidatedSessionPayload>(vm.Sessions.Count);
        foreach (var sessionEntry in vm.Sessions)
        {
            if (!entriesByPath.TryGetValue(sessionEntry.EntryPath, out var wsEntry))
                return new Error("Package.Invalid", $"Invalid .mbypkg archive: missing '{sessionEntry.EntryPath}'.", ErrorType.Validation);

            var sRes = await ReadBoundedJsonAsync<SessionPackageDto>(wsEntry, sessionEntry.EntryPath, "Package.InvalidWorkspace", totalBytesRead, cancellationToken);
            if (!sRes.IsSuccess) return sRes.Error!;
            totalBytesRead += sRes.Value.BytesRead;
            var sDto = sRes.Value.Data;
            if (!IsSafeSingleSegmentId(sDto.Id) || !string.Equals(sDto.Id, sessionEntry.Id, StringComparison.OrdinalIgnoreCase))
                return new Error("Package.InvalidWorkspace", $"Failed to deserialize '{sessionEntry.EntryPath}' or workspace ID does not match manifest.", ErrorType.Validation);

            sessionPayloads.Add(new ValidatedSessionPayload(sessionEntry, sDto));
        }

        return new ValidatedPackagePayload(
            vm,
            validatedProfileMap,
            sessionPayloads,
            entriesByPath,
            totalBytesRead);
    }

    private static async Task<Result<(int ExtractedCount, long TotalBytesRead)>> ExtractVerifiedAssetsForPrefixAsync(
        Dictionary<string, ZipArchiveEntry> entriesByNormalizedPath,
        string assetPrefix,
        string stagingDir,
        string stagingAssetsDir,
        long initialTotalBytesRead,
        CancellationToken cancellationToken)
    {
        var normPrefix = NormalizeEntryPath(assetPrefix).TrimEnd('/') + "/";
        long totalBytesRead = initialTotalBytesRead;
        var seenAssetTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int extractedCount = 0;

        foreach (var (normName, entry) in entriesByNormalizedPath)
        {
            if (!normName.StartsWith(normPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var relativeUnderAssets = normName[normPrefix.Length..];
            if (string.IsNullOrWhiteSpace(relativeUnderAssets) || relativeUnderAssets.Split('/').Any(string.IsNullOrWhiteSpace))
                return new Error("Package.Invalid", $"Invalid asset path in archive: '{entry.FullName}'.", ErrorType.Validation);

            if (!PathConfinement.TryResolveInside(stagingAssetsDir, relativeUnderAssets, out var outFile) ||
                !PathConfinement.TryResolveInside(stagingDir, $"assets/{relativeUnderAssets}", out _))
                return new Error("Package.Invalid", $"Asset path escapes target directory: '{entry.FullName}'.", ErrorType.Validation);

            if (!seenAssetTargets.Add(outFile) || File.Exists(outFile))
                return new Error("Package.Invalid", $"Duplicate asset path in archive: '{entry.FullName}'.", ErrorType.Validation);

            var bytesRes = await ReadEntryBytesBoundedAsync(entry, totalBytesRead, cancellationToken);
            if (!bytesRes.IsSuccess) return bytesRes.Error!;
            totalBytesRead += bytesRes.Value.Length;

            if (!FileContentInspector.TryDetectImageExtension(bytesRes.Value, out _))
                return new Error("Package.InvalidAsset", $"Archive asset '{entry.FullName}' failed image verification.", ErrorType.Validation);

            var parentDir = Path.GetDirectoryName(outFile);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            await File.WriteAllBytesAsync(outFile, bytesRes.Value, cancellationToken);
            extractedCount++;
        }

        return (extractedCount, totalBytesRead);
    }

    private static string NormalizeEntryPath(string rawPath) =>
        rawPath.Replace('\\', '/');

    private static bool IsSafeArchiveRelativePath(string? normPath)
    {
        if (string.IsNullOrWhiteSpace(normPath))
            return false;
        if (normPath.StartsWith('/') || normPath.Contains(':'))
            return false;
        var segments = normPath.Split('/');
        return segments.Length > 0 && segments.All(WindowsPathSegmentValidator.IsSafeSegment);
    }

    private static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != 64)
            return false;
        foreach (char c in value)
        {
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    private static async Task<Result<(Dictionary<string, LayoutProfile> Layouts, long BytesRead)>> ValidateLayoutsEntryAsync(
        ZipArchiveEntry layoutsEntry,
        long currentTotalBytes,
        CancellationToken cancellationToken)
    {
        var lRes = await ReadBoundedJsonAsync<Dictionary<string, Dictionary<string, string>>>(
            layoutsEntry, "layouts.json", "Package.InvalidLayouts", currentTotalBytes, cancellationToken);
        if (!lRes.IsSuccess) return lRes.Error!;
        var layoutMap = lRes.Value.Data;
        var validatedProfileMap = new Dictionary<string, LayoutProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (targetType, values) in layoutMap)
        {
            if (!LayoutBoundsCatalog.IsValidTargetType(targetType))
                return new Error("Package.InvalidLayouts", $"Unsupported layout target '{targetType}' in layouts.json.", ErrorType.Validation);
            var profileRes = LayoutProfile.CreateDefault(targetType);
            if (!profileRes.IsSuccess) return profileRes.Error!;
            var profile = profileRes.Value;
            if (values is not null)
            {
                foreach (var (prop, val) in values)
                {
                    var setRes = profile.SetProperty(prop, val);
                    if (!setRes.IsSuccess) return setRes.Error!;
                }
            }
            validatedProfileMap[profile.TargetType] = profile;
        }

        return (validatedProfileMap, lRes.Value.BytesRead);
    }

    private static async Task<Result<(T Data, long BytesRead)>> ReadBoundedJsonAsync<T>(
        ZipArchiveEntry entry, string entryLabel, string errorCode, long currentTotalBytes, CancellationToken ct)
    {
        var bytesRes = await ReadEntryBytesBoundedAsync(entry, currentTotalBytes, ct);
        if (!bytesRes.IsSuccess) return bytesRes.Error!;
        try
        {
            ReadOnlySpan<byte> span = bytesRes.Value;
            if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
                span = span[3..];
            var data = JsonSerializer.Deserialize<T>(span, MbypkgWriter.JsonOptions);
            return data is null
                ? new Error(errorCode, $"Package {entryLabel} is empty or corrupted.", ErrorType.Validation)
                : (data, (long)bytesRes.Value.Length);
        }
        catch (JsonException)
        {
            return new Error(errorCode, $"Package {entryLabel} contains malformed JSON or unexpected value types.", ErrorType.Validation);
        }
    }

    private static async Task<Result<byte[]>> ReadEntryBytesBoundedAsync(ZipArchiveEntry entry, long currentTotalBytes, CancellationToken ct)
    {
        if (entry.Length > MaxEntryBytes)
            return new Error("Package.EntryTooLarge", $"Archive entry '{entry.FullName}' exceeds {MaxEntryBytes / (1024 * 1024)} MB limit.", ErrorType.Validation);

        await using var stream = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        long entryBytes = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            entryBytes += read;
            if (entryBytes > MaxEntryBytes)
                return new Error("Package.EntryTooLarge", $"Archive entry '{entry.FullName}' exceeds {MaxEntryBytes / (1024 * 1024)} MB limit.", ErrorType.Validation);
            if (currentTotalBytes + entryBytes > MaxTotalBytes)
                return new Error("Package.ArchiveTooLarge", $"Archive exceeds {MaxTotalBytes / (1024 * 1024)} MB decompressed limit.", ErrorType.Validation);
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static bool IsSafeSingleSegmentId(string? id) =>
        SessionIdValidator.Validate(id).IsSuccess;

    private static bool IsSafeRelativeAssetPath(string? path, string storageDir) =>
        string.IsNullOrWhiteSpace(path) ||
        (path.Replace('\\', '/').StartsWith("assets/", StringComparison.OrdinalIgnoreCase) &&
         PathConfinement.TryResolveInside(storageDir, path, out _));

    private static Result<Dictionary<string, string>?> ValidateOverrides(
        IReadOnlyList<string> targets, Dictionary<string, string>? raw)
    {
        if (raw is null || raw.Count == 0) return (Dictionary<string, string>?)null;
        var clean = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in raw)
        {
            var res = LayoutBoundsCatalog.ValidateAndResolveForEntityOverride(targets, k, v);
            if (!res.IsSuccess) return res.Error!;
            clean[res.Value.CanonicalName] = res.Value.Value;
        }
        return clean.Count > 0 ? clean : null;
    }

    private static Result<string?> ValidateAndRegisterRef(string? rawRef, HashSet<string> usedRefs)
    {
        var normRes = RefKeyValidator.ValidateAndNormalize(rawRef);
        if (!normRes.IsSuccess) return normRes.Error!;
        if (normRes.Value is not null && !usedRefs.Add(normRes.Value))
            return AddressErrors.DuplicateRef(normRes.Value);
        return normRes.Value;
    }

    private static Result<StudySession> RehydrateSessionSafe(SessionPackageDto dto, string storageDir)
    {
        if (dto.Components is null)
            return new Error("Package.InvalidWorkspace", "Session workspace.json is missing components.", ErrorType.Validation);

        var usedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var comps = new List<SessionComponent>(dto.Components.Count);
        foreach (var c in dto.Components)
        {
            if (!IsSafeSingleSegmentId(c.Id) || c.Index < 1)
                return new Error("Package.InvalidWorkspace", $"Invalid component ID or index in workspace.json: '{c.Id}'.", ErrorType.Validation);
            if (!Enum.TryParse<ComponentKind>(c.Kind, true, out var kind) || !Enum.IsDefined(kind))
                return new Error("Package.InvalidWorkspace", $"Unsupported component kind '{c.Kind}'.", ErrorType.Validation);

            var compRefRes = ValidateAndRegisterRef(c.RefKey, usedRefs);
            if (!compRefRes.IsSuccess) return compRefRes.Error!;

            Quiz? quiz = null;
            if (kind is ComponentKind.Quiz or ComponentKind.CaseStudy)
            {
                if (c.Quiz is null)
                    return new Error("Package.InvalidWorkspace", $"{kind} component '{c.Id}' is missing its quiz payload.", ErrorType.Validation);
                if (!IsSafeSingleSegmentId(c.Quiz.Id) || !string.Equals(c.Quiz.Id, c.Id, StringComparison.Ordinal))
                    return new Error("Package.InvalidWorkspace", $"Component quiz ID '{c.Quiz.Id}' must match component ID '{c.Id}'.", ErrorType.Validation);
                var qRes = RehydrateQuizSafe(c.Quiz, storageDir, usedRefs);
                if (!qRes.IsSuccess) return qRes.Error!;
                quiz = qRes.Value;
            }
            else if (c.Quiz is not null)
            {
                return new Error("Package.InvalidWorkspace", $"Non-quiz component '{c.Id}' ({kind}) cannot contain a quiz payload.", ErrorType.Validation);
            }

            var blocks = new List<ArticleBlock>((c.ArticleBlocks ?? []).Count);
            foreach (var b in c.ArticleBlocks ?? [])
            {
                if (!IsSafeSingleSegmentId(b.Id) || b.Index < 1)
                    return new Error("Package.InvalidWorkspace", $"Invalid article block ID or index: '{b.Id}'.", ErrorType.Validation);
                if (!Enum.TryParse<ArticleBlockKind>(b.Kind, true, out var bKind) || !Enum.IsDefined(bKind))
                    return new Error("Package.InvalidWorkspace", $"Unsupported article block kind '{b.Kind}'.", ErrorType.Validation);
                if (!IsSafeRelativeAssetPath(b.ImagePath, storageDir))
                    return new Error("Package.InvalidWorkspace", $"Unsafe article imagePath '{b.ImagePath}'.", ErrorType.Validation);

                var blockRefRes = ValidateAndRegisterRef(b.RefKey, usedRefs);
                if (!blockRefRes.IsSuccess) return blockRefRes.Error!;

                CalloutTone? calloutTone = null;
                if (bKind == ArticleBlockKind.Callout)
                {
                    if (string.IsNullOrWhiteSpace(b.CalloutTone) || !ArticleBlock.TryParseCalloutTone(b.CalloutTone, out var parsedTone))
                        return new Error("Package.InvalidWorkspace", $"Invalid or missing calloutTone '{b.CalloutTone}' on callout block '{b.Id}'.", ErrorType.Validation);
                    calloutTone = parsedTone;
                }
                else if (!string.IsNullOrWhiteSpace(b.CalloutTone))
                {
                    if (!ArticleBlock.TryParseCalloutTone(b.CalloutTone, out var parsedTone))
                        return new Error("Package.InvalidWorkspace", $"Unsupported calloutTone '{b.CalloutTone}' on block '{b.Id}'.", ErrorType.Validation);
                    calloutTone = parsedTone;
                }

                string? blockPayloadJson = b.PayloadJson;
                if (DomainContentSpecRegistry.TryGetByBlockKind(bKind, out var blockDescriptor) &&
                    !blockDescriptor.IsValidPackagePayload(
                        b.PayloadJson,
                        path => IsSafeRelativeAssetPath(path, storageDir)))
                {
                    return new Error("Package.InvalidWorkspace", $"Invalid or missing payloadJson for {blockDescriptor.Topic} block '{b.Id}'.", ErrorType.Validation);
                }

                blocks.Add(ArticleBlock.Rehydrate(b.Id, c.Id, b.Index, bKind, b.TextContent, b.ImagePath,
                    refKey: blockRefRes.Value, caption: b.Caption, alt: b.Alt, calloutTone: calloutTone, title: b.Title, payloadJson: blockPayloadJson, stageIndex: b.StageIndex));
            }

            IReadOnlyList<string> compTargets = kind switch
            {
                ComponentKind.Article => ["article", .. ContentTopicCatalog.ArticleTopics],
                ComponentKind.CaseStudy => ["case-study", "article", .. ContentTopicCatalog.ArticleTopics, .. ContentTopicCatalog.QuizTopics],
                _ => quiz?.Type == QuizType.Flashcard
                    ? ["flashcard"]
                    : ContentTopicCatalog.QuizTopics
            };
            var ovRes = ValidateOverrides(compTargets, c.LayoutOverrides);
            if (!ovRes.IsSuccess) return ovRes.Error!;

            List<ArticleLinkCard>? linkCards = null;
            if (c.Links is { Count: > 0 })
            {
                if (kind is not (ComponentKind.Article or ComponentKind.CaseStudy))
                    return new Error("Package.InvalidWorkspace", $"Non-article component '{c.Id}' cannot contain article links.", ErrorType.Validation);
                linkCards = new List<ArticleLinkCard>(c.Links.Count);
                foreach (var lc in c.Links)
                {
                    if (lc is null || string.IsNullOrWhiteSpace(lc.Id))
                        return new Error("Package.InvalidWorkspace", $"Component '{c.Id}' contains a link card with empty id.", ErrorType.Validation);
                    var idRes = ArticleLinkRules.ValidateAndNormalizeCardId(lc.Id);
                    if (!idRes.IsSuccess || string.IsNullOrWhiteSpace(idRes.Value))
                        return idRes.Error!;
                    if (!IsSafeRelativeAssetPath(lc.ImagePath, storageDir))
                        return new Error("Package.InvalidWorkspace", $"Unsafe link card imagePath '{lc.ImagePath}'.", ErrorType.Validation);
                    linkCards.Add(new ArticleLinkCard(idRes.Value, lc.Title, lc.Text, lc.ImagePath));
                }
            }

            comps.Add(SessionComponent.Rehydrate(c.Id, dto.Id, c.Index, kind, quiz, blocks, ovRes.Value, c.Title, compRefRes.Value, linkCards));
        }

        return StudySession.Rehydrate(dto.Id, storageDir, dto.ActiveComponentId, comps, dto.Name, dto.Description, dto.Subject, dto.Topic);
    }

    private static Result<Quiz> RehydrateQuizSafe(QuizPackageDto dto, string storageDir, HashSet<string>? sharedUsedRefs = null)
    {
        if (!Enum.TryParse<QuizType>(dto.QuizType, true, out var qType) || !Enum.IsDefined(qType))
            return new Error("Package.InvalidWorkspace", $"Unsupported quiz type '{dto.QuizType}'.", ErrorType.Validation);

        var usedRefs = sharedUsedRefs ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var questions = new List<Question>((dto.Questions ?? []).Count);
        foreach (var q in dto.Questions ?? [])
        {
            if (!IsSafeSingleSegmentId(q.Id) || q.Index < 1)
                return new Error("Package.InvalidWorkspace", $"Invalid question ID or index: '{q.Id}'.", ErrorType.Validation);

            var qRefRes = ValidateAndRegisterRef(q.RefKey, usedRefs);
            if (!qRefRes.IsSuccess) return qRefRes.Error!;

            if (!Quiz.TryParseQuestionType(q.QuestionType, out var parsedQType))
                return new Error("Package.InvalidWorkspace", $"Unsupported question type '{q.QuestionType}'.", ErrorType.Validation);

            if (parsedQType == QuestionType.Mcq)
            {
                var ovRes = ValidateOverrides(["mcq"], q.LayoutOverrides);
                if (!ovRes.IsSuccess) return ovRes.Error!;
                if (!IsSafeRelativeAssetPath(q.PromptImagePath, storageDir))
                    return new Error("Package.InvalidWorkspace", $"Unsafe MCQ prompt imagePath '{q.PromptImagePath}'.", ErrorType.Validation);

                var opts = new List<McqOption>();
                foreach (var o in q.Options ?? [])
                {
                    if (o.Index < 1)
                        return new Error("Package.InvalidWorkspace", $"Invalid MCQ option index {o.Index} on '{q.Id}'.", ErrorType.Validation);
                    if (!IsSafeRelativeAssetPath(o.ImagePath, storageDir))
                        return new Error("Package.InvalidWorkspace", $"Unsafe option imagePath '{o.ImagePath}'.", ErrorType.Validation);
                    opts.Add(McqOption.Create(o.Index, o.Text, o.ImagePath, o.IsCorrect));
                }

                if (q.MaxOptions is < 2 or > 26)
                    return new Error("Package.InvalidWorkspace", $"Invalid maxOptions '{q.MaxOptions}' on MCQ question '{q.Id}'. Expected 2..26.", ErrorType.Validation);

                questions.Add(McqQuestion.Rehydrate(q.Id, dto.Id, q.Index, q.PromptText ?? string.Empty,
                    q.MaxOptions, q.IsMultiCorrect, opts, ovRes.Value,
                    q.PromptImagePath, q.Explanation, qRefRes.Value));
            }
            else if (parsedQType == QuestionType.Flashcard)
            {
                var ovRes = ValidateOverrides(["flashcard"], q.LayoutOverrides);
                if (!ovRes.IsSuccess) return ovRes.Error!;

                var frontRes = RehydrateSideSafe(q.Front, storageDir);
                if (!frontRes.IsSuccess) return frontRes.Error!;
                var backRes = RehydrateSideSafe(q.Back, storageDir);
                if (!backRes.IsSuccess) return backRes.Error!;

                questions.Add(FlashcardQuestion.Rehydrate(q.Id, dto.Id, q.Index, frontRes.Value, backRes.Value, ovRes.Value, qRefRes.Value));
            }
            else if (DomainContentSpecRegistry.TryGetByQuestionType(parsedQType, out _))
            {
                var specTarget = Question.ToWireString(parsedQType);
                var baseTarget = LayoutBoundsCatalog.GetBaseProfileForTarget(specTarget);
                IReadOnlyList<string> qTargets = string.Equals(specTarget, baseTarget, StringComparison.OrdinalIgnoreCase)
                    ? [specTarget]
                    : [specTarget, baseTarget];
                var ovRes = ValidateOverrides(qTargets, q.LayoutOverrides);
                if (!ovRes.IsSuccess) return ovRes.Error!;
                bool validPayload = IsValidPackagePayloadQuestion(parsedQType, q.PayloadJson, storageDir);
                if (!validPayload)
                    return new Error("Package.InvalidWorkspace", $"Invalid or missing payloadJson for {parsedQType} question '{q.Id}'.", ErrorType.Validation);

                var pq = PayloadQuestion.Rehydrate(q.Id, dto.Id, q.Index, parsedQType, q.PayloadJson!, ovRes.Value, qRefRes.Value);
                if (q.StageIndex > 0) pq.SetStageIndex(q.StageIndex);
                questions.Add(pq);
            }
            else
            {
                return new Error("Package.InvalidWorkspace", $"Unsupported question type '{q.QuestionType}'.", ErrorType.Validation);
            }

            if (q.StageIndex > 0 && questions.Count > 0 && questions[^1].Id == q.Id)
                questions[^1].SetStageIndex(q.StageIndex);
        }

        return Quiz.Rehydrate(dto.Id, qType, storageDir, questions, dto.Name, dto.Description);
    }

    private static bool IsValidPackagePayloadQuestion(QuestionType parsedQType, string? payloadJson, string storageDir)
    {
        if (!DomainContentSpecRegistry.TryGetByQuestionType(parsedQType, out var descriptor))
            return false;

        return descriptor.IsValidPackagePayload(
            payloadJson,
            path => IsSafeRelativeAssetPath(path, storageDir));
    }

    private static Result<FlashcardSide> RehydrateSideSafe(SidePackageDto? side, string storageDir)
    {
        if (side is null) return FlashcardSide.Empty();
        if (!Enum.TryParse<MediaPosition>(side.Position, true, out var pos) || !Enum.IsDefined(pos))
            return new Error("Package.InvalidWorkspace", $"Unsupported media position '{side.Position}'.", ErrorType.Validation);
        if (!IsSafeRelativeAssetPath(side.ImagePath, storageDir))
            return new Error("Package.InvalidWorkspace", $"Unsafe flashcard imagePath '{side.ImagePath}'.", ErrorType.Validation);
        return FlashcardSide.Rehydrate(side.Text, side.ImagePath, pos, side.IsPositionExplicit);
    }
}
