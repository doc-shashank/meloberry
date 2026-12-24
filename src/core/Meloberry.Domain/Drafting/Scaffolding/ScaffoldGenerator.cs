using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.Drafting.Scaffolding;

/// <summary>
/// Pure domain scaffold generator compiling normalized study blueprints into canonical
/// Session IR JSON (<c>schemaVersion: "0.0"</c>) across all 19 content topics.
/// </summary>
public static partial class ScaffoldGenerator
{
    public static readonly byte[] PlaceholderPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
        0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
        0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"!\[[^\]]*\]\((?:<([^>\r\n]+)>|([^)\s""]+))(?:\s+""[^""]*"")?\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownImageRegex();

    public static Result<GeneratedScaffoldOutput> GenerateSessionIrJson(
        WorkspaceDraft draft,
        bool? allowPlaceholdersOverride = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var blueprint = draft.ToBlueprint(allowPlaceholdersOverride);
        return GenerateSessionIrJson(blueprint, blueprint.AllowPlaceholders);
    }

    public static Result<GeneratedScaffoldOutput> GenerateSessionIrJson(
        NormalizedBlueprint blueprint,
        bool allowPlaceholders = false)
    {
        var active = blueprint.Components ?? [];
        if (active.Count == 0)
            return new Error("Scaffold.EmptyBlueprint", "Cannot scaffold an empty blueprint. Add an Article or Quiz component first.", ErrorType.Validation);

        var title = string.IsNullOrWhiteSpace(blueprint.Title) ? WorkspaceDraft.DefaultTitle : blueprint.Title.Trim();
        var description = string.IsNullOrWhiteSpace(blueprint.Description) ? null : blueprint.Description.Trim();
        var slug = RefKeyValidator.Slugify(title, "study_module");
        var referencedAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingSpecs = new List<ScaffoldMissingContentItem>();
        var placeholdersUsed = new List<string>();
        var warnings = new List<string>();
        bool requiresPlaceholderImage = false;
        var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var componentsArray = new JsonArray();
        for (int i = 0; i < active.Count; i++)
        {
            var comp = active[i];
            var compTitle = string.IsNullOrWhiteSpace(comp.Title)
                ? (comp.Kind == BlueprintComponentKind.Quiz ? $"Quiz {i + 1}" : $"Article {i + 1}")
                : comp.Title.Trim();
            var rawId = !string.IsNullOrWhiteSpace(comp.Id) ? comp.Id.Trim() : compTitle;
            var fallbackId = comp.Kind == BlueprintComponentKind.Quiz ? $"quiz_{i + 1}" : $"article_{i + 1}";
            var compId = RefKeyValidator.GenerateSlug(rawId, fallbackId, usedCompIds);

            var specsArray = new JsonArray();
            var items = comp.OrderedItems ?? [];
            foreach (var inst in items)
            {
                var topic = inst.Topic.Trim().ToLowerInvariant();
                var specObj = new JsonObject
                {
                    ["id"] = inst.Id,
                    ["topic"] = topic
                };
                if (!string.IsNullOrWhiteSpace(inst.Subtype))
                    specObj["subtype"] = inst.Subtype.Trim();

                if (DraftReadinessEvaluator.IsSpecFilled(inst))
                {
                    var content = inst.Content!;
                    if (content.Mode == BlueprintContentMode.BodyFile && !string.IsNullOrWhiteSpace(content.BodyFile))
                    {
                        specObj["bodyFile"] = content.BodyFile.Trim().Replace('\\', '/');
                        if (content.Data is { ValueKind: JsonValueKind.Object } metaObj && metaObj.EnumerateObject().Any())
                        {
                            var clonedMeta = JsonNode.Parse(metaObj.GetRawText())!;
                            CollectAssetsFromJsonNode(clonedMeta, referencedAssets, ref requiresPlaceholderImage);
                            specObj["data"] = clonedMeta;
                        }
                    }
                    else if (content.Mode == BlueprintContentMode.Data && content.Data is { ValueKind: JsonValueKind.Object } dataObj)
                    {
                        var clonedData = JsonNode.Parse(dataObj.GetRawText())!;
                        CollectAssetsFromJsonNode(clonedData, referencedAssets, ref requiresPlaceholderImage);
                        specObj["data"] = clonedData;
                    }
                }
                else
                {
                    if (!allowPlaceholders)
                    {
                        missingSpecs.Add(new ScaffoldMissingContentItem(comp.Id, compTitle, inst.Id, topic));
                        continue;
                    }

                    placeholdersUsed.Add($"{comp.Id}.{inst.Id}");
                    var phData = ContentSpecStarterFactory.BuildPlaceholderData(topic, inst.Subtype, inst.Id, ref requiresPlaceholderImage);
                    CollectAssetsFromJsonNode(phData, referencedAssets, ref requiresPlaceholderImage);
                    specObj["data"] = phData;
                }

                specsArray.Add(specObj);
            }

            if (items.Count == 0 && allowPlaceholders)
            {
                warnings.Add($"Component '{compTitle}' has no specs.");
            }

            componentsArray.Add(new JsonObject
            {
                ["id"] = compId,
                ["kind"] = comp.Kind == BlueprintComponentKind.Quiz ? "quiz" : "article",
                ["title"] = compTitle,
                ["specs"] = specsArray
            });
        }

        var root = new JsonObject
        {
            ["schemaVersion"] = "0.0",
            ["title"] = title
        };
        if (!string.IsNullOrWhiteSpace(description))
            root["description"] = description;
        root["components"] = componentsArray;

        var rawJson = root.ToJsonString(JsonOptions);
        return new GeneratedScaffoldOutput(
            Slug: slug,
            RawJson: rawJson,
            ReferencedAssetPaths: referencedAssets.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
            MissingContentSpecs: missingSpecs,
            PlaceholderSpecsUsed: placeholdersUsed,
            RequiresPlaceholderImage: requiresPlaceholderImage,
            Warnings: warnings);
    }

