using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class RelabelWebSpecPlugin : IWebSpecPlugin
{
    public static RelabelWebSpecPlugin Instance { get; } = new();
    public string Kind => "relabel";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.RelabelImage;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.Images,
        WebCapabilities.RatingRow,
        WebCapabilities.RecallMatching,
        WebCapabilities.BlankInput,
        WebCapabilities.DragAndDrop,
        WebCapabilities.Shuffle,
        WebCapabilities.CalloutBadges
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("relabel", "questions", f => f.HasSpec("relabel"), WebAppRuntimeAssetLoader.Load("questions", "relabel.css"), WebAppRuntimeAssetLoader.Load("questions", "relabel.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<RelabelImagePayload>(question.PayloadJson, out var rel) || rel is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var boxes = (rel.Boxes ?? [])
            .Where(b => b is not null && b.Rect is { Count: 4 })
            .Select(b => new RelabelBoxRenderModel(
                b.Index,
                b.Label,
                (b.Aliases ?? []).ToList(),
                b.Rect[0],
                b.Rect[1],
                b.Rect[2],
                b.Rect[3],
                b.Rects is { Count: > 1 }
                    ? b.Rects.Where(r => r is { Count: 4 }).Select(r => r.ToList()).ToList()
                    : null))
            .ToList();
        var promptHtml = !string.IsNullOrWhiteSpace(rel.Prompt) ? ctx.RenderSafeMarkdownHtml(rel.Prompt) : null;
        var expHtml = !string.IsNullOrWhiteSpace(rel.Explanation) ? ctx.RenderSafeMarkdownHtml(rel.Explanation) : null;
        var avoidRects = rel.AvoidRects is { Count: > 0 }
            ? rel.AvoidRects.Where(r => r is { Count: 4 }).Select(r => r.ToList()).ToList()
            : null;
        return new SlideRenderModel(
            question.Id,
            "relabel",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new RelabelRenderModel(
                ctx.EncodeAssetPath(rel.ImagePath) ?? string.Empty,
                promptHtml,
                PayloadRules.NormalizeRelabelMode(rel.Mode),
                PayloadRules.NormalizeRelabelStyle(rel.Style),
                rel.Fuzzy,
                rel.CaseSensitive,
                boxes,
                (rel.Distractors ?? []).ToList(),
                expHtml,
                avoidRects is { Count: > 0 } ? avoidRects : null,
                rel.UniformMaskWidth,
                rel.ShuffleBank));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is RelabelRenderModel rel)
        {
            features.InspectHtml(rel.PromptHtml);
            features.InspectHtml(rel.ExplanationHtml);
        }
    }
}
