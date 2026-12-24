using System.Text.Json;
using System.Text.Json.Nodes;
using Meloberry.Domain.ContentSpecs.Contracts;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs.Payloads
{
    public sealed record DiagramHotspot(
        int Index,
        string Label,
        string Note,
        IReadOnlyList<double> Rect);

    public sealed record DiagramExplorePayload(
        string ImagePath,
        string? Title,
        string? Caption,
        IReadOnlyList<DiagramHotspot> Hotspots,
        string? MasksPath = null);

    public sealed record DiagramHotspotAnnotation(
        string Label,
        string Note);

    public static partial class PayloadRules
    {
        public const int MaxHotspots = 20;

        public static Result<IReadOnlyList<DiagramHotspot>> ResolveHotspotsFromSidecar(
            IReadOnlyList<RelabelBox> sidecarBoxes,
            IReadOnlyList<DiagramHotspotAnnotation> annotations)
        {
            if (sidecarBoxes.Count == 0)
                return new Error("DiagramExplore.EmptySidecarBoxes", "Masks sidecar does not contain any bounding boxes.", ErrorType.Validation);
            if (annotations.Count == 0)
                return new Error("DiagramExplore.EmptyHotspots", "Diagram Explorer requires at least one annotated hotspot.", ErrorType.Validation);

            var hotspots = new List<DiagramHotspot>(annotations.Count);
            for (int i = 0; i < annotations.Count; i++)
            {
                var ann = annotations[i];
                var target = ann.Label.Trim();
                var matched = sidecarBoxes.FirstOrDefault(b =>
                                  string.Equals(b.Label, target, StringComparison.OrdinalIgnoreCase) ||
                                  (b.Aliases is not null && b.Aliases.Any(a => string.Equals(a, target, StringComparison.OrdinalIgnoreCase))))
                              ?? sidecarBoxes.FirstOrDefault(b =>
                                  (!string.IsNullOrWhiteSpace(b.Label) &&
                                   (b.Label.Contains(target, StringComparison.OrdinalIgnoreCase) ||
                                    target.Contains(b.Label, StringComparison.OrdinalIgnoreCase))) ||
                                  (b.Aliases is not null && b.Aliases.Any(a =>
                                      !string.IsNullOrWhiteSpace(a) &&
                                      (a.Contains(target, StringComparison.OrdinalIgnoreCase) ||
                                       target.Contains(a, StringComparison.OrdinalIgnoreCase)))));

                if (matched is null)
                {
                    var available = string.Join(", ", sidecarBoxes.Select(b => $"'{b.Label}'"));
                    return new Error(
                        "DiagramExplore.UnmatchedHotspot",
                        $"Hotspot label '{ann.Label}' did not match any box in masks sidecar. Available labels: {available}.",
                        ErrorType.Validation);
                }

                hotspots.Add(new DiagramHotspot(i, matched.Label, ann.Note, matched.Rect));
            }

            return hotspots;
        }
    }
}

namespace Meloberry.Domain.ContentSpecs.Specs.DiagramExplore
{
    public sealed class DiagramExploreSpecDescriptor : IContentSpecDescriptor
    {
        public static DiagramExploreSpecDescriptor Instance { get; } = new();

        public string Topic => "diagram-explore";
        public string Category => "block";
        public string DisplayName => "Interactive Diagram";
        public ArticleBlockKind? BlockKind => ArticleBlockKind.DiagramExplore;

