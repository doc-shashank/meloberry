using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Meloberry.Application.Kernel;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public static class PdfTextNormalizer
{
    private static readonly Regex SuspiciousLigatureRegex =
        new(@"\b[a-z]*f(?:[bcdfghjkmnpqrstvwxz]{2,}|br|c(?:i|e)|w\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

public sealed record UnpackPdfCommand(
    string PdfPath,
    string? WorkspaceDirectory = null,
    string Pattern = "sections",
    string? Pages = null,
    string? SourcesSubdirectory = null,
    string? AssetsSubdirectory = null,
    bool SkipFigures = false,
    bool IncludeCaptions = false,
    bool ObfuscateLabels = false,
    string Format = "png",
    double? ConfidenceThreshold = null,
    bool SuppressSignal = false,
    string Source = "cli");

public sealed record UnpackedFigureRef(
    string FigureId,
    string? FigureNumber,
    int PageNumber,
    string? ImagePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? MasksPath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Caption,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Label,
    int MaskCount,
    bool NeedsReview);

public sealed record UnpackedSectionItem(
    int Index,
    string Id,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? HeadingLevel,
    int PageStart,
    int PageEnd,
    string FilePath,
    int WordCount,
    int ApproximateTokens,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Subheadings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<UnpackedFigureRef>? Figures);

public sealed record UnpackPdfResponse(
    string DocumentId,
    string Title,
    string SourcePdfPath,
    string WorkspacePath,
    string Pattern,
    int PageCount,
    string ManifestPath,
    string IndexPath,
    string SourcesDirectory,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? AssetsDirectory,
    int SectionCount,
    int FigureCount,
    int TotalWords,
    int ApproximateTokens,
    IReadOnlyList<UnpackedSectionItem> Sections,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? SignalPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Warnings = null);

public sealed class UnpackPdfHandler(
    IPdfFigureExtractionPort pdfPort,
    ExtractPdfFiguresHandler extractFiguresHandler,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    private static readonly Regex MarkdownHeadingRegex =
        new(@"^(#{1,6})\s+(.+?)\s*$", RegexOptions.Compiled);

    private static readonly Regex WordSplitRegex =
        new(@"\S+", RegexOptions.Compiled);

    public async Task<Result<UnpackPdfResponse>> HandleAsync(
        UnpackPdfCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.PdfPath))
            return new Error("Pdf.InvalidPath", "Provide a PDF file path to unpack.", ErrorType.Validation);

        var fullWorkspace = Path.TrimEndingDirectorySeparator(
            workingDirectoryProvider.NormalizeDirectoryPath(command.WorkspaceDirectory));
        if (!workingDirectoryProvider.DirectoryExists(fullWorkspace))
            return new Error("Draft.WorkspaceNotFound", $"Workspace '{fullWorkspace}' does not exist.", ErrorType.NotFound);

        var pattern = (command.Pattern ?? "sections").Trim().ToLowerInvariant();
        if (pattern is not ("sections" or "pages" or "single"))
            return new Error("Pdf.InvalidPattern", $"Invalid --pattern '{command.Pattern}'. Use 'sections', 'pages', or 'single'.", ErrorType.Validation);

        var format = (command.Format ?? "png").Trim().ToLowerInvariant();
        if (format is not ("png" or "jpg"))
            return new Error("Pdf.InvalidFormat", $"Invalid --format '{command.Format}'. Use 'png' or 'jpg'.", ErrorType.Validation);

        if (!TryParsePageFilter(command.Pages, out var pageFilter, out var pageErr))
            return new Error("Pdf.InvalidPages", pageErr!, ErrorType.Validation);

        var rawPdf = command.PdfPath.Trim();
        var fullPdf = workingDirectoryProvider.FileExists(rawPdf)
            ? Path.GetFullPath(rawPdf)
            : (Path.IsPathRooted(rawPdf)
                ? Path.GetFullPath(rawPdf)
                : Path.GetFullPath(Path.Combine(fullWorkspace, rawPdf)));

        if (!workingDirectoryProvider.FileExists(fullPdf))
            return new Error("Pdf.NotFound", $"PDF file '{command.PdfPath}' was not found.", ErrorType.NotFound);

        var pdfSlug = RefKeyValidator.Slugify(Path.GetFileNameWithoutExtension(fullPdf), "pdf_source");
        var sourcesRel = string.IsNullOrWhiteSpace(command.SourcesSubdirectory)
            ? $".meloberry/sources/{pdfSlug}"
            : PathConfinement.NormalizeRelativeAssetPath(command.SourcesSubdirectory) ?? $".meloberry/sources/{pdfSlug}";

        if (!PathConfinement.TryResolveInside(fullWorkspace, sourcesRel, out var fullSourcesDir))
            return new Error("Pdf.InvalidOutputPath", $"Sources directory '{sourcesRel}' must stay inside the active workspace.", ErrorType.Validation);

        var assetsRel = string.IsNullOrWhiteSpace(command.AssetsSubdirectory)
            ? $"assets/{pdfSlug}"
            : PathConfinement.NormalizeRelativeAssetPath(command.AssetsSubdirectory) ?? $"assets/{pdfSlug}";

        if (!PathConfinement.TryResolveInside(fullWorkspace, assetsRel, out _))
            return new Error("Pdf.InvalidOutputPath", $"Assets directory '{assetsRel}' must stay inside the active workspace.", ErrorType.Validation);

        var warnings = new List<string>();

        // 1. Index PDF via melomg (retains Doc_* cache so text & figure extraction reuse it)
        var ingestRes = await pdfPort.IngestPdfAsync(
            fullPdf,
            fullWorkspace,
            command.ConfidenceThreshold,
            ct: cancellationToken);
        if (!ingestRes.IsSuccess)
            return ingestRes.Error!;

        var doc = ingestRes.Value;
        var effectiveTarget = !string.IsNullOrWhiteSpace(doc.DocumentId) ? doc.DocumentId : fullPdf;

        // 2. Extract structured text blocks (reading order with heading levels & page numbers)
        var textRes = await pdfPort.ExtractTextAsync(
            effectiveTarget,
            pages: command.Pages,
            format: "json",
            includeCaptions: command.IncludeCaptions,
            ct: cancellationToken);
        if (!textRes.IsSuccess)
            return textRes.Error!;

        var textDto = textRes.Value;
        var blocks = ResolveTextBlocks(textDto, pageFilter);

        // 3. Extract figures unless --no-figures or document has none
        var unpackedFigures = new List<UnpackedFigureRef>();
        string? signalPath = null;
        string? effectiveAssetsRel = null;

        if (!command.SkipFigures && doc.FigureCount > 0)
        {
            var matchingFigures = pageFilter is null
                ? doc.Figures
                : doc.Figures.Where(f => pageFilter.Contains(f.PageNumber)).ToList();

            if (matchingFigures.Count > 0)
            {
                IReadOnlyList<string>? selectors = pageFilter is null
                    ? null
                    : matchingFigures
                        .Select(f => !string.IsNullOrWhiteSpace(f.FigureId) ? f.FigureId : $"#f{f.Index}")
                        .ToList();

                var extractRes = await extractFiguresHandler.HandleAsync(
                    new ExtractPdfFiguresCommand(
                        WorkspaceDirectory: fullWorkspace,
                        PdfPath: effectiveTarget,
                        Selectors: selectors,
                        OutputSubdirectory: assetsRel,
                        Format: format,
                        IncludeCaption: false,
                        ObfuscateAllLabels: command.ObfuscateLabels,
                        IncludeMetadata: true,
                        ConfidenceThreshold: command.ConfidenceThreshold,
                        Source: command.Source,
                        EmitSignal: !command.SuppressSignal,
                        SuppressSignal: command.SuppressSignal,
                        RetainDatabase: true,
                        DetectLabelsMetadataOnly: !command.ObfuscateLabels,
                        SourcePdfPath: fullPdf),
                    cancellationToken);

                if (!extractRes.IsSuccess)
                    return extractRes.Error!;

                signalPath = extractRes.Value.SignalFilePath;
                effectiveAssetsRel = assetsRel;

                foreach (var fig in extractRes.Value.Figures)
                {
                    var (cleanCap, capReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(fig.Caption);
                    var (cleanLbl, lblReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(fig.Label);
                    bool maskReview = fig.Masks?.Any(m => PdfTextNormalizer.NormalizeLigaturesAndCheckReview(m.LabelText).NeedsReview) == true;

                    unpackedFigures.Add(new UnpackedFigureRef(
                        FigureId: fig.FigureId,
                        FigureNumber: fig.FigureNumber,
                        PageNumber: fig.PageNumber,
                        ImagePath: fig.ImagePath,
                        MasksPath: fig.MasksPath,
                        Caption: cleanCap,
                        Label: cleanLbl,
                        MaskCount: fig.Masks?.Count ?? 0,
                        NeedsReview: capReview || lblReview || maskReview));
                }

                if (unpackedFigures.Any(f => f.NeedsReview))
                    warnings.Add("One or more extracted captions or mask labels contain possible PDF ligature/OCR glitches (needsReview: true). Proofread before embedding.");
            }
        }

        // 4. Partition blocks and attach figures according to --pattern
        var docTitle = string.IsNullOrWhiteSpace(doc.Title)
            ? Path.GetFileNameWithoutExtension(fullPdf)
            : doc.Title.Trim();

        var buckets = pattern switch
        {
            "pages" => BuildPageBuckets(blocks, unpackedFigures, doc.PageCount),
            "single" => BuildSingleBucket(docTitle, blocks, unpackedFigures, doc.PageCount),
            _ => BuildSectionBuckets(docTitle, blocks, unpackedFigures, doc.PageCount)
        };

        // 5. Write arranged Markdown files, INDEX.md, and manifest.json
        Directory.CreateDirectory(fullSourcesDir);
        var contentSubdir = pattern switch
        {
            "pages" => "pages",
            "sections" => "sections",
            _ => string.Empty
        };
        if (!string.IsNullOrWhiteSpace(contentSubdir))
            Directory.CreateDirectory(Path.Combine(fullSourcesDir, contentSubdir));

        var utf8NoBom = new UTF8Encoding(false);
        var sectionItems = new List<UnpackedSectionItem>(buckets.Count);
        int totalWords = 0;
        int totalTokens = 0;
        var sourcePdfName = Path.GetFileName(fullPdf);

        for (int i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            int idx = i + 1;
            var fileName = BuildBucketFileName(pattern, idx, b);
            var relPath = string.IsNullOrWhiteSpace(contentSubdir)
                ? $"{sourcesRel}/{fileName}"
                : $"{sourcesRel}/{contentSubdir}/{fileName}";
            var fullFilePath = Path.Combine(fullWorkspace, relPath.Replace('/', Path.DirectorySeparatorChar));

            var markdown = RenderBucketMarkdown(b, sourcePdfName);
            await File.WriteAllTextAsync(fullFilePath, markdown, utf8NoBom, cancellationToken);

            int words = CountWords(markdown);
            int tokens = TokenEstimator.EstimateTokens(markdown);
            totalWords += words;
            totalTokens += tokens;

            sectionItems.Add(new UnpackedSectionItem(
                Index: idx,
                Id: b.Id,
                Title: b.Title,
                HeadingLevel: b.HeadingLevel,
                PageStart: b.PageStart,
                PageEnd: b.PageEnd,
                FilePath: relPath,
                WordCount: words,
                ApproximateTokens: tokens,
                Subheadings: b.Subheadings.Count > 0 ? b.Subheadings : null,
                Figures: b.Figures.Count > 0 ? b.Figures : null));
        }

        var indexRel = $"{sourcesRel}/INDEX.md";
        var indexFull = Path.Combine(fullWorkspace, indexRel.Replace('/', Path.DirectorySeparatorChar));
        var indexMd = RenderIndexMarkdown(docTitle, sourcePdfName, pattern, doc.PageCount, sectionItems, unpackedFigures.Count);
        await File.WriteAllTextAsync(indexFull, indexMd, utf8NoBom, cancellationToken);

        var manifestRel = $"{sourcesRel}/manifest.json";
        var manifestFull = Path.Combine(fullWorkspace, manifestRel.Replace('/', Path.DirectorySeparatorChar));

        var response = new UnpackPdfResponse(
            DocumentId: doc.DocumentId,
            Title: docTitle,
            SourcePdfPath: PathConfinement.TryResolveInsideAllowingAbsolute(fullWorkspace, fullPdf, out _)
                ? Path.GetRelativePath(fullWorkspace, fullPdf).Replace('\\', '/')
                : fullPdf,
            WorkspacePath: fullWorkspace,
            Pattern: pattern,
            PageCount: doc.PageCount,
            ManifestPath: manifestRel,
            IndexPath: indexRel,
            SourcesDirectory: sourcesRel,
            AssetsDirectory: effectiveAssetsRel,
            SectionCount: sectionItems.Count,
            FigureCount: unpackedFigures.Count,
            TotalWords: totalWords,
            ApproximateTokens: totalTokens,
            Sections: sectionItems,
            SignalPath: signalPath,
            Warnings: warnings.Count > 0 ? warnings : null);

        var manifestJson = JsonSerializer.Serialize(response, MeloberryJsonOptions.LenientCamelCase) + "\n";
        await File.WriteAllTextAsync(manifestFull, manifestJson, utf8NoBom, cancellationToken);

        return response;
    }

    private sealed class SectionBucket(string id, string title, int? headingLevel, int pageStart)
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

    private static List<PdfTextBlockDto> ResolveTextBlocks(PdfExtractedTextDto textDto, HashSet<int>? pageFilter)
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

    private static List<SectionBucket> BuildSectionBuckets(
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

        // Split on the top heading level (or top 2 levels if there is only a single H1 document title)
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

                // If the previous bucket only held a single top-level title heading with no body, promote this as a real section too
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

    private static List<SectionBucket> BuildPageBuckets(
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

    private static List<SectionBucket> BuildSingleBucket(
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

    private static string BuildBucketFileName(string pattern, int index, SectionBucket bucket)
    {
        if (pattern == "single")
            return "document.md";
        if (pattern == "pages")
            return $"page_{bucket.PageStart:D3}.md";

        var slug = RefKeyValidator.Slugify(bucket.Title, $"section_{index:D2}");
        return $"{index:D2}_{slug}.md";
    }

    private static string RenderBucketMarkdown(SectionBucket bucket, string sourcePdfName)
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
                    : (!string.IsNullOrWhiteSpace(fig.FigureNumber) ? $"Figure {fig.FigureNumber}" : fig.FigureId);
                var reviewTag = fig.NeedsReview ? " *(needsReview: proofread OCR/ligatures)*" : string.Empty;
                sb.AppendLine($"- **{label}** (p.{fig.PageNumber}, id: `{fig.FigureId}`){reviewTag}");
                if (!string.IsNullOrWhiteSpace(fig.ImagePath))
                    sb.AppendLine($"  - Image: `{fig.ImagePath}`");
                if (!string.IsNullOrWhiteSpace(fig.MasksPath))
                    sb.AppendLine($"  - Masks: `{fig.MasksPath}` ({fig.MaskCount} label box(es))");
                if (!string.IsNullOrWhiteSpace(fig.Caption))
                    sb.AppendLine($"  - Caption: {fig.Caption}");
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    private static string RenderIndexMarkdown(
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

    private static bool IsHeadingBlock(PdfTextBlockDto block) =>
        string.Equals(block.Kind, "heading", StringComparison.OrdinalIgnoreCase) ||
        block.HeadingLevel.HasValue;

    private static int CountWords(string text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : WordSplitRegex.Matches(text).Count;

    private static bool TryParsePageFilter(string? rawPages, out HashSet<int>? pages, out string? error)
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
}
