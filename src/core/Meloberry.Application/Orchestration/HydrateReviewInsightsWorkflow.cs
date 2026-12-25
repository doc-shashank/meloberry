using System.Globalization;
using System.Text;
using Meloberry.Application.Analytics;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record HydrateReviewInsightsQuery(
    string? WorkspaceFilter = null,
    int Top = 15,
    bool LeechesOnly = false);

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
    bool SourceAvailable);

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
    IDraftRepository? draftRepository = null,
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
        var weakCards = await scheduleStore.GetWeakCardDiagnosticsAsync(
            resolvedWsId,
            limit: query.Top,
            leechesOnly: query.LeechesOnly,
            cancellationToken: cancellationToken);

        var sessionCache = new Dictionary<string, SessionLookupContext?>(StringComparer.Ordinal);
        var draftBodyFilesCache = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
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

            var bodyFiles = await GetDraftBodyFileMapAsync(card.WorkspaceId, sessionCtx.StorageDirectory, draftBodyFilesCache, cancellationToken);
            string? sourceFilePath = null;
            if (!string.IsNullOrWhiteSpace(matchedQuestion.RefKey) && bodyFiles.TryGetValue(matchedQuestion.RefKey, out var bf))
                sourceFilePath = bf;
            else if (!string.IsNullOrWhiteSpace(matchedQuestion.SourceCitation?.SourcePath))
                sourceFilePath = matchedQuestion.SourceCitation.SourcePath;

            var (promptExcerpt, explanationExcerpt) = ExtractPromptAndExplanation(matchedQuestion);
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
                SourceAvailable: true));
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
                try
                {
                    var ptrId = (await File.ReadAllTextAsync(pointerPath, ct)).Trim();
                    if (!string.IsNullOrWhiteSpace(ptrId))
                        return ptrId;
                }
                catch { }
            }

            if (draftRepository is not null &&
                File.Exists(Path.Combine(resolvedDir, ".meloberry", "draft.json")))
            {
                try
                {
                    var draftRes = await draftRepository.LoadOrCreateDefaultAsync(resolvedDir, ct);
                    if (draftRes.IsSuccess && !string.IsNullOrWhiteSpace(draftRes.Value.PublishedSessionId))
                        return draftRes.Value.PublishedSessionId.Trim();
                }
                catch { }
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

    private async Task<Dictionary<string, string>> GetDraftBodyFileMapAsync(
        string workspaceId,
        string storageDirectory,
        Dictionary<string, Dictionary<string, string>> cache,
        CancellationToken ct)
    {
        if (cache.TryGetValue(workspaceId, out var existing))
            return existing;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (draftRepository is not null &&
            File.Exists(Path.Combine(storageDirectory, ".meloberry", "draft.json")))
        {
            try
            {
                var draftRes = await draftRepository.LoadOrCreateDefaultAsync(storageDirectory, ct);
                if (draftRes.IsSuccess)
                {
                    foreach (var comp in draftRes.Value.Components)
                    {
                        foreach (var item in comp.OrderedItems ?? [])
                        {
                            var bodyFile = item?.Content?.BodyFile;
                            if (item is not null &&
                                !string.IsNullOrWhiteSpace(item.Id) &&
                                !string.IsNullOrWhiteSpace(bodyFile))
                            {
                                map[item.Id] = bodyFile;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Best-effort draft file lookup
            }
        }

        cache[workspaceId] = map;
        return map;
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
            else if (c.Kind == ComponentKind.Quiz && c.Quiz is not null)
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

            if (comp.Kind == ComponentKind.Quiz && comp.Quiz is not null)
            {
                Question? matched = comp.Quiz.FindQuestion(questionId);
                if (matched is null && !string.IsNullOrWhiteSpace(refKey))
                {
                    matched = comp.Quiz.Questions.FirstOrDefault(q =>
                        string.Equals(q.RefKey, refKey, StringComparison.OrdinalIgnoreCase));
                }

                if (matched is not null)
                {
                    string? paired = isGroupedLayout
                        ? ResolveGroupedPairedArticleTitle(comp, quizOrdinal, articles)
                        : lastArticleTitle;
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

    private static (string Prompt, string? Explanation) ExtractPromptAndExplanation(Question question)
    {
        switch (question)
        {
            case McqQuestion mcq:
                return (Truncate(mcq.Text, 240), TruncateOptional(mcq.Explanation, 240));

            case FlashcardQuestion fc:
                var front = string.IsNullOrWhiteSpace(fc.Front.Text) ? "(Image front)" : fc.Front.Text;
                var back = string.IsNullOrWhiteSpace(fc.Back.Text) ? null : fc.Back.Text;
                return (Truncate(front, 240), TruncateOptional(back, 240));

            case PayloadQuestion pq:
                return ExtractPayloadPrompt(pq);

            default:
                return ($"{Question.ToWireString(question.Type)} ({question.Id})", null);
        }
    }

    private static (string Prompt, string? Explanation) ExtractPayloadPrompt(PayloadQuestion pq)
    {
        var json = pq.PayloadJson;
        if (!string.IsNullOrWhiteSpace(json))
        {
            switch (pq.Type)
            {
                case QuestionType.FillBlank when PayloadCodec.TryDeserialize<FillBlankPayload>(json, out var fb) && fb is not null:
                    return (Truncate(fb.Text, 240), TruncateOptional(fb.Explanation, 240));
                case QuestionType.AssertionReason when PayloadCodec.TryDeserialize<AssertionReasonPayload>(json, out var ar) && ar is not null:
                    return (Truncate($"Assertion: {ar.Assertion} | Reason: {ar.Reason}", 240), TruncateOptional(ar.Explanation, 240));
                case QuestionType.SpotError when PayloadCodec.TryDeserialize<SpotErrorPayload>(json, out var se) && se is not null:
                    return (Truncate(se.Text, 240), TruncateOptional(se.Explanation, 240));
                case QuestionType.Differentiation when PayloadCodec.TryDeserialize<DifferentiationPayload>(json, out var df) && df is not null:
                    return (Truncate(df.Title ?? "Differentiation table", 240), TruncateOptional(df.Explanation, 240));
                case QuestionType.Mechanism when PayloadCodec.TryDeserialize<MechanismPayload>(json, out var mc) && mc is not null:
                    return (Truncate(mc.Title ?? "Mechanism sequence", 240), TruncateOptional(mc.Explanation, 240));
                case QuestionType.RelabelImage when PayloadCodec.TryDeserialize<RelabelImagePayload>(json, out var rl) && rl is not null:
                    return (Truncate(rl.Prompt ?? $"Relabel diagram ({rl.Boxes.Count} pins)", 240), TruncateOptional(rl.Explanation, 240));
                case QuestionType.Classify when PayloadCodec.TryDeserialize<ClassifyPayload>(json, out var cl) && cl is not null:
                    return (Truncate(cl.Title ?? "Classification", 240), TruncateOptional(cl.Explanation, 240));
                case QuestionType.Match when PayloadCodec.TryDeserialize<MatchPayload>(json, out var mt) && mt is not null:
                    return (Truncate(mt.Title ?? "Matching", 240), TruncateOptional(mt.Explanation, 240));
                case QuestionType.Numeric when PayloadCodec.TryDeserialize<NumericPayload>(json, out var nm) && nm is not null:
                    return (Truncate(nm.Prompt, 240), TruncateOptional(nm.Explanation, 240));
                case QuestionType.CaseGroup when PayloadCodec.TryDeserialize<CaseGroupPayload>(json, out var cs) && cs is not null:
                    var head = !string.IsNullOrWhiteSpace(cs.Title) ? $"{cs.Title}: {cs.Stem}" : cs.Stem;
                    return (Truncate(head, 240), TruncateOptional(cs.Explanation, 240));
            }
        }

        if (DomainContentSpecRegistry.TryGetByQuestionType(pq.Type, out var desc))
        {
            var firstText = desc.EnumerateQuestionMarkdownStrings(pq).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            if (!string.IsNullOrWhiteSpace(firstText))
                return (Truncate(firstText, 240), null);
        }

        return ($"{Question.ToWireString(pq.Type)} ({pq.Id})", null);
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
        sb.AppendLine("3. Preserve existing `refKey` identifiers when editing `build_study.py` / `./content/*.md` so spaced-repetition history stays intact across `mby draft sync` and `mby draft finalize`.");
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
