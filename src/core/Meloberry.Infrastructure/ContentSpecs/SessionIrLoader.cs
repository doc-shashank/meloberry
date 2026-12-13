using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Infrastructure.ContentSpecs;

/// <summary>
/// Single strict JSON Session IR loader (<c>schemaVersion: "0.0"</c>) with plain Markdown
/// <c>bodyFile</c> support, disallowed unmapped properties, and multi-error JSON path reporting.
/// </summary>
public sealed class SessionIrLoader : ISessionIrLoader
{
    private static readonly JsonDocumentOptions StrictJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    private static readonly HashSet<string> RootKeys = new(StringComparer.Ordinal)
        { "schemaVersion", "title", "description", "components" };
    private static readonly HashSet<string> ComponentKeys = new(StringComparer.Ordinal)
        { "id", "kind", "title", "quizType", "layoutOverrides", "specs" };
    private static readonly HashSet<string> SpecKeys = new(StringComparer.Ordinal)
        { "id", "topic", "subtype", "notes", "bodyFile", "data", "layoutOverrides" };

    private static readonly HashSet<string> TextDataKeys = new(StringComparer.Ordinal) { "text" };
    private static readonly HashSet<string> ImageDataKeys = new(StringComparer.Ordinal) { "imagePath", "caption", "alt" };
    private static readonly HashSet<string> CalloutDataKeys = new(StringComparer.Ordinal) { "tone", "title", "text" };
    private static readonly HashSet<string> TableDataKeys = new(StringComparer.Ordinal)
        { "title", "caption", "stickyFirstCol", "hideableCols", "headers", "alignments", "rows", "footnote" };
    private static readonly HashSet<string> DiagramDataKeys = new(StringComparer.Ordinal)
        { "imagePath", "title", "caption", "alt", "masksPath", "hotspots" };
    private static readonly HashSet<string> HotspotKeys = new(StringComparer.Ordinal) { "label", "note", "rect" };
    private static readonly HashSet<string> RevealDataKeys = new(StringComparer.Ordinal) { "title", "showFirst", "steps" };
    private static readonly HashSet<string> RevealStepKeys = new(StringComparer.Ordinal) { "heading", "body" };
    private static readonly HashSet<string> LinkDataKeys = new(StringComparer.Ordinal) { "id", "title", "text", "imagePath" };

    private static readonly HashSet<string> McqDataKeys = new(StringComparer.Ordinal)
        { "text", "imagePath", "isMultiCorrect", "maxOptions", "options", "explanation" };
    private static readonly HashSet<string> McqOptionKeys = new(StringComparer.Ordinal)
        { "index", "text", "imagePath", "isCorrect" };
    private static readonly HashSet<string> FlashcardDataKeys = new(StringComparer.Ordinal) { "front", "back" };
    private static readonly HashSet<string> FlashcardSideKeys = new(StringComparer.Ordinal) { "text", "imagePath", "position" };
    private static readonly HashSet<string> FillBlankDataKeys = new(StringComparer.Ordinal)
        { "text", "fuzzy", "caseSensitive", "placeholder", "explanation" };
    private static readonly HashSet<string> AssertionReasonDataKeys = new(StringComparer.Ordinal)
        { "assertion", "reason", "answer", "scheme", "explanation" };
    private static readonly HashSet<string> SpotErrorDataKeys = new(StringComparer.Ordinal)
        { "text", "imagePath", "requireFix", "allowNoError", "noError", "explanation" };
    private static readonly HashSet<string> DiffDataKeys = new(StringComparer.Ordinal)
        { "mode", "title", "bank", "fuzzy", "caseSensitive", "allowNoError", "placeholder", "headers", "alignments", "rows", "explanation" };
    private static readonly HashSet<string> MechanismDataKeys = new(StringComparer.Ordinal)
        { "title", "steps", "explanation" };
    private static readonly HashSet<string> MechanismStepKeys = new(StringComparer.Ordinal)
        { "stepId", "orderGroup", "text", "isDistractor" };
    private static readonly HashSet<string> RelabelDataKeys = new(StringComparer.Ordinal)
        { "imagePath", "prompt", "mode", "style", "masksPath", "include", "boxes", "distractors", "fuzzy", "caseSensitive", "explanation" };
    private static readonly HashSet<string> RelabelBoxKeys = new(StringComparer.Ordinal)
        { "label", "aliases", "rect" };
    private static readonly HashSet<string> ClassifyDataKeys = new(StringComparer.Ordinal)
        { "title", "buckets", "items", "explanation" };
    private static readonly HashSet<string> ClassifyItemKeys = new(StringComparer.Ordinal) { "bucket", "text" };
    private static readonly HashSet<string> MatchDataKeys = new(StringComparer.Ordinal)
        { "title", "pairs", "distractors", "explanation" };
    private static readonly HashSet<string> MatchPairKeys = new(StringComparer.Ordinal) { "left", "right" };
    private static readonly HashSet<string> NumericDataKeys = new(StringComparer.Ordinal)
        { "prompt", "answer", "tolerance", "toleranceMode", "unit", "placeholder", "imagePath", "explanation" };
    private static readonly HashSet<string> CaseDataKeys = new(StringComparer.Ordinal)
        { "title", "stem", "imagePath", "caption", "questions", "explanation" };
    private static readonly HashSet<string> CaseSubKeys = new(StringComparer.Ordinal) { "topic", "data" };

    public async Task<SessionIrLoadResult> LoadFileAsync(
        string sessionJsonPath,
        string? workspaceDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var issues = new List<SessionIrValidationIssue>();
        if (string.IsNullOrWhiteSpace(sessionJsonPath))
        {
            issues.Add(new("$", "Json.FileNotFound", "Session IR file path cannot be empty."));
            return new(null, null, issues);
        }

        var fullPath = Path.GetFullPath(sessionJsonPath.Trim());
        if (Directory.Exists(fullPath))
        {
            issues.Add(new("$", "Json.InvalidSpec", $"Expected a canonical Session IR JSON file (e.g. './session.json'), but got directory '{sessionJsonPath}'."));
            return new(null, null, issues);
        }

        if (!File.Exists(fullPath))
        {
            issues.Add(new("$", "Json.FileNotFound", $"Session IR file '{sessionJsonPath}' was not found."));
            return new(null, null, issues);
        }

        var rawJson = await File.ReadAllTextAsync(fullPath, cancellationToken);
        var baseDir = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var effectiveWs = string.IsNullOrWhiteSpace(workspaceDirectory)
            ? baseDir
            : Path.GetFullPath(workspaceDirectory);
        return await ParseCoreAsync(rawJson, baseDir, effectiveWs, cancellationToken);
    }

    public async Task<SessionIrLoadResult> LoadJsonAsync(
        string rawJson,
        string baseDirectory,
        string sourceLabel = "<json>",
        CancellationToken cancellationToken = default)
    {
        var baseDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(baseDirectory);

        return await ParseCoreAsync(rawJson, baseDir, baseDir, cancellationToken);
    }

    public async Task<Result<DeclarativeApplySpec>> ParseSpecDataAsync(
        string topic,
        JsonElement? data,
        string? bodyFile = null,
        string? baseDirectory = null,
        string? refKey = null,
        Dictionary<string, string>? layoutOverrides = null,
        CancellationToken cancellationToken = default)
    {
        var normTopic = (topic ?? string.Empty).Trim().ToLowerInvariant();
        if (!ContentTopicCatalog.IsArticleTopic(normTopic) && !ContentTopicCatalog.IsQuizTopic(normTopic))
            return new Error("Json.InvalidSpec", $"Unknown spec topic '{topic}'.", ErrorType.Validation, Path: "$.topic");

        var baseDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(baseDirectory);

        var issues = new List<SessionIrValidationIssue>();
        if (ContentTopicCatalog.IsArticleTopic(normTopic))
        {
            var blocks = new List<DeclarativeArticleBlockSpec>();
            var links = new List<DeclarativeLinkCardSpec>();
            await ParseArticleSpecAsync(normTopic, data, bodyFile, baseDir, refKey, "$", "$", refKey ?? normTopic, blocks, links, issues, cancellationToken);
            if (issues.Count > 0)
                return BuildAggregateError(issues);

            return new DeclarativeApplySpec(
                Kind: "session",
                Title: null,
                Description: null,
                QuizType: null,
                Components: null,
                Blocks: blocks.Count > 0 ? blocks : null,
                Questions: null,
                LayoutOverrides: null,
                AssetBaseDirectory: baseDir,
                Ref: null,
                Links: links.Count > 0 ? links : null);
        }
        else
        {
            var questions = new List<JsonQuestionSpec>();
            await ParseQuizSpecAsync(normTopic, data, bodyFile, baseDir, refKey, layoutOverrides, "$", "$", refKey ?? normTopic, 0, questions, issues, cancellationToken);
            if (issues.Count > 0)
                return BuildAggregateError(issues);

            return new DeclarativeApplySpec(
                Kind: "session",
                Title: null,
                Description: null,
                QuizType: null,
                Components: null,
                Blocks: null,
                Questions: questions.Count > 0 ? questions : null,
                LayoutOverrides: null,
                AssetBaseDirectory: baseDir);
        }
    }

