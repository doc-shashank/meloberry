using System.Text.Json;
using Meloberry.Application.ContentSpecs;

namespace Meloberry.Infrastructure.ContentSpecs.Parsers;

internal sealed record ArticleSpecParseContext(
    JsonElement? Data,
    string? LoadedBody,
    string? RefKey,
    string SpecPath,
    string DataPath,
    string CompId,
    string SpecId,
    List<DeclarativeArticleBlockSpec> Blocks,
    List<DeclarativeLinkCardSpec> Links,
    List<SessionIrValidationIssue> Issues);

internal sealed record QuizSpecParseContext(
    JsonElement Data,
    string? LoadedBody,
    string? RefKey,
    Dictionary<string, string>? LayoutOverrides,
    string SpecPath,
    string DataPath,
    string CompId,
    string SpecId,
    int CaseDepth,
    List<JsonQuestionSpec> Questions,
    List<SessionIrValidationIssue> Issues,
    SessionIrSpecParserRegistry Registry);

internal interface IArticleSpecIrParser
{
    string Topic { get; }
    void Parse(ArticleSpecParseContext ctx);
}

internal interface IQuizSpecIrParser
{
    string Topic { get; }
    void Parse(QuizSpecParseContext ctx);
}

internal sealed class SessionIrSpecParserRegistry
{
    public static SessionIrSpecParserRegistry Default { get; } = new(
        [
            TextSpecIrParser.Instance,
            ImageSpecIrParser.Instance,
            CalloutSpecIrParser.Instance,
            TableSpecIrParser.Instance,
            DiagramExploreSpecIrParser.Instance,
            RevealSpecIrParser.Instance,
            LinkSpecIrParser.Instance
        ],
        [
            McqSpecIrParser.Instance,
            FlashcardSpecIrParser.Instance,
            FillBlankSpecIrParser.Instance,
            AssertionReasonSpecIrParser.Instance,
            SpotErrorSpecIrParser.Instance,
            DiffSpecIrParser.Instance,
            MechanismSpecIrParser.Instance,
            RelabelSpecIrParser.Instance,
            ClassifySpecIrParser.Instance,
            MatchSpecIrParser.Instance,
            NumericSpecIrParser.Instance,
            CaseSpecIrParser.Instance
        ]);

    private readonly Dictionary<string, IArticleSpecIrParser> _articleByTopic;
    private readonly Dictionary<string, IQuizSpecIrParser> _quizByTopic;

    public SessionIrSpecParserRegistry(
        IEnumerable<IArticleSpecIrParser> articleParsers,
        IEnumerable<IQuizSpecIrParser> quizParsers)
    {
        var articles = articleParsers.ToList();
        var quizzes = quizParsers.ToList();
        ArticleParsers = articles;
        QuizParsers = quizzes;
        _articleByTopic = articles.ToDictionary(p => p.Topic, StringComparer.OrdinalIgnoreCase);
        _quizByTopic = quizzes.ToDictionary(p => p.Topic, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IArticleSpecIrParser> ArticleParsers { get; }
    public IReadOnlyList<IQuizSpecIrParser> QuizParsers { get; }

    public bool TryGetArticleParser(string topic, out IArticleSpecIrParser parser) =>
        _articleByTopic.TryGetValue(topic, out parser!);

    public bool TryGetQuizParser(string topic, out IQuizSpecIrParser parser) =>
        _quizByTopic.TryGetValue(topic, out parser!);
}
