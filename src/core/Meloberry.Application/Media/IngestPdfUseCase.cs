using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Media;

public sealed record IngestPdfWithCacheCommand(
    string PdfPath,
    string WorkspaceDirectory,
    double? ConfidenceOverride = null,
    bool Refresh = false,
    Action<PdfProgressDto>? OnProgress = null,
    string? Password = null,
    bool Offline = false);

public sealed record IngestPdfWithCacheResponse(
    PdfDocumentSummaryDto Summary,
    bool ReusedFromVaultCache,
    string? VaultSha256 = null);

/// <summary>
/// Indexes a PDF through <see cref="IPdfFigureExtractionPort"/> while transparently reusing
/// and persisting <c>PdfCacheKey</c> entries inside <see cref="IUploadVaultStore"/> so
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
                !string.IsNullOrWhiteSpace(vaultAsset.PdfCacheKey))
            {
                var cachedRes = await pdfPort.GetDocumentSummaryAsync(vaultAsset.PdfCacheKey, target, cancellationToken);
                if (cachedRes.IsSuccess)
                {
                    var activeModelName = await pdfPort.GetActiveModelNameAsync(cancellationToken);
                    bool modelMatches = string.IsNullOrWhiteSpace(activeModelName) ||
                        string.Equals(cachedRes.Value.ModelName, activeModelName, StringComparison.OrdinalIgnoreCase);
                    if (modelMatches)
                    {
                        command.OnProgress?.Invoke(new PdfProgressDto(
                            Stage: "cache.hit",
                            Message: $"Reused cached PDF analysis ({vaultAsset.PdfCacheKey}).",
                            Percent: 100));
                        return new IngestPdfWithCacheResponse(
                            Summary: cachedRes.Value,
                            ReusedFromVaultCache: true,
                            VaultSha256: vaultAsset.Sha256);
                    }
                }
            }
        }

        var ingestRes = (string.IsNullOrEmpty(command.Password) && !command.Offline)
            ? await pdfPort.IngestPdfAsync(
                target,
                command.WorkspaceDirectory,
                command.ConfidenceOverride,
                command.Refresh,
                command.OnProgress,
                cancellationToken)
            : await pdfPort.IngestPdfAsync(
                target,
                command.WorkspaceDirectory,
                command.ConfidenceOverride,
                command.Refresh,
                command.OnProgress,
                command.Password,
                command.Offline,
                cancellationToken);

        if (!ingestRes.IsSuccess)
            return ingestRes.Error!;

        if (uploadVaultStore is not null &&
            vaultAsset is not null &&
            !string.IsNullOrWhiteSpace(ingestRes.Value.DocumentId))
        {
            await uploadVaultStore.SetPdfCacheKeyAsync(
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
