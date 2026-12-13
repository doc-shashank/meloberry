using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

internal static class DiagramExploreMaterializer
{
    public static async Task<Result<string>> MaterializeCanonicalPayloadAsync(
        DiagramExplorePayload parsed,
        string resolvedImagePath,
        string compAssetDir,
        string specRootDir,
        string cwd,
        CancellationToken ct)
    {
        IReadOnlyList<DiagramHotspot> hotspots = parsed.Hotspots ?? [];
        if (!string.IsNullOrWhiteSpace(parsed.MasksPath))
        {
            var sidecarRes = JsonQuestionMaterializer.ResolveConfinedSidecarFile(parsed.MasksPath, compAssetDir, specRootDir, cwd);
            if (!sidecarRes.IsSuccess) return sidecarRes.Error!;

            var rawSidecar = await File.ReadAllTextAsync(sidecarRes.Value, ct);
            var boxesRes = PayloadRules.ParseMaskSidecarJson(rawSidecar);
            if (!boxesRes.IsSuccess) return boxesRes.Error!;

            var annotations = hotspots
                .Where(h => h is not null)
                .Select(h => new DiagramHotspotAnnotation(h.Label ?? string.Empty, h.Note ?? string.Empty))
                .ToList();
            var resolvedHotspots = PayloadRules.ResolveHotspotsFromSidecar(boxesRes.Value, annotations);
            if (!resolvedHotspots.IsSuccess) return resolvedHotspots.Error!;
            hotspots = resolvedHotspots.Value;
        }
        else
        {
            hotspots = hotspots
                .Where(h => h is not null)
                .Select((h, idx) => new DiagramHotspot(
                    idx,
                    h.Label?.Trim() ?? string.Empty,
                    h.Note?.Trim() ?? string.Empty,
                    h.Rect is { Count: 4 } ? h.Rect.ToArray() : []))
                .ToList();
        }

        return PayloadCodec.Serialize(new DiagramExplorePayload(
            resolvedImagePath,
            string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
            string.IsNullOrWhiteSpace(parsed.Caption) ? null : parsed.Caption.Trim(),
            hotspots,
            MasksPath: null));
    }
}
