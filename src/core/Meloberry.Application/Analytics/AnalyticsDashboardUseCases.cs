using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Analytics;

public sealed record GetAnalyticsDashboardQuery(
    string? WorkspaceId = null,
    int? WindowDays = 30,
    DateTimeOffset? AsOfUtc = null,
    int LeechThreshold = ReviewCardState.DefaultLeechThreshold,
    IReadOnlyList<string>? WorkspaceIdsFilter = null);

public sealed record SetExamTargetCommand(
    string WorkspaceId,
    string ExamName,
    DateTimeOffset TargetDateUtc,
    int DailyCap = 40);

public sealed record DeleteExamTargetCommand(string WorkspaceId);

public sealed record UpdateLeechThresholdCommand(int LeechThreshold);

public sealed class GetAnalyticsDashboardHandler(IReviewScheduleStore store)
{
    public async Task<Result<AnalyticsDashboardResponse>> HandleAsync(
        GetAnalyticsDashboardQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.WindowDays is { } w && w < 1)
            return new Error("Analytics.InvalidWindow", "Date window must be at least 1 day.", ErrorType.Validation);

        int threshold = Math.Clamp(query.LeechThreshold, 1, 50);
        var wsFilter = string.IsNullOrWhiteSpace(query.WorkspaceId) ? null : query.WorkspaceId.Trim();
        var snapshot = await store.GetDashboardSnapshotAsync(wsFilter, query.WindowDays, query.AsOfUtc, threshold, query.WorkspaceIdsFilter, cancellationToken);
        return snapshot;
    }
}

public sealed class ManageExamTargetsHandler(IReviewScheduleStore store)
{
    public async Task<Result<ExamTargetDto>> SetAsync(
        SetExamTargetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.WorkspaceId))
            return new Error("Analytics.InvalidWorkspaceId", "Workspace ID is required for exam target.", ErrorType.Validation);
        if (string.IsNullOrWhiteSpace(command.ExamName))
            return new Error("Analytics.InvalidExamName", "Exam name is required.", ErrorType.Validation);

        var targetDateUtc = command.TargetDateUtc.ToUniversalTime();
        var nowUtc = DateTimeOffset.UtcNow;
        var minAllowedDateUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        if (targetDateUtc < minAllowedDateUtc || targetDateUtc > nowUtc.AddYears(10))
        {
            return new Error(
                "Analytics.InvalidDate",
                $"Exam target date '{targetDateUtc:yyyy-MM-dd}' is outside the valid range (must not exceed 10 years in the future).",
                ErrorType.Validation);
        }

        int cap = Math.Clamp(command.DailyCap, 1, 500);
        var dto = new ExamTargetDto(
            command.WorkspaceId.Trim(),
            command.ExamName.Trim(),
            targetDateUtc,
            cap,
            nowUtc);
        await store.UpsertExamTargetAsync(dto, cancellationToken);
        return dto;
    }

    public async Task<Result<bool>> DeleteAsync(
        DeleteExamTargetCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.WorkspaceId))
            return new Error("Analytics.InvalidWorkspaceId", "Workspace ID is required.", ErrorType.Validation);

        return await store.DeleteExamTargetAsync(command.WorkspaceId.Trim(), cancellationToken);
    }

    public async Task<Result<IReadOnlyList<ExamTargetDto>>> ListAsync(
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        var wsFilter = string.IsNullOrWhiteSpace(workspaceId) ? null : workspaceId.Trim();
        return Result<IReadOnlyList<ExamTargetDto>>.Success(await store.GetExamTargetsAsync(wsFilter, cancellationToken));
    }

    public async Task<Result<int>> UpdateLeechThresholdAsync(
        UpdateLeechThresholdCommand command,
        CancellationToken cancellationToken = default)
    {
        int threshold = Math.Clamp(command.LeechThreshold, 1, 50);
        return await store.RecalculateLeechesAsync(threshold, cancellationToken);
    }
}