        public void CollectBlockAssets(ArticleBlock block, List<string> assets)
        {
            if (!string.IsNullOrWhiteSpace(block.ImagePath))
                assets.Add(block.ImagePath);
            if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var dp) &&
                !string.IsNullOrWhiteSpace(dp?.ImagePath) &&
                !string.Equals(dp.ImagePath, block.ImagePath, StringComparison.OrdinalIgnoreCase))
            {
                assets.Add(dp.ImagePath);
            }
        }

        public IEnumerable<string> EnumerateBlockMarkdownStrings(ArticleBlock block)
        {
            if (!PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var diag) || diag is null)
                yield break;

            if (!string.IsNullOrWhiteSpace(diag.Title)) yield return diag.Title;
            if (!string.IsNullOrWhiteSpace(diag.Caption)) yield return diag.Caption;
            if (diag.Hotspots is not null)
                foreach (var hs in diag.Hotspots)
                {
                    if (!string.IsNullOrWhiteSpace(hs.Label)) yield return hs.Label;
                    if (!string.IsNullOrWhiteSpace(hs.Note)) yield return hs.Note;
                }
        }

        public (bool IsFilled, string? Reason) EvaluateDraftDataReadiness(JsonElement dataObject)
        {
            if (!SpecDescriptorHelpers.HasNonEmptyString(dataObject, "imagePath"))
                return (false, "Diagram-explore spec requires a non-empty 'imagePath'.");
            if (!SpecDescriptorHelpers.HasNonEmptyArray(dataObject, "hotspots"))
                return (false, "Diagram-explore spec requires at least one entry in 'hotspots'.");
            return (true, null);
        }

        public JsonObject BuildPlaceholderData(string specId, IReadOnlyList<string> subtypeTokens, ref bool requiresPlaceholderImage)
        {
            requiresPlaceholderImage = true;
            return new JsonObject
            {
                ["title"] = "Diagram Explorer",
                ["imagePath"] = PathConfinement.PlaceholderAssetPath,
                ["hotspots"] = new JsonArray(
                    new JsonObject
                    {
                        ["label"] = "Structure A",
                        ["note"] = "Placeholder annotation.",
                        ["rect"] = new JsonArray(0.15, 0.2, 0.25, 0.12)
                    })
            };
        }

        public JsonObject ProjectBlockToDataObject(ArticleBlock block)
        {
            var obj = new JsonObject();
            if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var dp) && dp is not null)
            {
                obj["imagePath"] = SpecDescriptorHelpers.NormalizeAsset(!string.IsNullOrWhiteSpace(dp.ImagePath) ? dp.ImagePath : block.ImagePath) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(dp.Title)) obj["title"] = dp.Title;
                if (!string.IsNullOrWhiteSpace(dp.Caption)) obj["caption"] = dp.Caption;
                if (!string.IsNullOrWhiteSpace(block.Alt)) obj["alt"] = block.Alt;
                if (!string.IsNullOrWhiteSpace(dp.MasksPath)) obj["masksPath"] = SpecDescriptorHelpers.NormalizeAsset(dp.MasksPath);
                var hotspots = new JsonArray();
                foreach (var hs in dp.Hotspots ?? [])
                {
                    var hsObj = new JsonObject
                    {
                        ["label"] = hs.Label,
                        ["note"] = hs.Note
                    };
                    if (string.IsNullOrWhiteSpace(dp.MasksPath) && hs.Rect is { Count: 4 })
                        hsObj["rect"] = new JsonArray(hs.Rect[0], hs.Rect[1], hs.Rect[2], hs.Rect[3]);
                    hotspots.Add(hsObj);
                }
                obj["hotspots"] = hotspots;
            }
            return obj;
        }

        public bool IsValidPackagePayload(
            string? payloadJson,
            Func<string?, bool> isSafeRelativeAssetPath,
            bool allowCaseGroup,
            Func<CaseSubQuestion?, bool> validateCaseSubQuestion) =>
            PayloadCodec.TryDeserialize<DiagramExplorePayload>(payloadJson, out var parsedDiag) &&
            parsedDiag is not null &&
            !string.IsNullOrWhiteSpace(parsedDiag.ImagePath) &&
            isSafeRelativeAssetPath(parsedDiag.ImagePath) &&
            parsedDiag.Hotspots is { Count: > 0 } &&
            parsedDiag.Hotspots.All(h =>
                h is not null &&
                !string.IsNullOrWhiteSpace(h.Label) &&
                !string.IsNullOrWhiteSpace(h.Note) &&
                PayloadRules.HasValidNormalizedRect(h.Rect));
    }
}
