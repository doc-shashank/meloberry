using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record GetSchemaQuery(
    IReadOnlyList<string>? Topics = null,
    bool IncludeIcons = false,
    bool IncludeNested = false,
    bool IncludeTemplates = false,
    bool IncludeJsonSchema = false);

public sealed record SchemaModeOptionSpec(
    string Key,
    string Label,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? IconKey = null);

public sealed record SchemaModeGroupSpec(
    string FieldName,
    string Label,
    bool MultiSelect,
    IReadOnlyList<SchemaModeOptionSpec> Options);

public sealed record SchemaTopicDefinition(
    string Topic,
    string CompactSignature,
    string Command,
    string Summary,
    bool DisallowUnmappedProperties,
    IReadOnlyList<TopicFieldSpec> Fields,
    object Example,
    string Scope = "content",
    string Category = "question",
    string? DisplayName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<SchemaModeGroupSpec>? ModeGroups = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? SupportsImage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? SupportsBodyFile = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? AuthoringHint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? StarterData = null);

public sealed record GetSchemaResponse(
    IReadOnlyList<string> RequestedTopics,
    IReadOnlyList<SchemaTopicDefinition> Schemas,
    IReadOnlyList<SchemaLayoutPropertySpec>? LayoutProperties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string>? Icons = null,
    string SchemaVersion = "0.0",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? NestedTypes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    JsonElement? SessionIrJsonSchema = null);

public sealed record SchemaLayoutPropertySpec(
    string Name,
    string ValueType,
    string DefaultValue,
    int? MinValue,
    int? MaxValue,
    IReadOnlyList<string>? AllowedValues,
    IReadOnlyList<string> ApplicableTargets,
    string Description);

