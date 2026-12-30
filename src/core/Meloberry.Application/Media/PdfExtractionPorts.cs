using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record NormalizedMaskBoxDto(
    int Index,
    double X,
    double Y,
    double Width,
    double Height,
    string? LabelText,
    string Style,
    IReadOnlyList<double[]>? Polygon = null);

public sealed record PdfExtractedFigureDto(
    string FigureId,
    int PageNumber,
    string ImagePath,
    int PixelWidth,
    int PixelHeight,
    string? Caption,
    string? Label,
    string? FigureNumber,
    IReadOnlyList<NormalizedMaskBoxDto> Masks,
    string? Category = null,
    string? OutputMarkdownPath = null,
    string? CoordsJsonPath = null,
    string? VectorSvgPath = null,
    string? ParentFigureId = null,
    string? PanelLabel = null);

public sealed record PdfRuntimeStatusDto(
    bool IsInstalled,
    string InstalledProvider,
    string ActiveInferenceEngine,
    string? InstalledVersion,
    string RuntimeDirectory,
    string? ActiveModelName,
    string? ActiveModelPath,
    bool PretrainedModelInstalled,
    string PretrainedModelPath,
    long TotalInstalledBytes,
    string? DiagnosticMessage = null);

public sealed record PdfDocumentFigureOutlineDto(
    int Index,
    string FigureId,
    string? FigureNumber,
    int PageNumber,
    string Category,
    string Label,
    string? Caption);

public sealed record PdfVocabDto(
    string? Primary,
    IReadOnlyList<string> Prefixes,
    string Style,
    int Numbered,
    int Unnumbered);

public sealed record PdfAnomalyDto(
    string Code,
    string Severity,
    string Message,
    string? ExpectedNumber = null,
    IReadOnlyList<int>? SuspectPages = null,
    IReadOnlyList<string>? FigureIds = null);

public sealed record PdfDocumentSummaryDto(
    string DocumentId,
    string Title,
    string WorkspaceDirectory,
    string StoredPdfPath,
    int PageCount,
    int FigureCount,
    string ModelName,
    double ConfidenceThreshold,
    string InferenceEngine,
    IReadOnlyList<PdfDocumentFigureOutlineDto> Figures,
    PdfVocabDto? Vocab = null,
    IReadOnlyList<PdfAnomalyDto>? Anomalies = null,
    IReadOnlyList<int>? SuspectPages = null);

public sealed record PdfExtractRequest(
    string Target,
    IReadOnlyList<string>? Selectors = null,
    string? OutputDirectory = null,
    string Format = "png",
    int? Dpi = null,
    int? PaddingPx = 6,
    bool IncludeCaption = false,
    bool ObfuscateAllLabels = false,
    string? ObfuscateLabelPatterns = null,
    bool IgnoreSavedMasks = false,
    string? ObfuscateStyle = null,
    string? ObfuscateColorHex = null,
    bool IncludeMetadata = true,
    bool RetainDatabase = true,
    bool Offline = false,
    double? ConfidenceThreshold = null,
    bool DetectLabelsMetadataOnly = false,
    string? TableFormat = null,
    bool EmitCoords = false,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool SplitPanels = false,
    bool PreserveVectors = false,
    bool UseSavedMasksOnly = false,
    bool UseOcrFallback = true,
    bool ForceOcr = false);

public sealed record PdfBundleRequest(
    string Target,
    string? OutputDirectory = null,
    string SplitMode = "heading",
    int SplitLevel = 2,
    int FolderThreshold = 2,
    string? HeadingQuery = null,
    string? Pages = null,
    bool IncludeImages = true,
    string AssetLayout = "assigned",
    string TableFormat = "both",
    string Format = "png",
    int? Dpi = null,
    string? Quality = null,
    bool EmitCoords = false,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool SplitPanels = false,
    bool PreserveVectors = false,
    bool RetainDatabase = true,
    bool Offline = false);

public sealed record PdfBundleAssetDto(
    string FigureId,
    string Category,
    string? FigureNumber,
    int PageNumber,
    string? Caption,
    string? ImagePath,
    string? MarkdownPath,
    string? CoordsPath,
    string? VectorSvgPath,
    string? ParentFigureId = null,
    string? PanelLabel = null);

public sealed record PdfBundleSectionDto(
    int Index,
    int Level,
    string Title,
    string Slug,
    bool IsFolder,
    IReadOnlyList<string> ParentHeadings,
    int StartPage,
    int EndPage,
    string ContentPath,
    string? FolderPath,
    int BlockCount,
    IReadOnlyList<PdfBundleAssetDto> Assets);

