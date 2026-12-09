using System.Text;
using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Domain.AgentBridge;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.AgentBridge;

public sealed record GetPrimeGuideQuery(
    IReadOnlyList<string>? Topics = null,
    string? Container = null,
    string Format = "card",
    string CliPrefix = "mby",
    string AuthoringFormat = "markdownDirectory",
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
    IReadOnlyList<string>? IncludedTopics = null,
    string? WrittenPath = null,
    string? PlainText = null,
    DraftReadinessReport? Readiness = null,
    IReadOnlyList<string>? ExportedFiles = null);

public sealed class GetPrimeGuideHandler(
    IHostMetadataProvider metadataProvider,
    IWorkingDirectoryProvider workingDirectoryProvider,
    GetSchemaHandler? schemaHandler = null,
    IDraftRepository? draftRepository = null,
    IDraftContentValidator? contentValidator = null)
{
    private static readonly IReadOnlyList<string> ImplementedSpecTopics =
    [
        "session", "article", "quiz", "text", "image", "mcq", "flashcard", "layouts",
        "callout", "table", "fill-blank", "assertion-reason", "spot-error",
        "diff", "mechanism", "relabel", "diagram-explore", "reveal", "case", "classify", "match", "numeric", "link",
        "markdown", "patch", "batch", "pkg", "build", "analyze"
    ];

    private static readonly string[] V2Commands =
        ["prime", "spec", "preset", "pdf", "draft", "check", "build", "pkg", "layout", "analyze", "review", "version"];

    public async Task<Result<GetPrimeGuideResponse>> HandleAsync(
        GetPrimeGuideQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var meta = metadataProvider.GetMetadata();
        var normalizedFormat = (query.Format ?? "card").Trim().ToLowerInvariant();

        if (!TryNormalizeContainerKind(query.Container, out _))
        {
            return Result<GetPrimeGuideResponse>.Failure(
                new Error("Prime.InvalidContainer", $"Invalid --container '{query.Container}'. Use 'session'.", ErrorType.Validation));
        }

        if (normalizedFormat is "docs")
        {
            return await HandleDocsExportAsync(query, meta, cancellationToken);
        }

        if (normalizedFormat is "" or "card")
        {
            var topics = string.Join('|', ImplementedSpecTopics);
            var guide = $$"""
                {{meta.ExecutableName}} v{{meta.Version}} - Study WebApp Compiler (agent:content; mby:layout)
                Flags:--json|--app-data <d>|--quiet|--verbose | Env:MBY_AGENT=1,MBY_APP_DATA,MBY_SIGNAL,MELOMG_EXE
                Cmds (12):
                 prime [--workspace d] [--format docs|card|agents-md|prompt]
                 spec [t|@grp..] [--templates] [--nested] [--icons]
                 preset <list|apply|export|import|save|rm> [-o f]
                 pdf <status|install|index|extract|masks> [--obfuscate-labels] [--emit-relabel-yaml]
                 draft <get|replace|patch|comp|spec|sync|finalize> [--workspace d] [--dry-run] [--no-signal]
                 check <addr|--readiness> [--workspace d]
                 build <t|-> [-o d] [--verify|--static-only] [--all-themes] [--no-signal] [--sync-draft]
                 pkg <export|import> | layout <get|set|reset|edit> | analyze <d|f> [--headless]
                 review <status|build|export> [--limit 30] [--workspace id] | version
                Workflow: python build_study.py (mby_builder.py) -> session.yaml -> mby draft sync ./session.yaml --dry-run -> mby draft sync -> mby draft finalize
                Exit:0=ok 1=err 2=lint/val 3=notFound 4=conflict 5=unauth
                """;

            var writtenPath = await TryWriteOutputAsync(query.OutputFilePath, guide, cancellationToken);

            return Result<GetPrimeGuideResponse>.Success(new GetPrimeGuideResponse(
                meta.Version,
                guide,
                ImplementedSpecTopics,
                V2Commands,
                TokenEstimator.EstimateTokens(guide),
                guide.Length,
                WrittenPath: writtenPath));
        }

        if (normalizedFormat is "agents-md" or "agentsmd" or "agents_md")
        {
            return await HandleAgentsMdAsync(query, meta, cancellationToken);
        }

        if (normalizedFormat is "prompt")
        {
            return await HandlePromptAsync(query, meta, cancellationToken);
        }

        return Result<GetPrimeGuideResponse>.Failure(
            new Error("Prime.InvalidFormat", $"Invalid --format '{query.Format}'. Use 'docs', 'card', 'agents-md', or 'prompt'.", ErrorType.Validation));
    }

    private async Task<Result<GetPrimeGuideResponse>> HandleDocsExportAsync(
        GetPrimeGuideQuery query,
        HostMetadata meta,
        CancellationToken cancellationToken)
    {
        var fullWs = NormalizeDir(query.WorkspacePath);
        Directory.CreateDirectory(fullWs);

        var cliPrefix = string.IsNullOrWhiteSpace(query.CliPrefix) ? meta.ExecutableName : query.CliPrefix.Trim();
        var docFiles = WorkspaceDocsRenderer.RenderAll(cliPrefix);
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

        IReadOnlyList<string>? extraSections = query.ExtraSections;
        if (extraSections is null or { Count: 0 })
        {
            var preserved = TryExtractTrailingExtraSections(agentsPath);
            extraSections = preserved is { Count: > 0 }
                ? preserved
                : [AgentsMdRenderer.BuildLiveCliWorkflowSection(cliPrefix, query.Container ?? "session", query.IncludeMelomgGuidance, query.MelomgRuntimeReady)];
        }

        var agentsMd = AgentsMdRenderer.Render(new AgentsMdRenderInput(
            meta.ExecutableName,
            meta.Version,
            cliPrefix,
            fullWs,
            query.Container ?? "session",
            query.AuthoringFormat,
            [],
            extraSections));

        await TryWriteOutputAsync(agentsPath, agentsMd, cancellationToken);
        exported.Insert(0, "AGENTS.md");

        var message = "All specification documentation is exported to active workspace.\n" +
                      string.Join("\n", exported.Select(p => $"  - ./{p}"));

        return Result<GetPrimeGuideResponse>.Success(new GetPrimeGuideResponse(
            Version: meta.Version,
            Guide: message,
            SpecTopics: ImplementedSpecTopics,
            Commands: V2Commands,
            ApproximateTokens: TokenEstimator.EstimateTokens(message),
            CharacterCount: message.Length,
            WrittenPath: agentsPath,
            ExportedFiles: exported));
    }

    private static IReadOnlyList<string>? TryExtractTrailingExtraSections(string agentsPath)
    {
        if (!File.Exists(agentsPath))
            return null;

        try
        {
            var existing = File.ReadAllText(agentsPath, Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal);
            var markerIdx = existing.IndexOf("\n## 5. ", StringComparison.Ordinal);
            if (markerIdx < 0)
                return null;

            var tail = existing[(markerIdx + 1)..].Trim();
            return string.IsNullOrWhiteSpace(tail) ? null : [tail];
        }
        catch
        {
            return null;
        }
    }

    private async Task<Result<GetPrimeGuideResponse>> HandleAgentsMdAsync(
        GetPrimeGuideQuery query,
        HostMetadata meta,
        CancellationToken cancellationToken)
    {
        var effectiveSchemaHandler = schemaHandler ?? new GetSchemaHandler();
        var requestedTopics = ExpandTopicTokens(query.Topics);
        if (!TryNormalizeContainerKind(query.Container, out _))
        {
            return Result<GetPrimeGuideResponse>.Failure(
                new Error("Prime.InvalidContainer", $"Invalid --container '{query.Container}'. Use 'session'.", ErrorType.Validation));
        }

        IReadOnlyList<string> effectiveTopics = requestedTopics.Count > 0 ? requestedTopics : ["@content"];

        var schemaQuery = new GetSchemaQuery(
            effectiveTopics,
            IncludeIcons: false,
            IncludeNested: false,
            IncludeTemplates: true);

        var schemaResult = await effectiveSchemaHandler.HandleAsync(schemaQuery, cancellationToken);
        if (!schemaResult.IsSuccess)
            return Result<GetPrimeGuideResponse>.Failure(schemaResult.Error!);

        var filteredDefs = schemaResult.Value.Schemas.ToList();

        var selectedSchemasList = filteredDefs
            .Select(s => new AgentsMdTopicSchema(
                s.Topic,
                s.Category,
                s.DisplayName ?? s.Topic,
                s.Summary,
                s.Command,
                s.CompactSignature,
                s.Fields,
                s.Example is null ? null : JsonSerializer.Serialize(s.Example, MeloberryJsonOptions.IndentedCamelCase),
                s.MarkdownHint,
                s.MarkdownStarter))
            .ToList();

        if (schemaResult.Value.LayoutProperties is { Count: > 0 } layoutProps)
        {
            var compactLines = layoutProps.Select(p =>
            {
                var bounds = p.AllowedValues is { Count: > 0 }
                    ? string.Join('|', p.AllowedValues)
                    : string.Equals(p.ValueType, "color", StringComparison.OrdinalIgnoreCase)
                        ? "theme|#RRGGBB"
                        : string.Equals(p.ValueType, "boolean", StringComparison.OrdinalIgnoreCase)
                            ? "true|false"
                            : $"{p.MinValue}..{p.MaxValue}";
                return $"{p.Name} ({p.ValueType}, def={p.DefaultValue}, bounds={bounds}, targets={string.Join(',', p.ApplicableTargets)})";
            });

            var layoutFields = layoutProps
                .Select(p => new TopicFieldSpec(
                    p.Name,
                    p.ValueType,
                    Required: false,
                    $"{p.Description} (default={p.DefaultValue}, targets={string.Join(',', p.ApplicableTargets)})",
                    p.AllowedValues,
                    MaxLength: null,
                    Pattern: null,
                    p.MinValue,
                    p.MaxValue))
                .ToArray();

            selectedSchemasList.Add(new AgentsMdTopicSchema(
                Topic: "layouts",
                Category: "format",
                DisplayName: "Layouts",
                Summary: "Global and entity layout profile bounds (`article`, `mcq`, `flashcard`, and Tier-2 per-spec targets).",
                Command: "mby layout get|set|reset|edit",
                CompactSignature: string.Join('\n', compactLines),
                Fields: layoutFields,
                ExampleJson: null,
                MarkdownHint: null,
                MarkdownStarter: null));
        }

        var selectedSchemas = selectedSchemasList.ToArray();

        var markdown = AgentsMdRenderer.Render(new AgentsMdRenderInput(
            meta.ExecutableName,
            meta.Version,
            string.IsNullOrWhiteSpace(query.CliPrefix) ? meta.ExecutableName : query.CliPrefix.Trim(),
            query.WorkspacePath,
            query.Container ?? "session",
            query.AuthoringFormat,
            selectedSchemas,
            query.ExtraSections));

        var writtenPath = await TryWriteOutputAsync(query.OutputFilePath, markdown, cancellationToken);

        var includedTopics = selectedSchemas.Select(s => s.Topic).ToArray();
        return Result<GetPrimeGuideResponse>.Success(new GetPrimeGuideResponse(
            meta.Version,
            markdown,
            ImplementedSpecTopics,
            V2Commands,
            TokenEstimator.EstimateTokens(markdown),
            markdown.Length,
            includedTopics,
            writtenPath));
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
                    $"Invalid --mode '{query.Mode}'. Use 'direct', 'liveAgent', or 'classicPrompt'.",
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
                bool exists = workingDirectoryProvider is not null
                    ? workingDirectoryProvider.FileExists(path)
                    : File.Exists(path);
                if (!exists)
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
            bool dirExists = workingDirectoryProvider is not null
                ? workingDirectoryProvider.DirectoryExists(effectiveWorkspace)
                : Directory.Exists(effectiveWorkspace);
            if (!dirExists)
                return DraftErrors.WorkspaceNotFound(effectiveWorkspace);

            draft = draftRepository is not null
                ? await draftRepository.LoadOrCreateDefaultAsync(effectiveWorkspace, cancellationToken)
                : WorkspaceDraft.CreateDefault(effectiveWorkspace);
        }

        bool agentsExists = draft.AgentsMdExists;
        if (!string.IsNullOrWhiteSpace(effectiveWorkspace))
        {
            var agentsPath = Path.Combine(effectiveWorkspace, "AGENTS.md");
            bool existsOnDisk = workingDirectoryProvider is not null
                ? workingDirectoryProvider.FileExists(agentsPath)
                : File.Exists(agentsPath);
            agentsExists = existsOnDisk || draft.AgentsMdExists;
        }

        var finalSnapshot = draft.ToSnapshot(agentsMdExistsOverride: agentsExists);
        var rawReadiness = draft.EvaluateReadiness();
        var readiness = await CheckDraftReadinessHandler.EnrichReadinessWithValidationAsync(
            workingDirectoryProvider, contentValidator, draft, effectiveWorkspace, rawReadiness, cancellationToken);
        var cliPrefix = string.IsNullOrWhiteSpace(query.CliPrefix) ? meta.ExecutableName : query.CliPrefix.Trim();

        var rendered = PromptRenderer.Render(new PromptRenderInput(
            Draft: finalSnapshot,
            Readiness: readiness,
            CliPrefix: cliPrefix,
            ModeOverride: modeOverride,
            MelomgAvailable: query.IncludeMelomgGuidance,
            MelomgRuntimeReady: query.MelomgRuntimeReady));

        var outputText = query.PlainText ? rendered.PlainText : rendered.Markdown;
        var writtenPath = await TryWriteOutputAsync(query.OutputFilePath, outputText, cancellationToken);

        return Result<GetPrimeGuideResponse>.Success(new GetPrimeGuideResponse(
            Version: meta.Version,
            Guide: rendered.Markdown,
            SpecTopics: ImplementedSpecTopics,
            Commands: V2Commands,
            ApproximateTokens: rendered.ApproximateTokens,
            CharacterCount: rendered.CharacterCount,
            IncludedTopics: null,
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

    private static bool TryNormalizeContainerKind(string? container, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(container))
        {
            normalized = "session";
            return true;
        }

        switch (container.Trim().ToLowerInvariant())
        {
            case "session":
                normalized = "session";
                return true;
            default:
                normalized = "session";
                return false;
        }
    }

    private static List<string> ExpandTopicTokens(IReadOnlyList<string>? rawTopics)
    {
        var result = new List<string>();
        if (rawTopics is null || rawTopics.Count == 0)
            return result;

        foreach (var item in rawTopics)
        {
            if (string.IsNullOrWhiteSpace(item))
                continue;

            foreach (var part in item.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!string.IsNullOrWhiteSpace(part))
                    result.Add(part);
            }
        }

        return result;
    }
}
