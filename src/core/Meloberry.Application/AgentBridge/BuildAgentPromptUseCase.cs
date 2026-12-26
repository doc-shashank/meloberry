using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record BuildAgentPromptQuery(
    string? WorkspacePath = null,
    string? OutputFilePath = null,
    string? BlueprintFilePath = null,
    string? InlineBlueprintJson = null,
    string? Mode = null,
    bool PlainText = false,
    bool IncludePdfGuidance = true,
    bool PdfRuntimeReady = true,
    string? EducatorRole = null);

public sealed record BuildAgentPromptResponse(
    string Version,
    string Markdown,
    string PlainText,
    IReadOnlyList<string> SpecTopics,
    int ApproximateTokens,
    int CharacterCount,
    DraftReadinessReport Readiness,
    string? WrittenPath = null,
    IReadOnlyList<string>? Commands = null);

public sealed class BuildAgentPromptHandler(
    IHostMetadataProvider metadataProvider,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IDraftContentValidator contentValidator,
    IAgentBridgeFileStore fileStore,
    ICliCommandCatalog? cliCommandCatalog = null,
    GetSchemaHandler? schemaHandler = null)
{
    public async Task<Result<BuildAgentPromptResponse>> HandleAsync(
        BuildAgentPromptQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var meta = metadataProvider.GetMetadata();
        DraftWorkflowMode? modeOverride = null;
        if (query.Mode is not null)
        {
            if (string.IsNullOrWhiteSpace(query.Mode) ||
                !string.Equals(query.Mode, query.Mode.Trim(), StringComparison.Ordinal) ||
                !DraftEnumParser.TryParseWorkflowMode(query.Mode, out var parsedMode))
            {
                return Result<BuildAgentPromptResponse>.Failure(new Error(
                    "Cli.InvalidArgs",
                    $"Invalid --mode '{query.Mode}'. Use 'direct' or 'liveAgent'.",
                    ErrorType.Validation));
            }
            modeOverride = parsedMode;
        }

        WorkspaceDraft draft;
        string? effectiveWorkspace = null;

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

            var snapshot = snapRes.Value;
            if (!string.IsNullOrWhiteSpace(query.WorkspacePath))
            {
                effectiveWorkspace = NormalizeDir(query.WorkspacePath);
                if (!workingDirectoryProvider.DirectoryExists(effectiveWorkspace))
                    return DraftErrors.WorkspaceNotFound(effectiveWorkspace);
            }
            else
            {
                effectiveWorkspace = !string.IsNullOrWhiteSpace(snapshot.WorkingDirectory) ? snapshot.WorkingDirectory.Trim() : null;
            }

            draft = WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: effectiveWorkspace);
        }
        else
        {
            effectiveWorkspace = NormalizeDir(query.WorkspacePath);
            if (!workingDirectoryProvider.DirectoryExists(effectiveWorkspace))
                return DraftErrors.WorkspaceNotFound(effectiveWorkspace);

            var draftRes = await draftRepository.LoadOrCreateDefaultAsync(effectiveWorkspace, cancellationToken);
            if (!draftRes.IsSuccess) return draftRes.Error!;
            draft = draftRes.Value;
        }

        var effectiveMode = modeOverride ?? draft.WorkflowMode;
        if (effectiveMode == DraftWorkflowMode.Direct && !string.IsNullOrWhiteSpace(query.EducatorRole))
        {
            return Result<BuildAgentPromptResponse>.Failure(new Error(
                "Cli.InvalidArgs",
                "Option '--role' is only supported in 'liveAgent' mode, not 'direct' mode.",
                ErrorType.Validation));
        }

        bool agentsExists = draft.AgentsMdExists;
        if (!string.IsNullOrWhiteSpace(effectiveWorkspace))
        {
            var agentsPath = Path.Combine(effectiveWorkspace, "AGENTS.md");
            agentsExists = fileStore.FileExists(agentsPath) || draft.AgentsMdExists;
        }

        var finalSnapshot = draft.ToSnapshot(agentsMdExistsOverride: agentsExists);
        var rawReadiness = draft.EvaluateReadiness();
        var readiness = await CheckDraftReadinessHandler.EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, draft, effectiveWorkspace, rawReadiness, cancellationToken);

        var rendered = PromptRenderer.Render(new PromptRenderInput(
            Draft: finalSnapshot,
            Readiness: readiness,
            ModeOverride: modeOverride,
            PdfGuidanceEnabled: query.IncludePdfGuidance,
            PdfRuntimeReady: query.PdfRuntimeReady,
            EducatorRole: query.EducatorRole,
            PlainText: query.PlainText));

        string? writtenPath = null;
        if (!string.IsNullOrWhiteSpace(query.OutputFilePath))
        {
            writtenPath = workingDirectoryProvider.ResolvePath(query.OutputFilePath.Trim());
            var outputText = query.PlainText ? rendered.PlainText : rendered.Markdown;
            await fileStore.WriteAllTextAtomicAsync(writtenPath, outputText, cancellationToken);
        }

        return Result<BuildAgentPromptResponse>.Success(new BuildAgentPromptResponse(
            Version: meta.Version,
            Markdown: rendered.Markdown,
            PlainText: rendered.PlainText,
            SpecTopics: schemaHandler?.GetSupportedTopics() ?? GetSchemaHandler.SupportedTopics,
            ApproximateTokens: rendered.ApproximateTokens,
            CharacterCount: rendered.CharacterCount,
            Readiness: rendered.Readiness,
            WrittenPath: writtenPath,
            Commands: cliCommandCatalog?.Verbs));
    }

    private string NormalizeDir(string? explicitPath) =>
        Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(explicitPath));
}
