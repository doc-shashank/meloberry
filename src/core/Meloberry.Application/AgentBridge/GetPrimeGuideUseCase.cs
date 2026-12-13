using System.Text;
using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.AgentBridge;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record GetPrimeGuideQuery(
    string Format = "docs",
    string? WorkspacePath = null,
    string? OutputFilePath = null,
    string? BlueprintFilePath = null,
    string? InlineBlueprintJson = null,
    string? Mode = null,
    bool PlainText = false,
    IReadOnlyList<string>? ExtraSections = null,
    bool IncludeMelomgGuidance = true,
    bool MelomgRuntimeReady = true);

public sealed record GetPrimeGuideResponse(
    string Version,
    string Guide,
    IReadOnlyList<string> SpecTopics,
    IReadOnlyList<string> Commands,
    int ApproximateTokens = 0,
    int CharacterCount = 0,
    string? WrittenPath = null,
    string? PlainText = null,
    DraftReadinessReport? Readiness = null,
    IReadOnlyList<string>? ExportedFiles = null);

public sealed class GetPrimeGuideHandler(
    IHostMetadataProvider metadataProvider,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IDraftContentValidator contentValidator)
{
    private static readonly string[] Commands =
        ["prime", "spec", "preset", "pdf", "draft", "check", "build", "pkg", "layout", "analyze", "review", "version"];

    public async Task<Result<GetPrimeGuideResponse>> HandleAsync(
        GetPrimeGuideQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var meta = metadataProvider.GetMetadata();
        var normalizedFormat = (query.Format ?? "docs").Trim().ToLowerInvariant();

        if (normalizedFormat is "" or "docs")
        {
            return await HandleDocsExportAsync(query, meta, cancellationToken);
        }

        if (normalizedFormat is "prompt")
        {
            return await HandlePromptAsync(query, meta, cancellationToken);
        }

        return Result<GetPrimeGuideResponse>.Failure(
            new Error("Prime.InvalidFormat", $"Invalid --format '{query.Format}'. Use 'docs' or 'prompt'.", ErrorType.Validation));
    }

    public string RenderAgentsContractPreview(string? workspacePath, IReadOnlyList<string>? extraSections)
    {
        var meta = metadataProvider.GetMetadata();
        return AgentsMdRenderer.Render(new AgentsMdRenderInput(
            meta.ExecutableName,
            meta.Version,
            workspacePath,
            extraSections));
    }

    private async Task<Result<GetPrimeGuideResponse>> HandleDocsExportAsync(
        GetPrimeGuideQuery query,
        HostMetadata meta,
        CancellationToken cancellationToken)
    {
        var fullWs = NormalizeDir(query.WorkspacePath);
        Directory.CreateDirectory(fullWs);

        var docFiles = WorkspaceDocsRenderer.RenderAll();
        var exported = new List<string>(docFiles.Count + 1);

        foreach (var (relPath, content) in docFiles)
        {
            var targetFile = Path.Combine(fullWs, relPath.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
            await File.WriteAllTextAsync(targetFile, content, new UTF8Encoding(false), cancellationToken);
            exported.Add(relPath);
        }

        var agentsPath = string.IsNullOrWhiteSpace(query.OutputFilePath)
            ? Path.Combine(fullWs, "AGENTS.md")
            : Path.GetFullPath(query.OutputFilePath);

        IReadOnlyList<string> extraSections = query.ExtraSections is { Count: > 0 }
            ? query.ExtraSections
            : [AgentsMdRenderer.BuildLiveCliWorkflowSection(query.IncludeMelomgGuidance, query.MelomgRuntimeReady)];

        var agentsMd = AgentsMdRenderer.Render(new AgentsMdRenderInput(
            meta.ExecutableName,
            meta.Version,
            fullWs,
            extraSections));

        await TryWriteOutputAsync(agentsPath, agentsMd, cancellationToken);
        exported.Insert(0, "AGENTS.md");

        var message = "All specification documentation is exported to active workspace.\n" +
                      string.Join("\n", exported.Select(p => $"  - ./{p}"));

        return Result<GetPrimeGuideResponse>.Success(new GetPrimeGuideResponse(
            Version: meta.Version,
            Guide: message,
            SpecTopics: GetSchemaHandler.SupportedTopics,
            Commands: Commands,
            ApproximateTokens: TokenEstimator.EstimateTokens(message),
            CharacterCount: message.Length,
            WrittenPath: agentsPath,
            ExportedFiles: exported));
    }

    private async Task<Result<GetPrimeGuideResponse>> HandlePromptAsync(
        GetPrimeGuideQuery query,
        HostMetadata meta,
        CancellationToken cancellationToken)
    {
        DraftWorkflowMode? modeOverride = null;
        if (!string.IsNullOrWhiteSpace(query.Mode))
        {
            if (!DraftEnumParser.TryParseWorkflowMode(query.Mode, out var parsedMode))
            {
                return Result<GetPrimeGuideResponse>.Failure(new Error(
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

            draft = await draftRepository.LoadOrCreateDefaultAsync(effectiveWorkspace, cancellationToken);
        }

        bool agentsExists = draft.AgentsMdExists;
        if (!string.IsNullOrWhiteSpace(effectiveWorkspace))
        {
            var agentsPath = Path.Combine(effectiveWorkspace, "AGENTS.md");
            agentsExists = workingDirectoryProvider.FileExists(agentsPath) || draft.AgentsMdExists;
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
            MelomgRuntimeReady: query.MelomgRuntimeReady));

        var outputText = query.PlainText ? rendered.PlainText : rendered.Markdown;
        var writtenPath = await TryWriteOutputAsync(query.OutputFilePath, outputText, cancellationToken);

        return Result<GetPrimeGuideResponse>.Success(new GetPrimeGuideResponse(
            Version: meta.Version,
            Guide: rendered.Markdown,
            SpecTopics: GetSchemaHandler.SupportedTopics,
            Commands: Commands,
            ApproximateTokens: rendered.ApproximateTokens,
            CharacterCount: rendered.CharacterCount,
            WrittenPath: writtenPath,
            PlainText: rendered.PlainText,
            Readiness: rendered.Readiness));
    }

    private string NormalizeDir(string? explicitPath) =>
        Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(explicitPath));

    private static async Task<string?> TryWriteOutputAsync(string? outputFilePath, string content, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(outputFilePath))
            return null;

        var writtenPath = Path.GetFullPath(outputFilePath);
        var parentDir = Path.GetDirectoryName(writtenPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        await File.WriteAllTextAsync(writtenPath, content, new UTF8Encoding(false), cancellationToken);
        return writtenPath;
    }

}
