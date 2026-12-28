using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Verification;

internal sealed record StaticBundleValidationResult(int SlideCount, int ImageCount);

internal sealed partial class StaticBundleValidator
{
    [GeneratedRegex(@"(?<tag><link\b[^>]*\bhref|<script\b[^>]*\bsrc)\s*=\s*[""'](?<path>[^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HtmlLocalAssetRegex();

    [GeneratedRegex(@"\bconst\s+DATA\s*=\s*", RegexOptions.Compiled)]
    private static partial Regex DataDeclarationRegex();

    public async Task<StaticBundleValidationResult> ValidateAsync(
        string fullDir,
        string indexPath,
        bool isSingleFile,
        List<string> brokenAssets,
        List<string> consoleErrors,
        CancellationToken ct)
    {
        var html = await File.ReadAllTextAsync(indexPath, ct);
        string scriptSource;
        if (isSingleFile)
        {
            if (!html.Contains("<style>", StringComparison.OrdinalIgnoreCase))
                brokenAssets.Add("Single-file HTML is missing inline <style> block.");
            scriptSource = html;
        }
        else
        {
            var stylesPath = Path.Combine(fullDir, "styles.css");
            var appJsPath = Path.Combine(fullDir, "app.js");

            if (!File.Exists(stylesPath) || new FileInfo(stylesPath).Length == 0)
                brokenAssets.Add("Missing or empty styles.css");
            if (!File.Exists(appJsPath) || new FileInfo(appJsPath).Length == 0)
            {
                brokenAssets.Add("Missing or empty app.js");
                return new StaticBundleValidationResult(0, 0);
            }
            scriptSource = await File.ReadAllTextAsync(appJsPath, ct);
        }

        bool hasStylesCssLink = false;
        bool hasAppJsScript = false;
        foreach (Match m in HtmlLocalAssetRegex().Matches(html))
        {
            var tag = m.Groups["tag"].Value;
            var refPath = m.Groups["path"].Value.Trim();
            if (string.IsNullOrWhiteSpace(refPath) ||
                refPath.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                refPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                refPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var cleanPath = refPath.Split('?', '#')[0];
            var normalizedClean = cleanPath.Replace('\\', '/').TrimStart('.', '/');
            if (tag.StartsWith("<link", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(normalizedClean, "styles.css", StringComparison.OrdinalIgnoreCase))
                hasStylesCssLink = true;
            if (tag.StartsWith("<script", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(normalizedClean, "app.js", StringComparison.OrdinalIgnoreCase))
                hasAppJsScript = true;

            if (!PathConfinement.TryResolveInside(fullDir, cleanPath, out var localFile) ||
                !File.Exists(localFile) ||
                new FileInfo(localFile).Length == 0)
            {
                brokenAssets.Add($"Missing or empty asset referenced in index.html: '{refPath}'");
            }
        }

        if (!isSingleFile)
        {
            if (!hasStylesCssLink)
                brokenAssets.Add("index.html is missing required <link> reference to 'styles.css'.");
            if (!hasAppJsScript)
                brokenAssets.Add("index.html is missing required <script> reference to 'app.js'.");
        }

        var dataMatch = DataDeclarationRegex().Match(scriptSource);
        if (!dataMatch.Success)
        {
            consoleErrors.Add(isSingleFile ? "Single-file HTML does not declare 'const DATA = ...'" : "app.js does not declare 'const DATA = ...'");
            return new StaticBundleValidationResult(0, 0);
        }

        int start = dataMatch.Index + dataMatch.Length;
        int endObj = FindJsonObjectEnd(scriptSource, start);
        if (endObj < 0)
        {
            consoleErrors.Add("Unable to locate end of DATA JSON payload in app.js");
            return new StaticBundleValidationResult(0, 0);
        }

        var jsonSlice = scriptSource[start..(endObj + 1)];
        int slideCount = 0;
        int imgCount = 0;
        try
        {
            using var doc = JsonDocument.Parse(jsonSlice);
            if (!doc.RootElement.TryGetProperty("slides", out var slidesEl) || slidesEl.ValueKind != JsonValueKind.Array)
            {
                consoleErrors.Add("DATA payload is missing 'slides' array.");
                return new StaticBundleValidationResult(0, 0);
            }

            slideCount = slidesEl.GetArrayLength();
            CollectImagePathsRecursive(doc.RootElement, p =>
            {
                imgCount++;
                if (p.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    p.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    p.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var unescaped = string.Join('/', p.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString));
                if (!PathConfinement.TryResolveInside(fullDir, unescaped, out var assetFull) ||
                    !File.Exists(assetFull) ||
                    new FileInfo(assetFull).Length == 0)
                {
                    brokenAssets.Add($"Missing or empty asset '{p}'");
                }
            });
        }
        catch (JsonException ex)
        {
            consoleErrors.Add($"DATA JSON parse failure in app.js: {ex.Message}");
        }

        return new StaticBundleValidationResult(slideCount, imgCount);
    }

    private static int FindJsonObjectEnd(string text, int startIdx)
    {
        int i = startIdx;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        if (i >= text.Length || text[i] != '{') return -1;

        int depth = 0;
        bool inString = false;
        bool escaped = false;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped) { escaped = false; continue; }
                if (c == '\\') { escaped = true; continue; }
                if (c == '"') inString = false;
                continue;
            }

            if (c == '"') { inString = true; continue; }
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static void CollectImagePathsRecursive(JsonElement element, Action<string> onImagePath)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "imagePath", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(val)) onImagePath(val);
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(val) &&
                            val.Contains("<img", StringComparison.OrdinalIgnoreCase))
                        {
                            var inlineImgs = new List<string>();
                            MarkdownAssetReferenceExtractor.ExtractAssetPaths(val, inlineImgs, requireAssetsPrefix: false);
                            foreach (var imgPath in inlineImgs)
                                onImagePath(imgPath);
                        }
                    }
                    else
                    {
                        CollectImagePathsRecursive(prop.Value, onImagePath);
                    }
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    CollectImagePathsRecursive(item, onImagePath);
                break;
        }
    }
}
