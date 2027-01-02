using System.Globalization;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record BuildReviewDeckCommand(
    int Limit = 30,
    string? WorkspaceId = null,
    string? QuestionKind = null,
    string? OutputDirectory = null,
    bool IncludeAllThemes = false,
    string? ThemeOverride = null,
    bool PruneOrphans = false,
    DateTimeOffset? AsOfUtc = null,
    IReadOnlyList<string>? WorkspaceIdsFilter = null);

public sealed record BuildReviewDeckResponse(
    string ReviewSessionId,
    string Title,
    string OutputDirectory,
    string IndexHtmlPath,
    int IncludedCount,
    int SourceWorkspaceCount,
    int OrphanedCount,
    int PrunedOrphanCount);

public sealed record ExportReviewDeckCommand(
    string TargetPlatform = "desktop",
    string? OutputPath = null,
    int Limit = 30,
    string? WorkspaceId = null,
    string? QuestionKind = null,
    bool IncludeLayout = false,
    bool PruneOrphans = false,
    DateTimeOffset? AsOfUtc = null,
    IReadOnlyList<string>? WorkspaceIdsFilter = null);

public sealed record ExportReviewDeckResponse(
    string ReviewSessionId,
    string Title,
    string PackagePath,
    string TargetPlatform,
    bool IncludedLayout,
    int IncludedCount,
    int SourceWorkspaceCount,
    int OrphanedCount,
    int PrunedOrphanCount,
    IReadOnlyList<string>? Warnings = null);

