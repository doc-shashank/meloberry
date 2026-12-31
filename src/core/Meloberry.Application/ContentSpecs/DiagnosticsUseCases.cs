using System.Text.Json.Serialization;
using Meloberry.Application.Kernel;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record LintCommand(string Address, bool Quiet = false, bool Verbose = false);
public sealed record LintIssue(string Severity, string Code, string TargetId, string Message);
public sealed record LintReportResponse(
    string TargetId,
    bool IsClean,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<LintIssue> Issues,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    StudySessionCensus? Census = null);
public sealed record ApplyLintSummary(bool IsClean, int Errors, int Warnings);

internal sealed record ResolvedWorkspaceLint(
    StudySession Session,
    string StorageDirectory,
    LintReportResponse Report,
    IReadOnlyList<SkippedSessionItem>? SkippedItems = null);

public sealed class LintHandler(
    IWorkspaceEntityLintResolver entityResolver,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoredAssetVerifier assetVerifier,
    IContentSpecRegistry specRegistry)
{
    public async Task<Result<LintReportResponse>> HandleAsync(LintCommand command, CancellationToken cancellationToken = default)
    {
        var resolved = await entityResolver.ResolveEntityAsync(command.Address, cancellationToken);
        if (!resolved.IsSuccess)
            return new Error("Lint.TargetNotFound", $"Target '{command.Address}' was not found.", ErrorType.NotFound);

        var entity = resolved.Value;
        var issues = new List<LintIssue>();
        var verifiedAssets = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);

        switch (entity.EntityKind)
        {
            case "session":
                await LintSessionAsync(entity.Session!, entity.StorageDirectory, issues, verifiedAssets, cancellationToken);
                var pendingSpecs = await entityResolver.GetPendingSpecsAsync(entity.Session!.Id, cancellationToken);
                foreach (var p in pendingSpecs)
                {
                    issues.Add(new LintIssue(
                        "Error",
                        p.ValidationErrorCode ?? "Spec.Pending",
                        p.Id,
                        p.ValidationError ?? $"Spec '{p.Id}' ({p.Topic}) in component '{p.ComponentId}' is incomplete or pending validation."));
                }
                break;
            case "component":
                CheckAssetDirectory(entity.StorageDirectory, entity.Component!.Id, issues);
                await LintComponentAsync(entity.Component!, entity.StorageDirectory, issues, verifiedAssets, cancellationToken);
                break;
            case "articleBlock":
                CheckAssetDirectory(entity.StorageDirectory, entity.ArticleBlock!.Id, issues);
                await LintArticleBlockAsync(entity.ArticleBlock!, entity.StorageDirectory, issues, verifiedAssets, cancellationToken);
                break;
            case "quiz":
                CheckAssetDirectory(entity.StorageDirectory, entity.Quiz!.Id, issues);
                await LintQuizAsync(entity.Quiz!, entity.StorageDirectory, issues, verifiedAssets, cancellationToken);
                break;
            case "question":
                CheckAssetDirectory(entity.StorageDirectory, entity.Question!.Id, issues);
                await LintQuestionAsync(entity.Question!, entity.StorageDirectory, issues, verifiedAssets, cancellationToken);
                break;
        }

        var report = BuildReport(
            entity.EntityId,
            issues,
            entity.EntityKind == "session" && entity.Session is not null
                ? StudySessionCensusCalculator.Compute(entity.Session)
                : null);
        if (command.Quiet && report.ErrorCount == 0 && !command.Verbose)
            return report with { Issues = [] };
        return report;
    }

    internal async Task<Result<ResolvedWorkspaceLint>> LintAndResolveWorkspaceAsync(
        string address,
        string notFoundCode,
        string notFoundMessage,
        CancellationToken cancellationToken,
        bool skipInvalid = false)
    {
        var resolved = await entityResolver.ResolveEntityAsync(address, cancellationToken);
        if (!resolved.IsSuccess)
            return new Error(notFoundCode, notFoundMessage, ErrorType.NotFound);

        var entity = resolved.Value;
        if (entity.EntityKind != "session" || entity.Session is null)
            return new Error(notFoundCode, notFoundMessage, ErrorType.NotFound);

        var pendingSpecs = await entityResolver.GetPendingSpecsAsync(entity.Session.Id, cancellationToken);

        if (skipInvalid)
        {
            var sanitized = await SessionRenderSanitizer.SanitizeAsync(
                entity.Session,
                pendingSpecs,
                entity.StorageDirectory,
                this,
                cancellationToken);
            if (!sanitized.IsSuccess)
                return sanitized.Error!;
            return new ResolvedWorkspaceLint(
                sanitized.Value.SanitizedSession,
                entity.StorageDirectory,
                sanitized.Value.LintReport,
                sanitized.Value.SkippedItems.Count > 0 ? sanitized.Value.SkippedItems : null);
        }

        var issues = new List<LintIssue>();
        var verifiedAssets = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);
        await LintSessionAsync(entity.Session, entity.StorageDirectory, issues, verifiedAssets, cancellationToken);
        foreach (var p in pendingSpecs)
        {
            issues.Add(new LintIssue(
                "Error",
                p.ValidationErrorCode ?? "Spec.Pending",
                p.Id,
                p.ValidationError ?? $"Spec '{p.Id}' ({p.Topic}) in component '{p.ComponentId}' is incomplete or pending validation."));
        }
        var report = BuildReport(entity.Session.Id, issues, StudySessionCensusCalculator.Compute(entity.Session));
        return report.ErrorCount > 0
            ? FailLint(entity.Session.Id, report)
            : new ResolvedWorkspaceLint(entity.Session, entity.StorageDirectory, report);
    }

    public async Task<LintReportResponse> LintSessionInMemoryAsync(
        StudySession session,
        string storageDirectory,
        CancellationToken ct = default,
        bool checkAssetDirectory = true,
        bool allowPlaceholderImages = false)
    {
        var issues = new List<LintIssue>();
        var verifiedAssets = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);
        await LintSessionAsync(session, storageDirectory, issues, verifiedAssets, ct, checkAssetDirectory, allowPlaceholderImages);
        return BuildReport(session.Id, issues, StudySessionCensusCalculator.Compute(session));
    }

    internal static Error FailLint(string targetId, LintReportResponse report)
    {
        var summary = string.Join("; ", report.Issues.Where(i => i.Severity == "Error").Select(i => $"[{i.Code}] {i.Message}"));
        return LintErrors.FailedLintCheck(targetId, report.ErrorCount, summary, report);
    }

    private static LintReportResponse BuildReport(string targetId, List<LintIssue> issues, StudySessionCensus? census = null)
    {
        int errors = issues.Count(i => i.Severity == "Error");
        return new LintReportResponse(targetId, errors == 0, errors, issues.Count - errors, issues, census);
    }

    private void CheckAssetDirectory(string storageDirectory, string targetId, List<LintIssue> issues)
    {
        var assetsDir = Path.Combine(storageDirectory, "assets");
        if (!workingDirectoryProvider.DirectoryExists(storageDirectory) || !workingDirectoryProvider.DirectoryExists(assetsDir))
            issues.Add(new LintIssue("Error", "Lint.BrokenAssetDirectory", targetId, $"Workspace or assets directory is missing: '{assetsDir}'."));
    }

    private async Task LintSessionAsync(
        StudySession session,
        string storageDirectory,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool checkAssetDirectory = true,
        bool allowPlaceholderImages = false)
    {
        if (checkAssetDirectory)
            CheckAssetDirectory(storageDirectory, session.Id, issues);
        if (session.Components.Count == 0)
        {
            issues.Add(new LintIssue("Error", "Lint.EmptySession", session.Id, "Session contains 0 components."));
            return;
        }
        foreach (var component in session.Components)
            await LintComponentAsync(component, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages);

        await LintSessionNativeLinksAsync(session, issues, ct);
    }

    private async Task LintSessionNativeLinksAsync(StudySession session, List<LintIssue> issues, CancellationToken ct)
    {
        var sessionArticles = session.Components
            .Where(c => c.SupportsArticleBlocks)
            .ToList();

        var cardOwnerById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var comp in sessionArticles)
        {
            foreach (var card in comp.LinkCards)
            {
                if (cardOwnerById.TryGetValue(card.Id, out var firstCompId))
                {
                    issues.Add(new LintIssue(
                        "Error",
                        "Lint.DuplicateLinkCardId",
                        comp.Id,
                        $"Duplicate hover link card id '{card.Id}' already defined in article '{firstCompId}'. Link card IDs must be unique across a session."));
                }
                else
                {
                    cardOwnerById[card.Id] = comp.Id;
                }
            }
        }

        var allCardIds = cardOwnerById.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var referencedCardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var externalSessionCache = new Dictionary<string, StudySession?>(StringComparer.Ordinal);

        async Task CheckLinksInMarkdownAsync(string targetId, IReadOnlySet<string>? localCardIds, string mdText)
        {
            if (string.IsNullOrWhiteSpace(mdText))
                return;

            foreach (var link in ArticleLinkRules.ExtractMbyLinksFromMarkdown(mdText))
            {
                if (link.Kind == "card")
                {
                    referencedCardIds.Add(link.TargetId);
                    bool foundCard = (localCardIds is not null && localCardIds.Contains(link.TargetId)) ||
                                     allCardIds.Contains(link.TargetId);
                    if (!foundCard)
                    {
                        issues.Add(new LintIssue(
                            "Error",
                            "Lint.MissingLinkCard",
                            targetId,
                            $"Native link 'mby://card/{link.TargetId}' in '{targetId}' references an undefined link card. Add a spec with topic 'link' and data.id '{link.TargetId}' inside an article component."));
                    }
                }
                else if (link.Kind == "article")
                {
                    if (!MatchesArticleInSession(sessionArticles, link.TargetId))
                    {
                        issues.Add(new LintIssue(
                            "Error",
                            "Lint.UnresolvedArticleLink",
                            targetId,
                            $"Native link 'mby://article/{link.TargetId}' in '{targetId}' does not match any article component in session '{session.Id}'."));
                    }
                }
                else if (link.Kind == "session")
                {
                    if (!externalSessionCache.TryGetValue(link.TargetId, out var extSession))
                    {
                        extSession = await entityResolver.FindSessionAsync(link.TargetId, ct);
                        externalSessionCache[link.TargetId] = extSession;
                    }

                    if (extSession is null)
                    {
                        issues.Add(new LintIssue(
                            "Warning",
                            "Lint.UnresolvedSessionLink",
                            targetId,
                            $"Cross-session link 'mby://session/{link.TargetId}' points to a session not yet indexed; preview will load dynamically once built."));
                    }
                    else if (!string.IsNullOrWhiteSpace(link.SubTargetId))
                    {
                        var extArticles = extSession.Components.Where(c => c.Kind == ComponentKind.Article).ToList();
                        if (!MatchesArticleInSession(extArticles, link.SubTargetId))
                        {
                            issues.Add(new LintIssue(
                                "Warning",
                                "Lint.UnresolvedSessionLink",
                                targetId,
                                $"Cross-session link 'mby://session/{link.TargetId}/{link.SubTargetId}' could not match article '{link.SubTargetId}' in '{link.TargetId}'."));
                        }
                    }
                }
            }
        }

        foreach (var comp in sessionArticles)
        {
            var localCardIds = comp.LinkCards.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var b in comp.ArticleBlocks)
            {
                if (DomainContentSpecRegistry.TryGetByBlockKind(b.Kind, out var descriptor))
                {
                    foreach (var mdText in descriptor.EnumerateBlockMarkdownStrings(b))
                        await CheckLinksInMarkdownAsync(b.Id, localCardIds, mdText);
                }
            }
            foreach (var card in comp.LinkCards)
            {
                var cardTargetId = $"{comp.Id}:link:{card.Id}";
                if (!string.IsNullOrWhiteSpace(card.Title))
                    await CheckLinksInMarkdownAsync(cardTargetId, localCardIds, card.Title);
                if (!string.IsNullOrWhiteSpace(card.Text))
                    await CheckLinksInMarkdownAsync(cardTargetId, localCardIds, card.Text);
            }
        }

        foreach (var comp in session.Components.Where(c => c.SupportsQuestions && c.Quiz is not null))
        {
            foreach (var q in comp.Quiz!.Questions)
            {
                foreach (var mdText in PayloadRules.EnumerateQuestionMarkdownStrings(q))
                    await CheckLinksInMarkdownAsync(q.Id, localCardIds: null, mdText);
            }
        }

        foreach (var (cardId, ownerCompId) in cardOwnerById)
        {
            if (!referencedCardIds.Contains(cardId))
            {
                issues.Add(new LintIssue(
                    "Warning",
                    "Lint.UnusedLinkCard",
                    $"{ownerCompId}:link:{cardId}",
                    $"Hover link card '{cardId}' in article '{ownerCompId}' is never referenced via 'mby://card/{cardId}'."));
            }
        }
    }

    private static bool MatchesArticleInSession(IReadOnlyList<SessionComponent> articles, string target) =>
        articles.Any(a =>
            string.Equals(a.Id, target, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(a.RefKey) && string.Equals(a.RefKey, target, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals($"c{a.Index}", target, StringComparison.OrdinalIgnoreCase));

    private async Task LintComponentAsync(
        SessionComponent component,
        string storageDirectory,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool allowPlaceholderImages = false)
    {
        if (component.Kind == ComponentKind.CaseStudy)
        {
            if (component.ArticleBlocks.Count == 0)
                issues.Add(new LintIssue("Error", "Lint.EmptyComponent", component.Id, "Case Study component requires at least 1 vignette block."));
            foreach (var block in component.ArticleBlocks)
                await LintArticleBlockAsync(block, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages);
            foreach (var lc in component.LinkCards)
            {
                var lcTargetId = $"{component.Id}:link:{lc.Id}";
                if (!string.IsNullOrWhiteSpace(lc.ImagePath))
                    await CheckImageAssetAsync(storageDirectory, lc.ImagePath, lcTargetId, issues, verifiedAssets, ct, allowPlaceholderImages);
                await CheckMarkdownAssetsAsync(storageDirectory, lcTargetId, [lc.Title, lc.Text], issues, verifiedAssets, ct, allowPlaceholderImages);
            }
            if (component.Quiz is null || component.Quiz.Questions.Count == 0)
                issues.Add(new LintIssue("Error", "Lint.EmptyComponent", component.Id, "Case Study component requires at least 1 question."));
            else
                await LintQuizAsync(component.Quiz, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages);
        }
        else if (component.Kind == ComponentKind.Article)
        {
            if (component.ArticleBlocks.Count == 0)
            {
                issues.Add(new LintIssue("Error", "Lint.EmptyComponent", component.Id, "Article component contains 0 blocks."));
                return;
            }
            foreach (var block in component.ArticleBlocks)
                await LintArticleBlockAsync(block, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages);
            foreach (var lc in component.LinkCards)
            {
                var lcTargetId = $"{component.Id}:link:{lc.Id}";
                if (!string.IsNullOrWhiteSpace(lc.ImagePath))
                    await CheckImageAssetAsync(storageDirectory, lc.ImagePath, lcTargetId, issues, verifiedAssets, ct, allowPlaceholderImages);
                await CheckMarkdownAssetsAsync(storageDirectory, lcTargetId, [lc.Title, lc.Text], issues, verifiedAssets, ct, allowPlaceholderImages);
            }
        }
        else if (component.Quiz is not null)
        {
            await LintQuizAsync(component.Quiz, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages);
        }
        else if (component.Kind == ComponentKind.Quiz)
        {
            issues.Add(new LintIssue("Error", "Lint.EmptyComponent", component.Id, "Quiz component has no associated quiz payload."));
        }
    }

    private async Task LintArticleBlockAsync(
        ArticleBlock block,
        string storageDirectory,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool allowPlaceholderImages = false)
    {
        var context = CreateLintContext(storageDirectory, issues, verifiedAssets, allowPlaceholderImages);
        if (specRegistry.TryGetByBlockKind(block.Kind, out var module))
            await module.LintBlockAsync(block, context, ct);
        else
            await CheckImageAssetAsync(storageDirectory, block.ImagePath, block.Id, issues, verifiedAssets, ct, allowPlaceholderImages);

        if (DomainContentSpecRegistry.TryGetByBlockKind(block.Kind, out var descriptor))
            await CheckMarkdownAssetsAsync(storageDirectory, block.Id, descriptor.EnumerateBlockMarkdownStrings(block), issues, verifiedAssets, ct, allowPlaceholderImages);
    }
    private async Task LintQuizAsync(
        Quiz quiz,
        string storageDirectory,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool allowPlaceholderImages = false)
    {
        if (quiz.Questions.Count == 0)
        {
            issues.Add(new LintIssue("Error", "Lint.EmptyComponent", quiz.Id, "Quiz contains 0 questions."));
            return;
        }
        if (quiz.Questions.Count > Quiz.MaxQuestionsPerQuiz)
        {
            issues.Add(new LintIssue("Error", "Lint.TooManyQuestions", quiz.Id, $"Quiz contains {quiz.Questions.Count} questions; maximum allowed is {Quiz.MaxQuestionsPerQuiz}."));
        }
        foreach (var question in quiz.Questions)
        {
            if ((quiz.Type == QuizType.Mcq && question.Type != QuestionType.Mcq) ||
                (quiz.Type == QuizType.Flashcard && question.Type != QuestionType.Flashcard))
            {
                issues.Add(new LintIssue(
                    "Error",
                    "Lint.QuestionTypeMismatch",
                    question.Id,
                    $"Quiz '{quiz.Id}' has type '{quiz.Type.ToString().ToLowerInvariant()}' and cannot contain '{Question.ToWireString(question.Type)}' question."));
            }
            await LintQuestionAsync(question, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages);
        }
    }

    private async Task LintQuestionAsync(
        Question question,
        string storageDirectory,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool allowPlaceholderImages = false)
    {
        var context = CreateLintContext(storageDirectory, issues, verifiedAssets, allowPlaceholderImages);
        if (specRegistry.TryGetByQuestionType(question.Type, out var module))
            await module.LintQuestionAsync(question, context, ct);
        else
            issues.Add(new LintIssue("Error", "Lint.InvalidQuestionPayload", question.Id, $"Unsupported payload question type '{question.Type}'."));

        await CheckMarkdownAssetsAsync(storageDirectory, question.Id, PayloadRules.EnumerateQuestionMarkdownStrings(question), issues, verifiedAssets, ct, allowPlaceholderImages);
    }

    private async Task CheckMarkdownAssetsAsync(
        string storageDirectory,
        string targetId,
        IEnumerable<string?> markdownStrings,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool allowPlaceholderImages)
    {
        var mdAssets = new List<string>();
        foreach (var mdText in markdownStrings)
        {
            if (!string.IsNullOrWhiteSpace(mdText))
                MarkdownAssetReferenceExtractor.ExtractAssetPaths(mdText, mdAssets, requireAssetsPrefix: true);
        }

        foreach (var relAsset in mdAssets.Distinct(StringComparer.OrdinalIgnoreCase))
            await CheckImageAssetAsync(storageDirectory, relAsset, targetId, issues, verifiedAssets, ct, allowPlaceholderImages);
    }

    private SpecLintContext CreateLintContext(
        string storageDirectory,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        bool allowPlaceholderImages) =>
        new(
            issues,
            (relPath, targetId, ct) => CheckImageAssetAsync(storageDirectory, relPath, targetId, issues, verifiedAssets, ct, allowPlaceholderImages),
            (nestedQuestion, ct) => LintQuestionAsync(nestedQuestion, storageDirectory, issues, verifiedAssets, ct, allowPlaceholderImages));

    private async Task CheckImageAssetAsync(
        string storageDirectory,
        string? relativeAssetPath,
        string targetId,
        List<LintIssue> issues,
        Dictionary<string, Result> verifiedAssets,
        CancellationToken ct,
        bool allowPlaceholderImages = false)
    {
        if (string.IsNullOrWhiteSpace(relativeAssetPath))
        {
            issues.Add(new LintIssue("Error", "Lint.BrokenImageFile", targetId, "Image path is empty."));
            return;
        }
        if (allowPlaceholderImages && PathConfinement.IsPlaceholderAssetPath(relativeAssetPath))
            return;
        var cacheKey = $"{storageDirectory}\0{relativeAssetPath.Trim()}";
        if (!verifiedAssets.TryGetValue(cacheKey, out var verifyRes))
        {
            verifyRes = await assetVerifier.VerifyStoredAssetAsync(storageDirectory, relativeAssetPath, ct);
            verifiedAssets[cacheKey] = verifyRes;
        }
        if (!verifyRes.IsSuccess)
            issues.Add(new LintIssue("Error", "Lint.BrokenImageFile", targetId, verifyRes.Error!.Description));
    }
}
