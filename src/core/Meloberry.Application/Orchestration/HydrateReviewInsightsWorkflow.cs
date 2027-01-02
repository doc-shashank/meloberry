using System.Globalization;
using System.Text;
using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics.SpacedRepetition;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record HydrateReviewInsightsQuery(
    string? WorkspaceFilter = null,
    int Top = 15,
    bool LeechesOnly = false,
    IReadOnlyList<string>? WorkspaceIdsFilter = null,
    string? QuestionKindFilter = null);

public sealed record HydratedInsightItemDto(
    string WorkspaceId,
    string WorkspaceTitle,
    string QuestionId,
    string? RefKey,
    string? ComponentId,
    string? TopicTitle,
    string QuestionKind,
    string PromptExcerpt,
    string? PairedArticleTitle,
    string? ExplanationExcerpt,
    string? SourceFilePath,
    int Lapses,
    int Reps,
    double IntervalDays,
    double Multiplier,
    bool IsLeech,
    DateTimeOffset NextDueAtUtc,
    long AvgTimeSpentMs,
    int ReviewCount,
    IReadOnlyList<string> TopDistractors,
    IReadOnlyList<string> TopMissedSubItems,
    bool SourceAvailable,
    string? ModelAnswerExcerpt = null,
    IReadOnlyList<string>? KeyPoints = null,
    string? LatestUserResponse = null,
    bool? LatestModelAnswerRevealed = null,
    int? LatestRevealCount = null,
    ReviewFeedbackRecord? LatestAiFeedback = null,
    IReadOnlyList<string>? LatestResponseAttachmentPaths = null);

public sealed record HydratedReviewInsightsResponse(
    string? WorkspaceFilter,
    bool LeechesOnly,
    int TotalReturned,
    int LeechCount,
    int MissingSourceCount,
    IReadOnlyList<HydratedInsightItemDto> Items,
    string RemediationPrompt);

