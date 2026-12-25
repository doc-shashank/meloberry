using Meloberry.Domain.Kernel;
using Meloberry.Domain.Pdf.Configuration;
using Meloberry.Domain.Pdf.Documents;
using Meloberry.Domain.Pdf.Extraction;

namespace Meloberry.Application.Pdf.Configuration;

public sealed record PdfDefaultsDto(
    string Format,
    int Dpi,
    string Quality,
    int PaddingPx,
    bool IncludeCaption,
    bool IncludeMetadata,
    bool EmitManifest,
    bool TightBounds,
    bool ExtractContour,
    string MaskStyle,
    string MaskColorHex,
    string MaskMode,
    bool PreferPolygonMasks,
    string DefaultProvider,
    bool AutoInstallRuntime,
    bool OfflineByDefault,
    string TextFormat,
    bool ExcludeHeadersFooters,
    bool DeHyphenate,
    bool NormalizeLigatures,
    bool TightLabelMasks = false,
    int MaskPaddingPx = ExtractionOptions.DefaultMaskPaddingPx,
    bool EmitCoords = false,
    string TableFormat = "image",
    bool SplitPanels = false,
    bool PreserveVectors = false)
{
    public static PdfDefaultsDto FromDomain(PdfExtractionDefaultsProfile p) => new(
        p.Format,
        p.Dpi,
        p.Quality,
        p.PaddingPx,
        p.IncludeCaption,
        p.IncludeMetadata,
        p.EmitManifest,
        p.TightBounds,
        p.ExtractContour,
        FigureLabelMask.FormatStyle(p.MaskStyle),
        p.MaskColorHex,
        p.MaskMode == MaskOutputMode.MetadataOnly ? "metadata-only" : "apply",
        p.PreferPolygonMasks,
        p.DefaultProvider,
        p.AutoInstallRuntime,
        p.OfflineByDefault,
        p.TextFormat,
        p.ExcludeHeadersFooters,
        p.DeHyphenate,
        p.NormalizeLigatures,
        p.TightLabelMasks,
        p.MaskPaddingPx,
        p.EmitCoords,
        ExtractionOptions.FormatTableFormat(p.TableFormat),
        p.SplitPanels,
        p.PreserveVectors);
}

public sealed record GetPdfDefaultsQuery();

public sealed class GetPdfDefaultsHandler(IPdfDefaultsRepository repository)
{
    public async Task<Result<PdfDefaultsDto>> HandleAsync(GetPdfDefaultsQuery query, CancellationToken cancellationToken = default)
    {
        var profile = await repository.GetDefaultsAsync(cancellationToken);
        return PdfDefaultsDto.FromDomain(profile);
    }
}

public sealed record UpdatePdfDefaultsCommand(
    string? Format = null,
    int? Dpi = null,
    string? Quality = null,
    int? PaddingPx = null,
    bool? IncludeCaption = null,
    bool? IncludeMetadata = null,
    bool? EmitManifest = null,
    bool? TightBounds = null,
    bool? ExtractContour = null,
    string? MaskStyle = null,
    string? MaskColorHex = null,
    string? MaskMode = null,
    bool? PreferPolygonMasks = null,
    string? DefaultProvider = null,
    bool? AutoInstallRuntime = null,
    bool? OfflineByDefault = null,
    string? TextFormat = null,
    bool? ExcludeHeadersFooters = null,
    bool? DeHyphenate = null,
    bool? NormalizeLigatures = null,
    bool? TightLabelMasks = null,
    int? MaskPaddingPx = null,
    bool? EmitCoords = null,
    string? TableFormat = null,
    bool? SplitPanels = null,
    bool? PreserveVectors = null);

public sealed class UpdatePdfDefaultsHandler(IPdfDefaultsRepository repository)
{
    public async Task<Result<PdfDefaultsDto>> HandleAsync(UpdatePdfDefaultsCommand command, CancellationToken cancellationToken = default)
    {
        var profile = await repository.GetDefaultsAsync(cancellationToken);
        var patchRes = profile.ApplyPatch(
            command.Format,
            command.Dpi,
            command.Quality,
            command.PaddingPx,
            command.IncludeCaption,
            command.IncludeMetadata,
            command.EmitManifest,
            command.TightBounds,
            command.ExtractContour,
            command.MaskStyle,
            command.MaskColorHex,
            command.MaskMode,
            command.PreferPolygonMasks,
            command.DefaultProvider,
            command.AutoInstallRuntime,
            command.OfflineByDefault,
            command.TextFormat,
            command.ExcludeHeadersFooters,
            command.DeHyphenate,
            command.NormalizeLigatures,
            command.TightLabelMasks,
            command.MaskPaddingPx,
            command.EmitCoords,
            command.TableFormat,
            command.SplitPanels,
            command.PreserveVectors);
        if (!patchRes.IsSuccess) return patchRes.Error!;

        await repository.SaveDefaultsAsync(profile, cancellationToken);
        return PdfDefaultsDto.FromDomain(profile);
    }
}

public sealed record ResetPdfDefaultsCommand();

public sealed class ResetPdfDefaultsHandler(IPdfDefaultsRepository repository)
{
    public async Task<Result<PdfDefaultsDto>> HandleAsync(ResetPdfDefaultsCommand command, CancellationToken cancellationToken = default)
    {
        var defaults = await repository.ResetDefaultsAsync(cancellationToken);
        return PdfDefaultsDto.FromDomain(defaults);
    }
}
