using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.ContentSpecs;

public sealed record SanitizedSessionResult(
    StudySession SanitizedSession,
    LintReportResponse LintReport,
    IReadOnlyList<SkippedSessionItem> SkippedItems);

/// <summary>
/// Produces a clean, lint-passable in-memory projection of a <see cref="StudySession"/>
/// for opt-in partial rendering/export (<c>--skip-invalid</c> or Studio Study Reader),
/// recording every omitted pending spec, lint-failing item, and emptied container.
/// Never modifies the persisted session or reconciles SRS refKeys.
/// </summary>
public static class SessionRenderSanitizer
{
    public static async Task<Result<SanitizedSessionResult>> SanitizeAsync(
        StudySession session,
        IReadOnlyList<PendingSpecItem> pendingSpecs,
        string storageDirectory,
        LintHandler lintHandler,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pendingSpecs);
        ArgumentNullException.ThrowIfNull(lintHandler);

        var skipped = new List<SkippedSessionItem>();
        foreach (var pending in pendingSpecs)
        {
            skipped.Add(new SkippedSessionItem(
                ComponentId: pending.ComponentId,
                SpecId: pending.Id,
                Topic: pending.Topic,
                Code: pending.ValidationErrorCode ?? "Spec.Pending",
                Reason: pending.ValidationError ?? "Spec is incomplete or pending validation."));
        }

        var initialLint = await lintHandler.LintSessionInMemoryAsync(session, storageDirectory, cancellationToken);
        var errorIssues = initialLint.Issues
            .Where(i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var failingTargets = new Dictionary<string, LintIssue>(StringComparer.OrdinalIgnoreCase);
        foreach (var issue in errorIssues)
        {
            if (!string.IsNullOrWhiteSpace(issue.TargetId))
                failingTargets.TryAdd(issue.TargetId, issue);
        }

        var keptComponents = new List<SessionComponent>();
        var droppedComponentTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var comp in session.Components.OrderBy(c => c.Index))
        {
            var keptBlocks = new List<ArticleBlock>();
            if (comp.SupportsArticleBlocks)
            {
                foreach (var block in comp.ArticleBlocks.OrderBy(b => b.Index))
                {
                    if (failingTargets.TryGetValue(block.Id, out var blockErr))
                    {
                        skipped.Add(new SkippedSessionItem(
                            ComponentId: comp.Id,
                            SpecId: block.Id,
                            Topic: ArticleBlock.ToWireString(block.Kind),
                            Code: blockErr.Code,
                            Reason: blockErr.Message));
                        continue;
                    }
                    keptBlocks.Add(CloneBlockWithIndex(block, keptBlocks.Count + 1));
                }
            }

            var keptLinks = new List<ArticleLinkCard>();
            if (comp.SupportsArticleBlocks)
            {
                foreach (var card in comp.LinkCards)
                {
                    var cardTargetId = $"{comp.Id}:link:{card.Id}";
                    if (failingTargets.TryGetValue(cardTargetId, out var cardErr))
                    {
                        skipped.Add(new SkippedSessionItem(
                            ComponentId: comp.Id,
                            SpecId: card.Id,
                            Topic: "link",
                            Code: cardErr.Code,
                            Reason: cardErr.Message));
                        continue;
                    }
                    keptLinks.Add(new ArticleLinkCard(card.Id, card.Title, card.Text, card.ImagePath));
                }
            }

            var keptQuestions = new List<Question>();
            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                foreach (var question in comp.Quiz.Questions.OrderBy(q => q.Index))
                {
                    if (failingTargets.TryGetValue(question.Id, out var qErr))
                    {
                        skipped.Add(new SkippedSessionItem(
                            ComponentId: comp.Id,
                            SpecId: question.Id,
                            Topic: Question.ToWireString(question.Type),
                            Code: qErr.Code,
                            Reason: qErr.Message));
                        continue;
                    }
                    keptQuestions.Add(CloneQuestionWithIndex(question, keptQuestions.Count + 1));
                }
            }

            // Step 3: Container cleanup after item filtering
            if (comp.Kind == ComponentKind.CaseStudy)
            {
                if (keptBlocks.Count == 0 || keptQuestions.Count == 0)
                {
                    RecordDroppedComponentTokens(comp, droppedComponentTokens);
                    skipped.Add(new SkippedSessionItem(
                        ComponentId: comp.Id,
                        SpecId: null,
                        Topic: "caseStudy",
                        Code: "CaseStudy.Incomplete",
                        Reason: "Case Study requires at least 1 valid vignette block and 1 valid question."));
                    continue;
                }
            }
            else if (comp.Kind == ComponentKind.Article)
            {
                if (keptBlocks.Count == 0)
                {
                    RecordDroppedComponentTokens(comp, droppedComponentTokens);
                    skipped.Add(new SkippedSessionItem(
                        ComponentId: comp.Id,
                        SpecId: null,
                        Topic: "article",
                        Code: "Article.Empty",
                        Reason: "Article has 0 valid blocks after omitting incomplete or invalid items."));
                    continue;
                }
            }
            else if (comp.Kind == ComponentKind.Quiz)
            {
                if (keptQuestions.Count == 0)
                {
                    RecordDroppedComponentTokens(comp, droppedComponentTokens);
                    skipped.Add(new SkippedSessionItem(
                        ComponentId: comp.Id,
                        SpecId: null,
                        Topic: "quiz",
                        Code: "Quiz.Empty",
                        Reason: "Quiz has 0 valid questions after omitting incomplete or invalid items."));
                    continue;
                }
            }

