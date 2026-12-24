using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.Orchestration;

public sealed class AnalyzeSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "analyze";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "Verification & Telemetry";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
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
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
