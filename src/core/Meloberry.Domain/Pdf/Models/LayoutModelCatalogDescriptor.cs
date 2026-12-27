namespace Meloberry.Domain.Pdf.Models;

/// <summary>
/// Describes a single downloadable artifact inside a curated layout model bundle
/// (e.g., primary <c>.onnx</c>, external weights <c>.onnx.data</c>, or class map <c>.names.json</c>).
/// </summary>
public sealed record LayoutModelArtifactSpec(
    string FileName,
    string DownloadUrl,
    string? ExpectedSha256,
    long EstimatedBytes,
    bool IsPrimaryOnnx,
    bool IsClassNamesSidecar = false);

/// <summary>
/// Describes a curated layout detection model entry available in the Meloberry catalog.
/// </summary>
public sealed record LayoutModelCatalogDescriptor(
    string Id,
    string DisplayName,
    string Description,
    string RecommendedFor,
    int InputWidth,
    int InputHeight,
    bool IsBuiltInFallback,
    bool IsDefaultRecommended,
    IReadOnlyList<LayoutModelArtifactSpec> Artifacts);
