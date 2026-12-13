using System.Text.Json.Nodes;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs;

public static class ContentSpecStarterFactory
{
    public static JsonObject BuildPlaceholderData(
        string topic,
        string? subtype,
        string specId,
        ref bool requiresPlaceholderImage)
    {
        var t = (topic ?? string.Empty).Trim().ToLowerInvariant();
        var tokens = string.IsNullOrWhiteSpace(subtype)
            ? []
            : subtype.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        switch (t)
        {
            case "text":
                return new JsonObject { ["text"] = $"## {specId}\n\nPlaceholder study notes." };

            case "image":
                requiresPlaceholderImage = true;
                return new JsonObject
                {
                    ["imagePath"] = PathConfinement.PlaceholderAssetPath,
                    ["caption"] = "Placeholder diagram",
                    ["alt"] = "Placeholder diagram"
                };

            case "callout":
            {
                var tone = tokens.FirstOrDefault(x => x is "pearl" or "clinical" or "warning") ?? "pearl";
                return new JsonObject
                {
                    ["tone"] = tone,
                    ["title"] = "Key Concept",
                    ["text"] = "Placeholder callout insight."
                };
            }

            case "table":
            {
                var obj = new JsonObject
                {
                    ["title"] = "Comparison Table",
                    ["headers"] = new JsonArray("Feature", "Entity A", "Entity B"),
                    ["alignments"] = new JsonArray("left", "left", "left"),
                    ["rows"] = new JsonArray(
                        new JsonArray("Mechanism", "Value A", "Value B"))
                };
                if (tokens.Contains("stickyFirstCol", StringComparer.OrdinalIgnoreCase))
                    obj["stickyFirstCol"] = true;
                if (tokens.Contains("hideableCols", StringComparer.OrdinalIgnoreCase))
                    obj["hideableCols"] = new JsonArray(2);
                return obj;
            }

            case "diagram-explore":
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

            case "reveal":
                return new JsonObject
                {
                    ["title"] = "Step-by-Step Reveal",
                    ["showFirst"] = tokens.Contains("showFirst", StringComparer.OrdinalIgnoreCase),
                    ["steps"] = new JsonArray(
                        new JsonObject { ["heading"] = "Step 1", ["body"] = "Initial mechanism." },
                        new JsonObject { ["heading"] = "Step 2", ["body"] = "Downstream effect." })
                };

            case "link":
                return new JsonObject
                {
                    ["id"] = RefKeyValidator.Slugify(specId, "card_1"),
                    ["title"] = "Reference Card",
                    ["text"] = "Concise definition shown on hover."
                };

            case "mcq":
            {
                bool multi = tokens.Contains("multi", StringComparer.OrdinalIgnoreCase);
                return new JsonObject
                {
                    ["text"] = "Placeholder multiple-choice prompt?",
                    ["isMultiCorrect"] = multi,
                    ["options"] = new JsonArray(
                        new JsonObject { ["text"] = "Correct option", ["isCorrect"] = true },
                        new JsonObject { ["text"] = multi ? "Second correct option" : "Distractor A", ["isCorrect"] = multi },
                        new JsonObject { ["text"] = "Distractor B", ["isCorrect"] = false })
                };
            }

            case "flashcard":
                return new JsonObject
                {
                    ["front"] = new JsonObject { ["text"] = "Front prompt" },
                    ["back"] = new JsonObject { ["text"] = "Back answer" }
                };

            case "fill-blank":
                return new JsonObject
                {
                    ["text"] = "The primary ion entering during depolarization is {{sodium | Na+}}.",
                    ["fuzzy"] = !tokens.Contains("exact", StringComparer.OrdinalIgnoreCase),
                    ["caseSensitive"] = tokens.Contains("caseSensitive", StringComparer.OrdinalIgnoreCase)
                };

            case "assertion-reason":
            {
                var scheme = tokens.Contains("5opt", StringComparer.OrdinalIgnoreCase) ? "5opt" : "4opt";
                return new JsonObject
                {
                    ["assertion"] = "Placeholder assertion statement.",
                    ["reason"] = "Placeholder reason statement.",
                    ["answer"] = "both-explain",
                    ["scheme"] = scheme
                };
            }

            case "spot-error":
                return new JsonObject
                {
                    ["text"] = "The [left ventricle] pumps blood into the [~~pulmonary artery~~ -> aorta].",
                    ["requireFix"] = tokens.Contains("requireFix", StringComparer.OrdinalIgnoreCase),
                    ["allowNoError"] = tokens.Contains("allowNoError", StringComparer.OrdinalIgnoreCase)
                };

            case "diff":
            {
                var mode = tokens.FirstOrDefault(x => x is "fill" or "spot-wrong" or "rearrange") ?? "fill";
                bool bank = tokens.Contains("bank", StringComparer.OrdinalIgnoreCase);
                var row = mode switch
                {
                    "spot-wrong" => new JsonArray("Onset", "Acute", "~~Instantaneous~~ -> Chronic"),
                    "rearrange" => new JsonArray("Onset", "Acute", "Chronic"),
                    _ => new JsonArray("Onset", "{{Acute}}", "{{Chronic}}")
                };
                return new JsonObject
                {
                    ["mode"] = mode,
                    ["bank"] = bank,
                    ["title"] = "Differentiation Table",
                    ["headers"] = new JsonArray("Feature", "Condition A", "Condition B"),
                    ["alignments"] = new JsonArray("left", "left", "left"),
                    ["rows"] = new JsonArray(row)
                };
            }

            case "mechanism":
                return new JsonObject
                {
                    ["title"] = "Mechanism Sequence",
                    ["steps"] = new JsonArray(
                        new JsonObject { ["orderGroup"] = 1, ["text"] = "Initial trigger", ["isDistractor"] = false },
                        new JsonObject { ["orderGroup"] = 2, ["text"] = "Downstream cascade", ["isDistractor"] = false })
                };

            case "relabel":
            {
                requiresPlaceholderImage = true;
                var mode = tokens.FirstOrDefault(x => x is "reveal" or "bank" or "recall") ?? "bank";
                var style = tokens.FirstOrDefault(x => x is "solid" or "blur" or "pixelate" or "whiteout") ?? "blur";
                return new JsonObject
                {
                    ["imagePath"] = PathConfinement.PlaceholderAssetPath,
                    ["prompt"] = "Identify the labeled structures.",
                    ["mode"] = mode,
                    ["style"] = style,
                    ["boxes"] = new JsonArray(
                        new JsonObject
                        {
                            ["label"] = "Structure A",
                            ["rect"] = new JsonArray(0.15, 0.2, 0.25, 0.12)
                        })
                };
            }

            case "classify":
                return new JsonObject
                {
                    ["title"] = "Classify Items",
                    ["buckets"] = new JsonArray("Category A", "Category B"),
                    ["items"] = new JsonArray(
                        new JsonObject { ["bucket"] = "Category A", ["text"] = "Item 1" },
                        new JsonObject { ["bucket"] = "Category B", ["text"] = "Item 2" })
                };

            case "match":
                return new JsonObject
                {
                    ["title"] = "Match Pairs",
                    ["pairs"] = new JsonArray(
                        new JsonObject { ["left"] = "Term A", ["right"] = "Definition A" },
                        new JsonObject { ["left"] = "Term B", ["right"] = "Definition B" })
                };

            case "numeric":
                return new JsonObject
                {
                    ["prompt"] = "Calculate the expected value.",
                    ["answer"] = 42,
                    ["tolerance"] = 5,
                    ["toleranceMode"] = "percent",
                    ["unit"] = "units"
                };

            case "case":
                return new JsonObject
                {
                    ["title"] = "Clinical Vignette",
                    ["stem"] = "A patient presents with classic clinical findings.",
                    ["questions"] = new JsonArray(
                        new JsonObject
                        {
                            ["topic"] = "mcq",
                            ["data"] = new JsonObject
                            {
                                ["text"] = "Most likely diagnosis?",
                                ["options"] = new JsonArray(
                                    new JsonObject { ["text"] = "Diagnosis A", ["isCorrect"] = true },
                                    new JsonObject { ["text"] = "Diagnosis B", ["isCorrect"] = false })
                            }
                        },
                        new JsonObject
                        {
                            ["topic"] = "numeric",
                            ["data"] = new JsonObject
                            {
                                ["prompt"] = "Expected lab value?",
                                ["answer"] = 10,
                                ["tolerance"] = 1,
                                ["toleranceMode"] = "absolute"
                            }
                        })
                };

            default:
                return new JsonObject { ["text"] = "Placeholder content." };
        }
    }
}
