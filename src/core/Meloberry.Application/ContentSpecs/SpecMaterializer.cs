using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs;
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
            return new Error("File.NotFound", $"{specLabel} masks sidecar file '{rawPath}' was not found.", ErrorType.NotFound);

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
        IReadOnlyList<RelabelIncludeEntry>? include,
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

    private sealed record ResolvedDiagramSidecar(
        IReadOnlyList<DiagramHotspot> Hotspots,
        IReadOnlyList<IReadOnlyList<double>>? AvoidRects);

    private sealed record ResolvedRelabelSidecar(
        IReadOnlyList<RelabelBox> Boxes,
        IReadOnlyList<IReadOnlyList<double>>? AvoidRects);

    private static async Task<Result<ResolvedDiagramSidecar>> LoadDiagramSidecarWithAvoidAsync(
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
            .Select(h => new DiagramHotspotAnnotation(h.Label ?? string.Empty, h.Note ?? string.Empty, h.Masks))
            .ToList();

        var resolved = PayloadRules.ResolveHotspotsFromSidecar(boxesRes.Value, annotations);
        if (!resolved.IsSuccess)
            return resolved.Error!;

        var avoid = PayloadRules.ComputeUnmaskedAvoidRects(
            boxesRes.Value,
            resolved.Value.SelectMany(h => h.EffectiveRects));
        return new ResolvedDiagramSidecar(resolved.Value, avoid);
    }

    private static async Task<Result<IReadOnlyList<DiagramHotspot>>> LoadDiagramHotspotsFromFileAsync(
        string sidecarFullPath,
        IReadOnlyList<DiagramHotspot>? rawHotspots,
        ISidecarFileReader fileReader,
        CancellationToken cancellationToken)
    {
        var res = await LoadDiagramSidecarWithAvoidAsync(sidecarFullPath, rawHotspots, fileReader, cancellationToken);
        return res.IsSuccess ? Result<IReadOnlyList<DiagramHotspot>>.Success(res.Value.Hotspots) : res.Error!;
    }

    private static async Task<Result<ResolvedRelabelSidecar>> LoadRelabelSidecarWithAvoidAsync(
        string sidecarFullPath,
        string rawMasksPath,
        IReadOnlyList<RelabelIncludeEntry>? include,
        ISidecarFileReader fileReader,
        CancellationToken cancellationToken)
    {
        var rawSidecar = await fileReader.ReadAllTextAsync(sidecarFullPath, cancellationToken);
        var allBoxesRes = PayloadRules.ParseMaskSidecarJson(rawSidecar);
        if (!allBoxesRes.IsSuccess)
            return allBoxesRes.Error!;

        var boxesRes = include is { Count: > 0 }
            ? PayloadRules.ParseMaskSidecarJson(rawSidecar, include)
            : allBoxesRes;
        if (!boxesRes.IsSuccess)
            return boxesRes.Error!;

        if (include is { Count: > 0 } && boxesRes.Value.Count == 0)
            return new Error("Relabel.IncludeMatchedNoBoxes", $"Relabel 'include' filter matched 0 boxes in sidecar '{rawMasksPath}'.", ErrorType.Validation);

        var avoid = PayloadRules.ComputeUnmaskedAvoidRects(
            allBoxesRes.Value,
            boxesRes.Value.SelectMany(b => b.EffectiveRects));
        return new ResolvedRelabelSidecar(boxesRes.Value, avoid);
    }

    private static async Task<Result<IReadOnlyList<RelabelBox>>> LoadRelabelBoxesFromFileAsync(
        string sidecarFullPath,
        string rawMasksPath,
        IReadOnlyList<RelabelIncludeEntry>? include,
        ISidecarFileReader fileReader,
        CancellationToken cancellationToken)
    {
        var res = await LoadRelabelSidecarWithAvoidAsync(sidecarFullPath, rawMasksPath, include, fileReader, cancellationToken);
        return res.IsSuccess ? Result<IReadOnlyList<RelabelBox>>.Success(res.Value.Boxes) : res.Error!;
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
                            var resolved = await LoadDiagramSidecarWithAvoidAsync(sidecarFull, parsedDiag.Hotspots, fileReader, cancellationToken);
                            if (!resolved.IsSuccess)
                            {
                                issues.Add(new SpecMaterializationIssue(componentId, specId, resolved.Error!.Code, resolved.Error!.Description, resolved.Error!.Hint));
                                continue;
                            }
                            payloadJson = PayloadCodec.Serialize(parsedDiag with
                            {
                                ImagePath = imgPath ?? string.Empty,
                                Hotspots = resolved.Value.Hotspots,
                                MasksPath = null,
                                AvoidRects = resolved.Value.AvoidRects
                            });
                        }
                        else if (parsedDiag.Hotspots is { Count: > 0 } &&
                                 parsedDiag.Hotspots.Any(h => h is not null && h.Rects is { Count: > 0 } && (h.Rect is null || h.Rect.Count != 4)))
                        {
                            var normalizedHotspots = parsedDiag.Hotspots
                                .Where(h => h is not null)
                                .Select((h, idx) =>
                                {
                                    var normRects = NormalizeMultiRects(h.Rect, h.Rects, out var primaryRect);
                                    return h with { Index = idx, Rect = primaryRect, Rects = normRects };
                                })
                                .ToList();
                            payloadJson = PayloadCodec.Serialize(parsedDiag with { ImagePath = imgPath ?? string.Empty, Hotspots = normalizedHotspots });
                        }
                    }

                    articleBlocks.Add(ArticleBlock.Rehydrate(entityId, componentId, articleBlocks.Count + 1, ArticleBlockKind.DiagramExplore, null, imgPath, b.Ref, b.Caption, b.Alt, title: b.Title, payloadJson: payloadJson));
                }
                if (b.SourceCitation is not null && articleBlocks.Count > 0 && articleBlocks[^1].Id == entityId)
                {
                    articleBlocks[^1].SetSourceCitation(b.SourceCitation);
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
                    int maxOpts = q.MaxOptions ?? Math.Clamp(opts.Count > 0 ? Math.Max(opts.Max(o => o.Index), opts.Count) : 2, 2, 26);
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

                    quizQuestions.Add(PayloadQuestion.Rehydrate(entityId, componentId, quizQuestions.Count + 1, qType, payloadJson, q.LayoutOverrides, q.Ref));
                }
                if (quizQuestions.Count > 0 && quizQuestions[^1].Id == entityId)
                {
                    if (q.SourceCitation is not null)
                        quizQuestions[^1].SetSourceCitation(q.SourceCitation);
                    if (q.StageIndex > 0)
                        quizQuestions[^1].SetStageIndex(q.StageIndex);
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
            parsedRel is null)
        {
            return payloadJson;
        }

        if (string.IsNullOrWhiteSpace(parsedRel.MasksPath))
        {
            if (parsedRel.Boxes is { Count: > 0 } &&
                parsedRel.Boxes.Any(b => b is not null && b.Rects is { Count: > 0 } && (b.Rect is null || b.Rect.Count != 4)))
            {
                var normalizedBoxes = parsedRel.Boxes
                    .Where(b => b is not null)
                    .Select((b, idx) =>
                    {
                        var normRects = NormalizeMultiRects(b.Rect, b.Rects, out var primaryRect);
                        return b with { Index = idx + 1, Rect = primaryRect, Rects = normRects };
                    })
                    .ToList();
                return PayloadCodec.Serialize(parsedRel with { Boxes = normalizedBoxes });
            }
            return payloadJson;
        }

        if (!PathConfinement.TryResolveInside(fullWs, parsedRel.MasksPath, out var sidecarFull) || !fileReader.FileExists(sidecarFull))
        {
            issues.Add(new SpecMaterializationIssue(componentId, specId, "Draft.AssetNotFound",
                $"Referenced masks sidecar '{parsedRel.MasksPath}' was not found.",
                "Extract or copy the .meta.json file into ./assets/."));
            return null;
        }

        var boxesRes = await LoadRelabelSidecarWithAvoidAsync(sidecarFull, parsedRel.MasksPath, parsedRel.Include, fileReader, cancellationToken);
        if (!boxesRes.IsSuccess)
        {
            issues.Add(new SpecMaterializationIssue(componentId, specId, boxesRes.Error!.Code, boxesRes.Error!.Description, boxesRes.Error!.Hint));
            return null;
        }

        var imgPath = !string.IsNullOrWhiteSpace(parsedRel.ImagePath) ? parsedRel.ImagePath : (fallbackImagePath ?? string.Empty);
        return PayloadCodec.Serialize(parsedRel with
        {
            ImagePath = imgPath,
            Boxes = boxesRes.Value.Boxes,
            MasksPath = null,
            Include = null,
            AvoidRects = boxesRes.Value.AvoidRects
        });
    }

    /// <summary>
    /// Materializes a single canonical <see cref="ArticleBlock"/> from a declarative block spec,
    /// delegating image staging to <paramref name="resolveImageAsync"/> so ContentSpecs remains decoupled from Media.
    /// </summary>
    public static async Task<Result<ArticleBlock>> MaterializeArticleBlockAsync(
        SessionComponent component,
        string blockId,
        DeclarativeArticleBlockSpec blockSpec,
        string componentAssetDirectory,
        string? specRootDirectory,
        ISidecarFileReader sidecarFileReader,
        Func<string?, CancellationToken, Task<Result<string?>>> resolveImageAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(blockSpec);
        ArgumentNullException.ThrowIfNull(sidecarFileReader);
        ArgumentNullException.ThrowIfNull(resolveImageAsync);

        var bKind = blockSpec.Kind?.Trim().ToLowerInvariant();
        if (bKind == "text")
        {
            if (!string.IsNullOrWhiteSpace(blockSpec.ImagePath) || !string.IsNullOrWhiteSpace(blockSpec.Caption) ||
                !string.IsNullOrWhiteSpace(blockSpec.Alt) || !string.IsNullOrWhiteSpace(blockSpec.Tone) ||
                !string.IsNullOrWhiteSpace(blockSpec.Title) || !string.IsNullOrWhiteSpace(blockSpec.PayloadJson))
            {
                return new Error("Json.InvalidFieldForType", "Article text block only supports 'kind', 'text', and optional 'ref'.", ErrorType.Validation);
            }

            var res = component.AddTextBlock(blockId, blockSpec.Text ?? string.Empty);
            if (res.IsSuccess && blockSpec.SourceCitation is not null) res.Value.SetSourceCitation(blockSpec.SourceCitation);
            return res;
        }

        if (bKind == "image")
        {
            if (!string.IsNullOrWhiteSpace(blockSpec.Text) || !string.IsNullOrWhiteSpace(blockSpec.Tone) ||
                !string.IsNullOrWhiteSpace(blockSpec.Title) || !string.IsNullOrWhiteSpace(blockSpec.PayloadJson))
                return new Error("Json.InvalidFieldForType", "Article image block cannot specify 'text', 'tone', 'title', or table payload fields.", ErrorType.Validation);
            if (string.IsNullOrWhiteSpace(blockSpec.ImagePath))
                return new Error("Json.InvalidSpec", "Article image block requires 'imagePath'.", ErrorType.Validation);

            var imgRes = await resolveImageAsync(blockSpec.ImagePath, cancellationToken);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            if (string.IsNullOrWhiteSpace(imgRes.Value))
                return new Error("Json.InvalidSpec", "Article image block requires a valid 'imagePath'.", ErrorType.Validation);

            var res = component.AddImageBlock(blockId, imgRes.Value, caption: blockSpec.Caption, alt: blockSpec.Alt);
            if (res.IsSuccess && blockSpec.SourceCitation is not null) res.Value.SetSourceCitation(blockSpec.SourceCitation);
            return res;
        }

        if (bKind == "callout")
        {
            if (!string.IsNullOrWhiteSpace(blockSpec.ImagePath) || !string.IsNullOrWhiteSpace(blockSpec.Caption) ||
                !string.IsNullOrWhiteSpace(blockSpec.Alt) || !string.IsNullOrWhiteSpace(blockSpec.PayloadJson))
                return new Error("Json.InvalidFieldForType", "Article callout block cannot specify 'imagePath', 'caption', 'alt', or table payload fields.", ErrorType.Validation);

            CalloutTone tone = CalloutTone.Pearl;
            if (!string.IsNullOrWhiteSpace(blockSpec.Tone) && !ArticleBlock.TryParseCalloutTone(blockSpec.Tone, out tone))
                return ArticleErrors.InvalidCalloutTone(blockSpec.Tone);

            var res = component.AddCalloutBlock(blockId, tone, blockSpec.Text ?? string.Empty, blockSpec.Title);
            if (res.IsSuccess && blockSpec.SourceCitation is not null) res.Value.SetSourceCitation(blockSpec.SourceCitation);
            return res;
        }

        if (bKind == "table")
        {
            if (!string.IsNullOrWhiteSpace(blockSpec.Text) || !string.IsNullOrWhiteSpace(blockSpec.ImagePath) ||
                !string.IsNullOrWhiteSpace(blockSpec.Alt) || !string.IsNullOrWhiteSpace(blockSpec.Tone))
                return new Error("Json.InvalidFieldForType", "Article table block cannot specify 'text', 'imagePath', 'alt', or 'tone'.", ErrorType.Validation);

            if (!PayloadCodec.TryDeserialize<TableBlockPayload>(blockSpec.PayloadJson, out var tablePayload) || tablePayload is null)
                return ArticleErrors.InvalidTablePayload("Table block requires valid 'headers' and 'rows' data.");

            var canonicalJson = PayloadCodec.Serialize(tablePayload);
            var res = component.AddTableBlock(blockId, canonicalJson, tablePayload.Title ?? blockSpec.Title);
            if (res.IsSuccess && blockSpec.SourceCitation is not null) res.Value.SetSourceCitation(blockSpec.SourceCitation);
            return res;
        }

        if (bKind == "diagram-explore")
        {
            if (!string.IsNullOrWhiteSpace(blockSpec.Text) || !string.IsNullOrWhiteSpace(blockSpec.Tone))
                return new Error("Json.InvalidFieldForType", "Article diagram-explore block cannot specify 'text' or 'tone'.", ErrorType.Validation);

            if (!PayloadCodec.TryDeserialize<DiagramExplorePayload>(blockSpec.PayloadJson, out var parsedDiag) || parsedDiag is null)
                return ArticleErrors.InvalidDiagramExplorePayload("Diagram Explorer block requires valid payload data.");

            var rawImgPath = !string.IsNullOrWhiteSpace(parsedDiag.ImagePath) ? parsedDiag.ImagePath : blockSpec.ImagePath;
            if (string.IsNullOrWhiteSpace(rawImgPath))
                return new Error("Json.InvalidSpec", "Article diagram-explore block requires 'imagePath'.", ErrorType.Validation);

            var imgRes = await resolveImageAsync(rawImgPath, cancellationToken);
            if (!imgRes.IsSuccess) return imgRes.Error!;
            if (string.IsNullOrWhiteSpace(imgRes.Value))
                return new Error("Json.InvalidSpec", "Article diagram-explore block requires a valid 'imagePath'.", ErrorType.Validation);

            var canonicalDiagRes = await MaterializeDiagramExplorePayloadAsync(
                parsedDiag, imgRes.Value, componentAssetDirectory, specRootDirectory, sidecarFileReader, cancellationToken);
            if (!canonicalDiagRes.IsSuccess) return canonicalDiagRes.Error!;

            var res = component.AddDiagramExploreBlock(blockId, imgRes.Value, canonicalDiagRes.Value, parsedDiag.Title, parsedDiag.Caption, blockSpec.Alt);
            if (res.IsSuccess && blockSpec.SourceCitation is not null) res.Value.SetSourceCitation(blockSpec.SourceCitation);
            return res;
        }

        if (bKind == "reveal")
        {
            if (!string.IsNullOrWhiteSpace(blockSpec.Text) || !string.IsNullOrWhiteSpace(blockSpec.ImagePath) ||
                !string.IsNullOrWhiteSpace(blockSpec.Caption) || !string.IsNullOrWhiteSpace(blockSpec.Alt) ||
                !string.IsNullOrWhiteSpace(blockSpec.Tone))
            {
                return new Error("Json.InvalidFieldForType", "Article reveal block cannot specify 'text', 'imagePath', 'caption', 'alt', or 'tone'.", ErrorType.Validation);
            }

            if (!PayloadCodec.TryDeserialize<RevealBlockPayload>(blockSpec.PayloadJson, out var parsedRev) || parsedRev is null)
                return ArticleErrors.InvalidRevealPayload("Reveal block requires valid steps payload data.");

            var revTitle = parsedRev.Title;
            var revSteps = (parsedRev.Steps ?? [])
                .Where(s => s is not null)
                .Select((s, idx) => new RevealStep(idx, s.Heading?.Trim() ?? string.Empty, s.Body?.Trim() ?? string.Empty))
                .ToList();
            var canonicalRev = PayloadCodec.Serialize(new RevealBlockPayload(
                string.IsNullOrWhiteSpace(revTitle) ? null : revTitle.Trim(),
                parsedRev.ShowFirst,
                revSteps));

            var res = component.AddRevealBlock(blockId, canonicalRev, revTitle);
            if (res.IsSuccess && blockSpec.SourceCitation is not null) res.Value.SetSourceCitation(blockSpec.SourceCitation);
            return res;
        }

        return new Error("Json.InvalidSpec", $"Unsupported article block kind '{blockSpec.Kind}'. Use 'text', 'image', 'callout', 'table', 'diagram-explore', or 'reveal'.", ErrorType.Validation);
    }

    public static async Task<Result<string>> MaterializeDiagramExplorePayloadAsync(
        DiagramExplorePayload parsed,
        string resolvedImagePath,
        string componentAssetDirectory,
        string? specRootDirectory,
        ISidecarFileReader sidecarFileReader,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DiagramHotspot> hotspots = parsed.Hotspots ?? [];
        IReadOnlyList<IReadOnlyList<double>>? avoidRects = parsed.AvoidRects;
        if (!string.IsNullOrWhiteSpace(parsed.MasksPath))
        {
            var sidecarRes = ResolveConfinedSidecarFile(
                parsed.MasksPath,
                componentAssetDirectory,
                sidecarFileReader,
                specRootDirectory,
                specLabel: "Diagram-explore",
                errorPrefix: "DiagramExplore");
            if (!sidecarRes.IsSuccess) return sidecarRes.Error!;
            var resolvedSidecar = await LoadDiagramSidecarWithAvoidAsync(sidecarRes.Value, hotspots, sidecarFileReader, cancellationToken);
            if (!resolvedSidecar.IsSuccess) return resolvedSidecar.Error!;
            hotspots = resolvedSidecar.Value.Hotspots;
            avoidRects = resolvedSidecar.Value.AvoidRects;
        }
        else
        {
            hotspots = hotspots
                .Where(h => h is not null)
                .Select((h, idx) =>
                {
                    var normRects = NormalizeMultiRects(h.Rect, h.Rects, out var primaryRect);
                    return new DiagramHotspot(
                        idx,
                        h.Label?.Trim() ?? string.Empty,
                        h.Note?.Trim() ?? string.Empty,
                        primaryRect,
                        normRects);
                })
                .ToList();
        }

        return PayloadCodec.Serialize(new DiagramExplorePayload(
            resolvedImagePath,
            string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
            string.IsNullOrWhiteSpace(parsed.Caption) ? null : parsed.Caption.Trim(),
            hotspots,
            MasksPath: null,
            AvoidRects: avoidRects));
    }

    /// <summary>
    /// Materializes a canonical <see cref="Question"/> from a declarative JSON question spec,
    /// delegating image staging to <paramref name="resolveImageAsync"/> so ContentSpecs remains decoupled from Media.
    /// </summary>
    public static async Task<Result<Question>> MaterializeQuestionAsync(
        string questionId,
        string containerId,
        int initialIndex,
        JsonQuestionSpec spec,
        string componentAssetDirectory,
        string? specRootDirectory,
        ISidecarFileReader sidecarFileReader,
        Func<string?, CancellationToken, Task<Result<string?>>> resolveImageAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(sidecarFileReader);
        ArgumentNullException.ThrowIfNull(resolveImageAsync);

        var typeNormalized = spec.Type?.Trim().ToLowerInvariant();
        if (typeNormalized == "mcq")
        {
            if (spec.Front is not null || spec.Back is not null)
                return new Error("Json.InvalidFieldForType", "MCQ question JSON cannot specify flashcard 'front' or 'back' fields.", ErrorType.Validation);

            var mcq = McqQuestion.CreateNew(questionId, containerId, initialIndex);
            if (!string.IsNullOrWhiteSpace(spec.Ref))
            {
                var refRes = mcq.SetRefKey(spec.Ref);
                if (!refRes.IsSuccess) return refRes.Error!;
            }
            if (!string.IsNullOrWhiteSpace(spec.Text))
            {
                var textRes = mcq.SetText(spec.Text);
                if (!textRes.IsSuccess) return textRes.Error!;
            }
            if (!string.IsNullOrWhiteSpace(spec.ImagePath))
            {
                var promptImg = await resolveImageAsync(spec.ImagePath, cancellationToken);
                if (!promptImg.IsSuccess) return promptImg.Error!;
                mcq.SetImage(promptImg.Value);
            }
            if (!string.IsNullOrWhiteSpace(spec.Explanation))
            {
                mcq.SetExplanation(spec.Explanation);
            }

            var seenIndices = new HashSet<int>();
            int correctCount = 0;
            foreach (var opt in spec.Options)
            {
                if (opt.Index < 1)
                    return IndexErrors.OutOfIndexBounds(opt.Index, 1, 26);
                if (!seenIndices.Add(opt.Index))
                    return new Error("Json.DuplicateOptionIndex", $"MCQ contains duplicate option index {opt.Index}.", ErrorType.Validation, Path: "options");
                if (opt.IsCorrect) correctCount++;
            }
            if (!spec.IsMultiCorrect && correctCount > 1)
                return new Error("Question.MultipleCorrectInSingle", $"Single-select MCQ specifies {correctCount} correct options. Set 'isMultiCorrect': true or mark only one option correct.", ErrorType.Validation, Path: "options");

            int highestIndex = spec.Options.Count == 0 ? 0 : spec.Options.Max(o => o.Index);
            if (spec.MaxOptions.HasValue)
            {
                var maxRes = mcq.SetMaxOptions(spec.MaxOptions.Value);
                if (!maxRes.IsSuccess) return maxRes.Error!;
                if (highestIndex > mcq.MaxOptions)
                    return new Error("Question.OptionIndexExceedsMaxOptions", $"Option index {highestIndex} exceeds configured maxOptions ({mcq.MaxOptions}). Increase maxOptions (up to 26) or remove extra options.", ErrorType.Validation, Path: "options");
            }
            else
            {
                if (highestIndex > 26 || spec.Options.Count > 26)
                    return QuestionErrors.InvalidMaxOptions(Math.Max(highestIndex, spec.Options.Count));
                int inferredMax = Math.Clamp(Math.Max(highestIndex, spec.Options.Count), 2, 26);
                var maxRes = mcq.SetMaxOptions(inferredMax);
                if (!maxRes.IsSuccess) return maxRes.Error!;
            }
            if (spec.IsMultiCorrect) mcq.ConvertToMultiple();
            if (spec.ShuffleOptions) mcq.SetShuffleOptions(true);

            foreach (var opt in spec.Options)
            {
                var imgRes = await resolveImageAsync(opt.ImagePath, cancellationToken);
                if (!imgRes.IsSuccess) return imgRes.Error!;

                var optRes = mcq.SetOption(opt.Index, opt.Text, imgRes.Value, opt.Explanation);
                if (!optRes.IsSuccess) return optRes.Error!;

                if (opt.IsCorrect)
                {
                    var correctRes = mcq.MarkCorrect(opt.Index);
                    if (!correctRes.IsSuccess) return correctRes.Error!;
                }
            }

            if (spec.SourceCitation is not null) mcq.SetSourceCitation(spec.SourceCitation);
            var layoutRes = ApplyQuestionLayoutOverrides(mcq, spec.LayoutOverrides);
            return layoutRes.IsSuccess ? mcq : layoutRes.Error!;
        }

        if (typeNormalized == "flashcard")
        {
            if (!string.IsNullOrWhiteSpace(spec.Text) || spec.MaxOptions.HasValue || spec.IsMultiCorrect ||
                spec.Options.Count > 0 || !string.IsNullOrWhiteSpace(spec.ImagePath) || !string.IsNullOrWhiteSpace(spec.Explanation))
                return new Error("Json.InvalidFieldForType", "Flashcard question JSON cannot specify MCQ fields ('text', 'options', 'maxOptions', 'isMultiCorrect', 'imagePath', 'explanation').", ErrorType.Validation);

            var card = FlashcardQuestion.CreateNew(questionId, containerId, initialIndex);
            if (!string.IsNullOrWhiteSpace(spec.Ref))
            {
                var refRes = card.SetRefKey(spec.Ref);
                if (!refRes.IsSuccess) return refRes.Error!;
            }
            if (spec.Front is not null)
            {
                var frontRes = await ApplyFlashcardSideAsync(card, FlashcardFace.Front, spec.Front, resolveImageAsync, cancellationToken);
                if (!frontRes.IsSuccess) return frontRes.Error!;
            }
            if (spec.Back is not null)
            {
                var backRes = await ApplyFlashcardSideAsync(card, FlashcardFace.Back, spec.Back, resolveImageAsync, cancellationToken);
                if (!backRes.IsSuccess) return backRes.Error!;
            }

            if (spec.SourceCitation is not null) card.SetSourceCitation(spec.SourceCitation);
            var layoutRes = ApplyQuestionLayoutOverrides(card, spec.LayoutOverrides);
            return layoutRes.IsSuccess ? card : layoutRes.Error!;
        }

        if (Quiz.TryParseQuestionType(typeNormalized, out var qType) &&
            qType is not (QuestionType.Mcq or QuestionType.Flashcard) &&
            DomainContentSpecRegistry.TryGetByQuestionType(qType, out _))
        {
            if (spec.Front is not null || spec.Back is not null || spec.MaxOptions.HasValue ||
                spec.IsMultiCorrect || spec.Options.Count > 0 ||
                (!string.IsNullOrWhiteSpace(spec.ImagePath) && qType is not (QuestionType.RelabelImage or QuestionType.SpotError or QuestionType.Numeric)))
            {
                return new Error("Json.InvalidFieldForType", $"Question type '{Question.ToWireString(qType)}' cannot specify MCQ/Flashcard fields ('front', 'back', 'options', 'maxOptions', 'isMultiCorrect', 'imagePath').", ErrorType.Validation);
            }

            var canonicalPayloadRes = await MaterializeQuestionPayloadAsync(
                questionId, containerId, qType, spec, componentAssetDirectory, specRootDirectory, sidecarFileReader, resolveImageAsync, cancellationToken);
            if (!canonicalPayloadRes.IsSuccess) return canonicalPayloadRes.Error!;

            var createdRes = PayloadQuestion.Create(questionId, containerId, initialIndex, qType, canonicalPayloadRes.Value ?? "{}");
            if (!createdRes.IsSuccess) return createdRes.Error!;
            var pq = createdRes.Value;

            if (!string.IsNullOrWhiteSpace(spec.Ref))
            {
                var refRes = pq.SetRefKey(spec.Ref);
                if (!refRes.IsSuccess) return refRes.Error!;
            }

            if (spec.SourceCitation is not null) pq.SetSourceCitation(spec.SourceCitation);
            var layoutRes = ApplyQuestionLayoutOverrides(pq, spec.LayoutOverrides);
            return layoutRes.IsSuccess ? pq : layoutRes.Error!;
        }

        return QuestionErrors.InvalidType(spec.Type ?? string.Empty);
    }

    private static async Task<Result<string?>> MaterializeQuestionPayloadAsync(
        string questionId,
        string containerId,
        QuestionType qType,
        JsonQuestionSpec spec,
        string componentAssetDirectory,
        string? specRootDirectory,
        ISidecarFileReader sidecarFileReader,
        Func<string?, CancellationToken, Task<Result<string?>>> resolveImageAsync,
        CancellationToken cancellationToken)
    {
        if (qType == QuestionType.FillBlank)
        {
            if (!PayloadCodec.TryDeserialize<FillBlankPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Fill-in-the-blank question requires valid 'text' payload data.", ErrorType.Validation);
            var slotsRes = PayloadRules.ParseFillBlankTemplate(parsed.Text);
            var placeholder = string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim();
            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
            {
                var imgCopy = await resolveImageAsync(parsed.ImagePath, cancellationToken);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImg = imgCopy.Value;
            }
            return PayloadCodec.Serialize(parsed with { Blanks = slotsRes.IsSuccess ? slotsRes.Value : [], Placeholder = placeholder, ImagePath = storedImg });
        }

        if (qType == QuestionType.AssertionReason)
        {
            if (!PayloadCodec.TryDeserialize<AssertionReasonPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Assertion-Reason question requires 'assertion', 'reason', and 'answer'.", ErrorType.Validation);
            var normalizedAnswer = parsed.CustomOptions is { Count: > 0 }
                ? (parsed.Answer ?? string.Empty).Trim()
                : PayloadRules.NormalizeAssertionReasonAnswer(parsed.Answer);
            var resolvedScheme = PayloadRules.ResolveAssertionReasonScheme(parsed.Scheme, normalizedAnswer);
            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
            {
                var imgCopy = await resolveImageAsync(parsed.ImagePath, cancellationToken);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImg = imgCopy.Value;
            }
            var customOpts = parsed.CustomOptions is { Count: > 0 }
                ? parsed.CustomOptions.Where(o => o is not null).Select(o => new AssertionReasonCustomOption(o.Code.Trim(), o.Label.Trim())).ToList()
                : null;
            return PayloadCodec.Serialize(parsed with { Answer = normalizedAnswer, Scheme = resolvedScheme, ImagePath = storedImg, CustomOptions = customOpts });
        }

        if (qType == QuestionType.SpotError)
        {
            if (!PayloadCodec.TryDeserialize<SpotErrorPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Spot-the-error question requires valid 'text' payload data.", ErrorType.Validation);
            var segsRes = PayloadRules.ParseSpotErrorTemplate(parsed.Text);
            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
            {
                var imgCopy = await resolveImageAsync(parsed.ImagePath, cancellationToken);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImg = imgCopy.Value;
            }
            return PayloadCodec.Serialize(parsed with { Segments = segsRes.IsSuccess ? segsRes.Value : [], ImagePath = storedImg });
        }

        if (qType == QuestionType.Differentiation)
        {
            if (!PayloadCodec.TryDeserialize<DifferentiationPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Differentiation question requires 'mode', 'headers', and 'rows'.", ErrorType.Validation);

            var mode = PayloadRules.NormalizeDiffMode(parsed.Mode);
            var headers = parsed.Headers ?? [];
            var rows = parsed.Rows ?? [];
            var alignments = parsed.Alignments is { Count: > 0 }
                ? parsed.Alignments
                : Enumerable.Repeat("left", headers.Count).ToList();
            var specialRes = PayloadRules.ParseDifferentiationTable(mode, headers, rows);
            var distractors = (parsed.Distractors ?? [])
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => d.Trim())
                .ToList();
            return PayloadCodec.Serialize(new DifferentiationPayload(
                mode,
                string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
                parsed.Bank,
                parsed.Fuzzy,
                parsed.CaseSensitive,
                parsed.AllowNoError,
                headers,
                alignments,
                rows,
                specialRes.IsSuccess ? specialRes.Value : [],
                string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
                string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim(),
                distractors.Count > 0 ? distractors : null,
                parsed.RequireFix,
                parsed.ShuffleBank));
        }

        if (qType == QuestionType.Mechanism)
        {
            if (!PayloadCodec.TryDeserialize<MechanismPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Mechanism question requires a 'steps' array.", ErrorType.Validation);

            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
            {
                var imgCopy = await resolveImageAsync(parsed.ImagePath, cancellationToken);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImg = imgCopy.Value;
            }
            var rawSteps = parsed.Steps ?? [];
            var normalizedSteps = new List<MechanismStep>(rawSteps.Count);
            for (int idx = 0; idx < rawSteps.Count; idx++)
            {
                var s = rawSteps[idx];
                if (s is null)
                    return new Error("Json.InvalidQuestion", $"Mechanism step at index {idx} cannot be null.", ErrorType.Validation);
                normalizedSteps.Add(new MechanismStep(
                    idx + 1,
                    s.IsDistractor ? 0 : s.OrderGroup,
                    s.Text?.Trim() ?? string.Empty,
                    s.IsDistractor));
            }
            return PayloadCodec.Serialize(new MechanismPayload(
                string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
                normalizedSteps,
                string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
                storedImg,
                parsed.ShowTargetCount,
                parsed.ShuffleBank));
        }

        if (qType == QuestionType.RelabelImage)
        {
            if (!PayloadCodec.TryDeserialize<RelabelImagePayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Relabel question requires 'imagePath' and either 'masksPath' or 'boxes'.", ErrorType.Validation);

            var rawImagePath = parsed.ImagePath ?? string.Empty;
            var rawBoxes = parsed.Boxes ?? [];

            if (!string.IsNullOrWhiteSpace(parsed.MasksPath) && rawBoxes.Count > 0)
                return new Error("Json.InvalidQuestion", "Specify either 'masksPath' sidecar or inline 'boxes', not both.", ErrorType.Validation);

            string storedImagePath = string.Empty;
            if (!string.IsNullOrWhiteSpace(rawImagePath))
            {
                var imgCopy = await resolveImageAsync(rawImagePath, cancellationToken);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImagePath = imgCopy.Value ?? string.Empty;
            }

            IReadOnlyList<RelabelBox> resolvedBoxes;
            IReadOnlyList<IReadOnlyList<double>>? avoidRects = parsed.AvoidRects;
            if (!string.IsNullOrWhiteSpace(parsed.MasksPath))
            {
                var sidecarRes = ResolveConfinedSidecarFile(
                    parsed.MasksPath,
                    componentAssetDirectory,
                    sidecarFileReader,
                    specRootDirectory,
                    specLabel: "Relabel",
                    errorPrefix: "Relabel");
                if (!sidecarRes.IsSuccess) return sidecarRes.Error!;
                var boxesRes = await LoadRelabelSidecarWithAvoidAsync(
                    sidecarRes.Value,
                    parsed.MasksPath,
                    parsed.Include,
                    sidecarFileReader,
                    cancellationToken);
                if (!boxesRes.IsSuccess) return boxesRes.Error!;
                resolvedBoxes = boxesRes.Value.Boxes;
                avoidRects = boxesRes.Value.AvoidRects;
            }
            else
            {
                var normalizedBoxes = new List<RelabelBox>(rawBoxes.Count);
                for (int idx = 0; idx < rawBoxes.Count; idx++)
                {
                    var b = rawBoxes[idx];
                    if (b is null)
                        return new Error("Json.InvalidQuestion", $"Relabel box at index {idx} cannot be null.", ErrorType.Validation);
                    var aliases = (b.Aliases ?? [])
                        .Where(a => !string.IsNullOrWhiteSpace(a))
                        .Select(a => a.Trim())
                        .ToList();
                    var normRects = NormalizeMultiRects(b.Rect, b.Rects, out var primaryRect);
                    normalizedBoxes.Add(new RelabelBox(idx + 1, b.Label?.Trim() ?? string.Empty, aliases, primaryRect, normRects));
                }
                resolvedBoxes = normalizedBoxes;
            }

            var mode = string.IsNullOrWhiteSpace(parsed.Mode) ? "bank" : PayloadRules.NormalizeRelabelMode(parsed.Mode);
            var style = string.IsNullOrWhiteSpace(parsed.Style) ? "solid" : PayloadRules.NormalizeRelabelStyle(parsed.Style);
            var distractors = (parsed.Distractors ?? [])
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(d => d.Trim())
                .ToList();

            return PayloadCodec.Serialize(new RelabelImagePayload(
                storedImagePath,
                string.IsNullOrWhiteSpace(parsed.Prompt) ? null : parsed.Prompt.Trim(),
                mode,
                style,
                resolvedBoxes,
                distractors,
                parsed.Fuzzy,
                parsed.CaseSensitive,
                string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
                MasksPath: null,
                Include: null,
                AvoidRects: avoidRects,
                UniformMaskWidth: parsed.UniformMaskWidth,
                ShuffleBank: parsed.ShuffleBank));
        }

        if (qType == QuestionType.Classify)
        {
            if (!PayloadCodec.TryDeserialize<ClassifyPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Classify question requires valid 'buckets' and 'items' payload data.", ErrorType.Validation);

            var buckets = (parsed.Buckets ?? [])
                .Where(b => b is not null)
                .Select((b, idx) => new ClassifyBucket(b.BucketId >= 0 ? b.BucketId : idx, b.Name?.Trim() ?? string.Empty))
                .ToList();
            var items = new List<ClassifyItem>();
            int itIdx = 0;
            foreach (var it in (parsed.Items ?? []).Where(x => x is not null))
            {
                string? storedImg = null;
                if (!string.IsNullOrWhiteSpace(it.ImagePath))
                {
                    var imgCopy = await resolveImageAsync(it.ImagePath, cancellationToken);
                    if (!imgCopy.IsSuccess) return imgCopy.Error!;
                    storedImg = imgCopy.Value;
                }
                items.Add(new ClassifyItem(
                    itIdx++,
                    it.IsDistractor ? null : it.BucketId,
                    string.IsNullOrWhiteSpace(it.Text) ? null : it.Text.Trim(),
                    storedImg,
                    it.IsDistractor));
            }
            return PayloadCodec.Serialize(new ClassifyPayload(
                string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
                buckets,
                items,
                string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
                parsed.ShuffleBank));
        }

        if (qType == QuestionType.Match)
        {
            if (!PayloadCodec.TryDeserialize<MatchPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Match question requires valid 'pairs' payload data.", ErrorType.Validation);

            var pairs = new List<MatchPair>();
            int pIdx = 0;
            foreach (var p in (parsed.Pairs ?? []).Where(x => x is not null))
            {
                string? leftImg = null, rightImg = null;
                if (!string.IsNullOrWhiteSpace(p.LeftImagePath))
                {
                    var imgCopy = await resolveImageAsync(p.LeftImagePath, cancellationToken);
                    if (!imgCopy.IsSuccess) return imgCopy.Error!;
                    leftImg = imgCopy.Value;
                }
                if (!string.IsNullOrWhiteSpace(p.RightImagePath))
                {
                    var imgCopy = await resolveImageAsync(p.RightImagePath, cancellationToken);
                    if (!imgCopy.IsSuccess) return imgCopy.Error!;
                    rightImg = imgCopy.Value;
                }
                pairs.Add(new MatchPair(
                    pIdx++,
                    string.IsNullOrWhiteSpace(p.Left) ? null : p.Left.Trim(),
                    string.IsNullOrWhiteSpace(p.Right) ? null : p.Right.Trim(),
                    leftImg,
                    rightImg));
            }
            var distractors = new List<MatchDistractor>();
            foreach (var d in (parsed.Distractors ?? []).Where(x => x is not null))
            {
                string? dImg = null;
                if (!string.IsNullOrWhiteSpace(d.ImagePath))
                {
                    var imgCopy = await resolveImageAsync(d.ImagePath, cancellationToken);
                    if (!imgCopy.IsSuccess) return imgCopy.Error!;
                    dImg = imgCopy.Value;
                }
                var dText = string.IsNullOrWhiteSpace(d.Text) ? null : d.Text.Trim();
                if (dText is not null || dImg is not null)
                    distractors.Add(new MatchDistractor(dText, dImg));
            }
            return PayloadCodec.Serialize(new MatchPayload(
                string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed.Title.Trim(),
                pairs,
                distractors,
                string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
                string.IsNullOrWhiteSpace(parsed.LeftHeader) ? null : parsed.LeftHeader.Trim(),
                string.IsNullOrWhiteSpace(parsed.RightHeader) ? null : parsed.RightHeader.Trim(),
                parsed.ShuffleBank));
        }

        if (qType == QuestionType.Numeric)
        {
            if (!PayloadCodec.TryDeserialize<NumericPayload>(spec.PayloadJson, out var parsed) || parsed is null)
                return new Error("Json.InvalidQuestion", "Numeric question requires valid 'answer' and prompt payload data.", ErrorType.Validation);

            if (!PayloadRules.IsValidToleranceMode(parsed.ToleranceMode))
                return new Error("Json.InvalidQuestion", $"Invalid numeric toleranceMode '{parsed.ToleranceMode}'. Use 'absolute' or 'percent'.", ErrorType.Validation);

            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(parsed.ImagePath))
            {
                var imgCopy = await resolveImageAsync(parsed.ImagePath, cancellationToken);
                if (!imgCopy.IsSuccess) return imgCopy.Error!;
                storedImg = imgCopy.Value;
            }

            var unitAliases = (parsed.UnitAliases ?? [])
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return PayloadCodec.Serialize(new NumericPayload(
                (parsed.Prompt ?? string.Empty).Trim(),
                parsed.Answer,
                parsed.Tolerance,
                PayloadRules.NormalizeToleranceMode(parsed.ToleranceMode),
                string.IsNullOrWhiteSpace(parsed.Unit) ? null : parsed.Unit.Trim(),
                string.IsNullOrWhiteSpace(parsed.Placeholder) ? null : parsed.Placeholder.Trim(),
                string.IsNullOrWhiteSpace(parsed.Explanation) ? null : parsed.Explanation.Trim(),
                storedImg,
                unitAliases.Count > 0 ? unitAliases : null,
                PayloadRules.NormalizeNumericImagePosition(parsed.ImagePosition)));
        }

        return spec.PayloadJson ?? "{}";
    }

    private static Result ApplyQuestionLayoutOverrides(Question question, Dictionary<string, string>? overrides)
    {
        if (overrides is null) return Result.Success();
        foreach (var (prop, val) in overrides)
        {
            var res = question.SetLayoutOverride(prop, val);
            if (!res.IsSuccess) return res.Error!;
        }
        return Result.Success();
    }

    private static async Task<Result> ApplyFlashcardSideAsync(
        FlashcardQuestion card,
        FlashcardFace face,
        JsonFlashcardSideSpec sideSpec,
        Func<string?, CancellationToken, Task<Result<string?>>> resolveImageAsync,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(sideSpec.Text))
        {
            var textRes = card.SetSideText(face, sideSpec.Text);
            if (!textRes.IsSuccess) return textRes.Error!;
        }

        var imgCopy = await resolveImageAsync(sideSpec.ImagePath, cancellationToken);
        if (!imgCopy.IsSuccess) return imgCopy.Error!;
        if (imgCopy.Value is not null)
        {
            var imgRes = card.SetSideImage(face, imgCopy.Value);
            if (!imgRes.IsSuccess) return imgRes.Error!;
        }

        if (!string.IsNullOrWhiteSpace(sideSpec.TextPosition))
        {
            if (!FlashcardSide.TryParsePosition(sideSpec.TextPosition, out var parsedPos))
                return new Error("Json.InvalidPosition", $"Invalid flashcard position '{sideSpec.TextPosition}'. Use 'belowImage' or 'aboveImage'.", ErrorType.Validation);

            card.SetSidePosition(face, parsedPos);
        }

        return Result.Success();
    }

    private static IReadOnlyList<IReadOnlyList<double>>? NormalizeMultiRects(
        IReadOnlyList<double>? rawRect,
        IReadOnlyList<IReadOnlyList<double>>? rawRects,
        out IReadOnlyList<double> primaryRect)
    {
        if (rawRects is { Count: > 0 })
        {
            var normalized = rawRects
                .Select(r => (IReadOnlyList<double>)(r is { Count: 4 } ? r.ToArray() : []))
                .ToList();
            primaryRect = normalized[0];
            return normalized.Count > 1 ? normalized : null;
        }

        primaryRect = rawRect is { Count: 4 } ? rawRect.ToArray() : [];
        return null;
    }
}
