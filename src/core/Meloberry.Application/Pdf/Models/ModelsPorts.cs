using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Models;

namespace Meloberry.Application.Pdf.Models;

public interface IModelSettingsRepository
{
    Task<OnnxModelProfile> GetActiveModelProfileAsync(CancellationToken cancellationToken = default);
    Task SaveModelProfileAsync(OnnxModelProfile profile, CancellationToken cancellationToken = default);
    Task<OnnxModelProfile> ResetModelProfileAsync(CancellationToken cancellationToken = default);
}

public sealed record OnnxModelMetadata(
    string ModelName, string ModelPath, bool IsBuiltIn, long IrVersion, int OpsetVersion, string ProducerName,
    int InputWidth, int InputHeight, string InputTensorName, string OutputTensorName,
    IReadOnlyList<string> SupportedClasses, IReadOnlyList<string>? EmbeddedClasses = null);

public interface IOnnxModelInspector
{
    Task<OnnxModelProfile> GetBuiltInDefaultProfileAsync(CancellationToken cancellationToken = default);
    Task<Result<OnnxModelMetadata>> InspectAndValidateModelAsync(string modelPath, CancellationToken cancellationToken = default);
}

public sealed record OnnxRuntimeInstallRequest(string Provider = "directml", bool IncludeModel = true, bool Force = false);

public sealed record OnnxRuntimeFileEntry(string FileName, string FullPath, long SizeBytes, string Sha256);

public sealed record OnnxRuntimeStatus(
    bool IsInstalled, string InstalledProvider, string ActiveInferenceEngine, string? InstalledVersion,
    string RuntimeDirectory, string? ActiveModelName, string? ActiveModelPath, bool PretrainedModelInstalled,
    string PretrainedModelPath, long TotalInstalledBytes, IReadOnlyList<OnnxRuntimeFileEntry> Files,
    string? DiagnosticMessage = null);

public sealed record OnnxRuntimeUninstallResult(
    bool RemovedRuntime, bool RemovedPretrainedModel, int RemovedFileCount, long FreedBytes,
    string RuntimeDirectory, bool ResetModelToFallback, IReadOnlyList<string> PendingCleanupPaths);

public interface IOnnxRuntimeManager
{
    Task<OnnxRuntimeStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<Result<OnnxRuntimeStatus>> InstallAsync(
        OnnxRuntimeInstallRequest request, Action<string>? onProgress = null, CancellationToken cancellationToken = default);
    Task<Result<OnnxRuntimeUninstallResult>> UninstallAsync(bool keepModel = false, CancellationToken cancellationToken = default);
    Task<OnnxRuntimeStatus> EnsureReadyForInferenceAsync(
        bool allowAutoInstall, Action<string>? onProgress = null, bool requirePretrainedModel = true, CancellationToken cancellationToken = default);
}

public sealed record LayoutModelCatalogArtifactDto(
    string FileName,
    long EstimatedBytes,
    bool IsPrimaryOnnx,
    bool IsClassNamesSidecar,
    bool IsInstalled,
    long InstalledBytes);

public sealed record LayoutModelCatalogEntryDto(
    string Id,
    string DisplayName,
    string Description,
    string RecommendedFor,
    int InputWidth,
    int InputHeight,
    bool IsBuiltInFallback,
    bool IsDefaultRecommended,
    bool IsInstalled,
    bool IsActive,
    long EstimatedBytes,
    long InstalledBytes,
    string? PrimaryModelPath,
    IReadOnlyList<LayoutModelCatalogArtifactDto> Artifacts);

public sealed record ModelCatalogResponse(
    IReadOnlyList<LayoutModelCatalogEntryDto> Models,
    ModelInfoResponse ActiveModel,
    bool RuntimeInstalled,
    string? ActiveCatalogModelId);

public interface ILayoutModelCatalogService
{
    IReadOnlyList<LayoutModelCatalogDescriptor> GetDescriptors();
    Task<IReadOnlyList<LayoutModelCatalogEntryDto>> ListCatalogEntriesAsync(
        OnnxModelProfile activeProfile,
        CancellationToken cancellationToken = default);
    Task<Result<string>> EnsureCatalogModelInstalledAsync(
        string catalogModelId,
        Action<string>? onProgress = null,
        CancellationToken cancellationToken = default);
    string? InferCatalogModelId(OnnxModelProfile profile);
}
