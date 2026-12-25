using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public static class PdfTextNormalizer
{
    private static readonly Regex SuspiciousLigatureRegex =
        new(@"\b(?:fbrin|fow\b|infam|fuid|difus|efux|fagell|fbro|facid|fash|fex|fip|foor|fux|fank|fap|faw|fick|figh|fint|foat|fock|fod|fop|fub|fue|fuf|fush|fute|futter)\w*|\b(?:Ca|Mg|Na|K|Fe|Cl|Cu|Zn|Mn|Al)\d+[12]\b|\bO•\b|\b[a-z]{3,}-\s+[a-z]{2,}\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static (string? Text, bool NeedsReview) NormalizeLigaturesAndCheckReview(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return (raw, false);

        var normalized = raw
            .Replace("\uFB00", "ff", StringComparison.Ordinal)
            .Replace("\uFB01", "fi", StringComparison.Ordinal)
            .Replace("\uFB02", "fl", StringComparison.Ordinal)
            .Replace("\uFB03", "ffi", StringComparison.Ordinal)
            .Replace("\uFB04", "ffl", StringComparison.Ordinal)
            .Replace("\uFB05", "st", StringComparison.Ordinal)
            .Replace("\uFB06", "st", StringComparison.Ordinal);

        bool changed = !string.Equals(normalized, raw, StringComparison.Ordinal);
        bool suspicious = SuspiciousLigatureRegex.IsMatch(normalized);
        return (normalized, changed || suspicious);
    }
}

internal static class UnpackPdfFormatting
{
    private static readonly Regex MarkdownHeadingRegex =
        new(@"^(#{1,6})\s+(.+?)\s*$", RegexOptions.Compiled);

    private static readonly Regex WordSplitRegex =
        new(@"\S+", RegexOptions.Compiled);

    internal sealed class SectionBucket(string id, string title, int? headingLevel, int pageStart)
    {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public int? HeadingLevel { get; } = headingLevel;
        public int PageStart { get; set; } = pageStart;
        public int PageEnd { get; set; } = pageStart;
        public List<PdfTextBlockDto> Blocks { get; } = [];
        public List<string> Subheadings { get; } = [];
        public List<UnpackedFigureRef> Figures { get; } = [];
    }

    public static List<PdfTextBlockDto> ResolveTextBlocks(PdfExtractedTextDto textDto, HashSet<int>? pageFilter)
    {
        var result = new List<PdfTextBlockDto>();
        if (textDto.Blocks is { Count: > 0 })
        {
            foreach (var b in textDto.Blocks)
            {
                if (pageFilter is not null && b.PageNumber > 0 && !pageFilter.Contains(b.PageNumber))
                    continue;
                var (cleaned, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(b.Text);
                result.Add(b with { Text = cleaned ?? string.Empty });
            }
            return result;
        }

        if (!string.IsNullOrWhiteSpace(textDto.Markdown))
        {
            int idx = 0;
            foreach (var rawLine in textDto.Markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var (cleaned, _) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(line);
                var text = cleaned ?? string.Empty;
                var hm = MarkdownHeadingRegex.Match(text);
                if (hm.Success)
                {
                    result.Add(new PdfTextBlockDto(idx++, 1, "heading", hm.Groups[1].Value.Length, hm.Groups[2].Value.Trim(), 0, true, false));
                }
                else if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal))
                {
                    result.Add(new PdfTextBlockDto(idx++, 1, "list-item", null, text[2..].Trim(), 0, false, false));
                }
                else
                {
                    result.Add(new PdfTextBlockDto(idx++, 1, "paragraph", null, text, 0, false, false));
                }
            }
        }

