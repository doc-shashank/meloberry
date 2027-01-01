using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class McqWebSpecPlugin : IWebSpecPlugin
{
    public static McqWebSpecPlugin Instance { get; } = new();
    public string Kind => "mcq";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Mcq;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.GradedCore, WebCapabilities.ChoiceGrid];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("mcq", "questions", f => f.HasSpec("mcq"), null, WebAppRuntimeAssetLoader.Load("questions", "mcq.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (question is not McqQuestion mcq)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var options = mcq.Options.Select(o => new McqOptionRenderModel(
            o.Index,
            !string.IsNullOrWhiteSpace(o.Text) ? ctx.RenderSafeMarkdownHtml(o.Text) : null,
            ctx.EncodeAssetPath(o.ImagePath),
            o.IsCorrect,
            !string.IsNullOrWhiteSpace(o.Explanation) ? ctx.RenderSafeMarkdownHtml(o.Explanation) : null)).ToList();
        var explanationHtml = !string.IsNullOrWhiteSpace(mcq.Explanation) ? ctx.RenderSafeMarkdownHtml(mcq.Explanation) : null;
        return new SlideRenderModel(
            mcq.Id,
            "mcq",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new McqRenderModel(ctx.RenderSafeMarkdownHtml(mcq.Text), mcq.IsMultiCorrect, options, ctx.EncodeAssetPath(mcq.ImagePath), explanationHtml, mcq.ShuffleOptions));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is McqRenderModel mcq)
        {
            if (mcq.ShuffleOptions)
                features.AddCapability(WebCapabilities.Shuffle);
            if (!string.IsNullOrWhiteSpace(mcq.ImagePath) || mcq.Options.Any(o => !string.IsNullOrWhiteSpace(o.ImagePath)))
                features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(mcq.PromptHtml);
            features.InspectHtml(mcq.ExplanationHtml);
            foreach (var o in mcq.Options)
            {
                features.InspectHtml(o.TextHtml);
                features.InspectHtml(o.ExplanationHtml);
            }
        }
    }
}
