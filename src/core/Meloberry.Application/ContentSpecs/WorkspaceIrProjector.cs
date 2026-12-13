using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

/// <summary>
/// Projects persisted <see cref="StudySession"/> entities and domain blocks/questions into
/// canonical Session IR JSON (<c>schemaVersion: "0.0"</c>) and typed spec <c>data</c> objects.
/// </summary>
public static class WorkspaceIrProjector
{
    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string ProjectSessionToIrJson(StudySession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var components = new JsonArray();
        var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var comp in session.Components.OrderBy(c => c.Index))
        {
            var fallbackId = comp.Kind == ComponentKind.Quiz ? $"quiz_{comp.Index}" : $"article_{comp.Index}";
            var compId = RefKeyValidator.GenerateSlug(comp.RefKey ?? comp.Title, fallbackId, usedCompIds);
            var compTitle = !string.IsNullOrWhiteSpace(comp.Title)
                ? comp.Title.Trim()
                : (comp.Kind == ComponentKind.Quiz ? $"Quiz {comp.Index}" : $"Article {comp.Index}");

            var specs = new JsonArray();
            var usedSpecIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var perTopic = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (comp.Kind == ComponentKind.Article)
            {
                foreach (var block in comp.ArticleBlocks.OrderBy(b => b.Index))
                {
                    var topic = MapBlockKindToTopic(block.Kind);
                    int n = perTopic.GetValueOrDefault(topic, 0) + 1;
                    perTopic[topic] = n;
                    var specId = RefKeyValidator.GenerateSlug(block.RefKey, $"{topic}_{n}", usedSpecIds);

                    var specObj = new JsonObject
                    {
                        ["id"] = specId,
                        ["topic"] = topic,
                        ["data"] = ProjectBlockToDataObject(block)
                    };
                    if (block.Kind == ArticleBlockKind.Callout && block.CalloutTone.HasValue)
                        specObj["subtype"] = ArticleBlock.CalloutToneToString(block.CalloutTone.Value);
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
            else if (comp.Kind == ComponentKind.Quiz && comp.Quiz is not null)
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
                    if (q.LayoutOverrides is { Count: > 0 })
                        specObj["layoutOverrides"] = ToJsonStringMap(q.LayoutOverrides);
                    specs.Add(specObj);
                }
            }

            var compObj = new JsonObject
            {
                ["id"] = compId,
                ["kind"] = comp.Kind == ComponentKind.Quiz ? "quiz" : "article",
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
            ["schemaVersion"] = "0.0",
            ["title"] = string.IsNullOrWhiteSpace(session.Name) ? "Study Session" : session.Name.Trim()
        };
        if (!string.IsNullOrWhiteSpace(session.Description))
            root["description"] = session.Description.Trim();
        root["components"] = components;

        return root.ToJsonString(IndentedOptions);
    }

    public static JsonElement ToJsonElement(JsonObject obj)
    {
        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return doc.RootElement.Clone();
    }

