using System.Text;
using System.Text.Json;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Common;
using Meloberry.Domain.Diagnostics;
using Meloberry.Domain.Drafts;

namespace Meloberry.Application.UseCases.Diagnostics;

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
    bool WrapperShim = false,
    bool PlainText = false);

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
    DraftReadinessReport? Readiness = null);

public sealed class GetPrimeGuideHandler(
    ICliToolMetadataProvider metadataProvider,
    GetSchemaHandler? schemaHandler = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null,
    IDraftRepository? draftRepository = null)
{
    private static readonly JsonSerializerOptions ExampleJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] ImplementedSpecTopics =
        ["session", "article", "quiz", "text", "image", "mcq", "flashcard", "layouts", "callout", "link", "markdown", "analyze", "pkg", "build", "batch", "patch", "table", "fill-blank", "assertion-reason", "spot-error", "diff", "mechanism", "relabel", "diagram-explore", "reveal", "case", "classify", "match", "numeric"];

    private static readonly string[] V2Commands =
        ["prime", "spec", "draft", "preset", "apply", "patch", "clone", "get", "ls", "rm", "check", "asset", "scaffold", "build", "batch", "pkg", "layout", "analyze", "version"];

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
                new Error("Prime.InvalidContainer", $"Invalid --container '{query.Container}'. Use 'session', 'article', or 'quiz'.", ErrorType.Validation));
        }

        if (normalizedFormat is "" or "card")
        {
            var topics = string.Join('|', ImplementedSpecTopics);
            var guide = $$"""
                {{meta.ExecutableName}} v{{meta.Version}} - Study WebApp Compiler (agent:content; mby:layout/render)
                Flags:--json|--app-data <d>|--quiet|--verbose | Env:MBY_AGENT=1, MBY_APP_DATA
                Stdin:'-' | Addr:<id>|<ws>#<ref|c<n>[.b<m>|.q<m>]>|<setId>#q<m> | Help:mby <cmd> -h
                Cmds:
                 prime [--topics..] [--format card|agents-md|prompt]
                 spec [t|@grp..] {{topics}} [--templates]
                 draft <get|replace|patch|comp|spec|finalize> [--workspace d] [--signal]
                 preset <list|apply|export|import|save|rm> [--workspace d] [-o f]
                 apply [ws|comp] <src|-> [--at n] [-o d] [--build d] [--verify] [--dry-run]
                 patch <addr> [f|-] [--set k=v] [--to <addr> [--at n]] [--order ..] [--md]
                 clone <addr> [--to <addr>] [--at n]
                 get <addr> [--view outline|full|ids|spec|markdown] [-o d]
                 ls [dir] [--all|--web] | rm <addr> | check <addr|--readiness>
                 asset add <ws|--dir d> <f> [--kind image|markdown|auto] | ls|prune <ws>
                 scaffold <blueprint|-> [-o d] [--apply] [--placeholders]
                 build <target|-> [-o d] [--verify] [--static-only] [--all-themes] [--signal]
                 batch <file|-> | pkg export|import | layout get|set|reset|edit
                 analyze <dir|f> [--headless] [--static-only] [--ingest f|-] | version
                <src>=f|d. apply emits data.lint (check/build/pkg exit 2). DB:.meloberry/workspaces.
                Exit:0=ok 1=err 2=lint/val 3=notFound 4=conflict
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
            new Error("Prime.InvalidFormat", $"Invalid --format '{query.Format}'. Use 'card', 'agents-md', or 'prompt'.", ErrorType.Validation));
    }

    private async Task<Result<GetPrimeGuideResponse>> HandleAgentsMdAsync(
        GetPrimeGuideQuery query,
        CliToolMetadata meta,
        CancellationToken cancellationToken)
    {
        var effectiveSchemaHandler = schemaHandler ?? new GetSchemaHandler();
        var requestedTopics = ExpandTopicTokens(query.Topics);
        if (!TryNormalizeContainerKind(query.Container, out var containerNorm))
        {
            return Result<GetPrimeGuideResponse>.Failure(
                new Error("Prime.InvalidContainer", $"Invalid --container '{query.Container}'. Use 'session', 'article', or 'quiz'.", ErrorType.Validation));
        }

        IReadOnlyList<string> effectiveTopics;
        if (requestedTopics.Count > 0)
        {
            effectiveTopics = requestedTopics;
        }
        else if (containerNorm == "quiz")
        {
            effectiveTopics = ["mcq"];
        }
        else
        {
            effectiveTopics = ["@content"];
        }

        var schemaQuery = new GetSchemaQuery(
            effectiveTopics,
            IncludeIcons: false,
            IncludeNested: false,
            IncludeTemplates: true);

        var schemaResult = await effectiveSchemaHandler.HandleAsync(schemaQuery, cancellationToken);
        if (!schemaResult.IsSuccess)
            return Result<GetPrimeGuideResponse>.Failure(schemaResult.Error!);

        var filteredDefs = schemaResult.Value.Schemas.Where(s => IsAllowedForContainer(s.Category, containerNorm)).ToList();

        // Standalone quiz fallback: if after filtering zero question topics remain, default to mcq
        if (containerNorm == "quiz" && !filteredDefs.Any(s => string.Equals(s.Category, "question", StringComparison.OrdinalIgnoreCase)))
        {
            var mcqRes = await effectiveSchemaHandler.HandleAsync(
                new GetSchemaQuery(["mcq"], IncludeIcons: false, IncludeNested: false, IncludeTemplates: true),
                cancellationToken);
            if (mcqRes.IsSuccess)
            {
                foreach (var s in mcqRes.Value.Schemas)
                {
                    if (!filteredDefs.Any(existing => string.Equals(existing.Topic, s.Topic, StringComparison.OrdinalIgnoreCase)))
                        filteredDefs.Add(s);
                }
            }
        }

        var selectedSchemasList = filteredDefs
            .Select(s => new AgentsMdTopicSchema(
                s.Topic,
                s.Category,
                s.DisplayName ?? s.Topic,
                s.Summary,
                s.Command,
                s.CompactSignature,
                s.Fields.Select(f => new AgentsMdTopicField(
                    f.Name,
                    f.Type,
                    f.Required,
                    f.Description,
                    f.AllowedValues,
                    f.MaxLength,
                    f.Pattern,
                    f.MinValue,
                    f.MaxValue)).ToArray(),
                s.Example is null ? null : JsonSerializer.Serialize(s.Example, ExampleJsonOptions),
                s.MarkdownHint,
                s.MarkdownStarter))
            .ToList();

        if (schemaResult.Value.LayoutProperties is { Count: > 0 } layoutProps)
        {
            var compactLines = layoutProps.Select(p =>
            {
                var bounds = p.AllowedValues is { Count: > 0 }
                    ? string.Join('|', p.AllowedValues)
                    : $"{p.MinValue}..{p.MaxValue}";
                return $"{p.Name} ({p.ValueType}, def={p.DefaultValue}, bounds={bounds}, targets={string.Join(',', p.ApplicableTargets)})";
            });

            var layoutFields = layoutProps
                .Select(p => new AgentsMdTopicField(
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
                Summary: "Global and entity layout profile bounds (`article`, `mcq`, `flashcard`).",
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
            selectedSchemas));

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
        CliToolMetadata meta,
        CancellationToken cancellationToken)
    {
        DraftWorkflowMode? modeOverride = null;
        if (!string.IsNullOrWhiteSpace(query.Mode))
        {
            if (!TryParseWorkflowMode(query.Mode, out var parsedMode))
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
        var readiness = draft.EvaluateReadiness();
        var cliPrefix = string.IsNullOrWhiteSpace(query.CliPrefix) ? meta.ExecutableName : query.CliPrefix.Trim();

        var rendered = PromptRenderer.Render(new PromptRenderInput(
            Draft: finalSnapshot,
            Readiness: readiness,
            CliPrefix: cliPrefix,
            UsesWrapperShim: query.WrapperShim,
            ModeOverride: modeOverride));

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
        workingDirectoryProvider is not null
            ? Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(explicitPath))
            : Path.TrimEndingDirectorySeparator(string.IsNullOrWhiteSpace(explicitPath)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(explicitPath.Trim()));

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
            case "article" or "standalonearticle" or "standalone-article" or "standalone_article":
                normalized = "article";
                return true;
            case "quiz" or "standalonequiz" or "standalone-quiz" or "standalone_quiz":
                normalized = "quiz";
                return true;
            default:
                normalized = "session";
                return false;
        }
    }

    private static bool IsAllowedForContainer(string category, string containerNorm)
    {
        if (containerNorm == "article" && string.Equals(category, "question", StringComparison.OrdinalIgnoreCase))
            return false;
        if (containerNorm == "quiz" && string.Equals(category, "block", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static bool TryParseWorkflowMode(string raw, out DraftWorkflowMode mode)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "direct":
                mode = DraftWorkflowMode.Direct;
                return true;
            case "live" or "liveagent" or "live-agent" or "live_agent":
                mode = DraftWorkflowMode.LiveAgent;
                return true;
            case "classic" or "classicprompt" or "classic-prompt" or "classic_prompt" or "prompt":
                mode = DraftWorkflowMode.ClassicPrompt;
                return true;
            default:
                mode = DraftWorkflowMode.Direct;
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
