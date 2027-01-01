using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;

namespace Meloberry.Infrastructure.WebApp.Specs;

internal sealed class WebSpecRenderContext(
    Func<string, string> renderSafeMarkdownHtml,
    Func<string, string> renderInlineSafeMarkdownHtml,
    Func<string?, string?> renderOptionalTitleHtml,
    Func<string?, string?> encodeAssetPath,
    Func<Question, IReadOnlyDictionary<string, LayoutProfile>, IReadOnlyDictionary<string, string>?, SlideRenderModel> buildQuestionSlide,
    Func<string, IReadOnlyDictionary<string, string>?, IReadOnlyDictionary<string, string>?, Dictionary<string, string>> mergeSparseOverrides,
    Func<string, IReadOnlyDictionary<string, string>, Dictionary<string, string>> filterOverridesForTarget)
{
    public string RenderSafeMarkdownHtml(string markdown) => renderSafeMarkdownHtml(markdown);
    public string RenderInlineSafeMarkdownHtml(string markdown) => renderInlineSafeMarkdownHtml(markdown);
    public string? RenderOptionalTitleHtml(string? title) => renderOptionalTitleHtml(title);
    public string? EncodeAssetPath(string? path) => encodeAssetPath(path);

    public SlideRenderModel BuildQuestionSlide(
        Question question,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides) =>
        buildQuestionSlide(question, layouts, componentOverrides);

    public Dictionary<string, string> MergeSparseOverrides(
        string targetType,
        IReadOnlyDictionary<string, string>? componentOverrides,
        IReadOnlyDictionary<string, string>? questionOverrides) =>
        mergeSparseOverrides(targetType, componentOverrides, questionOverrides);

    public Dictionary<string, string> FilterOverridesForTarget(
        string targetType,
        IReadOnlyDictionary<string, string> overrides) =>
        filterOverridesForTarget(targetType, overrides);
}

internal sealed class WebAppFeatureAccumulator(
    HashSet<string> specs,
    HashSet<string> capabilities,
    Action<string?> inspectHtml,
    Action<SlideRenderModel> visitSlide)
{
    public void AddSpec(string specKind) => specs.Add(specKind);
    public void AddCapability(string capability) => capabilities.Add(capability);
    public void InspectHtml(string? html) => inspectHtml(html);
    public void VisitSlide(SlideRenderModel slide) => visitSlide(slide);
}

internal interface IWebSpecPlugin
{
    string Kind { get; }
    ArticleBlockKind? BlockKind => null;
    QuestionType? QuestionType => null;

    IReadOnlyList<WebComponentModule> GetRuntimeModules() => [];

    IReadOnlyList<string> RequiredCapabilities => [];

    ArticleBlockRenderModel BuildArticleBlock(ArticleBlock block, WebSpecRenderContext context) =>
        throw new NotSupportedException($"Spec plugin '{Kind}' does not support article blocks.");

    SlideRenderModel BuildQuestionSlide(
        Question question,
        IReadOnlyDictionary<string, LayoutProfile> layouts,
        IReadOnlyDictionary<string, string>? componentOverrides,
        Dictionary<string, string>? mergedLayout,
        IReadOnlyDictionary<string, string> fullLayout,
        WebSpecRenderContext context) =>
        throw new NotSupportedException($"Spec plugin '{Kind}' does not support questions.");

    void ContributeBlockFeatures(ArticleBlockRenderModel block, WebAppFeatureAccumulator features) { }
    void ContributeQuestionFeatures(SlideRenderModel slide, WebAppFeatureAccumulator features) { }

    void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml) { }
}
