using Meloberry.Infrastructure.ContentSpecs.Directives;

namespace Meloberry.Infrastructure.ContentSpecs;

internal sealed class MarkdownDirectiveParserRegistry
{
    public static MarkdownDirectiveParserRegistry Default { get; } = new(
    [
        CalloutDirectiveParser.Instance,
        TableDirectiveParser.Instance,
        DiagramExploreDirectiveParser.Instance,
        RevealDirectiveParser.Instance,
        LinkDirectiveParser.Instance,
        McqDirectiveParser.Instance,
        FlashcardDirectiveParser.Instance,
        FillBlankDirectiveParser.Instance,
        AssertionReasonDirectiveParser.Instance,
        SpotErrorDirectiveParser.Instance,
        DiffDirectiveParser.Instance,
        MechanismDirectiveParser.Instance,
        RelabelDirectiveParser.Instance,
        ClassifyDirectiveParser.Instance,
        MatchDirectiveParser.Instance,
        NumericDirectiveParser.Instance,
        CaseDirectiveParser.Instance
    ]);

    private readonly Dictionary<string, IMarkdownDirectiveParser> _byAlias;

    public MarkdownDirectiveParserRegistry(IEnumerable<IMarkdownDirectiveParser> parsers)
    {
        var list = parsers.ToList();
        All = list;
        _byAlias = new Dictionary<string, IMarkdownDirectiveParser>(StringComparer.OrdinalIgnoreCase);
        foreach (var parser in list)
        {
            foreach (var alias in parser.Aliases)
                _byAlias[alias] = parser;
        }
    }

    public IReadOnlyList<IMarkdownDirectiveParser> All { get; }

    public bool TryGet(string? directiveName, out IMarkdownDirectiveParser parser)
    {
        if (string.IsNullOrWhiteSpace(directiveName))
        {
            parser = null!;
            return false;
        }
        return _byAlias.TryGetValue(directiveName.Trim(), out parser!);
    }
}
