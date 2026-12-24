using Meloberry.Domain.ContentSpecs.Ir;

namespace Meloberry.Domain.ContentSpecs;

/// <summary>Collects all referenced relative asset paths across a session or standalone quiz via <see cref="DomainContentSpecRegistry"/>.</summary>
public static class WorkspaceAssetCollector
{
    public static List<string> CollectSessionAssets(StudySession session)
    {
        var assets = new List<string>();
        foreach (var comp in session.Components)
        {
            if (comp.Kind == ComponentKind.Article)
            {
                foreach (var b in comp.ArticleBlocks)
                {
                    if (DomainContentSpecRegistry.TryGetByBlockKind(b.Kind, out var descriptor))
                        descriptor.CollectBlockAssets(b, assets);
                }
                foreach (var l in comp.LinkCards)
                {
                    if (!string.IsNullOrWhiteSpace(l.ImagePath))
                        assets.Add(l.ImagePath);
                }
            }
            else if (comp.Quiz is not null)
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
    }
}
