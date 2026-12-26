using System.Globalization;
using Meloberry.Application.Analytics;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record BuildCramDeckCommand(
    int Limit = 30,
    string? WorkspaceId = null,
    bool LeechesOnly = false,
    string? OutputDirectory = null,
    bool IncludeAllThemes = true,
    string? ThemeOverride = null,
    bool PruneOrphans = false,
    IReadOnlyList<string>? WorkspaceIdsFilter = null);

public sealed record ExportCramDeckCommand(
    string TargetPlatform = "desktop",
    string? OutputPath = null,
    int Limit = 30,
    string? WorkspaceId = null,
    bool LeechesOnly = false,
    bool IncludeLayout = false,
    bool PruneOrphans = false,
    IReadOnlyList<string>? WorkspaceIdsFilter = null);

public sealed class BuildCramDeckWorkflow(
    IReviewScheduleStore reviewScheduleStore,
    BuildReviewDeckWorkflow reviewDeckWorkflow)
{
    public async Task<Result<BuildReviewDeckResponse>> BuildWebAppAsync(
        BuildCramDeckCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Limit < 1 || command.Limit > 500)
            return new Error("Review.InvalidLimit", $"Cram limit must be between 1 and 500 (received {command.Limit}).", ErrorType.Validation);

        var wsFilter = string.IsNullOrWhiteSpace(command.WorkspaceId) ? null : command.WorkspaceId.Trim();
        var weakDiagnostics = await reviewScheduleStore.GetWeakCardDiagnosticsAsync(
            wsFilter,
            limit: Math.Min(200, Math.Max(command.Limit * 2, 50)),
            leechesOnly: command.LeechesOnly,
            workspaceIdsFilter: command.WorkspaceIdsFilter,
            cancellationToken: cancellationToken);

        var candidates = weakDiagnostics
            .Select(c => (c.WorkspaceId, c.QuestionId))
            .ToList();

        var scopeLabel = command.LeechesOnly ? "Leech Focus Cram" : "Weakest Items Cram";
        var title = $"{scopeLabel} — {DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        return await reviewDeckWorkflow.BuildCustomDeckWebAppAsync(
            candidates,
            command.Limit,
            title: title,
            componentTitle: command.LeechesOnly ? "Leech Focus Drill (Practice Mode)" : "Exam Cram Drill (Practice Mode)",
            descriptionPrefix: "Non-destructive exam cram drill",
            sessionMode: SessionModes.Cram,
            outputDirectory: command.OutputDirectory,
            defaultFolderName: "mby_cram_web",
            includeAllThemes: command.IncludeAllThemes,
            themeOverride: command.ThemeOverride,
            pruneOrphans: command.PruneOrphans,
            emptyErrorCode: "Review.NoCramCards",
            emptyErrorMessage: command.LeechesOnly
                ? "No active leech cards matched the requested scope."
                : "No tracked cards are available to build a cram deck yet.",
            cancellationToken: cancellationToken);
    }

    public async Task<Result<ExportReviewDeckResponse>> ExportPackageAsync(
        ExportCramDeckCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Limit < 1 || command.Limit > 500)
            return new Error("Review.InvalidLimit", $"Cram limit must be between 1 and 500 (received {command.Limit}).", ErrorType.Validation);

        var wsFilter = string.IsNullOrWhiteSpace(command.WorkspaceId) ? null : command.WorkspaceId.Trim();
        var weakDiagnostics = await reviewScheduleStore.GetWeakCardDiagnosticsAsync(
            wsFilter,
            limit: Math.Min(200, Math.Max(command.Limit * 2, 50)),
            leechesOnly: command.LeechesOnly,
            workspaceIdsFilter: command.WorkspaceIdsFilter,
            cancellationToken: cancellationToken);

        var candidates = weakDiagnostics
            .Select(c => (c.WorkspaceId, c.QuestionId))
            .ToList();

        var scopeLabel = command.LeechesOnly ? "Leech Focus Cram" : "Weakest Items Cram";
        var title = $"{scopeLabel} — {DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        return await reviewDeckWorkflow.ExportCustomDeckPackageAsync(
            candidates,
            command.Limit,
            title: title,
            componentTitle: command.LeechesOnly ? "Leech Focus Drill (Practice Mode)" : "Exam Cram Drill (Practice Mode)",
            descriptionPrefix: "Non-destructive exam cram drill",
            targetPlatform: command.TargetPlatform,
            outputPath: command.OutputPath,
            defaultFileNamePrefix: "cram",
            includeLayout: command.IncludeLayout,
            pruneOrphans: command.PruneOrphans,
            emptyErrorCode: "Review.NoCramCards",
            emptyErrorMessage: command.LeechesOnly
                ? "No active leech cards matched the requested scope."
                : "No tracked cards are available to build a cram deck yet.",
            cancellationToken: cancellationToken);
    }
}
