using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Case;

namespace Meloberry.Application.ContentSpecs.Specs.Case;

public sealed class CaseSpecModule : IContentSpecModule
{
    public static CaseSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => CaseSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public IReadOnlyDictionary<string, IReadOnlyList<TopicFieldSpec>> NestedTypes { get; } =
        new Dictionary<string, IReadOnlyList<TopicFieldSpec>>(StringComparer.Ordinal)
        {
            ["caseSubQuestion"] =
            [
                new("topic", "string", true, "Non-case quiz topic (mcq, flashcard, fill-blank, assertion-reason, spot-error, diff, mechanism, relabel, classify, match, numeric)."),
                new("data", "object", true, "Typed payload object matching the sub-question topic schema.")
            ]
        };
    public string AuthoringHint => "Provide shared stem and >=2 non-case sub-questions [{topic, data}].";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "case",
            CompactSignature: """
                // Quiz spec: case (shared vignette stem + 2+ nested sub-questions; no nested 'case')
                { id?:string, topic:"case", data:{ title?:string, stem:string, imagePath?:string, caption?:string, questions:[{topic:string, data:object}], explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz.specs[]",
            Summary: "Pinned shared vignette/case stem driving multiple linked interactive sub-questions with rolled-up telemetry.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("case"),
                new("title", "string", false, "Optional case heading."),
                new("stem", "string", true, "Shared Markdown/KaTeX vignette stem."),
                new("imagePath", "string", false, "Optional image attached to the shared stem."),
                new("caption", "string", false, "Optional caption for the stem image."),
                new("questions", "array<caseSubQuestion>", true, "2 or more non-case sub-questions ({topic, data})."),
                new("explanation", "string", false, "Optional overall case takeaway Markdown/KaTeX."),
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                title = "Renal Vignette",
                stem = "A patient presents with hypertension and hypokalemia.",
                questions = new object[]
                {
                    new { topic = "mcq", data = new { text = "Likely hormone elevated?", options = new object[] { new { text = "Aldosterone", isCorrect = true }, new { text = "ADH", isCorrect = false } } } },
                    new { topic = "numeric", data = new { prompt = "Normal serum K+ lower bound:", answer = 3.5, tolerance = 0.2, toleranceMode = "absolute", unit = "mEq/L" } }
                }
            },
            Scope: "content",
            Category: "question");

    public async Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return;
        if (!SpecModuleHelpers.TryDeserializePayload<CaseGroupPayload>(pq, "Case", context, out var p)) return;
        if (string.IsNullOrWhiteSpace(p.Stem))
            context.AddError("Lint.EmptyCaseStem", pq.Id, "Case question vignette stem cannot be empty.");
        if (!string.IsNullOrWhiteSpace(p.ImagePath))
            await context.CheckImageAssetAsync(p.ImagePath, $"{pq.Id}:image", ct);
        if (p.Questions is null || p.Questions.Count < 2)
            context.AddError("Lint.InsufficientCaseQuestions", pq.Id, $"Case question has {p.Questions?.Count ?? 0} sub-question(s); at least 2 are required.");
        else if (p.Questions.Count > PayloadRules.MaxCaseQuestions)
            context.AddWarning("Lint.ExcessiveCaseQuestions", pq.Id, $"Case question has {p.Questions.Count} sub-questions (recommended max {PayloadRules.MaxCaseQuestions}).");
        if (p.Questions is not null)
        {
            foreach (var sub in p.Questions)
            {
                if (sub is null)
                {
                    context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Case sub-question cannot be null.");
                    continue;
                }
                if (!Quiz.TryParseQuestionType(sub.Type, out var subType))
                {
                    context.AddError("Lint.InvalidQuestionPayload", $"{pq.Id}:sub-{sub.Index}", $"Invalid case sub-question type '{sub.Type}'.");
                    continue;
                }
                if (subType == QuestionType.CaseGroup)
                {
                    context.AddError("Lint.NestedCaseNotAllowed", $"{pq.Id}:sub-{sub.Index}", "Nested 'case' sub-questions inside 'case' are not allowed.");
                    continue;
                }

                var subId = $"{pq.Id}:sub-{sub.Index}";
                var rehydrated = sub.RehydrateToDomainQuestion(subType, subId, pq.ContainerId);
                await context.LintNestedQuestionAsync(rehydrated, ct);
            }
        }
    }
}