    public static JsonObject ProjectBlockToDataObject(ArticleBlock block)
    {
        switch (block.Kind)
        {
            case ArticleBlockKind.Text:
                return new JsonObject { ["text"] = block.TextContent ?? string.Empty };

            case ArticleBlockKind.Image:
            {
                var obj = new JsonObject { ["imagePath"] = NormalizeAsset(block.ImagePath) ?? string.Empty };
                if (!string.IsNullOrWhiteSpace(block.Caption)) obj["caption"] = block.Caption.Trim();
                if (!string.IsNullOrWhiteSpace(block.Alt)) obj["alt"] = block.Alt.Trim();
                return obj;
            }

            case ArticleBlockKind.Callout:
            {
                var obj = new JsonObject
                {
                    ["tone"] = block.CalloutTone.HasValue ? ArticleBlock.CalloutToneToString(block.CalloutTone.Value) : "pearl",
                    ["text"] = block.TextContent ?? string.Empty
                };
                if (!string.IsNullOrWhiteSpace(block.Title)) obj["title"] = block.Title.Trim();
                return obj;
            }

            case ArticleBlockKind.Table:
            {
                var obj = new JsonObject();
                if (PayloadCodec.TryDeserialize<TableBlockPayload>(block.PayloadJson, out var p) && p is not null)
                {
                    if (!string.IsNullOrWhiteSpace(p.Title)) obj["title"] = p.Title;
                    if (!string.IsNullOrWhiteSpace(p.Caption)) obj["caption"] = p.Caption;
                    if (p.StickyFirstCol) obj["stickyFirstCol"] = true;
                    if (p.HideableCols is { Count: > 0 }) obj["hideableCols"] = new JsonArray(p.HideableCols.Select(c => (JsonNode)c).ToArray());
                    obj["headers"] = new JsonArray((p.Headers ?? []).Select(h => (JsonNode)h).ToArray());
                    if (p.Alignments is { Count: > 0 }) obj["alignments"] = new JsonArray(p.Alignments.Select(a => (JsonNode)a).ToArray());
                    obj["rows"] = new JsonArray((p.Rows ?? []).Select(r => (JsonNode)new JsonArray(r.Select(c => (JsonNode)c).ToArray())).ToArray());
                    if (!string.IsNullOrWhiteSpace(p.Footnote)) obj["footnote"] = p.Footnote;
                }
                return obj;
            }

            case ArticleBlockKind.DiagramExplore:
            {
                var obj = new JsonObject();
                if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var dp) && dp is not null)
                {
                    obj["imagePath"] = NormalizeAsset(!string.IsNullOrWhiteSpace(dp.ImagePath) ? dp.ImagePath : block.ImagePath) ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(dp.Title)) obj["title"] = dp.Title;
                    if (!string.IsNullOrWhiteSpace(dp.Caption)) obj["caption"] = dp.Caption;
                    if (!string.IsNullOrWhiteSpace(block.Alt)) obj["alt"] = block.Alt;
                    if (!string.IsNullOrWhiteSpace(dp.MasksPath)) obj["masksPath"] = NormalizeAsset(dp.MasksPath);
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

            case ArticleBlockKind.Reveal:
            {
                var obj = new JsonObject();
                if (PayloadCodec.TryDeserialize<RevealBlockPayload>(block.PayloadJson, out var rp) && rp is not null)
                {
                    if (!string.IsNullOrWhiteSpace(rp.Title)) obj["title"] = rp.Title;
                    if (rp.ShowFirst) obj["showFirst"] = true;
                    var steps = new JsonArray();
                    foreach (var st in rp.Steps ?? [])
                        steps.Add(new JsonObject { ["heading"] = st.Heading, ["body"] = st.Body });
                    obj["steps"] = steps;
                }
                return obj;
            }

            default:
                return new JsonObject { ["text"] = block.TextContent ?? string.Empty };
        }
    }

    public static JsonObject ProjectLinkCardToDataObject(ArticleLinkCard card)
    {
        var obj = new JsonObject { ["id"] = card.Id };
        if (!string.IsNullOrWhiteSpace(card.Title)) obj["title"] = card.Title.Trim();
        if (!string.IsNullOrWhiteSpace(card.Text)) obj["text"] = card.Text;
        if (!string.IsNullOrWhiteSpace(card.ImagePath)) obj["imagePath"] = NormalizeAsset(card.ImagePath);
        return obj;
    }

    public static JsonObject ProjectQuestionToDataObject(Question question)
    {
        if (question is McqQuestion mcq)
        {
            var obj = new JsonObject
            {
                ["text"] = mcq.Text ?? string.Empty
            };
            if (!string.IsNullOrWhiteSpace(mcq.ImagePath)) obj["imagePath"] = NormalizeAsset(mcq.ImagePath);
            if (!string.IsNullOrWhiteSpace(mcq.Explanation)) obj["explanation"] = mcq.Explanation;
            if (mcq.IsMultiCorrect) obj["isMultiCorrect"] = true;
            if (mcq.MaxOptions != McqQuestion.DefaultMaxOptions) obj["maxOptions"] = mcq.MaxOptions;
            var opts = new JsonArray();
            foreach (var o in mcq.Options.OrderBy(x => x.Index))
            {
                var optObj = new JsonObject { ["index"] = o.Index };
                if (!string.IsNullOrWhiteSpace(o.Text)) optObj["text"] = o.Text;
                if (!string.IsNullOrWhiteSpace(o.ImagePath)) optObj["imagePath"] = NormalizeAsset(o.ImagePath);
                optObj["isCorrect"] = o.IsCorrect;
                opts.Add(optObj);
            }
            obj["options"] = opts;
            return obj;
        }

        if (question is FlashcardQuestion fc)
        {
            return new JsonObject
            {
                ["front"] = ProjectFlashcardSide(fc.Front),
                ["back"] = ProjectFlashcardSide(fc.Back)
            };
        }

        if (question is PayloadQuestion pq)
        {
            return ProjectPayloadQuestion(pq.Type, pq.PayloadJson ?? string.Empty);
        }

        return new JsonObject();
    }

    private static JsonObject ProjectFlashcardSide(FlashcardSide side)
    {
        var obj = new JsonObject();
        if (!string.IsNullOrWhiteSpace(side.Text)) obj["text"] = side.Text;
        if (!string.IsNullOrWhiteSpace(side.ImagePath)) obj["imagePath"] = NormalizeAsset(side.ImagePath);
        if (side.IsPositionExplicit || side.Position == MediaPosition.TextAboveImage)
            obj["position"] = FlashcardSide.PositionToWireString(side.Position);
        return obj;
    }

    private static JsonObject ProjectPayloadQuestion(QuestionType qType, string? payloadJson)
    {
        switch (qType)
        {
            case QuestionType.FillBlank:
                if (PayloadCodec.TryDeserialize<FillBlankPayload>(payloadJson, out var fb) && fb is not null)
                {
                    var obj = new JsonObject
                    {
                        ["text"] = fb.Text,
                        ["fuzzy"] = fb.Fuzzy,
                        ["caseSensitive"] = fb.CaseSensitive
                    };
                    if (!string.IsNullOrWhiteSpace(fb.Placeholder)) obj["placeholder"] = fb.Placeholder;
                    if (!string.IsNullOrWhiteSpace(fb.Explanation)) obj["explanation"] = fb.Explanation;
                    return obj;
                }
                break;

            case QuestionType.AssertionReason:
                if (PayloadCodec.TryDeserialize<AssertionReasonPayload>(payloadJson, out var ar) && ar is not null)
                {
                    var obj = new JsonObject
                    {
                        ["assertion"] = ar.Assertion,
                        ["reason"] = ar.Reason,
                        ["answer"] = ar.Answer,
                        ["scheme"] = ar.Scheme
                    };
                    if (!string.IsNullOrWhiteSpace(ar.Explanation)) obj["explanation"] = ar.Explanation;
                    return obj;
                }
                break;

            case QuestionType.SpotError:
                if (PayloadCodec.TryDeserialize<SpotErrorPayload>(payloadJson, out var se) && se is not null)
                {
                    var obj = new JsonObject
                    {
                        ["text"] = se.Text,
                        ["requireFix"] = se.RequireFix,
                        ["allowNoError"] = se.AllowNoError,
                        ["noError"] = se.NoError
                    };
                    if (!string.IsNullOrWhiteSpace(se.ImagePath)) obj["imagePath"] = NormalizeAsset(se.ImagePath);
                    if (!string.IsNullOrWhiteSpace(se.Explanation)) obj["explanation"] = se.Explanation;
                    return obj;
                }
                break;

            case QuestionType.Differentiation:
                if (PayloadCodec.TryDeserialize<DifferentiationPayload>(payloadJson, out var dp) && dp is not null)
                {
                    var obj = new JsonObject { ["mode"] = dp.Mode };
                    if (!string.IsNullOrWhiteSpace(dp.Title)) obj["title"] = dp.Title;
                    if (dp.Bank) obj["bank"] = true;
                    obj["fuzzy"] = dp.Fuzzy;
                    if (dp.CaseSensitive) obj["caseSensitive"] = true;
                    if (dp.AllowNoError) obj["allowNoError"] = true;
                    if (!string.IsNullOrWhiteSpace(dp.Placeholder)) obj["placeholder"] = dp.Placeholder;
                    obj["headers"] = new JsonArray((dp.Headers ?? []).Select(h => (JsonNode)h).ToArray());
                    if (dp.Alignments is { Count: > 0 }) obj["alignments"] = new JsonArray(dp.Alignments.Select(a => (JsonNode)a).ToArray());
                    obj["rows"] = new JsonArray((dp.Rows ?? []).Select(r => (JsonNode)new JsonArray(r.Select(c => (JsonNode)c).ToArray())).ToArray());
                    if (!string.IsNullOrWhiteSpace(dp.Explanation)) obj["explanation"] = dp.Explanation;
                    return obj;
                }
                break;

            case QuestionType.Mechanism:
                if (PayloadCodec.TryDeserialize<MechanismPayload>(payloadJson, out var mp) && mp is not null)
                {
                    var obj = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(mp.Title)) obj["title"] = mp.Title;
                    var steps = new JsonArray();
                    foreach (var st in mp.Steps ?? [])
                    {
                        var stObj = new JsonObject { ["text"] = st.Text };
                        if (st.IsDistractor) stObj["isDistractor"] = true;
                        else stObj["orderGroup"] = st.OrderGroup;
                        steps.Add(stObj);
                    }
                    obj["steps"] = steps;
                    if (!string.IsNullOrWhiteSpace(mp.Explanation)) obj["explanation"] = mp.Explanation;
                    return obj;
                }
                break;

            case QuestionType.RelabelImage:
                if (PayloadCodec.TryDeserialize<RelabelImagePayload>(payloadJson, out var rel) && rel is not null)
                {
                    var obj = new JsonObject
                    {
                        ["imagePath"] = NormalizeAsset(rel.ImagePath) ?? string.Empty,
                        ["mode"] = rel.Mode,
                        ["style"] = rel.Style
                    };
                    if (!string.IsNullOrWhiteSpace(rel.Prompt)) obj["prompt"] = rel.Prompt;
                    if (!string.IsNullOrWhiteSpace(rel.MasksPath))
                    {
                        obj["masksPath"] = NormalizeAsset(rel.MasksPath);
                        if (rel.Include is { Count: > 0 })
                            obj["include"] = new JsonArray(rel.Include.Select(i => (JsonNode)i).ToArray());
                    }
                    else
                    {
                        var boxes = new JsonArray();
                        foreach (var b in rel.Boxes ?? [])
                        {
                            var bObj = new JsonObject { ["label"] = b.Label };
                            if (b.Aliases is { Count: > 0 })
                                bObj["aliases"] = new JsonArray(b.Aliases.Select(a => (JsonNode)a).ToArray());
                            if (b.Rect is { Count: 4 })
                                bObj["rect"] = new JsonArray(b.Rect[0], b.Rect[1], b.Rect[2], b.Rect[3]);
                            boxes.Add(bObj);
                        }
                        obj["boxes"] = boxes;
                    }
                    if (rel.Distractors is { Count: > 0 })
                        obj["distractors"] = new JsonArray(rel.Distractors.Select(d => (JsonNode)d).ToArray());
                    obj["fuzzy"] = rel.Fuzzy;
                    if (rel.CaseSensitive) obj["caseSensitive"] = true;
                    if (!string.IsNullOrWhiteSpace(rel.Explanation)) obj["explanation"] = rel.Explanation;
                    return obj;
                }
                break;

            case QuestionType.Classify:
                if (PayloadCodec.TryDeserialize<ClassifyPayload>(payloadJson, out var cl) && cl is not null)
                {
                    var obj = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(cl.Title)) obj["title"] = cl.Title;
                    var bucketById = (cl.Buckets ?? []).ToDictionary(b => b.BucketId, b => b.Name);
                    obj["buckets"] = new JsonArray((cl.Buckets ?? []).Select(b => (JsonNode)b.Name).ToArray());
                    var items = new JsonArray();
                    foreach (var it in cl.Items ?? [])
                    {
                        items.Add(new JsonObject
                        {
                            ["bucket"] = bucketById.TryGetValue(it.BucketId, out var bn) ? bn : string.Empty,
                            ["text"] = it.Text
                        });
                    }
                    obj["items"] = items;
                    if (!string.IsNullOrWhiteSpace(cl.Explanation)) obj["explanation"] = cl.Explanation;
                    return obj;
                }
                break;

            case QuestionType.Match:
                if (PayloadCodec.TryDeserialize<MatchPayload>(payloadJson, out var mt) && mt is not null)
                {
                    var obj = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(mt.Title)) obj["title"] = mt.Title;
                    var pairs = new JsonArray();
                    foreach (var p in mt.Pairs ?? [])
                        pairs.Add(new JsonObject { ["left"] = p.Left, ["right"] = p.Right });
                    obj["pairs"] = pairs;
                    if (mt.Distractors is { Count: > 0 })
                        obj["distractors"] = new JsonArray(mt.Distractors.Select(d => (JsonNode)d).ToArray());
                    if (!string.IsNullOrWhiteSpace(mt.Explanation)) obj["explanation"] = mt.Explanation;
                    return obj;
                }
                break;

            case QuestionType.Numeric:
                if (PayloadCodec.TryDeserialize<NumericPayload>(payloadJson, out var nm) && nm is not null)
                {
                    var obj = new JsonObject
                    {
                        ["prompt"] = nm.Prompt,
                        ["answer"] = nm.Answer,
                        ["tolerance"] = nm.Tolerance,
                        ["toleranceMode"] = PayloadRules.NormalizeToleranceMode(nm.ToleranceMode)
                    };
                    if (!string.IsNullOrWhiteSpace(nm.Unit)) obj["unit"] = nm.Unit;
                    if (!string.IsNullOrWhiteSpace(nm.Placeholder)) obj["placeholder"] = nm.Placeholder;
                    if (!string.IsNullOrWhiteSpace(nm.ImagePath)) obj["imagePath"] = NormalizeAsset(nm.ImagePath);
                    if (!string.IsNullOrWhiteSpace(nm.Explanation)) obj["explanation"] = nm.Explanation;
                    return obj;
                }
                break;

            case QuestionType.CaseGroup:
                if (PayloadCodec.TryDeserialize<CaseGroupPayload>(payloadJson, out var cg) && cg is not null)
                {
                    var obj = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(cg.Title)) obj["title"] = cg.Title;
                    obj["stem"] = cg.Stem;
                    if (!string.IsNullOrWhiteSpace(cg.ImagePath)) obj["imagePath"] = NormalizeAsset(cg.ImagePath);
                    if (!string.IsNullOrWhiteSpace(cg.Caption)) obj["caption"] = cg.Caption;
                    var subs = new JsonArray();
                    foreach (var sub in cg.Questions ?? [])
                    {
                        if (sub is null || !Quiz.TryParseQuestionType(sub.Type, out var subType) || subType == QuestionType.CaseGroup)
                            continue;
                        var rehydrated = sub.RehydrateToDomainQuestion(subType, $"sub_{sub.Index}", "case");
                        subs.Add(new JsonObject
                        {
                            ["topic"] = Question.ToWireString(subType),
                            ["data"] = ProjectQuestionToDataObject(rehydrated)
                        });
                    }
                    obj["questions"] = subs;
                    if (!string.IsNullOrWhiteSpace(cg.Explanation)) obj["explanation"] = cg.Explanation;
                    return obj;
                }
                break;
        }

        return new JsonObject();
    }

    private static JsonObject ToJsonStringMap(IReadOnlyDictionary<string, string> map)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in map)
            obj[k] = v;
        return obj;
    }

    private static string MapBlockKindToTopic(ArticleBlockKind kind) => kind switch
    {
        ArticleBlockKind.Image => "image",
        ArticleBlockKind.Callout => "callout",
        ArticleBlockKind.Table => "table",
        ArticleBlockKind.DiagramExplore => "diagram-explore",
        ArticleBlockKind.Reveal => "reveal",
        _ => "text"
    };

    private static string? NormalizeAsset(string? raw) =>
        PathConfinement.NormalizeRelativeAssetPath(raw);
}
