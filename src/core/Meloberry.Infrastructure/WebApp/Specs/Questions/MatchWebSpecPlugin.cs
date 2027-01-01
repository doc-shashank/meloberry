using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class MatchWebSpecPlugin : IWebSpecPlugin
{
    public static MatchWebSpecPlugin Instance { get; } = new();
    public string Kind => "match";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Match;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.DragAndDrop,
        WebCapabilities.Shuffle
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("match", "questions", f => f.HasSpec("match"), WebAppRuntimeAssetLoader.Load("questions", "match.css"), WebAppRuntimeAssetLoader.Load("questions", "match.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<MatchPayload>(question.PayloadJson, out var mt) || mt is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var pairs = (mt.Pairs ?? [])
            .Where(p => p is not null)
            .Select(p => new MatchPairRenderModel(
                p.PairId,
                !string.IsNullOrWhiteSpace(p.Left) ? ctx.RenderInlineSafeMarkdownHtml(p.Left) : null,
                !string.IsNullOrWhiteSpace(p.Right) ? ctx.RenderInlineSafeMarkdownHtml(p.Right) : null,
                ctx.EncodeAssetPath(p.LeftImagePath),
                ctx.EncodeAssetPath(p.RightImagePath)))
            .ToList();
        var pool = pairs.Select((p, idx) => new MatchBankOptionRenderModel(idx, p.RightHtml, p.PairId, p.RightImagePath)).ToList();
        int nextOptId = pool.Count;
        foreach (var dec in (mt.Distractors ?? []).Where(d => d is not null && (!string.IsNullOrWhiteSpace(d.Text) || !string.IsNullOrWhiteSpace(d.ImagePath))))
            pool.Add(new MatchBankOptionRenderModel(
                nextOptId++,
                !string.IsNullOrWhiteSpace(dec.Text) ? ctx.RenderInlineSafeMarkdownHtml(dec.Text) : null,
                null,
                ctx.EncodeAssetPath(dec.ImagePath)));
        var expHtml = !string.IsNullOrWhiteSpace(mt.Explanation) ? ctx.RenderSafeMarkdownHtml(mt.Explanation) : null;
        return new SlideRenderModel(
            question.Id,
            "match",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new MatchRenderModel(
                mt.Title,
                ctx.RenderOptionalTitleHtml(mt.Title),
                pairs,
                pool,
                expHtml,
                !string.IsNullOrWhiteSpace(mt.LeftHeader) ? ctx.RenderInlineSafeMarkdownHtml(mt.LeftHeader) : null,
                !string.IsNullOrWhiteSpace(mt.RightHeader) ? ctx.RenderInlineSafeMarkdownHtml(mt.RightHeader) : null,
                mt.ShuffleBank));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is MatchRenderModel mt)
        {
            if (mt.Pairs.Any(p => !string.IsNullOrWhiteSpace(p.LeftImagePath) || !string.IsNullOrWhiteSpace(p.RightImagePath)) ||
                mt.RightPool.Any(r => !string.IsNullOrWhiteSpace(r.ImagePath)))
            {
                features.AddCapability(WebCapabilities.Images);
            }
            features.InspectHtml(mt.TitleHtml);
            features.InspectHtml(mt.LeftHeaderHtml);
            features.InspectHtml(mt.RightHeaderHtml);
            features.InspectHtml(mt.ExplanationHtml);
            foreach (var p in mt.Pairs)
            {
                features.InspectHtml(p.LeftHtml);
                features.InspectHtml(p.RightHtml);
            }
            foreach (var r in mt.RightPool) features.InspectHtml(r.Html);
        }
    }
}