        return result;
    }

    public static List<SectionBucket> BuildSectionBuckets(
        string docTitle,
        List<PdfTextBlockDto> blocks,
        List<UnpackedFigureRef> figures,
        int pageCount)
    {
        var headingLevels = blocks
            .Where(IsHeadingBlock)
            .Select(b => b.HeadingLevel ?? 1)
            .Distinct()
            .OrderBy(l => l)
            .ToList();

        int splitLevel = 1;
        if (headingLevels.Count > 0)
        {
            int minLevel = headingLevels[0];
            int countAtMin = blocks.Count(b => IsHeadingBlock(b) && (b.HeadingLevel ?? 1) == minLevel);
            splitLevel = countAtMin <= 1 && headingLevels.Count > 1
                ? headingLevels[1]
                : minLevel;
        }

        var buckets = new List<SectionBucket>();
        SectionBucket? current = null;
        int secCounter = 0;

        foreach (var block in blocks)
        {
            int page = Math.Max(1, block.PageNumber);
            if (IsHeadingBlock(block) && (block.HeadingLevel ?? 1) <= splitLevel)
            {
                var headingText = block.Text.Trim();
                if (string.IsNullOrWhiteSpace(headingText))
                    headingText = $"Section {secCounter + 1}";

                secCounter++;
                current = new SectionBucket(
                    id: $"sec_{secCounter:D2}",
                    title: headingText,
                    headingLevel: block.HeadingLevel ?? 1,
                    pageStart: page);
                buckets.Add(current);
                continue;
            }

            if (current is null)
            {
                current = new SectionBucket(
                    id: "sec_00",
                    title: blocks.Any(IsHeadingBlock) ? "Overview" : docTitle,
                    headingLevel: null,
                    pageStart: page);
                buckets.Add(current);
            }

            current.Blocks.Add(block);
            if (page < current.PageStart) current.PageStart = page;
            if (page > current.PageEnd) current.PageEnd = page;

            if (IsHeadingBlock(block) && !string.IsNullOrWhiteSpace(block.Text))
            {
                var sub = block.Text.Trim();
                if (!current.Subheadings.Contains(sub, StringComparer.OrdinalIgnoreCase))
                    current.Subheadings.Add(sub);
            }
        }

        if (buckets.Count == 0)
        {
            var fallback = new SectionBucket(
                id: "sec_01",
                title: figures.Count > 0 ? "Extracted Figures" : docTitle,
                headingLevel: null,
                pageStart: 1)
            {
                PageEnd = Math.Max(1, pageCount)
            };
            buckets.Add(fallback);
        }

        AttachFiguresToBuckets(buckets, figures);
        return buckets;
    }

    public static List<SectionBucket> BuildPageBuckets(
        List<PdfTextBlockDto> blocks,
        List<UnpackedFigureRef> figures,
        int pageCount)
    {
        var pageNumbers = new SortedSet<int>();
        foreach (var b in blocks)
            pageNumbers.Add(Math.Max(1, b.PageNumber));
        foreach (var f in figures)
            pageNumbers.Add(Math.Max(1, f.PageNumber));

        if (pageNumbers.Count == 0)
            pageNumbers.Add(1);

        var buckets = new List<SectionBucket>(pageNumbers.Count);
        foreach (var p in pageNumbers)
        {
            var pageBlocks = blocks.Where(b => Math.Max(1, b.PageNumber) == p).ToList();
            var firstHeading = pageBlocks.FirstOrDefault(IsHeadingBlock)?.Text.Trim();
            var title = string.IsNullOrWhiteSpace(firstHeading)
                ? $"Page {p}"
                : $"Page {p} — {firstHeading}";

            var bucket = new SectionBucket(
                id: $"page_{p:D3}",
                title: title,
                headingLevel: null,
                pageStart: p)
            {
                PageEnd = p
            };
            bucket.Blocks.AddRange(pageBlocks);
            foreach (var h in pageBlocks.Where(IsHeadingBlock))
            {
                var t = h.Text.Trim();
                if (!string.IsNullOrWhiteSpace(t) && !bucket.Subheadings.Contains(t, StringComparer.OrdinalIgnoreCase))
                    bucket.Subheadings.Add(t);
            }
            bucket.Figures.AddRange(figures.Where(f => Math.Max(1, f.PageNumber) == p));
            buckets.Add(bucket);
        }

        return buckets;
    }

    public static List<SectionBucket> BuildSingleBucket(
        string docTitle,
        List<PdfTextBlockDto> blocks,
        List<UnpackedFigureRef> figures,
        int pageCount)
    {
        int startPage = blocks.Count > 0
            ? blocks.Min(b => Math.Max(1, b.PageNumber))
            : (figures.Count > 0 ? figures.Min(f => Math.Max(1, f.PageNumber)) : 1);
        int endPage = Math.Max(
            startPage,
            Math.Max(
                blocks.Count > 0 ? blocks.Max(b => Math.Max(1, b.PageNumber)) : 1,
                Math.Max(figures.Count > 0 ? figures.Max(f => Math.Max(1, f.PageNumber)) : 1, pageCount)));

        var bucket = new SectionBucket(
            id: "doc_01",
            title: docTitle,
            headingLevel: 1,
            pageStart: startPage)
        {
            PageEnd = endPage
        };
        bucket.Blocks.AddRange(blocks);
        foreach (var h in blocks.Where(IsHeadingBlock))
        {
            var t = h.Text.Trim();
            if (!string.IsNullOrWhiteSpace(t) && !bucket.Subheadings.Contains(t, StringComparer.OrdinalIgnoreCase))
                bucket.Subheadings.Add(t);
        }
        bucket.Figures.AddRange(figures.OrderBy(f => f.PageNumber).ThenBy(f => f.FigureId, StringComparer.Ordinal));
        return [bucket];
    }

    public static string BuildBucketFileName(string pattern, int index, SectionBucket bucket)
    {
        if (pattern == "single")
            return "document.md";
        if (pattern == "pages")
            return $"page_{bucket.PageStart:D3}.md";

        var slug = RefKeyValidator.Slugify(bucket.Title, $"section_{index:D2}");
        return $"{index:D2}_{slug}.md";
    }

    public static string RenderBucketMarkdown(SectionBucket bucket, string sourcePdfName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {bucket.Title}");
        sb.AppendLine();
        var pageSpan = bucket.PageStart == bucket.PageEnd
            ? $"p.{bucket.PageStart}"
            : $"pp.{bucket.PageStart}-{bucket.PageEnd}";
        sb.AppendLine($"> Source: `{sourcePdfName}` | Pages: {pageSpan} | Figures: {bucket.Figures.Count}");
        sb.AppendLine();

        int lastPage = bucket.PageStart;
        bool prevWasList = false;

        foreach (var block in bucket.Blocks)
        {
            var text = block.Text.Trim();
            if (string.IsNullOrWhiteSpace(text))
                continue;

            int p = Math.Max(1, block.PageNumber);
            if (p != lastPage)
            {
                if (prevWasList)
                {
                    sb.AppendLine();
                    prevWasList = false;
                }
                sb.AppendLine($"<!-- page {p} -->");
                sb.AppendLine();
                lastPage = p;
            }

            if (IsHeadingBlock(block))
            {
                if (prevWasList)
                {
                    sb.AppendLine();
                    prevWasList = false;
                }
                int level = Math.Clamp((block.HeadingLevel ?? 2), 2, 4);
                sb.AppendLine($"{new string('#', level)} {text}");
                sb.AppendLine();
            }
            else if (string.Equals(block.Kind, "list-item", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(block.Kind, "list", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"- {text}");
                prevWasList = true;
            }
            else
            {
                if (prevWasList)
                {
                    sb.AppendLine();
                    prevWasList = false;
                }
                sb.AppendLine(text);
                sb.AppendLine();
            }
        }

        if (prevWasList)
            sb.AppendLine();

        if (bucket.Figures.Count > 0)
        {
            sb.AppendLine("## Figures");
            sb.AppendLine();
            foreach (var fig in bucket.Figures)
            {
                var label = !string.IsNullOrWhiteSpace(fig.Label)
                    ? fig.Label
                    : (!string.IsNullOrWhiteSpace(fig.FigureNumber) ? $"{FormatCategoryPrefix(fig.Category)} {fig.FigureNumber}" : fig.FigureId);
                var reviewTag = fig.NeedsReview ? " *(needsReview: proofread OCR/ligatures)*" : string.Empty;
                sb.AppendLine($"- **{label}** (p.{fig.PageNumber}, id: `{fig.FigureId}`){reviewTag}");
                if (!string.IsNullOrWhiteSpace(fig.ImagePath))
                    sb.AppendLine($"  - Image: `{fig.ImagePath}`");
                if (!string.IsNullOrWhiteSpace(fig.MarkdownPath))
                    sb.AppendLine($"  - Table Markdown: `{fig.MarkdownPath}`");
                if (!string.IsNullOrWhiteSpace(fig.CoordsPath))
                    sb.AppendLine($"  - Coordinates: `{fig.CoordsPath}`");
                if (!string.IsNullOrWhiteSpace(fig.VectorSvgPath))
                    sb.AppendLine($"  - Vector SVG: `{fig.VectorSvgPath}`");
                if (!string.IsNullOrWhiteSpace(fig.MasksPath))
                    sb.AppendLine($"  - Masks: `{fig.MasksPath}` ({fig.MaskCount} label box(es))");
                if (!string.IsNullOrWhiteSpace(fig.Caption))
                    sb.AppendLine($"  - Caption: {fig.Caption}");
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    public static string RenderIndexMarkdown(
        string docTitle,
        string sourcePdfName,
        string pattern,
        int pageCount,
        IReadOnlyList<UnpackedSectionItem> sections,
        int figureCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Unpacked Source Index — {docTitle}");
        sb.AppendLine();
        sb.AppendLine($"- **Source PDF**: `{sourcePdfName}` ({pageCount} page(s))");
        sb.AppendLine($"- **Pattern**: `{pattern}` | **Sections**: {sections.Count} | **Extracted Figures**: {figureCount}");
        sb.AppendLine();
        sb.AppendLine("| # | Section | Pages | ~Tokens | Figures | File |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- | :--- |");

        foreach (var s in sections)
        {
            var pages = s.PageStart == s.PageEnd ? $"p.{s.PageStart}" : $"pp.{s.PageStart}-{s.PageEnd}";
            var figCount = s.Figures?.Count ?? 0;
            var safeTitle = s.Title.Replace("|", "\\|", StringComparison.Ordinal);
            sb.AppendLine($"| {s.Index} | {safeTitle} | {pages} | {s.ApproximateTokens} | {figCount} | `{s.FilePath}` |");
        }

        sb.AppendLine();
        return sb.ToString();
    }

    public static int CountWords(string text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : WordSplitRegex.Matches(text).Count;

    public static bool TryParsePageFilter(string? rawPages, out HashSet<int>? pages, out string? error)
    {
        pages = null;
        error = null;
        if (string.IsNullOrWhiteSpace(rawPages))
            return true;

        var trimmed = rawPages.Trim();
        if (string.Equals(trimmed, "all", StringComparison.OrdinalIgnoreCase))
            return true;

        var set = new HashSet<int>();
        foreach (var part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int dash = part.IndexOf('-');
            if (dash >= 0)
            {
                if (!int.TryParse(part[..dash].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int start) ||
                    !int.TryParse(part[(dash + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int end) ||
                    start < 1 || end < start || end - start > 5000)
                {
                    error = $"Invalid page range '{part}' in '--pages {rawPages}'. Use e.g. '1-5', '2,4-6', or 'all'.";
                    return false;
                }
                for (int p = start; p <= end; p++)
                    set.Add(p);
            }
            else
            {
                if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int single) || single < 1)
                {
                    error = $"Invalid page number '{part}' in '--pages {rawPages}'. Use positive integers, ranges (1-5), or 'all'.";
                    return false;
                }
                set.Add(single);
            }
        }

        if (set.Count == 0)
        {
            error = $"No valid pages specified in '--pages {rawPages}'.";
            return false;
        }

        pages = set;
        return true;
    }

    private static void AttachFiguresToBuckets(List<SectionBucket> buckets, List<UnpackedFigureRef> figures)
    {
        foreach (var fig in figures.OrderBy(f => f.PageNumber).ThenBy(f => f.FigureId, StringComparer.Ordinal))
        {
            int p = Math.Max(1, fig.PageNumber);
            var covering = buckets.Where(b => b.PageStart <= p && p <= b.PageEnd).ToList();

            SectionBucket target;
            if (covering.Count == 1)
            {
                target = covering[0];
            }
            else if (covering.Count > 1)
            {
                target = PickBestMatchingBucket(covering, fig) ?? covering[0];
            }
            else
            {
                var preceding = buckets.LastOrDefault(b => b.PageEnd < p);
                target = preceding ?? buckets[0];
            }

            target.Figures.Add(fig);
        }
    }

    private static SectionBucket? PickBestMatchingBucket(List<SectionBucket> candidates, UnpackedFigureRef fig)
    {
        var captionText = $"{fig.Label} {fig.Caption}".Trim();
        if (string.IsNullOrWhiteSpace(captionText))
            return null;

        var capWords = captionText
            .Split([' ', '\t', ',', '.', ':', ';', '(', ')', '-', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (capWords.Count == 0)
            return null;

        SectionBucket? best = null;
        int bestScore = 0;
        foreach (var c in candidates)
        {
            var titleWords = c.Title
                .Split([' ', '\t', ',', '.', ':', ';', '(', ')', '-', '/'], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length >= 4);
            int score = titleWords.Count(w => capWords.Contains(w));
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }

        return bestScore > 0 ? best : null;
    }

    public static string FormatCategoryPrefix(string? category) =>
        (category ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "table" => "Table",
            "formula" or "equation" => "Equation",
            "callout" or "box" => "Box",
            _ => "Figure"
        };

    private static bool IsHeadingBlock(PdfTextBlockDto block) =>
        string.Equals(block.Kind, "heading", StringComparison.OrdinalIgnoreCase) ||
        block.HeadingLevel.HasValue;
}
