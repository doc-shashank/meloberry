using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.WebApp;

public sealed class WebAppSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "build";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "WebApp Build";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Compile Study WebApp from Session ID or session.json (or '-' stdin)
                // mby build <addr|session.json|-> [-o webDir|out.html] [--single-file] [--verify] [--static-only] [--save-session] [--session <id>] [--attach-source <file>...] [--timeout 30] [--preview] [--no-wait]
                """,
            Command: "mby build <addr|session.json|-> [-o webDir|out.html] [--single-file] [--verify] [--static-only] [--save-session] [--session <id>] [--attach-source <file>...] [--all-themes] [--theme <t>] [--skip-invalid] [--timeout 30] [--preview] [--no-wait] [--quiet|--verbose]",
            Summary: "Lints session, compiles standalone offline HTML/CSS/JS (folder bundle or --single-file portable HTML) with 4-theme reader controls, offline progress resume, and printable worksheet/answer-key modes.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("target", "string", true, "Existing Session_* ID, session.json file, or '-'."),
                new("-o", "string", false, "Output web directory (or .html path when --single-file is set)."),
                new("--single-file", "boolean", false, "Emit a single portable self-contained .html file with inlined CSS, JS, KaTeX, and images."),
                new("--verify", "boolean", false, "Run headless browser verification immediately after building (exits 2 on failure)."),
                new("--static-only", "boolean", false, "Run static HTML/JS/CSS/DATA/asset verification without launching a browser."),
                new("--save-session", "boolean", false, "For one-shot session.json builds, save the compiled session to the managed library instead of building ephemerally."),
                new("--session", "string", false, "Update an existing managed Session_* in place when building from session.json."),
                new("--attach-source", "string", false, "Attach source file(s) to the target session (repeatable; requires --save-session or --session <id> when building from session.json)."),
                new("--all-themes", "boolean", false, "Emit all 4 CSS themes (berry, light, dark, paper) and enable runtime theme switching."),
                new("--theme", "string", false, "Default WebApp theme override (berry, light, dark, paper)."),
                new("--skip-invalid", "boolean", false, "Opt-in partial build: omit incomplete or lint-failing items and report skippedItems[]."),
                new("--timeout", "integer", false, "Headless browser verification timeout in seconds (default 30).", null, null, null, 5, 180),
                new("--preview", "boolean", false, "Open interactive local preview server."),
                new("--no-wait", "boolean", false, "Exit immediately after printing preview URL (with --preview).")
            ],
            Example: new { buildCmd = "mby build ./session.json -o ./study_web --verify --json" },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
