using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;

namespace Meloberry.Domain.ContentSpecs;

/// <summary>Collects all referenced relative asset paths across a session or standalone quiz via <see cref="DomainContentSpecRegistry"/> and Markdown prose scanning.</summary>
public static class WorkspaceAssetCollector
{
    public static List<string> CollectSessionAssets(StudySession session)
    {
        var assets = new List<string>();
        foreach (var comp in session.Components)
        {
            if (comp.SupportsArticleBlocks)
            {
                foreach (var b in comp.ArticleBlocks)
                {
                    if (DomainContentSpecRegistry.TryGetByBlockKind(b.Kind, out var descriptor))
                        descriptor.CollectBlockAssets(b, assets);
                    CollectMarkdownBlockAssets(b, assets);
                }
                foreach (var l in comp.LinkCards)
                {
                    if (!string.IsNullOrWhiteSpace(l.ImagePath))
                        assets.Add(l.ImagePath);
                    MarkdownAssetReferenceExtractor.ExtractAssetPaths(l.Text, assets);
                }
            }
            if (comp.SupportsQuestions && comp.Quiz is not null)
            {
                assets.AddRange(CollectQuizAssets(comp.Quiz));
            }
        }
        return assets;
    }

    public static List<string> CollectQuizAssets(Quiz quiz)
    {
        var assets = new List<string>();
        foreach (var q in quiz.Questions)
            CollectQuestionAssets(q, assets);
        return assets;
    }

    public static void CollectQuestionAssets(Question q, List<string> assets)
    {
        if (DomainContentSpecRegistry.TryGetByQuestionType(q.Type, out var descriptor))
            descriptor.CollectQuestionAssets(q, assets);
        CollectMarkdownQuestionAssets(q, assets);
    }

    public static void CollectMarkdownBlockAssets(ArticleBlock block, List<string> assets)
    {
        MarkdownAssetReferenceExtractor.ExtractAssetPaths(block.TextContent, assets);
        MarkdownAssetReferenceExtractor.ExtractAssetPaths(block.Caption, assets);
        MarkdownAssetReferenceExtractor.ExtractAssetPathsFromJsonText(block.PayloadJson, assets);
    }

    public static void CollectMarkdownQuestionAssets(Question question, List<string> assets)
    {
        switch (question)
        {
            case McqQuestion mcq:
                MarkdownAssetReferenceExtractor.ExtractAssetPaths(mcq.Text, assets);
                MarkdownAssetReferenceExtractor.ExtractAssetPaths(mcq.Explanation, assets);
                foreach (var opt in mcq.Options)
                {
                    MarkdownAssetReferenceExtractor.ExtractAssetPaths(opt.Text, assets);
                    MarkdownAssetReferenceExtractor.ExtractAssetPaths(opt.Explanation, assets);
                }
                break;

            case FlashcardQuestion fc:
                MarkdownAssetReferenceExtractor.ExtractAssetPaths(fc.Front.Text, assets);
                MarkdownAssetReferenceExtractor.ExtractAssetPaths(fc.Back.Text, assets);
                break;

            default:
                MarkdownAssetReferenceExtractor.ExtractAssetPathsFromJsonText(question.PayloadJson, assets);
                break;
        }
    }
}
