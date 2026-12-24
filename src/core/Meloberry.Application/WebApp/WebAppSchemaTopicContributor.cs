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
                // Compile Study WebApp from Workspace ID or Canonical session.json (or '-' stdin)
                // mby build <addr|session.json|-> [-o webDir|out.html] [--single-file] [--verify] [--static-only] [--ephemeral] [--timeout 30] [--preview] [--no-wait]
                """,
            Command: "mby build <addr|session.json|-> [-o webDir|out.html] [--single-file] [--verify] [--static-only] [--ephemeral] [--all-themes] [--no-signal] [--signal-dir dir] [--sync-draft] [--timeout 30] [--preview] [--no-wait] [--quiet|--verbose]",
            Summary: "Lints workspace, compiles standalone offline HTML/CSS/JS (folder bundle or --single-file portable HTML) with 4-theme reader controls, offline progress resume, and printable worksheet/answer-key modes.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("target", "string", true, "Existing Session_* ID (or workspace DB folder), session.json file, or '-'."),
                new("-o", "string", false, "Output web directory (or .html path when --single-file is set)."),
                new("--single-file", "boolean", false, "Emit a single portable self-contained .html file with inlined CSS, JS, KaTeX, and base64 images."),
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
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
