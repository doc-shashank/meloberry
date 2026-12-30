using System.Text.RegularExpressions;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Application.Pdf.Analysis;

/// <summary>
/// Pure-logic helper that clusters OCR words into phrase-level and conservative multi-line
/// diagram labels, with exact padded-crop coordinate mapping and panel-marker detection.
/// </summary>
public static partial class OcrLabelGrouper
{
    /// <summary>
    /// Returns true when the detected vector labels are empty or consist solely of
    /// trivial single-character panel markers (e.g. "A", "B", "(A)", "1"), indicating
    /// that diagram labels are likely rasterized and OCR fallback should run.
    /// </summary>
    public static bool IsTrivialPanelMarkerSet(IReadOnlyList<DetectedTextLabel>? labels)
    {
        if (labels is null || labels.Count == 0)
            return true;

        if (labels.Count > 6)
            return false;

        foreach (var label in labels)
        {
            string t = (label.Text ?? string.Empty).Trim();
            if (t.Length == 0)
                continue;
            if (!PanelMarkerRegex().IsMatch(t))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Computes the exact page-clamped PDF-point bounds rendered by <c>RenderRegionAsync</c>
    /// for a given region, DPI, and pixel padding, preventing coordinate drift when mapping
    /// OCR pixel coordinates back into PDF points.
    /// </summary>
    public static BoundingBox ComputeRenderedCropBoxPts(
        BoundingBox regionPts,
        PdfPageInfo page,
        int dpi,
        int paddingPx)
    {
        double padPts = paddingPx > 0 ? paddingPx * 72.0 / Math.Max(72, dpi) : 0.0;
        double left = Math.Clamp(regionPts.X - padPts, 0.0, Math.Max(0.0, page.WidthPts - 0.5));
        double top = Math.Clamp(regionPts.Y - padPts, 0.0, Math.Max(0.0, page.HeightPts - 0.5));
        double right = Math.Clamp(regionPts.Right + padPts, left + 0.5, page.WidthPts);
        double bottom = Math.Clamp(regionPts.Bottom + padPts, top + 0.5, page.HeightPts);
        return new BoundingBox(left, top, Math.Max(0.5, right - left), Math.Max(0.5, bottom - top));
    }

    /// <summary>
    /// Clusters <see cref="PdfOcrResult"/> words horizontally within each line (splitting across
    /// wide gaps between distinct labels) and conservatively merges tightly stacked multi-line
    /// labels, mapping pixel coordinates into PDF points via <paramref name="renderedCropBoxPts"/>.
    /// </summary>
    public static List<DetectedTextLabel> GroupOcrWordsIntoLabels(
        PdfOcrResult ocrResult,
        BoundingBox renderedCropBoxPts,
        int bitmapWidth,
        int bitmapHeight)
    {
        if (ocrResult.Lines.Count == 0 || bitmapWidth <= 0 || bitmapHeight <= 0)
            return [];

        double sx = renderedCropBoxPts.Width / Math.Max(1.0, bitmapWidth);
        double sy = renderedCropBoxPts.Height / Math.Max(1.0, bitmapHeight);

        var lineClusters = new List<LabelCluster>();

        foreach (var line in ocrResult.Lines)
        {
            var words = line.Words
                .Where(w => !string.IsNullOrWhiteSpace(w.Text))
                .OrderBy(w => w.PixelBounds.X)
                .ToList();

            if (words.Count == 0)
                continue;

            var currentWords = new List<PdfOcrWord> { words[0] };
            for (int i = 1; i < words.Count; i++)
            {
                var prev = currentWords[^1];
                var cur = words[i];
                double avgH = (prev.PixelBounds.Height + cur.PixelBounds.Height) * 0.5;
                double gapPx = cur.PixelBounds.X - prev.PixelBounds.Right;
                double prevCenterY = prev.PixelBounds.Y + prev.PixelBounds.Height * 0.5;
                double curCenterY = cur.PixelBounds.Y + cur.PixelBounds.Height * 0.5;
                double maxHorizontalGapPx = Math.Max(avgH * 0.78, 5.0);

                bool sameCluster = gapPx <= maxHorizontalGapPx &&
                                   gapPx >= -Math.Max(4.0, avgH * 0.35) &&
                                   Math.Abs(curCenterY - prevCenterY) <= Math.Max(4.0, avgH * 0.65);

                if (sameCluster)
                {
                    currentWords.Add(cur);
                }
                else
                {
                    AddCluster(lineClusters, currentWords, renderedCropBoxPts, sx, sy);
                    currentWords.Clear();
                    currentWords.Add(cur);
                }
            }

            AddCluster(lineClusters, currentWords, renderedCropBoxPts, sx, sy);
        }

        if (lineClusters.Count == 0)
            return [];

        var merged = GroupMultiLineClusters(lineClusters);
        var results = new List<DetectedTextLabel>(merged.Count);
        foreach (var g in merged)
        {
            string text = g.Text.Trim();
            if (text.Length == 0)
                continue;
            bool hasAlphaNum = text.Any(char.IsLetterOrDigit);
            if (!hasAlphaNum && text.Length <= 2)
                continue;

            var box = new BoundingBox(
                Math.Round(g.GroupBox.X, 2),
                Math.Round(g.GroupBox.Y, 2),
                Math.Round(Math.Max(1.0, g.GroupBox.Width), 2),
                Math.Round(Math.Max(1.0, g.GroupBox.Height), 2));

            results.Add(new DetectedTextLabel(
                box,
                text,
                Math.Round(Math.Max(6.0, g.AverageLineHeightPts * 0.85), 2)));
        }

        return results;
    }

    private static void AddCluster(
        List<LabelCluster> dest,
        List<PdfOcrWord> words,
        BoundingBox cropBoxPts,
        double sx,
        double sy)
    {
        if (words.Count == 0)
            return;

        double minX = words.Min(w => w.PixelBounds.X);
        double minY = words.Min(w => w.PixelBounds.Y);
        double maxX = words.Max(w => w.PixelBounds.Right);
        double maxY = words.Max(w => w.PixelBounds.Bottom);

        string text = string.Join(" ", words.Select(w => w.Text.Trim()).Where(t => t.Length > 0));
        if (string.IsNullOrWhiteSpace(text))
            return;

        var boxPts = new BoundingBox(
            cropBoxPts.X + minX * sx,
            cropBoxPts.Y + minY * sy,
            Math.Max(1.0, (maxX - minX) * sx),
            Math.Max(1.0, (maxY - minY) * sy));

        dest.Add(new LabelCluster(boxPts, boxPts, text, boxPts.Height, 1));
    }

    private static List<LabelCluster> GroupMultiLineClusters(List<LabelCluster> clusters)
    {
        var ordered = clusters
            .OrderBy(c => c.GroupBox.Y)
            .ThenBy(c => c.GroupBox.X)
            .ToList();

        var groups = new List<LabelCluster>(ordered.Count);

        foreach (var next in ordered)
        {
            int bestIdx = -1;
            double bestScore = double.MaxValue;

            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (!CanMergeVertically(g, next, out double score))
                    continue;

                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                var g = groups[bestIdx];
                double x0 = Math.Min(g.GroupBox.X, next.GroupBox.X);
                double y0 = Math.Min(g.GroupBox.Y, next.GroupBox.Y);
                double x1 = Math.Max(g.GroupBox.Right, next.GroupBox.Right);
                double y1 = Math.Max(g.GroupBox.Bottom, next.GroupBox.Bottom);
                var union = new BoundingBox(x0, y0, Math.Max(1.0, x1 - x0), Math.Max(1.0, y1 - y0));

                string joined = JoinWrappedLabelLines(g.Text, next.Text);
                double avgH = (g.AverageLineHeightPts * g.LineCount + next.AverageLineHeightPts) / (g.LineCount + 1);
                groups[bestIdx] = new LabelCluster(union, next.LastLineBox, joined, avgH, g.LineCount + 1);
            }
            else
            {
                groups.Add(next);
            }
        }

        return groups;
    }

    private static bool CanMergeVertically(LabelCluster group, LabelCluster next, out double score)
    {
        score = double.MaxValue;

        var prev = group.LastLineBox;
        var cur = next.LastLineBox;
        double avgH = (group.AverageLineHeightPts + next.AverageLineHeightPts) * 0.5;
        if (avgH <= 0.5)
            return false;

        // Similar line height (avoid merging headings with much smaller footnotes/captions)
        double minH = Math.Min(group.AverageLineHeightPts, next.AverageLineHeightPts);
        double maxH = Math.Max(group.AverageLineHeightPts, next.AverageLineHeightPts);
        if (minH / maxH < 0.72)
            return false;

        double vGap = cur.Y - prev.Bottom;
        if (vGap < -avgH * 0.25 || vGap > avgH * 0.70)
            return false;

        // Horizontal overlap and alignment check
        double overlapLeft = Math.Max(group.GroupBox.X, cur.X);
        double overlapRight = Math.Min(group.GroupBox.Right, cur.Right);
        double overlapW = Math.Max(0.0, overlapRight - overlapLeft);
        double minW = Math.Min(group.GroupBox.Width, cur.Width);
        double maxW = Math.Max(group.GroupBox.Width, cur.Width);
        double overlapRatio = overlapW / Math.Max(1.0, minW);

        double leftDiff = Math.Abs(prev.X - cur.X);
        double rightDiff = Math.Abs(prev.Right - cur.Right);
        double centerDiff = Math.Abs((prev.X + prev.Width * 0.5) - (cur.X + cur.Width * 0.5));

        bool aligned = overlapRatio >= 0.35 &&
                       (leftDiff <= Math.Max(5.0, avgH * 0.7) ||
                        rightDiff <= Math.Max(5.0, avgH * 0.7) ||
                        centerDiff <= Math.Max(8.0, maxW * 0.24));

        if (!aligned)
            return false;

        // Semantic continuation guard: merges true multi-line labels while keeping stacked standalone nouns separate
        if (!IsSemanticContinuation(group.Text, next.Text))
            return false;

        // Limit runaway paragraph merging (keep diagram labels compact)
        if (group.LineCount >= 4)
            return false;

        score = Math.Abs(vGap) + centerDiff * 0.25;
        return true;
    }

    /// <summary>
    /// Returns true when <paramref name="nextText"/> is linguistically a continuation of
    /// <paramref name="prevText"/> (lowercase start, both ALL-CAPS, unclosed parenthesis,
    /// trailing punctuation/connector word) rather than a new standalone stacked item.
    /// </summary>
    public static bool IsSemanticContinuation(string prevText, string nextText)
    {
        string prev = prevText.Trim();
        string next = nextText.Trim();
        if (prev.Length == 0 || next.Length == 0)
            return false;

        if (next.StartsWith('•') || next.StartsWith('·') || next.StartsWith('▪') || next.StartsWith("- ", StringComparison.Ordinal))
            return false;

        if (next.StartsWith('(') && !HasUnclosedParen(prev))
            return false;

        if (HasUnclosedParen(prev))
            return true;

        char firstAlpha = next.FirstOrDefault(char.IsLetter);
        if (firstAlpha != default && char.IsLower(firstAlpha))
            return true;

        if (IsAllCapsLabel(prev) && IsAllCapsLabel(next))
            return true;

        if (prev.EndsWith(',') || prev.EndsWith(':') || prev.EndsWith('-') || prev.EndsWith('/'))
            return true;

        // Trailing English prepositions/conjunctions/articles indicate wrapped phrase
        int lastSpace = prev.LastIndexOf(' ');
        string lastWord = (lastSpace >= 0 ? prev[(lastSpace + 1)..] : prev).ToLowerInvariant();
        if (lastWord is "of" or "the" or "and" or "or" or "in" or "to" or "by" or "for" or "with" or "via" or "from" or "on" or "at" or "a" or "an")
            return true;

        return false;
    }

    private static bool IsAllCapsLabel(string text)
    {
        int letters = 0;
        int uppers = 0;
        foreach (char ch in text)
        {
            if (char.IsLetter(ch))
            {
                letters++;
                if (char.IsUpper(ch)) uppers++;
            }
        }
        return letters >= 2 && uppers == letters;
    }

    private static bool HasUnclosedParen(string text)
    {
        int depth = 0;
        foreach (char ch in text)
        {
            if (ch == '(') depth++;
            else if (ch == ')' && depth > 0) depth--;
        }
        return depth > 0;
    }

    private static string JoinWrappedLabelLines(string prev, string next)
    {
        string a = prev.TrimEnd();
        string b = next.TrimStart();
        if (a.EndsWith('-') && a.Length >= 2 && char.IsLetter(a[^2]) && b.Length > 0 && char.IsLower(b[0]))
            return a[..^1] + b;
        return $"{a} {b}";
    }

    private sealed record LabelCluster(
        BoundingBox GroupBox,
        BoundingBox LastLineBox,
        string Text,
        double AverageLineHeightPts,
        int LineCount);

    [GeneratedRegex(@"^(?:\([A-Za-z0-9]\)|[A-Za-z0-9][\.\)]?)$", RegexOptions.Compiled)]
    private static partial Regex PanelMarkerRegex();
}
