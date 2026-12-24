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
    bool IncludeMelomgGuidance = true,
    bool MelomgRuntimeReady = true,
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
    ICliCommandCatalog? cliCommandCatalog = null)
{
    public async Task<Result<BuildAgentPromptResponse>> HandleAsync(
        BuildAgentPromptQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var meta = metadataProvider.GetMetadata();
        DraftWorkflowMode? modeOverride = null;
        if (!string.IsNullOrWhiteSpace(query.Mode))
        {
            if (!DraftEnumParser.TryParseWorkflowMode(query.Mode, out var parsedMode))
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
            effectiveWorkspace = !string.IsNullOrWhiteSpace(query.WorkspacePath)
                ? NormalizeDir(query.WorkspacePath)
                : (!string.IsNullOrWhiteSpace(snapshot.WorkingDirectory) ? snapshot.WorkingDirectory.Trim() : null);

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
            MelomgAvailable: query.IncludeMelomgGuidance,
            MelomgRuntimeReady: query.MelomgRuntimeReady,
            EducatorRole: query.EducatorRole));

        string? writtenPath = null;
        if (!string.IsNullOrWhiteSpace(query.OutputFilePath))
        {
            writtenPath = Path.GetFullPath(query.OutputFilePath);
            var outputText = query.PlainText ? rendered.PlainText : rendered.Markdown;
            await fileStore.WriteAllTextAtomicAsync(writtenPath, outputText, cancellationToken);
        }

        return Result<BuildAgentPromptResponse>.Success(new BuildAgentPromptResponse(
            Version: meta.Version,
            Markdown: rendered.Markdown,
            PlainText: rendered.PlainText,
            SpecTopics: GetSchemaHandler.SupportedTopics,
            ApproximateTokens: rendered.ApproximateTokens,
            CharacterCount: rendered.CharacterCount,
            Readiness: rendered.Readiness,
            WrittenPath: writtenPath,
            Commands: cliCommandCatalog?.Verbs));
    }

    private string NormalizeDir(string? explicitPath) =>
        Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(explicitPath));
}
