using System.Text;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs.Specs.Case;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs.Specs.Case;

public sealed class CaseSpecModule : IContentSpecModule
{
    public static CaseSpecModule Instance { get; } = new();

    public IContentSpecDescriptor Descriptor => CaseSpecDescriptor.Instance;
    public bool SupportsImage => true;
    public string MarkdownHint => "Wrap in `:::case` ... `:::` with vignette stem and 4-colon nested `::::mcq` or `::::numeric` sub-questions.";
    public string MarkdownStarter => ":::case\nA 55-year-old patient presents with...\n::::mcq\nWhat is the most likely diagnosis?\n- [x] Diagnosis A\n- [ ] Diagnosis B\n::::\n:::";

    public SchemaTopicDefinition BuildSchemaDefinition() =>
        new(
            Topic: "case",
            CompactSignature: """
                // Question: case (shared clinical/case vignette stem + 2+ nested sub-questions; no nested 'case')
                { type:"case", ref?:string, title?:string, stem:string, imagePath?:string, caption?:string, questions:[Mcq|Flashcard|FillBlank|AssertionReason|SpotError|Diff|Mechanism|Relabel|Classify|Match|Numeric], explanation?:string, layoutOverrides?:Record<string,string> }
                // Markdown: :::case{title?="..." caption?="..."}\nStem Markdown + optional ![alt](img.png)\n::::mcq{explanation?="..."}\n...\n::::\n::::numeric{answer=5}\n...\n::::\n:::
                """,
            Command: "Inside quiz.questions[] or :::case{...} in Markdown",
            Summary: "Pinned shared vignette/case stem driving multiple linked interactive sub-questions with rolled-up telemetry.",
            DisallowUnmappedProperties: true,
            Fields:
            [
                SpecModuleHelpers.TypeField("case"),
                SpecModuleHelpers.RefField,
                new("title", "string", false, "Optional case heading."),
                new("stem", "string", true, "Shared Markdown/KaTeX vignette stem."),
                new("imagePath", "string", false, "Optional image attached to the shared stem."),
                new("caption", "string", false, "Optional caption for the stem image."),
                new("questions", "array<question>", true, "2 or more non-case sub-questions (inside Markdown use quad-colon fences ::::mcq ... ::::)."),
                new("explanation", "string", false, "Optional overall case takeaway Markdown/KaTeX."),
                SpecModuleHelpers.McqLayoutOverridesField
            ],
            Example: new
            {
                type = "case",
                title = "Renal Vignette",
                stem = "A patient presents with hypertension and hypokalemia.",
                questions = new object[]
                {
                    new { type = "mcq", text = "Likely hormone elevated?", options = new object[] { new { text = "Aldosterone", isCorrect = true }, new { text = "ADH", isCorrect = false } } },
                    new { type = "numeric", prompt = "Normal serum K+ lower bound:", answer = 3.5, tolerance = 0.2, unit = "mEq/L" }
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
        else if (p.Questions.Count > Phase3PayloadRules.MaxCaseQuestions)
            context.AddWarning("Lint.ExcessiveCaseQuestions", pq.Id, $"Case question has {p.Questions.Count} sub-questions (recommended max {Phase3PayloadRules.MaxCaseQuestions}).");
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

    public void ProjectQuestionSpec(Question question, JsonObject obj, Func<Question, bool, JsonObject> projectNestedQuestion)
    {
        if (Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(question.PayloadJson, out var cs) && cs is not null)
        {
            SpecModuleHelpers.AddIfNotEmpty(obj, "title", cs.Title);
            obj["stem"] = cs.Stem;
            SpecModuleHelpers.AddIfNotEmpty(obj, "imagePath", cs.ImagePath);
            SpecModuleHelpers.AddIfNotEmpty(obj, "caption", cs.Caption);
            var subArr = new JsonArray();
            foreach (var sub in cs.Questions ?? [])
            {
                if (sub is null) continue;
                if (Quiz.TryParseQuestionType(sub.Type, out var subType) && subType != QuestionType.CaseGroup)
                {
                    var domainSub = sub.RehydrateToDomainQuestion(subType, $"{question.Id}_sub{sub.Index}", question.ContainerId);
                    subArr.Add(projectNestedQuestion(domainSub, true));
                }
            }
            obj["questions"] = subArr;
            SpecModuleHelpers.AddIfNotEmpty(obj, "explanation", cs.Explanation);
        }
    }

    public string ProjectQuestionMarkdown(Question question, string fence, Func<Question, string, string> projectNestedQuestion)
    {
        var sb = new StringBuilder();
        var refAttr = fence == ":::" && !string.IsNullOrWhiteSpace(question.RefKey) ? $"ref=\"{question.RefKey}\"" : null;
        Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(question.PayloadJson, out var cs);
        var attrs = new List<string>();
        if (refAttr is not null) attrs.Add(refAttr);
        if (!string.IsNullOrWhiteSpace(cs?.Title)) attrs.Add($"title=\"{SpecModuleHelpers.EscapeAttr(cs.Title)}\"");
        if (!string.IsNullOrWhiteSpace(cs?.ImagePath)) attrs.Add($"image=\"{SpecModuleHelpers.EscapeAttr(cs.ImagePath)}\"");
        if (!string.IsNullOrWhiteSpace(cs?.Caption)) attrs.Add($"caption=\"{SpecModuleHelpers.EscapeAttr(cs.Caption)}\"");
        sb.AppendLine(attrs.Count == 0 ? ":::case" : $":::case{{{string.Join(' ', attrs)}}}");
        if (!string.IsNullOrWhiteSpace(cs?.Stem)) sb.AppendLine(cs.Stem);
        foreach (var sub in cs?.Questions ?? [])
        {
            if (sub is null) continue;
            if (Quiz.TryParseQuestionType(sub.Type, out var subType) && subType != QuestionType.CaseGroup)
            {
                var domainSub = sub.RehydrateToDomainQuestion(subType, $"{question.Id}_sub{sub.Index}", question.ContainerId);
                sb.AppendLine(projectNestedQuestion(domainSub, "::::"));
            }
        }
        SpecModuleHelpers.AppendExplanationAndLayout(sb, cs?.Explanation, question.LayoutOverrides, ":::");
        sb.Append(":::");
        return sb.ToString();
    }

    private static readonly HashSet<string> PatchFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "stem", "imagePath", "caption", "questions", "explanation", "ref", "layoutOverrides"
    };

    public IReadOnlySet<string> AllowedPatchFields => PatchFields;

    public async Task<Result> PatchQuestionAsync(Question question, JsonObject patch, SpecPatchContext context, CancellationToken ct)
    {
        if (question is not PayloadQuestion pq ||
            !Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(pq.PayloadJson, out var current) || current is null)
            return new Error("Patch.InvalidValue", "Existing case question has corrupted payload JSON.", ErrorType.Validation);

        var title = current.Title;
        var stem = current.Stem;
        var imagePath = current.ImagePath;
        var caption = current.Caption;
        var questions = current.Questions ?? [];
        var explanation = current.Explanation;

        if (SpecPatchHelpers.TryReadNullableString(patch, "title", out var tVal, out var tErr)) title = tVal;
        else if (tErr is not null) return tErr;
        if (SpecPatchHelpers.TryReadRequiredString(patch, "stem", out var stemVal, out var stemErr)) stem = stemVal;
        else if (stemErr is not null) return stemErr;
        if (SpecPatchHelpers.TryReadNullableString(patch, "caption", out var capVal, out var capErr)) caption = capVal;
        else if (capErr is not null) return capErr;
        if (SpecPatchHelpers.TryReadNullableString(patch, "explanation", out var expVal, out var expErr)) explanation = expVal;
        else if (expErr is not null) return expErr;
        if (SpecPatchHelpers.TryGetProp(patch, "imagePath", out var imgN))
        {
            var imgRes = await context.CopyPatchedImageAsync(imgN, "imagePath", allowNull: true, "'imagePath' must be a string or null.", ct, treatWhitespaceAsNull: false);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            imagePath = imgRes.Value;
        }
        if (SpecPatchHelpers.TryGetProp(patch, "questions", out var qN))
        {
            if (qN is not JsonArray qArr || qArr.Count < 2)
                return new Error("Patch.InvalidValue", "'questions' must be an array containing at least 2 valid sub-questions.", ErrorType.Validation, Path: "questions");

            var matRes = await context.MaterializeCaseSubQuestionsAsync(pq.Id, pq.ContainerId, stem, qArr, ct);
            if (!matRes.IsSuccess) return matRes.Error!;
            questions = matRes.Value;
        }

        return pq.SetPayloadJson(Phase1PayloadCodec.Serialize(new CaseGroupPayload(title, stem, imagePath, caption, questions, explanation)));
    }
}
