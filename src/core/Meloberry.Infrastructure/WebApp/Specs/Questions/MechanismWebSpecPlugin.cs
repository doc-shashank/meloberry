using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class MechanismWebSpecPlugin : IWebSpecPlugin
{
    public static MechanismWebSpecPlugin Instance { get; } = new();
    public string Kind => "mechanism";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Mechanism;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.DragAndDrop,
        WebCapabilities.Shuffle
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("mechanism", "questions", f => f.HasSpec("mechanism"), WebAppRuntimeAssetLoader.Load("questions", "mechanism.css"), WebAppRuntimeAssetLoader.Load("questions", "mechanism.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<MechanismPayload>(question.PayloadJson, out var mp) || mp is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var steps = (mp.Steps ?? [])
            .Where(s => s is not null)
            .Select(s => new MechanismStepRenderModel(s.StepId, s.OrderGroup, ctx.RenderInlineSafeMarkdownHtml(s.Text ?? string.Empty), s.IsDistractor))
            .ToList();
        var expHtml = !string.IsNullOrWhiteSpace(mp.Explanation) ? ctx.RenderSafeMarkdownHtml(mp.Explanation) : null;
        return new SlideRenderModel(
            question.Id,
            "mechanism",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new MechanismRenderModel(
                mp.Title,
                ctx.RenderOptionalTitleHtml(mp.Title),
                steps,
                expHtml,
                ctx.EncodeAssetPath(mp.ImagePath),
                mp.ShowTargetCount,
                mp.ShuffleBank));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is MechanismRenderModel mech)
        {
            if (!string.IsNullOrWhiteSpace(mech.ImagePath)) features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(mech.TitleHtml);
            features.InspectHtml(mech.ExplanationHtml);
            foreach (var st in mech.Steps) features.InspectHtml(st.Html);
        }
    }
}
