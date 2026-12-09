using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

internal static class DiagramExploreMaterializer
{
    public static async Task<Result<string>> MaterializeCanonicalPayloadAsync(
        DiagramExplorePayload parsed,
        string resolvedImagePath,
        string? fallbackTitle,
        string? fallbackCaption,
        string compAssetDir,
        string specRootDir,
        string cwd,
        CancellationToken ct)
    {
        IReadOnlyList<DiagramHotspot> hotspots = parsed.Hotspots ?? [];
        if (!string.IsNullOrWhiteSpace(parsed.SourceMasksPath))
        {
            var sidecarRes = JsonQuestionMaterializer.ResolveConfinedSidecarFile(parsed.SourceMasksPath, compAssetDir, specRootDir, cwd);
            if (!sidecarRes.IsSuccess) return sidecarRes.Error!;

            var rawSidecar = await File.ReadAllTextAsync(sidecarRes.Value, ct);
            var boxesRes = Phase2PayloadRules.ParseMaskSidecarJson(rawSidecar);
            if (!boxesRes.IsSuccess) return boxesRes.Error!;

            var annotations = hotspots
                .Where(h => h is not null)
                .Select(h => new DiagramHotspotAnnotation(h.Label ?? string.Empty, h.Note ?? string.Empty))
                .ToList();
            var resolvedHotspots = Phase3PayloadRules.ResolveHotspotsFromSidecar(boxesRes.Value, annotations);
            if (!resolvedHotspots.IsSuccess) return resolvedHotspots.Error!;
            hotspots = resolvedHotspots.Value;
        }
        else
        {
            hotspots = hotspots
                .Where(h => h is not null)
                .Select((h, idx) => new DiagramHotspot(idx, h.Label?.Trim() ?? string.Empty, h.Note?.Trim() ?? string.Empty, h.X, h.Y, h.W, h.H))
                .ToList();
        }

        var diagTitle = parsed.Title ?? fallbackTitle;
        var diagCaption = parsed.Caption ?? fallbackCaption;
        return Phase1PayloadCodec.Serialize(new DiagramExplorePayload(
            resolvedImagePath,
            string.IsNullOrWhiteSpace(diagTitle) ? null : diagTitle.Trim(),
            string.IsNullOrWhiteSpace(diagCaption) ? null : diagCaption.Trim(),
            hotspots,
            SourceMasksPath: null));
    }
}
