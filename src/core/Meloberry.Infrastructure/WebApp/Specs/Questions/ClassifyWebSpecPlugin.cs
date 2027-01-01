using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs.Questions;

internal sealed class ClassifyWebSpecPlugin : IWebSpecPlugin
{
    public static ClassifyWebSpecPlugin Instance { get; } = new();
    public string Kind => "classify";
    public QuestionType? QuestionType => Domain.ContentSpecs.Ir.QuestionType.Classify;
    public IReadOnlyList<string> RequiredCapabilities { get; } =
    [
        WebCapabilities.GradedCore,
        WebCapabilities.DragAndDrop,
        WebCapabilities.Shuffle
    ];

    private static readonly IReadOnlyList<WebComponentModule> Modules =
    [
        new("classify", "questions", f => f.HasSpec("classify"), WebAppRuntimeAssetLoader.Load("questions", "classify.css"), WebAppRuntimeAssetLoader.Load("questions", "classify.js"))
    ];

    public IReadOnlyList<WebComponentModule> GetRuntimeModules() => Modules;

    public SlideRenderModel BuildQuestionSlide(
        Question question, IReadOnlyDictionary<string, LayoutProfile> layouts, IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout, IReadOnlyDictionary<string, string> fullLayout, WebSpecRenderContext ctx)
    {
        if (!PayloadCodec.TryDeserialize<ClassifyPayload>(question.PayloadJson, out var cl) || cl is null)
            return new SlideRenderModel(question.Id, Kind, LayoutOverrides: mergedLayout);

        var buckets = (cl.Buckets ?? [])
            .Where(b => b is not null)
            .Select(b => new ClassifyBucketRenderModel(b.BucketId, ctx.RenderInlineSafeMarkdownHtml(b.Name)))
            .ToList();
        var items = (cl.Items ?? [])
            .Where(it => it is not null)
            .Select(it => new ClassifyItemRenderModel(
                it.ItemId,
                it.BucketId,
                !string.IsNullOrWhiteSpace(it.Text) ? ctx.RenderInlineSafeMarkdownHtml(it.Text) : null,
                ctx.EncodeAssetPath(it.ImagePath),
                it.IsDistractor))
            .ToList();
        var expHtml = !string.IsNullOrWhiteSpace(cl.Explanation) ? ctx.RenderSafeMarkdownHtml(cl.Explanation) : null;
        return new SlideRenderModel(
            question.Id,
            "classify",
            LayoutOverrides: mergedLayout,
            RefKey: question.RefKey,
            SpecData: new ClassifyRenderModel(
                cl.Title,
                ctx.RenderOptionalTitleHtml(cl.Title),
                buckets,
                items,
                expHtml,
                cl.ShuffleBank));
    }

    public void ContributeQuestionFeatures(SlideRenderModel s, WebAppFeatureAccumulator features)
    {
        if (s.SpecData is ClassifyRenderModel cl)
        {
            if (cl.Items.Any(it => !string.IsNullOrWhiteSpace(it.ImagePath))) features.AddCapability(WebCapabilities.Images);
            features.InspectHtml(cl.TitleHtml);
            features.InspectHtml(cl.ExplanationHtml);
            foreach (var b in cl.Buckets) features.InspectHtml(b.NameHtml);
            foreach (var it in cl.Items) features.InspectHtml(it.Html);
        }
    }
}