public sealed class GetSchemaHandler(
    ISpecIconProvider iconProvider,
    IContentSpecRegistry specRegistry)
{
    private static readonly Dictionary<string, string> NonSpecTopicDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["session"] = "Study Session",
        ["article"] = "Study Article",
        ["quiz"] = "Practice Quiz",
        ["session-ir"] = "Canonical Session IR",
        ["layouts"] = "Layout Properties",
        ["pkg"] = "Package Export/Import",
        ["build"] = "WebApp Build",
        ["analyze"] = "Verification & Telemetry"
    };

    public sealed record TopicClassification(string Topic, string Scope, string Category);

    public static readonly IReadOnlyList<TopicClassification> TopicCatalog =
    [
        new("session", "content", "container"),
        new("article", "content", "container"),
        new("quiz", "content", "container"),
        new("text", "content", "block"),
        new("image", "content", "block"),
        new("callout", "content", "block"),
        new("table", "content", "block"),
        new("diagram-explore", "content", "block"),
        new("reveal", "content", "block"),
        new("link", "content", "block"),
        new("mcq", "content", "question"),
        new("flashcard", "content", "question"),
        new("fill-blank", "content", "question"),
        new("assertion-reason", "content", "question"),
        new("spot-error", "content", "question"),
        new("diff", "content", "question"),
        new("mechanism", "content", "question"),
        new("relabel", "content", "question"),
        new("case", "content", "question"),
        new("classify", "content", "question"),
        new("match", "content", "question"),
        new("numeric", "content", "question"),
        new("session-ir", "other", "format"),
        new("layouts", "other", "format"),
        new("pkg", "other", "workflow"),
        new("build", "other", "workflow"),
        new("analyze", "other", "workflow")
    ];

    public static readonly IReadOnlyList<string> SupportedTopics =
        TopicCatalog.Select(t => t.Topic).ToArray();

    public static readonly IReadOnlyList<string> SupportedGroups =
        ["@content", "@containers", "@blocks", "@questions", "@other", "@formats", "@workflows"];

    private static readonly Dictionary<string, Func<SchemaTopicDefinition>> NonSpecTopicSchemaBuilders = new(StringComparer.Ordinal)
    {
        ["session"] = BuildSessionSchema,
        ["article"] = BuildArticleSchema,
        ["quiz"] = BuildQuizSchema,
        ["session-ir"] = BuildSessionIrSchema,
        ["analyze"] = BuildAnalyzeSchema,
        ["pkg"] = BuildPkgSchema,
        ["build"] = BuildBuildSchema,
    };

    public Task<Result<GetSchemaResponse>> HandleAsync(GetSchemaQuery query, CancellationToken cancellationToken = default)
    {
        var rawTokens = (query.Topics ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim().ToLowerInvariant())
            .ToList();

        var requested = new List<string>();
        foreach (var token in rawTokens)
        {
            if (token.StartsWith('@'))
            {
                var expanded = ExpandGroupToken(token);
                if (expanded is null)
                {
                    return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                        "Schema.TopicNotFound",
                        $"Unknown spec group '{token}'. Supported groups: {string.Join(", ", SupportedGroups)}. Supported topics: {string.Join(", ", SupportedTopics)}.",
                        ErrorType.NotFound)));
                }
                foreach (var topic in expanded)
                {
                    if (!requested.Contains(topic, StringComparer.Ordinal))
                        requested.Add(topic);
                }
                continue;
            }

            if (!SupportedTopics.Contains(token, StringComparer.Ordinal))
            {
                return Task.FromResult(Result<GetSchemaResponse>.Failure(new Error(
                    "Schema.TopicNotFound",
                    $"Unknown spec topic '{token}'. Supported topics: {string.Join(", ", SupportedTopics)}. Supported groups: {string.Join(", ", SupportedGroups)}.",
                    ErrorType.NotFound)));
            }

            if (!requested.Contains(token, StringComparer.Ordinal))
                requested.Add(token);
        }

        var activeTopics = requested.Count == 0 ? SupportedTopics.ToList() : requested;
        var schemas = new List<SchemaTopicDefinition>();

        foreach (var t in activeTopics)
        {
            if (specRegistry.TryGetByTopic(t, out var module))
            {
                var def = module.BuildSchemaDefinition();
                JsonElement? starterData = null;
                if (query.IncludeTemplates)
                {
                    bool dummyPh = false;
                    var starterNode = ContentSpecStarterFactory.BuildPlaceholderData(t, null, $"{t}_1", ref dummyPh);
                    starterData = WorkspaceIrProjector.ToJsonElement(starterNode);
                }

                def = def with
                {
                    DisplayName = def.DisplayName ?? module.DisplayName,
                    ModeGroups = module.ModeGroups,
                    SupportsImage = module.SupportsImage,
                    SupportsBodyFile = ContentTopicCatalog.SupportsBodyFile(t),
                    AuthoringHint = query.IncludeTemplates ? module.AuthoringHint : null,
                    StarterData = starterData
                };
                schemas.Add(def);
            }
            else if (NonSpecTopicSchemaBuilders.TryGetValue(t, out var builder))
            {
                var def = builder();
                def = def with { DisplayName = def.DisplayName ?? NonSpecTopicDisplayNames.GetValueOrDefault(t, t) };
                schemas.Add(def);
            }
        }

        var layoutProps = activeTopics.Contains("layouts", StringComparer.Ordinal) ? BuildLayoutSpecs() : null;
        IReadOnlyDictionary<string, string>? icons = query.IncludeIcons
            ? iconProvider.GetIcons(requested.Count == 0 ? null : activeTopics)
            : null;
        IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? nestedTypes = query.IncludeNested
            ? BuildNestedTypes(activeTopics, includeAll: requested.Count == 0)
            : null;
        JsonElement? sessionIrJsonSchema = query.IncludeJsonSchema
            ? BuildStrictSessionIrJsonSchema()
            : null;

        return Task.FromResult(Result<GetSchemaResponse>.Success(
            new GetSchemaResponse(
                activeTopics,
                schemas,
                layoutProps,
                icons,
                SchemaVersion: "0.0",
                NestedTypes: nestedTypes,
                SessionIrJsonSchema: sessionIrJsonSchema)));
    }

    public static JsonElement BuildStrictSessionIrJsonSchema()
    {
        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = "https://meloberry.local/schemas/session-ir-0.0.schema.json",
            ["title"] = "Meloberry Canonical Session IR v0.0",
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("schemaVersion", "title", "components"),
            ["properties"] = new JsonObject
            {
                ["schemaVersion"] = new JsonObject { ["const"] = "0.0" },
                ["title"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                ["description"] = new JsonObject { ["type"] = "string" },
                ["components"] = new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 1,
                    ["items"] = new JsonObject { ["$ref"] = "#/$defs/component" }
                }
            },
            ["$defs"] = new JsonObject
            {
                ["slug"] = new JsonObject
                {
                    ["type"] = "string",
                    ["pattern"] = RefKeyValidator.Pattern,
                    ["maxLength"] = RefKeyValidator.MaxLength
                },
                ["layoutOverrides"] = new JsonObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = new JsonObject { ["type"] = "string" }
                },
                ["normalizedRect"] = new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 4,
                    ["maxItems"] = 4,
                    ["items"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }
                },
                ["component"] = new JsonObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["required"] = new JsonArray("kind", "title", "specs"),
                    ["properties"] = new JsonObject
                    {
                        ["id"] = new JsonObject { ["$ref"] = "#/$defs/slug" },
                        ["kind"] = new JsonObject { ["enum"] = new JsonArray("article", "quiz") },
                        ["title"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                        ["quizType"] = new JsonObject { ["enum"] = new JsonArray("mcq", "flashcard", "mixed") },
                        ["layoutOverrides"] = new JsonObject { ["$ref"] = "#/$defs/layoutOverrides" },
                        ["specs"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["items"] = new JsonObject { ["$ref"] = "#/$defs/spec" }
                        }
                    }
                },
                ["spec"] = new JsonObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["required"] = new JsonArray("topic"),
                    ["properties"] = new JsonObject
                    {
                        ["id"] = new JsonObject { ["$ref"] = "#/$defs/slug" },
                        ["topic"] = new JsonObject { ["enum"] = new JsonArray(ContentTopicCatalog.AllTopics.Select(t => (JsonNode)t).ToArray()) },
                        ["subtype"] = new JsonObject { ["type"] = "string" },
                        ["notes"] = new JsonObject { ["type"] = "string" },
                        ["bodyFile"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                        ["data"] = new JsonObject { ["type"] = "object" },
                        ["layoutOverrides"] = new JsonObject { ["$ref"] = "#/$defs/layoutOverrides" }
                    }
                }
            }
        };

        return WorkspaceIrProjector.ToJsonElement(schema);
    }

    private static IReadOnlyList<string>? ExpandGroupToken(string groupToken) =>
        groupToken switch
        {
            "@content" => TopicCatalog.Where(t => t.Scope == "content").Select(t => t.Topic).ToList(),
            "@containers" => TopicCatalog.Where(t => t.Category == "container").Select(t => t.Topic).ToList(),
            "@blocks" => TopicCatalog.Where(t => t.Category == "block").Select(t => t.Topic).ToList(),
            "@questions" => TopicCatalog.Where(t => t.Category == "question").Select(t => t.Topic).ToList(),
            "@other" => TopicCatalog.Where(t => t.Scope == "other").Select(t => t.Topic).ToList(),
            "@formats" => TopicCatalog.Where(t => t.Category == "format").Select(t => t.Topic).ToList(),
            "@workflows" => TopicCatalog.Where(t => t.Category == "workflow").Select(t => t.Topic).ToList(),
            _ => null
        };

    private static SchemaTopicDefinition BuildSessionSchema() =>
        new(
            Topic: "session",
            CompactSignature: """
                // Canonical Session IR root (schemaVersion: "0.0")
                { schemaVersion:"0.0", title:string, description?:string, components:[{ id?:slug, kind:"article"|"quiz", title:string, quizType?:"mcq"|"flashcard"|"mixed", layoutOverrides?:Record<string,string>, specs:[Spec] }] }
                """,
            Command: "mby draft sync ./session.json [--dry-run] | mby build ./session.json -o <webDir>",
            Summary: "Canonical Study Session IR root (creates Session_*).",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("schemaVersion", "string", true, "Must be '0.0'.", ["0.0"]),
                new("title", "string", true, "Non-empty session title."),
                new("description", "string", false, "Optional session description."),
                new("components", "array<component>", true, "Non-empty ordered list of article or quiz components.")
            ],
            Example: new
            {
                schemaVersion = "0.0",
                title = "Physics: Kinematics",
                description = "Motion and acceleration",
                components = new object[]
                {
                    new { id = "equations", kind = "article", title = "Equations", specs = new object[] { new { id = "intro", topic = "text", data = new { text = "# Kinematics\n\n$$v = u + at$$" } } } },
                    new { id = "check", kind = "quiz", title = "Check", specs = new object[] { new { id = "q1", topic = "mcq", data = new { text = "SI unit of force?", options = new object[] { new { text = "N", isCorrect = true }, new { text = "J", isCorrect = false } } } } } }
                }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildArticleSchema() =>
        new(
            Topic: "article",
            CompactSignature: """
                // Article component inside session.components[]
                { id?:slug, kind:"article", title:string, layoutOverrides?:Record<string,string>, specs:[text|image|callout|table|diagram-explore|reveal|link] }
                """,
            Command: "Inside session.components[]",
            Summary: "Article component containing ordered article-only specs (text, image, callout, table, diagram-explore, reveal, link).",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("id", "string", false, "Optional slug.", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("kind", "string", true, "Must be 'article'.", ["article"]),
                new("title", "string", true, "Non-empty article title."),
                new("layoutOverrides", "object<string,string>", false, "Bounded article layout overrides."),
                new("specs", "array<spec>", true, "Ordered article-only specs.")
            ],
            Example: new
            {
                id = "overview",
                kind = "article",
                title = "Overview",
                specs = new object[] { new { id = "intro", topic = "text", bodyFile = "content/intro.md" } }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildQuizSchema() =>
        new(
            Topic: "quiz",
            CompactSignature: """
                // Quiz component inside session.components[]
                { id?:slug, kind:"quiz", title:string, quizType?:"mcq"|"flashcard"|"mixed", layoutOverrides?:Record<string,string>, specs:[mcq|flashcard|fill-blank|assertion-reason|spot-error|diff|mechanism|relabel|case|classify|match|numeric] }
                """,
            Command: "Inside session.components[]",
            Summary: "Quiz component containing ordered quiz-only question specs.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("id", "string", false, "Optional slug.", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("kind", "string", true, "Must be 'quiz'.", ["quiz"]),
                new("title", "string", true, "Non-empty quiz title."),
                new("quizType", "string", false, "Quiz mode (default 'mixed').", ["mcq", "flashcard", "mixed"]),
                new("layoutOverrides", "object<string,string>", false, "Bounded quiz layout overrides."),
                new("specs", "array<spec>", true, "Ordered quiz-only specs.")
            ],
            Example: new
            {
                id = "recall-drill",
                kind = "quiz",
                title = "Recall Drill",
                specs = new object[]
                {
                    new { id = "q1", topic = "numeric", data = new { prompt = "Half-life (h)?", answer = 4.5, tolerance = 10, toleranceMode = "percent", unit = "h" } }
                }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildSessionIrSchema() =>
        new(
            Topic: "session-ir",
            CompactSignature: """
                // Canonical JSON Session IR (schemaVersion: "0.0") + plain .md prose via bodyFile
                // Strict JSON: no unmapped keys, no comments, no trailing commas; inline {{primary | alias}} and [~~wrong~~ -> fix]
                """,
            Command: "mby draft sync ./session.json [--dry-run] | mby build ./session.json -o <webDir>",
            Summary: "Single strict JSON Session IR authoring format with optional plain .md bodyFile references for prose and GFM pipe tables.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("schemaVersion", "string", true, "Must be '0.0'.", ["0.0"]),
                new("title", "string", true, "Explicit non-empty session title."),
                new("description", "string", false, "Optional session description."),
                new("components", "array<component>", true, "Ordered article and quiz components, each with explicit kind, title, and specs[].")
            ],
            Example: new
            {
                schemaVersion = "0.0",
                title = "Autonomic Pharmacology",
                components = new object[]
                {
                    new { id = "overview", kind = "article", title = "Overview", specs = new object[] { new { id = "intro", topic = "text", bodyFile = "content/intro.md" } } }
                }
            },
            Scope: "other",
            Category: "format");

    private static SchemaTopicDefinition BuildAnalyzeSchema() =>
        new(
            Topic: "analyze",
            CompactSignature: """
                // Zero-touch browser verification OR live telemetry analysis
                // Headless check: mby analyze <webDir> --headless [--static-only] [--timeout 30] [--json]
                // Telemetry check: mby analyze <webDir> [--all] [--live] [--no-wait] [--json]
                """,
            Command: "mby analyze <webDir|report.json> [--headless] [--static-only] [--timeout 30] [--ingest file|-] [--all] [--live] [--no-wait]",
            Summary: "Verifies generated WebApp DOM/assets/console/overflow headlessly, ingests external telemetry, or reads runtime *.analysis.json.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("--headless", "boolean", false, "Zero-touch headless Edge/Chrome CDP check (slides, images, overflow, KaTeX, console errors -> reports/verify.latest.json)."),
                new("--static-only", "boolean", false, "Validate HTML/JS/CSS/DATA/asset existence without launching a browser."),
                new("--timeout", "integer", false, "Headless browser timeout in seconds (default 30).", null, null, null, 5, 180),
                new("--ingest", "string", false, "Validate and store an analysis telemetry payload (file or '-') into <webDir>/reports/."),
                new("--live", "boolean", false, "Launch interactive browser preview + /api/analysis endpoint to record *.analysis.json."),
                new("--all", "boolean", false, "Aggregate all saved *.analysis.json reports in <webDir>/reports.")
            ],
            Example: new { command = "mby analyze ./study_web --headless --json" },
            Scope: "other",
            Category: "workflow");

    private static SchemaTopicDefinition BuildPkgSchema() =>
        new(
            Topic: "pkg",
            CompactSignature: """
                // Export/Import portable .mbypkg archive (v0 schema, packageVersion 0.0; desktop or android target)
                // Export: mby pkg export <wsId> <desktop|android> [outPath.mbypkg] [--include-layout]
                // Import: mby pkg import <file.mbypkg> [destDir]
                """,
            Command: "mby pkg export <wsId> <desktop|android> [outPath] [--include-layout] | mby pkg import <file.mbypkg> [destDir]",
            Summary: "Mandatory lint runs before export; default export writes <wsId>.mbypkg into the workspace's project root or parent directory.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("targetPlatform", "string", true, "Target package consumer.", ["desktop", "android"]),
                new("--include-layout", "boolean", false, "Bundle non-default global/entity layout overrides."),
                new("outputPath", "string", false, "Optional .mbypkg output file path or directory."),
                new("destDir", "string", false, "Optional import destination directory (defaults to CWD).")
            ],
            Example: new { exportCmd = "mby pkg export Session_123 android ./chapter2.mbypkg --json" },
            Scope: "other",
            Category: "workflow");

    private static SchemaTopicDefinition BuildBuildSchema() =>
        new(
            Topic: "build",
            CompactSignature: """
                // Compile Study WebApp from Workspace ID or Canonical session.json (or '-' stdin)
                // mby build <addr|session.json|-> [-o webDir] [--verify] [--static-only] [--ephemeral] [--timeout 30] [--preview] [--no-wait]
                """,
            Command: "mby build <addr|session.json|-> [-o webDir] [--verify] [--static-only] [--ephemeral] [--all-themes] [--no-signal] [--signal-dir dir] [--sync-draft] [--timeout 30] [--preview] [--no-wait] [--quiet|--verbose]",
            Summary: "Lints workspace, compiles standalone offline HTML/CSS/JS (+ search index), optionally emits all themes, syncs draft, or runs --verify CDP / --static-only check.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("target", "string", true, "Existing Session_* ID (or workspace DB folder), session.json file, or '-'."),
                new("-o", "string", false, "Output web directory."),
                new("--verify", "boolean", false, "Run headless browser verification immediately after building (exits 2 on failure)."),
                new("--static-only", "boolean", false, "Run static HTML/JS/CSS/DATA/asset verification without launching a browser."),
                new("--ephemeral", "boolean", false, "For one-shot builds, compile inside a temporary workspace and delete it afterwards."),
                new("--all-themes", "boolean", false, "Emit all 4 CSS themes (berry, light, dark, paper) and postMessage theme bridge."),
                new("--no-signal", "boolean", false, "Suppress .meloberry/events.jsonl event emission."),
                new("--signal-dir", "string", false, "Override directory for .meloberry/events.jsonl."),
                new("--sync-draft", "boolean", false, "Sync .meloberry/draft.json from the built source/workspace."),
                new("--timeout", "integer", false, "Headless browser verification timeout in seconds (default 30).", null, null, null, 5, 180),
                new("--preview", "boolean", false, "Open interactive local preview server."),
                new("--no-wait", "boolean", false, "Exit immediately after printing preview URL (with --preview).")
            ],
            Example: new { buildCmd = "mby build ./session.json -o ./study_web --verify --json" },
            Scope: "other",
            Category: "workflow");

    private static IReadOnlyList<SchemaLayoutPropertySpec> BuildLayoutSpecs() =>
        EntityLayoutValidationRegistry.GetAllLayoutPropertyDescriptors()
            .Select(v => new SchemaLayoutPropertySpec(
                v.Name,
                v.ValueType,
                v.DefaultValue,
                v.MinValue,
                v.MaxValue,
                v.AllowedValues,
                v.ApplicableTargets,
                v.Description))
            .ToList();

    private static readonly Dictionary<string, string[]> TopicNestedTypeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["article"] = ["linkCard"],
        ["mcq"] = ["mcqOption"],
        ["flashcard"] = ["flashcardSide"],
        ["relabel"] = ["relabelBox"],
        ["diagram-explore"] = ["diagramHotspot"],
        ["reveal"] = ["revealStep"],
        ["mechanism"] = ["mechanismStep"],
        ["classify"] = ["classifyItem"],
        ["match"] = ["matchPair"],
        ["case"] = ["caseSubQuestion"]
    };

    private static readonly Dictionary<string, IReadOnlyList<TopicFieldSpec>> AllNestedTypes = new(StringComparer.Ordinal)
    {
        ["mcqOption"] =
        [
            new("index", "integer", false, "Optional 1-based option slot index (auto-assigned if omitted).", null, null, null, 1, 26),
            new("text", "string", false, "Option Markdown/KaTeX text (provide text and/or imagePath)."),
            new("imagePath", "string", false, "Optional option image path (provide text and/or imagePath)."),
            new("isCorrect", "boolean", false, "Marks this option as a correct answer (default false).")
        ],
        ["flashcardSide"] =
        [
            new("text", "string", false, "Face Markdown/KaTeX text (provide text and/or imagePath)."),
            new("imagePath", "string", false, "Optional face image path (provide text and/or imagePath)."),
            new("position", "string", false, "Text placement relative to image (default 'belowImage').", ["belowImage", "aboveImage"])
        ],
        ["relabelBox"] =
        [
            new("label", "string", true, "Primary canonical label text."),
            new("aliases", "array<string>", false, "Optional additional accepted answers in recall mode."),
            new("rect", "array<number>", true, "Normalized [x, y, w, h] coordinates in 0..1.")
        ],
        ["diagramHotspot"] =
        [
            new("label", "string", true, "Hotspot label (matched against sidecar when masksPath is set, or displayed directly)."),
            new("note", "string", true, "Markdown/KaTeX annotation revealed when clicked."),
            new("rect", "array<number>", false, "Normalized [x, y, w, h] coordinates in 0..1 (required when no masksPath).")
        ],
        ["revealStep"] =
        [
            new("heading", "string", true, "Step cue/header text."),
            new("body", "string", true, "Step Markdown/KaTeX body revealed on click.")
        ],
        ["mechanismStep"] =
        [
            new("stepId", "integer", false, "Optional step identifier (auto-assigned if omitted)."),
            new("orderGroup", "integer", false, "1-based sequence group; equal values are parallel/commutative (required when isDistractor is false).", null, null, null, 1, null),
            new("text", "string", true, "Step Markdown/KaTeX text."),
            new("isDistractor", "boolean", false, "Marks a decoy step excluded from the correct sequence (default false).")
        ],
        ["classifyItem"] =
        [
            new("bucket", "string", true, "Target bucket name matching an entry in 'buckets'."),
            new("text", "string", true, "Sortable item chip Markdown/KaTeX text.")
        ],
        ["matchPair"] =
        [
            new("left", "string", true, "Left-column prompt item."),
            new("right", "string", true, "Right-column matching item.")
        ],
        ["linkCard"] =
        [
            new("id", "string", true, "Unique link card slug referenced via [text](mby://card/<id>)."),
            new("title", "string", false, "Optional hover card header title."),
            new("text", "string", false, "Hover card Markdown/KaTeX body text."),
            new("imagePath", "string", false, "Optional hover card image path.")
        ],
        ["caseSubQuestion"] =
        [
            new("topic", "string", true, "Non-case quiz topic (mcq, flashcard, fill-blank, assertion-reason, spot-error, diff, mechanism, relabel, classify, match, numeric)."),
            new("data", "object", true, "Typed payload object matching the sub-question topic schema.")
        ]
    };

    private static IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? BuildNestedTypes(
        IReadOnlyList<string> activeTopics,
        bool includeAll)
    {
        if (includeAll)
            return new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(AllNestedTypes, StringComparer.Ordinal);

        var result = new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal);
        foreach (var topic in activeTopics)
        {
            if (!TopicNestedTypeMap.TryGetValue(topic, out var typeNames))
                continue;
            foreach (var typeName in typeNames)
            {
                if (AllNestedTypes.TryGetValue(typeName, out var fields))
                    result[typeName] = fields;
            }
        }

        return result.Count > 0 ? result : null;
    }
}
