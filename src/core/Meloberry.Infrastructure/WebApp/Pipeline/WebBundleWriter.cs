using System.Text;
using System.Text.Json;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.WebApp.Capabilities;
using Meloberry.Infrastructure.WebApp.Components;
using Meloberry.Infrastructure.WebApp.Features;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal sealed class WebBundleWriter(
    IHostMetadataProvider metadataProvider,
    ChainTransactionManager? transactionManager = null,
    IWorkingDirectoryProvider? workingDirectoryProvider = null)
{
    private static readonly JsonSerializerOptions JsonOptions = MeloberryJsonOptions.CompactCamelCaseIgnoreNull;

    public async Task<Result<string>> WriteBundleAsync(
        WebPayloadBuildResult buildResult,
        string storageDirectory,
        string? outputDirectory,
        bool includeAllThemes,
        bool singleFile,
        CancellationToken cancellationToken)
    {
        var payload = buildResult.Payload;
        var features = buildResult.Features;
        var referencedAssets = buildResult.ReferencedAssets;
        var toolMeta = metadataProvider.GetMetadata();
        var payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var featureContext = new WebFeatureContext(
            WebHostSurface.Player,
            features,
            includeAllThemes,
            singleFile,
            payload.ThemeMode,
            payload.SessionMode);
        var neededModules = WebComponentCatalog.ResolveNeeded(features, featureContext: featureContext);

        if (singleFile)
        {
            var htmlOutPath = ResolveSingleFileHtmlPath(payload.Id, storageDirectory, outputDirectory, workingDirectoryProvider);
            transactionManager?.NotifyOutputFileMutating(htmlOutPath);
            var parentDir = Path.GetDirectoryName(htmlOutPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
                Directory.CreateDirectory(parentDir);

            var singleHtml = BuildSingleFileHtml(
                payload.Title,
                payload.Description,
                toolMeta,
                featureContext,
                neededModules,
                BuildCss(payload.ThemeMode, includeAllThemes),
                BuildJs(payloadJson, features, includeAllThemes));

            await File.WriteAllTextAsync(htmlOutPath, singleHtml, cancellationToken);
            return htmlOutPath;
        }

        var outDir = !string.IsNullOrWhiteSpace(outputDirectory)
            ? (workingDirectoryProvider?.NormalizeDirectoryPath(outputDirectory) ?? Path.GetFullPath(outputDirectory))
            : Path.Combine(WorkspaceOutputPaths.ResolveDefaultOutputBaseDirectory(storageDirectory, workingDirectoryProvider), $"{payload.Id}_web");
        transactionManager?.NotifyOutputDirectoryMutating(outDir);
        Directory.CreateDirectory(outDir);

        var dstAssets = Path.Combine(outDir, "assets");
        var copiedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var srcAssetsRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(storageDirectory, "assets")));
        foreach (var relAsset in referencedAssets.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (PathConfinement.TryResolveInside(storageDirectory, relAsset, out var src) && File.Exists(src))
            {
                var fullSrc = Path.GetFullPath(src);
                var relUnderAssets = fullSrc.StartsWith(srcAssetsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetRelativePath(srcAssetsRoot, fullSrc)
                    : Path.GetFileName(fullSrc);
                if (!PathConfinement.TryResolveInside(dstAssets, relUnderAssets, out var dstPath))
                    continue;
                var dstParent = Path.GetDirectoryName(dstPath);
                if (!string.IsNullOrWhiteSpace(dstParent))
                    Directory.CreateDirectory(dstParent);
                File.Copy(fullSrc, dstPath, overwrite: true);
                copiedAssets.Add(Path.GetFullPath(dstPath));
            }
        }
        if (Directory.Exists(dstAssets))
        {
            foreach (var existingFile in Directory.EnumerateFiles(dstAssets, "*", SearchOption.AllDirectories))
            {
                if (!copiedAssets.Contains(Path.GetFullPath(existingFile)))
                    File.Delete(existingFile);
            }
            foreach (var subDir in Directory.EnumerateDirectories(dstAssets, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                if (Directory.GetFileSystemEntries(subDir).Length == 0)
                    Directory.Delete(subDir);
            }
            if (copiedAssets.Count == 0 && Directory.GetFileSystemEntries(dstAssets).Length == 0)
                Directory.Delete(dstAssets);
        }

        var katexDir = Path.Combine(outDir, "katex");
        if (features.HasMath)
            await EmbeddedAssetCopier.CopyEmbeddedKatexAssetsAsync(outDir, cancellationToken);
        else if (Directory.Exists(katexDir))
            Directory.Delete(katexDir, recursive: true);

        await EmbeddedAssetCopier.CopyEmbeddedMiniSearchAssetAsync(outDir, cancellationToken);

        var componentsDir = Path.Combine(outDir, "components");
        if (Directory.Exists(componentsDir))
            Directory.Delete(componentsDir, recursive: true);

        var coreCompDir = Path.Combine(componentsDir, "core");
        Directory.CreateDirectory(coreCompDir);
        await File.WriteAllTextAsync(Path.Combine(coreCompDir, "mby-registry.js"), WebAppSharedStyles.BuildRegistryJs().Trim() + "\n", cancellationToken);

        foreach (var mod in neededModules)
        {
            var subDir = Path.Combine(componentsDir, mod.OutputSubDir);
            if (!string.IsNullOrWhiteSpace(mod.Css))
            {
                Directory.CreateDirectory(subDir);
                await File.WriteAllTextAsync(Path.Combine(subDir, $"{mod.Name}.css"), mod.Css.Trim() + "\n", cancellationToken);
            }
            if (!string.IsNullOrWhiteSpace(mod.Js))
            {
                Directory.CreateDirectory(subDir);
                await File.WriteAllTextAsync(Path.Combine(subDir, $"{mod.Name}.js"), mod.Js.Trim() + "\n", cancellationToken);
            }
        }

        var indexPath = Path.Combine(outDir, "index.html");
        await File.WriteAllTextAsync(indexPath, BuildHtml(payload.Title, payload.Description, toolMeta, featureContext, neededModules), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(outDir, "styles.css"), BuildCss(payload.ThemeMode, includeAllThemes).Trim() + "\n", cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(outDir, "app.js"), BuildJs(payloadJson, features, includeAllThemes).Trim() + "\n", cancellationToken);

        var previewJsonPath = Path.Combine(outDir, "preview-index.json");
        var previewJsPath = Path.Combine(outDir, "preview-index.js");
        if (buildResult.PreviewSidecar is not null)
        {
            var sidecarJson = JsonSerializer.Serialize(buildResult.PreviewSidecar, JsonOptions);
            await File.WriteAllTextAsync(previewJsonPath, sidecarJson, cancellationToken);
            await File.WriteAllTextAsync(previewJsPath, $"window.__mbyRegisterSessionPreview&&window.__mbyRegisterSessionPreview({sidecarJson});", cancellationToken);
        }
        else
        {
            if (File.Exists(previewJsonPath)) File.Delete(previewJsonPath);
            if (File.Exists(previewJsPath)) File.Delete(previewJsPath);
        }
        return indexPath;
    }

    private static string ResolveSingleFileHtmlPath(
        string id,
        string storageDirectory,
        string? outputPath,
        IWorkingDirectoryProvider? workingDirectoryProvider)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            return Path.Combine(WorkspaceOutputPaths.ResolveDefaultOutputBaseDirectory(storageDirectory, workingDirectoryProvider), $"{id}.html");

        var trimmed = outputPath.Trim();
        bool endsWithDirSep = trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar);
        var full = workingDirectoryProvider?.NormalizeDirectoryPath(trimmed) ?? Path.GetFullPath(trimmed);
        if (endsWithDirSep || Directory.Exists(full))
            return Path.Combine(full, $"{id}.html");

        return full.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || full.EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
            ? full
            : $"{full}.html";
    }

    private static string EscapeInlineScript(string script) =>
        script.Replace("</script>", "<\\/script>", StringComparison.OrdinalIgnoreCase);

    private static string BuildSingleFileHtml(
        string title,
        string? description,
        HostMetadata toolMeta,
        WebFeatureContext featureContext,
        IReadOnlyList<WebComponentModule> neededModules,
        string baseCss,
        string appJs)
    {
        var headCss = new StringBuilder();
        headCss.Append("  <style>\n");
        if (featureContext.Features.HasMath)
            headCss.Append(EmbeddedAssetCopier.BuildInlinedKatexCss()).Append('\n');
        headCss.Append(baseCss.Trim()).Append('\n');
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Css))
                headCss.Append(mod.Css.Trim()).Append('\n');
        }
        headCss.Append("  </style>");

        var bodyScripts = new StringBuilder();
        if (featureContext.Features.HasMath)
            bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(EmbeddedAssetCopier.LoadEmbeddedKatexText("katex.min.js"))).Append("\n  </script>\n");
        bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(EmbeddedAssetCopier.LoadEmbeddedMiniSearchText().Trim())).Append("\n  </script>\n");
        bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(WebAppSharedStyles.BuildRegistryJs().Trim())).Append("\n  </script>\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
                bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(mod.Js.Trim())).Append("\n  </script>\n");
        }
        bodyScripts.Append("  <script>\n").Append(EscapeInlineScript(appJs.Trim())).Append("\n  </script>");

        return WebHtmlShellRenderer.RenderPlayerDocument(title, description, toolMeta, featureContext, headCss.ToString(), bodyScripts.ToString());
    }

    private static string BuildHtml(
        string title,
        string? description,
        HostMetadata toolMeta,
        WebFeatureContext featureContext,
        IReadOnlyList<WebComponentModule> neededModules)
    {
        var headLinks = new StringBuilder();
        if (featureContext.Features.HasMath)
            headLinks.Append("  <link rel=\"stylesheet\" href=\"katex/katex.min.css\" />\n");
        headLinks.Append("  <link rel=\"stylesheet\" href=\"styles.css\" />\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Css))
                headLinks.Append($"  <link rel=\"stylesheet\" href=\"components/{mod.OutputSubDir}/{mod.Name}.css\" />\n");
        }

        var bodyScripts = new StringBuilder();
        if (featureContext.Features.HasMath)
            bodyScripts.Append("  <script src=\"katex/katex.min.js\"></script>\n");
        bodyScripts.Append("  <script src=\"minisearch/minisearch.min.js\"></script>\n");
        bodyScripts.Append("  <script src=\"components/core/mby-registry.js\"></script>\n");
        foreach (var mod in neededModules)
        {
            if (!string.IsNullOrWhiteSpace(mod.Js))
                bodyScripts.Append($"  <script src=\"components/{mod.OutputSubDir}/{mod.Name}.js\"></script>\n");
        }
        bodyScripts.Append("  <script src=\"app.js\"></script>");

        return WebHtmlShellRenderer.RenderPlayerDocument(title, description, toolMeta, featureContext, headLinks.ToString().TrimEnd(), bodyScripts.ToString());
    }

    private static string BuildCss(string themeMode, bool includeAllThemes) =>
        WebAppSharedStyles.BuildThemeCss(includeAllThemes ? null : themeMode) + "\n" +
        WebAppSharedStyles.BuildBaseCss() + "\n" +
        WebAppRuntimeAssetLoader.Load("core", "player.css");

    private static string BuildJs(string payloadJson, WebAppFeatureSet features, bool includeAllThemes)
    {
        var themeBridgeJs = includeAllThemes
            ? WebAppRuntimeAssetLoader.Load("core", "theme-bridge.js")
            : string.Empty;
        var renderMathBlock = features.HasMath
            ? WebAppRuntimeAssetLoader.Load("core", "render-math.js") + "\n"
            : "function renderMathIn() {}\n";

        return WebAppRuntimeAssetLoader.Load("core", "player.js")
            .Replace("__PAYLOAD_JSON__", payloadJson, StringComparison.Ordinal)
            .Replace("/*!__BASE_CORE_JS__*/", WebAppSharedStyles.BuildBaseCoreJs(features) + "\n", StringComparison.Ordinal)
            .Replace("/*!__RENDER_MATH_BLOCK__*/", renderMathBlock, StringComparison.Ordinal)
            .Replace("/*!__THEME_BRIDGE_JS__*/", "\n" + themeBridgeJs, StringComparison.Ordinal);
    }
}
