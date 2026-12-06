using Meloberry.Domain.Common;

namespace Meloberry.Application.Abstractions;

public sealed record NormalizedMaskBoxDto(
    int Index,
    double X,
    double Y,
    double Width,
    double Height,
    string? LabelText,
    string Style);

public sealed record PdfExtractedFigureDto(
    string FigureId,
    int PageNumber,
    string ImagePath,
    int PixelWidth,
    int PixelHeight,
    string? Caption,
    string? Label,
    string? FigureNumber,
    IReadOnlyList<NormalizedMaskBoxDto> Masks);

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
    IReadOnlyList<PdfDocumentFigureOutlineDto> Figures);

public sealed record PdfExtractRequest(
    string Target,
    IReadOnlyList<string>? Selectors = null,
    string? OutputDirectory = null,
    string Format = "png",
    int? Dpi = null,
    int PaddingPx = 6,
    bool IncludeCaption = false,
    bool ObfuscateAllLabels = false,
    string? ObfuscateLabelPatterns = null,
    bool IgnoreSavedMasks = false,
    string? ObfuscateStyle = null,
    string? ObfuscateColorHex = null,
    bool IncludeMetadata = true,
    bool RetainDatabase = true,
    bool Offline = false,
    double? ConfidenceThreshold = null);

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

public interface IPdfFigureExtractionPort
{
    bool IsAvailable { get; }
    Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default);
    Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default);
    Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, CancellationToken ct = default);
    Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride, Action<PdfProgressDto>? onProgress, CancellationToken ct = default) =>
        IngestPdfAsync(pdfPath, workspaceDirectory, confidenceOverride, ct);
    Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, CancellationToken ct = default);
    Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, Action<PdfProgressDto>? onProgress, CancellationToken ct = default) =>
        ExtractFiguresAsync(request, ct);
    Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, CancellationToken ct = default);

    Task<Result<PdfCacheStatusDto>> GetCacheStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(Result<PdfCacheStatusDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "PDF figure extraction integration (MELOMG) is not available in this host.",
            ErrorType.Failure)));

    Task<Result<PdfCacheClearResultDto>> ClearCacheAsync(CancellationToken ct = default) =>
        Task.FromResult(Result<PdfCacheClearResultDto>.Failure(new Error(
            "PdfExtraction.Unavailable",
            "PDF figure extraction integration (MELOMG) is not available in this host.",
            ErrorType.Failure)));
}

public sealed class NullPdfFigureExtractionPort : IPdfFigureExtractionPort
{
    private static readonly Error UnavailableError = new(
        "PdfExtraction.Unavailable",
        "PDF figure extraction integration (MELOMG) is not available in this host.",
        ErrorType.Failure);

    public bool IsAvailable => false;

    public Task<Result<PdfRuntimeStatusDto>> GetRuntimeStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(Result<PdfRuntimeStatusDto>.Failure(UnavailableError));

    public Task<Result<PdfRuntimeStatusDto>> EnsureRuntimeAsync(string provider, bool includeModel, Action<string>? onProgress, CancellationToken ct = default) =>
        Task.FromResult(Result<PdfRuntimeStatusDto>.Failure(UnavailableError));

    public Task<Result<PdfDocumentSummaryDto>> IngestPdfAsync(string pdfPath, string workspaceDirectory, double? confidenceOverride = null, CancellationToken ct = default) =>
        Task.FromResult(Result<PdfDocumentSummaryDto>.Failure(UnavailableError));

    public Task<Result<IReadOnlyList<PdfExtractedFigureDto>>> ExtractFiguresAsync(PdfExtractRequest request, CancellationToken ct = default) =>
        Task.FromResult(Result<IReadOnlyList<PdfExtractedFigureDto>>.Failure(UnavailableError));

    public Task<Result<IReadOnlyList<NormalizedMaskBoxDto>>> AutoMaskFigureAsync(string figureId, CancellationToken ct = default) =>
        Task.FromResult(Result<IReadOnlyList<NormalizedMaskBoxDto>>.Failure(UnavailableError));
}
