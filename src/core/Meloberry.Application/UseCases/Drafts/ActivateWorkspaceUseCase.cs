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
    string? Source = null);

public sealed record ActivateWorkspaceResponse(
    string WorkspacePath,
    WorkspaceDraftSnapshot Draft,
    string AgentsMdPath,
    string ControlBatPath,
    bool CliResolved,
    string? CliPath);

public sealed class ActivateWorkspaceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    GetPrimeGuideHandler primeGuideHandler,
    IWorkspaceAgentBridgeWriter agentBridgeWriter,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null)
{
    public const string ControlShimInvocation = @".\mby-pc.bat";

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
                ExtraSections: [BuildLiveGuiControlSection(ControlShimInvocation, containerWire)]),
            cancellationToken);

        if (!primeRes.IsSuccess)
            return primeRes.Error!;

        var bridgeRes = await agentBridgeWriter.WriteControlShimAsync(fullWs, cancellationToken);
        if (!bridgeRes.IsSuccess)
            return bridgeRes.Error!;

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
            ControlBatPath: bridgeRes.Value.ControlBatPath,
            CliResolved: bridgeRes.Value.CliResolved,
            CliPath: bridgeRes.Value.CliPath);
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

    private static string BuildLiveGuiControlSection(string cliPrefix, string containerWire) =>
        $$"""
        ## 5. Live GUI Control Bridge (`{{cliPrefix}}`)

        This workspace is connected to Meloberry's live draft organizer via `{{cliPrefix}}` (automatically sets `MBY_AGENT=1`, `MBY_SIGNAL=1`, `MBY_SIGNAL_DIR`, and binds `--workspace` to this folder).

        - **Inspect current draft & readiness**:
          - `{{cliPrefix}} draft get --json`
          - `{{cliPrefix}} check --readiness --json`
        - **Update metadata & components** (container: `{{containerWire}}`):
          - `{{cliPrefix}} draft patch --title "Module Title" --desc "Short summary" --json`
          - `{{cliPrefix}} draft comp add article --title "Overview" --json`
          - `{{cliPrefix}} draft comp add quiz --title "Review Quiz" --json`
          - `{{cliPrefix}} draft comp rename <compId> "New Title" --json`
          - `{{cliPrefix}} draft comp move <compId> <0-based-index> --json`
          - `{{cliPrefix}} draft comp rm <compId> --json`
        - **Add, edit, and reorder schema boxes live**:
          - `{{cliPrefix}} draft spec add <compId> <topic> [--subtype <mode>] [--raw "<markdown>"] --json`
          - `{{cliPrefix}} draft spec set-content <compId> <specId> --raw "<markdown>" --json`
          - `{{cliPrefix}} draft spec set-content <compId> <specId> --file notes/part1.md --json`
          - `{{cliPrefix}} draft spec set-content <compId> <specId> --image assets/fig1.png --caption "Fig 1" --json`
          - `{{cliPrefix}} draft spec move <compId> <specId> <0-based-index> --json`
          - `{{cliPrefix}} draft spec move-to <srcCompId> <specId> <dstCompId> [0-based-index] --json`
          - `{{cliPrefix}} draft spec rm <compId> <specId> --json`
        - Every mutation through `{{cliPrefix}}` updates `.meloberry/draft.json` and emits `.mby-signal.txt` so the Meloberry GUI reflects your changes immediately.
        """;
}