public sealed class BuildReviewDeckWorkflow(
    GetDueReviewQueueHandler dueQueueHandler,
    IReviewScheduleStore reviewScheduleStore,
    IWorkspaceRepository workspaceRepository,
    IContentInspector contentInspector,
    CompileWebAppHandler compileWebAppHandler,
    ExportPackageHandler exportPackageHandler,
    IIdGenerator idGenerator,
    IWorkingDirectoryProvider workingDirectoryProvider)
{
    private sealed record ResolvedReviewQuestion(
        string SourceWorkspaceId,
        string SourceQuestionId,
        string SourceStorageDirectory,
        Question Question,
        SessionComponent? ParentCaseStudy = null);

    private sealed record SynthesizedReviewDeck(
        StudySession Session,
        string StagingDirectory,
        Dictionary<string, SlideOriginMetadata> SlideOrigins,
        int IncludedCount,
        int SourceWorkspaceCount,
        int OrphanedCount,
        int PrunedOrphanCount);

    public async Task<Result<BuildReviewDeckResponse>> BuildWebAppAsync(
        BuildReviewDeckCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var asOf = (command.AsOfUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var synthesizedRes = await SynthesizeDeckAsync(
            command.Limit,
            command.WorkspaceId,
            command.QuestionKind,
            command.PruneOrphans,
            asOf,
            command.WorkspaceIdsFilter,
            cancellationToken);
        if (!synthesizedRes.IsSuccess) return synthesizedRes.Error!;

        var deck = synthesizedRes.Value;
        try
        {
            var resolvedOutDir = string.IsNullOrWhiteSpace(command.OutputDirectory)
                ? Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), "mby_review_web")
                : workingDirectoryProvider.NormalizeDirectoryPath(command.OutputDirectory);

            var compileRes = await compileWebAppHandler.CompileResolvedWorkspaceAsync(
                deck.Session,
                storageDirectory: deck.StagingDirectory,
                command: new CompileWebAppCommand(
                    Address: deck.Session.Id,
                    OutputDirectory: resolvedOutDir,
                    IncludeAllThemes: command.IncludeAllThemes,
                    ThemeOverride: command.ThemeOverride,
                    SlideOrigins: deck.SlideOrigins,
                    SessionMode: "review"),
                includeLintReport: false,
                cancellationToken: cancellationToken);

            if (!compileRes.IsSuccess) return compileRes.Error!;

            return new BuildReviewDeckResponse(
                deck.Session.Id,
                deck.Session.Name,
                compileRes.Value.OutputDirectory,
                compileRes.Value.IndexHtmlPath,
                deck.IncludedCount,
                deck.SourceWorkspaceCount,
                deck.OrphanedCount,
                deck.PrunedOrphanCount);
        }
        finally
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(deck.StagingDirectory);
        }
    }

    public async Task<Result<ExportReviewDeckResponse>> ExportPackageAsync(
        ExportReviewDeckCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var platform = (command.TargetPlatform ?? string.Empty).Trim().ToLowerInvariant();
        if (platform is not ("desktop" or "android"))
            return new Error("Export.InvalidPlatform", $"Invalid export target platform '{command.TargetPlatform}'. Use 'desktop' or 'android'.", ErrorType.Validation);

        var asOf = (command.AsOfUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var synthesizedRes = await SynthesizeDeckAsync(
            command.Limit,
            command.WorkspaceId,
            command.QuestionKind,
            command.PruneOrphans,
            asOf,
            command.WorkspaceIdsFilter,
            cancellationToken);
        if (!synthesizedRes.IsSuccess) return synthesizedRes.Error!;

        var deck = synthesizedRes.Value;
        return await ExportCustomDeckPackageAsync(
            deck,
            platform,
            command.OutputPath,
            command.IncludeLayout,
            defaultFileNamePrefix: "review",
            asOf,
            cancellationToken);
    }

    internal async Task<Result<ExportReviewDeckResponse>> ExportCustomDeckPackageAsync(
        IReadOnlyList<(string WorkspaceId, string QuestionId)> candidatePairs,
        int limit,
        string title,
        string componentTitle,
        string descriptionPrefix,
        string targetPlatform,
        string? outputPath,
        string defaultFileNamePrefix,
        bool includeLayout,
        bool pruneOrphans,
        string emptyErrorCode,
        string emptyErrorMessage,
        CancellationToken cancellationToken)
    {
        var platform = (targetPlatform ?? string.Empty).Trim().ToLowerInvariant();
        if (platform is not ("desktop" or "android"))
            return new Error("Export.InvalidPlatform", $"Invalid export target platform '{targetPlatform}'. Use 'desktop' or 'android'.", ErrorType.Validation);

        var asOf = DateTimeOffset.UtcNow;
        var synthesizedRes = await SynthesizeDeckFromCandidatesAsync(
            candidatePairs,
            limit,
            pruneOrphans,
            title,
            componentTitle,
            descriptionPrefix,
            emptyErrorCode,
            emptyErrorMessage,
            cancellationToken);
        if (!synthesizedRes.IsSuccess) return synthesizedRes.Error!;

        return await ExportCustomDeckPackageAsync(
            synthesizedRes.Value,
            platform,
            outputPath,
            includeLayout,
            defaultFileNamePrefix,
            asOf,
            cancellationToken);
    }

    private async Task<Result<ExportReviewDeckResponse>> ExportCustomDeckPackageAsync(
        SynthesizedReviewDeck deck,
        string platform,
        string? outputPath,
        bool includeLayout,
        string defaultFileNamePrefix,
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        try
        {
            var resolvedOutPath = ResolveExportOutputPath(outputPath, asOf, defaultFileNamePrefix);
            var questionOrigins = deck.SlideOrigins.ToDictionary(
                kv => kv.Key,
                kv => new QuestionOriginMetadata(kv.Value.SourceWorkspaceId, kv.Value.SourceQuestionId, kv.Value.SourceRefKey),
                StringComparer.Ordinal);
            var exportRes = await exportPackageHandler.ExportResolvedWorkspaceAsync(
                deck.Session,
                storageDirectory: deck.StagingDirectory,
                command: new ExportPackageCommand(
                    Address: deck.Session.Id,
                    OutputPath: resolvedOutPath,
                    TargetPlatform: platform,
                    IncludeLayout: includeLayout,
                    QuestionOrigins: questionOrigins),
                precomputedLintReport: null,
                cancellationToken: cancellationToken);

            if (!exportRes.IsSuccess) return exportRes.Error!;

            return new ExportReviewDeckResponse(
                deck.Session.Id,
                deck.Session.Name,
                exportRes.Value.PackagePath,
                exportRes.Value.TargetPlatform,
                exportRes.Value.IncludedLayout,
                deck.IncludedCount,
                deck.SourceWorkspaceCount,
                deck.OrphanedCount,
                deck.PrunedOrphanCount,
                exportRes.Value.Warnings);
        }
        finally
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(deck.StagingDirectory);
        }
    }

    private string ResolveExportOutputPath(string? outputPath, DateTimeOffset asOfUtc, string defaultFileNamePrefix = "review")
    {
        var defaultFileName = $"{defaultFileNamePrefix}_{asOfUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.mbypkg";
        if (string.IsNullOrWhiteSpace(outputPath))
            return Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), defaultFileName);

        var trimmed = outputPath.Trim();
        bool endsWithDirSep = trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar);
        var full = workingDirectoryProvider.NormalizeDirectoryPath(trimmed);
        if (endsWithDirSep || workingDirectoryProvider.DirectoryExists(full))
            return Path.Combine(full, defaultFileName);

        return full.EndsWith(".mbypkg", StringComparison.OrdinalIgnoreCase) ? full : $"{full}.mbypkg";
    }

    private async Task<Result<SynthesizedReviewDeck>> SynthesizeDeckAsync(
        int limit,
        string? workspaceFilter,
        string? kindFilter,
        bool pruneOrphans,
        DateTimeOffset asOfUtc,
        IReadOnlyList<string>? workspaceIdsFilter,
        CancellationToken cancellationToken)
    {
        if (limit < 1 || limit > 500)
            return new Error("Review.InvalidLimit", $"Review limit must be between 1 and 500 (received {limit}).", ErrorType.Validation);

        // Query a wider pool internally so orphaned cards don't starve the requested limit.
        var queueQuery = new GetDueReviewQueueQuery(
            Limit: 500,
            WorkspaceId: workspaceFilter,
            QuestionKind: kindFilter,
            AsOfUtc: asOfUtc,
            WorkspaceIdsFilter: workspaceIdsFilter);
        var queueRes = await dueQueueHandler.HandleAsync(queueQuery, cancellationToken);
        if (!queueRes.IsSuccess) return queueRes.Error!;

        if (queueRes.Value.DueCards.Count == 0)
            return new Error("Review.NoDueCards", "No spaced-repetition cards are currently due for review.", ErrorType.NotFound);

        var candidatePairs = queueRes.Value.DueCards.Select(c => (c.WorkspaceId, c.QuestionId)).ToList();

        return await SynthesizeDeckFromCandidatesAsync(
            candidatePairs,
            limit,
            pruneOrphans,
            title: $"Daily Review — {asOfUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
            componentTitle: "Due Review Queue",
            descriptionPrefix: "Spaced-repetition review deck",
            emptyErrorCode: "Review.NoDueCards",
            emptyErrorMessage: "No spaced-repetition cards are currently due for review.",
            cancellationToken);
    }

    internal async Task<Result<BuildReviewDeckResponse>> BuildCustomDeckWebAppAsync(
        IReadOnlyList<(string WorkspaceId, string QuestionId)> candidatePairs,
        int limit,
        string title,
        string componentTitle,
        string descriptionPrefix,
        string sessionMode,
        string? outputDirectory,
        string defaultFolderName,
        bool includeAllThemes,
        string? themeOverride,
        bool pruneOrphans,
        string emptyErrorCode,
        string emptyErrorMessage,
        CancellationToken cancellationToken)
    {
        var synthesizedRes = await SynthesizeDeckFromCandidatesAsync(
            candidatePairs,
            limit,
            pruneOrphans,
            title,
            componentTitle,
            descriptionPrefix,
            emptyErrorCode,
            emptyErrorMessage,
            cancellationToken);
        if (!synthesizedRes.IsSuccess) return synthesizedRes.Error!;

        var deck = synthesizedRes.Value;
        try
        {
            var resolvedOutDir = string.IsNullOrWhiteSpace(outputDirectory)
                ? Path.Combine(workingDirectoryProvider.GetCurrentDirectory(), defaultFolderName)
                : workingDirectoryProvider.NormalizeDirectoryPath(outputDirectory);

            var compileRes = await compileWebAppHandler.CompileResolvedWorkspaceAsync(
                deck.Session,
                storageDirectory: deck.StagingDirectory,
                command: new CompileWebAppCommand(
                    Address: deck.Session.Id,
                    OutputDirectory: resolvedOutDir,
                    IncludeAllThemes: includeAllThemes,
                    ThemeOverride: themeOverride,
                    SlideOrigins: deck.SlideOrigins,
                    SessionMode: sessionMode),
                includeLintReport: false,
                cancellationToken: cancellationToken);

            if (!compileRes.IsSuccess) return compileRes.Error!;

            return new BuildReviewDeckResponse(
                deck.Session.Id,
                deck.Session.Name,
                compileRes.Value.OutputDirectory,
                compileRes.Value.IndexHtmlPath,
                deck.IncludedCount,
                deck.SourceWorkspaceCount,
                deck.OrphanedCount,
                deck.PrunedOrphanCount);
        }
        finally
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(deck.StagingDirectory);
        }
    }

    private async Task<Result<SynthesizedReviewDeck>> SynthesizeDeckFromCandidatesAsync(
        IReadOnlyList<(string WorkspaceId, string QuestionId)> candidatePairs,
        int limit,
        bool pruneOrphans,
        string title,
        string componentTitle,
        string descriptionPrefix,
        string emptyErrorCode,
        string emptyErrorMessage,
        CancellationToken cancellationToken)
    {
        if (limit < 1 || limit > 500)
            return new Error("Review.InvalidLimit", $"Deck limit must be between 1 and 500 (received {limit}).", ErrorType.Validation);

        if (candidatePairs.Count == 0)
            return new Error(emptyErrorCode, emptyErrorMessage, ErrorType.NotFound);

        var sessionCache = new Dictionary<string, SessionLookupContext?>(StringComparer.Ordinal);
        var resolvedItems = new List<ResolvedReviewQuestion>(Math.Min(limit, candidatePairs.Count));
        var orphans = new List<(string WorkspaceId, string QuestionId)>();

        foreach (var (wsId, qId) in candidatePairs)
        {
            if (resolvedItems.Count >= limit)
                break;

            var lookup = await ResolveSourceQuestionAsync(wsId, qId, sessionCache, cancellationToken);
            if (lookup is null)
            {
                orphans.Add((wsId, qId));
                continue;
            }

            resolvedItems.Add(lookup);
        }

        int prunedCount = 0;
        if (pruneOrphans && orphans.Count > 0)
        {
            prunedCount = await reviewScheduleStore.PruneCardsAsync(orphans, cancellationToken);
        }

        if (resolvedItems.Count == 0)
        {
            return new Error(
                emptyErrorCode,
                orphans.Count > 0
                    ? $"All {orphans.Count} candidate card(s) referenced deleted workspaces or questions."
                    : emptyErrorMessage,
                ErrorType.NotFound);
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"mby_review_stage_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(stagingDir, "assets"));

        try
        {
            var sessionId = idGenerator.NewSessionId();
            var sessionRes = StudySession.Create(sessionId, stagingDir);
            if (!sessionRes.IsSuccess)
            {
                TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                return sessionRes.Error!;
            }

            var session = sessionRes.Value;
            session.SetName(title);

            var distinctWorkspaces = resolvedItems
                .Select(i => i.SourceWorkspaceId)
                .Distinct(StringComparer.Ordinal)
                .Count();
            session.SetDescription($"{descriptionPrefix} ({resolvedItems.Count} item(s) across {distinctWorkspaces} workspace(s)).");

            var slideOrigins = new Dictionary<string, SlideOriginMetadata>(StringComparer.Ordinal);
            var stagedAssetCache = new Dictionary<(string SourceStorageDir, string NormalizedRelPath), string>();

            async Task<Result<Dictionary<string, string>>> StageAssetsForSourceAsync(string sourceStorageDir, string sourceWsId, IEnumerable<string> rawAssets)
            {
                var pathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rawAsset in rawAssets)
                {
                    if (string.IsNullOrWhiteSpace(rawAsset)) continue;
                    var normalizedRel = NormalizeRelativePath(rawAsset);
                    if (pathMap.ContainsKey(normalizedRel)) continue;

                    var normalizedSourceDir = Path.GetFullPath(sourceStorageDir);
                    var cacheKey = (OperatingSystem.IsWindows() ? normalizedSourceDir.ToLowerInvariant() : normalizedSourceDir, normalizedRel.ToLowerInvariant());
                    if (!stagedAssetCache.TryGetValue(cacheKey, out var stagedRel))
                    {
                        if (!PathConfinement.TryResolveInside(sourceStorageDir, normalizedRel, out var srcFullPath))
                        {
                            return new Error("Asset.InvalidPath", $"Referenced asset path '{rawAsset}' escapes workspace '{sourceWsId}'.", ErrorType.Validation);
                        }

                        var copyRes = await contentInspector.CopyAndVerifyImageAsync(srcFullPath, stagingDir, cancellationToken);
                        if (!copyRes.IsSuccess)
                            return copyRes.Error!;

                        stagedRel = NormalizeRelativePath(copyRes.Value);
                        stagedAssetCache[cacheKey] = stagedRel;
                    }

                    pathMap[normalizedRel] = stagedRel;
                }

                return pathMap;
            }

            SessionComponent? sharedQuizComponent = null;
            var synthesizedCaseComponents = new Dictionary<(string WorkspaceId, string CaseCompId), SessionComponent>();

            for (int i = 0; i < resolvedItems.Count; i++)
            {
                var item = resolvedItems[i];
                var referencedAssets = new List<string>();
                WorkspaceAssetCollector.CollectQuestionAssets(item.Question, referencedAssets);

                var qStageRes = await StageAssetsForSourceAsync(item.SourceStorageDirectory, item.SourceWorkspaceId, referencedAssets);
                if (!qStageRes.IsSuccess)
                {
                    TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                    return qStageRes.Error!;
                }

                Quiz targetQuiz;
                if (item.ParentCaseStudy is { Kind: ComponentKind.CaseStudy } parentCase)
                {
                    var caseKey = (item.SourceWorkspaceId, parentCase.Id);
                    if (!synthesizedCaseComponents.TryGetValue(caseKey, out var caseComp))
                    {
                        var caseCompId = idGenerator.NewComponentId();
                        var caseCompRes = session.AddComponent(caseCompId, ComponentKind.CaseStudy, QuizType.Mixed);
                        if (!caseCompRes.IsSuccess)
                        {
                            TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                            return caseCompRes.Error!;
                        }
                        caseComp = caseCompRes.Value;
                        caseComp.SetTitle(!string.IsNullOrWhiteSpace(parentCase.Title) ? parentCase.Title! : componentTitle);

                        // Stage & clone parent vignette blocks and link cards for SRS review context
                        var vignetteAssets = new List<string>();
                        foreach (var b in parentCase.ArticleBlocks)
                        {
                            if (DomainContentSpecRegistry.TryGetByBlockKind(b.Kind, out var bDesc))
                                bDesc.CollectBlockAssets(b, vignetteAssets);
                            WorkspaceAssetCollector.CollectMarkdownBlockAssets(b, vignetteAssets);
                        }
                        foreach (var lc in parentCase.LinkCards)
                        {
                            if (!string.IsNullOrWhiteSpace(lc.ImagePath))
                                vignetteAssets.Add(lc.ImagePath);
                        }

                        var vigStageRes = await StageAssetsForSourceAsync(item.SourceStorageDirectory, item.SourceWorkspaceId, vignetteAssets);
                        if (!vigStageRes.IsSuccess)
                        {
                            TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                            return vigStageRes.Error!;
                        }

                        var vigPathMap = vigStageRes.Value;
                        foreach (var block in parentCase.ArticleBlocks.OrderBy(b => b.Index))
                        {
                            var clonedBlock = CloneAndRewriteArticleBlock(block, idGenerator.NewArticleBlockId(), caseComp.Id, caseComp.ArticleBlocks.Count + 1, vigPathMap);
                            var insBlockRes = caseComp.InsertBlockAt(clonedBlock);
                            if (!insBlockRes.IsSuccess)
                            {
                                TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                                return insBlockRes.Error!;
                            }
                        }

                        foreach (var lc in parentCase.LinkCards)
                        {
                            caseComp.AddOrReplaceLinkCard(new ArticleLinkCard(lc.Id, lc.Title, lc.Text, RewritePath(lc.ImagePath, vigPathMap)));
                        }

                        synthesizedCaseComponents[caseKey] = caseComp;
                    }

                    targetQuiz = caseComp.Quiz!;
                }
                else
                {
                    if (sharedQuizComponent is null)
                    {
                        var compId = idGenerator.NewComponentId();
                        var compRes = session.AddComponent(compId, ComponentKind.Quiz, QuizType.Mixed);
                        if (!compRes.IsSuccess)
                        {
                            TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                            return compRes.Error!;
                        }
                        sharedQuizComponent = compRes.Value;
                        sharedQuizComponent.SetTitle(componentTitle);
                    }
                    targetQuiz = sharedQuizComponent.Quiz!;
                }

                var newQuestionId = idGenerator.NewQuestionId();
                var cloned = CloneAndRewriteQuestion(item.Question, newQuestionId, targetQuiz.Id, targetQuiz.Questions.Count + 1, qStageRes.Value);
                var insRes = targetQuiz.InsertQuestion(cloned);
                if (!insRes.IsSuccess)
                {
                    TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
                    return insRes.Error!;
                }

                slideOrigins[newQuestionId] = new SlideOriginMetadata(item.SourceWorkspaceId, item.SourceQuestionId, item.Question.RefKey);
            }

            return new SynthesizedReviewDeck(
                session,
                stagingDir,
                slideOrigins,
                resolvedItems.Count,
                distinctWorkspaces,
                orphans.Count,
                prunedCount);
        }
        catch
        {
            TemporaryWorkspaceCleanup.TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    private async Task<ResolvedReviewQuestion?> ResolveSourceQuestionAsync(
        string workspaceId,
        string questionId,
        Dictionary<string, SessionLookupContext?> sessionCache,
        CancellationToken cancellationToken)
    {
        if (!sessionCache.TryGetValue(workspaceId, out var sessionCtx))
        {
            sessionCtx = await workspaceRepository.FindSessionAsync(workspaceId, cancellationToken);
            sessionCache[workspaceId] = sessionCtx;
        }

        if (sessionCtx is not null)
        {
            foreach (var comp in sessionCtx.Session.Components)
            {
                if (comp.SupportsQuestions && comp.Quiz is not null)
                {
                    var match = comp.Quiz.FindQuestion(questionId);
                    if (match is not null)
                    {
                        var parentCase = comp.Kind == ComponentKind.CaseStudy ? comp : null;
                        return new ResolvedReviewQuestion(workspaceId, questionId, sessionCtx.StorageDirectory, match, parentCase);
                    }
                }
            }
        }

        return null;
    }

    private static Question CloneAndRewriteQuestion(
        Question source,
        string newQuestionId,
        string targetContainerId,
        int index,
        IReadOnlyDictionary<string, string> pathMap)
    {
        var layoutOverrides = source.LayoutOverrides.Count > 0
            ? new Dictionary<string, string>(source.LayoutOverrides, StringComparer.OrdinalIgnoreCase)
            : null;

        switch (source)
        {
            case McqQuestion mcq:
                var rewrittenOptions = mcq.Options
                    .Select(o => McqOption.Create(o.Index, o.Text, RewritePath(o.ImagePath, pathMap), o.IsCorrect))
                    .ToList();
                return McqQuestion.Rehydrate(
                    newQuestionId,
                    targetContainerId,
                    index,
                    mcq.Text,
                    mcq.MaxOptions,
                    mcq.IsMultiCorrect,
                    rewrittenOptions,
                    layoutOverrides,
                    RewritePath(mcq.ImagePath, pathMap),
                    mcq.Explanation,
                    refKey: null);

            case FlashcardQuestion fc:
                var front = FlashcardSide.Rehydrate(
                    fc.Front.Text,
                    RewritePath(fc.Front.ImagePath, pathMap),
                    fc.Front.Position,
                    fc.Front.IsPositionExplicit);
                var back = FlashcardSide.Rehydrate(
                    fc.Back.Text,
                    RewritePath(fc.Back.ImagePath, pathMap),
                    fc.Back.Position,
                    fc.Back.IsPositionExplicit);
                return FlashcardQuestion.Rehydrate(
                    newQuestionId,
                    targetContainerId,
                    index,
                    front,
                    back,
                    layoutOverrides,
                    refKey: null);

            case PayloadQuestion pq:
                var rewrittenJson = pathMap.Count > 0
                    ? RewritePayloadJson(pq.Type, pq.PayloadJson, pathMap)
                    : pq.PayloadJson;
                return PayloadQuestion.Rehydrate(
                    newQuestionId,
                    targetContainerId,
                    index,
                    pq.Type,
                    rewrittenJson ?? "{}",
                    layoutOverrides,
                    refKey: null);

            default:
                return source.CloneWithNewId(newQuestionId, targetContainerId, newRefKey: null);
        }
    }

    private static string? RewritePayloadJson(
        QuestionType type,
        string? payloadJson,
        IReadOnlyDictionary<string, string> pathMap)
    {
        if (string.IsNullOrWhiteSpace(payloadJson) || pathMap.Count == 0)
            return payloadJson;

        switch (type)
        {
            case QuestionType.Numeric:
                if (PayloadCodec.TryDeserialize<NumericPayload>(payloadJson, out var numP) && numP is not null)
                    return PayloadCodec.Serialize(numP with { ImagePath = RewritePath(numP.ImagePath, pathMap) });
                return payloadJson;

            case QuestionType.FreeRecall:
                if (PayloadCodec.TryDeserialize<FreeRecallPayload>(payloadJson, out var frP) && frP is not null)
                    return PayloadCodec.Serialize(frP with { ImagePath = RewritePath(frP.ImagePath, pathMap) });
                return payloadJson;

            case QuestionType.RelabelImage:
                if (PayloadCodec.TryDeserialize<RelabelImagePayload>(payloadJson, out var relP) && relP is not null)
                    return PayloadCodec.Serialize(relP with { ImagePath = RewritePath(relP.ImagePath, pathMap) ?? relP.ImagePath });
                return payloadJson;

            case QuestionType.SpotError:
                if (PayloadCodec.TryDeserialize<SpotErrorPayload>(payloadJson, out var spotP) && spotP is not null)
                    return PayloadCodec.Serialize(spotP with { ImagePath = RewritePath(spotP.ImagePath, pathMap) });
                return payloadJson;

            default:
                return payloadJson;
        }
    }

    private static ArticleBlock CloneAndRewriteArticleBlock(
        ArticleBlock source,
        string newBlockId,
        string targetComponentId,
        int index,
        IReadOnlyDictionary<string, string> pathMap)
    {
        var rewrittenImg = RewritePath(source.ImagePath, pathMap);
        var rewrittenPayload = source.PayloadJson;
        if (source.Kind == ArticleBlockKind.DiagramExplore &&
            !string.IsNullOrWhiteSpace(rewrittenPayload) &&
            pathMap.Count > 0 &&
            PayloadCodec.TryDeserialize<DiagramExplorePayload>(rewrittenPayload, out var diag) &&
            diag is not null)
        {
            rewrittenPayload = PayloadCodec.Serialize(diag with { ImagePath = RewritePath(diag.ImagePath, pathMap) ?? diag.ImagePath });
        }

        return ArticleBlock.Rehydrate(
            newBlockId,
            targetComponentId,
            index,
            source.Kind,
            source.TextContent,
            rewrittenImg,
            refKey: null,
            caption: source.Caption,
            alt: source.Alt,
            calloutTone: source.CalloutTone,
            title: source.Title,
            payloadJson: rewrittenPayload,
            sourceCitation: source.SourceCitation,
            stageIndex: source.StageIndex);
    }

    private static string? RewritePath(string? originalPath, IReadOnlyDictionary<string, string> pathMap)
    {
        if (string.IsNullOrWhiteSpace(originalPath) || pathMap.Count == 0)
            return originalPath;

        var normalized = NormalizeRelativePath(originalPath);
        return pathMap.TryGetValue(normalized, out var mapped) ? mapped : originalPath;
    }

    private static string NormalizeRelativePath(string path) =>
        path.Trim().Replace('\\', '/');
}
