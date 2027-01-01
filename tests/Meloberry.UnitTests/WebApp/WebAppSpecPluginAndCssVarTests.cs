using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Contracts;
using Meloberry.Infrastructure.WebApp.Features;
using Meloberry.Infrastructure.WebApp.Pipeline;
using Meloberry.Infrastructure.WebApp.Specs;
using Xunit;

namespace Meloberry.UnitTests.WebApp;

public sealed class WebAppSpecPluginAndCssVarTests
{
    [Fact]
    public void WebLayoutCssVarCatalog_CoversAllLayoutBoundsProperties()
    {
        var catalogProps = WebLayoutCssVarCatalog.All
            .Select(b => b.PropertyName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var allBoundsProps = LayoutBoundsCatalog.AllValidTargets
            .SelectMany(LayoutBoundsCatalog.GetSpecsForTarget)
            .Select(s => s.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var missing = allBoundsProps.Where(p => !catalogProps.Contains(p)).ToList();
        Assert.True(
            missing.Count == 0,
            "WebLayoutCssVarCatalog is missing LayoutBoundsCatalog properties: " + string.Join(", ", missing));
    }

    [Fact]
    public void CustomMockWebSpecPlugin_IntegratesEndToEndWithoutTouchingCore()
    {
        var mockPlugin = new MockCustomBlockPlugin();
        var customRegistry = new WebSpecPluginRegistry([.. WebSpecPluginRegistry.Default.All, mockPlugin]);

        var block = new ArticleBlockRenderModel("b_mock", "mock-widget", "<p>Custom widget text</p>", null, Title: "Mock Title");
        var slide = new SlideRenderModel("s_art", "article", Title: "Custom Article", ArticleBlocks: [block]);

        var features = WebAppFeatureSet.Analyze([slide], null, null, customRegistry);
        Assert.True(features.HasSpec("mock-widget"));
        Assert.True(features.HasCapability(WebCapabilities.CalloutBadges));

        var modules = WebComponentCatalog.ResolveNeeded(features, customRegistry);
        Assert.Contains(modules, m => m.Name == "mock-widget" && m.OutputSubDir == "blocks");
        Assert.Contains(modules, m => m.Name == "callout-badges");

        var sidecar = WebPayloadBuilder.BuildSessionPreviewSidecar("sess_mock", "Mock Session", null, [slide], customRegistry);
        Assert.Single(sidecar.Articles);
        Assert.Contains("MockPreviewFragment", sidecar.Articles[0].Excerpt, StringComparison.Ordinal);
    }

    [Fact]
    public void WebHtmlShellRenderer_TreeShakesUnusedSvgSymbolsAndSharesSlotsWithDraftCanvas()
    {
        var textOnlyFeatures = WebAppFeatureSet.Analyze(
            [new SlideRenderModel("s1", "article", Title: "Intro", ArticleBlocks: [new ArticleBlockRenderModel("b1", "text", "<p>Hi</p>", null)])],
            null,
            null);
        var textOnlyCtx = new WebFeatureContext(WebHostSurface.Player, textOnlyFeatures, true, false, "berry", "standard");
        var textOnlySprite = WebHtmlShellRenderer.RenderSvgSprite(textOnlyCtx);
        Assert.DoesNotContain("mby-ico-zoom", textOnlySprite, StringComparison.Ordinal);
        Assert.Contains("mby-ico-save", textOnlySprite, StringComparison.Ordinal);
        Assert.DoesNotContain("imageZoomModal", WebHtmlShellRenderer.RenderSlot(WebHtmlSlot.Modals, textOnlyCtx), StringComparison.Ordinal);

        var imgFeatures = WebAppFeatureSet.Analyze(
            [new SlideRenderModel("s2", "article", Title: "Diagram", ArticleBlocks: [new ArticleBlockRenderModel("b2", "image", null, "assets/fig.png")])],
            null,
            null);
        var canvasCtx = new WebFeatureContext(WebHostSurface.DraftCanvas, imgFeatures, true, true, "dark", "standard");
        var canvasSprite = WebHtmlShellRenderer.RenderSvgSprite(canvasCtx);
        Assert.Contains("mby-ico-zoom", canvasSprite, StringComparison.Ordinal);
        Assert.DoesNotContain("mby-ico-save", canvasSprite, StringComparison.Ordinal);
        Assert.Contains("imageZoomModal", WebHtmlShellRenderer.RenderSlot(WebHtmlSlot.Modals, canvasCtx), StringComparison.Ordinal);
    }

    private sealed class MockCustomBlockPlugin : IWebSpecPlugin
    {
        public string Kind => "mock-widget";
        public IReadOnlyList<string> RequiredCapabilities { get; } = [WebCapabilities.CalloutBadges];

        public IReadOnlyList<WebComponentModule> GetRuntimeModules() =>
        [
            new("mock-widget", "blocks", f => f.HasSpec("mock-widget"), ".mock{}", "MBY.registerBlock('mock-widget',{});")
        ];

        public void CollectBlockPreviewText(ArticleBlockRenderModel block, List<string> parts, Func<string, string> stripHtml)
        {
            parts.Add("MockPreviewFragment");
        }
    }
}
