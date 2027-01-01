using System.Collections;
using System.Reflection;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Infrastructure.WebApp;
using Xunit;

namespace Meloberry.UnitTests.WebApp;

[Trait("Category", "WebAppModularization")]
public sealed class WebAppModularizationContractTests
{
    private static readonly Assembly InfraAssembly = typeof(SlidingWebAppGenerator).Assembly;

    private static Type? FindInfraType(string fullName) =>
        InfraAssembly.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, fullName, StringComparison.Ordinal));

    private static Type? FindInfraTypeByName(string typeName, string? namespacePrefix = null) =>
        InfraAssembly.GetTypes().FirstOrDefault(t =>
            string.Equals(t.Name, typeName, StringComparison.Ordinal) &&
            (namespacePrefix is null || (t.Namespace?.StartsWith(namespacePrefix, StringComparison.Ordinal) ?? false)));

    private static string? ReadEmbeddedResource(string exactResourceName)
    {
        using var stream = InfraAssembly.GetManifestResourceStream(exactResourceName);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // -------------------------------------------------------------------------
    // PHASE 1 — Decompose SlidingWebAppGenerator & Extract Contracts/Pipeline
    // -------------------------------------------------------------------------

    [Fact]
    [Trait("Phase", "1")]
    public void Phase1_SlidingWebAppGenerator_HasNoNestedPayloadDtos()
    {
        var nestedDtos = typeof(SlidingWebAppGenerator)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .Where(t =>
                t.Name.EndsWith("RenderModel", StringComparison.Ordinal) ||
                t.Name.EndsWith("Payload", StringComparison.Ordinal) ||
                t.Name.EndsWith("InfoModel", StringComparison.Ordinal) ||
                t.Name.EndsWith("SidecarModel", StringComparison.Ordinal))
            .Select(t => t.Name)
            .ToList();

        Assert.True(
            nestedDtos.Count == 0,
            "SlidingWebAppGenerator still nests payload/render DTOs: " + string.Join(", ", nestedDtos));

        string[] requiredContracts =
        [
            "Meloberry.Infrastructure.WebApp.Contracts.WebBundlePayload",
            "Meloberry.Infrastructure.WebApp.Contracts.SlideRenderModel",
            "Meloberry.Infrastructure.WebApp.Contracts.ArticleBlockRenderModel",
            "Meloberry.Infrastructure.WebApp.Contracts.LinkCardRenderModel",
            "Meloberry.Infrastructure.WebApp.Contracts.SessionPreviewSidecarModel"
        ];

        var missing = requiredContracts.Where(name => FindInfraType(name) is null).ToList();
        Assert.True(missing.Count == 0, "Missing extracted DTO contracts:\n" + string.Join('\n', missing));
    }

    [Fact]
    [Trait("Phase", "1")]
    public void Phase1_WebAppPipeline_ServicesAreDecomposedIntoDedicatedTypes()
    {
        string[] requiredPipelineTypes =
        [
            "Meloberry.Infrastructure.WebApp.Pipeline.WebMarkdownRenderer",
            "Meloberry.Infrastructure.WebApp.Pipeline.WebLayoutResolver",
            "Meloberry.Infrastructure.WebApp.Pipeline.WebPayloadBuilder",
            "Meloberry.Infrastructure.WebApp.Pipeline.WebBundleWriter",
            "Meloberry.Infrastructure.WebApp.Pipeline.EmbeddedAssetCopier"
        ];

        var missing = requiredPipelineTypes.Where(name => FindInfraType(name) is null).ToList();
        Assert.True(missing.Count == 0, "Missing extracted WebApp pipeline collaborators:\n" + string.Join('\n', missing));

        var generatorMethods = typeof(SlidingWebAppGenerator)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(m => m.Name)
            .ToHashSet(StringComparer.Ordinal);

        string[] forbiddenInlineMethods =
        [
            "ValidateMarkdownComplexity",
            "BuildSingleFileHtml",
            "CopyEmbeddedKatexAssetsAsync",
            "CopyEmbeddedMiniSearchAssetAsync",
            "WriteWebAppBundleAsync"
        ];

        var stillInline = forbiddenInlineMethods.Where(generatorMethods.Contains).ToList();
        Assert.True(stillInline.Count == 0, "SlidingWebAppGenerator still contains extracted responsibilities: " + string.Join(", ", stillInline));
    }

    [Fact]
    [Trait("Phase", "1")]
    public void Phase1_WebPayloadBuilder_ExposesPureInMemoryBuildContract()
    {
        var builderType = FindInfraType("Meloberry.Infrastructure.WebApp.Pipeline.WebPayloadBuilder");
        Assert.NotNull(builderType);

        var buildMethods = builderType!
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.StartsWith("Build", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(buildMethods);

        var pureBuildMethod = buildMethods.FirstOrDefault(m =>
            !m.GetParameters().Any(p => string.Equals(p.Name, "outputDirectory", StringComparison.OrdinalIgnoreCase)));

        Assert.True(
            pureBuildMethod is not null,
            "WebPayloadBuilder must expose a pure in-memory Build* method that does not accept an outputDirectory parameter.");
    }

    // -------------------------------------------------------------------------
    // PHASE 2 — Self-Contained Spec Plugins, Capabilities & CSS Var Catalog
    // -------------------------------------------------------------------------

    [Fact]
    [Trait("Phase", "2")]
    public void Phase2_WebSpecPlugins_UnifyRendererModulesCapabilitiesAndPreviewText()
    {
        var pluginInterface = FindInfraType("Meloberry.Infrastructure.WebApp.Specs.IWebSpecPlugin");
        var registryType = FindInfraType("Meloberry.Infrastructure.WebApp.Specs.WebSpecPluginRegistry");

        Assert.NotNull(pluginInterface);
        Assert.NotNull(registryType);

        Assert.NotNull(pluginInterface!.GetMethod("GetRuntimeModules"));
        Assert.NotNull(pluginInterface.GetProperty("RequiredCapabilities"));
        Assert.NotNull(pluginInterface.GetMethod("CollectBlockPreviewText"));

        var defaultProp = registryType!.GetProperty("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(defaultProp);
        var defaultRegistry = defaultProp!.GetValue(null);
        Assert.NotNull(defaultRegistry);

        var allProp = registryType.GetProperty("All", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(allProp);
        var allPlugins = ((IEnumerable)allProp!.GetValue(defaultRegistry)!).Cast<object>().ToList();

        var expectedMinCount = Enum.GetValues<ArticleBlockKind>().Length + Enum.GetValues<QuestionType>().Length;
        Assert.True(
            allPlugins.Count >= expectedMinCount,
            $"WebSpecPluginRegistry.Default registered only {allPlugins.Count} plugins; expected at least {expectedMinCount}.");

        string[] retiredRegistries = ["BlockSpecs", "QuestionSpecsSet1", "QuestionSpecsSet2", "QuestionSpecsSet3"];
        var stillPresent = retiredRegistries
            .Where(name => FindInfraTypeByName(name, "Meloberry.Infrastructure.WebApp") is not null)
            .ToList();

        Assert.True(stillPresent.Count == 0, "Obsolete parallel component registries must be retired: " + string.Join(", ", stillPresent));
    }

    [Fact]
    [Trait("Phase", "2")]
    public void Phase2_WebAppFeatureSet_UsesGenericCapabilitiesNotHardcodedSpecPredicates()
    {
        var capabilitiesType = FindInfraTypeByName("WebCapabilities", "Meloberry.Infrastructure.WebApp");
        Assert.NotNull(capabilitiesType);

        var featureSetType = FindInfraTypeByName("WebAppFeatureSet", "Meloberry.Infrastructure.WebApp");
        Assert.NotNull(featureSetType);

        var hasCapMethod = featureSetType!.GetMethod("HasCapability", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(hasCapMethod);

        string[] forbiddenHardcodedProps =
        [
            "HasAnyGradedQuestion",
            "HasChoiceGrid",
            "HasRatingRow",
            "HasRecallMatching",
            "HasBlankInput",
            "HasNoErrorToggle",
            "HasDragAndDrop"
        ];

        var remaining = forbiddenHardcodedProps
            .Where(p => featureSetType.GetProperty(p, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is not null)
            .ToList();

        Assert.True(remaining.Count == 0, "WebAppFeatureSet still hardcodes spec-list capability properties: " + string.Join(", ", remaining));
    }

    [Fact]
    [Trait("Phase", "2")]
    public void Phase2_RuntimeAssets_IncludeMbyRegistryAndSelfContainedSpecModules()
    {
        var registryJs = ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.core.mby-registry.js");
        Assert.False(string.IsNullOrWhiteSpace(registryJs), "Missing embedded RuntimeAssets/core/mby-registry.js.");
        Assert.Contains("registerQuestion", registryJs!, StringComparison.Ordinal);
        Assert.Contains("registerBlock", registryJs!, StringComparison.Ordinal);

        string[] blockScripts = ["callout.js", "table.js", "diagram-explore.js", "reveal.js"];
        foreach (var file in blockScripts)
        {
            var js = ReadEmbeddedResource($"Meloberry.Infrastructure.WebApp.RuntimeAssets.blocks.{file}");
            Assert.False(string.IsNullOrWhiteSpace(js), $"Missing embedded block script '{file}'.");
            Assert.Contains("MBY.registerBlock(", js!, StringComparison.Ordinal);
        }

        string[] questionScripts =
        [
            "mcq.js", "flashcard.js", "fill-blank.js", "assertion-reason.js", "spot-error.js",
            "diff.js", "mechanism.js", "relabel.js", "classify.js", "match.js", "numeric.js"
        ];
        foreach (var file in questionScripts)
        {
            var js = ReadEmbeddedResource($"Meloberry.Infrastructure.WebApp.RuntimeAssets.questions.{file}");
            Assert.False(string.IsNullOrWhiteSpace(js), $"Missing embedded question script '{file}'.");
            Assert.Contains("MBY.registerQuestion(", js!, StringComparison.Ordinal);
            Assert.Contains("summarizeAnswer", js!, StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Phase", "2")]
    public void Phase2_PlayerJs_And_LinksJs_HaveNoHardcodedPerSpecSwitchboards()
    {
        var playerJs = ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.core.player.js");
        Assert.False(string.IsNullOrWhiteSpace(playerJs));

        Assert.DoesNotContain("q.kind === 'fill-blank'", playerJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("q.kind === 'assertion-reason'", playerJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("q.kind === 'spot-error'", playerJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("b.kind === 'table' ? 'TABLE'", playerJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("const mcqStateMap", playerJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("const flashcardStateMap", playerJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("const revealStateMap", playerJs!, StringComparison.Ordinal);

        var linksJs =
            ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.features.links.js") ??
            ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.auxiliary.links.js");
        Assert.False(string.IsNullOrWhiteSpace(linksJs), "Missing embedded links.js runtime asset.");
        Assert.DoesNotContain("if (b.diagramExplore)", linksJs!, StringComparison.Ordinal);
        Assert.DoesNotContain("if (b.reveal)", linksJs!, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Phase", "2")]
    public void Phase2_WebLayoutCssVarCatalog_ExistsAndReplacesStaticSpecMapInSharedVarsJs()
    {
        var cssVarCatalog = FindInfraTypeByName("WebLayoutCssVarCatalog", "Meloberry.Infrastructure.WebApp");
        Assert.NotNull(cssVarCatalog);

        var sharedVarsJs = ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.core.shared-vars.js");
        Assert.False(string.IsNullOrWhiteSpace(sharedVarsJs));

        string[] perSpecKeysThatMustNotBeHardcodedInSharedVars =
        [
            "hotspotPinSizePx",
            "revealStepGapPx",
            "blankInputMinWidthPx",
            "bucketColumns",
            "matchGapPx",
            "numericInputWidthPx",
            "caseStemMaxHeightPx"
        ];

        var stillHardcoded = perSpecKeysThatMustNotBeHardcodedInSharedVars
            .Where(k => sharedVarsJs!.Contains(k, StringComparison.Ordinal))
            .ToList();

        Assert.True(
            stillHardcoded.Count == 0,
            "shared-vars.js still hardcodes per-spec layout keys instead of consuming WebLayoutCssVarCatalog: " + string.Join(", ", stillHardcoded));
    }

    // -------------------------------------------------------------------------
    // PHASE 3 — First-Class Feature Plugins, Shell Slots & Slim Player Host
    // -------------------------------------------------------------------------

    [Fact]
    [Trait("Phase", "3")]
    public void Phase3_WebAppFeaturePlugins_ExistWithHtmlSlotsSvgSymbolsAndRegistry()
    {
        string[] requiredFeatureTypes =
        [
            "Meloberry.Infrastructure.WebApp.Features.IWebAppFeature",
            "Meloberry.Infrastructure.WebApp.Features.WebHtmlSlot",
            "Meloberry.Infrastructure.WebApp.Features.WebHostSurface",
            "Meloberry.Infrastructure.WebApp.Features.WebSvgSymbol",
            "Meloberry.Infrastructure.WebApp.Features.WebFeatureContext",
            "Meloberry.Infrastructure.WebApp.Features.WebAppFeatureRegistry",
            "Meloberry.Infrastructure.WebApp.Pipeline.WebHtmlShellRenderer"
        ];

        var missing = requiredFeatureTypes.Where(name => FindInfraType(name) is null).ToList();
        Assert.True(missing.Count == 0, "Missing Phase 3 feature-plugin types:\n" + string.Join('\n', missing));

        var registryType = FindInfraType("Meloberry.Infrastructure.WebApp.Features.WebAppFeatureRegistry")!;
        var defaultReg = registryType.GetProperty("Default", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        Assert.NotNull(defaultReg);

        var allFeatures = ((IEnumerable)registryType
            .GetProperty("All", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(defaultReg)!).Cast<object>().ToList();

        var idProp = FindInfraType("Meloberry.Infrastructure.WebApp.Features.IWebAppFeature")!.GetProperty("Id")!;
        var registeredIds = allFeatures.Select(f => (string)idProp.GetValue(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        string[] expectedFeatures =
        [
            "media-zoom", "native-links", "quiz-bundle", "graded-core", "rating-row",
            "dnd-shuffle", "callout-badges", "search", "print-sheet", "reader-controls", "progress-persistence",
            "article", "choice-grid", "recall-utils", "blank-input", "no-error", "case"
        ];

        var missingIds = expectedFeatures.Where(id => !registeredIds.Contains(id)).ToList();
        Assert.True(missingIds.Count == 0, "Missing registered IWebAppFeature IDs: " + string.Join(", ", missingIds));

        Assert.Null(FindInfraTypeByName("AuxiliarySpecsCatalog", "Meloberry.Infrastructure.WebApp"));
        var catalogType = FindInfraType("Meloberry.Infrastructure.WebApp.Components.WebComponentCatalog");
        Assert.NotNull(catalogType);
        Assert.Null(catalogType!.GetField("SharedCapabilityModules", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
    }

    [Fact]
    [Trait("Phase", "3")]
    public void Phase3_RuntimeAssets_ShellFeaturesExtractedAndPlayerJsUsesLifecycleHooks()
    {
        var registryJs = ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.core.mby-registry.js");
        Assert.False(string.IsNullOrWhiteSpace(registryJs));
        Assert.Contains("registerFeature", registryJs!, StringComparison.Ordinal);

        string[] expectedFeatureScripts =
        [
            "media-zoom.js",
            "links.js",
            "search.js",
            "print-sheet.js",
            "reader-controls.js",
            "progress-persistence.js"
        ];

        foreach (var file in expectedFeatureScripts)
        {
            var js = ReadEmbeddedResource($"Meloberry.Infrastructure.WebApp.RuntimeAssets.features.{file}");
            Assert.False(string.IsNullOrWhiteSpace(js), $"Missing embedded feature runtime script 'features/{file}'.");
            Assert.Contains("MBY.registerFeature(", js!, StringComparison.Ordinal);
        }

        var playerJs = ReadEmbeddedResource("Meloberry.Infrastructure.WebApp.RuntimeAssets.core.player.js")!;
        string[] forbiddenDirectFeatureCalls =
        [
            "initZoom",
            "isZoomOpen",
            "closeZoomLightbox",
            "initLinks",
            "isLinkPopoverOpen",
            "hideLinkPopover",
            "function buildPrintAnswerKey",
            "function buildProgressSnapshot"
        ];

        var leaked = forbiddenDirectFeatureCalls.Where(tok => playerJs.Contains(tok, StringComparison.Ordinal)).ToList();
        Assert.True(leaked.Count == 0, "player.js still directly calls/embeds extracted feature logic: " + string.Join(", ", leaked));

        var lineCount = playerJs.Split('\n').Length;
        Assert.True(lineCount <= 950, $"player.js is still {lineCount} lines; expected <= 950 after extracting shell features.");
    }

    [Fact]
    [Trait("Phase", "3")]
    public void Phase3_HtmlShell_TreeShakesUnusedFeatureSvgSymbolsAndSharesShellWithDraftCanvas()
    {
        var shellRenderer = FindInfraType("Meloberry.Infrastructure.WebApp.Pipeline.WebHtmlShellRenderer");
        Assert.NotNull(shellRenderer);

        var buildHtmlDocOnGenerator = typeof(SlidingWebAppGenerator)
            .GetMethod("BuildHtmlDocument", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        Assert.Null(buildHtmlDocOnGenerator);

        var hostSurfaceEnum = FindInfraType("Meloberry.Infrastructure.WebApp.Features.WebHostSurface");
        Assert.NotNull(hostSurfaceEnum);
        Assert.True(Enum.IsDefined(hostSurfaceEnum!, "DraftCanvas"), "WebHostSurface must define DraftCanvas.");
        Assert.True(Enum.IsDefined(hostSurfaceEnum!, "Player"), "WebHostSurface must define Player.");
    }

    // -------------------------------------------------------------------------
    // PHASE 4 — Generic Extensible Payload Envelope (SpecData + Extensions)
    // -------------------------------------------------------------------------

    [Fact]
    [Trait("Phase", "4")]
    public void Phase4_WebBundlePayload_UsesGenericSpecDataAndFeatureExtensions()
    {
        var slideType = FindInfraType("Meloberry.Infrastructure.WebApp.Contracts.SlideRenderModel");
        var blockType = FindInfraType("Meloberry.Infrastructure.WebApp.Contracts.ArticleBlockRenderModel");
        var bundleType = FindInfraType("Meloberry.Infrastructure.WebApp.Contracts.WebBundlePayload");

        Assert.NotNull(slideType);
        Assert.NotNull(blockType);
        Assert.NotNull(bundleType);

        Assert.NotNull(slideType!.GetProperty("SpecData"));
        string[] legacySlideProps =
        [
            "Mcq", "Flashcard", "FillBlank", "AssertionReason", "SpotError",
            "Differentiation", "Mechanism", "Relabel", "Classify", "Match", "Numeric"
        ];
        var remainingSlideProps = legacySlideProps.Where(p => slideType.GetProperty(p) is not null).ToList();
        Assert.True(remainingSlideProps.Count == 0, "SlideRenderModel still carries per-spec union properties: " + string.Join(", ", remainingSlideProps));

        Assert.NotNull(blockType!.GetProperty("SpecData"));
        string[] legacyBlockProps = ["Table", "DiagramExplore", "Reveal"];
        var remainingBlockProps = legacyBlockProps.Where(p => blockType.GetProperty(p) is not null).ToList();
        Assert.True(remainingBlockProps.Count == 0, "ArticleBlockRenderModel still carries per-spec union properties: " + string.Join(", ", remainingBlockProps));

        Assert.NotNull(bundleType!.GetProperty("PayloadVersion"));
        Assert.NotNull(bundleType.GetProperty("Extensions"));
        Assert.Null(bundleType.GetProperty("LinkCards"));
        Assert.Null(bundleType.GetProperty("ExternalPreviews"));
    }
}
