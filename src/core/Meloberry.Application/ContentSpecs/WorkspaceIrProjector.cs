using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

/// <summary>
/// Projects persisted <see cref="StudySession"/> entities and domain blocks/questions into
/// canonical Session IR JSON (<c>schemaVersion: "0.0"</c>) and typed spec <c>data</c> objects
/// by delegating per-spec serialization to <see cref="DomainContentSpecRegistry"/>.
/// </summary>
public static class WorkspaceIrProjector
{
    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string ProjectSessionToIrJson(
        StudySession session,
        IReadOnlyList<PendingSpecItem>? pendingSpecs = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var components = new JsonArray();
        var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var pendingByComp = pendingSpecs is { Count: > 0 }
            ? pendingSpecs
                .GroupBy(p => p.ComponentId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.SortIndex).ToList(), StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var comp in session.Components.OrderBy(c => c.Index))
        {
            var fallbackId = comp.Kind switch
            {
                ComponentKind.Quiz => $"quiz_{comp.Index}",
                ComponentKind.CaseStudy => $"case_{comp.Index}",
                _ => $"article_{comp.Index}"
            };
            var compId = RefKeyValidator.GenerateSlug(comp.RefKey ?? comp.Title, fallbackId, usedCompIds);
            var compTitle = !string.IsNullOrWhiteSpace(comp.Title)
                ? comp.Title.Trim()
                : comp.Kind switch
                {
                    ComponentKind.Quiz => $"Quiz {comp.Index}",
                    ComponentKind.CaseStudy => $"Case Study {comp.Index}",
                    _ => $"Article {comp.Index}"
                };

            var specs = new JsonArray();
            var usedSpecIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var perTopic = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (comp.SupportsArticleBlocks)
            {
                foreach (var block in comp.ArticleBlocks.OrderBy(b => b.Index))
                {
                    var topic = ArticleBlock.ToWireString(block.Kind);
                    int n = perTopic.GetValueOrDefault(topic, 0) + 1;
                    perTopic[topic] = n;
                    var specId = RefKeyValidator.GenerateSlug(block.RefKey, $"{topic}_{n}", usedSpecIds);

                    var specObj = new JsonObject
                    {
                        ["id"] = specId,
                        ["topic"] = topic,
                        ["data"] = ProjectBlockToDataObject(block)
                    };
                    if (DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var blockDescriptor) &&
                        blockDescriptor.InferBlockSubtype(block) is { Length: > 0 } blockSubtype)
                    {
                        specObj["subtype"] = blockSubtype;
                    }
                    if (block.StageIndex > 0)
                        specObj["stageIndex"] = block.StageIndex;
                    specs.Add(specObj);
                }

                foreach (var card in comp.LinkCards)
                {
                    int n = perTopic.GetValueOrDefault("link", 0) + 1;
                    perTopic["link"] = n;
                    var specId = RefKeyValidator.GenerateSlug(card.Id, $"link_{n}", usedSpecIds);
                    specs.Add(new JsonObject
                    {
                        ["id"] = specId,
                        ["topic"] = "link",
                        ["data"] = ProjectLinkCardToDataObject(card)
                    });
                }
            }
            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                foreach (var q in comp.Quiz.Questions.OrderBy(x => x.Index))
                {
                    var topic = Question.ToWireString(q.Type);
                    int n = perTopic.GetValueOrDefault(topic, 0) + 1;
                    perTopic[topic] = n;
                    var specId = RefKeyValidator.GenerateSlug(q.RefKey, $"{topic}_{n}", usedSpecIds);

                    var specObj = new JsonObject
                    {
                        ["id"] = specId,
                        ["topic"] = topic,
                        ["data"] = ProjectQuestionToDataObject(q)
                    };
                    if (DomainContentSpecRegistry.TryGetByQuestionType(q.Type, out var qDescriptor) &&
                        qDescriptor.InferQuestionSubtype(q) is { Length: > 0 } qSubtype)
                    {
                        specObj["subtype"] = qSubtype;
                    }
                    if (q.StageIndex > 0)
                        specObj["stageIndex"] = q.StageIndex;
                    if (q.LayoutOverrides is { Count: > 0 })
                        specObj["layoutOverrides"] = ToJsonStringMap(q.LayoutOverrides);
                    specs.Add(specObj);
                }
            }

            if (pendingByComp is not null && pendingByComp.TryGetValue(comp.Id, out var compPending))
            {
                foreach (var pending in compPending)
                {
                    var topic = pending.Topic;
                    int n = perTopic.GetValueOrDefault(topic, 0) + 1;
                    perTopic[topic] = n;
                    var specId = RefKeyValidator.GenerateSlug(pending.RefKey ?? pending.Id, $"{topic}_{n}", usedSpecIds);

                    var specObj = new JsonObject
                    {
                        ["id"] = specId,
                        ["topic"] = topic
                    };
                    if (!string.IsNullOrWhiteSpace(pending.Subtype))
                        specObj["subtype"] = pending.Subtype;
                    if (!string.IsNullOrWhiteSpace(pending.Notes))
                        specObj["notes"] = pending.Notes;
                    if (!string.IsNullOrWhiteSpace(pending.BodyFile))
                        specObj["bodyFile"] = pending.BodyFile;
                    if (!string.IsNullOrWhiteSpace(pending.RawDataJson))
                    {
                        try
                        {
                            var dataNode = JsonNode.Parse(pending.RawDataJson);
                            if (dataNode is not null)
                                specObj["data"] = dataNode;
                        }
                        catch { }
                    }
                    if (pending.StageIndex > 0)
                        specObj["stageIndex"] = pending.StageIndex;
                    specs.Add(specObj);
                }
            }

            var compObj = new JsonObject
            {
                ["id"] = compId,
                ["kind"] = comp.Kind switch
                {
                    ComponentKind.Quiz => "quiz",
                    ComponentKind.CaseStudy => "caseStudy",
                    _ => "article"
                },
                ["title"] = compTitle
            };
            if (comp.Kind == ComponentKind.Quiz && comp.Quiz is not null)
                compObj["quizType"] = comp.Quiz.Type.ToString().ToLowerInvariant();
            if (comp.LayoutOverrides is { Count: > 0 })
                compObj["layoutOverrides"] = ToJsonStringMap(comp.LayoutOverrides);
            compObj["specs"] = specs;
            components.Add(compObj);
        }

        var root = new JsonObject
        {
            ["schemaVersion"] = ProtocolVersions.SessionIrSchemaVersion,
            ["title"] = string.IsNullOrWhiteSpace(session.Name) ? "Study Session" : session.Name.Trim()
        };
        if (!string.IsNullOrWhiteSpace(session.Description))
            root["description"] = session.Description.Trim();
        if (!string.IsNullOrWhiteSpace(session.Subject))
            root["subject"] = session.Subject.Trim();
        if (!string.IsNullOrWhiteSpace(session.Topic))
            root["topic"] = session.Topic.Trim();
        root["components"] = components;

        return root.ToJsonString(IndentedOptions);
    }

    public static JsonElement ToJsonElement(JsonObject obj)
    {
        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return doc.RootElement.Clone();
    }

    public static JsonObject ProjectBlockToDataObject(ArticleBlock block) =>
        DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var descriptor) &&
        descriptor.ProjectBlockToDataObject(block) is { } projected
            ? projected
            : new JsonObject { ["text"] = block.TextContent ?? string.Empty };

    public static JsonObject ProjectLinkCardToDataObject(ArticleLinkCard card)
    {
        var obj = new JsonObject { ["id"] = card.Id };
        if (!string.IsNullOrWhiteSpace(card.Title)) obj["title"] = card.Title.Trim();
        if (!string.IsNullOrWhiteSpace(card.Text)) obj["text"] = card.Text;
        if (!string.IsNullOrWhiteSpace(card.ImagePath)) obj["imagePath"] = PathConfinement.NormalizeRelativeAssetPath(card.ImagePath);
        return obj;
    }

    public static JsonObject ProjectQuestionToDataObject(Question question) =>
        DomainContentSpecRegistry.TryGetByQuestionType(question.Type, out var descriptor) &&
        descriptor.ProjectQuestionToDataObject(question) is { } projected
            ? projected
            : new JsonObject();

    private static JsonObject ToJsonStringMap(IReadOnlyDictionary<string, string> map)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in map)
            obj[k] = v;
        return obj;
    }
}
