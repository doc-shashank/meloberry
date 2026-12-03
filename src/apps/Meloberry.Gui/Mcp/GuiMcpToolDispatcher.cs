using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Microsoft.Extensions.DependencyInjection;

namespace Meloberry.Gui.Mcp;

public sealed class GuiMcpToolDispatcher(
    IServiceScopeFactory scopeFactory,
    IMutableWorkingDirectoryProvider workingDirectoryProvider)
{
    private readonly SemaphoreSlim _mutationGate = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public IReadOnlyList<object> GetToolDefinitions() =>
    [
        new
        {
            name = "meloberry_get_workspace",
            description = "Returns the active Meloberry workspace path, current draft structure/IDs, syntax-validated readiness report, and workspace PDF/asset files.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    workspacePath = new { type = "string", description = "Optional workspace path; defaults to the active GUI workspace." }
                }
            }
        },
        new
        {
            name = "meloberry_get_topic_syntax",
            description = "Returns exact, parser-verified fenced Markdown starters, hints, and mode groups for the requested Meloberry topics.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "topics" },
                properties = new
                {
                    topics = new
                    {
                        type = "array",
                        items = new { type = "string" },
                        description = "Topic names (e.g., ['text','callout','mcq','flashcard','relabel','diagram-explore'])."
                    }
                }
            }
        },
        new
        {
            name = "meloberry_apply_plan",
            description = "One-shot atomic draft mutation plan. Validates all steps and fenced Markdown upfront before mutating, then replays updates live to the Meloberry GUI.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "steps" },
                properties = new
                {
                    workspacePath = new { type = "string", description = "Optional workspace path; defaults to active GUI workspace." },
                    paceMs = new { type = "integer", description = "Delay in ms between live GUI card updates (default 180, 0 for instant)." },
                    steps = new
                    {
                        type = "array",
                        description = "Ordered mutation steps (patch-meta, add-comp, rename-comp, rm-comp, move-comp, clear-components, add-spec, update-spec, rm-spec, move-spec, clone-spec, move-spec-to, set-content, replace). Supports $prev.compId / $prev.specId.",
                        items = new { type = "object" }
                    }
                }
            }
        },
        new
        {
            name = "meloberry_check_readiness",
            description = "Validates that all draft specs are filled, Markdown syntax parses cleanly, and referenced workspace assets exist.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    workspacePath = new { type = "string", description = "Optional workspace path; defaults to active GUI workspace." }
                }
            }
        },
        new
        {
            name = "meloberry_finalize",
            description = "Compiles the active draft into a verified WebApp and/or .mbypkg archive. Preserves staging files on failure for debugging.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    workspacePath = new { type = "string", description = "Optional workspace path; defaults to active GUI workspace." },
                    verify = new { type = "boolean", description = "Run WebApp verification (default true)." },
                    staticOnly = new { type = "boolean", description = "Run static asset/data verification without headless browser (default false)." },
                    includeAllThemes = new { type = "boolean", description = "Include all 4 CSS themes (default true)." },
                    allowPlaceholders = new { type = "boolean", description = "Allow placeholder assets (default false)." },
                    exportTarget = new { type = "string", description = "'webapp' (default), 'mbypkg', or 'both'." }
                }
            }
        },
        new
        {
            name = "meloberry_pdf_index",
            description = "Indexes figures and captions in a workspace PDF using MELOMG.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "pdfPath" },
                properties = new
                {
                    pdfPath = new { type = "string", description = "Workspace-relative or full path to the PDF." },
                    workspacePath = new { type = "string", description = "Optional workspace path; defaults to active GUI workspace." },
                    confidence = new { type = "number", description = "Optional detection confidence override (0..1)." }
                }
            }
        },
        new
        {
            name = "meloberry_pdf_extract",
            description = "Extracts selected PDF figures and .masks.json metadata into ./assets/ using MELOMG.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "target" },
                properties = new
                {
                    target = new { type = "string", description = "PDF path or MELOMG document ID." },
                    selectors = new { type = "array", items = new { type = "string" }, description = "Figure IDs, numbers, or labels to extract." },
                    outputSubdir = new { type = "string", description = "Workspace-relative output subfolder (default 'assets')." },
                    format = new { type = "string", description = "'png' (default) or 'jpg'." },
                    includeCaption = new { type = "boolean", description = "Include caption text in cropped image (default false)." },
                    obfuscateAllLabels = new { type = "boolean", description = "Pre-obfuscate detected text labels (default false)." },
                    workspacePath = new { type = "string", description = "Optional workspace path; defaults to active GUI workspace." }
                }
            }
        },
        new
        {
            name = "meloberry_pdf_masks",
            description = "Generates normalized [x, y, w, h] mask boxes for an indexed MELOMG figure.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "figureId" },
                properties = new
                {
                    figureId = new { type = "string", description = "MELOMG figure ID from meloberry_pdf_index." }
                }
            }
        }
    ];

    public async Task<(string JsonPayload, bool IsError)> CallToolAsync(
        string toolName,
        JsonElement? arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;

            switch (toolName)
            {
                case "meloberry_get_workspace":
                {
                    var ws = ResolveWorkspace(GetString(arguments, "workspacePath"));
                    if (string.IsNullOrWhiteSpace(ws))
                        return Fail("Workspace.NotActive", "No active workspace is open in Meloberry GUI and no workspacePath was provided.");

                    var getDraft = sp.GetRequiredService<GetDraftHandler>();
                    var draftRes = await getDraft.HandleAsync(new GetDraftQuery(ws), cancellationToken);
                    if (!draftRes.IsSuccess)
                        return Fail(draftRes.Error!);

                    var readinessHandler = sp.GetRequiredService<CheckDraftReadinessHandler>();
                    var readyRes = await readinessHandler.HandleAsync(new CheckDraftReadinessQuery(ws), cancellationToken);

                    var workspaceFiles = EnumerateWorkspaceFiles(ws);
                    return Ok(new
                    {
                        workspacePath = draftRes.Value.WorkspacePath,
                        draft = draftRes.Value.Draft,
                        readiness = readyRes.IsSuccess ? readyRes.Value : null,
                        files = workspaceFiles
                    });
                }

                case "meloberry_get_topic_syntax":
                {
                    var topics = GetStringList(arguments, "topics");
                    if (topics is null || topics.Count == 0)
                        return Fail("Mcp.InvalidArgs", "Provide at least one topic name in 'topics'.");

                    var schemaHandler = sp.GetRequiredService<GetSchemaHandler>();
                    var schemaRes = await schemaHandler.HandleAsync(
                        new GetSchemaQuery(topics, IncludeIcons: false, IncludeNested: false, IncludeTemplates: true),
                        cancellationToken);
                    if (!schemaRes.IsSuccess)
                        return Fail(schemaRes.Error!);

                    var formatted = schemaRes.Value.Schemas.Select(s => new
                    {
                        topic = s.Topic,
                        category = s.Category,
                        supportsImage = s.SupportsImage,
                        markdownHint = s.MarkdownHint,
                        markdownStarter = s.MarkdownStarter,
                        modeGroups = s.ModeGroups
                    });

                    return Ok(new
                    {
                        fenceRule = "Wrap each item in :::<topic>{attrs} ... :::. Sub-sections (:::explanation, :::front, :::back, :::footnote, :::layout) are inline dividers closed once by a single trailing :::. Never use '> Explanation' inside :::mcq.",
                        topics = formatted
                    });
                }

                case "meloberry_apply_plan":
                {
                    var ws = ResolveWorkspace(GetString(arguments, "workspacePath"));
                    if (string.IsNullOrWhiteSpace(ws))
                        return Fail("Workspace.NotActive", "No active workspace is open in Meloberry GUI and no workspacePath was provided.");

                    if (arguments is null || !arguments.Value.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
                        return Fail("Mcp.InvalidArgs", "'steps' array is required.");

                    var steps = JsonSerializer.Deserialize<List<DraftBatchStep>>(stepsEl.GetRawText(), JsonOptions);
                    if (steps is null || steps.Count == 0)
                        return Fail("Draft.EmptyBatch", "Batch plan must contain at least one step.");

                    int paceMs = GetInt(arguments, "paceMs", 180);
                    if (paceMs < 0) paceMs = 0;

                    await _mutationGate.WaitAsync(cancellationToken);
                    try
                    {
                        var batchHandler = sp.GetRequiredService<BatchDraftMutationsHandler>();
                        var res = await batchHandler.HandleAsync(
                            new BatchDraftMutationsCommand(
                                WorkspacePath: ws,
                                Steps: steps,
                                PaceMs: paceMs,
                                EmitSignal: false,
                                SignalDirectory: null,
                                Source: "mcp",
                                ValidateContent: true,
                                PublishBusEvents: true),
                            cancellationToken);

                        return res.IsSuccess ? Ok(res.Value) : Fail(res.Error!);
                    }
                    finally
                    {
                        _mutationGate.Release();
                    }
                }

                case "meloberry_check_readiness":
                {
                    var ws = ResolveWorkspace(GetString(arguments, "workspacePath"));
                    if (string.IsNullOrWhiteSpace(ws))
                        return Fail("Workspace.NotActive", "No active workspace is open in Meloberry GUI and no workspacePath was provided.");

                    var readinessHandler = sp.GetRequiredService<CheckDraftReadinessHandler>();
                    var res = await readinessHandler.HandleAsync(new CheckDraftReadinessQuery(ws), cancellationToken);
                    return res.IsSuccess ? Ok(res.Value) : Fail(res.Error!);
                }

                case "meloberry_finalize":
                {
                    var ws = ResolveWorkspace(GetString(arguments, "workspacePath"));
                    if (string.IsNullOrWhiteSpace(ws))
                        return Fail("Workspace.NotActive", "No active workspace is open in Meloberry GUI and no workspacePath was provided.");

                    var exportRaw = GetString(arguments, "exportTarget") ?? "webapp";
                    var exportTarget = exportRaw.Trim().ToLowerInvariant() switch
                    {
                        "mbypkg" => DraftExportTarget.Mbypkg,
                        "both" => DraftExportTarget.Both,
                        _ => DraftExportTarget.WebApp
                    };

                    await _mutationGate.WaitAsync(cancellationToken);
                    try
                    {
                        var finalizeHandler = sp.GetRequiredService<FinalizeDraftHandler>();
                        var res = await finalizeHandler.HandleAsync(
                            new FinalizeDraftCommand(
                                WorkspacePath: ws,
                                AllowPlaceholders: GetBool(arguments, "allowPlaceholders", false),
                                IncludeAllThemes: GetBool(arguments, "includeAllThemes", true),
                                VerifyWeb: GetBool(arguments, "verify", true),
                                StaticVerifyOnly: GetBool(arguments, "staticOnly", false),
                                EmitSignal: true,
                                SignalDirectory: ws,
                                ExportTarget: exportTarget,
                                Source: "mcp"),
                            cancellationToken);

                        if (!res.IsSuccess)
                            return Fail(res.Error!);

                        return Ok(res.Value);
                    }
                    finally
                    {
                        _mutationGate.Release();
                    }
                }

                case "meloberry_pdf_index":
                {
                    var ws = ResolveWorkspace(GetString(arguments, "workspacePath"));
                    var pdfPath = GetString(arguments, "pdfPath");
                    if (string.IsNullOrWhiteSpace(pdfPath))
                        return Fail("Mcp.InvalidArgs", "'pdfPath' is required.");

                    var fullPdf = !string.IsNullOrWhiteSpace(ws) && !Path.IsPathRooted(pdfPath)
                        ? Path.GetFullPath(Path.Combine(ws, pdfPath))
                        : Path.GetFullPath(pdfPath);

                    var pdfPort = sp.GetRequiredService<IPdfFigureExtractionPort>();
                    double? conf = GetOptionalDouble(arguments, "confidence");
                    var res = await pdfPort.IngestPdfAsync(fullPdf, ws ?? Path.GetDirectoryName(fullPdf)!, conf, cancellationToken);
                    return res.IsSuccess ? Ok(res.Value) : Fail(res.Error!);
                }

                case "meloberry_pdf_extract":
                {
                    var ws = ResolveWorkspace(GetString(arguments, "workspacePath"));
                    var target = GetString(arguments, "target");
                    if (string.IsNullOrWhiteSpace(target))
                        return Fail("Mcp.InvalidArgs", "'target' is required.");

                    var resolvedTarget = !string.IsNullOrWhiteSpace(ws) && !Path.IsPathRooted(target) && File.Exists(Path.Combine(ws, target))
                        ? Path.GetFullPath(Path.Combine(ws, target))
                        : target;

                    var outSubdir = GetString(arguments, "outputSubdir") ?? "assets";
                    var outDir = !string.IsNullOrWhiteSpace(ws)
                        ? (PathConfinement.TryResolveInside(ws, outSubdir, out var confined) ? confined : Path.Combine(ws, "assets"))
                        : Path.GetFullPath(outSubdir);

                    var pdfPort = sp.GetRequiredService<IPdfFigureExtractionPort>();
                    var res = await pdfPort.ExtractFiguresAsync(
                        new PdfExtractRequest(
                            Target: resolvedTarget,
                            Selectors: GetStringList(arguments, "selectors"),
                            OutputDirectory: outDir,
                            Format: GetString(arguments, "format") ?? "png",
                            IncludeCaption: GetBool(arguments, "includeCaption", false),
                            ObfuscateAllLabels: GetBool(arguments, "obfuscateAllLabels", false),
                            IncludeMetadata: true,
                            RetainDatabase: true),
                        cancellationToken);

                    if (!res.IsSuccess)
                        return Fail(res.Error!);

                    var mapped = res.Value.Select(f => new
                    {
                        figureId = f.FigureId,
                        pageNumber = f.PageNumber,
                        imagePath = !string.IsNullOrWhiteSpace(ws) ? Path.GetRelativePath(ws, f.ImagePath).Replace('\\', '/') : f.ImagePath,
                        pixelWidth = f.PixelWidth,
                        pixelHeight = f.PixelHeight,
                        caption = f.Caption,
                        label = f.Label,
                        figureNumber = f.FigureNumber,
                        masks = f.Masks
                    });

                    return Ok(new { figures = mapped });
                }

                case "meloberry_pdf_masks":
                {
                    var figureId = GetString(arguments, "figureId");
                    if (string.IsNullOrWhiteSpace(figureId))
                        return Fail("Mcp.InvalidArgs", "'figureId' is required.");

                    var pdfPort = sp.GetRequiredService<IPdfFigureExtractionPort>();
                    var res = await pdfPort.AutoMaskFigureAsync(figureId, cancellationToken);
                    return res.IsSuccess ? Ok(new { figureId, masks = res.Value }) : Fail(res.Error!);
                }

                default:
                    return Fail("Mcp.ToolNotFound", $"Unknown tool '{toolName}'.");
            }
        }
        catch (Exception ex)
        {
            return Fail("Mcp.InternalError", ex.Message);
        }
    }

    private string? ResolveWorkspace(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.TrimEndingDirectorySeparator(workingDirectoryProvider.NormalizeDirectoryPath(explicitPath));
        return string.IsNullOrWhiteSpace(workingDirectoryProvider.ActiveDirectory)
            ? null
            : Path.TrimEndingDirectorySeparator(workingDirectoryProvider.ActiveDirectory);
    }

    private static IReadOnlyList<string> EnumerateWorkspaceFiles(string ws)
    {
        try
        {
            if (!Directory.Exists(ws)) return [];
            return Directory.EnumerateFiles(ws, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(ws, f).Replace('\\', '/'))
                .Where(r => !r.StartsWith(".meloberry/", StringComparison.OrdinalIgnoreCase) &&
                            !r.StartsWith("dist_web/", StringComparison.OrdinalIgnoreCase))
                .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static (string JsonPayload, bool IsError) Ok(object data) =>
        (JsonSerializer.Serialize(new { success = true, data }, JsonOptions), false);

    private static (string JsonPayload, bool IsError) Fail(Error error) =>
        (JsonSerializer.Serialize(new { success = false, error = new { code = error.Code, message = error.Description, hint = error.Hint } }, JsonOptions), true);

    private static (string JsonPayload, bool IsError) Fail(string code, string message, string? hint = null) =>
        (JsonSerializer.Serialize(new { success = false, error = new { code, message, hint } }, JsonOptions), true);

    private static string? GetString(JsonElement? el, string key) =>
        el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static int GetInt(JsonElement? el, string key, int defaultValue) =>
        el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var p) && p.TryGetInt32(out int val)
            ? val
            : defaultValue;

    private static double? GetOptionalDouble(JsonElement? el, string key) =>
        el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(key, out var p) && p.TryGetDouble(out double val)
            ? val
            : null;

    private static bool GetBool(JsonElement? el, string key, bool defaultValue)
    {
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(key, out var p))
            return defaultValue;
        return p.ValueKind == JsonValueKind.True || (p.ValueKind != JsonValueKind.False && defaultValue);
    }

    private static IReadOnlyList<string>? GetStringList(JsonElement? el, string key)
    {
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object || !el.Value.TryGetProperty(key, out var p) || p.ValueKind != JsonValueKind.Array)
            return null;
        return p.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();
    }
}
