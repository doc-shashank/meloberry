using System.Text.Json;
using Meloberry.Application.ContentSpecs;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure.ContentSpecs.Parsers;
using static Meloberry.Infrastructure.ContentSpecs.Parsers.SessionIrJsonReader;

namespace Meloberry.Infrastructure.ContentSpecs;

/// <summary>
/// Strict JSON Session IR loader (<c>schemaVersion: "0.0"</c>) with plain Markdown
/// <c>bodyFile</c> support, disallowed unmapped properties, multi-error JSON path reporting,
/// and per-spec parser dispatch via <see cref="SessionIrSpecParserRegistry"/>.
/// </summary>
public sealed class SessionIrLoader : ISessionIrLoader
{
    private static readonly JsonDocumentOptions StrictJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    private static readonly HashSet<string> RootKeys = new(StringComparer.Ordinal)
        { "schemaVersion", "title", "description", "subject", "topic", "components" };
    private static readonly HashSet<string> ComponentKeys = new(StringComparer.Ordinal)
        { "id", "kind", "title", "quizType", "layoutOverrides", "specs" };
    private static readonly HashSet<string> SpecKeys = new(StringComparer.Ordinal)
        { "id", "topic", "subtype", "notes", "bodyFile", "data", "layoutOverrides", "stageIndex" };

    private readonly SessionIrSpecParserRegistry _registry;

    public SessionIrLoader() : this(SessionIrSpecParserRegistry.Default) { }

