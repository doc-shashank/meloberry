using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs;

public sealed record StudySessionCensus(
    int ComponentCount,
    int ArticleCount,
    int QuizCount,
    int BlockCount,
    int LinkCardCount,
    int QuestionCount,
    int TotalSpecs,
    int WordCount,
    int EstimatedReadingMinutes,
    int UniqueAssetCount,
    int HotspotCount,
    int RelabelBoxCount,
    bool HasMath,
    IReadOnlyDictionary<string, int> CountsByTopic);

/// <summary>
/// Computes a lightweight content census (word count, reading-time estimate, topic breakdown,
/// image/hotspot/box counts, and math usage) over any <see cref="StudySession"/> using
/// <see cref="DomainContentSpecRegistry"/>.
/// </summary>
public static class StudySessionCensusCalculator
{
    public static StudySessionCensus Compute(StudySession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        int articleCount = 0;
        int quizCount = 0;
        int blockCount = 0;
        int linkCardCount = 0;
        int questionCount = 0;
        int wordCount = 0;
        int hotspotCount = 0;
        int relabelBoxCount = 0;
        bool hasMath = false;
        var countsByTopic = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void TallyTopic(string topic) =>
            countsByTopic[topic] = countsByTopic.GetValueOrDefault(topic, 0) + 1;

        void ScanMarkdown(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            wordCount += CountWords(text);
            if (!hasMath && ContainsMathDelimiters(text))
                hasMath = true;
        }

        void TallyQuestionStructure(Question question)
        {
            if (question is not PayloadQuestion pq)
                return;

            if (pq.Type == QuestionType.RelabelImage &&
                PayloadCodec.TryDeserialize<RelabelImagePayload>(pq.PayloadJson, out var rel) &&
                rel?.Boxes is not null)
            {
                relabelBoxCount += rel.Boxes.Count;
            }
            else if (pq.Type == QuestionType.CaseGroup &&
                     PayloadCodec.TryDeserialize<CaseGroupPayload>(pq.PayloadJson, out var cg) &&
                     cg?.Questions is not null)
            {
                foreach (var sub in cg.Questions)
                {
                    if (sub is not null &&
                        Quiz.TryParseQuestionType(sub.Type, out var subType) &&
                        subType == QuestionType.RelabelImage &&
                        PayloadCodec.TryDeserialize<RelabelImagePayload>(sub.PayloadJson, out var subRel) &&
                        subRel?.Boxes is not null)
                    {
                        relabelBoxCount += subRel.Boxes.Count;
                    }
                }
            }
        }

        foreach (var comp in session.Components)
        {
            if (comp.Kind == ComponentKind.Article)
            {
                articleCount++;
                foreach (var block in comp.ArticleBlocks)
                {
                    blockCount++;
                    TallyTopic(ArticleBlock.ToWireString(block.Kind));
                    if (block.Kind == ArticleBlockKind.DiagramExplore &&
                        PayloadCodec.TryDeserialize<DiagramExplorePayload>(block.PayloadJson, out var diag) &&
                        diag?.Hotspots is not null)
                    {
                        hotspotCount += diag.Hotspots.Count;
                    }
                }

                foreach (var _ in comp.LinkCards)
                {
                    linkCardCount++;
                    TallyTopic("link");
                }

                foreach (var md in PayloadRules.EnumerateArticleBlockMarkdownStrings(comp))
                    ScanMarkdown(md);
            }
            else if (comp.Kind == ComponentKind.Quiz)
            {
                quizCount++;
                if (comp.Quiz is not null)
                {
                    foreach (var q in comp.Quiz.Questions)
                    {
                        questionCount++;
                        TallyTopic(Question.ToWireString(q.Type));
                        TallyQuestionStructure(q);
                        foreach (var md in PayloadRules.EnumerateQuestionMarkdownStrings(q))
                            ScanMarkdown(md);
                    }
                }
            }
        }

        var uniqueAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawAsset in WorkspaceAssetCollector.CollectSessionAssets(session))
        {
            var norm = PathConfinement.NormalizeRelativeAssetPath(rawAsset);
            if (!string.IsNullOrWhiteSpace(norm))
                uniqueAssets.Add(norm);
        }

        int totalSpecs = blockCount + linkCardCount + questionCount;
        int estimatedMinutes = totalSpecs == 0
            ? 0
            : Math.Max(1, (int)Math.Ceiling((wordCount / 200.0) + (questionCount * 0.5)));

        return new StudySessionCensus(
            ComponentCount: session.Components.Count,
            ArticleCount: articleCount,
            QuizCount: quizCount,
            BlockCount: blockCount,
            LinkCardCount: linkCardCount,
            QuestionCount: questionCount,
            TotalSpecs: totalSpecs,
            WordCount: wordCount,
            EstimatedReadingMinutes: estimatedMinutes,
            UniqueAssetCount: uniqueAssets.Count,
            HotspotCount: hotspotCount,
            RelabelBoxCount: relabelBoxCount,
            HasMath: hasMath,
            CountsByTopic: countsByTopic);
    }

    private static int CountWords(string text)
    {
        int words = 0;
        bool inWord = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]))
            {
                if (!inWord)
                {
                    words++;
                    inWord = true;
                }
            }
            else if (text[i] is not ('\'' or '-' or '_'))
            {
                inWord = false;
            }
        }
        return words;
    }

    private static bool ContainsMathDelimiters(string text)
    {
        if (text.Contains(@"\(", StringComparison.Ordinal) || text.Contains(@"\[", StringComparison.Ordinal))
            return true;

        int i = 0;
        while (i < text.Length)
        {
            if (PayloadRules.TrySkipInlineCodeSpan(text, i, out int afterCode))
            {
                i = afterCode;
                continue;
            }
            if (PayloadRules.TrySkipMathSpan(text, i, out _))
                return true;
            i++;
        }
        return false;
    }
}
