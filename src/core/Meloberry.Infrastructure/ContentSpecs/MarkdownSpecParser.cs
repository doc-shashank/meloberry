using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using static Meloberry.Infrastructure.ContentSpecs.MarkdownDirectiveFrame;

namespace Meloberry.Infrastructure.ContentSpecs;

internal sealed record ParsedMarkdownDocument(
    string? Kind,
    string? Name,
    string? Description,
    string? Title,
    string? Ref,
    string? QuizType,
    Dictionary<string, string>? LayoutOverrides,
    IReadOnlyList<string>? Order,
    IReadOnlyList<DeclarativeArticleBlockSpec> Blocks,
    IReadOnlyList<JsonQuestionSpec> Questions,
    string? ExtractedHeading = null,
    IReadOnlyList<DeclarativeLinkCardSpec>? Links = null);

internal static partial class MarkdownSpecParser
{
    private static readonly HashSet<string> AllowedFrontmatterKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "kind", "title", "ref", "name", "description", "quizType", "layoutOverrides", "order"
    };

    private static readonly HashSet<string> QuizKindNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "quiz", "mcq", "flashcard", "mixed"
    };

    [GeneratedRegex(@"^#\s+(?<heading>.+?)\s*$", RegexOptions.Compiled)]
    private static partial Regex H1HeadingRegex();

    public static bool LooksLikeMarkdown(string rawText)
    {
        var trimmed = rawText.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.Length == 0)
            return false;
        char first = trimmed[0];
        if (first == '{')
            return false;
        if (first == '[')
            return LooksLikeMarkdownLinkStart(trimmed);
        if (first == '"')
            return !IsSingleJsonStringLiteral(trimmed);
        if (char.IsDigit(first) || (first == '-' && trimmed.Length > 1 && char.IsDigit(trimmed[1])))
            return !double.TryParse(trimmed.TrimEnd(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static bool LooksLikeMarkdownLinkStart(string trimmed)
    {
        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c is '\r' or '\n')
                return false;
            if (c == ']' && !Phase1PayloadRules.IsEscaped(trimmed, i))
                return i + 1 < trimmed.Length && trimmed[i + 1] == '(';
        }
        return false;
    }

    private static bool IsSingleJsonStringLiteral(string trimmed)
    {
        var s = trimmed.TrimEnd();
        if (s.Length < 2 || s[0] != '"' || s[^1] != '"')
            return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(s);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.String;
        }
        catch
        {
            return false;
        }
    }

    public static Result<DeclarativeApplySpec> ParseSingleFragment(
        string topic,
        string? subtype,
        string rawBody,
        string? imagePath = null,
        string? caption = null,
        string? alt = null)
    {
        if (string.IsNullOrWhiteSpace(topic))
            return new Error("Markdown.InvalidFragment", "Fragment topic cannot be empty.", ErrorType.Validation);

        var t = topic.Trim().ToLowerInvariant();
        var wrapped = MarkdownSmartWrapper.SmartWrapSingleFragment(t, subtype, rawBody, imagePath, caption, alt, out _);
        bool isArticleBlock = t is "text" or "image" or "callout" or "table" or "diagram-explore" or "reveal" or "link";
        string docText;
        if (t == "link")
            docText = $"---\nkind: article\ntitle: \"Fragment\"\n---\n\nReference\n\n{wrapped}";
        else if (isArticleBlock)
            docText = $"---\nkind: article\ntitle: \"Fragment\"\n---\n\n{wrapped}";
        else
            docText = $"---\nkind: quiz\nquizType: mixed\ntitle: \"Fragment\"\n---\n\n{wrapped}";
        return ParseSingleSpec(docText, $"<fragment:{t}>");
    }

    public static Result<DeclarativeApplySpec> ParseSingleSpec(string rawMarkdown, string sourceLabel, string? filePath = null)
    {
        var parsedRes = ParseDocument(rawMarkdown, sourceLabel, isSessionManifest: false);
        if (!parsedRes.IsSuccess) return parsedRes.Error!;
        var doc = parsedRes.Value;

        var title = !string.IsNullOrWhiteSpace(doc.Title)
            ? doc.Title
            : doc.ExtractedHeading ?? ExtractFirstH1(doc.Blocks) ?? HumanizeFileStem(filePath);

        var assetBaseDir = filePath is null ? null : Path.GetDirectoryName(Path.GetFullPath(filePath));

        if (string.Equals(doc.Kind, "session", StringComparison.OrdinalIgnoreCase))
        {
            var comps = new List<DeclarativeComponentSpec>();
            bool hasArticleBody = doc.Blocks.Count > 0;
            bool hasQuizBody = doc.Questions.Count > 0;
            if (hasArticleBody && hasQuizBody)
                return new Error("Markdown.MixedContentNotAllowed", $"Markdown file '{sourceLabel}' mixes article blocks and quiz directives. Split them into separate component files.", ErrorType.Validation);

            if (hasArticleBody)
            {
                comps.Add(new DeclarativeComponentSpec("article", title, null, doc.Blocks, null, doc.LayoutOverrides, doc.Ref, assetBaseDir, doc.Links));
            }
            else if (hasQuizBody)
            {
                var qType = ResolveQuizType(doc.Kind, doc.QuizType);
                comps.Add(new DeclarativeComponentSpec("quiz", title, qType, null, doc.Questions, doc.LayoutOverrides, doc.Ref, assetBaseDir));
            }

            bool hasBody = hasArticleBody || hasQuizBody;
            return new DeclarativeApplySpec(
                "session",
                doc.Name ?? title,
                doc.Description,
                null,
                null,
                comps,
                null,
                null,
                hasBody ? null : doc.LayoutOverrides,
                assetBaseDir,
                Ref: hasBody ? null : doc.Ref,
                Order: doc.Order);
        }

        bool isExplicitQuiz = !string.IsNullOrWhiteSpace(doc.Kind) && QuizKindNames.Contains(doc.Kind);
        bool isExplicitArticle = string.Equals(doc.Kind, "article", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(doc.Kind) && !isExplicitArticle && !isExplicitQuiz)
        {
            return new Error("Markdown.InvalidFrontmatter", $"Unsupported Markdown frontmatter kind '{doc.Kind}' in '{sourceLabel}'. Use 'article', 'quiz' ('mcq'|'flashcard'|'mixed'), or 'session'.", ErrorType.Validation);
        }

        bool isQuizDoc = isExplicitQuiz || (string.IsNullOrWhiteSpace(doc.Kind) && doc.Questions.Count > 0 && doc.Blocks.Count == 0);
        if (isQuizDoc)
        {
            if (doc.Questions.Count == 0)
                return new Error("Markdown.EmptyBody", $"Markdown quiz '{sourceLabel}' has no question directives (use ':::mcq', ':::flashcard', ':::fill-blank', ':::assertion-reason', ':::spot-error', ':::diff', ':::mechanism', ':::relabel', ':::classify', ':::match', ':::numeric', or ':::case').", ErrorType.Validation);

            var effectiveQuizType = ResolveQuizType(doc.Kind, doc.QuizType);
            return new DeclarativeApplySpec(
                Kind: "quiz",
                Name: doc.Name ?? title,
                Description: doc.Description,
                Title: title,
                QuizType: effectiveQuizType,
                Components: null,
                Blocks: null,
                Questions: doc.Questions,
                LayoutOverrides: doc.LayoutOverrides,
                AssetBaseDirectory: assetBaseDir,
                Ref: doc.Ref,
                Order: doc.Order);
        }

        if (doc.Blocks.Count == 0)
            return new Error("Markdown.EmptyBody", $"Markdown article '{sourceLabel}' has no content blocks.", ErrorType.Validation);

        return new DeclarativeApplySpec(
            Kind: "article",
            Name: doc.Name,
            Description: doc.Description,
            Title: title,
            QuizType: null,
            Components: null,
            Blocks: doc.Blocks,
            Questions: null,
            LayoutOverrides: doc.LayoutOverrides,
            AssetBaseDirectory: assetBaseDir,
            Ref: doc.Ref,
            Order: doc.Order,
            Links: doc.Links);
    }

    public static Result<DeclarativeComponentSpec> ParseComponent(string rawMarkdown, string filePath)
    {
        var parsedRes = ParseDocument(rawMarkdown, filePath, isSessionManifest: false);
        if (!parsedRes.IsSuccess) return parsedRes.Error!;
        var doc = parsedRes.Value;

        bool isExplicitQuiz = !string.IsNullOrWhiteSpace(doc.Kind) && QuizKindNames.Contains(doc.Kind);
        bool isExplicitArticle = string.Equals(doc.Kind, "article", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(doc.Kind) && !isExplicitArticle && !isExplicitQuiz)
            return new Error("Markdown.InvalidFrontmatter", $"Component Markdown file '{Path.GetFileName(filePath)}' must have kind 'article' or 'quiz' ('mcq'|'flashcard'|'mixed'), or omit kind.", ErrorType.Validation);

        var title = !string.IsNullOrWhiteSpace(doc.Title)
            ? doc.Title
            : doc.ExtractedHeading ?? ExtractFirstH1(doc.Blocks) ?? HumanizeFileStem(filePath);
        var sourceDir = Path.GetDirectoryName(Path.GetFullPath(filePath));

        bool isQuizDoc = isExplicitQuiz || (string.IsNullOrWhiteSpace(doc.Kind) && doc.Questions.Count > 0 && doc.Blocks.Count == 0);
        if (isQuizDoc)
        {
            if (doc.Questions.Count == 0)
                return new Error("Markdown.EmptyBody", $"Markdown quiz '{Path.GetFileName(filePath)}' has no question directives.", ErrorType.Validation);

            return new DeclarativeComponentSpec(
                Kind: "quiz",
                Title: title,
                QuizType: ResolveQuizType(doc.Kind, doc.QuizType),
                Blocks: null,
                Questions: doc.Questions,
                LayoutOverrides: doc.LayoutOverrides,
                Ref: doc.Ref,
                SourceDirectory: sourceDir);
        }

        if (doc.Blocks.Count == 0)
            return new Error("Markdown.EmptyBody", $"Markdown article '{Path.GetFileName(filePath)}' has no content blocks.", ErrorType.Validation);

        return new DeclarativeComponentSpec(
            Kind: "article",
            Title: title,
            QuizType: null,
            Blocks: doc.Blocks,
            Questions: null,
            LayoutOverrides: doc.LayoutOverrides,
            Ref: doc.Ref,
            SourceDirectory: sourceDir,
            Links: doc.Links);
    }

    public static Result<ParsedMarkdownDocument> ParseDocument(string rawMarkdown, string sourceLabel, bool isSessionManifest)
    {
        var normalized = rawMarkdown.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        int bodyStartLine = 0;

        string? kind = null;
        string? name = null;
        string? description = null;
        string? title = null;
        string? refKey = null;
        string? quizType = null;
        Dictionary<string, string>? layoutOverrides = null;
        List<string>? order = null;

        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            int endIdx = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---")
                {
                    endIdx = i;
                    break;
                }
            }
            if (endIdx < 0)
                return new Error("Markdown.InvalidFrontmatter", $"Unclosed YAML frontmatter starting on line 1 of '{sourceLabel}'. Add closing '---'.", ErrorType.Validation, Path: "frontmatter:1");

            var fmRes = ParseFrontmatter(lines, 1, endIdx, sourceLabel,
                out kind, out name, out description, out title, out refKey, out quizType, out layoutOverrides, out order);
            if (!fmRes.IsSuccess) return fmRes.Error!;
            bodyStartLine = endIdx + 1;
        }

        if (isSessionManifest)
        {
            for (int i = bodyStartLine; i < lines.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i]))
                {
                    return new Error(
                        "Json.InvalidFieldForType",
                        $"Directory '_session.md' is a frontmatter-only session manifest and cannot contain article or quiz body content (line {i + 1} of '{sourceLabel}').",
                        ErrorType.Validation,
                        Path: $"markdown:{i + 1}");
                }
            }
            return new ParsedMarkdownDocument(kind, name, description, title, refKey, quizType, layoutOverrides, order, [], []);
        }

        var bodyRes = ParseBody(lines, bodyStartLine, sourceLabel, kind);
        if (!bodyRes.IsSuccess) return bodyRes.Error!;

        return new ParsedMarkdownDocument(
            kind, name, description, title, refKey, quizType, layoutOverrides, order,
            bodyRes.Value.Blocks, bodyRes.Value.Questions, bodyRes.Value.ExtractedHeading, bodyRes.Value.Links);
    }

    private static Result ParseFrontmatter(
        string[] lines,
        int startLineIdx,
        int endLineIdx,
        string sourceLabel,
        out string? kind,
        out string? name,
        out string? description,
        out string? title,
        out string? refKey,
        out string? quizType,
        out Dictionary<string, string>? layoutOverrides,
        out List<string>? order)
    {
        kind = null; name = null; description = null; title = null; refKey = null; quizType = null;
        layoutOverrides = null; order = null;
        string? currentSection = null;

        for (int i = startLineIdx; i < endLineIdx; i++)
        {
            int lineNum = i + 1;
            var rawLine = lines[i];
            if (string.IsNullOrWhiteSpace(rawLine) || rawLine.TrimStart().StartsWith('#'))
                continue;

            bool indented = rawLine.Length > 0 && (rawLine[0] == ' ' || rawLine[0] == '\t');
            var trimmed = rawLine.Trim();

            if (indented && string.Equals(currentSection, "layoutOverrides", StringComparison.OrdinalIgnoreCase))
            {
                int colon = trimmed.IndexOf(':');
                if (colon <= 0)
                    return new Error("Markdown.InvalidFrontmatter", $"Expected 'key: value' inside layoutOverrides at line {lineNum} of '{sourceLabel}'.", ErrorType.Validation, Path: $"frontmatter:{lineNum}");
                layoutOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                layoutOverrides[trimmed[..colon].Trim()] = UnquoteYamlScalar(trimmed[(colon + 1)..]);
                continue;
            }

            if ((indented || trimmed.StartsWith('-')) && string.Equals(currentSection, "order", StringComparison.OrdinalIgnoreCase) && trimmed.StartsWith('-'))
            {
                order ??= [];
                var item = UnquoteYamlScalar(trimmed[1..]);
                if (!string.IsNullOrWhiteSpace(item)) order.Add(item);
                continue;
            }

            currentSection = null;
            int sep = trimmed.IndexOf(':');
            if (sep <= 0)
                return new Error("Markdown.InvalidFrontmatter", $"Invalid YAML frontmatter syntax at line {lineNum} of '{sourceLabel}'.", ErrorType.Validation, Path: $"frontmatter:{lineNum}");

            var key = trimmed[..sep].Trim();
            var rawVal = trimmed[(sep + 1)..].Trim();

            if (!AllowedFrontmatterKeys.Contains(key))
            {
                var suggestion = TextSimilarity.FindClosest(key, AllowedFrontmatterKeys);
                return new Error(
                    "Markdown.InvalidFrontmatter",
                    $"Unknown frontmatter key '{key}' at line {lineNum} of '{sourceLabel}'. Allowed keys: kind, title, ref, name, description, quizType, layoutOverrides, order.",
                    ErrorType.Validation,
                    Path: $"frontmatter:{lineNum}",
                    Hint: suggestion is null ? null : $"Did you mean '{suggestion}'?");
            }

            if (string.Equals(key, "layoutOverrides", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(rawVal))
                {
                    currentSection = "layoutOverrides";
                    continue;
                }

                if (rawVal.StartsWith('{') && rawVal.EndsWith('}'))
                {
                    var inner = rawVal[1..^1].Trim();
                    if (!string.IsNullOrEmpty(inner))
                    {
                        layoutOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var part in SplitRespectingQuotes(inner, ','))
                        {
                            int colon = part.IndexOf(':');
                            if (colon <= 0)
                                return new Error("Markdown.InvalidFrontmatter", $"Expected 'key: value' inside inline layoutOverrides at line {lineNum} of '{sourceLabel}'.", ErrorType.Validation, Path: $"frontmatter:{lineNum}");
                            layoutOverrides[part[..colon].Trim()] = UnquoteYamlScalar(part[(colon + 1)..]);
                        }
                    }
                    continue;
                }

                return new Error(
                    "Markdown.InvalidFrontmatter",
                    $"Invalid 'layoutOverrides' value at line {lineNum} of '{sourceLabel}'. Use indented 'key: value' lines or inline '{{ key: value }}'.",
                    ErrorType.Validation,
                    Path: $"frontmatter:{lineNum}");
            }

            if (string.Equals(key, "order", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(rawVal))
                {
                    currentSection = "order";
                }
                else if (rawVal.StartsWith('[') && rawVal.EndsWith(']'))
                {
                    order ??= [];
                    foreach (var part in SplitRespectingQuotes(rawVal[1..^1], ','))
                    {
                        var val = UnquoteYamlScalar(part);
                        if (!string.IsNullOrWhiteSpace(val)) order.Add(val);
                    }
                }
                else
                {
                    return new Error(
                        "Markdown.InvalidFrontmatter",
                        $"Invalid 'order' value at line {lineNum} of '{sourceLabel}'. Use indented '- filename' lines or inline '[file1, file2]'.",
                        ErrorType.Validation,
                        Path: $"frontmatter:{lineNum}");
                }
                continue;
            }

            string scalar;
            if (rawVal is "|" or "|-")
            {
                int keyIndent = 0;
                while (keyIndent < rawLine.Length && rawLine[keyIndent] == ' ') keyIndent++;
                scalar = ReadYamlLiteralBlock(lines, ref i, endLineIdx, keyIndent);
            }
            else
            {
                scalar = UnquoteYamlScalar(rawVal);
            }
            switch (key.ToLowerInvariant())
            {
                case "kind": kind = scalar; break;
                case "title": title = scalar; break;
                case "ref": refKey = scalar; break;
                case "name": name = scalar; break;
                case "description": description = scalar; break;
                case "quiztype": quizType = scalar; break;
            }
        }

        return Result.Success();
    }

    private static Result<IReadOnlyList<JsonQuestionSpec>> ParseNestedQuizQuestions(string[] lines, string sourceLabel)
    {
        var res = ParseBody(lines, 0, sourceLabel, "quiz");
        return res.IsSuccess ? Result<IReadOnlyList<JsonQuestionSpec>>.Success(res.Value.Questions) : res.Error!;
    }

    private static Result<(IReadOnlyList<DeclarativeArticleBlockSpec> Blocks, IReadOnlyList<JsonQuestionSpec> Questions, string? ExtractedHeading, IReadOnlyList<DeclarativeLinkCardSpec>? Links)> ParseBody(
        string[] lines,
        int startLineIdx,
        string sourceLabel,
        string? frontmatterKind)
    {
        bool expectQuiz = !string.IsNullOrWhiteSpace(frontmatterKind) && QuizKindNames.Contains(frontmatterKind);
        bool expectArticle = string.Equals(frontmatterKind, "article", StringComparison.OrdinalIgnoreCase);

        var blocks = new List<DeclarativeArticleBlockSpec>();
        var questions = new List<JsonQuestionSpec>();
        var links = new List<DeclarativeLinkCardSpec>();
        var seenLinkIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var textBuffer = new StringBuilder();
        string? activeCodeFence = null;
        string? extractedHeading = null;

        void FlushText()
        {
            if (textBuffer.Length == 0) return;
            var content = textBuffer.ToString().Trim();
            textBuffer.Clear();
            if (!string.IsNullOrWhiteSpace(content))
                blocks.Add(new DeclarativeArticleBlockSpec("text", content, null));
        }

        for (int i = startLineIdx; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (activeCodeFence is null && MarkdownFenceHelper.TryOpenCodeFence(trimmed, out var fenceToken))
            {
                if (expectQuiz)
                    return new Error("Markdown.UnexpectedContentInQuiz", $"Unexpected code fence outside a question directive at line {i + 1} of '{sourceLabel}'.", ErrorType.Validation, Path: $"markdown:{i + 1}");

                activeCodeFence = fenceToken;
                textBuffer.AppendLine(line);
                continue;
            }

            if (activeCodeFence is not null)
            {
                textBuffer.AppendLine(line);
                if (MarkdownFenceHelper.IsCloseCodeFence(trimmed, activeCodeFence))
                    activeCodeFence = null;
                continue;
            }

            if (trimmed.StartsWith(":::", StringComparison.Ordinal) && trimmed != ":::")
            {
                int openLine = i + 1;
                var headerRes = ParseDirectiveHeader(trimmed, openLine, sourceLabel);
                if (!headerRes.IsSuccess) return headerRes.Error!;
                var (dirName, attrs, posArg) = headerRes.Value;

                if (!MarkdownDirectiveParserRegistry.Default.TryGet(dirName, out var parser))
                {
                    return new Error(
                        "Markdown.UnknownFence",
                        $"Unsupported fenced directive ':::{dirName}' at line {openLine} of '{sourceLabel}'. Supported fences: ':::callout', ':::pearl', ':::clinical', ':::warning', ':::table', ':::diagram-explore', ':::reveal', ':::link', ':::mcq', ':::flashcard', ':::fill-blank', ':::assertion-reason', ':::spot-error', ':::diff', ':::mechanism', ':::relabel', ':::case', ':::classify', ':::match', ':::numeric'.",
                        ErrorType.Validation,
                        Path: $"markdown:{openLine}",
                        Hint: "Use ':::callout', ':::table', ':::diagram-explore', ':::reveal', ':::link', ':::mcq', ':::flashcard', ':::fill-blank', ':::assertion-reason', ':::spot-error', ':::diff', ':::mechanism', ':::relabel', ':::case', ':::classify', ':::match', or ':::numeric'.");
                }

                bool isArticleDirective = parser.Category is MarkdownDirectiveCategory.ArticleBlock or MarkdownDirectiveCategory.LinkCard;
                if (isArticleDirective && expectQuiz)
                {
                    var label = parser.CanonicalName == "callout" ? "Callout directive" : "Article directive";
                    return new Error("Markdown.InvalidDirectiveForKind", $"{label} ':::{dirName}' at line {openLine} cannot be used inside a quiz Markdown file.", ErrorType.Validation, Path: $"markdown:{openLine}");
                }
                if (!isArticleDirective && expectArticle)
                {
                    return new Error("Markdown.InvalidDirectiveForKind", $"Quiz directive ':::{dirName}' at line {openLine} cannot be used inside an article Markdown file.", ErrorType.Validation, Path: $"markdown:{openLine}");
                }

                var parseCtx = new MarkdownDirectiveParseContext(openLine, sourceLabel, dirName, attrs, posArg, ParseNestedQuizQuestions);
                var parsedDirRes = parser.Parse(lines, ref i, parseCtx);
                if (!parsedDirRes.IsSuccess) return parsedDirRes.Error!;

                var result = parsedDirRes.Value;
                if (result.Block is not null)
                {
                    FlushText();
                    blocks.Add(result.Block);
                }
                else if (result.Question is not null)
                {
                    FlushText();
                    questions.Add(result.Question);
                }
                else if (result.Link is not null)
                {
                    if (!seenLinkIds.Add(result.Link.Id))
                        return new Error("Markdown.DuplicateLinkId", $"Duplicate link card id '{result.Link.Id}' at line {openLine} of '{sourceLabel}'.", ErrorType.Conflict, Path: $"markdown:{openLine}");

                    FlushText();
                    links.Add(result.Link);
                }
                continue;
            }

            if (expectQuiz)
            {
                if (string.IsNullOrWhiteSpace(trimmed))
                    continue;

                if (extractedHeading is null && questions.Count == 0)
                {
                    var h1 = H1HeadingRegex().Match(trimmed);
                    if (h1.Success)
                    {
                        extractedHeading = h1.Groups["heading"].Value.Trim();
                        continue;
                    }
                }

                var hint = trimmed.Equals(":::", StringComparison.Ordinal)
                    ? "Sub-sections (':::explanation', ':::front', ':::back', ':::footnote', ':::layout') are inline dividers and do not take their own closing ':::'. Close the parent directive once with a single ':::'."
                    : null;

                return new Error(
                    "Markdown.UnexpectedContentInQuiz",
                    $"Unexpected text outside a question directive at line {i + 1} of '{sourceLabel}'. Wrap quiz items in ':::mcq', ':::flashcard', ':::fill-blank', ':::assertion-reason', ':::spot-error', ':::diff', ':::mechanism', ':::relabel', ':::case', ':::classify', ':::match', or ':::numeric'.",
                    ErrorType.Validation,
                    Path: $"markdown:{i + 1}",
                    Hint: hint);
            }

            // Standalone Markdown image: ![alt](path "caption") or ![alt](<path with spaces> "caption")
            if (TryParseStandaloneImage(trimmed, out var alt, out var path, out var caption))
            {
                FlushText();
                blocks.Add(new DeclarativeArticleBlockSpec(
                    "image",
                    null,
                    path,
                    Caption: string.IsNullOrWhiteSpace(caption) ? null : caption,
                    Alt: string.IsNullOrWhiteSpace(alt) ? null : alt));
                continue;
            }

            textBuffer.AppendLine(line);
        }

        FlushText();

        if (blocks.Count > 0 && questions.Count > 0)
        {
            if (blocks.Count == 1 && blocks[0].Kind == "text" && !string.IsNullOrWhiteSpace(blocks[0].Text) && !blocks[0].Text!.Contains('\n'))
            {
                var h1 = H1HeadingRegex().Match(blocks[0].Text!.Trim());
                if (h1.Success)
                {
                    extractedHeading ??= h1.Groups["heading"].Value.Trim();
                    blocks.Clear();
                }
            }

            if (blocks.Count > 0)
            {
                return new Error(
                    "Markdown.MixedContentNotAllowed",
                    $"Markdown file '{sourceLabel}' mixes article content with quiz directives (':::mcq' / ':::flashcard' / ':::fill-blank' / ':::assertion-reason' / ':::spot-error' / ':::diff' / ':::mechanism' / ':::relabel' / ':::case' / ':::classify' / ':::match' / ':::numeric'). Split articles and quizzes into separate files.",
                    ErrorType.Validation);
            }
        }

        return (blocks, questions, extractedHeading, links.Count > 0 ? links : null);
    }

    private static string ResolveQuizType(string? frontmatterKind, string? frontmatterQuizType)
    {
        if (!string.IsNullOrWhiteSpace(frontmatterQuizType))
            return frontmatterQuizType.Trim().ToLowerInvariant();
        var k = frontmatterKind?.Trim().ToLowerInvariant();
        if (k is "mcq" or "flashcard" or "mixed")
            return k;
        return "mixed";
    }

    private static string? ExtractFirstH1(IReadOnlyList<DeclarativeArticleBlockSpec> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.Kind != "text" || string.IsNullOrWhiteSpace(b.Text)) continue;
            string? activeFence = null;
            foreach (var line in b.Text.Replace("\r\n", "\n").Split('\n'))
            {
                var trimmed = line.Trim();
                if (activeFence is null && MarkdownFenceHelper.TryOpenCodeFence(trimmed, out var token))
                {
                    activeFence = token;
                    continue;
                }
                if (activeFence is not null)
                {
                    if (MarkdownFenceHelper.IsCloseCodeFence(trimmed, activeFence))
                        activeFence = null;
                    continue;
                }
                var m = H1HeadingRegex().Match(trimmed);
                if (m.Success) return m.Groups["heading"].Value.Trim();
            }
        }
        return null;
    }

    internal static string? HumanizeFileStem(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        var stem = Path.GetFileNameWithoutExtension(filePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(stem)) return null;
        var parts = stem.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && int.TryParse(parts[0], out _))
            parts = parts[1..];
        var joined = string.Join(' ', parts);
        return string.IsNullOrWhiteSpace(joined)
            ? stem
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(joined.ToLowerInvariant());
    }
}
