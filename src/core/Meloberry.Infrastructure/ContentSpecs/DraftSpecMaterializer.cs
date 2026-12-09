using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.ContentSpecs;

internal sealed record SpecMaterializationIssue(
    string ComponentId,
    string SpecId,
    string ErrorCode,
    string Message,
    string? Hint = null);

/// <summary>
/// Shared in-memory materializer that turns parsed <see cref="DeclarativeApplySpec"/> fragments
/// (including <c>.masks.json</c> sidecars and nested <c>case</c> sub-questions) into domain
/// entities for both draft validation and live canvas rendering.
/// </summary>
internal static class DraftSpecMaterializer
{
    public static async Task CollectInMemoryEntitiesAsync(
        string componentId,
        string specId,
        DeclarativeApplySpec parsed,
        string fullWs,
        List<ArticleBlock> articleBlocks,
        List<ArticleLinkCard> linkCards,
        List<Question> quizQuestions,
        Dictionary<string, (string CompId, string SpecId)>? targetLookup,
        List<SpecMaterializationIssue> issues,
        CancellationToken cancellationToken)
    {
        var blocks = parsed.Blocks ?? parsed.Components?.FirstOrDefault()?.Blocks;
        var links = parsed.Links ?? parsed.Components?.FirstOrDefault()?.Links;
        var questions = parsed.Questions ?? parsed.Components?.FirstOrDefault()?.Questions;

        if (links is { Count: > 0 })
        {
            foreach (var l in links)
            {
                var cardKey = $"{componentId}:link:{l.Id}";
                if (targetLookup is not null)
                    targetLookup[cardKey] = (componentId, specId);
                linkCards.Add(new ArticleLinkCard(l.Id, l.Title, l.Text, l.ImagePath));
            }
        }

        if (blocks is { Count: > 0 })
        {
            foreach (var b in blocks)
            {
                var entityId = $"{componentId}__{specId}__b{articleBlocks.Count + 1}";
                if (targetLookup is not null)
                    targetLookup[entityId] = (componentId, specId);
                var bKind = (b.Kind ?? string.Empty).Trim().ToLowerInvariant();

                if (bKind == "text")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Text, b.Text, null, b.Ref));
                }
                else if (bKind == "image")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Image, null, b.ImagePath, b.Ref, b.Caption, b.Alt));
                }
                else if (bKind == "callout")
                {
                    ArticleBlock.TryParseCalloutTone(b.Tone, out var tone);
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Callout, b.Text, null, b.Ref, calloutTone: tone, calloutTitle: b.Title));
                }
                else if (bKind == "table")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Table, null, null, b.Ref, calloutTitle: b.Title, payloadJson: b.PayloadJson));
                }
                else if (bKind == "reveal")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Reveal, null, null, b.Ref, calloutTitle: b.Title, payloadJson: b.PayloadJson));
                }
                else if (bKind is "diagram-explore" or "diagramexplore")
                {
                    string? payloadJson = b.PayloadJson;
                    string? imgPath = b.ImagePath;
                    if (Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var parsedDiag) && parsedDiag is not null)
                    {
                        imgPath = !string.IsNullOrWhiteSpace(parsedDiag.ImagePath) ? parsedDiag.ImagePath : b.ImagePath;
                        if (!string.IsNullOrWhiteSpace(parsedDiag.SourceMasksPath))
                        {
                            if (!PathConfinement.TryResolveInside(fullWs, parsedDiag.SourceMasksPath, out var sidecarFull) || !File.Exists(sidecarFull))
                            {
                                issues.Add(new SpecMaterializationIssue(componentId, specId, "Draft.AssetNotFound",
                                    $"Referenced masks sidecar '{parsedDiag.SourceMasksPath}' was not found.",
                                    "Extract or copy the .masks.json file into ./assets/."));
                                continue;
                            }
                            var rawSidecar = await File.ReadAllTextAsync(sidecarFull, cancellationToken);
                            var boxesRes = Phase2PayloadRules.ParseMaskSidecarJson(rawSidecar);
                            if (!boxesRes.IsSuccess)
                            {
                                issues.Add(new SpecMaterializationIssue(componentId, specId, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
                                continue;
                            }
                            var annotations = (parsedDiag.Hotspots ?? [])
                                .Where(h => h is not null)
                                .Select(h => new DiagramHotspotAnnotation(h.Label ?? string.Empty, h.Note ?? string.Empty))
                                .ToList();
                            var resolved = Phase3PayloadRules.ResolveHotspotsFromSidecar(boxesRes.Value, annotations);
                            if (!resolved.IsSuccess)
                            {
                                issues.Add(new SpecMaterializationIssue(componentId, specId, resolved.Error!.Code, resolved.Error!.Description, resolved.Error!.Hint));
                                continue;
                            }
                            payloadJson = Phase1PayloadCodec.Serialize(parsedDiag with { ImagePath = imgPath ?? string.Empty, Hotspots = resolved.Value, SourceMasksPath = null });
                        }
                    }

                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.DiagramExplore, null, imgPath, b.Ref, b.Caption, b.Alt, calloutTitle: b.Title, payloadJson: payloadJson));
                }
            }
        }

        if (questions is { Count: > 0 })
        {
            foreach (var q in questions)
            {
                var entityId = $"{componentId}__{specId}__q{quizQuestions.Count + 1}";
                if (targetLookup is not null)
                    targetLookup[entityId] = (componentId, specId);
                var qTypeNorm = (q.Type ?? string.Empty).Trim().ToLowerInvariant();

                if (qTypeNorm == "mcq")
                {
                    var opts = (q.Options ?? [])
                        .Select(o => McqOption.Create(Math.Max(1, o.Index), o.Text, o.ImagePath, o.IsCorrect))
                        .ToList();
                    int maxOpts = q.MaxOptions ?? Math.Max(4, opts.Count > 0 ? opts.Max(o => o.Index) : 4);
                    quizQuestions.Add(McqQuestion.Rehydrate(
                        entityId, componentId, quizQuestions.Count + 1,
                        q.Text ?? string.Empty, maxOpts, q.IsMultiCorrect, opts,
                        q.LayoutOverrides, q.ImagePath, q.Explanation, q.Ref));
                }
                else if (qTypeNorm == "flashcard")
                {
                    FlashcardSide.TryParsePosition(q.Front?.TextPosition, out var frontPos);
                    FlashcardSide.TryParsePosition(q.Back?.TextPosition, out var backPos);
                    var front = FlashcardSide.Rehydrate(q.Front?.Text, q.Front?.ImagePath, frontPos);
                    var back = FlashcardSide.Rehydrate(q.Back?.Text, q.Back?.ImagePath, backPos);
                    quizQuestions.Add(FlashcardQuestion.Rehydrate(entityId, componentId, quizQuestions.Count + 1, front, back, q.LayoutOverrides, q.Ref));
                }
                else if (Quiz.TryParseQuestionType(qTypeNorm, out var qType))
                {
                    string payloadJson = q.PayloadJson ?? "{}";
                    if (qType == QuestionType.RelabelImage &&
                        Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(payloadJson, out var parsedRel) &&
                        parsedRel is not null &&
                        !string.IsNullOrWhiteSpace(parsedRel.SourceMasksPath))
                    {
                        if (!PathConfinement.TryResolveInside(fullWs, parsedRel.SourceMasksPath, out var sidecarFull) || !File.Exists(sidecarFull))
                        {
                            issues.Add(new SpecMaterializationIssue(componentId, specId, "Draft.AssetNotFound",
                                $"Referenced masks sidecar '{parsedRel.SourceMasksPath}' was not found.",
                                "Extract or copy the .masks.json file into ./assets/."));
                            continue;
                        }
                        var rawSidecar = await File.ReadAllTextAsync(sidecarFull, cancellationToken);
                        var boxesRes = Phase2PayloadRules.ParseMaskSidecarJson(rawSidecar, parsedRel.IncludeLabels);
                        if (!boxesRes.IsSuccess)
                        {
                            issues.Add(new SpecMaterializationIssue(componentId, specId, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
                            continue;
                        }
                        if (parsedRel.IncludeLabels is { Count: > 0 } && boxesRes.Value.Count == 0)
                        {
                            issues.Add(new SpecMaterializationIssue(componentId, specId, "Relabel.IncludeMatchedNoBoxes",
                                $"Relabel 'include' filter matched 0 boxes in sidecar '{parsedRel.SourceMasksPath}'."));
                            continue;
                        }
                        var imgPath = !string.IsNullOrWhiteSpace(parsedRel.ImagePath) ? parsedRel.ImagePath : (q.ImagePath ?? string.Empty);
                        payloadJson = Phase1PayloadCodec.Serialize(parsedRel with
                        {
                            ImagePath = imgPath,
                            Boxes = boxesRes.Value,
                            SourceMasksPath = null,
                            IncludeLabels = null
                        });
                    }
                    else if (qType == QuestionType.CaseGroup && q.SubQuestions is { Count: > 0 })
                    {
                        if (Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(payloadJson, out var parsedCase) && parsedCase is not null)
                        {
                            var subs = new List<CaseSubQuestion>(q.SubQuestions.Count);
                            for (int si = 0; si < q.SubQuestions.Count; si++)
                            {
                                var sq = q.SubQuestions[si];
                                var sqNorm = (sq.Type ?? string.Empty).Trim().ToLowerInvariant();
                                CaseSubMcqData? subMcq = null;
                                CaseSubFlashcardData? subFc = null;
                                if (sqNorm == "mcq")
                                {
                                    var subOpts = (sq.Options ?? [])
                                        .Select(o => new CaseSubMcqOption(o.Index, o.Text, o.ImagePath, o.IsCorrect))
                                        .ToList();
                                    int subMax = sq.MaxOptions ?? Math.Max(4, subOpts.Count > 0 ? subOpts.Max(o => o.Index) : 4);
                                    subMcq = new CaseSubMcqData(
                                        Text: sq.Text ?? string.Empty,
                                        MaxOptions: subMax,
                                        IsMultiCorrect: sq.IsMultiCorrect,
                                        Options: subOpts,
                                        ImagePath: sq.ImagePath,
                                        Explanation: sq.Explanation);
                                }
                                else if (sqNorm == "flashcard")
                                {
                                    subFc = new CaseSubFlashcardData(
                                        Front: new CaseSubFlashcardSide(sq.Front?.Text, sq.Front?.ImagePath, sq.Front?.TextPosition ?? "belowImage"),
                                        Back: new CaseSubFlashcardSide(sq.Back?.Text, sq.Back?.ImagePath, sq.Back?.TextPosition ?? "belowImage"));
                                }
                                subs.Add(new CaseSubQuestion(
                                    Index: si + 1,
                                    Type: sqNorm,
                                    Mcq: subMcq,
                                    Flashcard: subFc,
                                    PayloadJson: sq.PayloadJson));
                            }
                            payloadJson = Phase1PayloadCodec.Serialize(parsedCase with { Questions = subs });
                        }
                    }

                    quizQuestions.Add(PayloadQuestion.Rehydrate(entityId, componentId, quizQuestions.Count + 1, qType, payloadJson, q.LayoutOverrides, q.Ref));
                }
            }
        }
    }
}
