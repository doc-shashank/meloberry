using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Infrastructure.Pdf.Analysis;

/// <summary>
/// Extracts and groups vector PDF text spans inside a figure region into clean, semantic
/// diagram labels: folds subscripts/superscripts, merges words with a tight diagram-appropriate
/// horizontal gap, and applies conservative vertical multi-line grouping.
/// </summary>
internal static class DiagramLabelGrouper
{
    internal static List<DetectedTextLabel> DetectAndGroupLabels(
        IReadOnlyList<ParsedTextSpan> pageSpans,
        BoundingBox regionPts,
        double pageW,
        double pageH)
    {
        if (pageSpans.Count == 0)
            return [];

        // 1. Pre-filter to spans centered inside the figure region (with small margin)
        var regionSpans = new List<ParsedTextSpan>();
        foreach (var s in pageSpans)
        {
            if (string.IsNullOrWhiteSpace(s.Text))
                continue;

            double cx = s.X + s.Width * 0.5;
            double cy = s.Y + s.EffectiveHeight * 0.5;
            if (cx < regionPts.X - 4 || cx > regionPts.Right + 4 ||
                cy < regionPts.Y - 4 || cy > regionPts.Bottom + 4)
            {
                continue;
            }

            regionSpans.Add(s);
        }

        if (regionSpans.Count == 0)
            return [];

        // 2. Fold subscripts/superscripts & ligatures before horizontal merging
        var prefolded = PdfTextStructureExtractor.FoldScriptAndLigatureSpansBeforeMerge(regionSpans, pageW);

        // 3. Tight horizontal same-line merge (prevents bridging distinct labels like "Prothrombin" & "Thrombin")
        var mergedLines = MergeDiagramSpansOnSameLine(prefolded);

        // 4. Fold any remaining embedded subscript/superscript spans (e.g. "2" inside "Na+ and H O")
        mergedLines = FoldEmbeddedSubscripts(mergedLines);

        // 5. Filter to spans strictly inside regionPts and build line candidates
        var candidates = new List<VectorLabelGroup>(mergedLines.Count);
        foreach (var span in mergedLines)
        {
            var text = span.Text.Trim();
            if (text.Length == 0)
                continue;

            bool hasAlphaNum = text.Any(char.IsLetterOrDigit);
            if (!hasAlphaNum && text.Length <= 2)
                continue;

            double cx = span.X + span.Width * 0.5;
            double cy = span.Y + span.EffectiveHeight * 0.5;
            if (cx < regionPts.X - 2 || cx > regionPts.Right + 2 ||
                cy < regionPts.Y - 2 || cy > regionPts.Bottom + 2)
            {
                continue;
            }

            double bx = Math.Clamp(span.X, 0, Math.Max(0, pageW - 1));
            double by = Math.Clamp(span.Y, 0, Math.Max(0, pageH - 1));
            double bw = Math.Clamp(span.Width, 1, pageW - bx);
            double bh = Math.Clamp(span.EffectiveHeight, 1, pageH - by);
            var box = new BoundingBox(bx, by, bw, bh);
            var rotatedQuad = span.Quad is { } q && !q.IsAxisAligned() ? q.ToPoints() : null;

            candidates.Add(new VectorLabelGroup(
                box, box, text, span.FontSize, span.IsBold, span.IsItalic, 1, rotatedQuad));
        }

        if (candidates.Count == 0)
            return [];

        // 6. Conservative vertical multi-line grouping
        var grouped = GroupMultiLineLabels(candidates);

        return grouped
            .Select(g => new DetectedTextLabel(
                new BoundingBox(
                    Math.Round(g.GroupBox.X, 2),
                    Math.Round(g.GroupBox.Y, 2),
                    Math.Round(Math.Max(1.0, g.GroupBox.Width), 2),
                    Math.Round(Math.Max(1.0, g.GroupBox.Height), 2)),
                g.Text.Trim(),
                Math.Round(g.FontSize, 2),
                g.RotatedQuad))
            .OrderBy(l => Math.Round(l.BoundingBox.Y / 6.0))
            .ThenBy(l => l.BoundingBox.X)
            .ToList();
    }

