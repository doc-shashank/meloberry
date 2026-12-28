using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;

namespace Meloberry.Application.Orchestration;

public sealed class ReviewSchemaTopicContributor : ISchemaTopicContributor
{
    public string Topic => "review";
    public string Scope => "other";
    public string Category => "workflow";
    public string DisplayName => "Learning Telemetry & Spaced-Repetition Review";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: Topic,
            CompactSignature: """
                // Learning telemetry ingestion, attempt reports, SRS diagnostics, and review/cram decks
                // mby review ingest <file|dir|-> [webDir] [--update-schedule-on-cram] [--json]
                // mby review report <webDir|report.json> [--all] [--json]
                // mby review <status|insights|dashboard|exams|reconcile|build|export> [options] [--json]
                """,
            Command: "mby review <ingest|report|status|insights|dashboard|exams|reconcile|build|export> ...",
            Summary: "Ingests attempted WebApp telemetry reports (SessionAnalysisReport schemaVersion '1.0'), summarizes captured *.analysis.json runs, inspects SRS queues/insights/dashboard/exams, reconciles refKeys, and compiles or exports review/cram decks.",
            DisallowUnmappedProperties: false,
            Fields:
            [
                new("schemaVersion", "string", true, "Must be '1.0'."),
                new("workspaceId", "string", true, "Target Session_* ID that generated this telemetry report."),
                new("title", "string", true, "Display title of the study session."),
                new("startedAtUtc", "string", true, "ISO-8601 UTC timestamp when the study session started."),
                new("completedAtUtc", "string", true, "ISO-8601 UTC timestamp of session completion."),
                new("totalDurationMs", "integer", true, "Total active study duration in milliseconds."),
                new("sessionMode", "string", false, "'standard' (default), 'review', or 'cram'.", ["standard", "review", "cram"]),
                new("summary", "object", true, "Summary counters: {totalSlides, gradedTotal, gradedCorrectFirstTry, gradedCorrectFinal, gradedAccuracyPercent, flashcardTotal, flashcardRatings:{again, hard, good, easy}, articleSlidesViewed}."),
                new("slides", "array<object>", true, "Per-slide telemetry entries: {slideIndex, id, kind, activeTimeSpentMs, visitedCount, checkAttempts?, selectedOptionIndices?, correctOptionIndices?, firstTryCorrect?, isCorrect?, flipCount?, flashcardRating? ('again'|'hard'|'good'|'easy'), refKey?, componentId?, topicTitle?, selectedDistractors?, subItemResults?[]}. Each subItemResults entry MUST contain non-empty 'subItemId' (string), optional 'label' (string), 'passed' (boolean), and optional 'selectedValue' (string)."),
                new("weakItemIds", "array<string>", false, "Optional explicit list of weak slide IDs (auto-augmented from failed slides).")
            ],
            Example: new
            {
                schemaVersion = "1.0",
                workspaceId = "Session_20261201_120000_001",
                title = "Cardiology Review",
                startedAtUtc = "2026-12-01T12:00:00.0000000+00:00",
                completedAtUtc = "2026-12-01T12:05:00.0000000+00:00",
                totalDurationMs = 8400,
                sessionMode = "standard",
                summary = new
                {
                    totalSlides = 1,
                    gradedTotal = 1,
                    gradedCorrectFirstTry = 0,
                    gradedCorrectFinal = 0,
                    gradedAccuracyPercent = 0.0,
                    flashcardTotal = 0,
                    flashcardRatings = new { again = 0, hard = 0, good = 0, easy = 0 },
                    articleSlidesViewed = 0
                },
                slides = new[]
                {
                    new
                    {
                        slideIndex = 1,
                        id = "Q_20261201_120000_002",
                        kind = "relabel",
                        activeTimeSpentMs = 8400,
                        visitedCount = 1,
                        checkAttempts = 1,
                        firstTryCorrect = false,
                        isCorrect = false,
                        refKey = "quiz_1.relabel_1",
                        componentId = "quiz_1",
                        subItemResults = new[]
                        {
                            new { subItemId = "box_1", label = "Selectin", passed = false, selectedValue = "Integrin" }
                        }
                    }
                },
                weakItemIds = new[] { "Q_20261201_120000_002" }
            },
            Scope: Scope,
            Category: Category,
            DisplayName: DisplayName);
}
