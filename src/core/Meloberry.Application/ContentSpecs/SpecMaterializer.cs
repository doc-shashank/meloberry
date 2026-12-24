using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record SpecMaterializationIssue(
    string ComponentId,
    string SpecId,
    string ErrorCode,
    string Message,
    string? Hint = null);

/// <summary>
/// Shared spec materializer for sidecar mask resolution (<c>diagram-explore</c> and
/// <c>relabel</c>) and in-memory <see cref="DeclarativeApplySpec"/> entity materialization
/// (used by draft validation, live Studio canvas rendering, and persistent workspace apply).
/// </summary>
public static class SpecMaterializer
{
    public const long MaxSidecarBytes = 5L * 1024 * 1024;

    public static Result<string> ResolveConfinedSidecarFile(
        string rawPath,
        string componentBaseDirectory,
        ISidecarFileReader fileReader,
        string? specRootDirectory = null,
        string specLabel = "Relabel",
        string errorPrefix = "Relabel")
    {
        ArgumentNullException.ThrowIfNull(fileReader);

        if (string.IsNullOrWhiteSpace(rawPath))
            return new Error("Asset.InvalidPath", $"{specLabel} masksPath cannot be empty.", ErrorType.Validation);

        if (!ConfinedFileResolver.TryResolveConfinedInputFile(rawPath, componentBaseDirectory, specRootDirectory, out var resolvedPath, fileReader.FileExists))
            return new Error("Asset.InvalidPath", $"{specLabel} masksPath '{rawPath}' must be relative and stay inside the input directory.", ErrorType.Validation);

        if (!fileReader.FileExists(resolvedPath))
            return new Error("Json.FileNotFound", $"{specLabel} masks sidecar file '{rawPath}' was not found.", ErrorType.NotFound);

        var fileLength = fileReader.GetFileLength(resolvedPath);
        if (fileLength > MaxSidecarBytes)
            return new Error($"{errorPrefix}.SidecarTooLarge", $"{specLabel} masks sidecar '{rawPath}' exceeds the 5 MB limit ({fileLength} bytes).", ErrorType.Validation);

        return resolvedPath;
    }

    public static async Task<Result<IReadOnlyList<DiagramHotspot>>> ResolveDiagramHotspotsFromSidecarAsync(
        string rawMasksPath,
        IReadOnlyList<DiagramHotspot>? rawHotspots,
        string componentBaseDirectory,
        ISidecarFileReader fileReader,
        string? specRootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var sidecarRes = ResolveConfinedSidecarFile(
            rawMasksPath,
            componentBaseDirectory,
            fileReader,
            specRootDirectory,
            specLabel: "Diagram-explore",
            errorPrefix: "DiagramExplore");
        if (!sidecarRes.IsSuccess)
            return sidecarRes.Error!;

        return await LoadDiagramHotspotsFromFileAsync(sidecarRes.Value, rawHotspots, fileReader, cancellationToken);
    }

    public static async Task<Result<IReadOnlyList<RelabelBox>>> ResolveRelabelBoxesFromSidecarAsync(
        string rawMasksPath,
        IReadOnlyList<string>? include,
        string componentBaseDirectory,
        ISidecarFileReader fileReader,
        string? specRootDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var sidecarRes = ResolveConfinedSidecarFile(
            rawMasksPath,
            componentBaseDirectory,
            fileReader,
            specRootDirectory,
            specLabel: "Relabel",
            errorPrefix: "Relabel");
        if (!sidecarRes.IsSuccess)
            return sidecarRes.Error!;

        return await LoadRelabelBoxesFromFileAsync(sidecarRes.Value, rawMasksPath, include, fileReader, cancellationToken);
    }

    private static async Task<Result<IReadOnlyList<DiagramHotspot>>> LoadDiagramHotspotsFromFileAsync(
        string sidecarFullPath,
        IReadOnlyList<DiagramHotspot>? rawHotspots,
        ISidecarFileReader fileReader,
        CancellationToken cancellationToken)
    {
        var rawSidecar = await fileReader.ReadAllTextAsync(sidecarFullPath, cancellationToken);
        var boxesRes = PayloadRules.ParseMaskSidecarJson(rawSidecar);
        if (!boxesRes.IsSuccess)
            return boxesRes.Error!;

        var annotations = (rawHotspots ?? [])
            .Where(h => h is not null)
            .Select(h => new DiagramHotspotAnnotation(h.Label ?? string.Empty, h.Note ?? string.Empty))
            .ToList();

        return PayloadRules.ResolveHotspotsFromSidecar(boxesRes.Value, annotations);
    }

