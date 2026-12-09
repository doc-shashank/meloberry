namespace Meloberry.Domain.ContentSpecs;

/// <summary>
/// Canonical catalog of Meloberry's 19 content topics and shared relative asset path normalization.
/// </summary>
public static class ContentTopicCatalog
{
    public static readonly IReadOnlyList<string> ArticleTopics =
        ["text", "image", "callout", "table", "diagram-explore", "reveal", "link"];

    public static readonly IReadOnlyList<string> ArticleBlockTopics =
        ["text", "image", "callout", "table", "diagram-explore", "reveal"];

    public static readonly IReadOnlyList<string> QuizTopics =
    [
        "mcq", "flashcard", "fill-blank", "assertion-reason",
        "spot-error", "diff", "mechanism", "relabel",
        "classify", "match", "numeric", "case"
    ];

    public static readonly IReadOnlyList<string> AllTopics = [.. ArticleTopics, .. QuizTopics];

    public static readonly IReadOnlySet<string> ArticleTopicSet = new HashSet<string>(ArticleTopics, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ArticleBlockTopicSet = new(ArticleBlockTopics, StringComparer.OrdinalIgnoreCase);
    public static readonly IReadOnlySet<string> QuizTopicSet = new HashSet<string>(QuizTopics, StringComparer.OrdinalIgnoreCase);

    public static bool IsArticleTopic(string? topic) =>
        !string.IsNullOrWhiteSpace(topic) && ArticleTopicSet.Contains(topic.Trim());

    public static bool IsArticleBlockTopic(string? topic) =>
        !string.IsNullOrWhiteSpace(topic) && ArticleBlockTopicSet.Contains(topic.Trim());

    public static bool IsQuizTopic(string? topic) =>
        !string.IsNullOrWhiteSpace(topic) && QuizTopicSet.Contains(topic.Trim());

    public static string? NormalizeRelativeAssetPath(string? rawPath) =>
        Meloberry.Domain.Kernel.PathConfinement.NormalizeRelativeAssetPath(rawPath);
}
