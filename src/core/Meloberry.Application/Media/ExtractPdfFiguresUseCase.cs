using Meloberry.Application.LiveSync;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record ExtractPdfFiguresCommand(
    string? WorkspaceDirectory,
    string PdfPath,
    IReadOnlyList<string>? Selectors,
    string? OutputSubdirectory = "assets/pdf",
    string Format = "png",
    bool IncludeCaption = false,
    bool ObfuscateAllLabels = false,
    double? ConfidenceThreshold = null,
    string Source = "cli",
    bool EmitSignal = true,
    bool SuppressSignal = false,
    string? SignalDirectory = null,
    string? ExplicitOutputDirectory = null,
    int? Dpi = null,
    int? PaddingPx = 6,
    string? ObfuscateLabelPatterns = null,
    bool IgnoreSavedMasks = false,
    string? ObfuscateStyle = null,
    string? ObfuscateColorHex = null,
    bool IncludeMetadata = false,
    bool RetainDatabase = false,
    bool Offline = false,
    Action<PdfProgressDto>? OnProgress = null,
    bool DetectLabelsMetadataOnly = false,
    string? SourcePdfPath = null,
    string? TableFormat = null,
    bool EmitCoords = false,
    bool TightLabelMasks = false,
    int? MaskPaddingPx = null,
    bool SplitPanels = false,
    bool PreserveVectors = false,
    bool UseSavedMasksOnly = false);

public sealed record ExtractedPdfFigureArtifact(
    string FigureId,
    int PageNumber,
    string? ImagePath,
    string? MasksPath,
    int PixelWidth,
    int PixelHeight,
    string? Caption,
    string? Label,
    string? FigureNumber,
    IReadOnlyList<NormalizedMaskBoxDto>? Masks,
    string? Category = null,
    string? OutputMarkdownPath = null,
    string? CoordsJsonPath = null,
    string? VectorSvgPath = null,
    string? ParentFigureId = null,
    string? PanelLabel = null);

public sealed record ExtractPdfFiguresResult(
    string WorkspaceDirectory,
    string OutputDirectory,
    IReadOnlyList<ExtractedPdfFigureArtifact> Figures,
    IReadOnlyList<string> ChangedRelativePaths,
    string? SignalFilePath,
    IReadOnlyList<PdfExtractedFigureDto>? RawFigures = null);

