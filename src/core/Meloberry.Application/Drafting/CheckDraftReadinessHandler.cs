using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Drafting;

public sealed record CheckDraftReadinessQuery(
    string? WorkspacePath = null,
    string? BlueprintFilePath = null,
    string? InlineBlueprintJson = null);

public sealed class CheckDraftReadinessHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IDraftContentValidator contentValidator)
{
    public async Task<Result<DraftReadinessReport>> HandleAsync(
        CheckDraftReadinessQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.InlineBlueprintJson is not null || !string.IsNullOrWhiteSpace(query.BlueprintFilePath))
        {
            var rawRes = await JsonInputLoader.ReadInlineOrWorkspaceFileAsync(
                workingDirectoryProvider,
                query.InlineBlueprintJson,
                query.BlueprintFilePath,
                entityLabel: "Blueprint",
                missingInputErrorCode: "Draft.InvalidInput",
                missingInputMessage: "Provide a blueprint JSON file path or inline blueprint JSON.",
                cancellationToken: cancellationToken);
            if (!rawRes.IsSuccess) return rawRes.Error!;

            var snapRes = JsonInputLoader.Deserialize<WorkspaceDraftSnapshot>(
                rawRes.Value,
                DraftValidationHelpers.JsonOptions,
                entityLabel: "Blueprint");
            if (!snapRes.IsSuccess) return snapRes.Error!;

            var draftFromBlueprint = WorkspaceDraft.Rehydrate(snapRes.Value, workingDirectoryOverride: query.WorkspacePath);
            var bpReport = draftFromBlueprint.EvaluateReadiness();
            return await EnrichReadinessWithValidationAsync(
                workingDirectoryProvider, contentValidator, draftFromBlueprint, query.WorkspacePath, bpReport, cancellationToken);
        }

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, query.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(wsRes.Value, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;

        var report = draftRes.Value.EvaluateReadiness();
        return await EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, draftRes.Value, wsRes.Value, report, cancellationToken);
    }

    internal static async Task<DraftReadinessReport> EnrichReadinessWithValidationAsync(
        IWorkingDirectoryProvider workingDirectoryProvider,
        IDraftContentValidator contentValidator,
        WorkspaceDraft draft,
        string? workspaceDir,
        DraftReadinessReport report,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workspaceDir) ||
            !workingDirectoryProvider.DirectoryExists(workspaceDir))
        {
            return report;
        }

        var issues = await contentValidator.ValidateDraftAsync(draft, workspaceDir, cancellationToken);
        if (issues.Count == 0)
            return report;

        var issueMap = new Dictionary<(string CompId, string SpecId), DraftSpecValidationIssue>();
        var warnings = new List<DraftValidationWarning>();
        foreach (var issue in issues)
        {
            if (string.Equals(issue.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(new DraftValidationWarning(issue.ComponentId, issue.SpecId, issue.ErrorCode, issue.Message));
            }
            else
            {
                issueMap.TryAdd((issue.ComponentId, issue.SpecId), issue);
            }
        }

        if (issueMap.Count == 0)
            return warnings.Count > 0 ? report with { Warnings = warnings } : report;

        int invalidCount = 0;
        var updatedComponents = new List<DraftComponentReadiness>(report.Components.Count);
        foreach (var comp in report.Components)
        {
            var updatedSpecs = new List<DraftSpecReadinessItem>(comp.Specs.Count);
            foreach (var spec in comp.Specs)
            {
                if (spec.IsFilled && issueMap.TryGetValue((comp.ComponentId, spec.SpecId), out var issue))
                {
                    invalidCount++;
                    var reason = string.IsNullOrWhiteSpace(issue.Hint)
                        ? issue.Message
                        : $"{issue.Message} Hint: {issue.Hint}";
                    updatedSpecs.Add(spec with
                    {
                        IsValid = false,
                        ValidationErrorCode = issue.ErrorCode,
                        Reason = reason
                    });
                }
                else
                {
                    updatedSpecs.Add(spec);
                }
            }

            bool compReady = updatedSpecs.Count > 0 && updatedSpecs.All(s => s.IsFilled && s.IsValid);
            updatedComponents.Add(comp with
            {
                IsReady = compReady,
                Specs = updatedSpecs
            });
        }

        bool allReady = report.MissingSpecs == 0 &&
                        invalidCount == 0 &&
                        updatedComponents.Count > 0 &&
                        updatedComponents.All(c => c.IsReady);

        return report with
        {
            IsReady = allReady,
            Components = updatedComponents,
            InvalidSpecs = invalidCount,
            Warnings = warnings.Count > 0 ? warnings : null
        };
    }
}