public sealed record PdfBundleResultDto(
    string DocumentId,
    string SourcePdfPath,
    string OutputDirectory,
    string SplitMode,
    int SplitLevel,
    int FolderThreshold,
    string AssetLayout,
    string TableFormat,
    int PageCount,
    int SectionCount,
    int AssetCount,
    string ManifestPath,
    string? BulkAssetsDirectory,
    IReadOnlyList<PdfBundleSectionDto> Sections);

public sealed record PdfCacheStatusDto(
    int CachedDocumentCount,
    int OrphanTempCount,
    int StaleRegistryCount,
    long TotalBytes,
    string CacheDirectory);

public sealed record PdfCacheClearResultDto(
    int RemovedDocuments,
    int RemovedTempDirs,
    int PrunedRegistryEntries,
    long FreedBytes,
    string CacheDirectory);

public sealed record PdfProgressDto(
    string Stage,
    string Message,
    int? Current = null,
    int? Total = null,
    int? Percent = null);

public sealed record PdfTextBlockDto(
    int Index,
    int PageNumber,
    string Kind,
    int? HeadingLevel,
    string Text,
    double FontSize,
    bool IsBold,
    bool IsItalic);

public sealed record PdfExtractedTextDto(
    string? DocumentId,
    string SourcePdfPath,
    int PageCount,
    string Format,
    int BlockCount,
    int HeadingCount,
    int ParagraphCount,
    bool FromCache,
    string? Markdown,
    IReadOnlyList<PdfTextBlockDto>? Blocks);

public interface IPdfFigureExtractionPort
{
    bool IsAvailable { get; }
    Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default);
    Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default);
    Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, bool force, Action<string>? onProgress, CancellationToken ct = default) =>
        EnsureRuntimeAsync(provider, includeModel, onProgress, ct);
    Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride = null,
        bool refresh = false,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default);
    Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride,
        bool refresh,
        Action<PdfProgressDto>? onProgress,
        string? password,
        CancellationToken ct = default) =>
        IngestPdfAsync(pdfPath, workspaceDirectory, confidenceOverride, refresh, onProgress, ct);
    Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride,
        bool refresh,
        Action<PdfProgressDto>? onProgress,
        string? password,
        bool offline,
        CancellationToken ct = default) =>
        IngestPdfAsync(pdfPath, workspaceDirectory, confidenceOverride, refresh, onProgress, password, ct);
    Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
        PdfExtractRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default);
    Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx = 6,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx,
        int? dpi,
        CancellationToken ct = default) =>
        AutoMaskFigureAsync(figureId, paddingPx, ct);

    Task<Result<PdfDocumentSummaryDto>> GetDocumentSummaryAsync(
        string documentId,
        string? sourcePdfPath = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result<PdfDocumentSummaryDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "Cached document outline lookup is not available in this host.",
            ErrorType.Failure)));

    Task<Result<PdfCacheStatusDto>> GetCacheStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(Result<PdfCacheStatusDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "PDF cache status is not available in this host.",
            ErrorType.Failure)));

    Task<Result<PdfCacheClearResultDto>> ClearCacheAsync(CancellationToken ct = default) =>
        Task.FromResult(Result<PdfCacheClearResultDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "PDF cache clearing is not available in this host.",
            ErrorType.Failure)));

    Task<Result<PdfExtractedTextDto>> ExtractTextAsync(
        string target,
        string? pages = null,
        string format = "markdown",
        bool includeCaptions = false,
        string? headingQuery = null,
        int? headingLevel = null,
        bool includeTables = true,
        CancellationToken ct = default) =>
        Task.FromResult(Result<PdfExtractedTextDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "PDF text extraction is not available in this host.",
            ErrorType.Failure)));

    Task<Result<PdfBundleResultDto>> BundleDocumentAsync(
        PdfBundleRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result<PdfBundleResultDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "PDF document bundling is not available in this host.",
            ErrorType.Failure)));

    Task<string?> GetActiveModelNameAsync(CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

public sealed class NullPdfFigureExtractionPort : IPdfFigureExtractionPort
{
    private static readonly Error UnavailableError = new(
        "PdfExtraction.Unavailable",
        "PDF figure extraction is not available in this host.",
        ErrorType.Failure);

    public bool IsAvailable => false;

    public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(Result<PdfRuntimeStatusDto>.Failure(UnavailableError));

    public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
        Task.FromResult(Result<PdfRuntimeStatusDto>.Failure(UnavailableError));

    public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(
        string pdfPath,
        string workspaceDirectory,
        double? confidenceOverride = null,
        bool refresh = false,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result<PdfDocumentSummaryDto>.Failure(UnavailableError));

    public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(
        PdfExtractRequest request,
        Action<PdfProgressDto>? onProgress = null,
        CancellationToken ct = default) =>
        Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Failure(UnavailableError));

    public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(
        string figureId,
        int paddingPx = 6,
        CancellationToken ct = default) =>
        Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Failure(UnavailableError));
}
