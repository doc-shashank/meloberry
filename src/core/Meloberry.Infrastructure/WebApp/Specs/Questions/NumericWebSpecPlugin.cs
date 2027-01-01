using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class NumericWebSpecPlugin : IWebSpecPlugin
{
    public static NumericWebSpecPlugin Instance { get; } = new();
    public string Kind => "numeric";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Numeric;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.GradedCore];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("numeric", "questions", f => f.HasSpec("numeric"), WebAppRuntimeAssetLoader.Load("questions", "numeric.css"), WebAppRuntimeAssetLoader.Load("questions", "numeric.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<NumericPayload>(question.PayloadJson, out var nm) || nm is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var expHtml = !string.IsNullOrWhiteSpace(nm.Explanation) ? ctx.RenderSafeMarkdownHtml(nm.Explanation) : null;
        return new SlideRenderModel(
            question.Id,
            "numeric",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new NumericRenderModel(
                ctx.RenderSafeMarkdownHtml(nm.Prompt),
                nm.Answer,
                nm.Tolerance,
                PayloadRules.NormalizeToleranceMode(nm.ToleranceMode),
                nm.Unit,
                nm.Placeholder,
                ctx.EncodeAssetPath(nm.ImagePath),
                expHtml,
                nm.UnitAliases?.ToList(),
                PayloadRules.NormalizeNumericImagePosition(nm.ImagePosition)));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is NumericRenderModel nm)
        {
            if (!string.IsNullOrWhiteSpace(nm.ImagePath)) features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(nm.PromptHtml);
            features.InspectHtml(nm.ExplanationHtml);
        }
    }
}
