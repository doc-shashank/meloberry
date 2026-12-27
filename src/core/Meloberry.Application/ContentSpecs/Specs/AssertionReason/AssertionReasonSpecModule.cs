using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.AssertionReason;

namespace Meloberry.Application.ContentSpecs.Specs.AssertionReason;

public sealed class AssertionReasonSpecModule : IContentSpecModule
{
    public static AssertionReasonSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => AssertionReasonSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("scheme", "Scheme", false,
        [
            new("4opt", "4-opt", "assertion-reason-4opt"),
            new("5opt", "5-opt", "assertion-reason-5opt")
        ]),
        new("options", "Extra", true,
        [
            new("both-false", "Include both-false", "assertion-reason-both-false")
        ])
    ];
    public string AuthoringHint => "Provide assertion, reason, answer enum, optional scheme ('4opt'|'5opt'), and explanation.";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "assertion-reason",
            CompactSignature: """
                // Quiz spec: assertion-reason (auto-generates standard 4- or 5-option choices from canonical answer enum)
                { id?:string, topic:"assertion-reason", data:{ assertion:string, reason:string, answer:"both-explain"|"both-no-explain"|"a-true-r-false"|"a-false-r-true"|"both-false", scheme?:"4opt"|"5opt", explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Standardized Assertion (A) & Reason (R) question without repetitive option boilerplate.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("assertion-reason"),
                new("assertion", "string", true, "Assertion (A) statement Markdown/KaTeX."),
                new("reason", "string", true, "Reason (R) statement Markdown/KaTeX."),
                new("answer", "string", true, "Canonical answer enum.", ["both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"]),
                new("scheme", "string", false, "Option scheme (defaults to '5opt' when answer is 'both-false', else '4opt'; explicit '4opt' with 'both-false' fails lint).", ["4opt", "5opt"]),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                assertion = "Aspirin is avoided in children with viral infections.",
                reason = "Aspirin irreversibly acetylates COX-1 and COX-2.",
                answer = "both-no-explain",
                scheme = "4opt",
                explanation = "Avoidance is specifically due to Reye syndrome risk."
            },
            Scope: "content",
            Category: "question");

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<AssertionReasonPayload>(pq, "Assertion-Reason", context, out var p)) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(p.Assertion) || string.IsNullOrWhiteSpace(p.Reason))
            context.AddError("Lint.EmptyAssertionOrReason", pq.Id, "Assertion-Reason question requires non-empty Assertion (A) and Reason (R).");
        if (!PayloadRules.IsValidAssertionReasonAnswer(p.Answer))
            context.AddError("Lint.InvalidAssertionReasonAnswer", pq.Id, $"Invalid Assertion-Reason answer '{p.Answer}'. Allowed: {string.Join(", ", PayloadRules.AssertionReasonAnswers)}.");
        if (!PayloadRules.IsValidAssertionReasonScheme(p.Scheme) ||
            (string.Equals(p.Answer?.Trim(), "both-false", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(p.Scheme?.Trim(), "4opt", StringComparison.OrdinalIgnoreCase)))
        {
            context.AddError("Lint.InvalidAssertionReasonScheme", pq.Id, $"Invalid Assertion-Reason scheme '{p.Scheme}' for answer '{p.Answer}'. Use '5opt' when answer is 'both-false'.");
        }
        return Task.CompletedTask;
    }
}
