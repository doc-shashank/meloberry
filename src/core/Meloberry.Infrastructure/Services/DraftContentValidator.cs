using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Payloads;
using Meloberry.Domain.Questions;
using Meloberry.Domain.Quizzes;
using Meloberry.Domain.Scaffolding;
using Meloberry.Domain.Sessions;

namespace Meloberry.Infrastructure.Services;

public sealed class DraftContentValidator(
    IDeclarativeSpecLoader specLoader,
    IContentInspector contentInspector,
    LintHandler? lintHandler = null) : IDraftContentValidator
{
    public async Task<IReadOnlyList<DraftSpecValidationIssue>> ValidateDraftAsync(
        WorkspaceDraft draft,
        string workspaceDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(workspaceDirectory))
            return [];

        var fullWs = Path.GetFullPath(workspaceDirectory);
        var issues = new List<DraftSpecValidationIssue>();
        var lintComponents = new List<SessionComponent>();
        var targetLookup = new Dictionary<string, (string CompId, string SpecId)>(StringComparer.OrdinalIgnoreCase);
        var compFallbackSpec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int compIdx = 0;
        foreach (var comp in draft.ResolveActiveComponents())
        {
            compIdx++;
            var items = comp.OrderedItems is { Count: > 0 }
                ? comp.OrderedItems
                : SpecOrderExpander.Expand(comp);

            var articleBlocks = new List<ArticleBlock>();
            var linkCards = new List<ArticleLinkCard>();
            var quizQuestions = new List<Question>();
            bool hasAnyFilledSpec = false;

            foreach (var spec in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!WorkspaceDraft.IsSpecFilled(spec))
                    continue;

                hasAnyFilledSpec = true;
                compFallbackSpec.TryAdd(comp.Id, spec.Id);
                var content = spec.Content!;
                string rawBody = string.Empty;
                if (content.Mode == BlueprintContentMode.MarkdownFile)
                {
                    if (!PathConfinement.TryResolveInside(fullWs, content.MarkdownFilePath, out var fullFile) || !File.Exists(fullFile))
                    {
                        issues.Add(new DraftSpecValidationIssue(
                            comp.Id, spec.Id,
                            "Draft.FileNotFound",
                            $"Referenced Markdown file '{content.MarkdownFilePath}' was not found.",
                            "Ensure the file exists inside the workspace."));
                        continue;
                    }
                    rawBody = await File.ReadAllTextAsync(fullFile, cancellationToken);
                }
                else if (content.Mode is BlueprintContentMode.RawText or BlueprintContentMode.ImageFile)
                {
                    rawBody = content.RawText ?? string.Empty;
                }

                if (!string.IsNullOrWhiteSpace(content.ImagePath))
                {
                    var normalizedImg = ContentTopicCatalog.NormalizeRelativeAssetPath(content.ImagePath) ?? string.Empty;
                    bool isAllowedPlaceholder = draft.AllowPlaceholdersOnFinalize && MarkdownSmartWrapper.IsPlaceholderAssetPath(normalizedImg);

                    if (!isAllowedPlaceholder)
                    {
                        if (!PathConfinement.TryResolveInside(fullWs, content.ImagePath, out var fullImg) || !File.Exists(fullImg))
                        {
                            issues.Add(new DraftSpecValidationIssue(
                                comp.Id, spec.Id,
                                "Draft.ImageNotFound",
                                $"Referenced image '{content.ImagePath}' was not found.",
                                "Verify the image path is workspace-relative and exists on disk."));
                            continue;
                        }

                        var verifyImg = await contentInspector.VerifyStoredAssetAsync(fullWs, content.ImagePath, cancellationToken);
                        if (!verifyImg.IsSuccess)
                        {
                            issues.Add(new DraftSpecValidationIssue(
                                comp.Id, spec.Id,
                                verifyImg.Error!.Code,
                                verifyImg.Error!.Description,
                                verifyImg.Error!.Hint));
                            continue;
                        }
                    }
                }

                var parseRes = await specLoader.ParseFragmentAsync(
                    spec.Topic,
                    rawBody,
                    spec.Subtype,
                    content.ImagePath,
                    content.Caption,
                    content.AltText,
                    cancellationToken);

                if (!parseRes.IsSuccess)
                {
                    issues.Add(new DraftSpecValidationIssue(
                        comp.Id, spec.Id,
                        parseRes.Error!.Code,
                        parseRes.Error!.Description,
                        parseRes.Error!.Hint));
                    continue;
                }

                var structuralIssue = ValidateParsedSpec(comp.Id, spec, parseRes.Value, draft.AllowPlaceholdersOnFinalize);
                if (structuralIssue is not null)
                {
                    issues.Add(structuralIssue);
                    continue;
                }

                var wrapped = MarkdownSmartWrapper.SmartWrapSingleFragment(
                    spec.Topic, spec.Subtype, rawBody, content.ImagePath, content.Caption, content.AltText, out _);
                var assets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                MarkdownSmartWrapper.CollectReferencedAssets(wrapped, assets);
                bool assetMissing = false;
                foreach (var relAsset in assets)
                {
                    if (MarkdownSmartWrapper.IsPlaceholderAssetPath(relAsset) && draft.AllowPlaceholdersOnFinalize)
                        continue;

                    if (!PathConfinement.TryResolveInside(fullWs, relAsset, out var assetFull) || !File.Exists(assetFull))
                    {
                        issues.Add(new DraftSpecValidationIssue(
                            comp.Id, spec.Id,
                            "Draft.AssetNotFound",
                            $"Referenced asset '{relAsset}' does not exist in workspace.",
                            "Extract or copy the asset into ./assets/ before finalizing."));
                        assetMissing = true;
                        break;
                    }
                }

                if (assetMissing)
                    continue;

                await CollectInMemoryEntitiesAsync(
                    comp,
                    spec,
                    parseRes.Value,
                    fullWs,
                    articleBlocks,
                    linkCards,
                    quizQuestions,
                    targetLookup,
                    issues,
                    cancellationToken);
            }

            if (!hasAnyFilledSpec)
                continue;

            if (comp.Kind == BlueprintComponentKind.Article)
            {
                if (articleBlocks.Count > 0 || linkCards.Count > 0)
                {
                    // Avoid false Lint.EmptyComponent when an article only has link cards filled so far
                    if (articleBlocks.Count == 0)
                        articleBlocks.Add(ArticleBlock.Rehydrate($"__stub_{comp.Id}", comp.Id, 1, ArticleBlockKind.Text, "stub", null));

                    var artComp = SessionComponent.Rehydrate(
                        id: comp.Id,
                        sessionId: "DraftSession",
                        index: compIdx,
                        kind: ComponentKind.Article,
                        quiz: null,
                        articleBlocks: articleBlocks,
                        title: comp.Title,
                        refKey: comp.Id,
                        linkCards: linkCards);
                    lintComponents.Add(artComp);
                }
            }
            else if (quizQuestions.Count > 0)
            {
                var quiz = Quiz.Rehydrate(comp.Id, QuizType.Mixed, fullWs, quizQuestions, comp.Title);
                var quizComp = SessionComponent.Rehydrate(
                    id: comp.Id,
                    sessionId: "DraftSession",
                    index: compIdx,
                    kind: ComponentKind.Quiz,
                    quiz: quiz,
                    articleBlocks: [],
                    title: comp.Title,
                    refKey: comp.Id);
                lintComponents.Add(quizComp);
            }
        }

        if (lintHandler is not null && lintComponents.Count > 0)
        {
            var session = StudySession.Rehydrate(
                id: "DraftSession",
                workingDirectory: fullWs,
                activeComponentId: lintComponents[0].Id,
                components: lintComponents,
                name: draft.Title,
                description: draft.Description);

            var lintReport = await lintHandler.LintSessionInMemoryAsync(
                session,
                fullWs,
                cancellationToken,
                checkAssetDirectory: false,
                allowPlaceholderImages: draft.AllowPlaceholdersOnFinalize);

            var seenKeys = new HashSet<string>(
                issues.Select(i => $"{i.ComponentId}\0{i.SpecId}\0{i.ErrorCode}\0{i.Message}"),
                StringComparer.OrdinalIgnoreCase);

            foreach (var li in lintReport.Issues)
            {
                if (!string.Equals(li.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                    continue;

                var (mappedComp, mappedSpec) = MapLintTarget(li.TargetId, targetLookup, compFallbackSpec);
                var dedupKey = $"{mappedComp}\0{mappedSpec}\0{li.Code}\0{li.Message}";
                if (seenKeys.Add(dedupKey))
                {
                    issues.Add(new DraftSpecValidationIssue(
                        mappedComp,
                        mappedSpec,
                        li.Code,
                        li.Message));
                }
            }
        }

        return issues;
    }

    private static (string CompId, string SpecId) MapLintTarget(
        string targetId,
        Dictionary<string, (string CompId, string SpecId)> targetLookup,
        Dictionary<string, string> compFallbackSpec)
    {
        if (string.IsNullOrWhiteSpace(targetId))
            return ("draft", "session");

        if (targetLookup.TryGetValue(targetId, out var direct))
            return direct;

        var colonIdx = targetId.IndexOf(':');
        if (colonIdx > 0)
        {
            var prefix = targetId[..colonIdx];
            if (targetLookup.TryGetValue(prefix, out var prefixed))
                return prefixed;
            if (compFallbackSpec.TryGetValue(prefix, out var fallbackForPrefix))
                return (prefix, fallbackForPrefix);
        }

        if (compFallbackSpec.TryGetValue(targetId, out var fallbackSpec))
            return (targetId, fallbackSpec);

        return (targetId, "session");
    }

    private static async Task CollectInMemoryEntitiesAsync(
        BlueprintComponent comp,
        BlueprintSpecInstance spec,
        DeclarativeApplySpec parsed,
        string fullWs,
        List<ArticleBlock> articleBlocks,
        List<ArticleLinkCard> linkCards,
        List<Question> quizQuestions,
        Dictionary<string, (string CompId, string SpecId)> targetLookup,
        List<DraftSpecValidationIssue> issues,
        CancellationToken cancellationToken)
    {
        var blocks = parsed.Blocks ?? parsed.Components?.FirstOrDefault()?.Blocks;
        var links = parsed.Links ?? parsed.Components?.FirstOrDefault()?.Links;
        var questions = parsed.Questions ?? parsed.Components?.FirstOrDefault()?.Questions;

        if (links is { Count: > 0 })
        {
            foreach (var l in links)
            {
                var cardKey = $"{comp.Id}:link:{l.Id}";
                targetLookup[cardKey] = (comp.Id, spec.Id);
                linkCards.Add(new ArticleLinkCard(l.Id, l.Title, l.Text, l.ImagePath));
            }
        }

        if (blocks is { Count: > 0 })
        {
            foreach (var b in blocks)
            {
                var entityId = $"{comp.Id}__{spec.Id}__b{articleBlocks.Count + 1}";
                targetLookup[entityId] = (comp.Id, spec.Id);
                var bKind = (b.Kind ?? string.Empty).Trim().ToLowerInvariant();

                if (bKind == "text")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, comp.Id, articleBlocks.Count + 1, ArticleBlockKind.Text, b.Text, null, b.Ref));
                }
                else if (bKind == "image")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, comp.Id, articleBlocks.Count + 1, ArticleBlockKind.Image, null, b.ImagePath, b.Ref, b.Caption, b.Alt));
                }
                else if (bKind == "callout")
                {
                    ArticleBlock.TryParseCalloutTone(b.Tone, out var tone);
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, comp.Id, articleBlocks.Count + 1, ArticleBlockKind.Callout, b.Text, null, b.Ref, calloutTone: tone, calloutTitle: b.Title));
                }
                else if (bKind == "table")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, comp.Id, articleBlocks.Count + 1, ArticleBlockKind.Table, null, null, b.Ref, calloutTitle: b.Title, payloadJson: b.PayloadJson));
                }
                else if (bKind == "reveal")
                {
                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, comp.Id, articleBlocks.Count + 1, ArticleBlockKind.Reveal, null, null, b.Ref, calloutTitle: b.Title, payloadJson: b.PayloadJson));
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
                                issues.Add(new DraftSpecValidationIssue(comp.Id, spec.Id, "Draft.AssetNotFound",
                                    $"Referenced masks sidecar '{parsedDiag.SourceMasksPath}' was not found.",
                                    "Extract or copy the .masks.json file into ./assets/."));
                                continue;
                            }
                            var rawSidecar = await File.ReadAllTextAsync(sidecarFull, cancellationToken);
                            var boxesRes = Phase2PayloadRules.ParseMaskSidecarJson(rawSidecar);
                            if (!boxesRes.IsSuccess)
                            {
                                issues.Add(new DraftSpecValidationIssue(comp.Id, spec.Id, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
                                continue;
                            }
                            var annotations = (parsedDiag.Hotspots ?? [])
                                .Where(h => h is not null)
                                .Select(h => new DiagramHotspotAnnotation(h.Label ?? string.Empty, h.Note ?? string.Empty))
                                .ToList();
                            var resolved = Phase3PayloadRules.ResolveHotspotsFromSidecar(boxesRes.Value, annotations);
                            if (!resolved.IsSuccess)
                            {
                                issues.Add(new DraftSpecValidationIssue(comp.Id, spec.Id, resolved.Error!.Code, resolved.Error!.Description, resolved.Error!.Hint));
                                continue;
                            }
                            payloadJson = Phase1PayloadCodec.Serialize(parsedDiag with { ImagePath = imgPath ?? string.Empty, Hotspots = resolved.Value, SourceMasksPath = null });
                        }
                    }

                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, comp.Id, articleBlocks.Count + 1, ArticleBlockKind.DiagramExplore, null, imgPath, b.Ref, b.Caption, b.Alt, calloutTitle: b.Title, payloadJson: payloadJson));
                }
            }
        }

        if (questions is { Count: > 0 })
        {
            foreach (var q in questions)
            {
                var entityId = $"{comp.Id}__{spec.Id}__q{quizQuestions.Count + 1}";
                targetLookup[entityId] = (comp.Id, spec.Id);
                var qTypeNorm = (q.Type ?? string.Empty).Trim().ToLowerInvariant();

                if (qTypeNorm == "mcq")
                {
                    var opts = (q.Options ?? [])
                        .Select(o => McqOption.Create(Math.Max(1, o.Index), o.Text, o.ImagePath, o.IsCorrect))
                        .ToList();
                    int maxOpts = q.MaxOptions ?? Math.Max(4, opts.Count > 0 ? opts.Max(o => o.Index) : 4);
                    quizQuestions.Add(McqQuestion.Rehydrate(
                        entityId, comp.Id, quizQuestions.Count + 1,
                        q.Text ?? string.Empty, maxOpts, q.IsMultiCorrect, opts,
                        q.LayoutOverrides, q.ImagePath, q.Explanation, q.Ref));
                }
                else if (qTypeNorm == "flashcard")
                {
                    FlashcardSide.TryParsePosition(q.Front?.TextPosition, out var frontPos);
                    FlashcardSide.TryParsePosition(q.Back?.TextPosition, out var backPos);
                    var front = FlashcardSide.Rehydrate(q.Front?.Text, q.Front?.ImagePath, frontPos);
                    var back = FlashcardSide.Rehydrate(q.Back?.Text, q.Back?.ImagePath, backPos);
                    quizQuestions.Add(FlashcardQuestion.Rehydrate(entityId, comp.Id, quizQuestions.Count + 1, front, back, q.LayoutOverrides, q.Ref));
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
                            issues.Add(new DraftSpecValidationIssue(comp.Id, spec.Id, "Draft.AssetNotFound",
                                $"Referenced masks sidecar '{parsedRel.SourceMasksPath}' was not found.",
                                "Extract or copy the .masks.json file into ./assets/."));
                            continue;
                        }
                        var rawSidecar = await File.ReadAllTextAsync(sidecarFull, cancellationToken);
                        var boxesRes = Phase2PayloadRules.ParseMaskSidecarJson(rawSidecar, parsedRel.IncludeLabels);
                        if (!boxesRes.IsSuccess)
                        {
                            issues.Add(new DraftSpecValidationIssue(comp.Id, spec.Id, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
                            continue;
                        }
                        if (parsedRel.IncludeLabels is { Count: > 0 } && boxesRes.Value.Count == 0)
                        {
                            issues.Add(new DraftSpecValidationIssue(comp.Id, spec.Id, "Relabel.IncludeMatchedNoBoxes",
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

                    quizQuestions.Add(PayloadQuestion.Rehydrate(entityId, comp.Id, quizQuestions.Count + 1, qType, payloadJson, q.LayoutOverrides, q.Ref));
                }
            }
        }
    }

    private static DraftSpecValidationIssue? ValidateParsedSpec(
        string compId,
        BlueprintSpecInstance spec,
        DeclarativeApplySpec parsed,
        bool allowPlaceholders)
    {
        var blocks = parsed.Blocks ?? parsed.Components?.FirstOrDefault()?.Blocks;
        var questions = parsed.Questions ?? parsed.Components?.FirstOrDefault()?.Questions;

        if (questions is { Count: > 0 })
        {
            var q = questions[0];
            var qType = (q.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (qType == "mcq")
            {
                if (string.IsNullOrWhiteSpace(q.Text) && string.IsNullOrWhiteSpace(q.ImagePath))
                    return new(compId, spec.Id, "Lint.McqEmptyPrompt", "MCQ must have a non-empty stem or image.");
                if (q.Options.Count < 2 || q.Options.Count > 26)
                    return new(compId, spec.Id, "Lint.McqOptionCount", $"MCQ must have 2..26 options (found {q.Options.Count}).");
                if (!q.Options.Any(o => o.IsCorrect))
                    return new(compId, spec.Id, "Lint.McqNoCorrectOption", "MCQ must mark at least one option with '- [x]'.");
            }
            else if (qType == "flashcard")
            {
                bool hasFront = q.Front is not null && (!string.IsNullOrWhiteSpace(q.Front.Text) || !string.IsNullOrWhiteSpace(q.Front.ImagePath));
                bool hasBack = q.Back is not null && (!string.IsNullOrWhiteSpace(q.Back.Text) || !string.IsNullOrWhiteSpace(q.Back.ImagePath));
                if (!hasFront || !hasBack)
                    return new(compId, spec.Id, "Lint.FlashcardEmptySide", "Flashcard must have non-empty :::front and :::back content.");
            }
            else if (qType == "spot-error" && !string.IsNullOrWhiteSpace(q.PayloadJson))
            {
                if (Phase1PayloadCodec.TryDeserialize<SpotErrorPayload>(q.PayloadJson, out var spot) && spot is not null)
                {
                    int candidateCount = spot.Segments.Count(s => s.IsCandidate);
                    if (candidateCount < 2)
                        return new(compId, spec.Id, "Lint.SpotErrorSpans", "spot-error requires at least 2 [span] tokens.");
                }
            }
            else if (qType == "relabel" && !allowPlaceholders)
            {
                string? relabelImg = q.ImagePath;
                if (string.IsNullOrWhiteSpace(relabelImg) &&
                    Phase1PayloadCodec.TryDeserialize<RelabelImagePayload>(q.PayloadJson, out var rel))
                {
                    relabelImg = rel?.ImagePath;
                }
                if (string.IsNullOrWhiteSpace(relabelImg))
                    return new(compId, spec.Id, "Lint.RelabelMissingImage", "relabel requires a workspace-relative image.");
            }
        }
        else if (blocks is { Count: > 0 })
        {
            var b = blocks[0];
            var bKind = (b.Kind ?? string.Empty).Trim().ToLowerInvariant();
            if (bKind == "text" && string.IsNullOrWhiteSpace(b.Text))
                return new(compId, spec.Id, "Lint.EmptyTextBlock", "Text block cannot be empty.");
            if (bKind == "image" && string.IsNullOrWhiteSpace(b.ImagePath))
                return new(compId, spec.Id, "Lint.MissingImagePath", "Image block requires a valid image path.");
            if (bKind == "diagram-explore" && !allowPlaceholders)
            {
                string? diagImg = b.ImagePath;
                if (string.IsNullOrWhiteSpace(diagImg) &&
                    Phase1PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var diag))
                {
                    diagImg = diag?.ImagePath;
                }
                if (string.IsNullOrWhiteSpace(diagImg))
                    return new(compId, spec.Id, "Lint.DiagramExploreMissingImage", "diagram-explore requires a workspace-relative image.");
            }
        }

        return null;
    }
}
