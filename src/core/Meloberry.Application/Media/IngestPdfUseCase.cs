using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record IngestPdfWithCacheCommand(
    string PdfPath,
    string WorkspaceDirectory,
    double? ConfidenceOverride = null,
    bool Refresh = false,
    Action<PdfProgressDto>? OnProgress = null);

public sealed record IngestPdfWithCacheResponse(
    PdfDocumentSummaryDto Summary,
    bool ReusedFromVaultCache,
    string? VaultSha256 = null);

/// <summary>
/// Indexes a PDF through <see cref="IPdfFigureExtractionPort"/> while transparently reusing
/// and persisting <c>MelomgCacheKey</c> entries inside <see cref="IUploadVaultStore"/> so
/// previously analyzed PDFs load instantaneously across study sessions.
/// </summary>
public sealed class IngestPdfWithCacheHandler(
    IPdfFigureExtractionPort pdfPort,
    IUploadVaultStore? uploadVaultStore = null)
{
    public async Task<Result<IngestPdfWithCacheResponse>> HandleAsync(
        IngestPdfWithCacheCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.PdfPath))
            return new Error("Pdf.InvalidPath", "Provide a PDF file path or document ID to index.", ErrorType.Validation);

        var target = command.PdfPath.Trim();
        VaultAssetRecord? vaultAsset = null;

        if (uploadVaultStore is not null && File.Exists(target))
        {
            vaultAsset = await uploadVaultStore.FindAssetByFileHashAsync(target, cancellationToken);
            if (!command.Refresh &&
                !command.ConfidenceOverride.HasValue &&
                vaultAsset is not null &&
                !string.IsNullOrWhiteSpace(vaultAsset.MelomgCacheKey))
            {
                var cachedRes = await pdfPort.GetDocumentSummaryAsync(vaultAsset.MelomgCacheKey, target, cancellationToken);
                if (cachedRes.IsSuccess)
                {
                    command.OnProgress?.Invoke(new PdfProgressDto(
                        Stage: "cache.hit",
                        Message: $"Reused cached MELOMG analysis ({vaultAsset.MelomgCacheKey}).",
                        Percent: 100));
                    return new IngestPdfWithCacheResponse(
                        Summary: cachedRes.Value,
                        ReusedFromVaultCache: true,
                        VaultSha256: vaultAsset.Sha256);
                }
            }
        }

        var ingestRes = await pdfPort.IngestPdfAsync(
            target,
            command.WorkspaceDirectory,
            command.ConfidenceOverride,
            command.Refresh,
            command.OnProgress,
            cancellationToken);

        if (!ingestRes.IsSuccess)
            return ingestRes.Error!;

        if (uploadVaultStore is not null &&
            vaultAsset is not null &&
            !string.IsNullOrWhiteSpace(ingestRes.Value.DocumentId))
        {
            await uploadVaultStore.SetMelomgCacheKeyAsync(
                vaultAsset.Sha256,
                ingestRes.Value.DocumentId,
                cancellationToken);
        }

        return new IngestPdfWithCacheResponse(
            Summary: ingestRes.Value,
            ReusedFromVaultCache: false,
            VaultSha256: vaultAsset?.Sha256);
    }
}
