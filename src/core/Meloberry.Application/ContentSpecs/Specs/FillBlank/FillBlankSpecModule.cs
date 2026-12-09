using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.FillBlank;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.FillBlank;

public sealed class FillBlankSpecModule : IContentSpecModule
{
    public static FillBlankSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => FillBlankSpecDescriptor.Instance;
    public IReadOnlyList<SchemaModeGroupSpec> ModeGroups { get; } =
    [
        new("matching", "Matching", true,
        [
            new("fuzzy", "Fuzzy", "fill-blank-fuzzy"),
            new("caseSensitive", "Case-sensitive", "fill-blank-caseSensitive")
        ])
    ];
    public string MarkdownHint => "Wrap in `:::fill-blank` ... `:::` and mark answers with `{{primary | alias}}`.";
    public string MarkdownStarter => ":::fill-blank\nDepolarization is driven by rapid influx of {{sodium | Na+}} ions.\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "fill-blank",
            CompactSignature: """
                // Question: fill-blank (free recall with {{primary | alias}} slots, fuzzy/Greek matching & self-grade override)
                { type:"fill-blank", ref?:string, text:string, fuzzy?:bool, caseSensitive?:bool, placeholder?:string, explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::fill-blank{fuzzy=true caseSensitive=false placeholder?="..."}\nEnzyme is {{phosphofructokinase-1 | PFK-1}}.\n:::explanation\n...\n:::
                """,
            Command: "Inside quiz.questions[] or :::fill-blank{...} in Markdown",
            Summary: "Free-recall fill-in-the-blank question with aliases, Greek/fuzzy tolerance, and self-grade override.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("fill-blank"),
                SpecModuleHelpers.RefField,
                new("text", "string", true, "Prompt containing >=1 '{{primary | alias}}' blank slot."),
                new("fuzzy", "boolean", false, "Allow Levenshtein distance <= 1 for answers >= 6 chars (default true)."),
                new("caseSensitive", "boolean", false, "Require exact letter case match (default false)."),
                new("placeholder", "string", false, "Optional blank input placeholder text (empty by default)."),
                SpecModuleHelpers.ExplanationField,
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "fill-blank",
                text = "Rate-limiting enzyme of glycolysis is {{phosphofructokinase-1 | PFK-1}}.",
                fuzzy = true,
                caseSensitive = false,
                explanation = "PFK-1 catalyzes the committed step."
            },
            Scope: "content",
            Category: "question");

    public Task LintQuestionAsync(Question question, SpecLintContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq) return Task.CompletedTask;
        if (!SpecModuleHelpers.TryDeserializePayload<FillBlankPayload>(pq, "Fill-in-the-blank", context, out var p)) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(p.Template))
        {
            context.AddError("Lint.EmptyQuestionPrompt", pq.Id, "Fill-in-the-blank prompt text is missing.");
            return Task.CompletedTask;
        }
        var parsed = Phase1PayloadRules.ParseFillBlankTemplate(p.Template);
        if (!parsed.IsSuccess)
        {
            var code = parsed.Error!.Code switch
            {
                "FillBlank.UnbalancedDelimiters" => "Lint.UnbalancedBlankDelimiters",
                "FillBlank.NoBlanks" => "Lint.NoFillBlanks",
                "FillBlank.EmptyAnswer" => "Lint.EmptyBlankAnswer",
                _ => "Lint.InvalidQuestionPayload"
            };
            context.AddError(code, pq.Id, parsed.Error.Description);
        }
        else if (p.Blanks is null ||
                 p.Blanks.Count != parsed.Value.Count ||
                 p.Blanks.Any(b => b is null || b.Answers is null || b.Answers.Count == 0))
        {
            context.AddError("Lint.InvalidQuestionPayload", pq.Id, "Fill-in-the-blank question has missing or out-of-sync blanks array in payload JSON.");
        }
        return Task.CompletedTask;
    }

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<FillBlankPayload>(question.PayloadJson, out var fb) && fb is not null)
        {
            obj["text"] = fb.Template;
            obj["fuzzy"] = fb.Fuzzy;
            obj["caseSensitive"] = fb.CaseSensitive;
            SpecModuleHelpers.AddIfNotEmpty(obj, "placeholder", fb.Placeholder);
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", fb.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<FillBlankPayload>(question.PayloadJson, out var fb);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (fb is not null)
        {
            attrs.Add($"fuzzy={(fb.Fuzzy ? "true" : "false")}");
            attrs.Add($"caseSensitive={(fb.CaseSensitive ? "true" : "false")}");
            if (!string.IsNullOrWhiteSpace(fb.Placeholder)) attrs.Add($"placeholder=\"{SpecModuleHelpers.EscapeAttr(fb.Placeholder)}\"");
        }
        sb.AppendLine(attrs.Count == 0 ? $"{fence}fill-blank" : $"{fence}fill-blank{{{string.Join(' ', attrs)}}}");
        sb.AppendLine(fb?.Template ?? string.Empty);
        SpecModuleHelpers.AppendExplanationAndLayout(sb, fb?.Explanation, fence == ":::" ? question.LayoutOverrides : null, fence);
        sb.Append(fence);
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "fuzzy", "caseSensitive", "placeholder", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public bool TryParsePatchSetValue(string topKeyLower, string rawValue, out JsonNode? parsedValue)
    {
        if (topKeyLower is "fuzzy" or "casesensitive" && !string.Equals(rawValue.Trim(), "null", StringComparison.OrdinalIgnoreCase))
            return SpecPatchHelpers.TryParseBoolSetValue(rawValue, out parsedValue);
        parsedValue = null;
        return false;
    }

    public Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<FillBlankPayload>(pq.PayloadJson, out var current) || current is null)
            return Task.FromResult<Result>(new Error("Patch.InvalidValue", "Existing fill-blank question has corrupted payload JSON.", ErrorType.Validation));

        var template = current.Template;
        var blanks = current.Blanks ?? [];
        var fuzzy = current.Fuzzy;
        var caseSensitive = current.CaseSensitive;
        var explanation = current.Explanation;
        var placeholder = current.Placeholder;

        if (SpecPatchHelpers.TryGetProp(patch, "text", out var textNode))
        {
            if (textNode is null || textNode.GetValueKind() != JsonValueKind.String)
                return Task.FromResult<Result>(new Error("Patch.InvalidValue", "'text' must be a non-empty string.", ErrorType.Validation, Path: "text"));
            template = textNode.GetValue<string>();
            var slotsRes = Phase1PayloadRules.ParseFillBlankTemplate(template);
            if (!slotsRes.IsSuccess) return Task.FromResult<Result>(slotsRes.Error!);
            blanks = slotsRes.Value;
        }
        if (SpecPatchHelpers.TryReadBool(patch, "fuzzy", out var fv, out var fErr)) fuzzy = fv;
        else if (fErr is not null) return Task.FromResult<Result>(fErr);
        if (SpecPatchHelpers.TryReadBool(patch, "caseSensitive", out var csVal, out var csErr)) caseSensitive = csVal;
        else if (csErr is not null) return Task.FromResult<Result>(csErr);
        if (SpecPatchHelpers.TryReadNullableString(patch, "placeholder", out var phVal, out var phErr)) placeholder = phVal;
        else if (phErr is not null) return Task.FromResult<Result>(phErr);
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return Task.FromResult<Result>(expErr);

        return Task.FromResult(pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new FillBlankPayload(template, blanks, fuzzy, caseSensitive, explanation, placeholder))));
    }
}
