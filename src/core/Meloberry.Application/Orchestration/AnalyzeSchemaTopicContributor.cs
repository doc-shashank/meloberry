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
                // mby analyze ingest <file|dir|-> [webDir] [--update-schedule-on-cram] [--json]
                // mby analyze live <webDir> [--no-wait] [--json]
                // mby analyze report <webDir|report.json> [--all] [--json]
                """,
            Command: "mby analyze <ingest|live|report> ...",
            Summary: "Ingests external study telemetry reports (SessionAnalysisReport schemaVersion '1.0'), captures live study runs over /api/analysis, or summarizes captured *.analysis.json session telemetry.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("schemaVersion", "string", true, "Must be '1.0'."),
                new("workspaceId", "string", true, "Target Session_* ID that generated this telemetry report."),
                new("sessionMode", "string", true, "'standard', 'review', or 'cram'."),
                new("completedAtUtc", "string", false, "ISO-8601 UTC timestamp of session completion."),
                new("summary", "object", true, "Summary counters including flashcardRatings ({again, hard, good, easy}), totalQuestions, correctCount, incorrectCount."),
                new("slides", "array<object>", true, "Per-slide telemetry entries: {slideId, refKey?, componentId?, kind, outcome ('Again'|'Hard'|'Good'|'Easy'), timeSpentMs, selectedDistractors?, subItemResults?[]}. Each subItemResults entry MUST contain non-empty 'subItemId' (string), optional 'label' (string), 'passed' (boolean), and optional 'selectedValue' (string)."),
                new("weakItemIds", "array<string>", false, "Optional explicit list of weak slideIds/refKeys (auto-augmented from failed slides).")
            ],
            Example: new
            {
                schemaVersion = "1.0",
                workspaceId = "Session_01ABC",
                sessionMode = "standard",
                summary = new { totalQuestions = 1, correctCount = 0, incorrectCount = 1, flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 } },
                slides = new[]
                {
                    new
                    {
                        slideId = "q_1",
                        refKey = "quiz_1.relabel_1",
                        kind = "relabel",
                        outcome = "Again",
                        timeSpentMs = 8400,
                        subItemResults = new[]
                        {
                            new { subItemId = "box_1", label = "Selectin", passed = false, selectedValue = "Integrin" }
                        }
                    }
                }
            },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
