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
    bool EnsureDefaultComponent = false,
    bool EmitSignal = false,
    string? Source = null,
    bool WriteAgentsMd = true,
    bool IncludeMelomgGuidance = true,
    bool MelomgRuntimeReady = true,
    string? SourcePackagePath = null);

public sealed record ActivateWorkspaceResponse(
    string WorkspacePath,
    WorkspaceDraftSnapshot Draft,
    string? AgentsMdPath,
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
            var addRes = draft.AddComponent(BlueprintComponentKind.Article, "Article 1");
            if (!addRes.IsSuccess)
                return addRes.Error!;
        }

        await draftRepository.SaveAsync(fullWs, draft, cancellationToken);

        const string containerWire = "session";
        var agentsMdPath = Path.Combine(fullWs, "AGENTS.md");
        string? writtenAgentsPath = null;
        bool agentsExists;

        if (command.WriteAgentsMd)
        {
            var extraSections = new List<string>
            {
                BuildLiveCliWorkflowSection(ControlShimInvocation, containerWire, command.IncludeMelomgGuidance, command.MelomgRuntimeReady)
            };
            if (!string.IsNullOrWhiteSpace(command.SourcePackagePath))
            {
                extraSections.Add(BuildEditingExistingPackageSection(ControlShimInvocation, command.SourcePackagePath.Trim()));
            }

            var primeRes = await primeGuideHandler.HandleAsync(
                new GetPrimeGuideQuery(
                    Topics: null,
                    Container: containerWire,
                    Format: "agents-md",
                    CliPrefix: ControlShimInvocation,
                    AuthoringFormat: MapAuthoringFormatToWire(draft.AuthoringFormat),
                    WorkspacePath: fullWs,
                    OutputFilePath: agentsMdPath,
                    ExtraSections: extraSections,
                    IncludeMelomgGuidance: command.IncludeMelomgGuidance,
                    MelomgRuntimeReady: command.MelomgRuntimeReady),
                cancellationToken);

            if (!primeRes.IsSuccess)
                return primeRes.Error!;

            writtenAgentsPath = primeRes.Value.WrittenPath ?? agentsMdPath;
            agentsExists = true;
        }
        else
        {
            agentsExists = workingDirectoryProvider.FileExists(agentsMdPath);
        }

        var resolvedCli = agentBridgeWriter?.ResolveCliExecutablePath();

        if (command.EmitSignal)
        {
            await DraftSignalPublisher.PublishAsync(
                signalWriter,
                signalPolicy: null,
                eventBus,
                fullWs,
                op: "activate",
                summary: $"Activated workspace ({containerWire}).",
                source: command.Source,
                emitSignal: true,
                suppressSignal: false,
                signalDirectory: fullWs,
                cancellationToken: cancellationToken);
        }

        var snapshot = draft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs };
        return new ActivateWorkspaceResponse(
            WorkspacePath: fullWs,
            Draft: snapshot,
            AgentsMdPath: writtenAgentsPath,
            CliResolved: !string.IsNullOrWhiteSpace(resolvedCli),
            CliPath: resolvedCli);
    }

    private static string MapAuthoringFormatToWire(DraftAuthoringFormat format) => format switch
    {
        DraftAuthoringFormat.SingleMarkdown => "singleMarkdown",
        DraftAuthoringFormat.Json => "json",
        _ => "markdownDirectory"
    };

    public static string BuildLiveCliWorkflowSection(
        string cliPrefix,
        string containerWire,
        bool includeMelomg = true,
        bool melomgRuntimeReady = true)
    {
        var pdfLines = includeMelomg
            ? $"""
              - **PDF Figure Extraction (`{cliPrefix} pdf`)**:
                - `{cliPrefix} pdf status --json`
                -{(melomgRuntimeReady ? "" : $" `{cliPrefix} pdf install` *(run once before indexing/extracting)*\n  -")} `{cliPrefix} pdf index <pdf> --workspace . --json`
                - `{cliPrefix} pdf extract <pdf|docId> [selectors...] --workspace . --json`
                - `{cliPrefix} pdf masks <figureId> --json`
              """
            : "- **PDF Figure Extraction**: `melomg` is not installed in this environment; reference images directly from `./assets/` or ask the user to extract figures in Meloberry Studio.";

        return $$"""
        ## 5. Live CLI & Workspace Sync Workflow

        - **Primary CLI (`{{cliPrefix}}`)** (container: `{{containerWire}}`, CWD/workspace-scoped):
          - `{{cliPrefix}} draft get --workspace . --json`
          - `{{cliPrefix}} draft batch ./draft-plan.json --workspace . --json`
          - `{{cliPrefix}} check --readiness --workspace . --json`
          - `{{cliPrefix}} draft finalize --workspace . --all-themes --verify --json`
          - `{{cliPrefix}} draft sync ./study_src/ --workspace . --json`
        - **Live Studio Sync**: `{{cliPrefix}} draft` and `{{cliPrefix}} pdf extract` append structured events to `.meloberry/events.jsonl` by default (opt out with `--no-signal` or `MBY_SIGNAL=0`). Meloberry Studio tails new events and `./assets/` changes live.
        {{pdfLines}}
        """;
    }

    public static string BuildEditingExistingPackageSection(string cliPrefix, string sourcePackagePath) =>
        $$"""
        ## 6. Editing Existing `.mbypkg` Package

        - **Source Package**: `{{sourcePackagePath}}`
        - This workspace was unpacked from an existing `.mbypkg` archive into `.meloberry/draft.json` and `./assets/`.
        - Inspect and edit the draft using `{{cliPrefix}} draft get --workspace . --json` and `{{cliPrefix}} draft batch ./draft-plan.json --workspace . --json`.
        - **Re-export & overwrite the original `.mbypkg`**:
          - `{{cliPrefix}} draft finalize --workspace . --export-target mbypkg --package-out "{{sourcePackagePath}}" --include-layout --json`
        - **Export to a new `.mbypkg` + WebApp** (without overwriting the original):
          - `{{cliPrefix}} draft finalize --workspace . --export-target both --all-themes --include-layout --json`
        """;
}