    private static async Task<Result<IReadOnlyList<RelabelBox>>> LoadRelabelBoxesFromFileAsync(
        string sidecarFullPath,
        string rawMasksPath,
        IReadOnlyList<string>? include,
        ISidecarFileReader fileReader,
        CancellationToken cancellationToken)
    {
        var rawSidecar = await fileReader.ReadAllTextAsync(sidecarFullPath, cancellationToken);
        var boxesRes = PayloadRules.ParseMaskSidecarJson(rawSidecar, include);
        if (!boxesRes.IsSuccess)
            return boxesRes.Error!;

        if (include is { Count: > 0 } && boxesRes.Value.Count == 0)
            return new Error("Relabel.IncludeMatchedNoBoxes", $"Relabel 'include' filter matched 0 boxes in sidecar '{rawMasksPath}'.", ErrorType.Validation);

        return Result<IReadOnlyList<RelabelBox>>.Success(boxesRes.Value);
    }

    public static async Task CollectInMemoryEntitiesAsync(
        string componentId,
        string specId,
        DeclarativeApplySpec parsed,
        string fullWs,
        ISidecarFileReader fileReader,
        List<ArticleBlock> articleBlocks,
        List<ArticleLinkCard> linkCards,
        List<Question> quizQuestions,
        Dictionary<string, (string CompId, string SpecId)>? targetLookup,
        List<SpecMaterializationIssue> issues,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileReader);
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
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Callout, b.Text, null, b.Ref, calloutTone: tone, title: b.Title));
                }
                else if (bKind == "table")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Table, null, null, b.Ref, title: b.Title, payloadJson: b.PayloadJson));
                }
                else if (bKind == "reveal")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.Reveal, null, null, b.Ref, title: b.Title, payloadJson: b.PayloadJson));
                }
                else if (bKind == "diagram-explore")
                {
                    string? payloadJson = b.PayloadJson;
                    string? imgPath = b.ImagePath;
                    if (PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var parsedDiag) && parsedDiag is not null)
                    {
                        imgPath = !string.IsNullOrWhiteSpace(parsedDiag.ImagePath) ? parsedDiag.ImagePath : b.ImagePath;
                        if (!string.IsNullOrWhiteSpace(parsedDiag.MasksPath))
                        {
                            if (!PathConfinement.TryResolveInside(fullWs, parsedDiag.MasksPath, out var sidecarFull) || !fileReader.FileExists(sidecarFull))
                            {
                                issues.Add(new SpecMaterializationIssue(componentId, specId, "Draft.AssetNotFound",
                                    $"Referenced masks sidecar '{parsedDiag.MasksPath}' was not found.",
                                    "Extract or copy the .meta.json file into ./assets/."));
                                continue;
                            }
                            var resolved = await LoadDiagramHotspotsFromFileAsync(sidecarFull, parsedDiag.Hotspots, fileReader, cancellationToken);
                            if (!resolved.IsSuccess)
                            {
                                issues.Add(new SpecMaterializationIssue(componentId, specId, resolved.Error!.Code, resolved.Error!.Description, resolved.Error!.Hint));
                                continue;
                            }
                            payloadJson = PayloadCodec.Serialize(parsedDiag with { ImagePath = imgPath ?? string.Empty, Hotspots = resolved.Value, MasksPath = null });
                        }
                    }

                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.DiagramExplore, null, imgPath, b.Ref, b.Caption, b.Alt, title: b.Title, payloadJson: payloadJson));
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
                    if (qType == QuestionType.RelabelImage)
                    {
                        var resolvedPayload = await TryResolveInMemoryRelabelPayloadAsync(
                            componentId, specId, payloadJson, q.ImagePath, fullWs, fileReader, issues, cancellationToken);
                        if (resolvedPayload is null)
                            continue;
                        payloadJson = resolvedPayload;
                    }
                    else if (qType == QuestionType.CaseGroup && q.SubQuestions is { Count: > 0 })
                    {
                        if (PayloadCodec.TryDeserialize<CaseGroupPayload>(payloadJson, out var parsedCase) && parsedCase is not null)
                        {
                            var subs = await BuildInMemoryCaseSubQuestionsAsync(
                                componentId, specId, q.SubQuestions, fullWs, fileReader, issues, cancellationToken);
                            if (subs is null)
                                continue;
                            payloadJson = PayloadCodec.Serialize(parsedCase with { Questions = subs });
                        }
                    }

                    quizQuestions.Add(PayloadQuestion.Rehydrate(entityId, componentId, quizQuestions.Count + 1, qType, payloadJson, q.LayoutOverrides, q.Ref));
                }
            }
        }
    }

    private static async Task<string?> TryResolveInMemoryRelabelPayloadAsync(
        string componentId,
        string specId,
        string payloadJson,
        string? fallbackImagePath,
        string fullWs,
        ISidecarFileReader fileReader,
        List<SpecMaterializationIssue> issues,
        CancellationToken cancellationToken)
    {
        if (!PayloadCodec.TryDeserialize<RelabelImagePayload>(payloadJson, out var parsedRel) ||
            parsedRel is null ||
            string.IsNullOrWhiteSpace(parsedRel.MasksPath))
        {
            return payloadJson;
        }

        if (!PathConfinement.TryResolveInside(fullWs, parsedRel.MasksPath, out var sidecarFull) || !fileReader.FileExists(sidecarFull))
        {
            issues.Add(new SpecMaterializationIssue(componentId, specId, "Draft.AssetNotFound",
                $"Referenced masks sidecar '{parsedRel.MasksPath}' was not found.",
                "Extract or copy the .meta.json file into ./assets/."));
            return null;
        }

        var boxesRes = await LoadRelabelBoxesFromFileAsync(sidecarFull, parsedRel.MasksPath, parsedRel.Include, fileReader, cancellationToken);
        if (!boxesRes.IsSuccess)
        {
            issues.Add(new SpecMaterializationIssue(componentId, specId, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
            return null;
        }

        var imgPath = !string.IsNullOrWhiteSpace(parsedRel.ImagePath) ? parsedRel.ImagePath : (fallbackImagePath ?? string.Empty);
        return PayloadCodec.Serialize(parsedRel with
        {
            ImagePath = imgPath,
            Boxes = boxesRes.Value,
            MasksPath = null,
            Include = null
        });
    }

    private static async Task<List<CaseSubQuestion>?> BuildInMemoryCaseSubQuestionsAsync(
        string componentId,
        string specId,
        IReadOnlyList<JsonQuestionSpec> subSpecs,
        string fullWs,
        ISidecarFileReader fileReader,
        List<SpecMaterializationIssue> issues,
        CancellationToken cancellationToken)
    {
        var subs = new List<CaseSubQuestion>(subSpecs.Count);
        bool failed = false;
        for (int si = 0; si < subSpecs.Count; si++)
        {
            var sq = subSpecs[si];
            var sqNorm = (sq.Type ?? string.Empty).Trim().ToLowerInvariant();
            CaseSubMcqData? subMcq = null;
            CaseSubFlashcardData? subFc = null;
            string? subPayloadJson = sq.PayloadJson;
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
            else if (sqNorm == "relabel" && !string.IsNullOrWhiteSpace(subPayloadJson))
            {
                var resolvedSubPayload = await TryResolveInMemoryRelabelPayloadAsync(
                    componentId, specId, subPayloadJson, sq.ImagePath, fullWs, fileReader, issues, cancellationToken);
                if (resolvedSubPayload is null)
                {
                    failed = true;
                    continue;
                }
                subPayloadJson = resolvedSubPayload;
            }
            subs.Add(new CaseSubQuestion(
                Index: si + 1,
                Type: sqNorm,
                Mcq: subMcq,
                Flashcard: subFc,
                PayloadJson: subPayloadJson));
        }
        return failed ? null : subs;
    }

    public static CaseSubQuestion ToCaseSubQuestion(int index, Question question) => question switch
    {
        McqQuestion smcq => new CaseSubQuestion(
            index,
            "mcq",
            Mcq: new CaseSubMcqData(
                smcq.Text,
                smcq.MaxOptions,
                smcq.IsMultiCorrect,
                smcq.Options.Select(o => new CaseSubMcqOption(o.Index, o.Text, o.ImagePath, o.IsCorrect)).ToList(),
                smcq.ImagePath,
                smcq.Explanation)),
        FlashcardQuestion sfc => new CaseSubQuestion(
            index,
            "flashcard",
            Flashcard: new CaseSubFlashcardData(
                new(sfc.Front.Text, sfc.Front.ImagePath, FlashcardSide.PositionToWireString(sfc.Front.Position)),
                new(sfc.Back.Text, sfc.Back.ImagePath, FlashcardSide.PositionToWireString(sfc.Back.Position)))),
        PayloadQuestion spq => new CaseSubQuestion(
            index,
            Question.ToWireString(spq.Type),
            PayloadJson: spq.PayloadJson),
        _ => throw new ArgumentOutOfRangeException(nameof(question), $"Unsupported case sub-question type '{question.GetType().Name}'.")
    };
}
