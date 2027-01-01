using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class SpotErrorWebSpecPlugin : IWebSpecPlugin
{
    public static SpotErrorWebSpecPlugin Instance { get; } = new();
    public string Kind => "spot-error";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.SpotError;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.RecallMatching,
        WebCapabilities.NoErrorToggle
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("spot-error", "questions", f => f.HasSpec("spot-error"), WebAppRuntimeAssetLoader.Load("questions", "spot-error.css"), WebAppRuntimeAssetLoader.Load("questions", "spot-error.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<SpotErrorPayload>(question.PayloadJson, out var se) || se is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var segs = (se.Segments ?? []).Select(s =>
        {
            var corrections = s.Corrections?.ToList();
            var primaryFixHtml = corrections is { Count: > 0 } ? ctx.RenderInlineSafeMarkdownHtml(corrections[0]) : null;
            return new SpotErrorSegmentRenderModel(
                s.SpanIndex,
                ctx.RenderInlineSafeMarkdownHtml(s.Text),
                s.IsCandidate,
                s.IsError,
                corrections,
                primaryFixHtml);
        }).ToList();
        var expHtml = !string.IsNullOrWhiteSpace(se.Explanation) ? ctx.RenderSafeMarkdownHtml(se.Explanation) : null;
        return new SlideRenderModel(
            question.Id,
            "spot-error",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new SpotErrorRenderModel(segs, se.RequireFix, se.AllowNoError, se.NoError, expHtml, ctx.EncodeAssetPath(se.ImagePath)));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is SpotErrorRenderModel se)
        {
            if (!string.IsNullOrWhiteSpace(se.ImagePath)) features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(se.ExplanationHtml);
            foreach (var seg in se.Segments)
            {
                features.InspectHtml(seg.Html);
                features.InspectHtml(seg.PrimaryCorrectionHtml);
            }
        }
    }
}
