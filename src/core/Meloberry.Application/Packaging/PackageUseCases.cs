using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;

namespace Meloberry.Application.Packaging;

public sealed record ExportPackageCommand(string Address, string? OutputPath = null, string TargetPlatform = "desktop", bool IncludeLayout = false);
public sealed record ExportPackageResponse(string TargetId, string PackagePath, LintReportResponse LintReport, string TargetPlatform = "desktop", bool IncludedLayout = false, IReadOnlyList<string>? Warnings = null);
public sealed record ImportPackageCommand(string PackagePath, string? DestinationDirectory = null);
public sealed record ImportPackageResponse(
    string ImportedId,
    string Kind,
    string StorageDirectory,
    string TargetPlatform = "desktop",
    bool IncludedLayout = false);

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
            command.Address, "Export.TargetNotFound", $"Export target '{command.Address}' must be a valid Session or Quiz ID.", cancellationToken);
        if (!resolved.IsSuccess) return resolved.Error!;

        return await ExportResolvedCoreAsync(resolved.Value, command, platform, cancellationToken);
    }

    internal async Task<Result<ExportPackageResponse>> ExportResolvedWorkspaceAsync(
        StudySession? session,
        Quiz? quiz,
        string storageDirectory,
        ExportPackageCommand command,
        LintReportResponse? precomputedLintReport = null,
        CancellationToken cancellationToken = default)
    {
        var platform = command.TargetPlatform.Trim().ToLowerInvariant();
        if (platform is not ("desktop" or "android"))
            return new Error("Export.InvalidPlatform", $"Invalid export target platform '{command.TargetPlatform}'. Use 'desktop' or 'android'.", ErrorType.Validation);

        if (session is null && quiz is null)
            return new Error("Export.TargetNotFound", $"Export target '{command.Address}' must be a valid Session or Quiz ID.", ErrorType.NotFound);

        var report = precomputedLintReport ?? (session is not null
            ? await lintHandler.LintSessionInMemoryAsync(session, storageDirectory, cancellationToken)
            : await lintHandler.LintQuizInMemoryAsync(quiz!, storageDirectory, cancellationToken));
        var wsId = session?.Id ?? quiz!.Id;
        if (report.ErrorCount > 0)
            return LintHandler.FailLint(wsId, report);

        return await ExportResolvedCoreAsync(new ResolvedWorkspaceLint(session, quiz, storageDirectory, report), command, platform, cancellationToken);
    }

    private async Task<Result<ExportPackageResponse>> ExportResolvedCoreAsync(
        ResolvedWorkspaceLint ws,
        ExportPackageCommand command,
        string platform,
        CancellationToken cancellationToken)
    {
        var layouts = await layoutRepository.GetAllProfilesAsync(cancellationToken);
        var wsId = ws.Session?.Id ?? ws.Quiz!.Id;

        List<string>? warnings = null;
        if (!command.IncludeLayout && HasActiveLayoutOverrides(ws, layouts))
        {
            warnings = ["Non-default layouts or entity overrides omitted (pass --include-layout to bundle)."];
        }

        var exportRes = ws.Session is not null
            ? await packageExporter.ExportSessionAsync(ws.Session, ws.StorageDirectory, layouts, command.OutputPath, platform, command.IncludeLayout, cancellationToken)
            : await packageExporter.ExportQuizAsync(ws.Quiz!, ws.StorageDirectory, layouts, command.OutputPath, platform, command.IncludeLayout, cancellationToken);

        return exportRes.IsSuccess
            ? new ExportPackageResponse(wsId, exportRes.Value, ws.Report, platform, command.IncludeLayout, warnings)
            : exportRes.Error!;
    }

    private static bool HasActiveLayoutOverrides(ResolvedWorkspaceLint ws, IReadOnlyDictionary<string, LayoutProfile> profiles)
    {
        bool hasEntityOverrides = ws.Session is not null
            ? ws.Session.Components.Any(c =>
                c.LayoutOverrides.Count > 0 || (c.Quiz is not null && c.Quiz.Questions.Any(q => q.LayoutOverrides.Count > 0)))
            : ws.Quiz!.Questions.Any(q => q.LayoutOverrides.Count > 0);

        if (hasEntityOverrides) return true;

        return LayoutBoundsCatalog.AllValidTargets.Any(target =>
        {
            if (!profiles.TryGetValue(target, out var current)) return false;
            var def = LayoutProfile.CreateDefault(target).Value;
            return def.Values.Any(kv => !string.Equals(current.GetValue(kv.Key), kv.Value, StringComparison.OrdinalIgnoreCase));
        });
    }
}

public sealed class ImportPackageHandler(IWorkingDirectoryProvider workingDirectoryProvider, IPackageExporter packageExporter)
{
    public async Task<Result<ImportPackageResponse>> HandleAsync(ImportPackageCommand command, CancellationToken cancellationToken = default)
    {
        var destDir = workingDirectoryProvider.NormalizeDirectoryPath(command.DestinationDirectory);
        var importRes = await packageExporter.ImportPackageAsync(command.PackagePath, destDir, cancellationToken: cancellationToken);
        return importRes.IsSuccess
            ? new ImportPackageResponse(
                importRes.Value.Workspace.Id,
                importRes.Value.Workspace.Kind,
                importRes.Value.Workspace.StorageDirectory,
                importRes.Value.TargetPlatform,
                importRes.Value.IncludedLayout)
            : importRes.Error!;
    }
}
