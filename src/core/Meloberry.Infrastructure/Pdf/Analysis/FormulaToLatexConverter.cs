using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Application.Pdf.Analysis;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Documents;

namespace Meloberry.Infrastructure.Pdf.Analysis;

/// <summary>
/// Reconstructs KaTeX-compatible LaTeX from PDFium glyph geometry (fractions, superscripts,
/// subscripts, Greek/math symbols, and multi-line formulas) with automatic Windows OCR fallback
/// for scanned/image-only equations.
/// </summary>
public sealed partial class FormulaToLatexConverter(
    HybridOnnxPdfIngestionEngine pdfEngine,
    IPdfPageRenderer? pageRenderer = null,
    IPdfOcrEngine? ocrEngine = null) : IEquationLatexExtractor
{
    private static readonly Dictionary<char, string> UnicodeToLatex = new()
    {
        ['α'] = @"\alpha", ['β'] = @"\beta", ['γ'] = @"\gamma", ['δ'] = @"\delta",
        ['ε'] = @"\epsilon", ['ϵ'] = @"\varepsilon", ['ζ'] = @"\zeta", ['η'] = @"\eta",
        ['θ'] = @"\theta", ['ϑ'] = @"\vartheta", ['ι'] = @"\iota", ['κ'] = @"\kappa",
        ['λ'] = @"\lambda", ['μ'] = @"\mu", ['µ'] = @"\mu", ['ν'] = @"\nu",
        ['ξ'] = @"\xi", ['π'] = @"\pi", ['ρ'] = @"\rho", ['σ'] = @"\sigma",
        ['τ'] = @"\tau", ['υ'] = @"\upsilon", ['φ'] = @"\phi", ['ϕ'] = @"\varphi",
        ['χ'] = @"\chi", ['ψ'] = @"\psi", ['ω'] = @"\omega",
        ['Γ'] = @"\Gamma", ['Δ'] = @"\Delta", ['Θ'] = @"\Theta", ['Λ'] = @"\Lambda",
        ['Ξ'] = @"\Xi", ['Π'] = @"\Pi", ['Σ'] = @"\Sigma", ['Φ'] = @"\Phi",
        ['Ψ'] = @"\Psi", ['Ω'] = @"\Omega",
        ['±'] = @"\pm", ['∓'] = @"\mp", ['×'] = @"\times", ['÷'] = @"\div",
        ['·'] = @"\cdot", ['⋅'] = @"\cdot", ['≤'] = @"\le", ['≥'] = @"\ge",
        ['≠'] = @"\ne", ['≈'] = @"\approx", ['≡'] = @"\equiv", ['∝'] = @"\propto",
        ['∞'] = @"\infty", ['∑'] = @"\sum", ['∏'] = @"\prod", ['∫'] = @"\int",
        ['∂'] = @"\partial", ['∇'] = @"\nabla", ['√'] = @"\sqrt",
        ['→'] = @"\rightarrow", ['←'] = @"\leftarrow", ['↔'] = @"\leftrightarrow",
        ['⇒'] = @"\Rightarrow", ['⇔'] = @"\Leftrightarrow", ['⇌'] = @"\rightleftharpoons",
        ['∈'] = @"\in", ['∉'] = @"\notin", ['⊂'] = @"\subset", ['⊆'] = @"\subseteq",
        ['∪'] = @"\cup", ['∩'] = @"\cap", ['∀'] = @"\forall", ['∃'] = @"\exists",
        ['°'] = @"^\circ", ['−'] = "-", ['–'] = "-", ['—'] = "-", ['′'] = "'", ['″'] = "''"
    };

    private static readonly string[] KnownFunctions =
        ["arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "sin", "cos", "tan", "sec", "csc", "cot", "log", "ln", "exp", "lim", "max", "min", "det"];

    [GeneratedRegex(@"\b(arcsin|arccos|arctan|sinh|cosh|tanh|sin|cos|tan|sec|csc|cot|log|ln|exp|lim|max|min|det)\b")]
    private static partial Regex MathFuncRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    public async Task<Result<ExtractedEquationLatex>> ExtractEquationAsync(
        string pdfPath,
        int pageNumber,
        BoundingBox regionPts,
        CancellationToken cancellationToken = default)
    {
        var scenesRes = await pdfEngine.GetOrParsePageScenesAsync(pdfPath, [pageNumber], cancellationToken);
        if (!scenesRes.IsSuccess) return scenesRes.Error!;

        var scene = scenesRes.Value.Scenes[0];
        var expanded = regionPts.ClampToPage(scene.PageInfo.WidthPts, scene.PageInfo.HeightPts, 3, 3, 3, 3);

        var regionSpans = scene.TextSpans
            .Where(s =>
            {
                var sb = new BoundingBox(s.X, s.Y, Math.Max(0.5, s.Width), s.EffectiveHeight);
                return sb.ComputeContainment(expanded) >= 0.45;
            })
            .ToList();

        var horizBars = ExtractHorizontalFractionBars(scene.VectorShapes, expanded);

        if (regionSpans.Count > 0)
        {
            var result = ConvertSpansToLatex(regionSpans, horizBars, source: "pdfium-geometry");
            return result;
        }

        // Scanned / raster equation fallback via Windows OCR
        if (pageRenderer is not null && ocrEngine is { IsAvailable: true })
        {
            var sessionRes = await pageRenderer.OpenSessionAsync(pdfPath, cancellationToken);
            if (sessionRes.IsSuccess)
            {
                await using (sessionRes.Value)
                {
                    var bmpRes = await sessionRes.Value.RenderRegionAsync(pageNumber, scene.PageInfo, regionPts, dpi: 240, paddingPx: 6, cancellationToken);
                    if (bmpRes.IsSuccess)
                    {
                        var ocrRes = await ocrEngine.RecognizeBitmapAsync(bmpRes.Value, cancellationToken);
                        if (ocrRes.IsSuccess && ocrRes.Value.Lines.Count > 0)
                        {
                            double scaleX = regionPts.Width / Math.Max(1.0, bmpRes.Value.Width);
                            double scaleY = regionPts.Height / Math.Max(1.0, bmpRes.Value.Height);
                            var ocrSpans = new List<ParsedTextSpan>();
                            foreach (var line in ocrRes.Value.Lines)
                            {
                                foreach (var word in line.Words)
                                {
                                    ocrSpans.Add(new ParsedTextSpan(
                                        X: regionPts.X + word.PixelBounds.X * scaleX,
                                        Y: regionPts.Y + word.PixelBounds.Y * scaleY,
                                        Width: Math.Max(1.0, word.PixelBounds.Width * scaleX),
                                        FontSize: Math.Max(6.0, word.PixelBounds.Height * scaleY * 0.85),
                                        Text: word.Text,
                                        Height: Math.Max(1.0, word.PixelBounds.Height * scaleY)));
                                }
                            }

                            var converted = ConvertSpansToLatex(ocrSpans, horizBars, source: ocrRes.Value.Engine);
                            // OCR equations have inherently lower fidelity for complex math layouts -> nudge confidence conservatively
                            double adjConf = Math.Round(converted.Confidence * 0.82, 2);
                            return converted with
                            {
                                Confidence = adjConf,
                                RecommendImageFallback = adjConf < 0.60 || string.IsNullOrWhiteSpace(converted.Latex),
                                Diagnostic = "Recognized from raster image via Windows OCR; verify LaTeX or enable Image Fallback."
                            };
                        }
                    }
                }
            }
        }

        return new ExtractedEquationLatex(
            Latex: string.Empty,
            Source: "none",
            Confidence: 0.0,
            PlainText: string.Empty,
            RecommendImageFallback: true,
            Diagnostic: "No selectable math text or OCR text was detected in this region. Use High-DPI Image Fallback.");
    }

    internal static ExtractedEquationLatex ConvertSpansToLatex(
        IReadOnlyList<ParsedTextSpan> spans,
        IReadOnlyList<BoundingBox> horizBars,
        string source)
    {
        if (spans.Count == 0)
            return new ExtractedEquationLatex(string.Empty, source, 0.0, string.Empty, true, "No spans found.");

        string plainText = string.Join(" ", spans.OrderBy(s => s.Y).ThenBy(s => s.X).Select(s => s.Text.Trim()).Where(t => t.Length > 0));
        double medianFs = ComputeMedianFontSize(spans);

        // Identify fractions anchored by horizontal vector bars
        var consumed = new HashSet<int>();
        var items = new List<(double X, double Y, double Right, double Bottom, double FontSize, string Latex, bool IsComposite)>();

        foreach (var bar in horizBars.OrderByDescending(b => b.Width))
        {
            var numIndices = new List<int>();
            var denIndices = new List<int>();
            double barCenterY = bar.Y + bar.Height * 0.5;
            double maxVertDist = Math.Max(medianFs * 2.2, 22.0);

            for (int i = 0; i < spans.Count; i++)
            {
                if (consumed.Contains(i)) continue;
                var sp = spans[i];
                double cx = sp.X + sp.Width * 0.5;
                if (cx < bar.X - 4.0 || cx > bar.Right + 4.0) continue;

                double cy = sp.Y + sp.EffectiveHeight * 0.5;
                double dy = barCenterY - cy;
                if (dy > 1.0 && dy <= maxVertDist && sp.Bottom <= barCenterY + 3.0)
                    numIndices.Add(i);
                else if (dy < -1.0 && -dy <= maxVertDist && sp.Y >= barCenterY - 3.0)
                    denIndices.Add(i);
            }

            if (numIndices.Count > 0 && denIndices.Count > 0)
            {
                foreach (int idx in numIndices) consumed.Add(idx);
                foreach (int idx in denIndices) consumed.Add(idx);

                var numSpans = numIndices.Select(i => spans[i]).ToList();
                var denSpans = denIndices.Select(i => spans[i]).ToList();
                string numTex = FormatInlineGroup(numSpans, medianFs);
                string denTex = FormatInlineGroup(denSpans, medianFs);

                double minX = Math.Min(bar.X, numSpans.Concat(denSpans).Min(s => s.X));
                double maxX = Math.Max(bar.Right, numSpans.Concat(denSpans).Max(s => s.Right));
                double minY = numSpans.Min(s => s.Y);
                double maxY = denSpans.Max(s => s.Bottom);

                items.Add((minX, barCenterY - medianFs * 0.5, maxX, barCenterY + medianFs * 0.5, medianFs, $@"\frac{{{numTex}}}{{{denTex}}}", true));
            }
        }

        for (int i = 0; i < spans.Count; i++)
        {
            if (consumed.Contains(i)) continue;
            var s = spans[i];
            items.Add((s.X, s.Y, s.Right, s.Bottom, s.FontSize, s.Text, false));
        }

        // Group items into visual equation lines
        var lines = GroupIntoLines(items, medianFs);
        var renderedLines = new List<string>(lines.Count);

        foreach (var line in lines)
        {
            string lineTex = FormatMixedLine(line, medianFs);
            if (!string.IsNullOrWhiteSpace(lineTex))
                renderedLines.Add(lineTex);
        }

        string latex = renderedLines.Count > 1
            ? string.Join(@" \\ ", renderedLines)
            : (renderedLines.Count == 1 ? renderedLines[0] : string.Empty);

        latex = NormalizeLatexSpacing(latex);
        double confidence = EstimateConfidence(latex, spans.Count, horizBars.Count);
        bool recommendFallback = confidence < 0.55 || string.IsNullOrWhiteSpace(latex);

        return new ExtractedEquationLatex(
            Latex: latex,
            Source: source,
            Confidence: confidence,
            PlainText: plainText,
            RecommendImageFallback: recommendFallback,
            Diagnostic: recommendFallback ? "Low confidence math layout — consider High-DPI Image Fallback." : null);
    }

    private static List<BoundingBox> ExtractHorizontalFractionBars(
        IReadOnlyList<ParsedVectorShape> shapes,
        BoundingBox expandedRegion)
    {
        var bars = new List<BoundingBox>();
        foreach (var sh in shapes)
        {
            if (sh.Bounds.ComputeContainment(expandedRegion) < 0.4) continue;
            if (sh.Bounds.Width >= 8.0 && sh.Bounds.Height <= 3.0)
            {
                bars.Add(sh.Bounds);
                continue;
            }
            if (sh.Segments is not null)
            {
                foreach (var seg in sh.Segments)
                {
                    double dx = Math.Abs(seg.X2 - seg.X1);
                    double dy = Math.Abs(seg.Y2 - seg.Y1);
                    if (dx >= 8.0 && dy <= 1.5)
                    {
                        var b = new BoundingBox(Math.Min(seg.X1, seg.X2), Math.Min(seg.Y1, seg.Y2), dx, Math.Max(0.5, dy));
                        if (b.ComputeContainment(expandedRegion) >= 0.4)
                            bars.Add(b);
                    }
                }
            }
        }
        return bars;
    }

    private static List<List<(double X, double Y, double Right, double Bottom, double FontSize, string Latex, bool IsComposite)>> GroupIntoLines(
        List<(double X, double Y, double Right, double Bottom, double FontSize, string Latex, bool IsComposite)> items,
        double medianFs)
    {
        var ordered = items.OrderBy(i => i.Y + (i.Bottom - i.Y) * 0.5).ThenBy(i => i.X).ToList();
        var lines = new List<List<(double X, double Y, double Right, double Bottom, double FontSize, string Latex, bool IsComposite)>>();
        double lineTol = Math.Max(medianFs * 1.15, 11.0);

        foreach (var item in ordered)
        {
            double cy = (item.Y + item.Bottom) * 0.5;
            var match = lines.FirstOrDefault(l =>
            {
                double lineCy = l.Average(x => (x.Y + x.Bottom) * 0.5);
                return Math.Abs(cy - lineCy) <= lineTol;
            });

            if (match is not null) match.Add(item);
            else lines.Add([item]);
        }

        foreach (var l in lines)
            l.Sort((a, b) => a.X.CompareTo(b.X));

        return lines;
    }

    private static string FormatInlineGroup(List<ParsedTextSpan> spans, double refFs)
    {
        var items = spans
            .OrderBy(s => s.X)
            .Select(s => (s.X, s.Y, s.Right, s.Bottom, s.FontSize, s.Text, false))
            .ToList();
        return FormatMixedLine(items, refFs);
    }

    private static string FormatMixedLine(
        List<(double X, double Y, double Right, double Bottom, double FontSize, string Latex, bool IsComposite)> items,
        double medianFs)
    {
        if (items.Count == 0) return string.Empty;

        // Baseline reference from normal-sized (non-script) tokens in this line
        var baseItems = items.Where(i => i.IsComposite || i.FontSize >= medianFs * 0.85).ToList();
        if (baseItems.Count == 0) baseItems = items;
        double baseCenterY = baseItems.Average(i => (i.Y + i.Bottom) * 0.5);
        double baseBottom = baseItems.Average(i => i.Bottom);

        var sb = new StringBuilder();
        for (int i = 0; i < items.Count; i++)
        {
            var cur = items[i];
            string tok = cur.IsComposite ? cur.Latex : ConvertTokenSymbols(cur.Latex);
            if (string.IsNullOrWhiteSpace(tok)) continue;

            bool isSmaller = !cur.IsComposite && cur.FontSize <= medianFs * 0.84;
            double curCy = (cur.Y + cur.Bottom) * 0.5;
            bool isSup = !cur.IsComposite && i > 0 && (isSmaller || cur.Bottom < baseCenterY) && curCy < baseCenterY - medianFs * 0.22;
            bool isSub = !cur.IsComposite && i > 0 && (isSmaller || cur.Y > baseCenterY) && curCy > baseCenterY + medianFs * 0.20 && cur.Bottom > baseBottom + 0.5;

            if (isSup)
            {
                sb.Append("^{").Append(tok.Trim()).Append('}');
            }
            else if (isSub)
            {
                sb.Append("_{").Append(tok.Trim()).Append('}');
            }
            else
            {
                if (sb.Length > 0 && NeedsSpace(sb, tok))
                    sb.Append(' ');
                sb.Append(tok.Trim());
            }
        }

        return sb.ToString();
    }

    private static bool NeedsSpace(StringBuilder sb, string nextTok)
    {
        char prev = sb[^1];
        char next = nextTok[0];
        if (prev == ' ' || prev == '{' || prev == '(' || prev == '[') return false;
        if (next == ')' || next == ']' || next == ',' || next == '.' || next == ';') return false;
        return true;
    }

    private static string ConvertTokenSymbols(string raw)
    {
        var sb = new StringBuilder(raw.Length + 8);
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = raw[i];
            if (UnicodeToLatex.TryGetValue(ch, out string? cmd))
            {
                if (sb.Length > 0 && char.IsLetter(sb[^1]))
                    sb.Append(' ');
                sb.Append(cmd);
                if (i + 1 < raw.Length && char.IsLetter(raw[i + 1]))
                    sb.Append(' ');
            }
            else
            {
                sb.Append(ch);
            }
        }

        string s = sb.ToString();
        s = MathFuncRegex().Replace(s, m => @"\" + m.Groups[1].Value);
        return s;
    }

    private static string NormalizeLatexSpacing(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        s = MultiSpaceRegex().Replace(s.Trim(), " ");
        s = s.Replace(" ^", "^").Replace(" _", "_");
        return s;
    }

    private static double ComputeMedianFontSize(IReadOnlyList<ParsedTextSpan> spans)
    {
        var sorted = spans.Select(s => s.FontSize).Where(f => f > 0.5).OrderBy(f => f).ToArray();
        if (sorted.Length == 0) return 10.0;
        return sorted[sorted.Length / 2];
    }

    private static double EstimateConfidence(string latex, int spanCount, int barCount)
    {
        if (string.IsNullOrWhiteSpace(latex)) return 0.0;
        int openBraces = latex.Count(c => c == '{');
        int closeBraces = latex.Count(c => c == '}');
        if (openBraces != closeBraces) return 0.35;

        double score = 0.72;
        if (latex.Contains('=') || latex.Contains(@"\frac") || latex.Contains('^') || latex.Contains('_') || latex.Contains('\\'))
            score += 0.16;
        if (barCount > 0 && latex.Contains(@"\frac"))
            score += 0.06;
        if (spanCount == 1 && latex.Length <= 2)
            score -= 0.15;
        return Math.Round(Math.Clamp(score, 0.1, 0.98), 2);
    }
}