public sealed class HydrateReviewInsightsWorkflow(
    IReviewScheduleStore scheduleStore,
    IWorkspaceRepository workspaceRepository,
    IWorkingDirectoryProvider? workingDirectoryProvider = null)
{
    public async Task<Result<HydratedReviewInsightsResponse>> HandleAsync(
        HydrateReviewInsightsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Top < 1 || query.Top > 200)
            return new Error("Review.InvalidLimit", $"Option --limit must be between 1 and 200 (received {query.Top}).", ErrorType.Validation);

        string? resolvedWsId = await ResolveWorkspaceFilterAsync(query.WorkspaceFilter, cancellationToken);
        if (!string.IsNullOrWhiteSpace(resolvedWsId))
        {
            var entry = await workspaceRepository.GetCatalogEntryAsync(resolvedWsId, cancellationToken);
            if (entry is null && await workspaceRepository.FindSessionAsync(resolvedWsId, cancellationToken) is null)
                return SessionErrors.NotFound(resolvedWsId);
        }
        var weakCards = await scheduleStore.GetWeakCardDiagnosticsAsync(
            resolvedWsId,
            limit: query.Top,
            leechesOnly: query.LeechesOnly,
            workspaceIdsFilter: query.WorkspaceIdsFilter,
            questionKindFilter: query.QuestionKindFilter,
            cancellationToken: cancellationToken);

        var cardKeys = weakCards.Select(c => (c.WorkspaceId, c.QuestionId)).ToList();
        var latestResponses = await scheduleStore.GetLatestResponsesByCardAsync(cardKeys, cancellationToken);
        var feedbackByCard = new Dictionary<(string WorkspaceId, string QuestionId), ReviewFeedbackRecord>();
        foreach (var card in weakCards)
        {
            var fb = await scheduleStore.GetFeedbackAsync(card.WorkspaceId, card.QuestionId, limit: 1, cancellationToken);
            if (fb.Count > 0)
                feedbackByCard[(card.WorkspaceId, card.QuestionId)] = fb[0];
        }

        var sessionCache = new Dictionary<string, SessionLookupContext?>(StringComparer.Ordinal);
        var items = new List<HydratedInsightItemDto>(weakCards.Count);
        int missingSourceCount = 0;

        foreach (var card in weakCards)
        {
            if (!sessionCache.TryGetValue(card.WorkspaceId, out var sessionCtx))
            {
                sessionCtx = await workspaceRepository.FindSessionAsync(card.WorkspaceId, cancellationToken);
                sessionCache[card.WorkspaceId] = sessionCtx;
            }

            if (sessionCtx is null)
            {
                missingSourceCount++;
                items.Add(new HydratedInsightItemDto(
                    card.WorkspaceId,
                    WorkspaceTitle: card.WorkspaceId,
                    card.QuestionId,
                    card.RefKey,
                    card.ComponentId,
                    card.TopicTitle,
                    card.QuestionKind,
                    PromptExcerpt: "(Source workspace moved or deleted)",
                    PairedArticleTitle: null,
                    ExplanationExcerpt: null,
                    SourceFilePath: null,
                    card.Lapses,
                    card.Reps,
                    card.IntervalDays,
                    card.Multiplier,
                    card.IsLeech,
                    card.NextDueAtUtc,
                    card.AvgTimeSpentMs,
                    card.ReviewCount,
                    card.TopDistractors,
                    card.TopMissedSubItems,
                    SourceAvailable: false));
                continue;
            }

            var session = sessionCtx.Session;
            var wsTitle = string.IsNullOrWhiteSpace(session.Name) ? session.Id : session.Name;
            var (matchedComp, matchedQuestion, pairedArticle) = FindQuestionInSession(session, card.QuestionId, card.RefKey);

            if (matchedQuestion is null)
            {
                missingSourceCount++;
                items.Add(new HydratedInsightItemDto(
                    card.WorkspaceId,
                    wsTitle,
                    card.QuestionId,
                    card.RefKey,
                    card.ComponentId,
                    card.TopicTitle ?? wsTitle,
                    card.QuestionKind,
                    PromptExcerpt: "(Question removed from workspace)",
                    PairedArticleTitle: pairedArticle,
                    ExplanationExcerpt: null,
                    SourceFilePath: null,
                    card.Lapses,
                    card.Reps,
                    card.IntervalDays,
                    card.Multiplier,
                    card.IsLeech,
                    card.NextDueAtUtc,
                    card.AvgTimeSpentMs,
                    card.ReviewCount,
                    card.TopDistractors,
                    card.TopMissedSubItems,
                    SourceAvailable: false));
                continue;
            }

            string? sourceFilePath = !string.IsNullOrWhiteSpace(matchedQuestion.SourceCitation?.SourcePath)
                ? matchedQuestion.SourceCitation.SourcePath
                : null;

            var (promptExcerpt, explanationExcerpt) = ExtractPromptAndExplanation(matchedQuestion);
            var (modelAnswerExcerpt, keyPoints) = ExtractFreeRecallReference(matchedQuestion);
            latestResponses.TryGetValue((card.WorkspaceId, card.QuestionId), out var latestResp);
            feedbackByCard.TryGetValue((card.WorkspaceId, card.QuestionId), out var latestFb);
            var topicTitle = !string.IsNullOrWhiteSpace(matchedComp?.Title)
                ? matchedComp!.Title
                : (card.TopicTitle ?? wsTitle);

            items.Add(new HydratedInsightItemDto(
                card.WorkspaceId,
                wsTitle,
                matchedQuestion.Id,
                matchedQuestion.RefKey ?? card.RefKey,
                matchedComp?.Id ?? card.ComponentId,
                topicTitle,
                Question.ToWireString(matchedQuestion.Type),
                PromptExcerpt: promptExcerpt,
                PairedArticleTitle: pairedArticle,
                ExplanationExcerpt: explanationExcerpt,
                SourceFilePath: sourceFilePath,
                card.Lapses,
                card.Reps,
                card.IntervalDays,
                card.Multiplier,
                card.IsLeech,
                card.NextDueAtUtc,
                card.AvgTimeSpentMs,
                card.ReviewCount,
                card.TopDistractors,
                card.TopMissedSubItems,
                SourceAvailable: true,
                ModelAnswerExcerpt: modelAnswerExcerpt,
                KeyPoints: keyPoints,
                LatestUserResponse: latestResp?.UserResponse,
                LatestModelAnswerRevealed: latestResp?.ModelAnswerRevealed,
                LatestRevealCount: latestResp?.RevealCount,
                LatestAiFeedback: latestFb,
                LatestResponseAttachmentPaths: latestResp?.Attachments?
                    .Where(a => !string.IsNullOrWhiteSpace(a.RelativePath))
                    .Select(a => a.RelativePath!)
                    .ToList()));
        }

        int leechCount = items.Count(i => i.IsLeech);
        var remediationPrompt = BuildRemediationPrompt(resolvedWsId, items);

        return new HydratedReviewInsightsResponse(
            WorkspaceFilter: resolvedWsId,
            LeechesOnly: query.LeechesOnly,
            TotalReturned: items.Count,
            LeechCount: leechCount,
            MissingSourceCount: missingSourceCount,
            Items: items,
            RemediationPrompt: remediationPrompt);
    }

    private async Task<string?> ResolveWorkspaceFilterAsync(string? rawFilter, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawFilter))
            return null;

        var trimmed = rawFilter.Trim();
        if (trimmed.StartsWith("Session_", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        // Allow passing a workspace directory path (e.g. "." or "./my_ws")
        var resolvedDir = workingDirectoryProvider is not null
            ? workingDirectoryProvider.NormalizeDirectoryPath(trimmed)
            : Path.GetFullPath(trimmed);

        if (Directory.Exists(resolvedDir))
        {
            var pointerPath = Path.Combine(resolvedDir, ".meloberry-session");
            if (File.Exists(pointerPath))
            {
                var ptrId = ManagedSessionResolver.ReadPointerSessionIdFromFile(pointerPath);
                if (!string.IsNullOrWhiteSpace(ptrId))
                    return ptrId;
            }

            var all = await workspaceRepository.ListWorkspacesAsync(directoryFilter: null, includeAll: true, ct);
            var match = all.FirstOrDefault(w =>
                !string.IsNullOrWhiteSpace(w.StorageDirectory) &&
                string.Equals(Path.GetFullPath(w.StorageDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                              Path.GetFullPath(resolvedDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                              StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match.Id;

            var dirName = Path.GetFileName(resolvedDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(dirName) && dirName.StartsWith("Session_", StringComparison.OrdinalIgnoreCase))
                return dirName;
        }

        return trimmed;
    }

    private static (SessionComponent? Component, Question? Question, string? PairedArticleTitle) FindQuestionInSession(
        StudySession session,
        string questionId,
        string? refKey)
    {
        var articles = new List<(int Index, SessionComponent Comp)>();
        var quizzes = new List<(int Index, SessionComponent Comp)>();
        for (int i = 0; i < session.Components.Count; i++)
        {
            var c = session.Components[i];
            if (c.Kind == ComponentKind.Article)
                articles.Add((i, c));
            else if (c.SupportsQuestions && c.Quiz is not null)
                quizzes.Add((i, c));
        }

        bool isGroupedLayout = articles.Count > 1 && quizzes.Count > 1 && articles[^1].Index < quizzes[0].Index;

        string? lastArticleTitle = null;
        int quizOrdinal = 0;
        foreach (var comp in session.Components)
        {
            if (comp.Kind == ComponentKind.Article)
            {
                lastArticleTitle = !string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : comp.Id;
                continue;
            }

            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                Question? matched = comp.Quiz.FindQuestion(questionId);
                if (matched is null && !string.IsNullOrWhiteSpace(refKey))
                {
                    matched = comp.Quiz.Questions.FirstOrDefault(q =>
                        string.Equals(q.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
                }

                if (matched is not null)
                {
                    string? paired = comp.Kind == ComponentKind.CaseStudy
                        ? (!string.IsNullOrWhiteSpace(comp.Title) ? comp.Title : comp.Id)
                        : (isGroupedLayout
                            ? ResolveGroupedPairedArticleTitle(comp, quizOrdinal, articles)
                            : lastArticleTitle);
                    return (comp, matched, paired);
                }

                quizOrdinal++;
            }
        }

        return (null, null, null);
    }

    private static string? ResolveGroupedPairedArticleTitle(
        SessionComponent quizComp,
        int quizOrdinal,
        IReadOnlyList<(int Index, SessionComponent Comp)> articles)
    {
        static string StripPrefix(string id, string[] prefixes)
        {
            foreach (var p in prefixes)
            {
                if (id.StartsWith(p, StringComparison.OrdinalIgnoreCase) && id.Length > p.Length)
                    return id[p.Length..];
            }
            return string.Empty;
        }

        var quizSuffix = StripPrefix(quizComp.Id, ["quiz_", "quiz-", "q_", "q-"]);
        if (!string.IsNullOrEmpty(quizSuffix))
        {
            foreach (var (_, art) in articles)
            {
                var artSuffix = StripPrefix(art.Id, ["article_", "article-", "art_", "art-", "a_", "a-"]);
                if (!string.IsNullOrEmpty(artSuffix) &&
                    string.Equals(artSuffix, quizSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrWhiteSpace(art.Title) ? art.Title : art.Id;
                }
            }
        }

        if (quizOrdinal >= 0 && quizOrdinal < articles.Count)
        {
            var art = articles[quizOrdinal].Comp;
            return !string.IsNullOrWhiteSpace(art.Title) ? art.Title : art.Id;
        }

        return null;
    }

    private static (string? ModelAnswer, IReadOnlyList<string>? KeyPoints) ExtractFreeRecallReference(Question question)
    {
        if (question is PayloadQuestion pq &&
            pq.Type == QuestionType.FreeRecall &&
            PayloadCodec.TryDeserialize<FreeRecallPayload>(pq.PayloadJson, out var fr) &&
            fr is not null)
        {
            return (TruncateOptional(fr.ModelAnswer, 600), fr.KeyPoints is { Count: > 0 } ? fr.KeyPoints : null);
        }

        return (null, null);
    }

    private static (string Prompt, string? Explanation) ExtractPromptAndExplanation(Question question)
    {
        if (DomainContentSpecRegistry.TryGetByQuestionType(question.Type, out var desc))
        {
            if (desc.ExtractQuestionPromptAndExplanation(question) is { } extracted)
                return (Truncate(extracted.Prompt, 240), TruncateOptional(extracted.Explanation, 240));

            var firstText = desc.EnumerateQuestionMarkdownStrings(question).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            if (!string.IsNullOrWhiteSpace(firstText))
                return (Truncate(firstText, 240), null);
        }

        return ($"{Question.ToWireString(question.Type)} ({question.Id})", null);
    }

    private static string BuildRemediationPrompt(string? workspaceFilter, IReadOnlyList<HydratedInsightItemDto> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Meloberry Post-Study Remediation Brief");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(workspaceFilter))
            sb.AppendLine($"- **Target Workspace:** `{workspaceFilter}`");
        sb.AppendLine($"- **Weak / Leech Items Included:** {items.Count} ({items.Count(i => i.IsLeech)} leech alert(s))");
        sb.AppendLine();

        if (items.Count == 0)
        {
            sb.AppendLine("No weak or struggling items were found in the current scope.");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine("## Authoring Agent Instructions");
        sb.AppendLine("Use the learner struggle telemetry below to strengthen this Meloberry study module:");
        sb.AppendLine("1. Clarify ambiguous stems and add explicit contrast explanations for recurring wrong distractors.");
        sb.AppendLine("2. For composite questions with missed sub-parts (pins, blanks, pairs, steps), add a concise mnemonic or callout in the paired article.");
        sb.AppendLine("3. Preserve existing `refKey` identifiers when editing `build_study.py` / `./content/*.md` so spaced-repetition history stays intact across `mby session save` and `mby build`.");
        sb.AppendLine();
        sb.AppendLine("## Weak & Leech Diagnostics");
        sb.AppendLine();

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var refPart = !string.IsNullOrWhiteSpace(it.RefKey) ? $" (`refKey: {it.RefKey}`)" : string.Empty;
            var leechPart = it.IsLeech ? " [LEECH]" : string.Empty;
            sb.AppendLine($"### {i + 1}. [{it.QuestionKind}] `{it.QuestionId}`{refPart}{leechPart}");
            sb.AppendLine($"- **Workspace / Topic:** {it.WorkspaceTitle} · {it.TopicTitle ?? "General"}");
            if (!string.IsNullOrWhiteSpace(it.PairedArticleTitle))
                sb.AppendLine($"- **Paired Article:** {it.PairedArticleTitle}");
            if (!string.IsNullOrWhiteSpace(it.SourceFilePath))
                sb.AppendLine($"- **Source Path:** `{it.SourceFilePath}`");
            sb.AppendLine($"- **Prompt:** {it.PromptExcerpt}");
            if (!string.IsNullOrWhiteSpace(it.ExplanationExcerpt))
                sb.AppendLine($"- **Current Explanation / Answer:** {it.ExplanationExcerpt}");
            sb.AppendLine($"- **Telemetry:** lapses={it.Lapses}, reps={it.Reps}, multiplier={it.Multiplier.ToString("F2", CultureInfo.InvariantCulture)}, avgSolve={(it.AvgTimeSpentMs / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}s ({it.ReviewCount} review(s))");
            if (it.TopDistractors.Count > 0)
                sb.AppendLine($"- **Recurring Wrong Distractors:** {string.Join("; ", it.TopDistractors)}");
            if (it.TopMissedSubItems.Count > 0)
                sb.AppendLine($"- **Missed Sub-Items:** {string.Join("; ", it.TopMissedSubItems)}");
            if (!string.IsNullOrWhiteSpace(it.ModelAnswerExcerpt))
                sb.AppendLine($"- **Model Answer:** {it.ModelAnswerExcerpt}");
            if (it.KeyPoints is { Count: > 0 })
                sb.AppendLine($"- **Rubric Key Points:** {string.Join(" | ", it.KeyPoints)}");
            if (!string.IsNullOrWhiteSpace(it.LatestUserResponse))
                sb.AppendLine($"- **Latest Learner Response:** {Truncate(it.LatestUserResponse, 600)}");
            if (it.LatestResponseAttachmentPaths is { Count: > 0 })
                sb.AppendLine($"- **Attached Answer Photos:** {string.Join(", ", it.LatestResponseAttachmentPaths.Select(p => $"`{p}`"))}");
            if (it.LatestRevealCount is > 0)
                sb.AppendLine($"- **Model Answer Reveals:** {it.LatestRevealCount}");
            if (it.LatestAiFeedback is not null)
                sb.AppendLine($"- **Latest AI Feedback ({it.LatestAiFeedback.Source}):** {Truncate(it.LatestAiFeedback.CritiqueMarkdown, 300)}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private static string Truncate(string? raw, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "(No text prompt)";
        var clean = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= maxChars ? clean : clean[..(maxChars - 1)] + "…";
    }

    private static string? TruncateOptional(string? raw, int maxChars) =>
        string.IsNullOrWhiteSpace(raw) ? null : Truncate(raw, maxChars);
}