    internal SessionIrLoader(SessionIrSpecParserRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    public async Task<SessionIrLoadResult> LoadFileAsync(
        string sessionJsonPath,
        string? workspaceDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var issues = new List<SessionIrValidationIssue>();
        if (string.IsNullOrWhiteSpace(sessionJsonPath))
        {
            issues.Add(new("$", "File.NotFound", "Session IR file path cannot be empty."));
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
            issues.Add(new("$", "File.NotFound", $"Session IR file '{sessionJsonPath}' was not found."));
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
            await ParseQuizSpecAsync(normTopic, data, bodyFile, baseDir, refKey, layoutOverrides, "$", "$", refKey ?? normTopic, questions, issues, cancellationToken);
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

            var schemaVersion = GetRequiredString(root, "schemaVersion", "$", issues, null, null, $"Session IR requires '\"schemaVersion\": \"{ProtocolVersions.SessionIrSchemaVersion}\"'.");
            if (schemaVersion is not null && !string.Equals(schemaVersion, ProtocolVersions.SessionIrSchemaVersion, StringComparison.Ordinal))
                issues.Add(new("$.schemaVersion", "Json.UnsupportedSchemaVersion", $"Unsupported schemaVersion '{schemaVersion}'. Expected '{ProtocolVersions.SessionIrSchemaVersion}'."));

            var title = GetRequiredString(root, "title", "$", issues, null, null, "Session IR requires a non-empty 'title'.");
            var description = GetOptionalString(root, "description", "$", issues, null, null);
            var subject = GetOptionalString(root, "subject", "$", issues, null, null);
            var topic = GetOptionalString(root, "topic", "$", issues, null, null);

            if (!root.TryGetProperty("components", out var compsEl) || compsEl.ValueKind != JsonValueKind.Array)
            {
                issues.Add(new("$.components", "Json.InvalidSpec", "Session IR requires a 'components' array."));
                return new(null, null, issues);
            }

            var declComponents = new List<DeclarativeComponentSpec>();
            var docComponents = new List<SessionIrComponentDocument>();
            var usedCompIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedSessionRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
                var kindRaw = GetRequiredString(compEl, "kind", compPath, issues, compIdRaw, null, "Component requires explicit 'kind' ('article', 'quiz', or 'caseStudy').");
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
                bool isCaseStudy = string.Equals(kindRaw, "caseStudy", StringComparison.Ordinal) ||
                                   string.Equals(kindRaw, "case-study", StringComparison.OrdinalIgnoreCase);
                if (kindRaw is not null && !isArticle && !isQuiz && !isCaseStudy)
                    issues.Add(new($"{compPath}.kind", "Json.InvalidSpec", $"Invalid component kind '{kindRaw}'. Expected 'article', 'quiz', or 'caseStudy'.", null, normalizedCompId, null));

                if ((isArticle || isCaseStudy) && quizTypeRaw is not null)
                    issues.Add(new($"{compPath}.quizType", "Json.InvalidFieldForType", $"{(isCaseStudy ? "CaseStudy" : "Article")} component cannot specify 'quizType'.", null, normalizedCompId, null));
                if (isQuiz && quizTypeRaw is not null && quizTypeRaw is not ("mcq" or "flashcard" or "mixed"))
                    issues.Add(new($"{compPath}.quizType", "Json.InvalidSpec", $"Invalid quizType '{quizTypeRaw}'. Expected 'mcq', 'flashcard', or 'mixed'.", null, normalizedCompId, null));

                var effectiveCompId = normalizedCompId ?? (isQuiz ? $"q{cIdx + 1}" : (isCaseStudy ? $"case_{cIdx + 1}" : $"a{cIdx + 1}"));
                usedSessionRefs.Add(effectiveCompId);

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
                    int stageIndex = 0;
                    if (specEl.TryGetProperty("stageIndex", out var stageEl) && stageEl.ValueKind == JsonValueKind.Number && stageEl.TryGetInt32(out var parsedStage))
                        stageIndex = Math.Max(0, parsedStage);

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
                    bool dupInComp = !usedSpecIds.Add(effectiveSpecId);
                    if (dupInComp)
                    {
                        issues.Add(new($"{specPath}.id", "Json.DuplicateId", $"Duplicate spec id '{effectiveSpecId}' in component '{effectiveCompId}'.", null, effectiveCompId, effectiveSpecId));
                    }
                    else if (!string.Equals(normTopic, "link", StringComparison.OrdinalIgnoreCase) && !usedSessionRefs.Add(effectiveSpecId))
                    {
                        issues.Add(new(
                            $"{specPath}.id",
                            "Address.DuplicateRef",
                            $"Duplicate ref '{effectiveSpecId}' across session (component '{effectiveCompId}'). Spec IDs must be unique across all components.",
                            "Assign a unique 'id' to each block/question or use component-prefixed IDs.",
                            effectiveCompId,
                            effectiveSpecId));
                    }

                    if (isArticle)
                    {
                        if (specOverrides is { Count: > 0 })
                            issues.Add(new($"{specPath}.layoutOverrides", "Json.InvalidFieldForType", "Article specs cannot specify 'layoutOverrides'; place layoutOverrides on the article component.", null, effectiveCompId, effectiveSpecId));

                        if (!ContentTopicCatalog.IsArticleTopic(normTopic))
                        {
                            var hint = ContentTopicCatalog.IsQuizTopic(normTopic)
                                ? $"Topic '{normTopic}' is quiz-only; place it inside a 'quiz' or 'caseStudy' component."
                                : $"Valid article topics: {string.Join(", ", ContentTopicCatalog.ArticleTopics)}.";
                            issues.Add(new($"{specPath}.topic", "Draft.InvalidTopic", $"Topic '{normTopic}' is not valid for article component '{effectiveCompId}'.", hint, effectiveCompId, effectiveSpecId));
                        }
                        else
                        {
                            int prevCount = blocks.Count;
                            await ParseArticleSpecAsync(normTopic, dataEl, bodyFile, baseDir, validatedSpecRef, specPath, effectiveCompId, effectiveSpecId, blocks, links, issues, ct);
                            if (stageIndex > 0)
                                for (int bi = prevCount; bi < blocks.Count; bi++) blocks[bi] = blocks[bi] with { StageIndex = stageIndex };
                        }
                    }
                    else if (isQuiz)
                    {
                        if (!ContentTopicCatalog.IsQuizTopic(normTopic))
                        {
                            var hint = ContentTopicCatalog.IsArticleTopic(normTopic)
                                ? $"Topic '{normTopic}' is article-only; place it inside an 'article' or 'caseStudy' component."
                                : $"Valid quiz topics: {string.Join(", ", ContentTopicCatalog.QuizTopics)}.";
                            issues.Add(new($"{specPath}.topic", "Draft.InvalidTopic", $"Topic '{normTopic}' is not valid for quiz component '{effectiveCompId}'.", hint, effectiveCompId, effectiveSpecId));
                        }
                        else
                        {
                            int prevCount = questions.Count;
                            await ParseQuizSpecAsync(normTopic, dataEl, bodyFile, baseDir, validatedSpecRef, specOverrides, specPath, effectiveCompId, effectiveSpecId, questions, issues, ct);
                            if (stageIndex > 0)
                                for (int qi = prevCount; qi < questions.Count; qi++) questions[qi] = questions[qi] with { StageIndex = stageIndex };
                        }
                    }
                    else if (isCaseStudy)
                    {
                        if (ContentTopicCatalog.IsArticleTopic(normTopic))
                        {
                            if (specOverrides is { Count: > 0 })
                                issues.Add(new($"{specPath}.layoutOverrides", "Json.InvalidFieldForType", "Case vignette blocks cannot specify 'layoutOverrides'; place layoutOverrides on the caseStudy component.", null, effectiveCompId, effectiveSpecId));
                            int prevCount = blocks.Count;
                            await ParseArticleSpecAsync(normTopic, dataEl, bodyFile, baseDir, validatedSpecRef, specPath, effectiveCompId, effectiveSpecId, blocks, links, issues, ct);
                            if (stageIndex > 0)
                                for (int bi = prevCount; bi < blocks.Count; bi++) blocks[bi] = blocks[bi] with { StageIndex = stageIndex };
                        }
                        else if (ContentTopicCatalog.IsQuizTopic(normTopic))
                        {
                            int prevCount = questions.Count;
                            await ParseQuizSpecAsync(normTopic, dataEl, bodyFile, baseDir, validatedSpecRef, specOverrides, specPath, effectiveCompId, effectiveSpecId, questions, issues, ct);
                            if (stageIndex > 0)
                                for (int qi = prevCount; qi < questions.Count; qi++) questions[qi] = questions[qi] with { StageIndex = stageIndex };
                        }
                        else
                        {
                            issues.Add(new($"{specPath}.topic", "Draft.InvalidTopic", $"Topic '{normTopic}' is not valid for caseStudy component '{effectiveCompId}'.",
                                $"Valid caseStudy topics: {string.Join(", ", ContentTopicCatalog.AllTopics)}.", effectiveCompId, effectiveSpecId));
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

                if (isArticle || isQuiz || isCaseStudy)
                {
                    var canonicalKind = isQuiz ? "quiz" : (isCaseStudy ? "caseStudy" : "article");
                    declComponents.Add(new DeclarativeComponentSpec(
                        Kind: canonicalKind,
                        Title: compTitle ?? effectiveCompId,
                        QuizType: isQuiz ? (quizTypeRaw ?? "mixed") : (isCaseStudy ? "mixed" : null),
                        Blocks: (isArticle || isCaseStudy) ? blocks : null,
                        Questions: (isQuiz || isCaseStudy) ? questions : null,
                        LayoutOverrides: compLayoutOverrides,
                        Ref: normalizedCompId,
                        SourceDirectory: baseDir,
                        Links: (isArticle || isCaseStudy) && links.Count > 0 ? links : null));

                    if (workspaceDirForDraft is not null)
                    {
                        docComponents.Add(new SessionIrComponentDocument(
                            Id: effectiveCompId,
                            Kind: canonicalKind,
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
                    AssetBaseDirectory: baseDir,
                    Subject: subject,
                    Topic: topic)
                : null;

            SessionIrDocument? irDoc = workspaceDirForDraft is not null
                ? new SessionIrDocument(
                    Title: title ?? "Study Module",
                    Description: description,
                    Components: docComponents,
                    Subject: subject,
                    Topic: topic)
                : null;

            return new SessionIrLoadResult(applySpec, irDoc, issues);
        }
    }

    private async Task ParseArticleSpecAsync(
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

        if (_registry.TryGetArticleParser(topic, out var parser))
        {
            int beforeCount = blocks.Count;
            parser.Parse(new ArticleSpecParseContext(
                Data: data,
                LoadedBody: loadedBody,
                RefKey: refKey,
                SpecPath: specPath,
                DataPath: dataPath,
                CompId: compId,
                SpecId: specId,
                Blocks: blocks,
                Links: links,
                Issues: issues));

            var citation = TryParseSourceCitation(data);
            if (citation is not null)
            {
                for (int i = beforeCount; i < blocks.Count; i++)
                    blocks[i] = blocks[i] with { SourceCitation = citation };
            }
        }
    }

    private async Task ParseQuizSpecAsync(
        string topic,
        JsonElement? data,
        string? bodyFile,
        string baseDir,
        string? refKey,
        Dictionary<string, string>? layoutOverrides,
        string specPath,
        string compId,
        string specId,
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

        if (_registry.TryGetQuizParser(topic, out var parser))
        {
            int beforeCount = questions.Count;
            parser.Parse(new QuizSpecParseContext(
                Data: d,
                LoadedBody: loadedBody,
                RefKey: refKey,
                LayoutOverrides: layoutOverrides,
                SpecPath: specPath,
                DataPath: dataPath,
                CompId: compId,
                SpecId: specId,
                Questions: questions,
                Issues: issues,
                Registry: _registry));

            var citation = TryParseSourceCitation(d);
            if (citation is not null)
            {
                for (int i = beforeCount; i < questions.Count; i++)
                    questions[i] = questions[i] with { SourceCitation = citation };
            }
        }
    }

    private static SourceCitation? TryParseSourceCitation(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } obj)
            return null;
        if (!obj.TryGetProperty("sourceCitation", out var el) || el.ValueKind != JsonValueKind.Object)
            return null;

        int pageNumber = 0;
        if (el.TryGetProperty("pageNumber", out var pnEl) && pnEl.ValueKind == JsonValueKind.Number && pnEl.TryGetInt32(out var pn))
            pageNumber = pn;
        if (pageNumber < 1)
            return null;

        string? documentId = el.TryGetProperty("documentId", out var dEl) && dEl.ValueKind == JsonValueKind.String ? dEl.GetString() : null;
        string? sourceTitle = el.TryGetProperty("sourceTitle", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
        string? sourcePath = el.TryGetProperty("sourcePath", out var pEl) && pEl.ValueKind == JsonValueKind.String ? pEl.GetString() : null;
        string? figureId = el.TryGetProperty("figureId", out var fEl) && fEl.ValueKind == JsonValueKind.String ? fEl.GetString() : null;

        double[]? region = null;
        if (el.TryGetProperty("region", out var rEl) && rEl.ValueKind == JsonValueKind.Array && rEl.GetArrayLength() == 4)
        {
            var arr = new double[4];
            bool ok = true;
            int idx = 0;
            foreach (var item in rEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out arr[idx++]))
                {
                    ok = false;
                    break;
                }
            }
            if (ok) region = arr;
        }

        return SourceCitation.TryCreate(pageNumber, documentId, sourceTitle, sourcePath, figureId, region);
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
