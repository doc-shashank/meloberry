using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs.Specs.Mcq;

public sealed class McqSpecDescriptor : IContentSpecDescriptor
{
    public static McqSpecDescriptor Instance { get; } = new();

    public string Topic => "mcq";
    public string Category => "question";
    public string DisplayName => "Multiple Choice";
    public QuestionType? QuestionType => Ir.QuestionType.Mcq;

    public void CollectQuestionAssets(Question question, List<string> assets)
    {
        if (question is not McqQuestion mcq) return;
        if (!string.IsNullOrWhiteSpace(mcq.ImagePath)) assets.Add(mcq.ImagePath);
        assets.AddRange(mcq.Options.Where(o => !string.IsNullOrWhiteSpace(o.ImagePath)).Select(o => o.ImagePath!));
    }

    public (string? Prompt, string? Explanation)? ExtractQuestionPromptAndExplanation(Question question) =>
        question is McqQuestion mcq ? (mcq.Text, mcq.Explanation) : null;

    public IEnumerable<string> EnumerateQuestionMarkdownStrings(Question question)
    {
        if (question is not McqQuestion mcq) yield break;
        if (!string.IsNullOrWhiteSpace(mcq.Text)) yield return mcq.Text;
        foreach (var opt in mcq.Options)
        {
            if (!string.IsNullOrWhiteSpace(opt.Text)) yield return opt.Text;
            if (!string.IsNullOrWhiteSpace(opt.Explanation)) yield return opt.Explanation;
        }
        if (!string.IsNullOrWhiteSpace(mcq.Explanation)) yield return mcq.Explanation;
    }

    public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
    {
        if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "text") &&
            !SpecDescriptorHelpers.HasNonEmptyString(dataObject, "imagePath"))
        {
            return (false, "MCQ spec requires non-empty 'text' or 'imagePath'.");
        }
        if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "options"))
            return (false, "MCQ spec requires a non-empty 'options' array.");
        return (true, null);
    }

    public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
    {
        bool multi = SpecDescriptorHelpers.HasToken(subtypeTokens, "multi");
        return new JsonObject
        {
            ["text"] = "Placeholder multiple-choice prompt?",
            ["isMultiCorrect"] = multi,
            ["options"] = new JsonArray(
                new JsonObject { ["text"] = "Correct option", ["isCorrect"] = true },
                new JsonObject { ["text"] = multi ? "Second correct option" : "Distractor A", ["isCorrect"] = multi },
                new JsonObject { ["text"] = "Distractor B", ["isCorrect"] = false })
        };
    }

    public JsonObject? ProjectQuestionToDataObject(Question question)
    {
        if (question is not McqQuestion mcq) return null;
        var obj = new JsonObject
        {
            ["text"] = mcq.Text ?? string.Empty
        };
        if (!string.IsNullOrWhiteSpace(mcq.ImagePath)) obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(mcq.ImagePath);
        if (!string.IsNullOrWhiteSpace(mcq.Explanation)) obj["explanation"] = mcq.Explanation;
        if (mcq.IsMultiCorrect) obj["isMultiCorrect"] = true;
        if (mcq.ShuffleOptions) obj["shuffleOptions"] = true;
        if (mcq.MaxOptions != McqQuestion.DefaultMaxOptions) obj["maxOptions"] = mcq.MaxOptions;
        var opts = new JsonArray();
        foreach (var o in mcq.Options.OrderBy(x => x.Index))
        {
            var optObj = new JsonObject { ["index"] = o.Index };
            if (!string.IsNullOrWhiteSpace(o.Text)) optObj["text"] = o.Text;
            if (!string.IsNullOrWhiteSpace(o.ImagePath)) optObj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(o.ImagePath);
            if (!string.IsNullOrWhiteSpace(o.Explanation)) optObj["explanation"] = o.Explanation;
            optObj["isCorrect"] = o.IsCorrect;
            opts.Add(optObj);
        }
        obj["options"] = opts;
        return obj;
    }

    public string? InferQuestionSubtype(Question question) =>
        question is McqQuestion mcq ? (mcq.IsMultiCorrect ? "multi" : "single") : null;
}
