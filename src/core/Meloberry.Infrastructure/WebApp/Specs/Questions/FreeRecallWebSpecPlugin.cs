using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class FreeRecallWebSpecPlugin : IWebSpecPlugin
{
    public static FreeRecallWebSpecPlugin Instance { get; } = new();
    public string Kind => "free-recall";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.FreeRecall;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.RatingRow];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new(
            "free-recall",
            "questions",
            f => f.HasSpec("free-recall"),
            WebAppRuntimeAssetLoader.Load("questions", "free-recall.css"),
            WebAppRuntimeAssetLoader.Load("questions", "free-recall.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout,
        IReadOnlyDictionary<string, string> fullLayout,
        WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<FreeRecallPayload>(question.PayloadJson, out var fr) || fr is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var keyPointsHtml = fr.KeyPoints is { Count: > 0 }
            ? fr.KeyPoints.Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => ctx.RenderSafeMarkdownHtml(k)).ToList()
            : null;
        var explanationHtml = !string.IsNullOrWhiteSpace(fr.Explanation)
            ? ctx.RenderSafeMarkdownHtml(fr.Explanation)
            : null;

        return new SlideRenderModel(
            question.Id,
            "free-recall",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new FreeRecallRenderModel(
                ctx.RenderSafeMarkdownHtml(fr.Prompt),
                ctx.RenderSafeMarkdownHtml(fr.ModelAnswer),
                keyPointsHtml is { Count: > 0 } ? keyPointsHtml : null,
                fr.Placeholder,
                ctx.EncodeAssetPath(fr.ImagePath),
                PayloadRules.NormalizeFreeRecallImagePosition(fr.ImagePosition),
                explanationHtml));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is FreeRecallRenderModel fr)
        {
            if (!string.IsNullOrWhiteSpace(fr.ImagePath))
                features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(fr.PromptHtml);
            features.InspectHtml(fr.ModelAnswerHtml);
            features.InspectHtml(fr.ExplanationHtml);
            if (fr.KeyPointsHtml is { Count: > 0 })
            {
                foreach (var kp in fr.KeyPointsHtml)
                    features.InspectHtml(kp);
            }
        }
    }
}
