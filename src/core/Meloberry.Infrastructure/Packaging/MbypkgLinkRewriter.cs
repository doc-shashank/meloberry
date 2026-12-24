using System.Text.RegularExpressions;
using Meloberry.Domain.ContentSpecs.Payloads;

namespace Meloberry.Infrastructure.Packaging;

internal static partial class MbypkgLinkRewriter
{
    [GeneratedRegex(@"(?<prefix>mby://session/)(?<id>[A-Za-z0-9_\-]+)(?<suffix>(?=[/?#""'\)\]\s>]|$))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SessionLinkRegex();

    [GeneratedRegex(@"(?<prefix>\.\./)(?<id>[A-Za-z0-9_\-]+)(?<suffix>_web/)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SessionHrefDirRegex();

    public static SessionPackageDto RewriteSessionDto(
        SessionPackageDto dto,
        string newSessionId,
        IReadOnlyDictionary<string, string> sessionIdRemap)
    {
        if (sessionIdRemap.Count == 0 && string.Equals(dto.Id, newSessionId, StringComparison.Ordinal))
            return dto;

        return dto with
        {
            Id = newSessionId,
            Description = RewriteText(dto.Description, sessionIdRemap),
            Components = (dto.Components ?? []).Select(c => RewriteComponent(c, sessionIdRemap)).ToList()
        };
    }

    private static ComponentPackageDto RewriteComponent(
        ComponentPackageDto comp,
        IReadOnlyDictionary<string, string> remap) =>
        comp with
        {
            Title = RewriteText(comp.Title, remap),
            ArticleBlocks = (comp.ArticleBlocks ?? []).Select(b => RewriteBlock(b, remap)).ToList(),
            Links = comp.Links?.Select(lc => lc with
            {
                Title = RewriteText(lc.Title, remap),
                Text = RewriteText(lc.Text, remap)
            }).ToList(),
            Quiz = comp.Quiz is null ? null : RewriteQuiz(comp.Quiz, remap)
        };

    private static ArticleBlockPackageDto RewriteBlock(
        ArticleBlockPackageDto block,
        IReadOnlyDictionary<string, string> remap) =>
        block with
        {
            TextContent = RewriteText(block.TextContent, remap),
            Caption = RewriteText(block.Caption, remap),
            Title = RewriteText(block.Title, remap),
            PayloadJson = RewriteText(block.PayloadJson, remap)
        };

    private static QuizPackageDto RewriteQuiz(
        QuizPackageDto quiz,
        IReadOnlyDictionary<string, string> remap) =>
        quiz with
        {
            Name = RewriteText(quiz.Name, remap),
            Description = RewriteText(quiz.Description, remap),
            Questions = (quiz.Questions ?? []).Select(q => RewriteQuestion(q, remap)).ToList()
        };

    private static QuestionPackageDto RewriteQuestion(
        QuestionPackageDto question,
        IReadOnlyDictionary<string, string> remap) =>
        question with
        {
            PromptText = RewriteText(question.PromptText, remap),
            Explanation = RewriteText(question.Explanation, remap),
            PayloadJson = RewriteText(question.PayloadJson, remap),
            Options = (question.Options ?? []).Select(o => o with { Text = RewriteText(o.Text, remap) }).ToList(),
            Front = question.Front is null ? null : question.Front with { Text = RewriteText(question.Front.Text, remap) },
            Back = question.Back is null ? null : question.Back with { Text = RewriteText(question.Back.Text, remap) }
        };

    internal static string? RewriteText(string? input, IReadOnlyDictionary<string, string> remap)
    {
        if (string.IsNullOrEmpty(input) || remap.Count == 0)
            return input;

        var rewritten = SessionLinkRegex().Replace(input, match =>
        {
            var oldId = match.Groups["id"].Value;
            return remap.TryGetValue(oldId, out var newId)
                ? $"{match.Groups["prefix"].Value}{newId}{match.Groups["suffix"].Value}"
                : match.Value;
        });

        rewritten = SessionHrefDirRegex().Replace(rewritten, match =>
        {
            var oldId = match.Groups["id"].Value;
            return remap.TryGetValue(oldId, out var newId)
                ? $"{match.Groups["prefix"].Value}{newId}{match.Groups["suffix"].Value}"
                : match.Value;
        });

        return rewritten;
    }
}
