using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Packaging;

public sealed record ExportPackageCommand(
    string Address,
    string? OutputPath = null,
    string TargetPlatform = "desktop",
    bool IncludeLayout = false,
    IReadOnlyDictionary<string, QuestionOriginMetadata>? QuestionOrigins = null,
    bool SkipInvalid = false);
public sealed record ExportPackageResponse(
    string TargetId,
    string PackagePath,
    LintReportResponse LintReport,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<SkippedSessionItem>? SkippedItems = null);

public sealed record InspectPackageQuery(
    string PackagePath,
    bool IncludeCoverThumbnail = false,
    bool CheckConflicts = false,
    string? DestinationDirectory = null);

public sealed record ImportPackageCommand(
    string PackagePath,
    string? DestinationDirectory = null,
    PackageConflictPolicy ConflictPolicy = PackageConflictPolicy.Fail,
    bool ApplyGlobalLayouts = true);

public sealed record ImportPackageResponse(
    string ImportedId,
    string Kind,
    string StorageDirectory,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false,
    string PackageId = "",
    IReadOnlyList<ImportedWorkspaceInfo>? Sessions = null,
    IReadOnlyDictionary<string, string>? IdRemap = null);

public sealed class ExportPackageHandler(
    ILayoutRepository layoutRepository,
    LintHandler lintHandler,
    IPackageExporter packageExporter)
{
    public async Task<Result<ExportPackageResponse>> HandleAsync(ExportPackageCommand command, CancellationToken cancellationToken = default)
    {
        var platform = command.TargetPlatform.Trim().ToLowerInvariant();
        if (platform is not ("desktop" or "android"))
            return new Error("Export.InvalidPlatform", $"Invalid export target platform '{command.TargetPlatform}'. Use 'desktop' or 'android'.", ErrorType.Validation);

        var resolved = await lintHandler.LintAndResolveWorkspaceAsync(
            command.Address,
            "Export.TargetNotFound",
            $"Export target '{command.Address}' must be a valid Session ID.",
            cancellationToken,
            skipInvalid: command.SkipInvalid);
        if (!resolved.IsSuccess) return resolved.Error!;

        return await ExportResolvedCoreAsync(resolved.Value, command, platform, cancellationToken);
    }

    internal async Task<Result<ExportPackageResponse>> ExportResolvedWorkspaceAsync(
        StudySession? session,
        string storageDirectory,
        ExportPackageCommand command,
        LintReportResponse? precomputedLintReport = null,
        CancellationToken cancellationToken = default)
    {
        var platform = command.TargetPlatform.Trim().ToLowerInvariant();
        if (platform is not ("desktop" or "android"))
            return new Error("Export.InvalidPlatform", $"Invalid export target platform '{command.TargetPlatform}'. Use 'desktop' or 'android'.", ErrorType.Validation);

        if (session is null)
            return new Error("Export.TargetNotFound", $"Export target '{command.Address}' must be a valid Session ID.", ErrorType.NotFound);

        if (command.SkipInvalid)
        {
            var sanitized = await SessionRenderSanitizer.SanitizeAsync(session, [], storageDirectory, lintHandler, cancellationToken);
            if (!sanitized.IsSuccess) return sanitized.Error!;
            return await ExportResolvedCoreAsync(
                new ResolvedWorkspaceLint(
                    sanitized.Value.SanitizedSession,
                    storageDirectory,
                    sanitized.Value.LintReport,
                    sanitized.Value.SkippedItems.Count > 0 ? sanitized.Value.SkippedItems : null),
                command,
                platform,
                cancellationToken);
        }

        var report = precomputedLintReport ?? await lintHandler.LintSessionInMemoryAsync(session, storageDirectory, cancellationToken);
        if (report.ErrorCount > 0)
            return LintHandler.FailLint(session.Id, report);

        return await ExportResolvedCoreAsync(new ResolvedWorkspaceLint(session, storageDirectory, report), command, platform, cancellationToken);
    }

    private async Task<Result<ExportPackageResponse>> ExportResolvedCoreAsync(
        ResolvedWorkspaceLint ws,
        ExportPackageCommand command,
        string platform,
        CancellationToken cancellationToken)
    {
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        var wsId = ws.Session.Id;

        List<string>? warnings = null;
        if (!command.IncludeLayout && HasActiveLayoutOverrides([ws.Session], layouts))
        {
            warnings = ["Non-default layouts or entity overrides omitted (pass --include-layout to bundle)."];
        }

        var exportRes = await packageExporter.ExportSessionAsync(
            ws.Session, ws.StorageDirectory, layouts, command.OutputPath, platform, command.IncludeLayout, cancellationToken, command.QuestionOrigins);

        return exportRes.IsSuccess
            ? new ExportPackageResponse(wsId, exportRes.Value, ws.Report, platform, command.IncludeLayout, warnings, ws.SkippedItems)
            : exportRes.Error!;
    }

    internal static bool HasActiveLayoutOverrides(IEnumerable<StudySession> sessions, IReadOnlyDictionary<string, LayoutProfile> profiles)
    {
        bool hasEntityOverrides = sessions.Any(s => s.Components.Any(c =>
            c.LayoutOverrides.Count > 0 || (c.Quiz is not null && c.Quiz.Questions.Any(q => q.LayoutOverrides.Count > 0))));

        if (hasEntityOverrides) return true;

        return LayoutBoundsCatalog.AllValidTargets.Any(target =>
        {
            if (!profiles.TryGetValue(target, out var current)) return false;
            var def = LayoutProfile.CreateDefault(target).Value;
            return def.Values.Any(kv => !string.Equals(current.GetValue(kv.Key), kv.Value, StringComparison.OrdinalIgnoreCase));
        });
    }
}

