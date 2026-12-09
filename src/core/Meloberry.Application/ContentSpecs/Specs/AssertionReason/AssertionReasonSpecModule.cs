using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public string MarkdownHint => "Wrap in `:::assertion-reason{answer=\"both-explain\"}` ... `:::` with `A:` and `R:` lines.";
    public string MarkdownStarter => ":::assertion-reason{answer=\"both-explain\"}\nA: Assertion statement.\nR: Reason explaining the assertion.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "assertion-reason",
            CompactSignature: """
                // Question: assertion-reason (auto-generates standard 4- or 5-option choices from canonical answer enum)
                { type:"assertion-reason", ref?:string, assertion:string, reason:string, answer:"both-explain"|"both-no-explain"|"a-true-r-false"|"a-false-r-true"|"both-false", scheme?:"4opt"|"5opt" /* def: 5opt for both-false, else 4opt; both-false forbids 4opt */, explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::assertion-reason{answer="both-no-explain" scheme?="4opt"|"5opt"}\nA: ...\nR: ...\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::assertion-reason{...} in Markdown",
            Summary: "Standardized Assertion (A) & Reason (R) question without repetitive option boilerplate.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("assertion-reason"),
                SpecModuleHelpers.RefField,
                new("assertion", "string", true, "Assertion (A) statement Markdown/KaTeX."),
                new("reason", "string", true, "Reason (R) statement Markdown/KaTeX."),
                new("answer", "string", true, "Canonical answer enum.", ["both-explain", "both-no-explain", "a-true-r-false", "a-false-r-true", "both-false"]),
                new("scheme", "string", false, "Option scheme (defaults to '5opt' when answer is 'both-false', else '4opt'; explicit '4opt' with 'both-false' fails lint).", ["4opt", "5opt"]),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "assertion-reason",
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
        if (!Phase1PayloadRules.IsValidAssertionReasonAnswer(p.Answer))
            context.AddError("Lint.InvalidAssertionReasonAnswer", pq.Id, $"Invalid Assertion-Reason answer '{p.Answer}'. Allowed: {string.Join(", ", Phase1PayloadRules.AssertionReasonAnswers)}.");
        if (!Phase1PayloadRules.IsValidAssertionReasonScheme(p.Scheme) ||
            (string.Equals(p.Answer?.Trim(), "both-false", StringComparison.OrdinalIgnoreCase) &&
             string.Equals(p.Scheme?.Trim(), "4opt", StringComparison.OrdinalIgnoreCase)))
        {
            context.AddError("Lint.InvalidAssertionReasonScheme", pq.Id, $"Invalid Assertion-Reason scheme '{p.Scheme}' for answer '{p.Answer}'. Use '5opt' when answer is 'both-false'.");
        }
        return Task.CompletedTask;
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) && ar is not null)
        {
            obj["assertion"] = ar.Assertion;
            obj["reason"] = ar.Reason;
            obj["answer"] = ar.Answer;
            SpecModuleHelpers.AddIfNotEmpty(obj, "scheme", ar.Scheme);
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", ar.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (ar is not null)
        {
            attrs.Add($"answer=\"{ar.Answer}\"");
            if (!string.IsNullOrWhiteSpace(ar.Scheme)) attrs.Add($"scheme=\"{ar.Scheme}\"");
        }
        sb.AppendLine($"{fence}assertion-reason{{{string.Join(' ', attrs)}}}");
        sb.AppendLine($"A: {ar?.Assertion ?? string.Empty}");
        sb.AppendLine($"R: {ar?.Reason ?? string.Empty}");
        SpecModuleHelpers.AppendExplanationAndLayout(sb, ar?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "assertion", "reason", "answer", "scheme", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<AssertionReasonPayload>(pq.PayloadJson, out var current) || current is null)
            return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Existing assertion-reason question has corrupted payload JSON.", ErrorType.Validation));

        var assertion = current.Assertion;
        var reason = current.Reason;
        var answer = current.Answer;
        var scheme = current.Scheme;
        var explanation = current.Explanation;
        bool schemeExplicit = false;

        if (SpecPatchHelpers.TryReadRequiredString(patch, "assertion", out var aVal, out var aErr)) assertion = aVal;
        else if (aErr is not null) return Task.FromResult<Result>(aErr);
        if (SpecPatchHelpers.TryReadRequiredString(patch, "reason", out var rVal, out var rErr)) reason = rVal;
        else if (rErr is not null) return Task.FromResult<Result>(rErr);
        if (SpecPatchHelpers.TryGetProp(patch, "answer", out var ansNode))
        {
            if (ansNode is null || ansNode.GetValueKind() != JsonValueKind.String)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'answer' must be a valid assertion-reason enum string.", ErrorType.Validation, Path: "answer"));
            var rawAns = Phase1PayloadRules.NormalizeAssertionReasonAnswer(ansNode.GetValue<string>());
            if (!Phase1PayloadRules.IsValidAssertionReasonAnswer(rawAns))
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Invalid answer '{rawAns}'. Allowed: {string.Join(", ", Phase1PayloadRules.AssertionReasonAnswers)}.", ErrorType.Validation, Path: "answer"));
            answer = rawAns;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "scheme", out var schNode))
        {
            if (schNode is null || schNode.GetValueKind() != JsonValueKind.String)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'scheme' must be '4opt' or '5opt'.", ErrorType.Validation, Path: "scheme"));
            var rawSch = schNode.GetValue<string>().Trim().ToLowerInvariant();
            if (!Phase1PayloadRules.IsValidAssertionReasonScheme(rawSch))
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", $"Invalid scheme '{rawSch}'. Use '4opt' or '5opt'.", ErrorType.Validation, Path: "scheme"));
            scheme = rawSch;
            schemeExplicit = true;
        }
        if (answer == "both-false" && scheme == "4opt")
        {
            if (schemeExplicit)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Answer 'both-false' requires scheme '5opt'.", ErrorType.Validation, Path: "scheme"));
            scheme = "5opt";
        }
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return Task.FromResult<Result>(expErr);

        return Task.FromResult(pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new AssertionReasonPayload(assertion, reason, answer, scheme, explanation))));
    }
}
