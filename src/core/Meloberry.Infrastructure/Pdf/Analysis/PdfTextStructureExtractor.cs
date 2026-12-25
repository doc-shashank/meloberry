using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.Pdf.Analysis;

/// <summary>
/// Extracts structured headings (H1-H4), paragraphs, list items, and captions in reading order
/// from parsed PDF page scenes, excluding figure-interior diagram labels and repeated running headers/footers.
/// </summary>
public sealed partial class PdfTextStructureExtractor(
    HybridOnnxPdfIngestionEngine pdfEngine,
    IPdfPageRenderer? pageRenderer = null,
    IPdfOcrEngine? ocrEngine = null) : IPdfTextExtractor
{
    public async Task<Result<ExtractedTextDocument>> ExtractTextAsync(
        string pdfPath,
        string? documentId,
        IReadOnlyList<DocumentFigure>? knownFigures,
        DocumentTextExtractionOptions options,
        CancellationToken cancellationToken = default)
    {
        var scenesRes = await pdfEngine.GetOrParsePageScenesAsync(pdfPath, options.Pages, cancellationToken);
        if (!scenesRes.IsSuccess) return scenesRes.Error!;

        var (totalPages, scenes) = scenesRes.Value;
        var figuresByPage = knownFigures is { Count: > 0 }
            ? knownFigures.GroupBy(f => f.PageNumber).ToDictionary(g => g.Key, g => g.ToList())
            : new Dictionary<int, List<DocumentFigure>>();

        var pageLineSets = new List<(ParsedPageScene Scene, List<ParsedTextSpan> Lines)>(scenes.Count);
        var headerFooterFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var bodyFontSamples = new List<double>();

        IPdfRenderSession? ocrRenderSession = null;
        try
        {
        foreach (var rawScene in scenes)
        {
            var scene = rawScene;
            int nativeCharCount = scene.TextSpans.Sum(s => s.Text?.Trim().Length ?? 0);
            if (nativeCharCount < 15 && pageRenderer is not null && ocrEngine is { IsAvailable: true })
            {
                if (ocrRenderSession is null)
                {
                    var sRes = await pageRenderer.OpenSessionAsync(pdfPath, cancellationToken);
                    if (sRes.IsSuccess) ocrRenderSession = sRes.Value;
                }
                if (ocrRenderSession is not null)
                {
                    var bmpRes = await ocrRenderSession.RenderPageAsync(scene.PageInfo.PageNumber, dpi: 150, cancellationToken);
                    if (bmpRes.IsSuccess)
                    {
                        var ocrRes = await ocrEngine.RecognizeBitmapAsync(bmpRes.Value, cancellationToken);
                        if (ocrRes.IsSuccess && ocrRes.Value.Lines.Count > 0)
                        {
                            double sx = scene.PageInfo.WidthPts / Math.Max(1.0, bmpRes.Value.Width);
                            double sy = scene.PageInfo.HeightPts / Math.Max(1.0, bmpRes.Value.Height);
                            var ocrSpans = ocrRes.Value.Lines
                                .Select(l => new ParsedTextSpan(
                                    X: l.PixelBounds.X * sx,
                                    Y: l.PixelBounds.Y * sy,
                                    Width: Math.Max(1.0, l.PixelBounds.Width * sx),
                                    FontSize: Math.Max(7.0, l.PixelBounds.Height * sy * 0.85),
                                    Text: l.Text,
                                    Height: Math.Max(1.0, l.PixelBounds.Height * sy)))
                                .ToList();
                            scene = scene with { TextSpans = ocrSpans };
                        }
                    }
                }
            }

            var prefolded = FoldScriptAndLigatureSpansBeforeMerge(scene.TextSpans, scene.PageInfo.WidthPts);
            var merged = PageFigureDetector.MergeTextSpansOnSameLine(prefolded, maxGapPts: 14.0);
            var lines = new List<ParsedTextSpan>(merged.Count);
            figuresByPage.TryGetValue(scene.PageInfo.PageNumber, out var pageFigs);

            foreach (var span in merged)
            {
                string trimmed = span.Text.Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;

                // Exclude diagram-interior labels inside known figure artwork bounds
                if (pageFigs is not null && IsInsideAnyFigureArtwork(span, pageFigs))
                    continue;

                lines.Add(span);

                bool inEdgeBand = span.Y <= 52.0 || span.Bottom >= scene.PageInfo.HeightPts - 46.0;
                if (inEdgeBand)
                {
                    string normKey = NormalizeHeaderKey(trimmed);
                    if (!string.IsNullOrEmpty(normKey))
                        headerFooterFreq[normKey] = headerFooterFreq.GetValueOrDefault(normKey) + 1;
                }
                else if (trimmed.Length >= 20)
                {
                    bodyFontSamples.Add(Math.Round(span.FontSize, 1));
                }
            }

            pageLineSets.Add((scene, lines));
        }
        }
        finally
        {
            if (ocrRenderSession is not null)
                await ocrRenderSession.DisposeAsync();
        }

        double bodyMedianFont = ComputeMedian(bodyFontSamples, fallback: 10.5);
        var blocks = new List<DocumentTextBlock>();
        int blockIdx = 1;

        foreach (var (scene, rawLines) in pageLineSets)
        {
            double pageW = scene.PageInfo.WidthPts;
            double pageH = scene.PageInfo.HeightPts;
            var pageBlocks = new List<DocumentTextBlock>();

            if (rawLines.Count > 0)
            {
                var lines = PreprocessPageSpans(rawLines, bodyMedianFont, pageW);
                var orderedLines = OrderLinesInReadingOrder(lines, pageW);
                double modalLineGap = ComputeModalLineGap(orderedLines, pageW);

                var currentGroup = new List<ParsedTextSpan>();
                bool currentIsHeaderFooter = false;

                void FlushGroup()
                {
                    if (currentGroup.Count == 0) return;

                    string joined = JoinGroupLines(currentGroup, options.DeHyphenate, options.NormalizeLigatures);
                    if (!string.IsNullOrWhiteSpace(joined))
                    {
                        double minX = currentGroup.Min(s => s.X);
                        double minY = currentGroup.Min(s => s.Y);
                        double maxX = currentGroup.Max(s => s.Right);
                        double maxY = currentGroup.Max(s => s.Bottom);
                        var box = new BoundingBox(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)).ClampToPage(pageW, pageH);
                        double avgFont = Math.Round(currentGroup.Average(s => s.FontSize), 2);
                        bool isBold = currentGroup.Count(s => s.IsBold) * 2 >= currentGroup.Count;
                        bool isItalic = currentGroup.Count(s => s.IsItalic) * 2 >= currentGroup.Count;

                        var (kind, headingLevel) = ClassifyBlock(joined, currentGroup.Count, avgFont, isBold, bodyMedianFont, currentIsHeaderFooter);
                        if (kind == TextBlockKind.HeaderFooter && options.ExcludeHeadersFooters)
                        {
                            currentGroup.Clear();
                            return;
                        }
                        if (kind == TextBlockKind.Caption && !options.IncludeCaptions)
                        {
                            currentGroup.Clear();
                            return;
                        }

                        pageBlocks.Add(new DocumentTextBlock(
                            blockIdx++,
                            scene.PageInfo.PageNumber,
                            kind,
                            headingLevel,
                            joined,
                            box,
                            avgFont,
                            isBold,
                            isItalic));
                    }

                    currentGroup.Clear();
                }

                foreach (var line in orderedLines)
                {
                    bool isEdgeHf = IsHeaderOrFooterLine(line, pageH, headerFooterFreq, pageLineSets.Count);
                    if (currentGroup.Count == 0)
                    {
                        currentGroup.Add(line);
                        currentIsHeaderFooter = isEdgeHf;
                        continue;
                    }

                    var prev = currentGroup[^1];
                    if (ShouldStartNewBlock(prev, line, currentIsHeaderFooter, isEdgeHf, pageW, bodyMedianFont, modalLineGap))
                    {
                        FlushGroup();
                        currentGroup.Add(line);
                        currentIsHeaderFooter = isEdgeHf;
                    }
                    else
                    {
                        currentGroup.Add(line);
                    }
                }

                FlushGroup();
            }

            // Reconstruct known Table & text-rich Box figures on this page and insert them into pageBlocks in column-aware reading order
            if (figuresByPage.TryGetValue(scene.PageInfo.PageNumber, out var pageFigsOnPage))
            {
                if (options.IncludeTables)
                {
                    var tableFigs = pageFigsOnPage
                        .Where(f => f.Category == FigureCategory.Table)
                        .OrderBy(f => f.BoundingBox.Y)
                        .ThenBy(f => f.BoundingBox.X)
                        .ToList();

                    foreach (var tf in tableFigs)
                    {
                        var table = PdfTableStructureExtractor.ReconstructFromScene(scene, tf.BoundingBox, tf.Id, tf.Caption, tf.FigureNumber);
                        string md = table.ToMarkdown(includeCaption: options.IncludeCaptions);
                        if (!string.IsNullOrWhiteSpace(md))
                        {
                            var tblBlock = new DocumentTextBlock(
                                blockIdx++,
                                scene.PageInfo.PageNumber,
                                TextBlockKind.Table,
                                null,
                                md,
                                tf.BoundingBox,
                                bodyMedianFont,
                                IsBold: false,
                                IsItalic: false);
                            InsertIntoPageBlocksInReadingOrder(pageBlocks, tblBlock, pageW);
                        }
                    }
                }

                var calloutBoxes = pageFigsOnPage
                    .Where(f => f.Category != FigureCategory.Table && IsTextCalloutBox(scene, f))
                    .OrderBy(f => f.BoundingBox.Y)
                    .ThenBy(f => f.BoundingBox.X)
                    .ToList();

                foreach (var bf in calloutBoxes)
                {
                    string boxMd = ExtractBoxMarkdown(scene, bf, options.DeHyphenate, options.NormalizeLigatures, bodyMedianFont);
                    if (!string.IsNullOrWhiteSpace(boxMd))
                    {
                        var boxBlock = new DocumentTextBlock(
                            blockIdx++,
                            scene.PageInfo.PageNumber,
                            TextBlockKind.Paragraph,
                            null,
                            boxMd,
                            bf.BoundingBox,
                            bodyMedianFont,
                            IsBold: false,
                            IsItalic: false);
                        InsertIntoPageBlocksInReadingOrder(pageBlocks, boxBlock, pageW);
                    }
                }
            }

            blocks.AddRange(pageBlocks);
        }

        // Preserve per-page column-aware reading order without scrambling two-column pages by global Y
        var orderedBlocks = blocks
            .Select((b, idx) => b with { Index = idx + 1 })
            .ToList();

        return new ExtractedTextDocument(documentId, pdfPath, totalPages, orderedBlocks, FromCache: false);
    }

    internal static bool IsTextCalloutBox(ParsedPageScene scene, DocumentFigure fig)
    {
        if (fig.Category == FigureCategory.Box)
            return true;

        if (fig.Category is not (FigureCategory.Diagram or FigureCategory.Figure))
            return false;

        var b = fig.BoundingBox;
        // Skip figures that contain embedded raster images (photomicrographs, diagrams with bitmaps)
        foreach (var img in scene.ImagePlacements)
        {
            double interLeft = Math.Max(b.X, img.Box.X);
            double interTop = Math.Max(b.Y, img.Box.Y);
            double interRight = Math.Min(b.Right, img.Box.Right);
            double interBottom = Math.Min(b.Bottom, img.Box.Bottom);
            if (interRight > interLeft + 4 && interBottom > interTop + 4)
            {
                double interArea = (interRight - interLeft) * (interBottom - interTop);
                double figArea = Math.Max(1.0, b.Width * b.Height);
                if (interArea / figArea >= 0.08)
                    return false;
            }
        }

        int wordCount = 0;
        int lineCount = 0;
        foreach (var span in scene.TextSpans)
        {
            if (string.IsNullOrWhiteSpace(span.Text)) continue;
            double cx = span.X + span.Width * 0.5;
            double cy = span.Y + span.EffectiveHeight * 0.5;
            if (cx >= b.X - 2 && cx <= b.Right + 2 && cy >= b.Y - 2 && cy <= b.Bottom + 2)
            {
                lineCount++;
                wordCount += span.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            }
        }

        return wordCount >= 40 && lineCount >= 5;
    }

    internal static string ExtractBoxMarkdown(
        ParsedPageScene scene,
        DocumentFigure fig,
        bool deHyphenate,
        bool normalizeLigatures,
        double bodyMedianFont)
    {
        var b = fig.BoundingBox;
        var insideSpans = scene.TextSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .Where(s =>
            {
                double cx = s.X + s.Width * 0.5;
                double cy = s.Y + s.EffectiveHeight * 0.5;
                return cx >= b.X - 2 && cx <= b.Right + 2 && cy >= b.Y - 2 && cy <= b.Bottom + 2;
            })
            .ToList();

        if (insideSpans.Count == 0)
            return string.Empty;

        var boxFontSamples = insideSpans
            .Where(s => s.Text.Trim().Length >= 10)
            .Select(s => Math.Round(s.FontSize, 1))
            .ToList();
        double boxMedianFont = ComputeMedian(boxFontSamples, fallback: bodyMedianFont > 0 ? bodyMedianFont : 9.5);

        // Merge same-line spans inside box, snap hanging bullets, and fold inline scripts
        var merged = PageFigureDetector.MergeTextSpansOnSameLine(insideSpans, maxGapPts: 14.0);
        var prepped = PreprocessPageSpans(merged, boxMedianFont, b.Width + b.X * 2);
        var ordered = OrderBoxLines(prepped, b);
        double modalGap = ComputeModalLineGap(ordered, b.Width + b.X * 2);

        var paragraphs = new List<(bool IsListItem, bool IsHeading, string Text)>();
        var group = new List<ParsedTextSpan>();

        void FlushBoxGroup()
        {
            if (group.Count == 0) return;
            string joined = JoinGroupLines(group, deHyphenate, normalizeLigatures);
            if (!string.IsNullOrWhiteSpace(joined))
            {
                bool isList = ListItemPrefixRegex().IsMatch(joined);
                bool isBold = group.Count(s => s.IsBold) * 2 >= group.Count;
                double avgFont = group.Average(s => s.FontSize);
                bool isHeading = !isList && group.Count <= 2 && joined.Length <= 100 && !joined.EndsWith('.') &&
                                 (isBold || avgFont >= boxMedianFont * 1.12);
                if (isList && joined.Length >= 2 && joined[0] is '•' or '◦' or '▪' or '▫' or '‣' or '●' or '○' or '■' or '□')
                    joined = joined[1..].TrimStart();
                paragraphs.Add((isList, isHeading, joined));
            }
            group.Clear();
        }

        foreach (var line in ordered)
        {
            if (group.Count == 0)
            {
                group.Add(line);
                continue;
            }
            var prev = group[^1];
            double vGap = line.Y - prev.Bottom;
            double lineH = Math.Max(prev.EffectiveHeight, line.EffectiveHeight);
            bool split = line.Y < prev.Y - 4.0 ||
                         vGap > Math.Max(modalGap * 1.45, lineH * 0.45) ||
                         Math.Abs(line.FontSize - prev.FontSize) >= 1.2 ||
                         (prev.IsBold != line.IsBold && prev.Text.Trim().Length <= 60 && !prev.Text.TrimEnd().EndsWith(',')) ||
                         ListItemPrefixRegex().IsMatch(line.Text.TrimStart());
            if (split)
            {
                FlushBoxGroup();
                group.Add(line);
            }
            else
            {
                group.Add(line);
            }
        }
        FlushBoxGroup();

        if (paragraphs.Count == 0)
            return string.Empty;

        string boxTag = !string.IsNullOrWhiteSpace(fig.Label)
            ? fig.Label.Trim()
            : (!string.IsNullOrWhiteSpace(fig.FigureNumber) ? $"Box {fig.FigureNumber}" : $"Box p{fig.PageNumber}.{fig.PageFigureIndex}");

        var sb = new StringBuilder();
        sb.Append("> **[").Append(boxTag).AppendLine("]**");
        foreach (var (isList, isHeading, text) in paragraphs)
        {
            sb.AppendLine(">");
            if (isList)
                sb.Append("> - ").AppendLine(text);
            else if (isHeading)
                sb.Append("> **").Append(text).AppendLine("**");
            else
                sb.Append("> ").AppendLine(text);
        }

        return sb.ToString().TrimEnd();
    }

    private static List<ParsedTextSpan> OrderBoxLines(List<ParsedTextSpan> lines, BoundingBox box)
    {
        double midX = box.X + box.Width * 0.5;
        var leftOnly = lines.Where(l => l.Right < midX + box.Width * 0.04).ToList();
        var rightOnly = lines.Where(l => l.X > midX - box.Width * 0.04).ToList();
        bool isTwoColBox = box.Width >= 300 && leftOnly.Count >= 4 && rightOnly.Count >= 4;
        if (!isTwoColBox)
            return lines.OrderBy(l => Math.Round(l.Y / 2.5)).ThenBy(l => l.X).ToList();

        var spanning = lines
            .Where(l => !(l.Right < midX + box.Width * 0.04) && !(l.X > midX - box.Width * 0.04))
            .OrderBy(l => Math.Round(l.Y / 2.5))
            .ThenBy(l => l.X)
            .ToList();

        int bands = spanning.Count + 1;
        var leftBands = Enumerable.Range(0, bands).Select(_ => new List<ParsedTextSpan>()).ToArray();
        var rightBands = Enumerable.Range(0, bands).Select(_ => new List<ParsedTextSpan>()).ToArray();

        foreach (var l in lines)
        {
            if (!(l.Right < midX + box.Width * 0.04) && !(l.X > midX - box.Width * 0.04))
                continue;
            double cy = l.Y + l.EffectiveHeight * 0.5;
            int band = 0;
            while (band < spanning.Count && cy >= spanning[band].Y + spanning[band].EffectiveHeight * 0.5)
                band++;
            if (l.X + l.Width * 0.5 < midX)
                leftBands[band].Add(l);
            else
                rightBands[band].Add(l);
        }

        var ordered = new List<ParsedTextSpan>(lines.Count);
        for (int i = 0; i < bands; i++)
        {
            ordered.AddRange(leftBands[i].OrderBy(l => Math.Round(l.Y / 2.5)).ThenBy(l => l.X));
            ordered.AddRange(rightBands[i].OrderBy(l => Math.Round(l.Y / 2.5)).ThenBy(l => l.X));
            if (i < spanning.Count)
                ordered.Add(spanning[i]);
        }
        return ordered;
    }

    private static void InsertIntoPageBlocksInReadingOrder(
        List<DocumentTextBlock> pageBlocks,
        DocumentTextBlock inserted,
        double pageW)
    {
        if (pageBlocks.Count == 0)
        {
            pageBlocks.Add(inserted);
            return;
        }

        bool pageIsTwoCol = pageBlocks.Count(b => b.BoundingBoxPts.Right < pageW * 0.54) >= 2 &&
                            pageBlocks.Count(b => b.BoundingBoxPts.X > pageW * 0.46) >= 2;
        var ib = inserted.BoundingBoxPts;
        bool insLeft = pageIsTwoCol && ib.Right < pageW * 0.54;
        bool insRight = pageIsTwoCol && ib.X > pageW * 0.46;

        if (!pageIsTwoCol || (!insLeft && !insRight))
        {
            int idx = pageBlocks.FindIndex(b => b.BoundingBoxPts.Y > ib.Y);
            if (idx < 0) pageBlocks.Add(inserted);
            else pageBlocks.Insert(idx, inserted);
            return;
        }

        if (insLeft)
        {
            int lastLeftIdx = -1;
            for (int i = 0; i < pageBlocks.Count; i++)
            {
                var bb = pageBlocks[i].BoundingBoxPts;
                bool isLeft = bb.Right < pageW * 0.54;
                if (isLeft)
                {
                    if (bb.Y > ib.Y)
                    {
                        pageBlocks.Insert(i, inserted);
                        return;
                    }
                    lastLeftIdx = i;
                }
                else if (lastLeftIdx >= 0 && bb.X > pageW * 0.46)
                {
                    pageBlocks.Insert(lastLeftIdx + 1, inserted);
                    return;
                }
            }
            if (lastLeftIdx >= 0) pageBlocks.Insert(lastLeftIdx + 1, inserted);
            else pageBlocks.Insert(0, inserted);
            return;
        }

        // Right column
        int lastRightIdx = -1;
        for (int i = 0; i < pageBlocks.Count; i++)
        {
            var bb = pageBlocks[i].BoundingBoxPts;
            bool isRight = bb.X > pageW * 0.46;
            if (isRight)
            {
                if (bb.Y > ib.Y)
                {
                    pageBlocks.Insert(i, inserted);
                    return;
                }
                lastRightIdx = i;
            }
        }
        if (lastRightIdx >= 0) pageBlocks.Insert(lastRightIdx + 1, inserted);
        else pageBlocks.Add(inserted);
    }

    private static List<ParsedTextSpan> PreprocessPageSpans(List<ParsedTextSpan> rawSpans, double bodyMedianFont, double pageW)
    {
        if (rawSpans.Count <= 1)
            return rawSpans;

        var working = rawSpans.ToList();
        var consumed = new bool[working.Count];
        double midX = pageW * 0.50;

        // 1. Snap lone hanging-indent bullet spans onto the start of the text line immediately to their right
        for (int i = 0; i < working.Count; i++)
        {
            if (consumed[i]) continue;
            var b = working[i];
            string bt = b.Text.Trim();
            if (bt.Length != 1 || bt[0] is not ('•' or '◦' or '▪' or '▫' or '‣' or '●' or '○' or '■' or '□'))
                continue;

            double bMidY = b.Y + b.EffectiveHeight * 0.5;
            int bestIdx = -1;
            double bestScore = double.MaxValue;
            for (int j = 0; j < working.Count; j++)
            {
                if (i == j || consumed[j]) continue;
                var c = working[j];
                if (string.IsNullOrWhiteSpace(c.Text)) continue;
                if (b.Right < midX && c.X > midX + 4) continue;
                double dx = c.X - b.Right;
                if (dx < -4.0 || dx > Math.Max(28.0, bodyMedianFont * 3.0)) continue;
                double cMidY = c.Y + c.EffectiveHeight * 0.5;
                double dy = Math.Abs(cMidY - bMidY);
                if (dy > Math.Max(5.5, bodyMedianFont * 0.65)) continue;

                double score = dy * 3.0 + Math.Max(0, dx);
                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = j;
                }
            }

            if (bestIdx >= 0)
            {
                var host = working[bestIdx];
                double minX = Math.Min(b.X, host.X);
                double maxX = Math.Max(b.Right, host.Right);
                working[bestIdx] = host with
                {
                    X = minX,
                    Width = Math.Max(1, maxX - minX),
                    Text = $"• {host.Text.TrimStart()}"
                };
                consumed[i] = true;
            }
        }

        // 1.5. Reattach large drop-cap initial letters onto the topmost lowercase-starting line to their right
        for (int i = 0; i < working.Count; i++)
        {
            if (consumed[i]) continue;
            var d = working[i];
            string dt = d.Text.Trim();
            if (dt.Length != 1 || !char.IsUpper(dt[0])) continue;
            if (d.FontSize < bodyMedianFont * 1.35) continue;

            int bestLine = -1;
            double bestY = double.MaxValue;
            double maxHorizGap = Math.Max(22.0, d.FontSize * 1.25);

            for (int j = 0; j < working.Count; j++)
            {
                if (i == j || consumed[j]) continue;
                var h = working[j];
                string ht = h.Text.TrimStart();
                if (ht.Length < 2 || !char.IsLower(ht[0])) continue;
                if ((d.Right < midX && h.X > midX + 4) || (h.Right < midX && d.X > midX + 4)) continue;

                double dx = h.X - d.Right;
                if (dx < -5.0 || dx > maxHorizGap) continue;

                // Topmost body line aligned near the top/body of the drop-cap
                if (h.Y < d.Y - 8.0 || h.Y > d.Bottom + 4.0) continue;

                if (h.Y < bestY)
                {
                    bestY = h.Y;
                    bestLine = j;
                }
            }

            if (bestLine >= 0)
            {
                var host = working[bestLine];
                double minX = Math.Min(d.X, host.X);
                double maxX = Math.Max(d.Right, host.Right);
                working[bestLine] = host with
                {
                    X = minX,
                    Width = Math.Max(1, maxX - minX),
                    Text = dt + host.Text.TrimStart()
                };
                consumed[i] = true;
            }
        }

        // 2. Fold orphaned small subscript/superscript spans inline into their host line
        for (int i = 0; i < working.Count; i++)
        {
            if (consumed[i]) continue;
            var s = working[i];
            string st = s.Text.Trim();
            if (st.Length == 0 || st.Length > 8) continue;
            if (s.FontSize > bodyMedianFont * 0.85) continue;
            if (ListItemPrefixRegex().IsMatch(st)) continue;

            double sMidY = s.Y + s.EffectiveHeight * 0.5;
            int bestHost = -1;
            double bestDist = double.MaxValue;
            for (int j = 0; j < working.Count; j++)
            {
                if (i == j || consumed[j]) continue;
                var h = working[j];
                if (h.FontSize < bodyMedianFont * 0.85 && h.Text.Trim().Length <= 8) continue;
                if ((s.Right < midX && h.X > midX + 4) || (h.Right < midX && s.X > midX + 4)) continue;

                double vPad = Math.Max(4.5, h.EffectiveHeight * 0.55);
                if (sMidY < h.Y - vPad || sMidY > h.Bottom + vPad) continue;

                bool insideOrAdjacent = s.X >= h.X - 3.0 && s.X <= h.Right + Math.Max(12.0, h.FontSize * 1.25);
                if (!insideOrAdjacent) continue;

                double hMidY = h.Y + h.EffectiveHeight * 0.5;
                double dist = Math.Abs(sMidY - hMidY) + Math.Max(0, s.X - h.Right);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestHost = j;
                }
            }

            if (bestHost >= 0)
            {
                var h = working[bestHost];
                string mergedText;
                if (s.X >= h.Right - 2.0)
                {
                    mergedText = h.Text.TrimEnd() + st;
                }
                else
                {
                    double frac = Math.Clamp((s.X - h.X) / Math.Max(1.0, h.Width), 0.0, 1.0);
                    int insertPos = Math.Clamp((int)Math.Round(frac * h.Text.Length), 0, h.Text.Length);
                    // Snap to nearest space or token end so we don't split inside a normal word unnecessarily
                    while (insertPos < h.Text.Length && !char.IsWhiteSpace(h.Text[insertPos]) && insertPos - (int)Math.Round(frac * h.Text.Length) <= 3)
                        insertPos++;
                    mergedText = h.Text.Insert(insertPos, st);
                }

                double minX = Math.Min(h.X, s.X);
                double maxX = Math.Max(h.Right, s.Right);
                working[bestHost] = h with
                {
                    X = minX,
                    Width = Math.Max(1, maxX - minX),
                    Text = mergedText
                };
                consumed[i] = true;
            }
        }

        var result = new List<ParsedTextSpan>(working.Count);
        for (int i = 0; i < working.Count; i++)
        {
            if (!consumed[i])
                result.Add(working[i]);
        }
        return result;
    }

    internal static List<ParsedTextSpan> FoldScriptAndLigatureSpansBeforeMerge(
        IReadOnlyList<ParsedTextSpan> rawSpans,
        double pageW)
    {
        if (rawSpans.Count <= 1)
            return [.. rawSpans];

        var fontSamples = rawSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text) && s.Text.Trim().Length >= 4)
            .Select(s => Math.Round(s.FontSize, 1))
            .ToList();
        double pageBodyFont = ComputeMedian(fontSamples, fallback: 10.0);
        double midX = pageW * 0.50;

        var working = rawSpans
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .OrderBy(s => Math.Round(s.Y / 2.0))
            .ThenBy(s => s.X)
            .ToList();
        var consumed = new bool[working.Count];

        static bool IsLigatureGlyphFragment(string trimmed) =>
            trimmed is "f" or "fi" or "fl" or "ff" or "ffi" or "ffl";

        // Identify candidate small subscripts/superscripts and lone shifted ligature glyphs
        var candidateIndices = new List<int>();
        for (int i = 0; i < working.Count; i++)
        {
            var s = working[i];
            string st = s.Text.Trim();
            if (st.Length == 0 || st.Length > 6) continue;
            if (ListItemPrefixRegex().IsMatch(st)) continue;

            bool isSmallScript = s.FontSize <= pageBodyFont * 0.85;
            bool isLigature = IsLigatureGlyphFragment(st) && s.Width <= Math.Max(14.0, pageBodyFont * 1.4);
            if (isSmallScript || isLigature)
                candidateIndices.Add(i);
        }

        // Process in left-to-right order so multi-subscript expressions (e.g., H2O2) fold sequentially
        candidateIndices.Sort((a, b) => working[a].X.CompareTo(working[b].X));

        foreach (int i in candidateIndices)
        {
            if (consumed[i]) continue;
            var s = working[i];
            string st = s.Text.Trim();
            bool isLigature = IsLigatureGlyphFragment(st);
            double sMidY = s.Y + s.EffectiveHeight * 0.5;

            int bestHost = -1;
            double bestScore = double.MaxValue;

            for (int j = 0; j < working.Count; j++)
            {
                if (i == j || consumed[j]) continue;
                var h = working[j];
                string ht = h.Text.Trim();
                if (ht.Length == 0) continue;
                if (h.FontSize <= pageBodyFont * 0.85 && ht.Length <= 6) continue;
                if ((s.Right < midX && h.X > midX + 4) || (h.Right < midX && s.X > midX + 4)) continue;

                double vPad = Math.Max(5.5, h.EffectiveHeight * 0.65);
                if (sMidY < h.Y - vPad || sMidY > h.Bottom + vPad) continue;

                // For lone ligature glyphs, only fold when vertically offset from host OR horizontally overlapping
                double hMidY = h.Y + h.EffectiveHeight * 0.5;
                double dy = Math.Abs(sMidY - hMidY);
                bool overlapsX = s.X < h.Right + 2.0 && s.Right > h.X - 2.0;
                double horizGap = overlapsX ? 0.0 : Math.Min(Math.Abs(s.X - h.Right), Math.Abs(h.X - s.Right));

                double maxHorizGap = isLigature ? 4.0 : Math.Max(10.0, h.FontSize * 1.05);
                if (horizGap > maxHorizGap) continue;
                if (isLigature && !overlapsX && dy <= 1.0) continue;

                double score = horizGap * 3.0 + dy;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestHost = j;
                }
            }

            if (bestHost < 0)
                continue;

            var host = working[bestHost];
            string mergedText;
            if (s.X >= host.Right - 1.5 || (s.Right >= host.Right - 1.5 && s.X > host.X + host.Width * 0.5))
            {
                mergedText = host.Text.TrimEnd() + st;
            }
            else if (s.Right <= host.X + 1.5)
            {
                mergedText = st + host.Text.TrimStart();
            }
            else
            {
                // Span sits strictly inside the host word's horizontal extent (e.g., "H O" + "2" or "af inity" + "f")
                double frac = Math.Clamp((s.X - host.X) / Math.Max(1.0, host.Width), 0.0, 1.0);
                int estPos = Math.Clamp((int)Math.Round(frac * host.Text.Length), 0, host.Text.Length);

                int spaceIdx = -1;
                for (int d = 0; d <= 2; d++)
                {
                    if (estPos - d >= 0 && estPos - d < host.Text.Length && host.Text[estPos - d] == ' ')
                    {
                        spaceIdx = estPos - d;
                        break;
                    }
                    if (estPos + d >= 0 && estPos + d < host.Text.Length && host.Text[estPos + d] == ' ')
                    {
                        spaceIdx = estPos + d;
                        break;
                    }
                }

                mergedText = spaceIdx >= 0
                    ? string.Concat(host.Text.AsSpan(0, spaceIdx), st, host.Text.AsSpan(spaceIdx + 1))
                    : host.Text.Insert(estPos, st);
            }

            double minX = Math.Min(host.X, s.X);
            double maxX = Math.Max(host.Right, s.Right);
            working[bestHost] = host with
            {
                X = minX,
                Width = Math.Max(1.0, maxX - minX),
                Text = mergedText
            };
            consumed[i] = true;
        }

        var output = new List<ParsedTextSpan>(working.Count);
        for (int i = 0; i < working.Count; i++)
        {
            if (!consumed[i])
                output.Add(working[i]);
        }
        return output;
    }

    private static double ComputeModalLineGap(List<ParsedTextSpan> orderedLines, double pageW)
    {
        var gaps = new List<double>();
        for (int i = 1; i < orderedLines.Count; i++)
        {
            var prev = orderedLines[i - 1];
            var curr = orderedLines[i];
            if (curr.Y < prev.Y - 2.0) continue;
            if (prev.Right < pageW * 0.52 && curr.X > pageW * 0.48) continue;
            if (Math.Abs(curr.FontSize - prev.FontSize) >= 1.0) continue;
            double gap = curr.Y - prev.Bottom;
            if (gap is >= 0.0 and <= 12.0)
                gaps.Add(Math.Round(gap, 1));
        }

        if (gaps.Count < 3)
            return 3.0;

        gaps.Sort();
        return gaps[gaps.Count / 2];
    }

    private static bool IsInsideAnyFigureArtwork(ParsedTextSpan span, List<DocumentFigure> pageFigs)
    {
        double cx = span.X + span.Width * 0.5;
        double cy = span.Y + span.EffectiveHeight * 0.5;
        foreach (var fig in pageFigs)
        {
            if (fig.CaptionBoundingBox is { } cap &&
                cx >= cap.X - 2 && cx <= cap.Right + 2 &&
                cy >= cap.Y - 2 && cy <= cap.Bottom + 2)
            {
                return false;
            }

            var b = fig.BoundingBox;
            if (cx >= b.X + 2 && cx <= b.Right - 2 && cy >= b.Y + 2 && cy <= b.Bottom - 2)
                return true;
        }
        return false;
    }

    private static bool IsHeaderOrFooterLine(
        ParsedTextSpan line,
        double pageH,
        Dictionary<string, int> edgeFreq,
        int totalParsedPages)
    {
        bool inEdge = line.Y <= 52.0 || line.Bottom >= pageH - 46.0;
        if (!inEdge) return false;

        string trimmed = line.Text.Trim();
        if (BarePageNumberRegex().IsMatch(trimmed))
            return true;

        string key = NormalizeHeaderKey(trimmed);
        return totalParsedPages >= 2 && !string.IsNullOrEmpty(key) && edgeFreq.GetValueOrDefault(key) >= 2;
    }

    private static List<ParsedTextSpan> OrderLinesInReadingOrder(List<ParsedTextSpan> lines, double pageW)
    {
        double midX = pageW * 0.50;
        var leftOnly = lines.Where(l => l.Right < pageW * 0.53).ToList();
        var rightOnly = lines.Where(l => l.X > pageW * 0.47).ToList();

        bool isTwoColumn = leftOnly.Count >= 3 && rightOnly.Count >= 3;
        if (!isTwoColumn)
            return lines.OrderBy(l => Math.Round(l.Y / 2.0)).ThenBy(l => l.X).ToList();

        var spanning = lines
            .Where(l => !(l.Right < pageW * 0.53) && !(l.X > pageW * 0.47))
            .OrderBy(l => l.Y)
            .ThenBy(l => l.X)
            .ToList();

        int bands = spanning.Count + 1;
        var leftBands = Enumerable.Range(0, bands).Select(_ => new List<ParsedTextSpan>()).ToArray();
        var rightBands = Enumerable.Range(0, bands).Select(_ => new List<ParsedTextSpan>()).ToArray();

        foreach (var l in lines)
        {
            if (!(l.Right < pageW * 0.53) && !(l.X > pageW * 0.47))
                continue;

            double cy = l.Y + l.EffectiveHeight * 0.5;
            int band = 0;
            while (band < spanning.Count && cy >= spanning[band].Y + spanning[band].EffectiveHeight * 0.5)
                band++;

            if (l.X + l.Width * 0.5 < midX)
                leftBands[band].Add(l);
            else
                rightBands[band].Add(l);
        }

        var ordered = new List<ParsedTextSpan>(lines.Count);
        for (int b = 0; b < bands; b++)
        {
            ordered.AddRange(leftBands[b].OrderBy(l => Math.Round(l.Y / 2.5)).ThenBy(l => l.X));
            ordered.AddRange(rightBands[b].OrderBy(l => Math.Round(l.Y / 2.5)).ThenBy(l => l.X));
            if (b < spanning.Count)
                ordered.Add(spanning[b]);
        }
        return ordered;
    }

    private static bool ShouldStartNewBlock(
        ParsedTextSpan prev,
        ParsedTextSpan curr,
        bool prevHf,
        bool currHf,
        double pageW,
        double bodyMedianFont,
        double modalLineGap = 3.0)
    {
        if (prevHf != currHf) return true;

        // Column jump (vertical jump upward or large horizontal shift across gutter)
        if (curr.Y < prev.Y - 4.0) return true;
        if (prev.Right < pageW * 0.52 && curr.X > pageW * 0.48) return true;

        double vGap = curr.Y - prev.Bottom;
        double lineH = Math.Max(prev.EffectiveHeight, curr.EffectiveHeight);
        double paragraphGapThreshold = Math.Clamp(Math.Max(modalLineGap * 1.45, lineH * 0.42), 3.5, Math.Max(lineH * 0.65, 8.5));
        if (vGap > paragraphGapThreshold) return true;

        if (Math.Abs(curr.FontSize - prev.FontSize) >= 1.2) return true;
        if (prev.IsBold != curr.IsBold && (prev.FontSize >= bodyMedianFont * 1.05 || curr.FontSize >= bodyMedianFont * 1.05))
            return true;

        string currText = curr.Text.TrimStart();
        if (ListItemPrefixRegex().IsMatch(currText)) return true;
        if (FigureNumberNormalizer.TryParseFigureCaption(currText, out _))
            return true;

        // Paragraph first-line indent detection
        if (curr.X - prev.X >= Math.Max(12.0, curr.FontSize * 1.1) &&
            prev.Text.TrimEnd() is { Length: > 0 } pt && pt[^1] is '.' or '?' or '!' or ':')
        {
            return true;
        }

        return false;
    }

    private static (TextBlockKind Kind, int? HeadingLevel) ClassifyBlock(
        string text,
        int lineCount,
        double fontSize,
        bool isBold,
        double bodyMedianFont,
        bool isHeaderFooter)
    {
        if (isHeaderFooter)
            return (TextBlockKind.HeaderFooter, null);

        if (FigureNumberNormalizer.TryParseFigureCaption(text, out _))
        {
            return (TextBlockKind.Caption, null);
        }

        if (ListItemPrefixRegex().IsMatch(text))
            return (TextBlockKind.ListItem, null);

        double ratio = bodyMedianFont > 0 ? fontSize / bodyMedianFont : 1.0;
        string trimmed = text.Trim();
        bool shortBlock = lineCount <= 3 && trimmed.Length <= 160;
        bool looksLikeTinyArtifact = trimmed.Length <= 2 ||
                                     (trimmed.Length <= 4 && !trimmed.Any(char.IsLetter));

        if (!looksLikeTinyArtifact && ratio >= 0.95)
        {
            if (ratio >= 1.55 && shortBlock) return (TextBlockKind.Heading, 1);
            if (ratio >= 1.30 && shortBlock) return (TextBlockKind.Heading, 2);
            if (ratio >= 1.14 && shortBlock) return (TextBlockKind.Heading, 3);
            if (ratio >= 1.04 && isBold && shortBlock && trimmed.Length <= 120 && !trimmed.EndsWith('.'))
                return (TextBlockKind.Heading, 3);

            if (isBold && shortBlock && trimmed.Length <= 110 && !trimmed.EndsWith('.') &&
                !char.IsLower(trimmed[0]) && !trimmed.Contains(". ", StringComparison.Ordinal))
            {
                if (NumberedHeadingRegex().IsMatch(trimmed))
                {
                    int dotCount = trimmed.TakeWhile(c => !char.IsWhiteSpace(c)).Count(c => c == '.');
                    return (TextBlockKind.Heading, Math.Clamp(dotCount + 2, 2, 4));
                }
                return (TextBlockKind.Heading, 4);
            }
        }

        return (TextBlockKind.Paragraph, null);
    }

    private static string JoinGroupLines(List<ParsedTextSpan> lines, bool deHyphenate, bool normalizeLigatures)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            string part = lines[i].Text.Trim();
            if (part.Length == 0) continue;

            if (sb.Length == 0)
            {
                sb.Append(part);
                continue;
            }

            if (deHyphenate &&
                sb.Length >= 2 &&
                sb[^1] == '-' &&
                char.IsLetter(sb[^2]) &&
                char.IsLower(part[0]))
            {
                sb.Length--;
                sb.Append(part);
            }
            else
            {
                sb.Append(' ').Append(part);
            }
        }

        string text = sb.ToString();
        if (normalizeLigatures)
        {
            text = text
                .Replace("\uFB00", "ff", StringComparison.Ordinal)
                .Replace("\uFB01", "fi", StringComparison.Ordinal)
                .Replace("\uFB02", "fl", StringComparison.Ordinal)
                .Replace("\uFB03", "ffi", StringComparison.Ordinal)
                .Replace("\uFB04", "ffl", StringComparison.Ordinal)
                .Replace("\uFB05", "st", StringComparison.Ordinal)
                .Replace("\uFB06", "st", StringComparison.Ordinal);
        }

        return MultiSpaceRegex().Replace(text, " ").Trim();
    }

    private static double ComputeMedian(List<double> values, double fallback)
    {
        if (values.Count == 0) return fallback;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) * 0.5;
    }

    private static string NormalizeHeaderKey(string text) =>
        DigitsRegex().Replace(text.Trim(), "#");

    [GeneratedRegex(@"^(?:[-–—]?\s*\d+\s*[-–—]?|[ivxlcdm]+|page\s+\d+(?:\s+of\s+\d+)?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BarePageNumberRegex();

    [GeneratedRegex(@"^(?:[•◦▪▫‣●○■□–—\-\*]\s+|\(?\d+[.)]\s+|\(?[a-z][.)]\s+)", RegexOptions.Compiled)]
    private static partial Regex ListItemPrefixRegex();

    [GeneratedRegex(@"^(?:Chapter\s+\d+|Section\s+\d+|\d+(?:\.\d+)*\s+[A-Z])", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NumberedHeadingRegex();

    [GeneratedRegex(@"\d+", RegexOptions.Compiled)]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSpaceRegex();
}
