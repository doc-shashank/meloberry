using System.Text.Json;
using System.Text.RegularExpressions;

namespace Meloberry.Domain.Kernel;

/// <summary>
/// Extracts relative workspace asset references (e.g. <c>assets/fig.png</c>) embedded in
/// Markdown image syntax (<c>![alt](assets/...)</c>) and HTML <c>&lt;img src="assets/..."&gt;</c>
/// tags while ignoring fenced code blocks.
/// </summary>
public static partial class MarkdownAssetReferenceExtractor
{
    [GeneratedRegex(@"(?ms)^[ \t]*(```|~~~)[^\r\n]*\r?\n.*?^[ \t]*\1[ \t]*(?:\r?\n|$)", RegexOptions.CultureInvariant)]
    private static partial Regex FencedCodeBlockRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\(\s*(?:<([^>\r\n]+)>|([^)\s""']+))(?:\s+(?:""[^""]*""|'[^']*'))?\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownImageRegex();

    [GeneratedRegex(@"<\s*img\b[^>]*?\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)'|([^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlImgSrcRegex();

    public static void ExtractAssetPaths(string? text, ICollection<string> target)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (!text.Contains("assets/", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("assets\\", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cleaned = FencedCodeBlockRegex().Replace(text, string.Empty);

        foreach (Match m in MarkdownImageRegex().Matches(cleaned))
        {
            var raw = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            TryAddNormalizedAssetPath(raw, target);
        }

        foreach (Match m in HtmlImgSrcRegex().Matches(cleaned))
        {
            var raw = m.Groups[1].Success
                ? m.Groups[1].Value
                : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
            TryAddNormalizedAssetPath(raw, target);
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

    public static void ExtractAssetPathsFromJsonElement(JsonElement element, ICollection<string> target)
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
                            TryAddNormalizedAssetPath(val, target);
                        else
                            ExtractAssetPaths(val, target);
                    }
                    else if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        ExtractAssetPathsFromJsonElement(prop.Value, target);
                    }
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    ExtractAssetPathsFromJsonElement(item, target);
                break;

            case JsonValueKind.String:
                ExtractAssetPaths(element.GetString(), target);
                break;
        }
    }

    private static void TryAddNormalizedAssetPath(string? rawPath, ICollection<string> target)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return;

        var trimmed = rawPath.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("#", StringComparison.Ordinal))
        {
            return;
        }

        // Strip optional query string or fragment from relative asset URLs
        int queryOrHash = trimmed.IndexOfAny(['?', '#']);
        if (queryOrHash >= 0)
            trimmed = trimmed[..queryOrHash].Trim();

        var norm = PathConfinement.NormalizeRelativeAssetPath(trimmed);
        if (string.IsNullOrWhiteSpace(norm))
            return;

        if (norm.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
            target.Add(norm);
    }
}
