using System.Net;
using System.Text.RegularExpressions;
using Markdig;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.WebApp.Pipeline;

internal sealed class MarkdownComplexityException(string message) : Exception(message);

internal static partial class WebMarkdownRenderer
{
    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    [GeneratedRegex(@"(?<attr>\b(?:href|src)\s*=\s*)(?<quote>[""'])(?<url>[^""']*)\k<quote>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex MarkdownUrlAttributeRegex();

    [GeneratedRegex(@"<a\b(?<before>[^>]*?\bhref\s*=\s*)(?<quote>[""'])(?<url>[^""']*)\k<quote>(?<after>[^>]*)>(?<inner>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex AnchorTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagStripRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceCollapseRegex();

    private const int MaxMarkdownNestingDepth = 64;
    private const int MaxMarkdownPipesPerLine = 128;

    internal static void ValidateMarkdownComplexity(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return;

        int listDepth = 0;
        int prevListIndent = -1;
        int lineStart = 0;
        while (lineStart <= markdown.Length)
        {
            int lineEnd = markdown.IndexOf('\n', lineStart);
            if (lineEnd < 0) lineEnd = markdown.Length;
            var line = markdown.AsSpan(lineStart, lineEnd - lineStart);
            lineStart = lineEnd + 1;

            int quoteDepth = 0;
            int pipesOnLine = 0;
            int idx = 0;
            while (idx < line.Length)
            {
                char c = line[idx];
                if (c == '>')
                {
                    quoteDepth++;
                    idx++;
                }
                else if (c is ' ' or '\t')
                {
                    idx++;
                }
                else
                {
                    break;
                }
            }
            if (quoteDepth > MaxMarkdownNestingDepth)
            {
                throw new MarkdownComplexityException(
                    $"Markdown blockquote nesting depth ({quoteDepth}) exceeds the maximum supported depth of {MaxMarkdownNestingDepth}.");
            }

            int indent = 0;
            while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t'))
                indent++;

            if (indent < line.Length && IsListMarker(line[indent..]))
            {
                if (prevListIndent < 0)
                    listDepth = 1;
                else if (indent > prevListIndent)
                    listDepth++;
                else if (indent == 0)
                    listDepth = 1;
                prevListIndent = indent;

                if (listDepth > MaxMarkdownNestingDepth || indent > MaxMarkdownNestingDepth * 2)
                {
                    throw new MarkdownComplexityException(
                        $"Markdown list nesting depth exceeds the maximum supported depth of {MaxMarkdownNestingDepth}.");
                }
            }
            else if (line.Trim().IsEmpty)
            {
                listDepth = 0;
                prevListIndent = -1;
            }

            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] == '|')
                {
                    pipesOnLine++;
                    if (pipesOnLine > MaxMarkdownPipesPerLine)
                    {
                        throw new MarkdownComplexityException(
                            $"Markdown line contains more than {MaxMarkdownPipesPerLine} unescaped '|' delimiters.");
                    }
                }
            }
        }
    }

    private static bool IsListMarker(ReadOnlySpan<char> trimmed)
    {
        if (trimmed.Length >= 2 && (trimmed[0] is '-' or '*' or '+') && (trimmed[1] is ' ' or '\t'))
            return true;

        int i = 0;
        while (i < trimmed.Length && i < 9 && char.IsAsciiDigit(trimmed[i]))
            i++;
        return i > 0 && i + 1 < trimmed.Length && (trimmed[i] is '.' or ')') && (trimmed[i + 1] is ' ' or '\t');
    }

    internal static string RenderSafeMarkdownHtml(string markdown, WebRenderContext? renderContext = null)
    {
        ValidateMarkdownComplexity(markdown);
        string rawHtml;
        try
        {
            rawHtml = Markdown.ToHtml(markdown, MarkdownPipeline);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InsufficientExecutionStackException)
        {
            throw new MarkdownComplexityException($"Markdown exceeds safe parsing depth or complexity limits: {ex.Message}");
        }

        rawHtml = AnchorTagRegex().Replace(rawHtml, match =>
        {
            var rawUrl = match.Groups["url"].Value;
            if (MarkdownUrlPolicy.IsSafeLinkHref(rawUrl))
                return match.Value;

            var q = match.Groups["quote"].Value;
            var inner = match.Groups["inner"].Value;
            var decodedUrl = WebUtility.HtmlDecode(rawUrl).Trim();
            var decodedInner = WebUtility.HtmlDecode(HtmlTagStripRegex().Replace(inner, string.Empty)).Trim();
            bool innerLeaksBlockedUrl =
                string.Equals(decodedInner, decodedUrl, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(decodedInner) && !MarkdownUrlPolicy.IsSafeLinkHref(decodedInner));
            var safeInner = innerLeaksBlockedUrl ? "[blocked link]" : inner;
            return $"<a{match.Groups["before"].Value}{q}#{q}{match.Groups["after"].Value}>{safeInner}</a>";
        });

        var rewriter = renderContext?.AssetUrlRewriter;
        return MarkdownUrlAttributeRegex().Replace(rawHtml, match =>
        {
            var rawAttr = match.Groups["attr"].Value;
            var q = match.Groups["quote"].Value;
            var rawUrl = match.Groups["url"].Value;
            bool isHref = rawAttr.TrimStart().StartsWith("href", StringComparison.OrdinalIgnoreCase);
            bool isSrc = rawAttr.TrimStart().StartsWith("src", StringComparison.OrdinalIgnoreCase);

            if ((isHref && !MarkdownUrlPolicy.IsSafeLinkHref(rawUrl)) ||
                (isSrc && !MarkdownUrlPolicy.IsSafeImageSrc(rawUrl)))
            {
                return $"{rawAttr}{q}#{q}";
            }

            var decoded = WebUtility.HtmlDecode(rawUrl);

            if (isSrc &&
                rewriter is not null &&
                !decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var rewritten = rewriter(decoded);
                if (!string.IsNullOrWhiteSpace(rewritten))
                    return $"{rawAttr}{q}{WebUtility.HtmlEncode(rewritten)}{q}";
            }

            if (isHref &&
                ArticleLinkRules.TryParseMbyUri(decoded, out var mbyTarget))
            {
                if (mbyTarget.Kind == "card")
                {
                    return $"href={q}#{q} class={q}mby-native-link{q} data-mby-kind={q}card{q} data-mby-target={q}{WebUtility.HtmlEncode(mbyTarget.TargetId)}{q}";
                }
                if (mbyTarget.Kind == "article")
                {
                    var artHash = $"#article={Uri.EscapeDataString(mbyTarget.TargetId)}";
                    return $"href={q}{WebUtility.HtmlEncode(artHash)}{q} class={q}mby-native-link{q} data-mby-kind={q}article{q} data-mby-target={q}{WebUtility.HtmlEncode(mbyTarget.TargetId)}{q}";
                }
                if (mbyTarget.Kind == "session")
                {
                    var resolvedHref = ArticleLinkRules.ResolveSessionHref(mbyTarget);
                    var previewDir = ArticleLinkRules.ResolveSessionPreviewDir(resolvedHref);
                    var subAttr = string.IsNullOrWhiteSpace(mbyTarget.SubTargetId) ? string.Empty : $" data-mby-sub={q}{WebUtility.HtmlEncode(mbyTarget.SubTargetId)}{q}";
                    return $"href={q}{WebUtility.HtmlEncode(resolvedHref)}{q} class={q}mby-native-link{q} data-mby-kind={q}session{q} data-mby-target={q}{WebUtility.HtmlEncode(mbyTarget.TargetId)}{q}{subAttr} data-mby-preview-dir={q}{WebUtility.HtmlEncode(previewDir)}{q}";
                }
            }

            return match.Value;
        });
    }

    internal static string? RenderOptionalTitleHtml(string? title, WebRenderContext? renderContext = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var rendered = RenderInlineSafeMarkdownHtml(title, renderContext);
        return string.Equals(rendered, WebUtility.HtmlEncode(title.Trim()), StringComparison.Ordinal) ? null : rendered;
    }

    internal static string RenderInlineSafeMarkdownHtml(string markdown, WebRenderContext? renderContext = null)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        var html = RenderSafeMarkdownHtml(markdown, renderContext).Trim();
        if (html.StartsWith("<p>", StringComparison.OrdinalIgnoreCase) &&
            html.EndsWith("</p>", StringComparison.OrdinalIgnoreCase) &&
            html.IndexOf("<p>", 3, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return html[3..^4];
        }
        return html;
    }

    internal static string? EncodeAssetPath(string? path, WebRenderContext? renderContext = null)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return path;
        if (renderContext?.AssetUrlRewriter is { } rewriter)
        {
            var rewritten = rewriter(path);
            if (!string.IsNullOrWhiteSpace(rewritten))
                return rewritten;
        }
        return string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
    }

    internal static string StripHtmlToPlainText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var decoded = WebUtility.HtmlDecode(HtmlTagStripRegex().Replace(html, " "));
        return WhitespaceCollapseRegex().Replace(decoded, " ").Trim();
    }

    internal static string TruncateExcerpt(string text, int maxLen)
    {
        var clean = WhitespaceCollapseRegex().Replace(text ?? string.Empty, " ").Trim();
        if (clean.Length <= maxLen) return clean;
        return clean[..Math.Max(0, maxLen - 1)].TrimEnd() + "…";
    }
}
