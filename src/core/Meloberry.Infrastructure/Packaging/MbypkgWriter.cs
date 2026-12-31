using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Application.Packaging;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Packaging;

internal static class MbypkgWriter
{
    public const string CurrentPackageVersion = ProtocolVersions.MbypkgPackageVersion;
    public static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.IndentedCamelCase;

    public static SessionPackageDto MapSessionToDto(
        StudySession session,
        bool includeLayouts,
        IReadOnlyDictionary<string, QuestionOriginMetadata>? questionOrigins = null) =>
        new(session.Id, session.ActiveComponentId, session.Components.Select(c => new ComponentPackageDto(
            c.Id, c.Index, c.Kind.ToString(), c.Quiz is null ? null : MapQuizToDto(c.Quiz, includeLayouts, questionOrigins),
            c.ArticleBlocks.Select(b => new ArticleBlockPackageDto(
                b.Id, b.Index, b.Kind.ToString(), b.TextContent, b.ImagePath,
                b.Caption, b.Alt,
                b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null,
                b.Title,
                b.RefKey,
                b.PayloadJson,
                b.StageIndex)).ToList(),
            includeLayouts ? c.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
            c.Title,
            c.RefKey,
            c.LinkCards.Count > 0 ? c.LinkCards.ToList() : null)).ToList(),
            session.Name, session.Description, session.Subject, session.Topic);

    public static QuizPackageDto MapQuizToDto(
        Quiz quiz,
        bool includeLayouts,
        IReadOnlyDictionary<string, QuestionOriginMetadata>? questionOrigins = null) =>
        new(quiz.Id, quiz.Type.ToString(), quiz.Questions.Select(q =>
        {
            QuestionOriginMetadata? origin = null;
            questionOrigins?.TryGetValue(q.Id, out origin);
            return q switch
            {
                McqQuestion m => new QuestionPackageDto(m.Id, m.Index, Question.ToWireString(m.Type), m.Text, m.MaxOptions, m.IsMultiCorrect,
                    m.Options.Select(o => new OptionPackageDto(o.Index, o.Text, o.ImagePath, o.IsCorrect, o.Explanation)).ToList(),
                    null, null, includeLayouts ? m.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
                    m.ImagePath, m.Explanation, m.RefKey, m.PayloadJson,
                    origin?.SourceWorkspaceId, origin?.SourceQuestionId, origin?.SourceRefKey, m.StageIndex, m.ShuffleOptions),
                FlashcardQuestion f => new QuestionPackageDto(f.Id, f.Index, Question.ToWireString(f.Type), null, 0, false, [],
                    new SidePackageDto(f.Front.Text, f.Front.ImagePath, f.Front.Position.ToString(), f.Front.IsPositionExplicit),
                    new SidePackageDto(f.Back.Text, f.Back.ImagePath, f.Back.Position.ToString(), f.Back.IsPositionExplicit),
                    includeLayouts ? f.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
                    null, null, f.RefKey, f.PayloadJson,
                    origin?.SourceWorkspaceId, origin?.SourceQuestionId, origin?.SourceRefKey, f.StageIndex),
                PayloadQuestion p => new QuestionPackageDto(p.Id, p.Index, Question.ToWireString(p.Type), null, 0, false, [],
                    null, null, includeLayouts ? p.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
                    null, null, p.RefKey, p.PayloadJson,
                    origin?.SourceWorkspaceId, origin?.SourceQuestionId, origin?.SourceRefKey, p.StageIndex),
                _ => throw new InvalidOperationException("Unsupported question type.")
            };
        }).ToList(),
        string.IsNullOrWhiteSpace(quiz.Name) ? null : quiz.Name,
        string.IsNullOrWhiteSpace(quiz.Description) ? null : quiz.Description);

    public static Task<Result<string>> WriteSingleSessionPackageAsync(
        StudySession session,
        string storageDirectory,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform,
        bool includeLayouts,
        ChainTransactionManager? transactionManager,
        IWorkingDirectoryProvider? workingDirectoryProvider,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, QuestionOriginMetadata>? questionOrigins = null) =>
        WritePackageCoreAsync(
            packageId: session.Id,
            kind: "session",
            title: string.IsNullOrWhiteSpace(session.Name) ? session.Id : session.Name,
            description: string.IsNullOrWhiteSpace(session.Description) ? null : session.Description,
            sessions: [new CoursePackSessionSource(session, storageDirectory)],
            defaultOutputBaseDir: storageDirectory,
            layouts: layouts,
            outputPath: outputPath,
            targetPlatform: targetPlatform,
            includeLayouts: includeLayouts,
            transactionManager: transactionManager,
            workingDirectoryProvider: workingDirectoryProvider,
            cancellationToken: cancellationToken,
            questionOrigins: questionOrigins);