    private async Task<SessionIrLoadResult> ParseCoreAsync(
        string rawJson,
        string baseDir,
        string? workspaceDirForDraft,
        CancellationToken ct)
    {
        var issues = new List<SessionIrValidationIssue>();
        var cleaned = (rawJson ?? string.Empty).TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            issues.Add(new("$", "Json.ParseError", "Session IR JSON cannot be empty."));
            return new(null, null, issues);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned, StrictJsonOptions);
        }
        catch (JsonException ex)
        {
            issues.Add(new(ex.Path ?? "$", "Json.ParseError", $"Invalid Session IR JSON: {ex.Message}",
                Hint: "Session IR must be strict JSON (no comments, no trailing commas)."));
            return new(null, null, issues);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                issues.Add(new("$", "Json.InvalidSpec", "Session IR root must be a JSON object."));
                return new(null, null, issues);
            }

            CheckAllowedKeys(root, "$", RootKeys, issues, null, null);

            var schemaVersion = GetRequiredString(root, "schemaVersion", "$", issues, null, null, "Session IR requires '\"schemaVersion\": \"0.0\"'.");
            if (schemaVersion is not null && !string.Equals(schemaVersion, "0.0", StringComparison.Ordinal))
                issues.Add(new("$.schemaVersion", "Json.UnsupportedSchemaVersion", $"Unsupported schemaVersion '{schemaVersion}'. Expected '0.0'."));

            var title = GetRequiredString(root, "title", "$", issues, null, null, "Session IR requires a non-empty 'title'.");
            var description = GetOptionalString(root, "description", "$", issues, null, null);

            if (!root.TryGetProperty("components", out var compsEl) || compsEl.ValueKind != JsonValueKind.Array)
            {
                issues.Add(new("$.components", "Json.InvalidSpec", "Session IR requires a 'components' array."));
                return new(null, null, issues);
            }

            var declComponents = new List<DeclarativeComponentSpec>();
            var docComponents = new List<SessionIrComponentDocument>();
            var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int cIdx = 0;
            foreach (var compEl in compsEl.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                var compPath = $"$.components[{cIdx}]";
                if (compEl.ValueKind != JsonValueKind.Object)
                {
                    issues.Add(new(compPath, "Json.InvalidSpec", "Component entry must be a JSON object."));
                    cIdx++;
                    continue;
                }

                CheckAllowedKeys(compEl, compPath, ComponentKeys, issues, null, null);

                var compIdRaw = GetOptionalString(compEl, "id", compPath, issues, null, null);
                var kindRaw = GetRequiredString(compEl, "kind", compPath, issues, compIdRaw, null, "Component requires explicit 'kind' ('article' or 'quiz').");
                var compTitle = GetRequiredString(compEl, "title", compPath, issues, compIdRaw, null, "Component requires a non-empty 'title'.");
                var quizTypeRaw = GetOptionalString(compEl, "quizType", compPath, issues, compIdRaw, null);
                var compLayoutOverrides = GetOptionalLayoutOverrides(compEl, "layoutOverrides", compPath, issues, compIdRaw, null);

                string? normalizedCompId = null;
                if (compIdRaw is not null)
                {
                    var refRes = RefKeyValidator.ValidateAndNormalize(compIdRaw);
                    if (!refRes.IsSuccess)
                        issues.Add(new($"{compPath}.id", refRes.Error!.Code, refRes.Error.Description, refRes.Error.Hint, compIdRaw, null));
                    else if (refRes.Value is not null)
                    {
                        normalizedCompId = refRes.Value;
                        if (!usedCompIds.Add(normalizedCompId))
                            issues.Add(new($"{compPath}.id", "Json.DuplicateId", $"Duplicate component id '{normalizedCompId}'.", null, normalizedCompId, null));
                    }
                }

                bool isArticle = string.Equals(kindRaw, "article", StringComparison.Ordinal);
                bool isQuiz = string.Equals(kindRaw, "quiz", StringComparison.Ordinal);
                if (kindRaw is not null && !isArticle && !isQuiz)
                    issues.Add(new($"{compPath}.kind", "Json.InvalidSpec", $"Invalid component kind '{kindRaw}'. Expected 'article' or 'quiz'.", null, normalizedCompId, null));

                if (isArticle && quizTypeRaw is not null)
                    issues.Add(new($"{compPath}.quizType", "Json.InvalidFieldForType", "Article component cannot specify 'quizType'.", null, normalizedCompId, null));
                if (isQuiz && quizTypeRaw is not null && quizTypeRaw is not ("mcq" or "flashcard" or "mixed"))
                    issues.Add(new($"{compPath}.quizType", "Json.InvalidSpec", $"Invalid quizType '{quizTypeRaw}'. Expected 'mcq', 'flashcard', or 'mixed'.", null, normalizedCompId, null));

                var effectiveCompId = normalizedCompId ?? (isQuiz ? $"q{cIdx + 1}" : $"a{cIdx + 1}");

                if (!compEl.TryGetProperty("specs", out var specsEl) || specsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{compPath}.specs", "Json.InvalidSpec", "Component requires a 'specs' array.", null, effectiveCompId, null));
                    cIdx++;
                    continue;
                }

                var blocks = new List<DeclarativeArticleBlockSpec>();
                var links = new List<DeclarativeLinkCardSpec>();
                var questions = new List<JsonQuestionSpec>();
                var docItems = new List<SessionIrSpecDocument>();
                var perTopicCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var usedSpecIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                int sIdx = 0;
                foreach (var specEl in specsEl.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    var specPath = $"{compPath}.specs[{sIdx}]";
                    if (specEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(specPath, "Json.InvalidSpec", "Spec entry must be a JSON object.", null, effectiveCompId, $"spec_{sIdx + 1}"));
                        sIdx++;
                        continue;
                    }

                    CheckAllowedKeys(specEl, specPath, SpecKeys, issues, effectiveCompId, null);

                    var specIdRaw = GetOptionalString(specEl, "id", specPath, issues, effectiveCompId, null);
                    var topicRaw = GetRequiredString(specEl, "topic", specPath, issues, effectiveCompId, specIdRaw, "Spec requires a 'topic' string.");
                    var subtype = GetOptionalString(specEl, "subtype", specPath, issues, effectiveCompId, specIdRaw);
                    var notes = GetOptionalString(specEl, "notes", specPath, issues, effectiveCompId, specIdRaw);
                    var bodyFile = GetOptionalString(specEl, "bodyFile", specPath, issues, effectiveCompId, specIdRaw);
                    var specOverrides = GetOptionalLayoutOverrides(specEl, "layoutOverrides", specPath, issues, effectiveCompId, specIdRaw);

                    JsonElement? dataEl = null;
                    if (specEl.TryGetProperty("data", out var rawDataEl))
                    {
                        if (rawDataEl.ValueKind == JsonValueKind.Object)
                            dataEl = rawDataEl.Clone();
                        else if (rawDataEl.ValueKind != JsonValueKind.Null)
                            issues.Add(new($"{specPath}.data", "Json.InvalidType", "Spec 'data' must be a JSON object.", null, effectiveCompId, specIdRaw));
                    }

                    var normTopic = (topicRaw ?? string.Empty).Trim();
                    int topicNum = perTopicCounts.GetValueOrDefault(normTopic, 0) + 1;
                    perTopicCounts[normTopic] = topicNum;

                    string? validatedSpecRef = null;
                    if (specIdRaw is not null)
                    {
                        var refRes = RefKeyValidator.ValidateAndNormalize(specIdRaw);
                        if (!refRes.IsSuccess)
                            issues.Add(new($"{specPath}.id", refRes.Error!.Code, refRes.Error.Description, refRes.Error.Hint, effectiveCompId, specIdRaw));
                        else
                            validatedSpecRef = refRes.Value;
                    }

                    var effectiveSpecId = validatedSpecRef ?? $"{normTopic}_{topicNum}";
                    if (!usedSpecIds.Add(effectiveSpecId))
                        issues.Add(new($"{specPath}.id", "Json.DuplicateId", $"Duplicate spec id '{effectiveSpecId}' in component '{effectiveCompId}'.", null, effectiveCompId, effectiveSpecId));

                    if (isArticle)
                    {
                        if (specOverrides is { Count: > 0 })
                            issues.Add(new($"{specPath}.layoutOverrides", "Json.InvalidFieldForType", "Article specs cannot specify 'layoutOverrides'; place layoutOverrides on the article component.", null, effectiveCompId, effectiveSpecId));

                        if (!ContentTopicCatalog.IsArticleTopic(normTopic))
                        {
                            var hint = ContentTopicCatalog.IsQuizTopic(normTopic)
                                ? $"Topic '{normTopic}' is quiz-only; place it inside a 'quiz' component."
                                : $"Valid article topics: {string.Join(", ", ContentTopicCatalog.ArticleTopics)}.";
                            issues.Add(new($"{specPath}.topic", "Draft.InvalidTopic", $"Topic '{normTopic}' is not valid for article component '{effectiveCompId}'.", hint, effectiveCompId, effectiveSpecId));
                        }
                        else
                        {
                            await ParseArticleSpecAsync(normTopic, dataEl, bodyFile, baseDir, validatedSpecRef, specPath, effectiveCompId, effectiveSpecId, blocks, links, issues, ct);
                        }
                    }
                    else if (isQuiz)
                    {
                        if (!ContentTopicCatalog.IsQuizTopic(normTopic))
                        {
                            var hint = ContentTopicCatalog.IsArticleTopic(normTopic)
                                ? $"Topic '{normTopic}' is article-only; place it inside an 'article' component."
                                : $"Valid quiz topics: {string.Join(", ", ContentTopicCatalog.QuizTopics)}.";
                            issues.Add(new($"{specPath}.topic", "Draft.InvalidTopic", $"Topic '{normTopic}' is not valid for quiz component '{effectiveCompId}'.", hint, effectiveCompId, effectiveSpecId));
                        }
                        else
                        {
                            await ParseQuizSpecAsync(normTopic, dataEl, bodyFile, baseDir, validatedSpecRef, specOverrides, specPath, effectiveCompId, effectiveSpecId, 0, questions, issues, ct);
                        }
                    }

                    if (workspaceDirForDraft is not null)
                    {
                        string? normBodyFile = null;
                        if (!string.IsNullOrWhiteSpace(bodyFile))
                        {
                            normBodyFile = bodyFile.Trim().Replace('\\', '/');
                            if (PathConfinement.TryResolveInside(baseDir, bodyFile, out var fullBody) &&
                                PathConfinement.TryResolveInsideAllowingAbsolute(workspaceDirForDraft, fullBody, out var wsFullBody))
                            {
                                normBodyFile = Path.GetRelativePath(workspaceDirForDraft, wsFullBody).Replace('\\', '/');
                            }
                        }

                        docItems.Add(new SessionIrSpecDocument(
                            Id: effectiveSpecId,
                            Topic: normTopic,
                            InstanceNumber: topicNum,
                            Subtype: subtype,
                            BodyFile: normBodyFile,
                            Data: dataEl,
                            Notes: notes));
                    }

                    sIdx++;
                }

                if (isArticle || isQuiz)
                {
                    declComponents.Add(new DeclarativeComponentSpec(
                        Kind: isQuiz ? "quiz" : "article",
                        Title: compTitle ?? effectiveCompId,
                        QuizType: isQuiz ? (quizTypeRaw ?? "mixed") : null,
                        Blocks: isArticle ? blocks : null,
                        Questions: isQuiz ? questions : null,
                        LayoutOverrides: compLayoutOverrides,
                        Ref: normalizedCompId,
                        SourceDirectory: baseDir,
                        Links: isArticle && links.Count > 0 ? links : null));

                    if (workspaceDirForDraft is not null)
                    {
                        docComponents.Add(new SessionIrComponentDocument(
                            Id: effectiveCompId,
                            Kind: isQuiz ? "quiz" : "article",
                            Title: compTitle ?? effectiveCompId,
                            Specs: docItems));
                    }
                }

                cIdx++;
            }

            DeclarativeApplySpec? applySpec = issues.Count == 0
                ? new DeclarativeApplySpec(
                    Kind: "session",
                    Title: title,
                    Description: description,
                    QuizType: null,
                    Components: declComponents,
                    Blocks: null,
                    Questions: null,
                    LayoutOverrides: null,
                    AssetBaseDirectory: baseDir)
                : null;

            SessionIrDocument? irDoc = workspaceDirForDraft is not null
                ? new SessionIrDocument(
                    Title: title ?? "Study Module",
                    Description: description,
                    Components: docComponents)
                : null;

            return new SessionIrLoadResult(applySpec, irDoc, issues);
        }
    }

    private static async Task ParseArticleSpecAsync(
        string topic,
        JsonElement? data,
        string? bodyFile,
        string baseDir,
        string? refKey,
        string specPath,
        string compId,
        string specId,
        List<DeclarativeArticleBlockSpec> blocks,
        List<DeclarativeLinkCardSpec> links,
        List<SessionIrValidationIssue> issues,
        CancellationToken ct)
    {
        var dataPath = $"{specPath}.data";
        string? loadedBody = null;
        if (!string.IsNullOrWhiteSpace(bodyFile))
        {
            if (!ContentTopicCatalog.SupportsBodyFile(topic))
            {
                issues.Add(new($"{specPath}.bodyFile", "Json.InvalidFieldForType", $"Spec topic '{topic}' does not support 'bodyFile'.", null, compId, specId));
                return;
            }
            var fileRes = await ReadConfinedBodyFileAsync(bodyFile, baseDir, $"{specPath}.bodyFile", compId, specId, issues, ct);
            if (fileRes is null) return;
            loadedBody = fileRes;
        }

        if (loadedBody is null && data is null)
        {
            issues.Add(new(dataPath, "Json.MissingData", $"Spec '{specId}' ({topic}) requires a 'data' object{(ContentTopicCatalog.SupportsBodyFile(topic) ? " or 'bodyFile'" : "")}.", null, compId, specId));
            return;
        }

        switch (topic)
        {
            case "text":
            {
                string? inlineText = null;
                if (data is { ValueKind: JsonValueKind.Object } d)
                {
                    CheckAllowedKeys(d, dataPath, TextDataKeys, issues, compId, specId);
                    inlineText = GetOptionalString(d, "text", dataPath, issues, compId, specId);
                }
                if (loadedBody is not null && inlineText is not null)
                {
                    issues.Add(new(specPath, "Json.ConflictingContent", "Text spec cannot specify both 'bodyFile' and 'data.text'.", null, compId, specId));
                    return;
                }
                var finalText = loadedBody ?? inlineText;
                if (string.IsNullOrWhiteSpace(finalText))
                {
                    issues.Add(new($"{dataPath}.text", "Json.InvalidSpec", "Text spec requires non-empty prose via 'data.text' or 'bodyFile'.", null, compId, specId));
                    return;
                }
                blocks.Add(new DeclarativeArticleBlockSpec("text", finalText, null, refKey));
                break;
            }

            case "image":
            {
                var d = data!.Value;
                CheckAllowedKeys(d, dataPath, ImageDataKeys, issues, compId, specId);
                var imgPath = GetRequiredString(d, "imagePath", dataPath, issues, compId, specId, "Image spec requires 'imagePath'.");
                var caption = GetOptionalString(d, "caption", dataPath, issues, compId, specId);
                var alt = GetOptionalString(d, "alt", dataPath, issues, compId, specId);
                if (imgPath is not null)
                    blocks.Add(new DeclarativeArticleBlockSpec("image", null, imgPath, refKey, caption, alt));
                break;
            }

            case "callout":
            {
                string? tone = null, title = null, inlineText = null;
                if (data is { ValueKind: JsonValueKind.Object } d)
                {
                    CheckAllowedKeys(d, dataPath, CalloutDataKeys, issues, compId, specId);
                    tone = GetOptionalString(d, "tone", dataPath, issues, compId, specId);
                    title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                    inlineText = GetOptionalString(d, "text", dataPath, issues, compId, specId);
                }
                if (loadedBody is not null && inlineText is not null)
                {
                    issues.Add(new(specPath, "Json.ConflictingContent", "Callout spec cannot specify both 'bodyFile' and 'data.text'.", null, compId, specId));
                    return;
                }
                if (tone is not null && !ArticleBlock.TryParseCalloutTone(tone, out _))
                {
                    issues.Add(new($"{dataPath}.tone", "Json.InvalidSpec", $"Invalid callout tone '{tone}'. Use 'pearl', 'clinical', or 'warning'.", null, compId, specId));
                    return;
                }
                var finalText = loadedBody ?? inlineText;
                if (string.IsNullOrWhiteSpace(finalText))
                {
                    issues.Add(new($"{dataPath}.text", "Json.InvalidSpec", "Callout spec requires non-empty text via 'data.text' or 'bodyFile'.", null, compId, specId));
                    return;
                }
                blocks.Add(new DeclarativeArticleBlockSpec("callout", finalText, null, refKey, Tone: tone ?? "pearl", Title: title));
                break;
            }

            case "table":
            {
                string? title = null, caption = null, footnote = null;
                bool stickyFirstCol = false;
                List<int> hideableCols = [];
                List<string>? headers = null, alignments = null;
                List<IReadOnlyList<string>>? rows = null;

                if (data is { ValueKind: JsonValueKind.Object } d)
                {
                    CheckAllowedKeys(d, dataPath, TableDataKeys, issues, compId, specId);
                    title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                    caption = GetOptionalString(d, "caption", dataPath, issues, compId, specId);
                    footnote = GetOptionalString(d, "footnote", dataPath, issues, compId, specId);
                    stickyFirstCol = GetOptionalBool(d, "stickyFirstCol", dataPath, issues, compId, specId) ?? false;
                    hideableCols = GetOptionalIntArray(d, "hideableCols", dataPath, issues, compId, specId) ?? [];
                    headers = GetOptionalStringArray(d, "headers", dataPath, issues, compId, specId);
                    alignments = GetOptionalStringArray(d, "alignments", dataPath, issues, compId, specId);
                    rows = GetOptionalStringMatrix(d, "rows", dataPath, issues, compId, specId);
                }

                if (loadedBody is not null)
                {
                    if (headers is not null || rows is not null)
                    {
                        issues.Add(new(specPath, "Json.ConflictingContent", "Table spec cannot specify both 'bodyFile' and inline 'headers'/'rows'.", null, compId, specId));
                        return;
                    }
                    var tblRes = PayloadRules.ParseMarkdownTable(loadedBody);
                    if (!tblRes.IsSuccess)
                    {
                        issues.Add(new($"{specPath}.bodyFile", tblRes.Error!.Code, tblRes.Error.Description, tblRes.Error.Hint, compId, specId));
                        return;
                    }
                    headers = tblRes.Value.Headers.ToList();
                    alignments = tblRes.Value.Alignments.ToList();
                    rows = tblRes.Value.Rows.ToList();
                }
                else
                {
                    if (headers is null || headers.Count == 0)
                    {
                        issues.Add(new($"{dataPath}.headers", "Json.InvalidSpec", "Table spec requires a non-empty 'headers' array (or 'bodyFile').", null, compId, specId));
                        return;
                    }
                    if (rows is null || rows.Count == 0)
                    {
                        issues.Add(new($"{dataPath}.rows", "Json.InvalidSpec", "Table spec requires a non-empty 'rows' matrix (or 'bodyFile').", null, compId, specId));
                        return;
                    }
                    alignments ??= Enumerable.Repeat("left", headers.Count).ToList();
                }

                var payload = new TableBlockPayload(title, caption, stickyFirstCol, hideableCols, headers, alignments, rows, footnote);
                blocks.Add(new DeclarativeArticleBlockSpec("table", null, null, refKey, Title: title, PayloadJson: PayloadCodec.Serialize(payload)));
                break;
            }

            case "diagram-explore":
            {
                var d = data!.Value;
                CheckAllowedKeys(d, dataPath, DiagramDataKeys, issues, compId, specId);
                var imgPath = GetRequiredString(d, "imagePath", dataPath, issues, compId, specId, "Diagram-explore spec requires 'imagePath'.");
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var caption = GetOptionalString(d, "caption", dataPath, issues, compId, specId);
                var alt = GetOptionalString(d, "alt", dataPath, issues, compId, specId);
                var masksPath = GetOptionalString(d, "masksPath", dataPath, issues, compId, specId);

                var hotspots = new List<DiagramHotspot>();
                if (!d.TryGetProperty("hotspots", out var hsArr) || hsArr.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.hotspots", "Json.InvalidSpec", "Diagram-explore spec requires a 'hotspots' array.", null, compId, specId));
                    return;
                }

                int hIdx = 0;
                foreach (var hsEl in hsArr.EnumerateArray())
                {
                    var hsPath = $"{dataPath}.hotspots[{hIdx}]";
                    if (hsEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(hsPath, "Json.InvalidSpec", "Hotspot entry must be a JSON object.", null, compId, specId));
                        hIdx++;
                        continue;
                    }
                    CheckAllowedKeys(hsEl, hsPath, HotspotKeys, issues, compId, specId);
                    var label = GetRequiredString(hsEl, "label", hsPath, issues, compId, specId, "Hotspot requires 'label'.");
                    var note = GetRequiredString(hsEl, "note", hsPath, issues, compId, specId, "Hotspot requires 'note'.");
                    bool hasRect = hsEl.TryGetProperty("rect", out var rectEl) && rectEl.ValueKind != JsonValueKind.Null;

                    double[] rect = [0, 0, 0, 0];
                    if (masksPath is not null && hasRect)
                    {
                        issues.Add(new($"{hsPath}.rect", "Json.InvalidSpec", $"Hotspot '{label}' cannot specify both 'masksPath' and inline 'rect'.", null, compId, specId));
                    }
                    else if (masksPath is null)
                    {
                        var parsedRect = ReadNormalizedRect(hsEl, hsPath, issues, compId, specId);
                        if (parsedRect is not null) rect = parsedRect;
                    }

                    hotspots.Add(new DiagramHotspot(hIdx, label ?? string.Empty, note ?? string.Empty, rect));
                    hIdx++;
                }

                var payload = new DiagramExplorePayload(imgPath ?? string.Empty, title, caption, hotspots, masksPath);
                blocks.Add(new DeclarativeArticleBlockSpec("diagram-explore", null, imgPath, refKey, caption, alt, null, title, PayloadCodec.Serialize(payload)));
                break;
            }

            case "reveal":
            {
                var d = data!.Value;
                CheckAllowedKeys(d, dataPath, RevealDataKeys, issues, compId, specId);
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var showFirst = GetOptionalBool(d, "showFirst", dataPath, issues, compId, specId) ?? false;
                if (!d.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.steps", "Json.InvalidSpec", "Reveal spec requires a 'steps' array.", null, compId, specId));
                    return;
                }
                var steps = new List<RevealStep>();
                int stIdx = 0;
                foreach (var stEl in stepsEl.EnumerateArray())
                {
                    var stPath = $"{dataPath}.steps[{stIdx}]";
                    if (stEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(stPath, "Json.InvalidSpec", "Reveal step must be a JSON object.", null, compId, specId));
                        stIdx++;
                        continue;
                    }
                    CheckAllowedKeys(stEl, stPath, RevealStepKeys, issues, compId, specId);
                    var heading = GetRequiredString(stEl, "heading", stPath, issues, compId, specId, "Reveal step requires 'heading'.");
                    var body = GetRequiredString(stEl, "body", stPath, issues, compId, specId, "Reveal step requires 'body'.");
                    steps.Add(new RevealStep(stIdx, heading ?? string.Empty, body ?? string.Empty));
                    stIdx++;
                }
                var payload = new RevealBlockPayload(title, showFirst, steps);
                blocks.Add(new DeclarativeArticleBlockSpec("reveal", null, null, refKey, Title: title, PayloadJson: PayloadCodec.Serialize(payload)));
                break;
            }

            case "link":
            {
                if (data is not { ValueKind: JsonValueKind.Object } d)
                {
                    issues.Add(new(dataPath, "Json.InvalidSpec", "Link spec requires a 'data' object with 'id'.", null, compId, specId));
                    return;
                }
                CheckAllowedKeys(d, dataPath, LinkDataKeys, issues, compId, specId);
                var rawId = GetRequiredString(d, "id", dataPath, issues, compId, specId, "Link spec requires 'data.id'.");
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var inlineText = GetOptionalString(d, "text", dataPath, issues, compId, specId);
                var imgPath = GetOptionalString(d, "imagePath", dataPath, issues, compId, specId);
                if (loadedBody is not null && inlineText is not null)
                {
                    issues.Add(new(specPath, "Json.ConflictingContent", "Link spec cannot specify both 'bodyFile' and 'data.text'.", null, compId, specId));
                    return;
                }
                var finalText = loadedBody ?? inlineText;
                if (rawId is not null)
                {
                    var idRes = ArticleLinkRules.ValidateAndNormalizeCardId(rawId);
                    if (!idRes.IsSuccess)
                    {
                        issues.Add(new($"{dataPath}.id", idRes.Error!.Code, idRes.Error.Description, idRes.Error.Hint, compId, specId));
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(finalText) && string.IsNullOrWhiteSpace(imgPath))
                    {
                        issues.Add(new(dataPath, "Json.InvalidSpec", $"Link card '{idRes.Value}' requires text (or bodyFile) and/or imagePath.", null, compId, specId));
                        return;
                    }
                    links.Add(new DeclarativeLinkCardSpec(idRes.Value, title, finalText, imgPath));
                }
                break;
            }
        }
    }

    private static async Task ParseQuizSpecAsync(
        string topic,
        JsonElement? data,
        string? bodyFile,
        string baseDir,
        string? refKey,
        Dictionary<string, string>? layoutOverrides,
        string specPath,
        string compId,
        string specId,
        int caseDepth,
        List<JsonQuestionSpec> questions,
        List<SessionIrValidationIssue> issues,
        CancellationToken ct)
    {
        var dataPath = $"{specPath}.data";
        string? loadedBody = null;
        if (!string.IsNullOrWhiteSpace(bodyFile))
        {
            if (!ContentTopicCatalog.SupportsBodyFile(topic))
            {
                issues.Add(new($"{specPath}.bodyFile", "Json.InvalidFieldForType", $"Spec topic '{topic}' does not support 'bodyFile'.", null, compId, specId));
                return;
            }
            var fileRes = await ReadConfinedBodyFileAsync(bodyFile, baseDir, $"{specPath}.bodyFile", compId, specId, issues, ct);
            if (fileRes is null) return;
            loadedBody = fileRes;
        }

        if (data is not { ValueKind: JsonValueKind.Object } d)
        {
            issues.Add(new(dataPath, "Json.MissingData", $"Quiz spec '{specId}' ({topic}) requires a 'data' object.", null, compId, specId));
            return;
        }

        switch (topic)
        {
            case "mcq":
            {
                CheckAllowedKeys(d, dataPath, McqDataKeys, issues, compId, specId);
                var text = GetOptionalString(d, "text", dataPath, issues, compId, specId);
                var imgPath = GetOptionalString(d, "imagePath", dataPath, issues, compId, specId);
                var isMulti = GetOptionalBool(d, "isMultiCorrect", dataPath, issues, compId, specId) ?? false;
                var maxOpts = GetOptionalInt(d, "maxOptions", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(imgPath))
                    issues.Add(new($"{dataPath}.text", "Json.InvalidQuestion", "MCQ requires non-empty 'text' or 'imagePath'.", null, compId, specId));

                var opts = new List<JsonMcqOptionSpec>();
                if (!d.TryGetProperty("options", out var optsEl) || optsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.options", "Json.InvalidQuestion", "MCQ requires an 'options' array.", null, compId, specId));
                    return;
                }
                int oIdx = 0;
                foreach (var oEl in optsEl.EnumerateArray())
                {
                    var oPath = $"{dataPath}.options[{oIdx}]";
                    if (oEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(oPath, "Json.InvalidQuestion", "MCQ option must be a JSON object.", null, compId, specId));
                        oIdx++;
                        continue;
                    }
                    CheckAllowedKeys(oEl, oPath, McqOptionKeys, issues, compId, specId);
                    var idxVal = GetOptionalInt(oEl, "index", oPath, issues, compId, specId) ?? (oIdx + 1);
                    var oText = GetOptionalString(oEl, "text", oPath, issues, compId, specId);
                    var oImg = GetOptionalString(oEl, "imagePath", oPath, issues, compId, specId);
                    var oCorr = GetOptionalBool(oEl, "isCorrect", oPath, issues, compId, specId) ?? false;
                    opts.Add(new JsonMcqOptionSpec(idxVal, oText, oImg, oCorr));
                    oIdx++;
                }

                questions.Add(new JsonQuestionSpec("mcq", text, maxOpts, isMulti, opts, null, null, layoutOverrides, imgPath, exp, refKey));
                break;
            }

            case "flashcard":
            {
                CheckAllowedKeys(d, dataPath, FlashcardDataKeys, issues, compId, specId);
                var front = ReadFlashcardSide(d, "front", dataPath, issues, compId, specId);
                var back = ReadFlashcardSide(d, "back", dataPath, issues, compId, specId);
                questions.Add(new JsonQuestionSpec("flashcard", null, null, false, [], front, back, layoutOverrides, null, null, refKey));
                break;
            }

            case "fill-blank":
            {
                CheckAllowedKeys(d, dataPath, FillBlankDataKeys, issues, compId, specId);
                var text = GetRequiredString(d, "text", dataPath, issues, compId, specId, "Fill-blank requires 'text' with '{{answer}}' slots.") ?? string.Empty;
                var fuzzy = GetOptionalBool(d, "fuzzy", dataPath, issues, compId, specId) ?? true;
                var cs = GetOptionalBool(d, "caseSensitive", dataPath, issues, compId, specId) ?? false;
                var ph = GetOptionalString(d, "placeholder", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var parsedBlanks = PayloadRules.ParseFillBlankTemplate(text);
                if (!parsedBlanks.IsSuccess)
                    issues.Add(new($"{dataPath}.text", parsedBlanks.Error!.Code, parsedBlanks.Error.Description, parsedBlanks.Error.Hint, compId, specId));
                var payload = new FillBlankPayload(text, parsedBlanks.IsSuccess ? parsedBlanks.Value : [], fuzzy, cs, exp, ph);
                questions.Add(new JsonQuestionSpec("fill-blank", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "assertion-reason":
            {
                CheckAllowedKeys(d, dataPath, AssertionReasonDataKeys, issues, compId, specId);
                var assertion = GetRequiredString(d, "assertion", dataPath, issues, compId, specId, "Assertion-Reason requires 'assertion'.") ?? string.Empty;
                var reason = GetRequiredString(d, "reason", dataPath, issues, compId, specId, "Assertion-Reason requires 'reason'.") ?? string.Empty;
                var answer = GetRequiredString(d, "answer", dataPath, issues, compId, specId, "Assertion-Reason requires 'answer'.") ?? string.Empty;
                var scheme = GetOptionalString(d, "scheme", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var normAns = PayloadRules.NormalizeAssertionReasonAnswer(answer);
                var normScheme = PayloadRules.ResolveAssertionReasonScheme(scheme, normAns);
                var payload = new AssertionReasonPayload(assertion, reason, normAns, normScheme, exp);
                questions.Add(new JsonQuestionSpec("assertion-reason", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "spot-error":
            {
                CheckAllowedKeys(d, dataPath, SpotErrorDataKeys, issues, compId, specId);
                var text = GetRequiredString(d, "text", dataPath, issues, compId, specId, "Spot-error requires 'text'.") ?? string.Empty;
                var imgPath = GetOptionalString(d, "imagePath", dataPath, issues, compId, specId);
                var requireFix = GetOptionalBool(d, "requireFix", dataPath, issues, compId, specId) ?? false;
                var noError = GetOptionalBool(d, "noError", dataPath, issues, compId, specId) ?? false;
                var allowNoError = GetOptionalBool(d, "allowNoError", dataPath, issues, compId, specId) ?? noError;
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var parsedSegs = PayloadRules.ParseSpotErrorTemplate(text);
                if (!parsedSegs.IsSuccess)
                    issues.Add(new($"{dataPath}.text", parsedSegs.Error!.Code, parsedSegs.Error.Description, parsedSegs.Error.Hint, compId, specId));
                var payload = new SpotErrorPayload(text, parsedSegs.IsSuccess ? parsedSegs.Value : [], requireFix, allowNoError, noError, exp, imgPath);
                questions.Add(new JsonQuestionSpec("spot-error", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "diff":
            {
                CheckAllowedKeys(d, dataPath, DiffDataKeys, issues, compId, specId);
                var modeRaw = GetRequiredString(d, "mode", dataPath, issues, compId, specId, "Diff requires 'mode' ('fill', 'spot-wrong', or 'rearrange').") ?? string.Empty;
                var mode = PayloadRules.NormalizeDiffMode(modeRaw);
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var bank = GetOptionalBool(d, "bank", dataPath, issues, compId, specId) ?? false;
                var fuzzy = GetOptionalBool(d, "fuzzy", dataPath, issues, compId, specId) ?? true;
                var cs = GetOptionalBool(d, "caseSensitive", dataPath, issues, compId, specId) ?? false;
                var allowNoError = GetOptionalBool(d, "allowNoError", dataPath, issues, compId, specId) ?? false;
                var ph = GetOptionalString(d, "placeholder", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var headers = GetOptionalStringArray(d, "headers", dataPath, issues, compId, specId);
                var alignments = GetOptionalStringArray(d, "alignments", dataPath, issues, compId, specId);
                var rows = GetOptionalStringMatrix(d, "rows", dataPath, issues, compId, specId);

                if (loadedBody is not null)
                {
                    if (headers is not null || rows is not null)
                    {
                        issues.Add(new(specPath, "Json.ConflictingContent", "Diff spec cannot specify both 'bodyFile' and inline 'headers'/'rows'.", null, compId, specId));
                        return;
                    }
                    var tblRes = PayloadRules.ParseMarkdownTable(loadedBody);
                    if (!tblRes.IsSuccess)
                    {
                        issues.Add(new($"{specPath}.bodyFile", tblRes.Error!.Code, tblRes.Error.Description, tblRes.Error.Hint, compId, specId));
                        return;
                    }
                    headers = tblRes.Value.Headers.ToList();
                    alignments = tblRes.Value.Alignments.ToList();
                    rows = tblRes.Value.Rows.ToList();
                }

                headers ??= [];
                rows ??= [];
                alignments ??= Enumerable.Repeat("left", headers.Count).ToList();
                var parsedCells = PayloadRules.ParseDifferentiationTable(mode, headers, rows);
                if (!parsedCells.IsSuccess)
                    issues.Add(new(dataPath, parsedCells.Error!.Code, parsedCells.Error.Description, parsedCells.Error.Hint, compId, specId));

                var payload = new DifferentiationPayload(mode, title, bank, fuzzy, cs, allowNoError, headers, alignments, rows,
                    parsedCells.IsSuccess ? parsedCells.Value : [], exp, ph);
                questions.Add(new JsonQuestionSpec("diff", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "mechanism":
            {
                CheckAllowedKeys(d, dataPath, MechanismDataKeys, issues, compId, specId);
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                if (!d.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.steps", "Json.InvalidQuestion", "Mechanism requires a 'steps' array.", null, compId, specId));
                    return;
                }
                var steps = new List<MechanismStep>();
                int stIdx = 0;
                foreach (var stEl in stepsEl.EnumerateArray())
                {
                    var stPath = $"{dataPath}.steps[{stIdx}]";
                    if (stEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(stPath, "Json.InvalidQuestion", "Mechanism step must be a JSON object.", null, compId, specId));
                        stIdx++;
                        continue;
                    }
                    CheckAllowedKeys(stEl, stPath, MechanismStepKeys, issues, compId, specId);
                    var stepId = GetOptionalInt(stEl, "stepId", stPath, issues, compId, specId) ?? (stIdx + 1);
                    var orderGroup = GetOptionalInt(stEl, "orderGroup", stPath, issues, compId, specId) ?? 0;
                    var text = GetRequiredString(stEl, "text", stPath, issues, compId, specId, "Mechanism step requires 'text'.") ?? string.Empty;
                    var isDist = GetOptionalBool(stEl, "isDistractor", stPath, issues, compId, specId) ?? false;
                    steps.Add(new MechanismStep(stepId, isDist ? 0 : orderGroup, text, isDist));
                    stIdx++;
                }
                var payload = new MechanismPayload(title, steps, exp);
                questions.Add(new JsonQuestionSpec("mechanism", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "relabel":
            {
                CheckAllowedKeys(d, dataPath, RelabelDataKeys, issues, compId, specId);
                var imgPath = GetRequiredString(d, "imagePath", dataPath, issues, compId, specId, "Relabel requires 'imagePath'.") ?? string.Empty;
                var prompt = GetOptionalString(d, "prompt", dataPath, issues, compId, specId);
                var mode = PayloadRules.NormalizeRelabelMode(GetOptionalString(d, "mode", dataPath, issues, compId, specId) ?? "bank");
                var style = PayloadRules.NormalizeRelabelStyle(GetOptionalString(d, "style", dataPath, issues, compId, specId) ?? "solid");
                var masksPath = GetOptionalString(d, "masksPath", dataPath, issues, compId, specId);
                var include = GetOptionalStringArray(d, "include", dataPath, issues, compId, specId);
                var distractors = GetOptionalStringArray(d, "distractors", dataPath, issues, compId, specId) ?? [];
                var fuzzy = GetOptionalBool(d, "fuzzy", dataPath, issues, compId, specId) ?? true;
                var cs = GetOptionalBool(d, "caseSensitive", dataPath, issues, compId, specId) ?? false;
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);

                var boxes = new List<RelabelBox>();
                bool hasBoxesProp = d.TryGetProperty("boxes", out var boxesEl) && boxesEl.ValueKind != JsonValueKind.Null;
                if (masksPath is not null && hasBoxesProp)
                    issues.Add(new(dataPath, "Json.InvalidQuestion", "Relabel cannot specify both 'masksPath' and inline 'boxes'.", null, compId, specId));

                if (hasBoxesProp)
                {
                    if (boxesEl.ValueKind != JsonValueKind.Array)
                    {
                        issues.Add(new($"{dataPath}.boxes", "Json.InvalidType", "Relabel 'boxes' must be an array.", null, compId, specId));
                    }
                    else
                    {
                        int bIdx = 0;
                        foreach (var bEl in boxesEl.EnumerateArray())
                        {
                            var bPath = $"{dataPath}.boxes[{bIdx}]";
                            if (bEl.ValueKind != JsonValueKind.Object)
                            {
                                issues.Add(new(bPath, "Json.InvalidQuestion", "Relabel box must be a JSON object.", null, compId, specId));
                                bIdx++;
                                continue;
                            }
                            CheckAllowedKeys(bEl, bPath, RelabelBoxKeys, issues, compId, specId);
                            var label = GetRequiredString(bEl, "label", bPath, issues, compId, specId, "Relabel box requires 'label'.") ?? string.Empty;
                            var aliases = GetOptionalStringArray(bEl, "aliases", bPath, issues, compId, specId) ?? [];
                            var rect = ReadNormalizedRect(bEl, bPath, issues, compId, specId) ?? [];
                            boxes.Add(new RelabelBox(bIdx + 1, label, aliases, rect));
                            bIdx++;
                        }
                    }
                }

                var payload = new RelabelImagePayload(imgPath, prompt, mode, style, boxes, distractors, fuzzy, cs, exp, masksPath, include);
                questions.Add(new JsonQuestionSpec("relabel", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "classify":
            {
                CheckAllowedKeys(d, dataPath, ClassifyDataKeys, issues, compId, specId);
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var bucketNames = GetOptionalStringArray(d, "buckets", dataPath, issues, compId, specId);
                if (bucketNames is null || bucketNames.Count == 0)
                {
                    issues.Add(new($"{dataPath}.buckets", "Json.InvalidQuestion", "Classify requires a non-empty 'buckets' string array.", null, compId, specId));
                    return;
                }
                var buckets = bucketNames.Select((name, idx) => new ClassifyBucket(idx, name)).ToList();
                var items = new List<ClassifyItem>();
                if (!d.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.items", "Json.InvalidQuestion", "Classify requires an 'items' array.", null, compId, specId));
                    return;
                }
                int itIdx = 0;
                foreach (var itEl in itemsEl.EnumerateArray())
                {
                    var itPath = $"{dataPath}.items[{itIdx}]";
                    if (itEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(itPath, "Json.InvalidQuestion", "Classify item must be a JSON object.", null, compId, specId));
                        itIdx++;
                        continue;
                    }
                    CheckAllowedKeys(itEl, itPath, ClassifyItemKeys, issues, compId, specId);
                    var bName = GetRequiredString(itEl, "bucket", itPath, issues, compId, specId, "Classify item requires 'bucket'.") ?? string.Empty;
                    var text = GetRequiredString(itEl, "text", itPath, issues, compId, specId, "Classify item requires 'text'.") ?? string.Empty;
                    int bid = buckets.FirstOrDefault(b => string.Equals(b.Name, bName, StringComparison.OrdinalIgnoreCase))?.BucketId ?? -1;
                    items.Add(new ClassifyItem(itIdx, bid, text));
                    itIdx++;
                }
                var payload = new ClassifyPayload(title, buckets, items, exp);
                questions.Add(new JsonQuestionSpec("classify", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "match":
            {
                CheckAllowedKeys(d, dataPath, MatchDataKeys, issues, compId, specId);
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var distractors = GetOptionalStringArray(d, "distractors", dataPath, issues, compId, specId) ?? [];
                if (!d.TryGetProperty("pairs", out var pairsEl) || pairsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.pairs", "Json.InvalidQuestion", "Match requires a 'pairs' array.", null, compId, specId));
                    return;
                }
                var pairs = new List<MatchPair>();
                int pIdx = 0;
                foreach (var pEl in pairsEl.EnumerateArray())
                {
                    var pPath = $"{dataPath}.pairs[{pIdx}]";
                    if (pEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(pPath, "Json.InvalidQuestion", "Match pair must be a JSON object.", null, compId, specId));
                        pIdx++;
                        continue;
                    }
                    CheckAllowedKeys(pEl, pPath, MatchPairKeys, issues, compId, specId);
                    var left = GetRequiredString(pEl, "left", pPath, issues, compId, specId, "Match pair requires 'left'.") ?? string.Empty;
                    var right = GetRequiredString(pEl, "right", pPath, issues, compId, specId, "Match pair requires 'right'.") ?? string.Empty;
                    pairs.Add(new MatchPair(pIdx, left, right));
                    pIdx++;
                }
                var payload = new MatchPayload(title, pairs, distractors, exp);
                questions.Add(new JsonQuestionSpec("match", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "numeric":
            {
                CheckAllowedKeys(d, dataPath, NumericDataKeys, issues, compId, specId);
                var prompt = GetRequiredString(d, "prompt", dataPath, issues, compId, specId, "Numeric requires 'prompt'.") ?? string.Empty;
                var answer = GetRequiredDouble(d, "answer", dataPath, issues, compId, specId, "Numeric requires a finite numeric 'answer'.") ?? double.NaN;
                var tol = GetOptionalDouble(d, "tolerance", dataPath, issues, compId, specId) ?? 0.0;
                var tolModeRaw = GetOptionalString(d, "toleranceMode", dataPath, issues, compId, specId);
                if (!PayloadRules.IsValidToleranceMode(tolModeRaw))
                    issues.Add(new($"{dataPath}.toleranceMode", "Json.InvalidQuestion", $"Invalid toleranceMode '{tolModeRaw}'. Use 'absolute' or 'percent'.", null, compId, specId));
                if (!double.IsFinite(tol) || tol < 0)
                    issues.Add(new($"{dataPath}.tolerance", "Json.InvalidQuestion", "Numeric 'tolerance' must be a finite number >= 0.", null, compId, specId));
                var unit = GetOptionalString(d, "unit", dataPath, issues, compId, specId);
                var ph = GetOptionalString(d, "placeholder", dataPath, issues, compId, specId);
                var imgPath = GetOptionalString(d, "imagePath", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);
                var payload = new NumericPayload(prompt, answer, tol, PayloadRules.NormalizeToleranceMode(tolModeRaw), unit, ph, exp, imgPath);
                questions.Add(new JsonQuestionSpec("numeric", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload)));
                break;
            }

            case "case":
            {
                if (caseDepth > 0)
                {
                    issues.Add(new(specPath, "Case.NestedCaseNotAllowed", "Nested 'case' sub-questions inside 'case' are not allowed.", null, compId, specId));
                    return;
                }
                CheckAllowedKeys(d, dataPath, CaseDataKeys, issues, compId, specId);
                var title = GetOptionalString(d, "title", dataPath, issues, compId, specId);
                var stem = GetRequiredString(d, "stem", dataPath, issues, compId, specId, "Case requires 'stem'.") ?? string.Empty;
                var imgPath = GetOptionalString(d, "imagePath", dataPath, issues, compId, specId);
                var caption = GetOptionalString(d, "caption", dataPath, issues, compId, specId);
                var exp = GetOptionalString(d, "explanation", dataPath, issues, compId, specId);

                var subSpecs = new List<JsonQuestionSpec>();
                if (!d.TryGetProperty("questions", out var subsEl) || subsEl.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(new($"{dataPath}.questions", "Json.InvalidQuestion", "Case requires a 'questions' array of 2+ sub-questions.", null, compId, specId));
                    return;
                }
                int sqIdx = 0;
                foreach (var sqEl in subsEl.EnumerateArray())
                {
                    var sqPath = $"{dataPath}.questions[{sqIdx}]";
                    if (sqEl.ValueKind != JsonValueKind.Object)
                    {
                        issues.Add(new(sqPath, "Json.InvalidQuestion", "Case sub-question must be a JSON object ({ topic, data }).", null, compId, specId));
                        sqIdx++;
                        continue;
                    }
                    CheckAllowedKeys(sqEl, sqPath, CaseSubKeys, issues, compId, specId);
                    var subTopic = GetRequiredString(sqEl, "topic", sqPath, issues, compId, specId, "Case sub-question requires 'topic'.");
                    JsonElement? subData = null;
                    if (sqEl.TryGetProperty("data", out var sdEl) && sdEl.ValueKind == JsonValueKind.Object)
                        subData = sdEl.Clone();
                    else
                        issues.Add(new($"{sqPath}.data", "Json.InvalidQuestion", "Case sub-question requires a 'data' object.", null, compId, specId));

                    if (subTopic is not null && subData is not null)
                    {
                        if (!ContentTopicCatalog.IsQuizTopic(subTopic))
                            issues.Add(new($"{sqPath}.topic", "Json.InvalidQuestion", $"Invalid case sub-question topic '{subTopic}'.", null, compId, specId));
                        else
                            await ParseQuizSpecAsync(subTopic, subData, null, baseDir, null, null, sqPath, compId, specId, caseDepth + 1, subSpecs, issues, ct);
                    }
                    sqIdx++;
                }

                var payload = new CaseGroupPayload(title, stem, imgPath, caption, [], exp);
                questions.Add(new JsonQuestionSpec("case", null, null, false, [], null, null, layoutOverrides, null, null, refKey, PayloadCodec.Serialize(payload), SubQuestions: subSpecs));
                break;
            }
        }
    }

    private static async Task<string?> ReadConfinedBodyFileAsync(
        string rawBodyFile,
        string baseDir,
        string path,
        string compId,
        string specId,
        List<SessionIrValidationIssue> issues,
        CancellationToken ct)
    {
        if (!PathConfinement.TryResolveInside(baseDir, rawBodyFile, out var fullPath))
        {
            issues.Add(new(path, "Draft.InvalidPath", $"bodyFile '{rawBodyFile}' must be relative and stay inside the workspace directory.", null, compId, specId));
            return null;
        }
        var ext = Path.GetExtension(fullPath);
        if (!string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new(path, "Draft.InvalidExtension", $"bodyFile '{rawBodyFile}' must be a .md or .markdown file.", null, compId, specId));
            return null;
        }
        if (!File.Exists(fullPath))
        {
            issues.Add(new(path, "Draft.FileNotFound", $"Referenced bodyFile '{rawBodyFile}' was not found.", null, compId, specId));
            return null;
        }
        return (await File.ReadAllTextAsync(fullPath, ct)).TrimStart('\uFEFF');
    }

    private static JsonFlashcardSideSpec? ReadFlashcardSide(
        JsonElement parent,
        string propName,
        string parentPath,
        List<SessionIrValidationIssue> issues,
        string compId,
        string specId)
    {
        var sidePath = $"{parentPath}.{propName}";
        if (!parent.TryGetProperty(propName, out var sideEl) || sideEl.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new(sidePath, "Json.InvalidQuestion", $"Flashcard requires a '{propName}' object.", null, compId, specId));
            return null;
        }
        CheckAllowedKeys(sideEl, sidePath, FlashcardSideKeys, issues, compId, specId);
        var text = GetOptionalString(sideEl, "text", sidePath, issues, compId, specId);
        var img = GetOptionalString(sideEl, "imagePath", sidePath, issues, compId, specId);
        var pos = GetOptionalString(sideEl, "position", sidePath, issues, compId, specId);
        return new JsonFlashcardSideSpec(text, img, pos);
    }

    private static double[]? ReadNormalizedRect(
        JsonElement obj,
        string parentPath,
        List<SessionIrValidationIssue> issues,
        string compId,
        string specId)
    {
        var rectPath = $"{parentPath}.rect";
        if (!obj.TryGetProperty("rect", out var rectEl) || rectEl.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new(rectPath, "Json.InvalidSpec", $"Missing required 'rect: [x, y, w, h]' at '{parentPath}'.",
                "Use normalized 0..1 image fractions [x, y, w, h] where 0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1.", compId, specId));
            return null;
        }

        var vals = new List<double>(4);
        foreach (var item in rectEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out var v) || !double.IsFinite(v))
            {
                issues.Add(new(rectPath, "Json.InvalidSpec", $"Rect at '{rectPath}' must contain 4 finite numbers [x, y, w, h].", null, compId, specId));
                return null;
            }
            vals.Add(v);
        }

        if (vals.Count != 4)
        {
            issues.Add(new(rectPath, "Json.InvalidSpec", $"Rect at '{rectPath}' must contain exactly 4 numbers [x, y, w, h].", null, compId, specId));
            return null;
        }

        if (!PayloadRules.HasValidNormalizedBox(vals[0], vals[1], vals[2], vals[3]))
        {
            issues.Add(new(rectPath, "Json.InvalidSpec",
                $"Rect [{vals[0]}, {vals[1]}, {vals[2]}, {vals[3]}] at '{rectPath}' is out of normalized 0..1 bounds.",
                "Use normalized 0.0–1.0 image fractions (not pixel coordinates) with 0 <= x,y < 1, w,h > 0, x+w <= 1, y+h <= 1.", compId, specId));
            return null;
        }

        return [vals[0], vals[1], vals[2], vals[3]];
    }

    private static void CheckAllowedKeys(
        JsonElement obj,
        string path,
        HashSet<string> allowed,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name))
            {
                issues.Add(new($"{path}.{prop.Name}", "Json.UnknownProperty",
                    $"Unknown property '{prop.Name}' at '{path}'. Allowed properties: {string.Join(", ", allowed.OrderBy(k => k, StringComparer.Ordinal))}.",
                    null, compId, specId));
            }
        }
    }

    private static string? GetRequiredString(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId,
        string missingMessage)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            issues.Add(new($"{path}.{name}", "Json.MissingField", missingMessage, null, compId, specId));
            return null;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a string (got {el.ValueKind}).", null, compId, specId));
            return null;
        }
        var val = el.GetString();
        if (string.IsNullOrWhiteSpace(val))
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidSpec", missingMessage, null, compId, specId));
            return null;
        }
        return val.Trim();
    }

    private static string? GetOptionalString(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.String)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a string (got {el.ValueKind}).", null, compId, specId));
            return null;
        }
        var val = el.GetString();
        return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
    }

    private static bool? GetOptionalBool(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return el.GetBoolean();
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a boolean (got {el.ValueKind}).", null, compId, specId));
        return null;
    }

    private static int? GetOptionalInt(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val))
            return val;
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be an integer.", null, compId, specId));
        return null;
    }

    private static double? GetRequiredDouble(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId,
        string missingMessage)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            issues.Add(new($"{path}.{name}", "Json.MissingField", missingMessage, null, compId, specId));
            return null;
        }
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val) && double.IsFinite(val))
            return val;
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a finite number (got {el.ValueKind}).", null, compId, specId));
        return null;
    }

    private static double? GetOptionalDouble(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val) && double.IsFinite(val))
            return val;
        issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a finite number (got {el.ValueKind}).", null, compId, specId));
        return null;
    }

    private static List<string>? GetOptionalStringArray(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a string array.", null, compId, specId));
            return null;
        }
        var list = new List<string>();
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                issues.Add(new($"{path}.{name}[{idx}]", "Json.InvalidType", $"Element '{path}.{name}[{idx}]' must be a string.", null, compId, specId));
            else
                list.Add(item.GetString()?.Trim() ?? string.Empty);
            idx++;
        }
        return list;
    }

    private static List<int>? GetOptionalIntArray(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be an integer array.", null, compId, specId));
            return null;
        }
        var list = new List<int>();
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var val))
                issues.Add(new($"{path}.{name}[{idx}]", "Json.InvalidType", $"Element '{path}.{name}[{idx}]' must be an integer.", null, compId, specId));
            else
                list.Add(val);
            idx++;
        }
        return list;
    }

    private static List<IReadOnlyList<string>>? GetOptionalStringMatrix(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Array)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be an array of string arrays.", null, compId, specId));
            return null;
        }
        var matrix = new List<IReadOnlyList<string>>();
        int rIdx = 0;
        foreach (var rowEl in el.EnumerateArray())
        {
            if (rowEl.ValueKind != JsonValueKind.Array)
            {
                issues.Add(new($"{path}.{name}[{rIdx}]", "Json.InvalidType", $"Row '{path}.{name}[{rIdx}]' must be a string array.", null, compId, specId));
                rIdx++;
                continue;
            }
            var row = new List<string>();
            int cIdx = 0;
            foreach (var cellEl in rowEl.EnumerateArray())
            {
                if (cellEl.ValueKind != JsonValueKind.String)
                    issues.Add(new($"{path}.{name}[{rIdx}][{cIdx}]", "Json.InvalidType", $"Cell '{path}.{name}[{rIdx}][{cIdx}]' must be a string.", null, compId, specId));
                else
                    row.Add(cellEl.GetString() ?? string.Empty);
                cIdx++;
            }
            matrix.Add(row);
            rIdx++;
        }
        return matrix;
    }

    private static Dictionary<string, string>? GetOptionalLayoutOverrides(
        JsonElement obj,
        string name,
        string path,
        List<SessionIrValidationIssue> issues,
        string? compId,
        string? specId)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new($"{path}.{name}", "Json.InvalidType", $"Field '{path}.{name}' must be a JSON object of string values.", null, compId, specId));
            return null;
        }
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in el.EnumerateObject())
        {
            if (kv.Value.ValueKind != JsonValueKind.String)
                issues.Add(new($"{path}.{name}.{kv.Name}", "Json.InvalidType", $"Layout override '{kv.Name}' must be a string.", null, compId, specId));
            else
                map[kv.Name] = kv.Value.GetString() ?? string.Empty;
        }
        return map;
    }

    private static Error BuildAggregateError(IReadOnlyList<SessionIrValidationIssue> issues)
    {
        var first = issues[0];
        var msg = issues.Count == 1
            ? first.Message
            : $"{first.Message} (+{issues.Count - 1} more validation issue(s))";
        return new Error(first.ErrorCode, msg, ErrorType.Validation, Path: first.Path, Hint: first.Hint,
            Data: new SessionIrValidationErrorData(issues.Count, issues.Take(50).ToList()));
    }
}