public sealed class InspectPackageHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    IPackageExporter packageExporter)
{
    public Task<Result<PackageInspectionResult>> HandleAsync(
        InspectPackageQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var pkgPath = string.IsNullOrWhiteSpace(query.PackagePath)
            ? string.Empty
            : Path.IsPathRooted(query.PackagePath.Trim())
                ? Path.GetFullPath(query.PackagePath.Trim())
                : Path.GetFullPath(Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), query.PackagePath.Trim()));

        string? destDir = query.CheckConflicts
            ? (string.IsNullOrWhiteSpace(query.DestinationDirectory)
                ? storagePathProvider.SessionsDirectory
                : workingDirectoryProvider.NormalizeDirectoryPath(query.DestinationDirectory))
            : null;

        return packageExporter.InspectPackageAsync(
            pkgPath,
            query.IncludeCoverThumbnail,
            query.CheckConflicts,
            destDir,
            cancellationToken);
    }
}

public sealed class ImportPackageHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    IPackageExporter packageExporter)
{
    public async Task<Result<ImportPackageResponse>> HandleAsync(ImportPackageCommand command, CancellationToken cancellationToken = default)
    {
        var destDir = string.IsNullOrWhiteSpace(command.DestinationDirectory)
            ? storagePathProvider.SessionsDirectory
            : workingDirectoryProvider.NormalizeDirectoryPath(command.DestinationDirectory);
        var importRes = await packageExporter.ImportPackageAsync(
            command.PackagePath,
            destDir,
            applyGlobalLayouts: command.ApplyGlobalLayouts,
            conflictPolicy: command.ConflictPolicy,
            cancellationToken: cancellationToken);
        return importRes.IsSuccess
            ? new ImportPackageResponse(
                importRes.Value.Workspace.Id,
                importRes.Value.Kind,
                importRes.Value.Workspace.StorageDirectory,
                importRes.Value.TargetPlatform,
                importRes.Value.IncludedLayout,
                string.IsNullOrWhiteSpace(importRes.Value.PackageId) ? importRes.Value.Workspace.Id : importRes.Value.PackageId,
                importRes.Value.Sessions,
                importRes.Value.IdRemap)
            : importRes.Error!;
    }
}