    public static Task<Result<string>> WriteCoursePackAsync(
        string courseId,
        string title,
        string? description,
        IReadOnlyList<CoursePackSessionSource> sessions,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform,
        bool includeLayouts,
        ChainTransactionManager? transactionManager,
        IWorkingDirectoryProvider? workingDirectoryProvider,
        CancellationToken cancellationToken)
    {
        if (sessions.Count == 0)
            return Task.FromResult(Result<string>.Failure(new Error("Export.NoSessions", "Course pack requires at least one session.", ErrorType.Validation)));

        return WritePackageCoreAsync(
            packageId: courseId,
            kind: "course",
            title: title,
            description: description,
            sessions: sessions,
            defaultOutputBaseDir: sessions[0].StorageDirectory,
            layouts: layouts,
            outputPath: outputPath,
            targetPlatform: targetPlatform,
            includeLayouts: includeLayouts,
            transactionManager: transactionManager,
            workingDirectoryProvider: workingDirectoryProvider,
            cancellationToken: cancellationToken);
    }

    private sealed record StagedSessionExport(
        StudySession Session,
        string EntryPath,
        string AssetPrefix,
        SessionPackageDto Dto,
        int ArticleCount,
        int QuestionCount,
        List<(string ArchivePath, string SourceFilePath)> Assets);

    private static async Task<Result<string>> WritePackageCoreAsync(
        string packageId,
        string kind,
        string title,
        string? description,
        IReadOnlyList<CoursePackSessionSource> sessions,
        string defaultOutputBaseDir,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        string? outputPath,
        string targetPlatform,
        bool includeLayouts,
        ChainTransactionManager? transactionManager,
        IWorkingDirectoryProvider? workingDirectoryProvider,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, QuestionOriginMetadata>? questionOrigins = null)
    {
        var normalizedPlatform = string.Equals(targetPlatform, "android", StringComparison.OrdinalIgnoreCase) ? "android" : "desktop";
        var resolvedOut = ResolvePackageOutputPath(packageId, defaultOutputBaseDir, outputPath, workingDirectoryProvider);
        transactionManager?.NotifyOutputFileMutating(resolvedOut);
        var outDir = Path.GetDirectoryName(resolvedOut);
        if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);

