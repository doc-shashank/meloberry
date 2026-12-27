using Meloberry.Application.Pdf.Models;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Models;
using Meloberry.Infrastructure.Kernel;

namespace Meloberry.Infrastructure.Pdf.Models;

/// <summary>
/// Manages the curated ONNX layout model catalog, supporting single-file and multi-file
/// sidecar bundles (<c>.onnx</c> + <c>.onnx.data</c> + <c>.names.json</c>) with pinned SHA-256
/// verification, atomic staging/commit, and full rollback on any failure.
/// </summary>
public sealed class LayoutModelCatalogService(
    PdfInfrastructureOptions options,
    OnnxProtobufEngine onnxEngine) : ILayoutModelCatalogService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IReadOnlyList<LayoutModelCatalogDescriptor> GetDescriptors() =>
        BuildDescriptors(options);

    public Task<IReadOnlyList<LayoutModelCatalogEntryDto>> ListCatalogEntriesAsync(
        OnnxModelProfile activeProfile,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var descriptors = BuildDescriptors(options);
        string? activeId = InferCatalogModelId(activeProfile);
        var entries = new List<LayoutModelCatalogEntryDto>(descriptors.Count);

        foreach (var d in descriptors)
        {
            if (d.IsBuiltInFallback)
            {
                bool isActive = string.Equals(activeId, d.Id, StringComparison.OrdinalIgnoreCase);
                entries.Add(new LayoutModelCatalogEntryDto(
                    Id: d.Id,
                    DisplayName: d.DisplayName,
                    Description: d.Description,
                    RecommendedFor: d.RecommendedFor,
                    InputWidth: d.InputWidth,
                    InputHeight: d.InputHeight,
                    IsBuiltInFallback: true,
                    IsDefaultRecommended: d.IsDefaultRecommended,
                    IsInstalled: true,
                    IsActive: isActive,
                    EstimatedBytes: 0,
                    InstalledBytes: 0,
                    PrimaryModelPath: string.Empty,
                    Artifacts: []));
                continue;
            }

            var artifactDtos = new List<LayoutModelCatalogArtifactDto>(d.Artifacts.Count);
            bool allInstalled = d.Artifacts.Count > 0;
            long estimatedBytes = 0;
            long installedBytes = 0;
            string? primaryPath = null;

            foreach (var art in d.Artifacts)
            {
                string destPath = Path.Combine(options.OnnxModelsDirectory, art.FileName);
                if (art.IsPrimaryOnnx)
                    primaryPath = destPath;

                estimatedBytes += art.EstimatedBytes;
                bool exists = File.Exists(destPath);
                long fileBytes = exists ? new FileInfo(destPath).Length : 0;
                if (!exists || fileBytes <= 0)
                    allInstalled = false;
                else
                    installedBytes += fileBytes;

                artifactDtos.Add(new LayoutModelCatalogArtifactDto(
                    FileName: art.FileName,
                    EstimatedBytes: art.EstimatedBytes,
                    IsPrimaryOnnx: art.IsPrimaryOnnx,
                    IsClassNamesSidecar: art.IsClassNamesSidecar,
                    IsInstalled: exists && fileBytes > 0,
                    InstalledBytes: fileBytes));
            }

            bool isModelActive = string.Equals(activeId, d.Id, StringComparison.OrdinalIgnoreCase);
            entries.Add(new LayoutModelCatalogEntryDto(
                Id: d.Id,
                DisplayName: d.DisplayName,
                Description: d.Description,
                RecommendedFor: d.RecommendedFor,
                InputWidth: d.InputWidth,
                InputHeight: d.InputHeight,
                IsBuiltInFallback: false,
                IsDefaultRecommended: d.IsDefaultRecommended,
                IsInstalled: allInstalled,
                IsActive: isModelActive,
                EstimatedBytes: estimatedBytes,
                InstalledBytes: installedBytes,
                PrimaryModelPath: primaryPath,
                Artifacts: artifactDtos));
        }

        return Task.FromResult<IReadOnlyList<LayoutModelCatalogEntryDto>>(entries);
    }

    public async Task<Result<string>> EnsureCatalogModelInstalledAsync(
        string catalogModelId,
        Action<string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var descriptor = BuildDescriptors(options)
            .FirstOrDefault(d => string.Equals(d.Id, catalogModelId?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (descriptor is null)
            return ModelErrors.CatalogModelNotFound(catalogModelId ?? string.Empty);

        if (descriptor.IsBuiltInFallback)
            return Result<string>.Success(string.Empty);

        var primaryArtifact = descriptor.Artifacts.FirstOrDefault(a => a.IsPrimaryOnnx);
        if (primaryArtifact is null)
            return ModelErrors.CatalogDownloadFailed(descriptor.Id, "Catalog descriptor has no primary ONNX artifact.");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            string primaryFinalPath = Path.Combine(options.OnnxModelsDirectory, primaryArtifact.FileName);
            if (await VerifyInstalledBundleAsync(descriptor, cancellationToken))
            {
                onProgress?.Invoke($"Using installed model {descriptor.DisplayName}.");
                return Result<string>.Success(primaryFinalPath);
            }

            Directory.CreateDirectory(options.OnnxModelsDirectory);
            string batchToken = Guid.NewGuid().ToString("N");
            var stagedFiles = new List<(LayoutModelArtifactSpec Spec, string StagedPath, string FinalPath)>();
            var backups = new List<(string FinalPath, string BackupPath)>();
            var committedFinals = new List<string>();
            bool committed = false;

            void Rollback()
            {
                foreach (var (_, stagedPath, _) in stagedFiles)
                    PathFileHelpers.TryDeleteFileSilent(stagedPath);

                if (!committed)
                {
                    foreach (var finalPath in committedFinals)
                        PathFileHelpers.TryDeleteFileSilent(finalPath);

                    foreach (var (finalPath, backupPath) in backups)
                    {
                        if (File.Exists(backupPath))
                        {
                            try { File.Move(backupPath, finalPath, overwrite: true); } catch { }
                        }
                    }
                }

                foreach (var (_, backupPath) in backups)
                    PathFileHelpers.TryDeleteFileSilent(backupPath);
            }

            try
            {
                using var sharedHttp = RuntimePackageDownloader.CreateHttpClient(options, options.AutoInstallConnectTimeout);

                for (int i = 0; i < descriptor.Artifacts.Count; i++)
                {
                    var art = descriptor.Artifacts[i];
                    string finalPath = Path.Combine(options.OnnxModelsDirectory, art.FileName);
                    string stagedPath = Path.Combine(options.OnnxModelsDirectory, $".{art.FileName}.{batchToken}.part");
                    stagedFiles.Add((art, stagedPath, finalPath));

                    onProgress?.Invoke($"Downloading {descriptor.DisplayName} ({i + 1}/{descriptor.Artifacts.Count}: {art.FileName})...");
                    await RuntimePackageDownloader.DownloadToFileAsync(
                        options,
                        art.DownloadUrl,
                        stagedPath,
                        options.AutoInstallConnectTimeout,
                        art.ExpectedSha256,
                        onProgress,
                        art.FileName,
                        cancellationToken,
                        sharedHttp);

                    if (art.IsClassNamesSidecar)
                    {
                        var parsedNames = OnnxProtobufCodec.TryParseNamesJsonFile(stagedPath);
                        if (parsedNames is not { Count: > 0 })
                            throw new InvalidDataException($"Sidecar class map '{art.FileName}' is not a valid JSON class mapping.");
                    }
                }

                // Validate primary ONNX protobuf before committing any bundle file.
                var stagedPrimary = stagedFiles.Single(s => s.Spec.IsPrimaryOnnx);
                var inspected = await onnxEngine.InspectAndValidateModelAsync(stagedPrimary.StagedPath, cancellationToken);
                if (!inspected.IsSuccess)
                    throw new InvalidDataException(inspected.Error?.Description ?? "Primary ONNX model failed protobuf validation.");

                // Back up any pre-existing files so rollback restores the previous state cleanly.
                foreach (var (_, _, finalPath) in stagedFiles)
                {
                    if (File.Exists(finalPath))
                    {
                        string backupPath = $"{finalPath}.{batchToken}.bak";
                        File.Move(finalPath, backupPath, overwrite: true);
                        backups.Add((finalPath, backupPath));
                    }
                }

                // Commit all bundle artifacts together.
                foreach (var (_, stagedPath, finalPath) in stagedFiles)
                {
                    File.Move(stagedPath, finalPath, overwrite: true);
                    committedFinals.Add(finalPath);
                }

                committed = true;
                foreach (var (_, backupPath) in backups)
                    PathFileHelpers.TryDeleteFileSilent(backupPath);

                onProgress?.Invoke($"Verified and activated {descriptor.DisplayName}.");
                return Result<string>.Success(primaryFinalPath);
            }
            catch (OperationCanceledException)
            {
                Rollback();
                throw;
            }
            catch (Exception ex)
            {
                Rollback();
                return ModelErrors.CatalogDownloadFailed(descriptor.Id, ex.Message);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? InferCatalogModelId(OnnxModelProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.CatalogModelId))
            return profile.CatalogModelId;
        if (profile.IsBuiltIn)
            return OnnxModelProfile.BuiltInCatalogId;

        string candidateName = !string.IsNullOrWhiteSpace(profile.ModelPath)
            ? Path.GetFileName(profile.ModelPath)
            : profile.ModelName;

        foreach (var d in BuildDescriptors(options))
        {
            var primary = d.Artifacts.FirstOrDefault(a => a.IsPrimaryOnnx);
            if (primary is not null &&
                string.Equals(primary.FileName, candidateName, StringComparison.OrdinalIgnoreCase))
            {
                return d.Id;
            }
        }

        return null;
    }

    internal static IEnumerable<string> EnumerateManagedModelPaths(PdfInfrastructureOptions opts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (seen.Add(opts.PretrainedModelPath))
            yield return opts.PretrainedModelPath;

        foreach (var d in BuildDescriptors(opts))
        {
            foreach (var art in d.Artifacts)
            {
                string full = Path.Combine(opts.OnnxModelsDirectory, art.FileName);
                if (seen.Add(full))
                    yield return full;
            }
        }
    }

    private async Task<bool> VerifyInstalledBundleAsync(
        LayoutModelCatalogDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var art in descriptor.Artifacts)
            {
                string path = Path.Combine(options.OnnxModelsDirectory, art.FileName);
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length <= 0)
                    return false;

                if (!string.IsNullOrWhiteSpace(art.ExpectedSha256))
                {
                    string actualSha = RuntimePackageDownloader.ComputeSha256Hex(path);
                    if (!string.Equals(actualSha, art.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                if (art.IsPrimaryOnnx)
                {
                    var inspected = await onnxEngine.InspectAndValidateModelAsync(path, cancellationToken);
                    if (!inspected.IsSuccess)
                        return false;
                }
                else if (art.IsClassNamesSidecar)
                {
                    if (OnnxProtobufCodec.TryParseNamesJsonFile(path) is not { Count: > 0 })
                        return false;
                }
            }

            return descriptor.Artifacts.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static IReadOnlyList<LayoutModelCatalogDescriptor> BuildDescriptors(PdfInfrastructureOptions opts) =>
    [
        new LayoutModelCatalogDescriptor(
            Id: OnnxModelProfile.DocStructBenchCatalogId,
            DisplayName: "DocLayout-YOLO · DocStructBench (1024px — Academic & Papers)",
            Description: "Single self-contained ONNX model tuned for research papers, textbooks, equations, and figures.",
            RecommendedFor: "Academic & Papers",
            InputWidth: 1024,
            InputHeight: 1024,
            IsBuiltInFallback: false,
            IsDefaultRecommended: true,
            Artifacts:
            [
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.PretrainedModelName,
                    DownloadUrl: opts.PretrainedModelDownloadUrl,
                    ExpectedSha256: opts.ExpectedPretrainedModelSha256,
                    EstimatedBytes: 40_700_000,
                    IsPrimaryOnnx: true)
            ]),
        new LayoutModelCatalogDescriptor(
            Id: OnnxModelProfile.DocLayNetCatalogId,
            DisplayName: "DocLayout-YOLO · DocLayNet (Multi-Column Textbooks & General)",
            Description: "Multi-column layout model with external weights and DocLayNet 11-class sidecar map.",
            RecommendedFor: "Multi-Column Textbooks & General",
            InputWidth: 1024,
            InputHeight: 1024,
            IsBuiltInFallback: false,
            IsDefaultRecommended: false,
            Artifacts:
            [
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.DocLayNetModelName,
                    DownloadUrl: opts.DocLayNetModelDownloadUrl,
                    ExpectedSha256: opts.ExpectedDocLayNetModelSha256,
                    EstimatedBytes: 1_200_000,
                    IsPrimaryOnnx: true),
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.DocLayNetDataName,
                    DownloadUrl: opts.DocLayNetDataDownloadUrl,
                    ExpectedSha256: opts.ExpectedDocLayNetDataSha256,
                    EstimatedBytes: 40_500_000,
                    IsPrimaryOnnx: false),
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.DocLayNetNamesFileName,
                    DownloadUrl: opts.DocLayNetNamesDownloadUrl,
                    ExpectedSha256: opts.ExpectedDocLayNetNamesSha256,
                    EstimatedBytes: 512,
                    IsPrimaryOnnx: false,
                    IsClassNamesSidecar: true)
            ]),
        new LayoutModelCatalogDescriptor(
            Id: OnnxModelProfile.DynamicAspectCatalogId,
            DisplayName: "DocLayout-YOLO · Dynamic Aspect (Slides & Wide Pages)",
            Description: "Dynamic-shape aspect-preserving layout bundle for lecture slides and landscape sheets.",
            RecommendedFor: "Slides & Wide Pages",
            InputWidth: 1024,
            InputHeight: 1024,
            IsBuiltInFallback: false,
            IsDefaultRecommended: false,
            Artifacts:
            [
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.DynamicAspectModelName,
                    DownloadUrl: opts.DynamicAspectModelDownloadUrl,
                    ExpectedSha256: opts.ExpectedDynamicAspectModelSha256,
                    EstimatedBytes: 1_200_000,
                    IsPrimaryOnnx: true),
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.DynamicAspectDataName,
                    DownloadUrl: opts.DynamicAspectDataDownloadUrl,
                    ExpectedSha256: opts.ExpectedDynamicAspectDataSha256,
                    EstimatedBytes: 40_500_000,
                    IsPrimaryOnnx: false),
                new LayoutModelArtifactSpec(
                    FileName: PdfInfrastructureOptions.DynamicAspectNamesFileName,
                    DownloadUrl: opts.DynamicAspectNamesDownloadUrl,
                    ExpectedSha256: opts.ExpectedDynamicAspectNamesSha256,
                    EstimatedBytes: 512,
                    IsPrimaryOnnx: false,
                    IsClassNamesSidecar: true)
            ]),
        new LayoutModelCatalogDescriptor(
            Id: OnnxModelProfile.BuiltInCatalogId,
            DisplayName: "Built-in Geometric (Offline / Zero-GPU Fallback)",
            Description: "Zero-download pure heuristic geometry detector built into Meloberry.",
            RecommendedFor: "Offline / Zero-GPU Fallback",
            InputWidth: 640,
            InputHeight: 640,
            IsBuiltInFallback: true,
            IsDefaultRecommended: false,
            Artifacts: [])
    ];
}
