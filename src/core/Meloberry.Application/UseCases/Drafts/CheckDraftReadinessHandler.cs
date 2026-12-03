using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;

namespace Meloberry.Application.UseCases.Drafts;

public sealed record CheckDraftReadinessQuery(
    string? WorkspacePath = null,
    string? BlueprintFilePath = null,
    string? InlineBlueprintJson = null);

public sealed class CheckDraftReadinessHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IDraftContentValidator? contentValidator = null)
{
    public async Task<Result<DraftReadinessReport>> HandleAsync(
        CheckDraftReadinessQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.InlineBlueprintJson is not null || !string.IsNullOrWhiteSpace(query.BlueprintFilePath))
        {
            string rawJson;
            if (query.InlineBlueprintJson is not null)
            {
                rawJson = query.InlineBlueprintJson.TrimStart('\uFEFF');
            }
            else
            {
                var path = query.BlueprintFilePath!.Trim();
                if (!workingDirectoryProvider.FileExists(path))
                    return new Error("Json.FileNotFound", $"Blueprint file '{path}' was not found.", ErrorType.NotFound);
                rawJson = (await File.ReadAllTextAsync(path, cancellationToken)).TrimStart('\uFEFF');
            }

            if (string.IsNullOrWhiteSpace(rawJson))
                return new Error("Json.ParseError", "Blueprint JSON payload cannot be empty.", ErrorType.Validation);

            WorkspaceDraftSnapshot? snapshot;
            try
            {
                snapshot = JsonSerializer.Deserialize<WorkspaceDraftSnapshot>(rawJson, DraftValidationHelpers.JsonOptions);
            }
            catch (JsonException ex)
            {
                return new Error("Json.ParseError", $"Invalid blueprint JSON: {ex.Message}", ErrorType.Validation, Path: ex.Path);
            }

            if (snapshot is null)
                return new Error("Json.ParseError", "Blueprint JSON payload cannot be null.", ErrorType.Validation);

            var draftFromBlueprint = WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: query.WorkspacePath);
            var bpReport = draftFromBlueprint.EvaluateReadiness();
            return await EnrichReadinessWithValidationAsync(
                workingDirectoryProvider, contentValidator, draftFromBlueprint, query.WorkspacePath, bpReport, cancellationToken);
        }

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, query.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;

        var draft = await draftRepository.LoadOrCreateDefaultAsync(wsRes.Value, cancellationToken);
        var report = draft.EvaluateReadiness();
        return await EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, draft, wsRes.Value, report, cancellationToken);
    }

    internal static async Task<DraftReadinessReport> EnrichReadinessWithValidationAsync(
        IWorkingDirectoryProvider? workingDirectoryProvider,
        IDraftContentValidator? contentValidator,
        WorkspaceDraft draft,
        string? workspaceDir,
        DraftReadinessReport report,
        CancellationToken cancellationToken)
    {
        if (contentValidator is null ||
            string.IsNullOrWhiteSpace(workspaceDir) ||
            !(workingDirectoryProvider?.DirectoryExists(workspaceDir) ?? Directory.Exists(workspaceDir)))
        {
            return report;
        }

        var issues = await contentValidator.ValidateDraftAsync(draft, workspaceDir, cancellationToken);
        if (issues.Count == 0)
            return report;

        var issueMap = new Dictionary<(string CompId, string SpecId), DraftSpecValidationIssue>();
        foreach (var issue in issues)
        {
            issueMap.TryAdd((issue.ComponentId, issue.SpecId), issue);
        }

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
            InvalidSpecs = invalidCount,
            Components = updatedComponents
        };
    }
}