    public static void CollectImagePathsFromElement(JsonElement el, IList<string> paths)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in el.EnumerateObject())
            {
                if (p.Name == "imagePath" && p.Value.ValueKind == JsonValueKind.String)
                {
                    var val = p.Value.GetString();
                    if (!string.IsNullOrWhiteSpace(val)) paths.Add(val);
                }
                else if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    CollectImagePathsFromElement(p.Value, paths);
                }
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                CollectImagePathsFromElement(item, paths);
        }
    }

    public static void CollectAssetsFromJsonNode(
        JsonNode? node,
        ISet<string> collected,
        ref bool requiresPlaceholderImage)
    {
        if (node is JsonObject obj)
        {
            foreach (var kv in obj)
            {
                if (kv.Value is JsonValue jv && jv.TryGetValue<string>(out var str) && !string.IsNullOrWhiteSpace(str))
                {
                    if (kv.Key is "imagePath" or "masksPath")
                    {
                        var norm = PathConfinement.NormalizeRelativeAssetPath(str);
                        if (!string.IsNullOrWhiteSpace(norm))
                        {
                            collected.Add(norm);
                            if (PathConfinement.IsPlaceholderAssetPath(norm))
                                requiresPlaceholderImage = true;
                        }
                    }
                    else
                    {
                        foreach (Match m in MarkdownImageRegex().Matches(str))
                        {
                            var rawTarget = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                            var norm = PathConfinement.NormalizeRelativeAssetPath(rawTarget);
                            if (!string.IsNullOrWhiteSpace(norm))
                            {
                                collected.Add(norm);
                                if (PathConfinement.IsPlaceholderAssetPath(norm))
                                    requiresPlaceholderImage = true;
                            }
                        }
                    }
                }
                else
                {
                    CollectAssetsFromJsonNode(kv.Value, collected, ref requiresPlaceholderImage);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
                CollectAssetsFromJsonNode(item, collected, ref requiresPlaceholderImage);
        }
    }
}
