using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.Orchestration;

public sealed class AnalyzeSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "analyze";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "Learning Telemetry & Analysis";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Learning telemetry ingestion, live capture, and session analysis
                // mby analyze <webDir|report.json> [--ingest file|-] [--all] [--live] [--no-wait] [--json]
                """,
            Command: "mby analyze <webDir|report.json> [--ingest file|-] [--all] [--live] [--no-wait]",
            Summary: "Ingests external study telemetry reports, captures live study runs over /api/analysis, or summarizes captured *.analysis.json session telemetry.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("--ingest", "string", false, "Validate and store an analysis telemetry report JSON (file or '-') into <webDir>/reports/ and update the spaced-repetition schedule."),
                new("--live", "boolean", false, "Launch interactive browser preview + /api/analysis receiver to record *.analysis.json."),
                new("--all", "boolean", false, "Aggregate all saved *.analysis.json reports in <webDir>/reports."),
                new("--no-wait", "boolean", false, "Exit immediately after printing URL in --live mode.")
            ],
            Example: new { command = "mby analyze ./study_web --all --json" },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
