using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.AssertionReason;
using Meloberry.Domain.Kernel;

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
                // Quiz spec: assertion-reason (auto-generates 4/5-option choices or uses customOptions[])
                { id?:string, topic:"assertion-reason", data:{ assertion:string, reason:string, answer:string, scheme?:"4opt"|"5opt", imagePath?:string, customOptions?:[{code:string,label:string}], explanation?:string }, layoutOverrides?:Record<string,string> }
                """,
            Command: "Inside quiz or caseStudy specs[]",
            Summary: "Standardized Assertion (A) & Reason (R) question with optional prompt image and custom exam-specific option sets.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.RefField,
                SpecModuleHelpers.TopicField("assertion-reason"),
                new("assertion", "string", true, "Assertion (A) statement Markdown/KaTeX."),
                new("reason", "string", true, "Reason (R) statement Markdown/KaTeX."),
                new("answer", "string", true, "Canonical answer enum or matching customOptions[].code."),
                new("scheme", "string", false, "Option scheme ('4opt'|'5opt'; ignored when customOptions is set).", ["4opt", "5opt"]),
                new("imagePath", "string", false, "Optional prompt image path rendered above Assertion/Reason."),
                new("customOptions", "array<{code,label}>", false, "Optional 2..6 custom exam-specific options overriding 4opt/5opt."),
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

    public async Task<Result<string?>> MaterializeQuestionPayloadAsync(SpecPayloadMaterializationContext context, CancellationToken ct)
    {
        if (!PayloadCodec.TryDeserialize<AssertionReasonPayload>(context.Spec.PayloadJson, out var parsed) || parsed is null)
            return new Error("Json.InvalidQuestion", "Assertion-Reason question requires 'assertion', 'reason', and 'answer'.", ErrorType.Validation);
        var normalizedAnswer = parsed.CustomOptions is { Count: > 0 }
            ? (parsed.Answer ?? string.Empty).Trim()
            : PayloadRules.NormalizeAssertionReasonAnswer(parsed.Answer);
        var resolvedScheme = PayloadRules.ResolveAssertionReasonScheme(parsed.Scheme, normalizedAnswer);
        string? storedImg = null;
        if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
        {
            var imgCopy = await context.ResolveImageAsync(parsed.ImagePath, ct);
            if (!imgCopy.IsSuccess) return imgCopy.Error!;
            storedImg = imgCopy.Value;
        }
        var customOpts = parsed.CustomOptions is { Count: > 0 }
            ? parsed.CustomOptions.Where(o => o is not null).Select(o => new AssertionReasonCustomOption(o.Code.Trim(), o.Label.Trim())).ToList()
            : null;
        return PayloadCodec.Serialize(parsed with { Answer = normalizedAnswer, Scheme = resolvedScheme, ImagePath = storedImg, CustomOptions = customOpts });
    }

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<AssertionReasonPayload>(pq, "Assertion-Reason", context, out var p)) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(p.Assertion) || string.IsNullOrWhiteSpace(p.Reason))
            context.AddError("Lint.EmptyAssertionOrReason", pq.Id, "Assertion-Reason question requires non-empty Assertion (A) and Reason (R).");
        if (p.CustomOptions is { Count: > 0 })
        {
            if (p.CustomOptions.Count < 2 || p.CustomOptions.Count > 6)
                context.AddError("Lint.InvalidAssertionReasonOptions", pq.Id, "Assertion-Reason customOptions must contain between 2 and 6 options.");
            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var opt in p.CustomOptions)
            {
                if (opt is null || string.IsNullOrWhiteSpace(opt.Code) || string.IsNullOrWhiteSpace(opt.Label))
                    context.AddError("Lint.InvalidAssertionReasonOptions", pq.Id, "Each custom option requires non-empty 'code' and 'label'.");
                else if (!codes.Add(opt.Code.Trim()))
                    context.AddError("Lint.InvalidAssertionReasonOptions", pq.Id, $"Duplicate custom option code '{opt.Code}'.");
            }
            if (!codes.Contains(p.Answer?.Trim() ?? string.Empty))
                context.AddError("Lint.InvalidAssertionReasonAnswer", pq.Id, $"Assertion-Reason answer '{p.Answer}' does not match any code in customOptions.");
        }
        else
        {
            if (!PayloadRules.IsValidAssertionReasonAnswer(p.Answer))
                context.AddError("Lint.InvalidAssertionReasonAnswer", pq.Id, $"Invalid Assertion-Reason answer '{p.Answer}'. Allowed: {string.Join(", ", PayloadRules.AssertionReasonAnswers)}.");
            if (!PayloadRules.IsValidAssertionReasonScheme(p.Scheme) ||
                (string.Equals(p.Answer?.Trim(), "both-false", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(p.Scheme?.Trim(), "4opt", StringComparison.OrdinalIgnoreCase)))
            {
                context.AddError("Lint.InvalidAssertionReasonScheme", pq.Id, $"Invalid Assertion-Reason scheme '{p.Scheme}' for answer '{p.Answer}'. Use '5opt' when answer is 'both-false'.");
            }
        }
        return Task.CompletedTask;
    }
}