public sealed class ExtractPdfFiguresHandler(
    IPdfFigureExtractionPort pdfPort,
    IBuildSignalWriter? signalWriter = null,
    ISignalPolicy? signalPolicy = null,
    IWorkspaceEventBus? eventBus = null,
    IUploadVaultStore? uploadVaultStore = null)
{
    public async Task<Result<ExtractPdfFiguresResult>> HandleAsync(
        ExtractPdfFiguresCommand command,
        CancellationToken cancellationToken = default)
    {
        string fullWorkspace = string.Empty;
        bool hasWorkspace = !string.IsNullOrWhiteSpace(command.WorkspaceDirectory) && Directory.Exists(command.WorkspaceDirectory);
        if (hasWorkspace)
            fullWorkspace = Path.GetFullPath(command.WorkspaceDirectory!);

        string? fullOutDir = null;
        if (!string.IsNullOrWhiteSpace(command.ExplicitOutputDirectory))
        {
            fullOutDir = Path.GetFullPath(command.ExplicitOutputDirectory);
        }
        else if (!string.IsNullOrWhiteSpace(command.OutputSubdirectory))
        {
            if (!hasWorkspace)
                return new Error("Pdf.WorkspaceNotFound", $"Workspace directory '{command.WorkspaceDirectory}' does not exist.", ErrorType.NotFound);

            var relSubdir = command.OutputSubdirectory.Trim();
            if (!PathConfinement.TryResolveInside(fullWorkspace, relSubdir, out var resolvedOutDir))
                return new Error("Pdf.InvalidOutputPath", $"Output directory '{relSubdir}' escapes workspace root.", ErrorType.Validation);
            fullOutDir = resolvedOutDir;
        }
        else if (hasWorkspace)
        {
            fullOutDir = Path.Combine(fullWorkspace, "assets");
        }
        else if (File.Exists(command.PdfPath) || (!string.IsNullOrWhiteSpace(command.SourcePdfPath) && File.Exists(command.SourcePdfPath)))
        {
            var resolvedSourcePdf = File.Exists(command.PdfPath) ? command.PdfPath : command.SourcePdfPath!;
            var pdfFull = Path.GetFullPath(resolvedSourcePdf);
            var pdfDir = Path.GetDirectoryName(pdfFull) ?? Path.GetTempPath();
            var stem = Path.GetFileNameWithoutExtension(pdfFull);
            fullOutDir = Path.Combine(pdfDir, string.IsNullOrWhiteSpace(stem) ? "extracted_figures" : $"{stem}_figures");
        }
        else
        {
            fullOutDir = Path.Combine(Path.GetTempPath(), "meloberry-extracted-figures");
        }

        if (!string.IsNullOrWhiteSpace(command.PdfPath))
        {
            Directory.CreateDirectory(fullOutDir);
        }

        bool isSpecificFigureTarget = !string.IsNullOrWhiteSpace(command.PdfPath) &&
            (command.PdfPath.Trim().StartsWith("Fig_", StringComparison.Ordinal) ||
             command.PdfPath.Contains('#', StringComparison.Ordinal));
        IReadOnlyList<string> effectiveSelectors = command.Selectors is { Count: > 0 }
            ? command.Selectors
            : (isSpecificFigureTarget ? [] : ["all"]);

        // Attempt Vault cache reuse when target is a local PDF file and no confidence override is requested
        string effectiveTarget = command.PdfPath;
        bool usedVaultCacheKey = false;
        if (uploadVaultStore is not null &&
            !command.ConfidenceThreshold.HasValue &&
            !string.IsNullOrWhiteSpace(command.PdfPath) &&
            File.Exists(command.PdfPath))
        {
            var vaultAsset = await uploadVaultStore.FindAssetByFileHashAsync(command.PdfPath, cancellationToken);
            if (vaultAsset is not null && !string.IsNullOrWhiteSpace(vaultAsset.PdfCacheKey))
            {
                effectiveTarget = vaultAsset.PdfCacheKey;
                usedVaultCacheKey = true;
            }
        }

        PdfExtractRequest BuildRequest(string target) => new(
            Target: target,
            Selectors: effectiveSelectors,
            OutputDirectory: fullOutDir,
            Format: string.IsNullOrWhiteSpace(command.Format) ? string.Empty : command.Format.Trim().ToLowerInvariant(),
            Dpi: command.Dpi,
            PaddingPx: command.PaddingPx,
            IncludeCaption: command.IncludeCaption,
            ObfuscateAllLabels: command.ObfuscateAllLabels,
            ObfuscateLabelPatterns: command.ObfuscateLabelPatterns,
            IgnoreSavedMasks: command.IgnoreSavedMasks,
            ObfuscateStyle: command.ObfuscateStyle,
            ObfuscateColorHex: command.ObfuscateColorHex,
            IncludeMetadata: command.IncludeMetadata,
            RetainDatabase: command.RetainDatabase,
            Offline: command.Offline,
            ConfidenceThreshold: command.ConfidenceThreshold,
            DetectLabelsMetadataOnly: command.DetectLabelsMetadataOnly,
            TableFormat: command.TableFormat,
            EmitCoords: command.EmitCoords,
            TightLabelMasks: command.TightLabelMasks,
            MaskPaddingPx: command.MaskPaddingPx,
            SplitPanels: command.SplitPanels,
            PreserveVectors: command.PreserveVectors,
            UseSavedMasksOnly: command.UseSavedMasksOnly);

        var extractRes = await pdfPort.ExtractFiguresAsync(BuildRequest(effectiveTarget), command.OnProgress, cancellationToken);
        if (!extractRes.IsSuccess && usedVaultCacheKey && extractRes.Error?.Type == ErrorType.NotFound)
        {
            // Cached PDF Doc_* was pruned; transparently re-run against the PDF path
            extractRes = await pdfPort.ExtractFiguresAsync(BuildRequest(command.PdfPath), command.OnProgress, cancellationToken);
        }

        if (!extractRes.IsSuccess)
            return extractRes.Error!;

        var changedAssets = new List<string>();
        var artifacts = new List<ExtractedPdfFigureArtifact>(extractRes.Value.Count);
        foreach (var fig in extractRes.Value)
        {
            var relImg = hasWorkspace ? ToWorkspaceRelativeIfInside(fullWorkspace, fig.ImagePath) : null;
            if (!string.IsNullOrWhiteSpace(relImg))
                changedAssets.Add(relImg);

            var metaPath = !string.IsNullOrWhiteSpace(fig.ImagePath) ? Path.ChangeExtension(fig.ImagePath, ".meta.json") : null;
            string? resolvedSidecar = (!string.IsNullOrWhiteSpace(metaPath) && File.Exists(metaPath)) ? metaPath : null;
            string? relMasks = null;
            if (resolvedSidecar is not null)
            {
                relMasks = hasWorkspace ? ToWorkspaceRelativeIfInside(fullWorkspace, resolvedSidecar) : null;
                if (!string.IsNullOrWhiteSpace(relMasks))
                    changedAssets.Add(relMasks);
            }

            var relMd = hasWorkspace ? ToWorkspaceRelativeIfInside(fullWorkspace, fig.OutputMarkdownPath) : null;
            if (!string.IsNullOrWhiteSpace(relMd))
                changedAssets.Add(relMd);

            var relCoords = hasWorkspace ? ToWorkspaceRelativeIfInside(fullWorkspace, fig.CoordsJsonPath) : null;
            if (!string.IsNullOrWhiteSpace(relCoords))
                changedAssets.Add(relCoords);

            var relSvg = hasWorkspace ? ToWorkspaceRelativeIfInside(fullWorkspace, fig.VectorSvgPath) : null;
            if (!string.IsNullOrWhiteSpace(relSvg))
                changedAssets.Add(relSvg);

            artifacts.Add(new ExtractedPdfFigureArtifact(
                FigureId: fig.FigureId,
                PageNumber: fig.PageNumber,
                ImagePath: relImg ?? (string.IsNullOrWhiteSpace(fig.ImagePath) ? null : PathConfinement.NormalizeRelativeAssetPath(fig.ImagePath)),
                MasksPath: relMasks,
                PixelWidth: fig.PixelWidth,
                PixelHeight: fig.PixelHeight,
                Caption: fig.Caption,
                Label: fig.Label,
                FigureNumber: fig.FigureNumber,
                Masks: fig.Masks,
                Category: fig.Category,
                OutputMarkdownPath: relMd ?? (string.IsNullOrWhiteSpace(fig.OutputMarkdownPath) ? null : PathConfinement.NormalizeRelativeAssetPath(fig.OutputMarkdownPath)),
                CoordsJsonPath: relCoords ?? (string.IsNullOrWhiteSpace(fig.CoordsJsonPath) ? null : PathConfinement.NormalizeRelativeAssetPath(fig.CoordsJsonPath)),
                VectorSvgPath: relSvg ?? (string.IsNullOrWhiteSpace(fig.VectorSvgPath) ? null : PathConfinement.NormalizeRelativeAssetPath(fig.VectorSvgPath)),
                ParentFigureId: fig.ParentFigureId,
                PanelLabel: fig.PanelLabel));
        }

        var distinctChanged = changedAssets.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? signalPath = null;
        bool shouldSignal = hasWorkspace && !command.SuppressSignal &&
            (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || signalPolicy?.IsAutoSignalEnabled == true);
        if (shouldSignal && distinctChanged.Count > 0)
        {
            var source = string.IsNullOrWhiteSpace(command.Source) ? "cli" : command.Source.Trim();
            if (signalWriter is not null)
            {
                signalPath = await signalWriter.WriteAssetsUpdatedSignalAsync(
                    new AssetsSignalRequest(
                        WorkspacePath: fullWorkspace,
                        ChangedRelativePaths: distinctChanged,
                        Source: source,
                        SignalDirectory: string.IsNullOrWhiteSpace(command.SignalDirectory)
                            ? (signalPolicy?.DefaultSignalDirectory ?? fullWorkspace)
                            : command.SignalDirectory),
                    cancellationToken);
            }

            eventBus?.PublishAssetsUpdated(new WorkspaceAssetsUpdatedEvent(fullWorkspace, distinctChanged, source));
        }

        return new ExtractPdfFiguresResult(
            fullWorkspace,
            fullOutDir ?? string.Empty,
            artifacts,
            distinctChanged,
            signalPath,
            extractRes.Value);
    }

    private static string? ToWorkspaceRelativeIfInside(string workspaceDir, string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return null;

        var full = Path.GetFullPath(fullPath);
        return PathConfinement.TryResolveInsideAllowingAbsolute(workspaceDir, full, out _)
            ? PathConfinement.NormalizeRelativeAssetPath(Path.GetRelativePath(workspaceDir, full))
            : null;
    }
}