        bool isCourse = string.Equals(kind, "course", StringComparison.OrdinalIgnoreCase);
        var stagedSessions = new List<StagedSessionExport>(sessions.Count);
        var allAssetEntries = new List<string>();
        int totalArticles = 0;
        int totalQuestions = 0;
        string? coverImagePath = null;
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var item in sessions)
        {
            var session = item.Session;
            var storageDir = item.StorageDirectory;
            var entryPath = isCourse ? $"sessions/{session.Id}/workspace.json" : "workspace.json";
            var assetPrefix = isCourse ? $"sessions/{session.Id}/assets/" : "assets/";
            var srcAssetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(storageDir, "assets")));

            var rawAssets = WorkspaceAssetCollector.CollectSessionAssets(session)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var resolvedAssetPairs = new List<(string ArchivePath, string SourceFilePath)>(rawAssets.Count);
            var seenArchivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var relAsset in rawAssets)
            {
                if (!PathConfinement.TryResolveInside(storageDir, relAsset, out var src))
                    return new Error("Asset.InvalidPath", $"Asset path escapes or is invalid for workspace: '{relAsset}'.", ErrorType.Validation);
                if (!File.Exists(src))
                    return new Error("Asset.NotFound", $"Referenced asset '{src}' is missing.", ErrorType.NotFound);

                var fullSrc = Path.GetFullPath(src);
                var relUnderAssets = fullSrc.StartsWith(srcAssetsRoot + Path.DirectorySeparatorChar, pathComparison)
                    ? Path.GetRelativePath(srcAssetsRoot, fullSrc).Replace('\\', '/')
                    : Path.GetFileName(fullSrc);
                if (!PathConfinement.TryResolveInside(storageDir, $"assets/{relUnderAssets}", out _))
                    continue;

                var archivePath = $"{assetPrefix}{relUnderAssets}";
                if (!seenArchivePaths.Add(archivePath))
                    continue;

                resolvedAssetPairs.Add((archivePath, fullSrc));
                allAssetEntries.Add(archivePath);
                coverImagePath ??= archivePath;
            }

            int articleCount = session.Components.Count(c => c.Kind == ComponentKind.Article);
            int questionCount = session.Components
                .Where(c => c.SupportsQuestions && c.Quiz is not null)
                .Sum(c => c.Quiz!.Questions.Count);
            totalArticles += articleCount;
            totalQuestions += questionCount;

            stagedSessions.Add(new StagedSessionExport(
                session,
                entryPath,
                assetPrefix,
                MapSessionToDto(session, includeLayouts, questionOrigins),
                articleCount,
                questionCount,
                resolvedAssetPairs));
        }

        var tempOut = Path.Combine(
            outDir ?? workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory(),
            $".{Path.GetFileName(resolvedOut)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var fileStream = new FileStream(tempOut, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var integrity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                long totalContentBytes = 0;

                foreach (var staged in stagedSessions)
                {
                    var (wsBytes, wsHash) = await WriteJsonEntryWithHashAsync(archive, staged.EntryPath, staged.Dto, cancellationToken);
                    integrity[staged.EntryPath] = wsHash;
                    totalContentBytes += wsBytes;
                }

                if (includeLayouts)
                {
                    var layoutDict = layouts.ToDictionary(kv => kv.Key, kv => kv.Value.Values.ToDictionary(x => x.Key, x => x.Value), StringComparer.OrdinalIgnoreCase);
                    var (layoutBytes, layoutHash) = await WriteJsonEntryWithHashAsync(archive, "layouts.json", layoutDict, cancellationToken);
                    integrity["layouts.json"] = layoutHash;
                    totalContentBytes += layoutBytes;
                }

                foreach (var staged in stagedSessions)
                {
                    foreach (var (archivePath, srcFilePath) in staged.Assets)
                    {
                        var (assetBytes, assetHash) = await WriteFileEntryWithHashAsync(archive, archivePath, srcFilePath, cancellationToken);
                        integrity[archivePath] = assetHash;
                        totalContentBytes += assetBytes;
                    }
                }

                var sessionEntries = stagedSessions
                    .Select(s => new PackageSessionEntryDto(
                        s.Session.Id,
                        string.IsNullOrWhiteSpace(s.Session.Name) ? s.Session.Id : s.Session.Name,
                        s.Session.Description ?? string.Empty,
                        s.EntryPath,
                        s.AssetPrefix,
                        s.ArticleCount,
                        s.QuestionCount))
                    .ToList();

                var preview = new PackagePreviewDto(
                    Title: title,
                    Description: description ?? string.Empty,
                    SessionCount: stagedSessions.Count,
                    ArticleCount: totalArticles,
                    QuestionCount: totalQuestions,
                    AssetCount: allAssetEntries.Count,
                    TotalContentBytes: totalContentBytes,
                    CoverImagePath: coverImagePath);

                var manifestWithoutIntegrity = new PackageManifest(
                    CurrentPackageVersion,
                    isCourse ? "course" : "session",
                    packageId,
                    DateTimeOffset.UtcNow.ToString("O"),
                    allAssetEntries,
                    normalizedPlatform,
                    preview,
                    sessionEntries,
                    Integrity: null);
                integrity["manifest.json"] = ComputeManifestMetadataSha256(manifestWithoutIntegrity);

                var manifest = manifestWithoutIntegrity with { Integrity = integrity };

                await WriteJsonEntryAsync(archive, "manifest.json", manifest, cancellationToken);
            }

            File.Move(tempOut, resolvedOut, overwrite: true);
            return resolvedOut;
        }
        finally
        {
            if (File.Exists(tempOut))
                try { File.Delete(tempOut); } catch { }
        }
    }

    private static string ResolvePackageOutputPath(string id, string storageDirectory, string? outputPath, IWorkingDirectoryProvider? workingDirectoryProvider)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return Path.Combine(WorkspaceOutputPaths.ResolveDefaultOutputBaseDirectory(storageDirectory, workingDirectoryProvider), $"{id}.mbypkg");

        var trimmed = outputPath.Trim();
        bool endsWithDirSep = trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar);
        var full = workingDirectoryProvider?.NormalizeDirectoryPath(trimmed) ?? Path.GetFullPath(trimmed);
        if (endsWithDirSep || Directory.Exists(full))
            return Path.Combine(full, $"{id}.mbypkg");

        return full.EndsWith(".mbypkg", StringComparison.OrdinalIgnoreCase) ? full : $"{full}.mbypkg";
    }

    private static async Task WriteJsonEntryAsync<T>(ZipArchive archive, string entryName, T payload, CancellationToken ct)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await JsonSerializer.SerializeAsync(stream, payload, JsonOptions, ct);
    }

    private static async Task<(long ByteCount, string Sha256Hex)> WriteJsonEntryWithHashAsync<T>(
        ZipArchive archive,
        string entryName,
        T payload,
        CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        await stream.WriteAsync(bytes, ct);
        return (bytes.LongLength, ComputeSha256Hex(bytes));
    }

    private static async Task<(long ByteCount, string Sha256Hex)> WriteFileEntryWithHashAsync(
        ZipArchive archive,
        string entryName,
        string sourceFilePath,
        CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(sourceFilePath, ct);
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var entryStream = entry.Open();
        await entryStream.WriteAsync(bytes, ct);
        return (bytes.LongLength, ComputeSha256Hex(bytes));
    }

    internal static string ComputeSha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static string ComputeManifestMetadataSha256(PackageManifest manifest)
    {
        var canonical = manifest with { Integrity = null };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, MeloberryJsonOptions.CompactCamelCaseIgnoreNull);
        return ComputeSha256Hex(bytes);
    }

    internal static string? TryComputeManifestMetadataSha256FromJson(string rawManifestJson)
    {
        var cleaned = rawManifestJson.TrimStart('\uFEFF');
        var parsed = JsonSerializer.Deserialize<PackageManifest>(cleaned, JsonOptions);
        return parsed is null ? null : ComputeManifestMetadataSha256(parsed);
    }
}