    internal static List<ParsedTextSpan> MergeDiagramSpansOnSameLine(IReadOnlyList<ParsedTextSpan> rawSpans)
    {
        if (rawSpans.Count <= 1)
            return [.. rawSpans];

        var byY = rawSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .OrderBy(s => s.Y)
            .ThenBy(s => s.X)
            .ToList();

        var sorted = new List<ParsedTextSpan>(byY.Count);
        int idx = 0;
        while (idx < byY.Count)
        {
            int bandStart = idx;
            double bandAnchorY = byY[idx].Y;
            idx++;
            while (idx < byY.Count && Math.Abs(byY[idx].Y - bandAnchorY) <= 2.5)
                idx++;

            var band = byY.GetRange(bandStart, idx - bandStart);
            sorted.AddRange(band.OrderBy(s => Math.Round(s.X, 1)));
        }

        var merged = new List<ParsedTextSpan>(sorted.Count);
        foreach (var span in sorted)
        {
            if (merged.Count > 0)
            {
                var prev = merged[^1];
                double minH = Math.Min(prev.EffectiveHeight, span.EffectiveHeight);
                bool sameLine = Math.Abs(prev.Y - span.Y) <= Math.Max(2.5, minH * 0.45);
                double gap = span.X - (prev.X + prev.Width);
                double maxFont = Math.Max(prev.FontSize, span.FontSize);
                double allowedGap = Math.Min(4.5, Math.Max(2.2, maxFont * 0.48));
                bool styleCompatible = (prev.IsBold == span.IsBold && prev.IsItalic == span.IsItalic) || gap <= 2.0;

                if (sameLine && styleCompatible && gap >= -6.0 && gap <= allowedGap)
                {
                    string sep = (prev.Text.EndsWith(' ') || span.Text.StartsWith(' ') || gap < 1.35) ? "" : " ";
                    string combinedText = prev.Text + sep + span.Text;
                    double newX = Math.Min(prev.X, span.X);
                    double newY = Math.Min(prev.Y, span.Y);
                    double newRight = Math.Max(prev.Right, span.Right);
                    double newBottom = Math.Max(prev.Bottom, span.Bottom);
                    PdfQuad? mergedQuad = null;
                    if (prev.Quad is not null && span.Quad is not null &&
                        prev.Quad.IsAxisAligned() && span.Quad.IsAxisAligned())
                    {
                        mergedQuad = new PdfQuad(
                            new PdfPoint(newX, newBottom),
                            new PdfPoint(newRight, newBottom),
                            new PdfPoint(newRight, newY),
                            new PdfPoint(newX, newY));
                    }

                    merged[^1] = new ParsedTextSpan(
                        X: newX,
                        Y: newY,
                        Width: Math.Max(1.0, newRight - newX),
                        FontSize: maxFont,
                        Text: combinedText,
                        Height: Math.Max(1.0, newBottom - newY),
                        Quad: mergedQuad,
                        FontName: prev.FontName ?? span.FontName,
                        IsBold: prev.IsBold || span.IsBold,
                        IsItalic: prev.IsItalic && span.IsItalic);
                    continue;
                }
            }

            merged.Add(span);
        }

        return merged;
    }

    private static List<ParsedTextSpan> FoldEmbeddedSubscripts(List<ParsedTextSpan> spans)
    {
        if (spans.Count <= 1)
            return spans;

        var absorbed = new bool[spans.Count];
        var result = new List<ParsedTextSpan>(spans);

        for (int i = 0; i < result.Count; i++)
        {
            if (absorbed[i]) continue;
            var sub = result[i];
            string subText = sub.Text.Trim();
            if (subText.Length == 0 || subText.Length > 3)
                continue;

            int hostIdx = -1;
            for (int j = 0; j < result.Count; j++)
            {
                if (i == j || absorbed[j]) continue;
                var host = result[j];
                if (host.Text.Trim().Length <= subText.Length) continue;
                if (sub.FontSize > host.FontSize * 0.90) continue;

                bool horizInside = sub.X >= host.X - 2.0 && sub.Right <= host.Right + 4.0;
                bool vertNear = sub.Y >= host.Y - host.EffectiveHeight * 0.45 &&
                                sub.Bottom <= host.Bottom + host.EffectiveHeight * 0.60;
                if (horizInside && vertNear)
                {
                    hostIdx = j;
                    break;
                }
            }

            if (hostIdx >= 0)
            {
                var host = result[hostIdx];
                double newX = Math.Min(host.X, sub.X);
                double newY = Math.Min(host.Y, sub.Y);
                double newRight = Math.Max(host.Right, sub.Right);
                double newBottom = Math.Max(host.Bottom, sub.Bottom);
                string newText = InsertSubscriptIntoHostText(host, sub);
                result[hostIdx] = host with
                {
                    X = newX,
                    Y = newY,
                    Width = Math.Max(1.0, newRight - newX),
                    Height = Math.Max(1.0, newBottom - newY),
                    Text = newText
                };
                absorbed[i] = true;
            }
        }

        var filtered = new List<ParsedTextSpan>(result.Count);
        for (int i = 0; i < result.Count; i++)
        {
            if (!absorbed[i])
                filtered.Add(result[i]);
        }
        return filtered;
    }

