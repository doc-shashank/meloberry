using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meloberry.Application.Kernel;
using Meloberry.Application.LiveSync;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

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
    string Source = "cli",
    int SplitLevel = 2,
    int FolderThreshold = 2,
    string? HeadingQuery = null,
    string AssetLayout = "assigned",
    string TableFormat = "both",
    bool EmitCoords = false,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool SplitPanels = false,
    bool PreserveVectors = false);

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
    bool NeedsReview,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Category = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? MarkdownPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? CoordsPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? VectorSvgPath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ParentFigureId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? PanelLabel = null);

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
    IReadOnlyList<string>? Warnings = null,
    bool UsedSinglePassBundle = false);

public sealed class UnpackPdfHandler(
    IPdfFigureExtractionPort pdfPort,
    ExtractPdfFiguresHandler extractFiguresHandler,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IChainTransactionManager? transactionManager = null,
    IUploadVaultStore? uploadVaultStore = null,
    IBuildSignalWriter? signalWriter = null,
    ISignalPolicy? signalPolicy = null,
    IWorkspaceEventBus? eventBus = null)
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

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

        if (!UnpackPdfFormatting.TryParsePageFilter(command.Pages, out var pageFilter, out var pageErr))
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

        if (!PathConfinement.TryResolveInside(fullWorkspace, assetsRel, out var fullAssetsDir))
            return new Error("Pdf.InvalidOutputPath", $"Assets directory '{assetsRel}' must stay inside the active workspace.", ErrorType.Validation);

        VaultAssetRecord? vaultAsset = uploadVaultStore is not null
            ? await uploadVaultStore.FindAssetByFileHashAsync(fullPdf, cancellationToken)
            : null;

        using var tx = transactionManager?.Begin();
        transactionManager?.NotifyDirectoryMutating(fullSourcesDir);
        transactionManager?.NotifyWorkspaceMutating(fullWorkspace);

        // Preferred path: single-pass MELOMG `bundle` when label obfuscation and confidence override are not requested
        // and no custom separate assets directory override is demanded.
        bool canTrySinglePassBundle = !command.ObfuscateLabels &&
                                      !command.ConfidenceThreshold.HasValue &&
                                      string.IsNullOrWhiteSpace(command.AssetsSubdirectory);

        if (canTrySinglePassBundle)
        {
            var bundleTarget = !string.IsNullOrWhiteSpace(vaultAsset?.MelomgCacheKey)
                ? vaultAsset.MelomgCacheKey!
                : fullPdf;

            var splitMode = pattern switch
            {
                "pages" => "page",
                "single" => "none",
                _ => "heading"
            };

            PdfBundleRequest BuildBundleReq(string target) => new(
                Target: target,
                OutputDirectory: fullSourcesDir,
                SplitMode: splitMode,
                SplitLevel: Math.Clamp(command.SplitLevel, 1, 6),
                FolderThreshold: Math.Clamp(command.FolderThreshold, 1, 6),
                HeadingQuery: command.HeadingQuery,
                Pages: command.Pages,
                IncludeImages: !command.SkipFigures,
                AssetLayout: string.IsNullOrWhiteSpace(command.AssetLayout) ? "assigned" : command.AssetLayout.Trim(),
                TableFormat: string.IsNullOrWhiteSpace(command.TableFormat) ? "both" : command.TableFormat.Trim(),
                Format: format,
                EmitCoords: command.EmitCoords,
                TightLabelMasks: command.TightLabelMasks,
                MaskPaddingPx: command.MaskPaddingPx,
                SplitPanels: command.SplitPanels,
                PreserveVectors: command.PreserveVectors,
                RetainDatabase: true);

            var bundleRes = await pdfPort.BundleDocumentAsync(BuildBundleReq(bundleTarget), onProgress: null, cancellationToken);
            if (!bundleRes.IsSuccess && !string.Equals(bundleTarget, fullPdf, StringComparison.Ordinal) &&
                bundleRes.Error?.Type == ErrorType.NotFound)
            {
                bundleRes = await pdfPort.BundleDocumentAsync(BuildBundleReq(fullPdf), onProgress: null, cancellationToken);
            }

            if (bundleRes.IsSuccess)
            {
                var mapped = await FinalizeBundleUnpackAsync(
                    bundleRes.Value, command, fullWorkspace, fullPdf, sourcesRel, fullSourcesDir, pattern, vaultAsset, cancellationToken);
                tx?.Commit();
                return mapped;
            }

            // If bundle failed for a real reason (not simply Unavailable in a minimal host/fake), surface the error
            if (!string.Equals(bundleRes.Error?.Code, "PdfExtraction.Unavailable", StringComparison.OrdinalIgnoreCase))
            {
                tx?.Rollback();
                return bundleRes.Error!;
            }
        }

        // Fallback multi-step pipeline (used when label obfuscation is requested, confidence override is specified,
        // custom assets directory is specified, or host implements only Ingest/Text/Extract).
        var fallbackRes = await RunMultiStepFallbackAsync(
            command, fullWorkspace, fullPdf, sourcesRel, fullSourcesDir, assetsRel, fullAssetsDir, pattern, format, pageFilter, vaultAsset, cancellationToken);

        if (!fallbackRes.IsSuccess)
        {
            tx?.Rollback();
            return fallbackRes.Error!;
        }

        tx?.Commit();
        return fallbackRes;
    }

    private async Task<UnpackPdfResponse> FinalizeBundleUnpackAsync(
        PdfBundleResultDto bundle,
        UnpackPdfCommand command,
        string fullWorkspace,
        string fullPdf,
        string sourcesRel,
        string fullSourcesDir,
        string pattern,
        VaultAssetRecord? vaultAsset,
        CancellationToken cancellationToken)
    {
        if (uploadVaultStore is not null && vaultAsset is not null && !string.IsNullOrWhiteSpace(bundle.DocumentId))
            await uploadVaultStore.SetMelomgCacheKeyAsync(vaultAsset.Sha256, bundle.DocumentId, cancellationToken);

        var warnings = new List<string>();
        var changedAssets = new List<string>();
        var sectionItems = new List<UnpackedSectionItem>(bundle.Sections.Count);
        int totalWords = 0;
        int totalTokens = 0;
        int totalFigures = 0;
        bool anyReview = false;

        foreach (var sec in bundle.Sections)
        {
            var contentRel = ToWorkspaceRelative(fullWorkspace, sec.ContentPath);
            string markdownText = File.Exists(sec.ContentPath)
                ? await File.ReadAllTextAsync(sec.ContentPath, cancellationToken)
                : string.Empty;

            int words = UnpackPdfFormatting.CountWords(markdownText);
            int tokens = TokenEstimator.EstimateTokens(markdownText);
            totalWords += words;
            totalTokens += tokens;

            var secFigures = new List<UnpackedFigureRef>(sec.Assets.Count);
            foreach (var asset in sec.Assets)
            {
                var (cleanCap, capReview) = PdfTextNormalizer.NormalizeLigaturesAndCheckReview(asset.Caption);
                if (capReview) anyReview = true;

                var relImg = ToOptionalWorkspaceRelative(fullWorkspace, asset.ImagePath);
                var relMd = ToOptionalWorkspaceRelative(fullWorkspace, asset.MarkdownPath);
                var relCoords = ToOptionalWorkspaceRelative(fullWorkspace, asset.CoordsPath);
                var relSvg = ToOptionalWorkspaceRelative(fullWorkspace, asset.VectorSvgPath);

                if (!string.IsNullOrWhiteSpace(relImg)) changedAssets.Add(relImg);
                if (!string.IsNullOrWhiteSpace(relMd)) changedAssets.Add(relMd);
                if (!string.IsNullOrWhiteSpace(relCoords)) changedAssets.Add(relCoords);
                if (!string.IsNullOrWhiteSpace(relSvg)) changedAssets.Add(relSvg);

                secFigures.Add(new UnpackedFigureRef(
                    FigureId: asset.FigureId,
                    FigureNumber: asset.FigureNumber,
                    PageNumber: asset.PageNumber,
                    ImagePath: relImg,
                    MasksPath: null,
                    Caption: cleanCap,
                    Label: !string.IsNullOrWhiteSpace(asset.FigureNumber) ? $"Figure {asset.FigureNumber}" : null,
                    MaskCount: 0,
                    NeedsReview: capReview,
                    Category: asset.Category,
                    MarkdownPath: relMd,
                    CoordsPath: relCoords,
                    VectorSvgPath: relSvg,
                    ParentFigureId: asset.ParentFigureId,
                    PanelLabel: asset.PanelLabel));
                totalFigures++;
            }

            sectionItems.Add(new UnpackedSectionItem(
                Index: sec.Index,
                Id: string.IsNullOrWhiteSpace(sec.Slug) ? $"sec_{sec.Index:D2}" : sec.Slug,
                Title: sec.Title,
                HeadingLevel: sec.Level > 0 ? sec.Level : null,
                PageStart: Math.Max(1, sec.StartPage),
                PageEnd: Math.Max(1, sec.EndPage),
                FilePath: contentRel,
                WordCount: words,
                ApproximateTokens: tokens,
                Subheadings: sec.ParentHeadings.Count > 0 ? sec.ParentHeadings : null,
                Figures: secFigures.Count > 0 ? secFigures : null));
        }

        if (anyReview)
            warnings.Add("One or more extracted captions contain possible PDF ligature/OCR glitches (needsReview: true). Proofread before embedding.");

        var docTitle = Path.GetFileNameWithoutExtension(fullPdf);
        var sourcePdfName = Path.GetFileName(fullPdf);

        Directory.CreateDirectory(fullSourcesDir);
        var indexRel = $"{sourcesRel}/INDEX.md";
        var indexFull = Path.Combine(fullWorkspace, indexRel.Replace('/', Path.DirectorySeparatorChar));
        var indexMd = UnpackPdfFormatting.RenderIndexMarkdown(docTitle, sourcePdfName, pattern, bundle.PageCount, sectionItems, totalFigures);
        await File.WriteAllTextAsync(indexFull, indexMd, Utf8NoBom, cancellationToken);

        var manifestRel = $"{sourcesRel}/manifest.json";
        var manifestFull = Path.Combine(fullWorkspace, manifestRel.Replace('/', Path.DirectorySeparatorChar));
        var effectiveAssetsRel = !string.IsNullOrWhiteSpace(bundle.BulkAssetsDirectory)
            ? ToOptionalWorkspaceRelative(fullWorkspace, bundle.BulkAssetsDirectory)
            : (totalFigures > 0 ? sourcesRel : null);

        string? signalPath = null;
        var distinctChanged = changedAssets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!command.SuppressSignal && distinctChanged.Count > 0)
        {
            var source = string.IsNullOrWhiteSpace(command.Source) ? "cli" : command.Source.Trim();
            if (signalWriter is not null)
            {
                signalPath = await signalWriter.WriteAssetsUpdatedSignalAsync(
                    new AssetsSignalRequest(
                        WorkspacePath: fullWorkspace,
                        ChangedRelativePaths: distinctChanged,
                        Source: source,
                        SignalDirectory: signalPolicy?.DefaultSignalDirectory ?? fullWorkspace),
                    cancellationToken);
            }
            eventBus?.PublishAssetsUpdated(new WorkspaceAssetsUpdatedEvent(fullWorkspace, distinctChanged, source));
        }

        var response = new UnpackPdfResponse(
            DocumentId: bundle.DocumentId,
            Title: docTitle,
            SourcePdfPath: PathConfinement.TryResolveInsideAllowingAbsolute(fullWorkspace, fullPdf, out _)
                ? Path.GetRelativePath(fullWorkspace, fullPdf).Replace('\\', '/')
                : fullPdf,
            WorkspacePath: fullWorkspace,
            Pattern: pattern,
            PageCount: bundle.PageCount,
            ManifestPath: manifestRel,
            IndexPath: indexRel,
            SourcesDirectory: sourcesRel,
            AssetsDirectory: effectiveAssetsRel,
            SectionCount: sectionItems.Count,
            FigureCount: totalFigures,
            TotalWords: totalWords,
            ApproximateTokens: totalTokens,
            Sections: sectionItems,
            SignalPath: signalPath,
            Warnings: warnings.Count > 0 ? warnings : null,
            UsedSinglePassBundle: true);

        var manifestJson = JsonSerializer.Serialize(response, MeloberryJsonOptions.LenientCamelCase) + "\n";
        await File.WriteAllTextAsync(manifestFull, manifestJson, Utf8NoBom, cancellationToken);
        return response;
    }

    private async Task<Result<UnpackPdfResponse>> RunMultiStepFallbackAsync(
        UnpackPdfCommand command,
        string fullWorkspace,
        string fullPdf,
        string sourcesRel,
        string fullSourcesDir,
        string assetsRel,
        string fullAssetsDir,
        string pattern,
        string format,
        HashSet<int>? pageFilter,
        VaultAssetRecord? vaultAsset,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        _ = fullAssetsDir;

        // 1. Index PDF via melomg (reusing Vault cache key when available)
        PdfDocumentSummaryDto? doc = null;
        if (!command.ConfidenceThreshold.HasValue &&
            vaultAsset is not null &&
            !string.IsNullOrWhiteSpace(vaultAsset.MelomgCacheKey))
        {
            var cachedRes = await pdfPort.GetDocumentSummaryAsync(vaultAsset.MelomgCacheKey, fullPdf, cancellationToken);
            if (cachedRes.IsSuccess && !string.IsNullOrWhiteSpace(cachedRes.Value.DocumentId))
                doc = cachedRes.Value;
        }

        if (doc is null)
        {
            var ingestRes = await pdfPort.IngestPdfAsync(
                fullPdf,
                fullWorkspace,
                command.ConfidenceThreshold,
                ct: cancellationToken);
            if (!ingestRes.IsSuccess)
                return ingestRes.Error!;
            doc = ingestRes.Value;

            if (uploadVaultStore is not null && vaultAsset is not null && !string.IsNullOrWhiteSpace(doc.DocumentId))
                await uploadVaultStore.SetMelomgCacheKeyAsync(vaultAsset.Sha256, doc.DocumentId, cancellationToken);
        }

        var effectiveTarget = !string.IsNullOrWhiteSpace(doc.DocumentId) ? doc.DocumentId : fullPdf;

        // 2. Extract structured text blocks
        var textRes = await pdfPort.ExtractTextAsync(
            effectiveTarget,
            pages: command.Pages,
            format: "json",
            includeCaptions: command.IncludeCaptions,
            headingQuery: command.HeadingQuery,
            ct: cancellationToken);
        if (!textRes.IsSuccess)
            return textRes.Error!;

        var blocks = UnpackPdfFormatting.ResolveTextBlocks(textRes.Value, pageFilter);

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
                        SourcePdfPath: fullPdf,
                        TableFormat: command.TableFormat,
                        EmitCoords: command.EmitCoords,
                        TightLabelMasks: command.TightLabelMasks,
                        MaskPaddingPx: command.MaskPaddingPx,
                        SplitPanels: command.SplitPanels,
                        PreserveVectors: command.PreserveVectors),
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
                        NeedsReview: capReview || lblReview || maskReview,
                        Category: fig.Category,
                        MarkdownPath: fig.OutputMarkdownPath,
                        CoordsPath: fig.CoordsJsonPath,
                        VectorSvgPath: fig.VectorSvgPath,
                        ParentFigureId: fig.ParentFigureId,
                        PanelLabel: fig.PanelLabel));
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
            "pages" => UnpackPdfFormatting.BuildPageBuckets(blocks, unpackedFigures, doc.PageCount),
            "single" => UnpackPdfFormatting.BuildSingleBucket(docTitle, blocks, unpackedFigures, doc.PageCount),
            _ => UnpackPdfFormatting.BuildSectionBuckets(docTitle, blocks, unpackedFigures, doc.PageCount)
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

        var sectionItems = new List<UnpackedSectionItem>(buckets.Count);
        int totalWords = 0;
        int totalTokens = 0;
        var sourcePdfName = Path.GetFileName(fullPdf);

        for (int i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            int idx = i + 1;
            var fileName = UnpackPdfFormatting.BuildBucketFileName(pattern, idx, b);
            var relPath = string.IsNullOrWhiteSpace(contentSubdir)
                ? $"{sourcesRel}/{fileName}"
                : $"{sourcesRel}/{contentSubdir}/{fileName}";
            var fullFilePath = Path.Combine(fullWorkspace, relPath.Replace('/', Path.DirectorySeparatorChar));

            var markdown = UnpackPdfFormatting.RenderBucketMarkdown(b, sourcePdfName);
            await File.WriteAllTextAsync(fullFilePath, markdown, Utf8NoBom, cancellationToken);

            int words = UnpackPdfFormatting.CountWords(markdown);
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
        var indexMd = UnpackPdfFormatting.RenderIndexMarkdown(docTitle, sourcePdfName, pattern, doc.PageCount, sectionItems, unpackedFigures.Count);
        await File.WriteAllTextAsync(indexFull, indexMd, Utf8NoBom, cancellationToken);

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
            Warnings: warnings.Count > 0 ? warnings : null,
            UsedSinglePassBundle: false);

        var manifestJson = JsonSerializer.Serialize(response, MeloberryJsonOptions.LenientCamelCase) + "\n";
        await File.WriteAllTextAsync(manifestFull, manifestJson, Utf8NoBom, cancellationToken);
        return response;
    }

    private static string ToWorkspaceRelative(string fullWorkspace, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var full = Path.GetFullPath(path);
        return PathConfinement.TryResolveInsideAllowingAbsolute(fullWorkspace, full, out _)
            ? PathConfinement.NormalizeRelativeAssetPath(Path.GetRelativePath(fullWorkspace, full)) ?? path
            : path.Replace('\\', '/');
    }

    private static string? ToOptionalWorkspaceRelative(string fullWorkspace, string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : ToWorkspaceRelative(fullWorkspace, path);
}
