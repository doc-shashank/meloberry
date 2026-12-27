using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.Orchestration;

public sealed class VerifySchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "verify";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "WebApp Verification";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Zero-touch static or headless browser WebApp QA
                // mby verify <webDir|out.html> [--static-only] [--timeout 30] [--json]
                """,
            Command: "mby verify <webDir|out.html> [--static-only] [--timeout 30]",
            Summary: "Verifies compiled WebApp HTML/JS/CSS/DATA assets statically or via headless browser inspection (slides, images, overflow, KaTeX, console errors).",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("--static-only", "boolean", false, "Validate HTML/JS/CSS/DATA/asset existence on disk without launching a browser."),
                new("--timeout", "integer", false, "Headless browser timeout in seconds (default 30).", null, null, null, 5, 180)
            ],
            Example: new { command = "mby verify ./study_web --json" },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