    private static string InsertSubscriptIntoHostText(ParsedTextSpan host, ParsedTextSpan sub)
    {
        string hostText = host.Text;
        string subText = sub.Text.Trim();
        if (sub.X >= host.Right - 2.0)
            return hostText.TrimEnd() + subText;

        // If host has an internal gap (e.g. "Na+ and H O" with "2" between H and O), splice at proportional character offset
        double relX = Math.Clamp((sub.X - host.X) / Math.Max(1.0, host.Width), 0.0, 1.0);
        int approxIdx = Math.Clamp((int)Math.Round(relX * hostText.Length), 0, hostText.Length);
        int bestSpace = -1;
        int bestDist = int.MaxValue;
        for (int k = 0; k < hostText.Length; k++)
        {
            if (hostText[k] == ' ')
            {
                int d = Math.Abs(k - approxIdx);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestSpace = k;
                }
            }
        }

        if (bestSpace >= 0 && bestDist <= 3)
            return hostText[..bestSpace] + subText + hostText[(bestSpace + 1)..];

        return hostText.TrimEnd() + subText;
    }

    private static List<VectorLabelGroup> GroupMultiLineLabels(List<VectorLabelGroup> lines)
    {
        var ordered = lines
            .OrderBy(l => l.GroupBox.Y)
            .ThenBy(l => l.GroupBox.X)
            .ToList();

        var groups = new List<VectorLabelGroup>(ordered.Count);

        foreach (var next in ordered)
        {
            if (next.RotatedQuad is not null)
            {
                groups.Add(next);
                continue;
            }

            int bestIdx = -1;
            double bestScore = double.MaxValue;

            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i];
                if (g.RotatedQuad is not null)
                    continue;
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

                string joined = JoinWrappedLines(g.Text, next.Text);
                groups[bestIdx] = g with
                {
                    GroupBox = union,
                    LastLineBox = next.LastLineBox,
                    Text = joined,
                    LineCount = g.LineCount + 1
                };
            }
            else
            {
                groups.Add(next);
            }
        }

        return groups;
    }

    private static bool CanMergeVertically(VectorLabelGroup group, VectorLabelGroup next, out double score)
    {
        score = double.MaxValue;
        if (group.LineCount >= 4)
            return false;

        // Style and font-size compatibility
        if (group.IsBold != next.IsBold || group.IsItalic != next.IsItalic)
            return false;

        double avgFont = (group.FontSize + next.FontSize) * 0.5;
        if (Math.Abs(group.FontSize - next.FontSize) > Math.Max(1.0, avgFont * 0.18))
            return false;

        var prev = group.LastLineBox;
        var cur = next.LastLineBox;
        double vGap = cur.Y - prev.Bottom;
        if (vGap < -1.5 || vGap > Math.Max(5.0, avgFont * 0.90))
            return false;

        // Horizontal alignment and overlap
        double overlapLeft = Math.Max(group.GroupBox.X, cur.X);
        double overlapRight = Math.Min(group.GroupBox.Right, cur.Right);
        double overlapW = Math.Max(0.0, overlapRight - overlapLeft);
        double minW = Math.Min(group.GroupBox.Width, cur.Width);
        double maxW = Math.Max(group.GroupBox.Width, cur.Width);
        double overlapRatio = overlapW / Math.Max(1.0, minW);

        double leftDiff = Math.Abs(prev.X - cur.X);
        double rightDiff = Math.Abs(prev.Right - cur.Right);
        double centerDiff = Math.Abs((prev.X + prev.Width * 0.5) - (cur.X + cur.Width * 0.5));

        bool aligned = overlapRatio >= 0.25 &&
                       (leftDiff <= 5.0 || rightDiff <= 5.0 || centerDiff <= Math.Max(8.0, maxW * 0.22));
        if (!aligned)
            return false;

        // Semantic continuation guard (keeps stacked standalone items like "Hypercholesterolemia" / "Inflammation"
        // or "TFPI" / "Thrombomodulin" / "Protein C" separate while merging true multi-line labels)
        if (!OcrLabelGrouper.IsSemanticContinuation(group.Text, next.Text))
            return false;

        score = Math.Abs(vGap) + centerDiff * 0.25;
        return true;
    }

    private static string JoinWrappedLines(string prev, string next)
    {
        string a = prev.TrimEnd();
        string b = next.TrimStart();
        if (a.EndsWith('-') && a.Length >= 2 && char.IsLetter(a[^2]) && b.Length > 0 && char.IsLower(b[0]))
            return a[..^1] + b;
        return $"{a} {b}";
    }

    private sealed record VectorLabelGroup(
        BoundingBox GroupBox,
        BoundingBox LastLineBox,
        string Text,
        double FontSize,
        bool IsBold,
        bool IsItalic,
        int LineCount,
        IReadOnlyList<PdfPoint>? RotatedQuad);
}