            Quiz? clonedQuiz = null;
            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                clonedQuiz = Quiz.Rehydrate(
                    comp.Quiz.Id,
                    comp.Quiz.Type,
                    comp.Quiz.WorkingDirectory,
                    keptQuestions,
                    comp.Quiz.Name,
                    comp.Quiz.Description);
            }

            var clonedOverrides = comp.LayoutOverrides.Count > 0
                ? new Dictionary<string, string>(comp.LayoutOverrides, StringComparer.OrdinalIgnoreCase)
                : null;

            keptComponents.Add(SessionComponent.Rehydrate(
                comp.Id,
                comp.SessionId,
                keptComponents.Count + 1,
                comp.Kind,
                clonedQuiz,
                keptBlocks,
                clonedOverrides,
                comp.Title,
                comp.RefKey,
                keptLinks));
        }

        // Step 4: Link-card cleanup (deduplicate card IDs and drop cards targeting dropped components)
        if (keptComponents.Count > 0)
        {
            var seenCardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < keptComponents.Count; i++)
            {
                var comp = keptComponents[i];
                if (!comp.SupportsArticleBlocks || comp.LinkCards.Count == 0)
                    continue;

                var cleanLinks = new List<ArticleLinkCard>();
                foreach (var card in comp.LinkCards)
                {
                    if (!seenCardIds.Add(card.Id))
                    {
                        skipped.Add(new SkippedSessionItem(
                            ComponentId: comp.Id,
                            SpecId: card.Id,
                            Topic: "link",
                            Code: "Lint.DuplicateLinkCardId",
                            Reason: $"Duplicate hover link card id '{card.Id}' omitted during partial render."));
                        continue;
                    }

                    if (droppedComponentTokens.Count > 0 && ReferencesDroppedArticle(card.Text, droppedComponentTokens))
                    {
                        skipped.Add(new SkippedSessionItem(
                            ComponentId: comp.Id,
                            SpecId: card.Id,
                            Topic: "link",
                            Code: "Lint.UnresolvedArticleLink",
                            Reason: $"Link card '{card.Id}' referenced a skipped component and was omitted."));
                        continue;
                    }

                    cleanLinks.Add(card);
                }

                if (cleanLinks.Count != comp.LinkCards.Count)
                {
                    var clonedOverrides = comp.LayoutOverrides.Count > 0
                        ? new Dictionary<string, string>(comp.LayoutOverrides, StringComparer.OrdinalIgnoreCase)
                        : null;
                    keptComponents[i] = SessionComponent.Rehydrate(
                        comp.Id,
                        comp.SessionId,
                        comp.Index,
                        comp.Kind,
                        comp.Quiz,
                        comp.ArticleBlocks,
                        clonedOverrides,
                        comp.Title,
                        comp.RefKey,
                        cleanLinks);
                }
            }
        }

        // Step 5: All-empty guard
        if (keptComponents.Count == 0)
        {
            return new Error(
                "Session.NoRenderableContent",
                "Session has 0 valid renderable components after skipping incomplete or invalid items.",
                ErrorType.Validation,
                Hint: "Complete at least one valid Article, Quiz, or Case Study before viewing or exporting.",
                Data: new { skippedItems = skipped });
        }

        var activeCompId = keptComponents.Any(c => string.Equals(c.Id, session.ActiveComponentId, StringComparison.Ordinal))
            ? session.ActiveComponentId
            : keptComponents[0].Id;

        var sanitizedSession = StudySession.Rehydrate(
            session.Id,
            session.WorkingDirectory,
            activeCompId,
            keptComponents,
            session.Name,
            session.Description,
            session.Subject,
            session.Topic);

        var finalLint = await lintHandler.LintSessionInMemoryAsync(sanitizedSession, storageDirectory, cancellationToken);
        return new SanitizedSessionResult(sanitizedSession, finalLint, skipped);
    }

    private static void RecordDroppedComponentTokens(SessionComponent comp, HashSet<string> droppedTokens)
    {
        droppedTokens.Add(comp.Id);
        droppedTokens.Add($"c{comp.Index}");
        if (!string.IsNullOrWhiteSpace(comp.RefKey))
            droppedTokens.Add(comp.RefKey);
    }

    private static bool ReferencesDroppedArticle(string? markdown, HashSet<string> droppedTokens)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return false;

        foreach (var link in ArticleLinkRules.ExtractMbyLinksFromMarkdown(markdown))
        {
            if (string.Equals(link.Kind, "article", StringComparison.OrdinalIgnoreCase) &&
                droppedTokens.Contains(link.TargetId))
            {
                return true;
            }
        }
        return false;
    }

    private static ArticleBlock CloneBlockWithIndex(ArticleBlock block, int index)
    {
        var clone = ArticleBlock.Rehydrate(
            block.Id,
            block.ComponentId,
            index,
            block.Kind,
            block.TextContent,
            block.ImagePath,
            block.RefKey,
            block.Caption,
            block.Alt,
            block.CalloutTone,
            block.Title,
            block.PayloadJson,
            block.SourceCitation,
            block.StageIndex);
        return clone;
    }

    private static Question CloneQuestionWithIndex(Question question, int index)
    {
        var clone = question.CloneWithNewId(question.Id, question.ContainerId, question.RefKey);
        ((IIndexedEntity)clone).SetIndexInternal(index);
        return clone;
    }
}
