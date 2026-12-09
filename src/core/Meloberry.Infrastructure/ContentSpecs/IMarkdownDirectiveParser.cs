using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.ContentSpecs;

internal enum MarkdownDirectiveCategory
{
    ArticleBlock,
    Question,
    LinkCard
}

internal sealed record MarkdownDirectiveResult(
    DeclarativeArticleBlockSpec? Block = null,
    JsonQuestionSpec? Question = null,
    DeclarativeLinkCardSpec? Link = null);

internal sealed class MarkdownDirectiveParseContext(
    int openLine,
    string sourceLabel,
    string rawDirectiveName,
    Dictionary<string, string> attrs,
    string? positionalArg,
    Func<string[], string, Result<IReadOnlyList<JsonQuestionSpec>>> parseNestedQuizQuestions)
{
    public int OpenLine { get; } = openLine;
    public string SourceLabel { get; } = sourceLabel;
    public string RawDirectiveName { get; } = rawDirectiveName;
    public Dictionary<string, string> Attrs { get; } = attrs;
    public string? PositionalArg { get; } = positionalArg;

    public Result<IReadOnlyList<JsonQuestionSpec>> ParseNestedQuizQuestions(string[] lines, string nestedSourceLabel) =>
        parseNestedQuizQuestions(lines, nestedSourceLabel);
}

internal interface IMarkdownDirectiveParser
{
    string CanonicalName { get; }
    IReadOnlyList<string> Aliases { get; }
    MarkdownDirectiveCategory Category { get; }

    Result<MarkdownDirectiveResult> Parse(string[] lines, ref int lineIdx, MarkdownDirectiveParseContext context);
}

internal abstract class StandardMarkdownDirectiveParser : IMarkdownDirectiveParser
{
    public abstract string CanonicalName { get; }
    public virtual IReadOnlyList<string> Aliases => [CanonicalName];
    public abstract MarkdownDirectiveCategory Category { get; }

    protected virtual string PositionalArgHint => string.Empty;
    protected abstract HashSet<string> AllowedAttrs { get; }
    protected abstract HashSet<string> AllowedSubSections { get; }

    protected abstract Result<MarkdownDirectiveResult> ParseBody(
        int openLine,
        string sourceLabel,
        Dictionary<string, string> attrs,
        ParsedDirectiveBody body);

    public Result<MarkdownDirectiveResult> Parse(string[] lines, ref int lineIdx, MarkdownDirectiveParseContext ctx)
    {
        if (!string.IsNullOrWhiteSpace(ctx.PositionalArg))
        {
            return new Error(
                "Markdown.InvalidDirectiveAttr",
                $"Directive ':::{CanonicalName}' at line {ctx.OpenLine} does not accept positional arguments.{PositionalArgHint}",
                ErrorType.Validation,
                Path: $"markdown:{ctx.OpenLine}");
        }

        var attrCheck = MarkdownDirectiveFrame.ValidateDirectiveAttributes(ctx.Attrs, AllowedAttrs, CanonicalName, ctx.OpenLine, ctx.SourceLabel);
        if (!attrCheck.IsSuccess) return attrCheck.Error!;

        var bodyRes = MarkdownDirectiveFrame.ReadDirectiveBody(lines, ref lineIdx, ctx.OpenLine, ctx.SourceLabel, CanonicalName, AllowedSubSections);
        if (!bodyRes.IsSuccess) return bodyRes.Error!;

        return ParseBody(ctx.OpenLine, ctx.SourceLabel, ctx.Attrs, bodyRes.Value);
    }
}
