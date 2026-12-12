using System.Text.Json.Serialization;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Workspaces;

public sealed record ApplyWorkspaceSpecCommand(
    string? JsonFilePath,
    string? InlineJson = null,
    string? WorkingDirectory = null,
    bool DryRun = false,
    bool DeferPostPersistLint = false,
    bool Quiet = false,
    bool Verbose = false,
    string? AssetBaseDirectoryOverride = null,
    DeclarativeApplySpec? PreParsedSpec = null);

public sealed record AppliedComponentSummary(
    string P,
    string Id,
    string? Ref,
    string Kind,
    int Count);

public sealed record ApplyWorkspaceSpecResponse(
    string TargetId,
    string EntityKind,
    string StorageDirectory,
    bool CreatedWorkspace,
    bool DryRun,
    IReadOnlyList<AppliedComponentSummary>? Components = null,
    IReadOnlyList<string>? AddedBlockIds = null,
    IReadOnlyList<string>? AddedQuestionIds = null,
    ApplyLintSummary? Lint = null,
    [property: JsonIgnore] StudySession? InMemorySession = null,
    [property: JsonIgnore] Quiz? InMemoryQuiz = null);

public sealed class WorkspaceApplyHandler(
    IIdGenerator idGenerator,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IWorkspaceRepository repository,
    IDeclarativeSpecLoader specLoader,
    IContentInspector contentInspector,
    LintHandler lintHandler)
{
    public async Task<Result<ApplyWorkspaceSpecResponse>> HandleAsync(ApplyWorkspaceSpecCommand command, CancellationToken cancellationToken = default)
    {
        DeclarativeApplySpec spec;
        if (command.PreParsedSpec is not null)
        {
            spec = command.PreParsedSpec;
        }
        else
        {
            var loadRes = command.InlineJson is not null
                ? await specLoader.LoadFromTextAsync(command.InlineJson, cancellationToken)
                : await specLoader.LoadAsync(command.JsonFilePath ?? string.Empty, cancellationToken);
            if (!loadRes.IsSuccess) return loadRes.Error!;
            spec = loadRes.Value;
        }
        var cwd = workingDirectoryProvider.GetCurrentDirectory();
        string jsonDir;
        if (!string.IsNullOrWhiteSpace(command.AssetBaseDirectoryOverride))
        {
            jsonDir = workingDirectoryProvider.NormalizeDirectoryPath(command.AssetBaseDirectoryOverride);
        }
        else if (!string.IsNullOrWhiteSpace(spec.AssetBaseDirectory))
        {
            jsonDir = spec.AssetBaseDirectory;
        }
        else if (command.InlineJson is not null || string.IsNullOrWhiteSpace(command.JsonFilePath))
        {
            jsonDir = cwd;
        }
        else
        {
            var fullSpecPath = Path.GetFullPath(command.JsonFilePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            jsonDir = workingDirectoryProvider.DirectoryExists(fullSpecPath)
                ? fullSpecPath
                : (Path.GetDirectoryName(fullSpecPath) ?? cwd);
        }

        var addedComponents = new List<SessionComponent>();
        var addedBlocks = new List<string>();
        var addedQuestions = new List<string>();
        bool deferLint = !command.DryRun && command.DeferPostPersistLint;

        return await CreateNewWorkspaceAsync(spec, command.WorkingDirectory, command.DryRun, deferLint, command.Quiet, command.Verbose, jsonDir, cwd, addedComponents, addedBlocks, addedQuestions, cancellationToken);
    }

    private async Task<Result<ApplyWorkspaceSpecResponse>> CreateNewWorkspaceAsync(
        DeclarativeApplySpec spec,
        string? workingDirectory,
        bool dryRun,
        bool skipPostPersistLint,
        bool quiet,
        bool verbose,
        string jsonDir,
        string cwd,
        List<SessionComponent> addedComponents,
        List<string> addedBlocks,
        List<string> addedQuestions,
        CancellationToken ct)
    {
        if (spec.Order is { Count: > 0 })
            return new Error("Json.InvalidFieldForType", "Top-level 'order' is only supported in directory manifests ('_session.md' or 'session.json').", ErrorType.Validation);

        var baseDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? Path.Combine(cwd, ".meloberry", "workspaces")
            : workingDirectoryProvider.NormalizeDirectoryPath(workingDirectory);
        var kind = spec.Kind?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(kind))
        {
            if (spec.Components is { Count: > 0 }) kind = "session";
            else if (spec.Blocks is { Count: > 0 }) kind = "article";
            else if (spec.Questions is { Count: > 0 }) kind = "quiz";
            else return new Error("Json.InvalidSpec", "Declarative JSON must specify 'kind' ('session' or 'quiz') or include 'components' / 'questions'.", ErrorType.Validation);
        }

        if (kind == "article")
        {
            if (spec.Components is { Count: > 0 } || spec.Questions is { Count: > 0 })
                return new Error("Json.InvalidFieldForType", "Article spec cannot include 'components' or 'questions'.", ErrorType.Validation);

            spec = spec with
            {
                Kind = "session",
                Title = spec.Title ?? "Study Session",
                Components =
                [
                    new DeclarativeComponentSpec("article", spec.Title, null, spec.Blocks, null, spec.LayoutOverrides, spec.Ref, jsonDir, spec.Links)
                ],
                Blocks = null,
                LayoutOverrides = null,
                Ref = null,
                Links = null
            };
            kind = "session";
        }

        if (kind is "session" or "quiz")
        {
            if (spec.LayoutOverrides is { Count: > 0 })
                return new Error("Json.InvalidFieldForType", "Top-level 'layoutOverrides' belong on components or individual questions, not workspace roots.", ErrorType.Validation);
            if (!string.IsNullOrWhiteSpace(spec.Ref))
                return new Error("Json.InvalidFieldForType", "Top-level 'ref' belongs on components, blocks, or questions, not workspace roots.", ErrorType.Validation);
        }

        if (kind == "session")
        {
            if (spec.Blocks is { Count: > 0 } || spec.Questions is { Count: > 0 })
                return new Error("Json.InvalidFieldForType", "Session JSON cannot place 'blocks' or 'questions' at root; wrap them inside 'components[]'.", ErrorType.Validation);

            var sessionId = idGenerator.NewSessionId();
            var storageDir = dryRun
                ? Path.Combine(Path.GetTempPath(), $"mby_dryrun_{Guid.NewGuid():N}")
                : Path.Combine(baseDir, sessionId);
            if (dryRun) Directory.CreateDirectory(Path.Combine(storageDir, "assets"));

            var sessionRes = StudySession.Create(sessionId, storageDir);
            if (!sessionRes.IsSuccess)
            {
                if (dryRun) CleanupDirectory(storageDir);
                return sessionRes.Error!;
            }
            var session = sessionRes.Value;

            try
            {
                if (!string.IsNullOrWhiteSpace(spec.Title))
                {
                    var nameRes = session.SetName(spec.Title);
                    if (!nameRes.IsSuccess) { CleanupDirectory(storageDir); return nameRes.Error!; }
                }
                if (spec.Description is not null)
                    session.SetDescription(spec.Description);

                var usedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var compsList = spec.Components ?? [];
                var reservedExplicitRefs = CollectExplicitSpecRefs(compsList);
                foreach (var compSpec in compsList)
                {
                    var addCompRes = await AddComponentFromSpecAsync(session, storageDir, compSpec, jsonDir, cwd, usedRefs, reservedExplicitRefs, addedComponents, addedBlocks, addedQuestions, ct);
                    if (!addCompRes.IsSuccess)
                    {
                        CleanupDirectory(storageDir);
                        return addCompRes.Error!;
                    }
                }

                if (dryRun)
                {
                    var report = await lintHandler.LintSessionInMemoryAsync(session, storageDir, ct);
                    return new ApplyWorkspaceSpecResponse(
                        session.Id, "session", Path.Combine(baseDir, sessionId), CreatedWorkspace: false, DryRun: true,
                        Components: MapComponentSummaries(addedComponents),
                        AddedBlockIds: CompactIds(addedBlocks, quiet, verbose),
                        AddedQuestionIds: CompactIds(addedQuestions, quiet, verbose),
                        Lint: new ApplyLintSummary(report.IsClean, report.ErrorCount, report.WarningCount));
                }

                await repository.CreateSessionAsync(session, ct);
                ApplyLintSummary? lintSummary = null;
                if (!skipPostPersistLint)
                {
                    var createdReport = await lintHandler.LintSessionInMemoryAsync(session, storageDir, ct);
                    lintSummary = new ApplyLintSummary(createdReport.IsClean, createdReport.ErrorCount, createdReport.WarningCount);
                }
                return new ApplyWorkspaceSpecResponse(
                    session.Id, "session", storageDir, CreatedWorkspace: true, DryRun: false,
                    Components: MapComponentSummaries(addedComponents),
                    AddedBlockIds: CompactIds(addedBlocks, quiet, verbose),
                    AddedQuestionIds: CompactIds(addedQuestions, quiet, verbose),
                    Lint: lintSummary,
                    InMemorySession: session);
            }
            catch
            {
                CleanupDirectory(storageDir);
                throw;
            }
            finally
            {
                if (dryRun) CleanupDirectory(storageDir);
            }
        }

        if (kind == "quiz")
        {
            if (spec.Components is { Count: > 0 } || spec.Blocks is { Count: > 0 })
                return new Error("Json.InvalidFieldForType", "Quiz JSON cannot include 'components' or article 'blocks'.", ErrorType.Validation);

            var quizType = !string.IsNullOrWhiteSpace(spec.QuizType) ? spec.QuizType : "mixed";

            var quizId = idGenerator.NewQuizId();
            var storageDir = dryRun
                ? Path.Combine(Path.GetTempPath(), $"mby_dryrun_{Guid.NewGuid():N}")
                : Path.Combine(baseDir, quizId);
            if (dryRun) Directory.CreateDirectory(Path.Combine(storageDir, "assets"));

            var quizRes = Quiz.Create(quizId, quizType, storageDir);
            if (!quizRes.IsSuccess)
            {
                if (dryRun) CleanupDirectory(storageDir);
                return quizRes.Error!;
            }
            var quiz = quizRes.Value;

            try
            {
                if (!string.IsNullOrWhiteSpace(spec.Title))
                {
                    var nameRes = quiz.SetName(spec.Title);
                    if (!nameRes.IsSuccess) { CleanupDirectory(storageDir); return nameRes.Error!; }
                }
                if (spec.Description is not null)
                    quiz.SetDescription(spec.Description);

                var usedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var qRes = await AddQuestionsFromSpecsAsync(quiz, storageDir, spec.Questions ?? [], jsonDir, jsonDir, cwd, usedRefs, addedQuestions, ct);
                if (!qRes.IsSuccess)
                {
                    CleanupDirectory(storageDir);
                    return qRes.Error!;
                }

                if (dryRun)
                {
                    var report = await lintHandler.LintQuizInMemoryAsync(quiz, storageDir, ct);
                    return new ApplyWorkspaceSpecResponse(
                        quiz.Id, "quiz", Path.Combine(baseDir, quizId), CreatedWorkspace: false, DryRun: true,
                        AddedQuestionIds: CompactIds(addedQuestions, quiet, verbose),
                        Lint: new ApplyLintSummary(report.IsClean, report.ErrorCount, report.WarningCount));
                }

                await repository.CreateQuizAsync(quiz, ct);
                ApplyLintSummary? lintSummary = null;
                if (!skipPostPersistLint)
                {
                    var createdReport = await lintHandler.LintQuizInMemoryAsync(quiz, storageDir, ct);
                    lintSummary = new ApplyLintSummary(createdReport.IsClean, createdReport.ErrorCount, createdReport.WarningCount);
                }
                return new ApplyWorkspaceSpecResponse(
                    quiz.Id, "quiz", storageDir, CreatedWorkspace: true, DryRun: false,
                    AddedQuestionIds: CompactIds(addedQuestions, quiet, verbose),
                    Lint: lintSummary,
                    InMemoryQuiz: quiz);
            }
            catch
            {
                CleanupDirectory(storageDir);
                throw;
            }
            finally
            {
                if (dryRun) CleanupDirectory(storageDir);
            }
        }

        return new Error("Json.InvalidSpec", $"Unsupported workspace kind '{spec.Kind}'. Use 'session' or 'quiz'.", ErrorType.Validation);
    }


    private async Task<Result> AddComponentFromSpecAsync(
        StudySession session,
        string storageDir,
        DeclarativeComponentSpec compSpec,
        string specRootDir,
        string cwd,
        HashSet<string> usedRefs,
        HashSet<string> reservedExplicitRefs,
        List<SessionComponent> addedComponents,
        List<string> addedBlocks,
        List<string> addedQuestions,
        CancellationToken ct,
        int? insertAtIndex = null)
    {
        var rawKind = compSpec.Kind?.Trim().ToLowerInvariant() ?? string.Empty;
        var effectiveType = rawKind == "quiz"
            ? (string.IsNullOrWhiteSpace(compSpec.QuizType) ? "mixed" : compSpec.QuizType)
            : rawKind;

        var addRes = session.AddComponent(idGenerator.NewComponentId(), effectiveType, insertAtIndex);
        if (!addRes.IsSuccess) return addRes.Error!;
        var comp = addRes.Value;

        if (!string.IsNullOrWhiteSpace(compSpec.Ref))
        {
            var refRes = comp.SetRefKey(compSpec.Ref);
            if (!refRes.IsSuccess) return refRes.Error!;
            if (comp.RefKey is not null && !usedRefs.Add(comp.RefKey))
                return AddressErrors.DuplicateRef(comp.RefKey);
        }
        else
        {
            var seed = !string.IsNullOrWhiteSpace(compSpec.Title) ? compSpec.Title : $"{rawKind}-{session.Components.Count}";
            var fallback = comp.Kind == ComponentKind.Article ? "art" : "quiz";
            var autoGenAvoid = new HashSet<string>(usedRefs, StringComparer.OrdinalIgnoreCase);
            autoGenAvoid.UnionWith(reservedExplicitRefs);
            var autoRef = RefKeyValidator.GenerateSlug(seed, fallback, autoGenAvoid);
            usedRefs.Add(autoRef);
            comp.SetRefKey(autoRef);
        }

        addedComponents.Add(comp);

        if (!string.IsNullOrWhiteSpace(compSpec.Title))
        {
            var tRes = comp.SetTitle(compSpec.Title);
            if (!tRes.IsSuccess) return tRes.Error!;
        }

        if (compSpec.LayoutOverrides is not null)
        {
            foreach (var (prop, val) in compSpec.LayoutOverrides)
            {
                var lRes = comp.SetLayoutOverride(prop, val);
                if (!lRes.IsSuccess) return lRes.Error!;
            }
        }

        var compAssetDir = !string.IsNullOrWhiteSpace(compSpec.SourceDirectory) ? compSpec.SourceDirectory : specRootDir;
        if (comp.Kind == ComponentKind.Article)
        {
            if (compSpec.Questions is { Count: > 0 })
                return new Error("Json.InvalidFieldForType", "Article component cannot specify 'questions[]'.", ErrorType.Validation);

            var blocksRes = await AddBlocksFromSpecsAsync(comp, storageDir, compSpec.Blocks ?? [], compAssetDir, specRootDir, cwd, usedRefs, addedBlocks, ct);
            if (!blocksRes.IsSuccess) return blocksRes.Error!;
            return await AddLinkCardsFromSpecsAsync(comp, storageDir, compSpec.Links ?? [], compAssetDir, specRootDir, cwd, ct);
        }

        if (compSpec.Blocks is { Count: > 0 } || compSpec.Links is { Count: > 0 })
            return new Error("Json.InvalidFieldForType", "Quiz component cannot specify article 'blocks[]' or 'links[]'.", ErrorType.Validation);

        return await AddQuestionsFromSpecsAsync(comp.Quiz!, storageDir, compSpec.Questions ?? [], compAssetDir, specRootDir, cwd, usedRefs, addedQuestions, ct);
    }

    private async Task<Result> AddLinkCardsFromSpecsAsync(
        SessionComponent comp,
        string storageDir,
        IReadOnlyList<DeclarativeLinkCardSpec> links,
        string compAssetDir,
        string specRootDir,
        string cwd,
        CancellationToken ct)
    {
        foreach (var l in links)
        {
            string? storedImg = null;
            if (!string.IsNullOrWhiteSpace(l.ImagePath))
            {
                var imgRes = await JsonQuestionMaterializer.CopyConfinedImageAsync(
                    l.ImagePath, compAssetDir, storageDir, contentInspector, ct, specRootDir, cwd);
                if (!imgRes.IsSuccess) return imgRes.Error!;
                storedImg = imgRes.Value;
            }
            var addRes = comp.AddOrReplaceLinkCard(new ArticleLinkCard(l.Id, l.Title, l.Text, storedImg));
            if (!addRes.IsSuccess) return addRes.Error!;
        }
        return Result.Success();
    }

    private async Task<Result> AddBlocksFromSpecsAsync(
        SessionComponent comp,
        string storageDir,
        IReadOnlyList<DeclarativeArticleBlockSpec> blocks,
        string compAssetDir,
        string specRootDir,
        string cwd,
        HashSet<string> usedRefs,
        List<string> addedBlocks,
        CancellationToken ct,
        int? insertAtIndex = null)
    {
        int? cursor = insertAtIndex;
        foreach (var b in blocks)
        {
            var bKind = b.Kind?.Trim().ToLowerInvariant();
            var blockId = idGenerator.NewArticleBlockId();

            ArticleBlock created;
            if (bKind == "text")
            {
                if (!string.IsNullOrWhiteSpace(b.ImagePath) || !string.IsNullOrWhiteSpace(b.Caption) ||
                    !string.IsNullOrWhiteSpace(b.Alt) || !string.IsNullOrWhiteSpace(b.Tone) ||
                    !string.IsNullOrWhiteSpace(b.Title) || !string.IsNullOrWhiteSpace(b.PayloadJson))
                {
                    return new Error("Json.InvalidFieldForType", "Article text block only supports 'kind', 'text', and optional 'ref'.", ErrorType.Validation);
                }

                var res = comp.AddTextBlock(blockId, b.Text ?? string.Empty, cursor);
                if (!res.IsSuccess) return res.Error!;
                created = res.Value;
            }
            else if (bKind == "image")
            {
                if (!string.IsNullOrWhiteSpace(b.Text) || !string.IsNullOrWhiteSpace(b.Tone) ||
                    !string.IsNullOrWhiteSpace(b.Title) || !string.IsNullOrWhiteSpace(b.PayloadJson))
                    return new Error("Json.InvalidFieldForType", "Article image block cannot specify 'text', 'tone', 'title', or table payload fields.", ErrorType.Validation);
                if (string.IsNullOrWhiteSpace(b.ImagePath))
                    return new Error("Json.InvalidSpec", "Article image block requires 'imagePath'.", ErrorType.Validation);

                var imgRes = await JsonQuestionMaterializer.CopyConfinedImageAsync(b.ImagePath, compAssetDir, storageDir, contentInspector, ct, specRootDir, cwd);
                if (!imgRes.IsSuccess) return imgRes.Error!;
                if (string.IsNullOrWhiteSpace(imgRes.Value))
                    return new Error("Json.InvalidSpec", "Article image block requires a valid 'imagePath'.", ErrorType.Validation);

                var res = comp.AddImageBlock(blockId, imgRes.Value, cursor, caption: b.Caption, alt: b.Alt);
                if (!res.IsSuccess) return res.Error!;
                created = res.Value;
            }
            else if (bKind == "callout")
            {
                if (!string.IsNullOrWhiteSpace(b.ImagePath) || !string.IsNullOrWhiteSpace(b.Caption) ||
                    !string.IsNullOrWhiteSpace(b.Alt) || !string.IsNullOrWhiteSpace(b.PayloadJson))
                    return new Error("Json.InvalidFieldForType", "Article callout block cannot specify 'imagePath', 'caption', 'alt', or table payload fields.", ErrorType.Validation);

                CalloutTone tone = CalloutTone.Pearl;
                if (!string.IsNullOrWhiteSpace(b.Tone) && !ArticleBlock.TryParseCalloutTone(b.Tone, out tone))
                    return ArticleErrors.InvalidCalloutTone(b.Tone);

                var res = comp.AddCalloutBlock(blockId, tone, b.Text ?? string.Empty, b.Title, cursor);
                if (!res.IsSuccess) return res.Error!;
                created = res.Value;
            }
            else if (bKind == "table")
            {
                if (!string.IsNullOrWhiteSpace(b.Text) || !string.IsNullOrWhiteSpace(b.ImagePath) ||
                    !string.IsNullOrWhiteSpace(b.Alt) || !string.IsNullOrWhiteSpace(b.Tone))
                    return new Error("Json.InvalidFieldForType", "Article table block cannot specify 'text', 'imagePath', 'alt', or 'tone'.", ErrorType.Validation);

                if (!PayloadCodec.TryDeserialize<TableBlockPayload>(b.PayloadJson, out var tablePayload) || tablePayload is null)
                    return ArticleErrors.InvalidTablePayload("Table block requires valid 'headers' and 'rows' data.");

                var canonicalJson = PayloadCodec.Serialize(tablePayload);
                var res = comp.AddTableBlock(blockId, canonicalJson, tablePayload.Title ?? b.Title, cursor);
                if (!res.IsSuccess) return res.Error!;
                created = res.Value;
            }
            else if (bKind == "diagram-explore")
            {
                if (!string.IsNullOrWhiteSpace(b.Text) || !string.IsNullOrWhiteSpace(b.Tone))
                    return new Error("Json.InvalidFieldForType", "Article diagram-explore block cannot specify 'text' or 'tone'.", ErrorType.Validation);

                if (!PayloadCodec.TryDeserialize<DiagramExplorePayload>(b.PayloadJson, out var parsedDiag) || parsedDiag is null)
                    return ArticleErrors.InvalidDiagramExplorePayload("Diagram Explorer block requires valid payload data.");

                var rawImgPath = !string.IsNullOrWhiteSpace(parsedDiag.ImagePath) ? parsedDiag.ImagePath : b.ImagePath;
                if (string.IsNullOrWhiteSpace(rawImgPath))
                    return new Error("Json.InvalidSpec", "Article diagram-explore block requires 'imagePath'.", ErrorType.Validation);

                var imgRes = await JsonQuestionMaterializer.CopyConfinedImageAsync(
                    rawImgPath, compAssetDir, storageDir, contentInspector, ct, specRootDir, cwd);
                if (!imgRes.IsSuccess) return imgRes.Error!;
                if (string.IsNullOrWhiteSpace(imgRes.Value))
                    return new Error("Json.InvalidSpec", "Article diagram-explore block requires a valid 'imagePath'.", ErrorType.Validation);

                var diagTitle = parsedDiag.Title ?? b.Title;
                var diagCaption = parsedDiag.Caption ?? b.Caption;
                var canonicalDiagRes = await DiagramExploreMaterializer.MaterializeCanonicalPayloadAsync(
                    parsedDiag, imgRes.Value, diagTitle, diagCaption, compAssetDir, specRootDir, cwd, ct);
                if (!canonicalDiagRes.IsSuccess) return canonicalDiagRes.Error!;

                var res = comp.AddDiagramExploreBlock(blockId, imgRes.Value, canonicalDiagRes.Value, diagTitle, diagCaption, b.Alt, cursor);
                if (!res.IsSuccess) return res.Error!;
                created = res.Value;
            }
            else if (bKind == "reveal")
            {
                if (!string.IsNullOrWhiteSpace(b.Text) || !string.IsNullOrWhiteSpace(b.ImagePath) ||
                    !string.IsNullOrWhiteSpace(b.Caption) || !string.IsNullOrWhiteSpace(b.Alt) ||
                    !string.IsNullOrWhiteSpace(b.Tone))
                {
                    return new Error("Json.InvalidFieldForType", "Article reveal block cannot specify 'text', 'imagePath', 'caption', 'alt', or 'tone'.", ErrorType.Validation);
                }

                if (!PayloadCodec.TryDeserialize<RevealBlockPayload>(b.PayloadJson, out var parsedRev) || parsedRev is null)
                    return ArticleErrors.InvalidRevealPayload("Reveal block requires valid steps payload data.");

                var revTitle = parsedRev.Title ?? b.Title;
                var revSteps = (parsedRev.Steps ?? [])
                    .Where(s => s is not null)
                    .Select((s, idx) => new RevealStep(idx, s.Heading?.Trim() ?? string.Empty, s.Body?.Trim() ?? string.Empty))
                    .ToList();
                var canonicalRev = PayloadCodec.Serialize(new RevealBlockPayload(
                    string.IsNullOrWhiteSpace(revTitle) ? null : revTitle.Trim(),
                    parsedRev.ShowFirst,
                    revSteps));

                var res = comp.AddRevealBlock(blockId, canonicalRev, revTitle, cursor);
                if (!res.IsSuccess) return res.Error!;
                created = res.Value;
            }
            else
            {
                return new Error("Json.InvalidSpec", $"Unsupported article block kind '{b.Kind}'. Use 'text', 'image', 'callout', 'table', 'diagram-explore', or 'reveal'.", ErrorType.Validation);
            }

            if (cursor.HasValue) cursor++;

            if (!string.IsNullOrWhiteSpace(b.Ref))
            {
                var refRes = created.SetRefKey(b.Ref);
                if (!refRes.IsSuccess) return refRes.Error!;
                if (created.RefKey is not null && !usedRefs.Add(created.RefKey))
                    return AddressErrors.DuplicateRef(created.RefKey);
            }

            addedBlocks.Add(blockId);
        }
        return Result.Success();
    }

    private async Task<Result> AddQuestionsFromSpecsAsync(
        Quiz quiz,
        string storageDir,
        IReadOnlyList<JsonQuestionSpec> questions,
        string compAssetDir,
        string specRootDir,
        string cwd,
        HashSet<string> usedRefs,
        List<string> addedQuestions,
        CancellationToken ct,
        int? insertAtIndex = null)
    {
        int? cursor = insertAtIndex;
        foreach (var qSpec in questions)
        {
            var qId = idGenerator.NewQuestionId();
            var matRes = await JsonQuestionMaterializer.MaterializeAsync(
                qId, quiz.Id, quiz.Questions.Count + 1, qSpec, compAssetDir, storageDir, contentInspector, ct, specRootDir, cwd);
            if (!matRes.IsSuccess) return matRes.Error!;

            if (matRes.Value.RefKey is not null && !usedRefs.Add(matRes.Value.RefKey))
                return AddressErrors.DuplicateRef(matRes.Value.RefKey);

            var insRes = quiz.InsertQuestion(matRes.Value, cursor);
            if (!insRes.IsSuccess) return insRes.Error!;
            if (cursor.HasValue) cursor++;
            addedQuestions.Add(qId);
        }
        return Result.Success();
    }

    private static IReadOnlyList<string>? CompactIds(List<string> ids, bool quiet, bool verbose)
    {
        if (quiet || ids.Count == 0) return null;
        if (!verbose && ids.Count > 10) return null;
        return ids;
    }

    private static HashSet<string> CollectExplicitSpecRefs(IReadOnlyList<DeclarativeComponentSpec> components)
    {
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static void TryReserve(string? raw, HashSet<string> set)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var res = RefKeyValidator.ValidateAndNormalize(raw);
            if (res.IsSuccess && res.Value is not null) set.Add(res.Value);
        }

        foreach (var c in components)
        {
            TryReserve(c.Ref, reserved);
            if (c.Blocks is not null)
                foreach (var b in c.Blocks)
                    TryReserve(b.Ref, reserved);
            if (c.Questions is not null)
                foreach (var q in c.Questions)
                    TryReserve(q.Ref, reserved);
        }
        return reserved;
    }

    private static List<AppliedComponentSummary> MapComponentSummaries(List<SessionComponent> components) =>
        components.Select(c => new AppliedComponentSummary(
            $"c{c.Index}",
            c.Id,
            c.RefKey,
            c.Kind == ComponentKind.Article ? "article" : $"quiz:{c.Quiz!.Type.ToString().ToLowerInvariant()}",
            c.Kind == ComponentKind.Article ? c.ArticleBlocks.Count : c.Quiz?.Questions.Count ?? 0)).ToList();

    private static void CleanupDirectory(string storageDir) =>
        TemporaryWorkspaceCleanup.TryDeleteDirectory(storageDir);
}
