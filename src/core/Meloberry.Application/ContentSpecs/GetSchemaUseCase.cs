using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record GetSchemaQuery(
    IReadOnlyList<string>? Topics = null,
    bool IncludeIcons = false,
    bool IncludeNested = false,
    bool IncludeTemplates = false);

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
    string? MarkdownHint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? MarkdownStarter = null);

public sealed record GetSchemaResponse(
    IReadOnlyList<string> RequestedTopics,
    IReadOnlyList<SchemaTopicDefinition> Schemas,
    IReadOnlyList<SchemaLayoutPropertySpec>? LayoutProperties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string>? Icons = null,
    string SchemaVersion = "2.0",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? NestedTypes = null);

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
    ISpecIconProvider? iconProvider = null,
    IContentSpecRegistry? specRegistry = null)
{
    private readonly IContentSpecRegistry _specRegistry = specRegistry ?? ContentSpecRegistry.Default;

    private static readonly Dictionary<string, string> NonSpecTopicDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["session"] = "Study Session",
        ["article"] = "Study Article",
        ["quiz"] = "Practice Quiz",
        ["markdown"] = "Markdown Format",
        ["layouts"] = "Layout Properties",
        ["patch"] = "Surgical Patch",
        ["batch"] = "Atomic Batch",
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
        new("markdown", "other", "format"),
        new("layouts", "other", "format"),
        new("patch", "other", "workflow"),
        new("batch", "other", "workflow"),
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
        ["markdown"] = BuildMarkdownSchema,
        ["analyze"] = BuildAnalyzeSchema,
        ["pkg"] = BuildPkgSchema,
        ["build"] = BuildBuildSchema,
        ["batch"] = BuildBatchSchema,
        ["patch"] = BuildPatchSchema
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
            if (_specRegistry.TryGetByTopic(t, out var module))
            {
                var def = module.BuildSchemaDefinition();
                def = def with
                {
                    DisplayName = def.DisplayName ?? module.DisplayName,
                    ModeGroups = module.ModeGroups,
                    SupportsImage = module.SupportsImage,
                    MarkdownHint = query.IncludeTemplates ? module.MarkdownHint : null,
                    MarkdownStarter = query.IncludeTemplates ? module.MarkdownStarter : null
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
        IReadOnlyDictionary<string, string>? icons = query.IncludeIcons && iconProvider is not null
            ? iconProvider.GetIcons(requested.Count == 0 ? null : activeTopics)
            : null;
        IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>>? nestedTypes = query.IncludeNested
            ? BuildNestedTypes(activeTopics, includeAll: requested.Count == 0)
            : null;
        return Task.FromResult(Result<GetSchemaResponse>.Success(
            new GetSchemaResponse(activeTopics, schemas, layoutProps, icons, SchemaVersion: "2.0", NestedTypes: nestedTypes)));
    }

    private static IReadOnlyList<string>? ExpandGroupToken(string groupToken)
    {
        return groupToken switch
        {
            "@content" => TopicCatalog.Where(t => t.Scope == "content").Select(t => t.Topic).ToList(),
            "@containers" or "@container" => TopicCatalog.Where(t => t.Category == "container").Select(t => t.Topic).ToList(),
            "@blocks" or "@block" => TopicCatalog.Where(t => t.Category == "block").Select(t => t.Topic).ToList(),
            "@questions" or "@question" => TopicCatalog.Where(t => t.Category == "question").Select(t => t.Topic).ToList(),
            "@other" => TopicCatalog.Where(t => t.Scope == "other").Select(t => t.Topic).ToList(),
            "@formats" or "@format" => TopicCatalog.Where(t => t.Category == "format").Select(t => t.Topic).ToList(),
            "@workflows" or "@workflow" => TopicCatalog.Where(t => t.Category == "workflow").Select(t => t.Topic).ToList(),
            _ => null
        };
    }

    private static SchemaTopicDefinition BuildSessionSchema() =>
        new(
            Topic: "session",
            CompactSignature: """
                // Session root or append
                { kind:"session", name?:string, description?:string, components:[Article|Quiz] }
                // Ex: {"kind":"session","name":"Kinematics","components":[{"kind":"article","blocks":[{"kind":"text","text":"# Motion"}]}]}
                """,
            Command: "mby draft sync ./session.yaml [--dry-run] | mby build <src|-> -o <webDir>",
            Summary: "Study Session spec (creates Session_* or appends components).",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("kind", "string", false, "Must be 'session' when creating a session.", ["session"]),
                new("name", "string", false, "Session title."),
                new("description", "string", false, "Session description."),
                new("components", "array<component>", false, "Ordered article or quiz components.")
            ],
            Example: new
            {
                kind = "session",
                name = "Physics: Kinematics",
                description = "Motion and acceleration",
                components = new object[]
                {
                    new { kind = "article", title = "Equations", blocks = new object[] { new { kind = "text", text = "# Kinematics\n\n$$v = u + at$$" } } },
                    new { kind = "quiz", title = "Check", quizType = "mixed", questions = new object[] { new { type = "mcq", text = "SI unit of force?", options = new object[] { new { text = "N", isCorrect = true }, new { text = "J", isCorrect = false } } } } }
                }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildArticleSchema() =>
        new(
            Topic: "article",
            CompactSignature: """
                // Article component (ref auto-slugified from title if omitted; max 32, ^[a-z0-9][a-z0-9_-]{0,31}$)
                { kind:"article", ref?:string, title?:string, layoutOverrides?:Record<string,string>, blocks:[TextBlock|ImageBlock|CalloutBlock|TableBlock|DiagramExploreBlock|RevealBlock], links?:[{id:string,title?:string,text?:string,imagePath?:string}] }
                // Ex: {"kind":"article","ref":"core-laws","title":"Basics","blocks":[{"kind":"text","text":"## Law\n$$F=ma$$"}]}
                """,
            Command: "mby draft sync ./session.yaml | mby draft comp add article --title <t>",
            Summary: "Article component with ordered text/image/callout/table/diagram-explore/reveal blocks and optional hover link cards.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("kind", "string", true, "Use 'article'.", ["article"]),
                new("ref", "string", false, "Optional workspace-unique slug (auto-generated from title if omitted).", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("title", "string", false, "Section title."),
                new("layoutOverrides", "object<string,string>", false, "Bounded article layout overrides."),
                new("blocks", "array<block>", true, "Ordered text, image, callout, table, diagram-explore, or reveal blocks."),
                new("links", "array<linkCard>", false, "Optional hover link cards referenced via [text](mby://card/<id>).")
            ],
            Example: new
            {
                kind = "article",
                @ref = "core-laws",
                title = "Core Formulas",
                blocks = new object[]
                {
                    new { kind = "text", text = "## Newton's Second Law\n\n$$F = ma$$" },
                    new { kind = "image", imagePath = "images/force.png", caption = "Fig. 1: Force diagram", alt = "Force vector diagram" },
                    new { kind = "callout", tone = "pearl", title = "Key Rule", text = "SI unit of force is Newton (N)." }
                }
            },
            Scope: "content",
            Category: "container");

    private static SchemaTopicDefinition BuildQuizSchema() =>
        new(
            Topic: "quiz",
            CompactSignature: """
                // Standalone Quiz (Set_*) or Embedded Quiz Component (ref max 32, auto if omitted on component)
                { kind:"quiz", ref?:string /* max 32, ^[a-z0-9][a-z0-9_-]{0,31}$ */, quizType?:"mcq"|"flashcard"|"mixed", name?:string, description?:string, title?:string, layoutOverrides?:Record<string,string>, questions:[Mcq|Flashcard|FillBlank|AssertionReason|SpotError|Differentiation|Mechanism|RelabelImage|CaseGroup|Classify|Match|Numeric] }
                // Ex: {"kind":"quiz","quizType":"mixed","name":"Alg Quiz","questions":[{"type":"flashcard","front":{"text":"O(log n)?"},"back":{"text":"Binary search"}}]}
                """,
            Command: "mby draft sync ./session.yaml | mby draft comp add quiz --title <t>",
            Summary: "Standalone Quiz or embedded Quiz Component.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("kind", "string", false, "Use 'quiz' (or 'mcq'|'flashcard'|'mixed').", ["quiz", "mcq", "flashcard", "mixed"]),
                new("ref", "string", false, "Optional slug when embedded component (auto-generated if omitted).", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("quizType", "string", false, "Question mode.", ["mcq", "flashcard", "mixed"]),
                new("name", "string", false, "Title for standalone Set_*."),
                new("description", "string", false, "Description for standalone Set_*."),
                new("title", "string", false, "Section title when embedded Component_*."),
                new("layoutOverrides", "object<string,string>", false, "Bounded layout overrides (component only)."),
                new("questions", "array<question>", true, "Ordered mcq, flashcard, fill-blank, assertion-reason, spot-error, diff, mechanism, relabel, case, classify, match, or numeric objects.")
            ],
            Example: new
            {
                kind = "quiz",
                quizType = "mixed",
                name = "Algorithms Quiz",
                questions = new object[]
                {
                    new { type = "flashcard", front = new { text = "Binary search complexity?" }, back = new { text = "$O(\\log n)$" } }
                }
            },
            Scope: "content",
            Category: "container");


    private static SchemaTopicDefinition BuildMarkdownSchema() =>
        new(
            Topic: "markdown",
            CompactSignature: """
                // Markdown article, quiz, or modular directory input (replaces verbose JSON escaping)
                // Article frontmatter: ---\nkind: article\ntitle: "Cell Injury"\nref: cell-injury\n---
                //   Standalone image: ![alt](assets/fig_2.1.png "Caption") -> ImageBlock (stored as assets/<stem>_<hash8>.<ext>)
                //   Callout fence:    :::callout{ref?="slug" tone="clinical" title="Clinical Note"}\n...\n:::  (or :::pearl / :::clinical / :::warning with optional ref/title)
                //   Table fence:      :::table{title="..." stickyFirstCol=true hideableCols="2,3" /* 1-based */}\n| A | B |\n| --- | --- |\n| 1 | 2 |\n:::footnote\n...\n:::
                //   Native links:     :::link{id="slug" title?="..." image?="assets/fig.png"}\nCard Markdown\n:::  with [text](mby://card/slug), [art](mby://article/ref), or [ext](mby://session/Session_Id/ref)
                // Quiz frontmatter: ---\nkind: quiz\nquizType: mixed\ntitle: "Chapter Review"\n---
                //   MCQ fence:              :::mcq{ref?="slug" multi?=false maxOptions?=auto image?="path"}\nPrompt\n- [x] Right\n- [ ] Wrong\n:::explanation\n...\n:::
                //   Flashcard fence:        :::flashcard{ref?="slug" frontPosition?="belowImage"}\n:::front\n...\n:::back\n...\n:::
                //   Fill-blank fence:       :::fill-blank{fuzzy?=true caseSensitive?=false placeholder?="..."}\nText with {{primary | alias}}.\n:::explanation\n...\n:::
                //   Assertion-Reason fence: :::assertion-reason{answer="both-explain" scheme?="4opt"|"5opt" /* def: 5opt for both-false, else 4opt */}\nA: ...\nR: ...\n:::explanation\n...\n:::
                //   Spot-error fence:       :::spot-error{image?="assets/fig.png" requireFix?=false allowNoError?=false noError?=false}\nIn [span], x is [~~wrong~~ -> right].\n:::explanation\n...\n:::
                //   Diff fence:             :::diff{mode="fill"|"spot-wrong"|"rearrange" title?="..." bank?=false fuzzy?=true allowNoError?=false}\n| Feature | A | B |\n|---|---|---|\n| Row | {{ans | alias}} | ~~bad~~ -> fix \| alt |\n:::explanation\n...\n:::
                //   Mechanism fence:        :::mechanism{title?="..."}\n1. Step one\n2a. Parallel A\n2b. Parallel B\n! Decoy step\n:::explanation\n...\n:::
                //   Relabel fence:          :::relabel{image="assets/fig.png" masks?="assets/fig.masks.json" mode?="reveal"|"bank"|"recall" style?="solid"|"blur"|"pixelate"|"whiteout"}\nprompt: ...\nboxes:\n  - label: "A"\n    rect: [0.1, 0.2, 0.2, 0.1]\n:::explanation\n...\n:::
                //   Diagram-Explore fence:  :::diagram-explore{image="assets/fig.png" masks?="assets/fig.masks.json" title?="..." caption?="..."}\n- LabelA: Annotation Markdown\n:::  (or inline YAML boxes: [{label,rect,note}])
                //   Reveal fence:           :::reveal{title?="..." showFirst?=false}\n> Step 1 Heading\nStep 1 body\n:::
                //   Classify fence:         :::classify{title?="..."}\n[Bucket A]\n- Item 1\n[Bucket B]\n- Item 2\n:::explanation\n...\n:::
                //   Match fence:            :::match{title?="..."}\n- Term :: Match\n! Distractor\n:::explanation\n...\n:::
                //   Numeric fence:          :::numeric{answer=120 tolerance?="5%" unit?="mmHg" placeholder?="..." image?="..."}\nQuestion prompt\n:::explanation\n...\n:::
                //   Case fence:             :::case{title?="..." caption?="..."}\nShared vignette stem + optional ![img](assets/fig.png)\n::::mcq{explanation?="..."}\n...\n::::\n::::numeric{answer=5}\n...\n::::\n:::
                // Directory / manifest mode: mby draft sync ./session.yaml  or  mby build ./articles/ -o ./web (reads _session.md or session.json + sorted *.md/*.json)
                """,
            Command: "mby draft sync ./session.yaml [--dry-run]  |  mby build <dir|file.md> -o <webDir>",
            Summary: "Author articles and quizzes in clean Markdown + frontmatter or modular directories.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("title", "string", false, "YAML frontmatter title (falls back to first # Heading or filename stem)."),
                new("ref", "string", false, "YAML frontmatter ref (auto-slugified from filename/title if omitted).", null, RefKeyValidator.MaxLength, RefKeyValidator.Pattern),
                new("kind", "string", false, "'article' (default for prose .md), 'quiz' ('mcq'|'flashcard'|'mixed'), or 'session' (in _session.md).", ["article", "quiz", "mcq", "flashcard", "mixed", "session"]),
                new("quizType", "string", false, "Quiz mode when kind is 'quiz' (defaults to 'mixed').", ["mcq", "flashcard", "mixed"]),
                new("name", "string", false, "Session or standalone quiz name in frontmatter."),
                new("order", "array<string>", false, "Optional filename order override in _session.md.")
            ],
            Example: new
            {
                article = "---\ntitle: Cellular Responses\n---\n\n![Necrosis](assets/fig_2.1.png \"Fig. 2.1\")\n\n:::table{title=\"Necrosis vs Apoptosis\" stickyFirstCol=true hideableCols=\"2,3\"}\n| Feature | Necrosis | Apoptosis |\n| --- | --- | --- |\n| Energy | Passive | ATP-dependent |\n:::",
                quiz = "---\nkind: quiz\nquizType: mixed\ntitle: Quick Check\n---\n\n:::fill-blank{fuzzy=true}\nRate-limiting enzyme of glycolysis: {{phosphofructokinase-1 | PFK-1}}.\n:::\n\n:::assertion-reason{answer=\"both-no-explain\"}\nA: Aspirin is avoided in pediatric viral illness.\nR: Aspirin acetylates COX-1 irreversibly.\n:::\n\n:::spot-error{allowNoError=true}\nIn [hyperparathyroidism], calcium is [high] and phosphate is [~~high~~ -> low].\n:::"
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
                // Export/Import portable .mbypkg archive (2.0 schema; imports v1.0 & v2.0; desktop or android target)
                // Export: mby pkg export <wsId> <desktop|android> [outPath.mbypkg] [--include-layout]
                // Import: mby pkg import <file.mbypkg> [destDir]
                """,
            Command: "mby pkg export <wsId> <desktop|android> [outPath] [--include-layout] | mby pkg import <file.mbypkg> [destDir]",
            Summary: "Mandatory lint runs before export; default export writes <wsId>.mbypkg into the workspace's project root (for .meloberry/workspaces) or parent directory.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("targetPlatform", "string", true, "Target package consumer.", ["desktop", "android"]),
                new("--include-layout", "boolean", false, "Bundle non-default global/entity layout overrides."),
                new("outputPath", "string", false, "Optional .mbypkg file path, existing directory, or directory path ending with '/' or '\\' (non-existent paths without a trailing separator are treated as a file stem and receive '.mbypkg'; omitted defaults to <projectRoot>/<wsId>.mbypkg for .meloberry/workspaces, else <workspaceParent>/<wsId>.mbypkg)."),
                new("destDir", "string", false, "Optional import destination directory (defaults to CWD).")
            ],
            Example: new { exportCmd = "mby pkg export Session_123 android ./chapter2.mbypkg --json" },
            Scope: "other",
            Category: "workflow");

    private static SchemaTopicDefinition BuildBuildSchema() =>
        new(
            Topic: "build",
            CompactSignature: """
                // Compile Study WebApp from Workspace ID, JSON, Markdown file, or Directory
                // mby build <addr|spec.json|article.md|dir|-> [-o webDir] [--verify] [--static-only] [--ephemeral] [--timeout 30] [--preview] [--no-wait]
                """,
            Command: "mby build <addr|spec|dir|-> [-o webDir] [--verify] [--static-only] [--ephemeral] [--all-themes] [--signal|--no-signal] [--signal-dir dir] [--sync-draft] [--timeout 30] [--preview] [--no-wait] [--quiet|--verbose]",
            Summary: "Lints workspace, compiles standalone offline HTML/CSS/JS (+ search index), optionally emits all themes, syncs draft, or runs --verify CDP / --static-only check.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("target", "string", true, "Existing Session_*/Set_* ID (or workspace DB folder), spec file, Markdown directory, or '-'."),
                new("-o", "string", false, "Output web directory (defaults to <projectRoot>/<id>_web or <workspaceParent>/<id>_web for existing workspaces; ./mby_web for one-shot builds)."),
                new("--verify", "boolean", false, "Run headless browser verification immediately after building (exits 2 on failure)."),
                new("--static-only", "boolean", false, "Run static HTML/JS/CSS/DATA/asset verification without launching a browser."),
                new("--ephemeral", "boolean", false, "For one-shot builds, compile inside a temporary workspace and delete it afterwards."),
                new("--all-themes", "boolean", false, "Emit all 4 CSS themes (berry, light, dark, paper) and postMessage theme bridge."),
                new("--signal", "boolean", false, "Append webapp_built event to .meloberry/events.jsonl (default for build)."),
                new("--no-signal", "boolean", false, "Suppress .meloberry/events.jsonl event emission."),
                new("--signal-dir", "string", false, "Override directory for .meloberry/events.jsonl."),
                new("--sync-draft", "boolean", false, "Sync .meloberry/draft.json from the built source/workspace."),
                new("--timeout", "integer", false, "Headless browser verification timeout in seconds (default 30).", null, null, null, 5, 180),
                new("--preview", "boolean", false, "Open interactive local preview server."),
                new("--no-wait", "boolean", false, "Exit immediately after printing preview URL (with --preview).")
            ],
            Example: new { buildCmd = "mby build ./articles/ -o ./study_web --verify --json" },
            Scope: "other",
            Category: "workflow");

    private static SchemaTopicDefinition BuildBatchSchema() =>
        new(
            Topic: "batch",
            CompactSignature: """
                // Atomic JSON operations array (rolls back all steps on any failure; $0.id / $prev.id substitution in addr)
                // Ops: apply | scaffold | patch | move | reorder | clone | asset-add | asset-prune | rm | check | build | pkg | layout
                """,
            Command: "mby batch <file|->",
            Summary: "Executes a non-empty JSON array of operations atomically in one transaction with $0.id/$prev.id chaining.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("op", "string", true, "Operation kind for the step.", ["apply", "scaffold", "patch", "move", "reorder", "clone", "asset-add", "asset-prune", "rm", "check", "build", "pkg", "layout"]),
                new("addr", "string", false, "Target address (alias: target); supports $0.id..$N.id and $prev.id placeholders."),
                new("spec", "object", false, "Inline declarative spec for 'apply' (or pass 'file')."),
                new("data", "object", false, "Patch JSON object for 'patch' (alias: patch; or pass 'file', 'set', 'move')."),
                new("set", "array<string>", false, "Array of 'key=value' strings for 'patch'."),
                new("move", "string", false, "Reorder spec '<index>:<shift|exchange>' for 'patch'."),
                new("to", "string", false, "Destination component address for 'patch'/'clone'."),
                new("at", "integer", false, "1-based insertion index for 'apply'/'patch'/'clone'."),
                new("order", "array<string>", false, "Exact ID/#ref permutation for 'patch'."),
                new("ref", "string", false, "Custom ref slug for 'clone'."),
                new("file", "string", false, "Input file path for 'apply'/'patch'/'asset-add'."),
                new("kind", "string", false, "Asset kind ('image'|'markdown'|'auto') for 'asset-add'."),
                new("out", "string", false, "Output directory/path for 'apply', 'scaffold', 'build', or 'pkg'."),
                new("platform", "string", false, "Package platform for 'pkg' (default 'desktop').", ["desktop", "android"]),
                new("includeLayout", "boolean", false, "Bundle layout overrides for 'pkg'."),
                new("property", "string", false, "Layout property name for 'layout' (with 'target' and 'value')."),
                new("value", "string", false, "Layout property value for 'layout'.")
            ],
            Example: new object[]
            {
                new { op = "apply", spec = new { kind = "quiz", quizType = "mcq", name = "Draft" } },
                new { op = "patch", addr = "$0.id", data = new { name = "Final Quiz" } },
                new { op = "check", addr = "$0.id" }
            },
            Scope: "other",
            Category: "workflow");

    private static SchemaTopicDefinition BuildPatchSchema() =>
        new(
            Topic: "patch",
            CompactSignature: """
                // Surgical partial update / reorder by ID, #path, or #ref (strict per-entity keys; --set k=null clears nullable fields/overrides and rejects non-nullable fields; empty {} fails with Patch.Empty)
                // session|quiz: { name?, description? } | component: { title?, ref?, layoutOverrides?, links? }
                // block(text): { text?, ref? } | block(image): { imagePath?, caption?, alt?, ref? } | block(callout): { tone?, title?, text?, ref? }
                // block(table): { title?, caption?, stickyFirstCol?, hideableCols?, headers?, alignments?, rows?, footnote?, ref? }
                // block(diagram-explore): { title?, caption?, alt?, imagePath?, hotspots?, ref? } | block(reveal): { title?, showFirst?, steps?, ref? }
                // mcq: { text?, imagePath?, explanation?, isMultiCorrect?, maxOptions?, options?, ref?, layoutOverrides? }
                // flashcard: { front?:{text?,imagePath?,position?}, back?:{text?,imagePath?,position?}, ref?, layoutOverrides? }
                // fill-blank: { text?, fuzzy?, caseSensitive?, placeholder?, explanation?, ref?, layoutOverrides? }
                // assertion-reason: { assertion?, reason?, answer?, scheme?, explanation?, ref?, layoutOverrides? }
                // spot-error: { text?, imagePath?, requireFix?, allowNoError?, noError?, explanation?, ref?, layoutOverrides? }
                // diff: { mode?, title?, bank?, fuzzy?, caseSensitive?, allowNoError?, placeholder?, headers?, alignments?, rows?, explanation?, ref?, layoutOverrides? }
                // mechanism: { title?, steps?, explanation?, ref?, layoutOverrides? }
                // relabel: { imagePath?, prompt?, mode?, style?, boxes?, distractors?, fuzzy?, caseSensitive?, explanation?, ref?, layoutOverrides? }
                // case: { title?, stem?, imagePath?, caption?, questions?, explanation?, ref?, layoutOverrides? }
                // classify: { title?, buckets?, items?, explanation?, ref?, layoutOverrides? } | match: { title?, pairs?, distractors?, explanation?, ref?, layoutOverrides? }
                // numeric: { text?, prompt?, answer?, tolerance?, toleranceMode?, unit?, placeholder?, imagePath?, explanation?, ref?, layoutOverrides? }
                """,
            Command: "mby patch <addr> [file|-] [--set k=v] [--move idx:shift|exchange] [--to compAddr[:idx]] [--at idx] [--order id1,id2,...] [--md] [--subtype s] [--image path]",
            Summary: "Updates allowed fields of an existing entity via JSON object, Markdown (--md), and/or --set k=v, or reorders/moves with --move/--to/--order.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                new("addr", "string", true, "Target entity ID, <wsId>#c<n>[.b<m>|.q<m>], <setId>#q<m>, or <wsId>#<ref>."),
                new("--set", "string", false, "Repeatable key=value update; supports dot paths (layoutOverrides.<k>=<v|null>, front.text=...)."),
                new("--move", "string", false, "Reorder component, block, or question to 1-based index: '<idx>:shift' or '<idx>:exchange'."),
                new("--to", "string", false, "Move a block or question into another component in the same session (<compAddr>[:<idx>])."),
                new("--at", "integer", false, "Optional 1-based target index when combined with --to."),
                new("--order", "string", false, "Exact comma-separated permutation of IDs or #refs on a session, component, or quiz."),
                new("--md", "boolean", false, "Treat input file/'-' as a Markdown fragment (smart-wrapped for target type)."),
                new("--subtype", "string", false, "Optional subtype hint when using --md."),
                new("--image", "string", false, "Optional attached image path when using --md."),
                new("layoutOverrides", "object<string,string|null>", false, "Set bounded overrides or clear an override key with null (component/question).")
            ],
            Example: new
            {
                command = "mby patch Session_123#c2.q1 --set text=\"Updated prompt\" --set layoutOverrides.optionColumns=2 --json"
            },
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
        ["classify"] = ["bucket", "classifyItem"],
        ["match"] = ["matchPair"]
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
            new("position", "string", false, "Text placement relative to image (alias: textPosition; default 'belowImage').", ["belowImage", "aboveImage"])
        ],
        ["relabelBox"] =
        [
            new("label", "string", true, "Primary canonical label text."),
            new("aliases", "array<string>", false, "Optional additional accepted answers in recall mode."),
            new("rect", "array<number>", false, "Normalized [x, y, w, h] coordinates in 0..1 (alternative to x/y/w/h)."),
            new("x", "number", false, "Normalized left coordinate in [0..1)."),
            new("y", "number", false, "Normalized top coordinate in [0..1)."),
            new("w", "number", false, "Normalized width in (0..1]."),
            new("h", "number", false, "Normalized height in (0..1].")
        ],
        ["diagramHotspot"] =
        [
            new("label", "string", true, "Hotspot label (matched against sidecar when masksPath is set, or displayed directly)."),
            new("note", "string", true, "Markdown/KaTeX annotation revealed when clicked."),
            new("rect", "array<number>", false, "Normalized [x, y, w, h] coordinates in 0..1 (alternative to x/y/w/h when no masksPath)."),
            new("x", "number", false, "Normalized left coordinate in [0..1)."),
            new("y", "number", false, "Normalized top coordinate in [0..1)."),
            new("w", "number", false, "Normalized width in (0..1]."),
            new("h", "number", false, "Normalized height in (0..1].")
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
        ["bucket"] =
        [
            new("bucketId", "integer", true, "1-based category bucket identifier (when passing objects instead of string names).", null, null, null, 1, 4),
            new("name", "string", true, "Category bucket display name.")
        ],
        ["classifyItem"] =
        [
            new("bucket", "string", false, "Target bucket name (provide either bucket or bucketId)."),
            new("bucketId", "integer", false, "1-based target bucket identifier (provide either bucket or bucketId).", null, null, null, 1, 4),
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
