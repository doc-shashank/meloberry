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

    private readonly Dictionary<string, IMarkdownDirectiveParser> _byName;

    public MarkdownDirectiveParserRegistry(IEnumerable<IMarkdownDirectiveParser> parsers)
    {
        var list = parsers.ToList();
        All = list;
        _byName = new Dictionary<string, IMarkdownDirectiveParser>(StringComparer.OrdinalIgnoreCase);
        foreach (var parser in list)
            _byName[parser.CanonicalName] = parser;
    }

    public IReadOnlyList<IMarkdownDirectiveParser> All { get; }

    public bool TryGet(string? directiveName, out IMarkdownDirectiveParser parser)
    {
        if (string.IsNullOrWhiteSpace(directiveName))
        {
            parser = null!;
            return false;
        }
        return _byName.TryGetValue(directiveName.Trim(), out parser!);
    }
}
