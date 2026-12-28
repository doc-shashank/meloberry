using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record ExportWorkspaceDocsCommand(
    string? WorkspacePath = null,
    string? OutputFilePath = null,
    IReadOnlyList<string>? ExtraSections = null,
    bool PdfRuntimeReady = true,
    bool Force = false);

public sealed record ExportWorkspaceDocsResponse(
    string Version,
    string Message,
    IReadOnlyList<string> SpecTopics,
    IReadOnlyList<string> ExportedFiles,
    string WrittenPath,
    int ApproximateTokens,
    int CharacterCount,
    IReadOnlyList<string>? Commands = null);

public sealed class ExportWorkspaceDocsHandler(
    IHostMetadataProvider metadataProvider,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IAgentBridgeFileStore fileStore,
    IContentSpecRegistry specRegistry,
    ICliCommandCatalog? cliCommandCatalog = null,
    GetSchemaHandler? schemaHandler = null)
{
    public async Task<Result<ExportWorkspaceDocsResponse>> HandleAsync(
        ExportWorkspaceDocsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var meta = metadataProvider.GetMetadata();
        var fullWs = Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(command.WorkspacePath));

        var docFiles = WorkspaceDocsRenderer.RenderAll(specRegistry);
        var resolvedDocTargets = new List<(string RelPath, string TargetFile, string Content)>(docFiles.Count);
        foreach (var (relPath, content) in docFiles)
        {
            if (!PathConfinement.TryResolveInside(fullWs, relPath, out var targetFile))
            {
                return new Error(
                    "Session.InvalidPath",
                    $"Documentation export target '{relPath}' escapes workspace directory '{fullWs}' or traverses a symlink/junction.",
                    ErrorType.Validation);
            }
            resolvedDocTargets.Add((relPath, targetFile, content));
        }

        string agentsPath;
        if (string.IsNullOrWhiteSpace(command.OutputFilePath))
        {
            if (!PathConfinement.TryResolveInside(fullWs, "AGENTS.md", out agentsPath))
            {
                return new Error(
                    "Session.InvalidPath",
                    $"Documentation export target 'AGENTS.md' escapes workspace directory '{fullWs}' or traverses a symlink/junction.",
                    ErrorType.Validation);
            }
        }
        else
        {
            var pathCheck = PathSafetyValidator.ValidatePathSyntax(command.OutputFilePath, "-o / --out");
            if (!pathCheck.IsSuccess) return pathCheck.Error!;
            agentsPath = workingDirectoryProvider.ResolvePath(pathCheck.Value);
            if (workingDirectoryProvider.DirectoryExists(agentsPath))
            {
                return new Error(
                    "Cli.InvalidPath",
                    $"Expected a file path for '-o / --out', but '{agentsPath}' is an existing directory.",
                    ErrorType.Validation);
            }
        }

        if (!command.Force)
        {
            if (workingDirectoryProvider.FileExists(agentsPath))
            {
                return new Error(
                    "File.AlreadyExists",
                    $"Target file '{agentsPath}' already exists.",
                    ErrorType.Validation,
                    Hint: "Pass '--force' to overwrite existing files.");
            }

            foreach (var (_, targetFile, _) in resolvedDocTargets)
            {
                if (workingDirectoryProvider.FileExists(targetFile))
                {
                    return new Error(
                        "File.AlreadyExists",
                        $"Target file '{targetFile}' already exists.",
                        ErrorType.Validation,
                        Hint: "Pass '--force' to overwrite existing files.");
                }
            }
        }

        var exported = new List<string>(resolvedDocTargets.Count + 1);
        foreach (var (relPath, targetFile, content) in resolvedDocTargets)
        {
            await fileStore.WriteAllTextAtomicAsync(targetFile, content, cancellationToken);
            exported.Add(relPath);
        }

        IReadOnlyList<string> extraSections = command.ExtraSections is { Count: > 0 }
            ? command.ExtraSections
            : [AgentsMdRenderer.BuildLiveCliWorkflowSection(command.PdfRuntimeReady)];

        var commands = cliCommandCatalog?.Verbs;
        var agentsMd = AgentsMdRenderer.Render(
            new AgentsMdRenderInput(
                meta.ExecutableName,
                meta.Version,
                fullWs,
                ExtraSections: extraSections,
                CliCommandCount: commands?.Count ?? 0),
            specRegistry);

        await fileStore.WriteAllTextAtomicAsync(agentsPath, agentsMd, cancellationToken);
        string agentsDisplayPath;
        if (string.IsNullOrWhiteSpace(command.OutputFilePath))
        {
            agentsDisplayPath = "AGENTS.md";
        }
        else
        {
            var relToWs = Path.GetRelativePath(fullWs, agentsPath);
            agentsDisplayPath = !relToWs.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relToWs)
                ? relToWs.Replace('\\', '/')
                : agentsPath;
        }
        exported.Insert(0, agentsDisplayPath);

        var message = "All specification documentation is exported to active workspace.\n" +
                      string.Join("\n", exported.Select(p => Path.IsPathRooted(p) ? $"  - {p}" : $"  - ./{p}"));

        return Result<ExportWorkspaceDocsResponse>.Success(new ExportWorkspaceDocsResponse(
            Version: meta.Version,
            Message: message,
            SpecTopics: schemaHandler?.GetSupportedTopics() ?? GetSchemaHandler.SupportedTopics,
            ExportedFiles: exported,
            WrittenPath: agentsPath,
            ApproximateTokens: TokenEstimator.EstimateTokens(message),
            CharacterCount: message.Length,
            Commands: commands));
    }

    public string RenderAgentsContractPreview(string? workspacePath, IReadOnlyList<string>? extraSections)
    {
        var meta = metadataProvider.GetMetadata();
        return AgentsMdRenderer.Render(
            new AgentsMdRenderInput(
                meta.ExecutableName,
                meta.Version,
                workspacePath,
                ExtraSections: extraSections,
                CliCommandCount: cliCommandCatalog?.Verbs.Count ?? 0),
            specRegistry);
    }
}
