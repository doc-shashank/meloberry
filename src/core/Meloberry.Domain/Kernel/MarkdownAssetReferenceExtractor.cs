using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Meloberry.Domain.Kernel;

/// <summary>
/// Canonical workspace asset reference scanner for Markdown image syntax (<c>![alt](...)</c>),
/// HTML <c>&lt;img src="..."&gt;</c> tags (ignoring fenced code blocks), and JSON spec payloads
/// (<c>imagePath</c>/<c>masksPath</c> fields plus nested Markdown prose).
/// </summary>
public static partial class MarkdownAssetReferenceExtractor
{
    [GeneratedRegex(@"(?ms)^[ \t]*(```|~~~)[^\r\n]*\r?\n.*?^[ \t]*\1[ \t]*(?:\r?\n|$)", RegexOptions.CultureInvariant)]
    private static partial Regex FencedCodeBlockRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\(\s*(?:<([^>\r\n]+)>|([^)\s""']+))(?:\s+(?:""[^""]*""|'[^']*'))?\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownImageRegex();

    [GeneratedRegex(@"<\s*img\b[^>]*?\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)'|([^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlImgSrcRegex();

    public static void ExtractAssetPaths(string? text, ICollection<string> target, bool requireAssetsPrefix = true)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (requireAssetsPrefix &&
            !text.Contains("assets/", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("assets\\", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cleaned = FencedCodeBlockRegex().Replace(text, string.Empty);

        foreach (Match m in MarkdownImageRegex().Matches(cleaned))
        {
            var raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (TryNormalizeAssetPath(raw, requireAssetsPrefix, out var norm))
                target.Add(norm);
        }

        foreach (Match m in HtmlImgSrcRegex().Matches(cleaned))
        {
            var raw = m.Groups[1].Success
                ? m.Groups[1].Value
                : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
            if (TryNormalizeAssetPath(raw, requireAssetsPrefix, out var norm))
                target.Add(norm);
        }
    }

    public static void ExtractAssetPathsFromJsonText(string? jsonText, ICollection<string> target)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
            return;

        if (!jsonText.Contains("assets/", StringComparison.OrdinalIgnoreCase) &&
            !jsonText.Contains("assets\\", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            ExtractAssetPathsFromJsonElement(doc.RootElement, target);
        }
        catch
        {
            ExtractAssetPaths(jsonText, target);
        }
    }

    public static void ExtractAssetPathsFromJsonElement(
        JsonElement element,
        ICollection<string> target,
        bool includeUnprefixedImageFields = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (string.IsNullOrWhiteSpace(val))
                            continue;

                        if (prop.Name is "imagePath" or "masksPath")
                        {
                            if (TryNormalizeAssetPath(val, requireAssetsPrefix: !includeUnprefixedImageFields, out var norm))
                                target.Add(norm);
                        }
                        else
                        {
                            ExtractAssetPaths(val, target);
                        }
                    }
                    else if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        ExtractAssetPathsFromJsonElement(prop.Value, target, includeUnprefixedImageFields);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    ExtractAssetPathsFromJsonElement(item, target, includeUnprefixedImageFields);
                break;

            case JsonValueKind.String:
                ExtractAssetPaths(element.GetString(), target);
                break;
        }
    }

    /// <summary>
    /// Collects raw non-whitespace <c>imagePath</c> field values from a JSON spec payload without normalizing,
    /// allowing validators to inspect and reject traversal or malformed paths.
    /// </summary>
    public static void ExtractRawImageFieldValuesFromJsonElement(JsonElement element, ICollection<string> target)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name == "imagePath" && prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            target.Add(val);
                    }
                    else if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        ExtractRawImageFieldValuesFromJsonElement(prop.Value, target);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    ExtractRawImageFieldValuesFromJsonElement(item, target);
                break;
        }
    }

    public static void ExtractAssetPathsFromJsonNode(
        JsonNode? node,
        ISet<string> collected,
        ref bool requiresPlaceholderImage)
    {
        if (node is JsonObject obj)
        {
            foreach (var kv in obj)
            {
                if (kv.Value is JsonValue jv && jv.TryGetValue<string>(out var str) && !string.IsNullOrWhiteSpace(str))
                {
                    if (kv.Key is "imagePath" or "masksPath")
                    {
                        if (TryNormalizeAssetPath(str, requireAssetsPrefix: false, out var norm))
                        {
                            collected.Add(norm);
                            if (PathConfinement.IsPlaceholderAssetPath(norm))
                                requiresPlaceholderImage = true;
                        }
                    }
                    else
                    {
                        var inlineRefs = new List<string>();
                        ExtractAssetPaths(str, inlineRefs, requireAssetsPrefix: false);
                        foreach (var norm in inlineRefs)
                        {
                            collected.Add(norm);
                            if (PathConfinement.IsPlaceholderAssetPath(norm))
                                requiresPlaceholderImage = true;
                        }
                    }
                }
                else
                {
                    ExtractAssetPathsFromJsonNode(kv.Value, collected, ref requiresPlaceholderImage);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
                ExtractAssetPathsFromJsonNode(item, collected, ref requiresPlaceholderImage);
        }
    }

    private static bool TryNormalizeAssetPath(string? rawPath, bool requireAssetsPrefix, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        var trimmed = rawPath.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("#", StringComparison.Ordinal))
        {
            return false;
        }

        // Strip optional query string or fragment from relative asset URLs
        int queryOrHash = trimmed.IndexOfAny(['?', '#']);
        if (queryOrHash >= 0)
            trimmed = trimmed[..queryOrHash].Trim();

        if (trimmed.Contains('%'))
        {
            try
            {
                trimmed = Uri.UnescapeDataString(trimmed);
            }
            catch (UriFormatException)
            {
                return false;
            }
        }

        var norm = PathConfinement.NormalizeRelativeAssetPath(trimmed);
        if (string.IsNullOrWhiteSpace(norm))
            return false;

        if (requireAssetsPrefix && !norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
            return false;

        normalized = norm;
        return true;
    }
}
