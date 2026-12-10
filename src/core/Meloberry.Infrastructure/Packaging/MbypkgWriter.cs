using System.IO.Compression;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Packaging;

internal static class MbypkgWriter
{
    public const string CurrentPackageVersion = "0.0";
    public static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.IndentedCamelCase;

    public static SessionPackageDto MapSessionToDto(StudySession session, bool includeLayouts) =>
        new(session.Id, session.ActiveComponentId, session.Components.Select(c => new ComponentPackageDto(
            c.Id, c.Index, c.Kind.ToString(), c.Quiz is null ? null : MapQuizToDto(c.Quiz, includeLayouts),
            c.ArticleBlocks.Select(b => new ArticleBlockPackageDto(
                b.Id, b.Index, b.Kind.ToString(), b.TextContent, b.ImagePath,
                b.Caption, b.Alt,
                b.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(b.CalloutTone.Value) : null,
                b.CalloutTitle,
                b.RefKey,
                b.PayloadJson)).ToList(),
            includeLayouts ? c.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
            c.Title,
            c.RefKey,
            c.LinkCards.Count > 0 ? c.LinkCards.ToList() : null)).ToList(),
            session.Name, session.Description);

    public static QuizPackageDto MapQuizToDto(Quiz quiz, bool includeLayouts) =>
        new(quiz.Id, quiz.Type.ToString(), quiz.Questions.Select(q => q switch
        {
            McqQuestion m => new QuestionPackageDto(m.Id, m.Index, Question.ToWireString(m.Type), m.Text, m.MaxOptions, m.IsMultiCorrect,
                m.Options.Select(o => new OptionPackageDto(o.Index, o.Text, o.ImagePath, o.IsCorrect)).ToList(),
                null, null, includeLayouts ? m.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
                m.ImagePath, m.Explanation, m.RefKey, m.PayloadJson),
            FlashcardQuestion f => new QuestionPackageDto(f.Id, f.Index, Question.ToWireString(f.Type), null, 0, false, [],
                new SidePackageDto(f.Front.Text, f.Front.ImagePath, f.Front.Position.ToString(), f.Front.IsPositionExplicit),
                new SidePackageDto(f.Back.Text, f.Back.ImagePath, f.Back.Position.ToString(), f.Back.IsPositionExplicit),
                includeLayouts ? f.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
                null, null, f.RefKey, f.PayloadJson),
            PayloadQuestion p => new QuestionPackageDto(p.Id, p.Index, Question.ToWireString(p.Type), null, 0, false, [],
                null, null, includeLayouts ? p.LayoutOverrides.ToDictionary(x => x.Key, x => x.Value) : null,
                null, null, p.RefKey, p.PayloadJson),
            _ => throw new InvalidOperationException("Unsupported question type.")
        }).ToList(),
        string.IsNullOrWhiteSpace(quiz.Name) ? null : quiz.Name,
        string.IsNullOrWhiteSpace(quiz.Description) ? null : quiz.Description);

    public static async Task<Result<string>> WritePackageAsync<TWorkspace>(
        string id,
        string kind,
        string storageDirectory,
        TWorkspace workspaceDto,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyList<string> assetRelativePaths,
        string? outputPath,
        string targetPlatform,
        bool includeLayouts,
        ChainTransactionManager? transactionManager,
        IWorkingDirectoryProvider? workingDirectoryProvider,
        CancellationToken cancellationToken)
    {
        var normalizedPlatform = string.Equals(targetPlatform, "android", StringComparison.OrdinalIgnoreCase) ? "android" : "desktop";
        var resolvedOut = ResolvePackageOutputPath(id, storageDirectory, outputPath, workingDirectoryProvider);
        transactionManager?.NotifyOutputFileMutating(resolvedOut);
        var outDir = Path.GetDirectoryName(resolvedOut);
        if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);

        var distinctAssets = assetRelativePaths.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var resolvedAssets = new List<string>(distinctAssets.Count);

        foreach (var relAsset in distinctAssets)
        {
            if (!PathConfinement.TryResolveInside(storageDirectory, relAsset, out var src))
                return new Error("Asset.InvalidPath", $"Asset path escapes or is invalid for workspace: '{relAsset}'.", ErrorType.Validation);
            if (!File.Exists(src))
                return new Error("Export.MissingAsset", $"Referenced asset '{src}' is missing.", ErrorType.Validation);
            resolvedAssets.Add(src);
        }

        var manifest = new PackageManifest(CurrentPackageVersion, kind, id, DateTimeOffset.UtcNow.ToString("O"), distinctAssets, normalizedPlatform);
        var tempOut = Path.Combine(outDir ?? workingDirectoryProvider?.GetCurrentDirectory() ?? Directory.GetCurrentDirectory(), $".{Path.GetFileName(resolvedOut)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var fileStream = new FileStream(tempOut, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                await WriteJsonEntryAsync(archive, "manifest.json", manifest, cancellationToken);
                await WriteJsonEntryAsync(archive, "workspace.json", workspaceDto, cancellationToken);
                if (includeLayouts)
                {
                    var layoutDict = layouts.ToDictionary(kv => kv.Key, kv => kv.Value.Values.ToDictionary(x => x.Key, x => x.Value), StringComparer.OrdinalIgnoreCase);
                    await WriteJsonEntryAsync(archive, "layouts.json", layoutDict, cancellationToken);
                }
                var srcAssetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(storageDirectory, "assets")));
                var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                foreach (var src in resolvedAssets)
                {
                    var fullSrc = Path.GetFullPath(src);
                    var relUnderAssets = fullSrc.StartsWith(srcAssetsRoot + Path.DirectorySeparatorChar, pathComparison)
                        ? Path.GetRelativePath(srcAssetsRoot, fullSrc).Replace('\\', '/')
                        : Path.GetFileName(fullSrc);
                    if (!PathConfinement.TryResolveInside(storageDirectory, $"assets/{relUnderAssets}", out _))
                        continue;
                    var entry = archive.CreateEntry($"assets/{relUnderAssets}", CompressionLevel.Optimal);
                    await using var entryStream = entry.Open();
                    await using var srcStream = File.OpenRead(src);
                    await srcStream.CopyToAsync(entryStream, cancellationToken);
                }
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
}
