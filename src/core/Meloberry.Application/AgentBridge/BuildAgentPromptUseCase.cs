using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;

namespace Meloberry.Application.AgentBridge;

public sealed record BuildAgentPromptQuery(
    string? WorkspacePath = null,
    string? SessionId = null,
    string? OutputFilePath = null,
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
    SessionReadinessReport Readiness,
    string? WrittenPath = null,
    IReadOnlyList<string>? Commands = null);

public sealed class BuildAgentPromptHandler(
    IHostMetadataProvider metadataProvider,
    IWorkingDirectoryProvider workingDirectoryProvider,
    GetSessionEditorHandler getSessionEditorHandler,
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
        SessionWorkflowMode? modeOverride = null;
        if (query.Mode is not null)
        {
            if (string.IsNullOrWhiteSpace(query.Mode) ||
                !string.Equals(query.Mode, query.Mode.Trim(), StringComparison.Ordinal) ||
                !SessionEnumParser.TryParseWorkflowMode(query.Mode, out var parsedMode))
            {
                return Result<BuildAgentPromptResponse>.Failure(new Error(
                    "Cli.InvalidArgs",
                    $"Invalid --mode '{query.Mode}'. Use 'direct' or 'liveAgent'.",
                    ErrorType.Validation));
            }
            modeOverride = parsedMode;
        }

        SessionEditorSnapshot snapshot;
        SessionReadinessReport readiness;
        string? effectiveWorkspace;

        var editorRes = await getSessionEditorHandler.HandleAsync(
            new GetSessionEditorQuery(query.SessionId, query.WorkspacePath),
            cancellationToken);

        if (editorRes.IsSuccess)
        {
            snapshot = editorRes.Value.Session;
            readiness = editorRes.Value.Readiness;
            effectiveWorkspace = editorRes.Value.WorkspacePath;
        }
        else if (string.IsNullOrWhiteSpace(query.SessionId) && !string.IsNullOrWhiteSpace(query.WorkspacePath))
        {
            effectiveWorkspace = NormalizeDir(query.WorkspacePath);
            if (!workingDirectoryProvider.DirectoryExists(effectiveWorkspace))
                return SessionAuthoringErrors.WorkspaceNotFound(effectiveWorkspace);

            bool agentsExists = fileStore.FileExists(Path.Combine(effectiveWorkspace, "AGENTS.md"));
            snapshot = new SessionEditorSnapshot(
                SessionId: string.Empty,
                Title: Path.GetFileName(effectiveWorkspace),
                WorkingDirectory: effectiveWorkspace,
                Components: [],
                AgentsMdExists: agentsExists);
            readiness = SessionDocumentProjector.EvaluateReadiness(snapshot);
        }
        else
        {
            return editorRes.Error!;
        }

        var effectiveMode = modeOverride ?? snapshot.WorkflowMode;
        if (effectiveMode == SessionWorkflowMode.Direct && !string.IsNullOrWhiteSpace(query.EducatorRole))
        {
            return Result<BuildAgentPromptResponse>.Failure(new Error(
                "Cli.InvalidArgs",
                "Option '--role' is only supported in 'liveAgent' mode, not 'direct' mode.",
                ErrorType.Validation));
        }

        if (!string.IsNullOrWhiteSpace(effectiveWorkspace))
        {
            var agentsPath = Path.Combine(effectiveWorkspace, "AGENTS.md");
            snapshot = snapshot with { AgentsMdExists = fileStore.FileExists(agentsPath) || snapshot.AgentsMdExists };
        }

        var rendered = PromptRenderer.Render(new PromptRenderInput(
            Session: snapshot,
            Readiness: readiness,
            ModeOverride: modeOverride,
            PdfGuidanceEnabled: query.IncludePdfGuidance,
            PdfRuntimeReady: query.PdfRuntimeReady,
            EducatorRole: query.EducatorRole,
            PlainText: query.PlainText));

        string? writtenPath = null;
        if (!string.IsNullOrWhiteSpace(query.OutputFilePath))
        {
            var pathCheck = PathSafetyValidator.ValidatePathSyntax(query.OutputFilePath, "-o / --out");
            if (!pathCheck.IsSuccess) return pathCheck.Error!;
            writtenPath = workingDirectoryProvider.ResolvePath(pathCheck.Value);
            if (workingDirectoryProvider.DirectoryExists(writtenPath))
            {
                return new Error(
                    "Cli.InvalidPath",
                    $"Expected a file path for '-o / --out', but '{writtenPath}' is an existing directory.",
                    ErrorType.Validation);
            }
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
