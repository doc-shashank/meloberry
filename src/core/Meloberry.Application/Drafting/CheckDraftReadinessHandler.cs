using System.Text.Json;
using Meloberry.Application.ContentSpecs;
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
    IDraftContentValidator contentValidator,
    ISessionIrLoader sessionIrLoader)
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

            if (LooksLikeCanonicalSessionIr(rawRes.Value))
            {
                var baseDir = ResolveBlueprintBaseDirectory(query);
                var irRes = await sessionIrLoader.LoadJsonAsync(
                    rawRes.Value,
                    baseDir,
                    sourceLabel: string.IsNullOrWhiteSpace(query.BlueprintFilePath) ? "blueprint.json" : query.BlueprintFilePath.Trim(),
                    cancellationToken);

                var irIssues = irRes.Issues
                    .Select(i => new DraftSpecValidationIssue(
                        ComponentId: i.ComponentId ?? "$",
                        SpecId: i.SpecId ?? i.Path,
                        ErrorCode: i.ErrorCode,
                        Message: $"{i.Path}: {i.Message}",
                        Hint: i.Hint))
                    .ToList();

                if (irRes.Document is null)
                {
                    if (irIssues.Count == 0)
                        return new Error("Draft.InvalidJson", "Unable to parse canonical Session IR JSON.", ErrorType.Validation);
                    var first = irIssues[0];
                    var capped = irIssues.Take(50).ToList();
                    var firstPath = irRes.Issues.Count > 0 ? irRes.Issues[0].Path : null;
                    return new Error(first.ErrorCode, first.Message, ErrorType.Validation, Path: firstPath, Hint: first.Hint,
                        Data: new DraftValidationErrorData(irIssues.Count, capped));
                }

                var projectedDraft = DraftValidationHelpers.ProjectDocumentToDraft(irRes.Document, baseDir);
                var irReport = projectedDraft.EvaluateReadiness();
                return await EnrichReadinessWithValidationAsync(
                    workingDirectoryProvider, contentValidator, projectedDraft, baseDir, irReport, cancellationToken, irIssues);
            }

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

        var draftFilePath = Path.Combine(wsRes.Value, ".meloberry", "draft.json");
        if (!workingDirectoryProvider.FileExists(draftFilePath))
        {
            return new Error(
                "Draft.NotFound",
                $"No draft file found at '{draftFilePath}'.",
                ErrorType.NotFound,
                Hint: "Initialize a draft with 'mby draft comp add ...' or pass '--blueprint <file>'.");
        }

        var draftRes = await draftRepository.LoadOrCreateDefaultAsync(wsRes.Value, cancellationToken);
        if (!draftRes.IsSuccess) return draftRes.Error!;

        var report = draftRes.Value.EvaluateReadiness();
        return await EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, draftRes.Value, wsRes.Value, report, cancellationToken);
    }

    private string ResolveBlueprintBaseDirectory(CheckDraftReadinessQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.WorkspacePath))
            return workingDirectoryProvider.NormalizeDirectoryPath(query.WorkspacePath);
        if (!string.IsNullOrWhiteSpace(query.BlueprintFilePath) &&
            !string.Equals(query.BlueprintFilePath.Trim(), "-", StringComparison.Ordinal))
        {
            var resolvedFile = workingDirectoryProvider.ResolvePath(query.BlueprintFilePath.Trim());
            var dir = Path.GetDirectoryName(resolvedFile);
            if (!string.IsNullOrWhiteSpace(dir))
                return dir;
        }
        return workingDirectoryProvider.GetCurrentDirectory();
    }

    private static bool LooksLikeCanonicalSessionIr(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson.TrimStart('\uFEFF'));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static async Task<DraftReadinessReport> EnrichReadinessWithValidationAsync(
        IWorkingDirectoryProvider workingDirectoryProvider,
        IDraftContentValidator contentValidator,
        WorkspaceDraft draft,
        string? workspaceDir,
        DraftReadinessReport report,
        CancellationToken cancellationToken,
        IReadOnlyList<DraftSpecValidationIssue>? precomputedIssues = null)
    {
        var combinedIssues = new List<DraftSpecValidationIssue>();
        if (precomputedIssues is { Count: > 0 })
            combinedIssues.AddRange(precomputedIssues);

        if (!string.IsNullOrWhiteSpace(workspaceDir) &&
            workingDirectoryProvider.DirectoryExists(workspaceDir))
        {
            var contentIssues = await contentValidator.ValidateDraftAsync(draft, workspaceDir, cancellationToken);
            if (contentIssues.Count > 0)
                combinedIssues.AddRange(contentIssues);
        }

        if (combinedIssues.Count == 0)
            return report;

        var issueMap = new Dictionary<(string CompId, string SpecId), DraftSpecValidationIssue>();
        var unmappedErrors = new List<DraftSpecValidationIssue>();
        var warnings = new List<DiagnosticWarning>();
        foreach (var issue in combinedIssues)
        {
            if (string.Equals(issue.Severity, "Warning", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(new DiagnosticWarning(issue.ErrorCode, issue.Message, "Warning", ComponentId: issue.ComponentId, SpecId: issue.SpecId));
            }
            else if (!issueMap.ContainsKey((issue.ComponentId, issue.SpecId)))
            {
                issueMap[(issue.ComponentId, issue.SpecId)] = issue;
            }
        }

        if (issueMap.Count == 0)
            return warnings.Count > 0 ? report with { Warnings = warnings } : report;

        int invalidCount = 0;
        var matchedKeys = new HashSet<(string CompId, string SpecId)>();
        var updatedComponents = new List<DraftComponentReadiness>(report.Components.Count);
        foreach (var comp in report.Components)
        {
            var updatedSpecs = new List<DraftSpecReadinessItem>(comp.Specs.Count);
            foreach (var spec in comp.Specs)
            {
                if (issueMap.TryGetValue((comp.ComponentId, spec.SpecId), out var issue))
                {
                    matchedKeys.Add((comp.ComponentId, spec.SpecId));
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

        foreach (var kv in issueMap)
        {
            if (!matchedKeys.Contains(kv.Key))
                unmappedErrors.Add(kv.Value);
        }

        invalidCount += unmappedErrors.Count;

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
