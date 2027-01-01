using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class AssertionReasonWebSpecPlugin : IWebSpecPlugin
{
    public static AssertionReasonWebSpecPlugin Instance { get; } = new();
    public string Kind => "assertion-reason";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.AssertionReason;
    public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.GradedCore, WebCapabilities.ChoiceGrid];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("assertion-reason", "questions", f => f.HasSpec("assertion-reason"), WebAppRuntimeAssetLoader.Load("questions", "assertion-reason.css"), WebAppRuntimeAssetLoader.Load("questions", "assertion-reason.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<AssertionReasonPayload>(question.PayloadJson, out var ar) || ar is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var expHtml = !string.IsNullOrWhiteSpace(ar.Explanation) ? ctx.RenderSafeMarkdownHtml(ar.Explanation) : null;
        var customOpts = ar.CustomOptions is { Count: > 0 }
            ? ar.CustomOptions.Select(o => new AssertionReasonCustomOptionRenderModel(o.Code, ctx.RenderInlineSafeMarkdownHtml(o.Label))).ToList()
            : null;
        return new SlideRenderModel(
            question.Id,
            "assertion-reason",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new AssertionReasonRenderModel(
                ctx.RenderSafeMarkdownHtml(ar.Assertion),
                ctx.RenderSafeMarkdownHtml(ar.Reason),
                ar.Answer,
                ar.Scheme,
                expHtml,
                ctx.EncodeAssetPath(ar.ImagePath),
                customOpts));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is AssertionReasonRenderModel ar)
        {
            if (!string.IsNullOrWhiteSpace(ar.ImagePath)) features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(ar.AssertionHtml);
            features.InspectHtml(ar.ReasonHtml);
            features.InspectHtml(ar.ExplanationHtml);
            if (ar.CustomOptions is not null)
                foreach (var o in ar.CustomOptions) features.InspectHtml(o.LabelHtml);
        }
    }
}
