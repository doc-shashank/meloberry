using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;

namespace Meloberry.Application.UseCases.Drafts;

public sealed record ActivateWorkspaceCommand(
    string? WorkspacePath = null,
    BlueprintContainerKind? Container = null,
    string? Title = null,
    bool HasTitle = false,
    string? Description = null,
    bool HasDescription = false,
    bool EnsureDefaultComponent = true,
    bool EmitSignal = false,
    string? Source = null,
    string? McpEndpointUrl = null);

public sealed record ActivateWorkspaceResponse(
    string WorkspacePath,
    WorkspaceDraftSnapshot Draft,
    string AgentsMdPath,
    string? ControlBatPath,
    bool CliResolved,
    string? CliPath);

public sealed class ActivateWorkspaceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    GetPrimeGuideHandler primeGuideHandler,
    IWorkspaceAgentBridgeWriter? agentBridgeWriter = null,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null)
{
    public const string ControlShimInvocation = "mby";

    public async Task<Result<ActivateWorkspaceResponse>> HandleAsync(
        ActivateWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        string fullWs;
        try
        {
            fullWs = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.WorkspacePath));
            if (string.IsNullOrWhiteSpace(fullWs))
                return DraftErrors.InvalidPath(command.WorkspacePath ?? string.Empty, "Workspace path cannot be empty.");
            Directory.CreateDirectory(fullWs);
        }
        catch (Exception ex)
        {
            return DraftErrors.InvalidPath(command.WorkspacePath ?? string.Empty, ex.Message);
        }

        var draft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);

        bool updateTitle = command.HasTitle || command.Title is not null;
        bool updateDescription = command.HasDescription || command.Description is not null;
        if (command.Container.HasValue || updateTitle || updateDescription)
        {
            var patchRes = draft.PatchMetadata(
                title: command.Title,
                hasTitle: updateTitle,
                description: command.Description,
                hasDescription: updateDescription,
                container: command.Container,
                authoringFormat: null,
                workflowMode: null,
                useMelomgForPdfs: null,
                allowPlaceholdersOnFinalize: null,
                sourceText: null,
                hasSourceText: false);
            if (!patchRes.IsSuccess)
                return patchRes.Error!;
        }

        if (command.EnsureDefaultComponent && draft.ResolveActiveComponents().Count == 0)
        {
            var defaultKind = draft.Container == BlueprintContainerKind.StandaloneQuiz
                ? BlueprintComponentKind.Quiz
                : BlueprintComponentKind.Article;
            var defaultTitle = defaultKind == BlueprintComponentKind.Quiz ? "Quiz 1" : "Article 1";
            var addRes = draft.AddComponent(defaultKind, defaultTitle);
            if (!addRes.IsSuccess)
                return addRes.Error!;
        }

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        var containerWire = MapContainerToPrimeWire(draft.Container);
        var agentsMdPath = Path.Combine(fullWs, "AGENTS.md");
        var primeRes = await primeGuideHandler.HandleAsync(
            new GetPrimeGuideQuery(
                Topics: null,
                Container: containerWire,
                Format: "agents-md",
                CliPrefix: ControlShimInvocation,
                AuthoringFormat: MapAuthoringFormatToWire(draft.AuthoringFormat),
                WorkspacePath: fullWs,
                OutputFilePath: agentsMdPath,
                ExtraSections: [BuildLiveGuiControlSection(ControlShimInvocation, containerWire, command.McpEndpointUrl)],
                McpEndpointUrl: command.McpEndpointUrl),
            cancellationToken);

        if (!primeRes.IsSuccess)
            return primeRes.Error!;

        var resolvedCli = agentBridgeWriter?.ResolveCliExecutablePath();

        string? signalPath = null;
        if (command.EmitSignal && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: fullWs,
                    Op: "activate",
                    Summary: $"Activated workspace ({containerWire}).",
                    Source: command.Source,
                    SignalDirectory: fullWs),
                cancellationToken);
        }

        if (command.EmitSignal)
        {
            eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
                WorkspacePath: fullWs,
                Op: "activate",
                Summary: $"Activated workspace ({containerWire}).",
                Source: command.Source,
                SignalPath: signalPath));
        }

        var snapshot = draft.ToSnapshot(agentsMdExistsOverride: true) with { WorkingDirectory = fullWs };
        return new ActivateWorkspaceResponse(
            WorkspacePath: fullWs,
            Draft: snapshot,
            AgentsMdPath: primeRes.Value.WrittenPath ?? agentsMdPath,
            ControlBatPath: null,
            CliResolved: !string.IsNullOrWhiteSpace(resolvedCli),
            CliPath: resolvedCli);
    }

    private static string MapContainerToPrimeWire(BlueprintContainerKind container) => container switch
    {
        BlueprintContainerKind.StandaloneArticle => "article",
        BlueprintContainerKind.StandaloneQuiz => "quiz",
        _ => "session"
    };

    private static string MapAuthoringFormatToWire(DraftAuthoringFormat format) => format switch
    {
        DraftAuthoringFormat.SingleMarkdown => "singleMarkdown",
        DraftAuthoringFormat.Json => "json",
        _ => "markdownDirectory"
    };

    public static string BuildLiveGuiControlSection(string cliPrefix, string containerWire, string? mcpEndpointUrl = null)
    {
        var effectiveMcp = string.IsNullOrWhiteSpace(mcpEndpointUrl) ? "http://127.0.0.1:47821/mcp" : mcpEndpointUrl.Trim();
        return $$"""
        ## 5. Live GUI MCP Server & CLI Fallback

        - **Meloberry GUI MCP Server** (`{{effectiveMcp}}`): Primary live bridge when Meloberry GUI is open.
          - Tools: `meloberry_get_workspace`, `meloberry_get_topic_syntax`, `meloberry_apply_plan`, `meloberry_check_readiness`, `meloberry_finalize`, `meloberry_pdf_index`, `meloberry_pdf_extract`, `meloberry_pdf_masks`.
          - Always prefer one-shot `meloberry_apply_plan` (upfront dry-run validation + paced live GUI animation) over sequential single-card calls.
        - **Standalone CLI fallback (`{{cliPrefix}}`)** (container: `{{containerWire}}`):
          - `{{cliPrefix}} draft get --workspace . --json`
          - `{{cliPrefix}} draft batch ./draft-plan.json --workspace . --signal --json`
          - `{{cliPrefix}} check --readiness --workspace . --json`
          - `{{cliPrefix}} draft finalize --workspace . --all-themes --verify --json`
          - `{{cliPrefix}} draft sync ./study_src/ --workspace . --signal --json`
        """;
    }
}
