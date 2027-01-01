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
    DeclarativeApplySpec? PreParsedSpec = null,
    string? ExistingSessionId = null,
    bool FailOnLintErrors = false);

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
    [property: JsonIgnore] LintReportResponse? LintReport = null);

public sealed class WorkspaceApplyHandler(
    IIdGenerator idGenerator,
    IWorkingDirectoryProvider workingDirectoryProvider,
    IStoragePathProvider storagePathProvider,
    IWorkspaceRepository repository,
    ISessionIrLoader sessionIrLoader,
    IContentInspector contentInspector,
    ISidecarFileReader sidecarFileReader,
    LintHandler lintHandler,
    IEntityLayoutOverrideValidator layoutOverrideValidator,
    IUploadVaultStore? uploadVaultStore = null)
{
    public async Task<Result<ApplyWorkspaceSpecResponse>> HandleAsync(ApplyWorkspaceSpecCommand command, CancellationToken cancellationToken = default)
    {
        var cwd = workingDirectoryProvider.GetCurrentDirectory();
        DeclarativeApplySpec spec;
        if (command.PreParsedSpec is not null)
        {
            spec = command.PreParsedSpec;
        }
        else
        {
            var inlineBaseDir = !string.IsNullOrWhiteSpace(command.AssetBaseDirectoryOverride)
                ? workingDirectoryProvider.NormalizeDirectoryPath(command.AssetBaseDirectoryOverride)
                : cwd;
            var loadRes = command.InlineJson is not null
                ? await sessionIrLoader.LoadJsonAsync(command.InlineJson, inlineBaseDir, cancellationToken: cancellationToken)
                : await sessionIrLoader.LoadFileAsync(command.JsonFilePath ?? string.Empty, cancellationToken: cancellationToken);
            if (!loadRes.IsSuccess)
            {
                var first = loadRes.Issues[0];
                var msg = loadRes.Issues.Count == 1
                    ? $"{first.Path}: {first.Message}"
                    : $"{first.Path}: {first.Message} (+{loadRes.Issues.Count - 1} more validation issue(s))";
                var errorType = first.ErrorCode.EndsWith(".NotFound", StringComparison.Ordinal)
                    ? ErrorType.NotFound
                    : ErrorType.Validation;
                return new Error(first.ErrorCode, msg, errorType, Path: first.Path, Hint: first.Hint);
            }
            spec = loadRes.Spec!;
        }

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

        bool deferLint = !command.DryRun && command.DeferPostPersistLint;
        return await MaterializeAndPersistSessionAsync(spec, command, deferLint, jsonDir, cancellationToken);
    }

    private async Task<Result<ApplyWorkspaceSpecResponse>> MaterializeAndPersistSessionAsync(
        DeclarativeApplySpec spec,
        ApplyWorkspaceSpecCommand command,
        bool skipPostPersistLint,
        string jsonDir,
        CancellationToken ct)
    {
        if (spec.Blocks is { Count: > 0 } || spec.Questions is { Count: > 0 })
            return new Error("Json.InvalidFieldForType", "Session JSON cannot place 'blocks' or 'questions' at root; wrap them inside 'components[]'.", ErrorType.Validation);

        bool isUpdatingExisting = !string.IsNullOrWhiteSpace(command.ExistingSessionId);
        string sessionId;
        if (isUpdatingExisting)
        {
            var idCheck = SessionIdValidator.Validate(command.ExistingSessionId);
            if (!idCheck.IsSuccess)
                return idCheck.Error!;
            sessionId = idCheck.Value;
        }
        else
        {
            sessionId = idGenerator.NewSessionId();
        }

        string finalStorageDir;
        bool alreadyExisted = false;
        if (isUpdatingExisting)
        {
            var existingEntry = await repository.GetCatalogEntryAsync(sessionId, ct);
            if (existingEntry is not null)
            {
                finalStorageDir = existingEntry.StorageDirectory;
                alreadyExisted = true;
            }
            else if (!string.IsNullOrWhiteSpace(command.WorkingDirectory))
            {
                finalStorageDir = workingDirectoryProvider.NormalizeDirectoryPath(command.WorkingDirectory);
                alreadyExisted = File.Exists(Path.Combine(finalStorageDir, $"{sessionId}.db"));
            }
            else
            {
                if (!PathConfinement.TryResolveInside(storagePathProvider.SessionsDirectory, sessionId, out var confinedDir))
                    return new Error("Session.InvalidId", $"Session ID '{sessionId}' resolves outside the sessions directory.", ErrorType.Validation);
                finalStorageDir = confinedDir;
                alreadyExisted = File.Exists(Path.Combine(finalStorageDir, $"{sessionId}.db"));
            }

            if (!alreadyExisted)
                return SessionErrors.NotFound(sessionId);
        }
        else
        {
            var baseDir = string.IsNullOrWhiteSpace(command.WorkingDirectory)
                ? storagePathProvider.SessionsDirectory
                : workingDirectoryProvider.NormalizeDirectoryPath(command.WorkingDirectory);
            finalStorageDir = Path.Combine(baseDir, sessionId);
        }

        var storageDir = command.DryRun
            ? Path.Combine(Path.GetTempPath(), $"mby_dryrun_{Guid.NewGuid():N}")
            : finalStorageDir;
        if (command.DryRun) Directory.CreateDirectory(Path.Combine(storageDir, "assets"));

        bool shouldCleanupOnFailure = command.DryRun || !alreadyExisted;
        var sessionRes = StudySession.Create(sessionId, storageDir);
        if (!sessionRes.IsSuccess)
        {
            if (shouldCleanupOnFailure) CleanupDirectory(storageDir);
            return sessionRes.Error!;
        }
        var session = sessionRes.Value;

        var addedComponents = new List<SessionComponent>();
        var addedBlocks = new List<string>();
        var addedQuestions = new List<string>();

        try
        {
            if (!string.IsNullOrWhiteSpace(spec.Title))
            {
                var nameRes = session.SetName(spec.Title);
                if (!nameRes.IsSuccess) { if (shouldCleanupOnFailure) CleanupDirectory(storageDir); return nameRes.Error!; }
            }
            if (spec.Description is not null)
            {
                var descRes = session.SetDescription(spec.Description);
                if (!descRes.IsSuccess) { if (shouldCleanupOnFailure) CleanupDirectory(storageDir); return descRes.Error!; }
            }
            if (!string.IsNullOrWhiteSpace(spec.Subject) || !string.IsNullOrWhiteSpace(spec.Topic))
                session.SetTaxonomy(spec.Subject, spec.Topic);

            var usedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var compsList = spec.Components ?? [];
            var reservedExplicitRefs = CollectExplicitSpecRefs(compsList);
            var vaultSessionId = command.DryRun ? null : sessionId;

            foreach (var compSpec in compsList)
            {
                var addCompRes = await AddComponentFromSpecAsync(
                    session, storageDir, compSpec, jsonDir, usedRefs, reservedExplicitRefs,
                    addedComponents, addedBlocks, addedQuestions, vaultSessionId, ct);
                if (!addCompRes.IsSuccess)
                {
                    if (shouldCleanupOnFailure) CleanupDirectory(storageDir);
                    return addCompRes.Error!;
                }
            }

            if (command.DryRun)
            {
                var report = await lintHandler.LintSessionInMemoryAsync(session, storageDir, ct);
                return new ApplyWorkspaceSpecResponse(
                    session.Id, "session", finalStorageDir, CreatedWorkspace: false, DryRun: true,
                    Components: MapComponentSummaries(addedComponents),
                    AddedBlockIds: CompactIds(addedBlocks, command.Quiet, command.Verbose),
                    AddedQuestionIds: CompactIds(addedQuestions, command.Quiet, command.Verbose),
                    Lint: new ApplyLintSummary(report.IsClean, report.ErrorCount, report.WarningCount),
                    LintReport: report);
            }

            ApplyLintSummary? lintSummary = null;
            LintReportResponse? createdReport = null;
            if (!skipPostPersistLint)
            {
                createdReport = await lintHandler.LintSessionInMemoryAsync(session, storageDir, ct, checkAssetDirectory: false);
                if (command.FailOnLintErrors && createdReport.ErrorCount > 0)
                {
                    if (shouldCleanupOnFailure) CleanupDirectory(storageDir);
                    return LintHandler.FailLint(session.Id, createdReport);
                }
                lintSummary = new ApplyLintSummary(createdReport.IsClean, createdReport.ErrorCount, createdReport.WarningCount);
            }

            if (isUpdatingExisting)
                await repository.SaveSessionAsync(session, ct);
            else
                await repository.CreateSessionAsync(session, ct);

            return new ApplyWorkspaceSpecResponse(
                session.Id, "session", storageDir, CreatedWorkspace: !alreadyExisted, DryRun: false,
                Components: MapComponentSummaries(addedComponents),
                AddedBlockIds: CompactIds(addedBlocks, command.Quiet, command.Verbose),
                AddedQuestionIds: CompactIds(addedQuestions, command.Quiet, command.Verbose),
                Lint: lintSummary,
                InMemorySession: session,
                LintReport: createdReport);
        }
        catch
        {
            if (shouldCleanupOnFailure) CleanupDirectory(storageDir);
            throw;
        }
        finally
        {
            if (command.DryRun) CleanupDirectory(storageDir);
        }
    }

    private async Task<Result> AddComponentFromSpecAsync(
        StudySession session,
        string storageDir,
        DeclarativeComponentSpec compSpec,
        string specRootDir,
        HashSet<string> usedRefs,
        HashSet<string> reservedExplicitRefs,
        List<SessionComponent> addedComponents,
        List<string> addedBlocks,
        List<string> addedQuestions,
        string? vaultSessionId,
        CancellationToken ct)
    {
        var kindStr = compSpec.Kind?.Trim().ToLowerInvariant();
        ComponentKind kind;
        QuizType? quizType = null;

        if (kindStr == "article")
        {
            kind = ComponentKind.Article;
        }
        else if (kindStr == "quiz")
        {
            kind = ComponentKind.Quiz;
            if (!string.IsNullOrWhiteSpace(compSpec.QuizType))
            {
                if (!Quiz.TryParseQuizType(compSpec.QuizType, out var parsedQt))
                    return QuizErrors.InvalidType(compSpec.QuizType);
                quizType = parsedQt;
            }
            else
            {
                quizType = QuizType.Mixed;
            }
        }
        else if (kindStr is "casestudy" or "case-study" or "case_study")
        {
            kind = ComponentKind.CaseStudy;
            quizType = QuizType.Mixed;
        }
        else
        {
            return new Error("Json.InvalidSpec", $"Unsupported component kind '{compSpec.Kind}'. Use 'article', 'quiz', or 'caseStudy'.", ErrorType.Validation);
        }

        var compId = idGenerator.NewComponentId();
        var compRes = session.AddComponent(compId, kind, quizType);
        if (!compRes.IsSuccess) return compRes.Error!;
        var comp = compRes.Value;

        if (!string.IsNullOrWhiteSpace(compSpec.Ref))
        {
            var refRes = comp.SetRefKey(compSpec.Ref);
            if (!refRes.IsSuccess) return refRes.Error!;
            if (comp.RefKey is not null && !usedRefs.Add(comp.RefKey))
                return AddressErrors.DuplicateRef(comp.RefKey);
        }
        else
        {
            var seed = !string.IsNullOrWhiteSpace(compSpec.Title)
                ? compSpec.Title
                : kind switch
                {
                    ComponentKind.Article => "article",
                    ComponentKind.CaseStudy => "case",
                    _ => "quiz"
                };
            var fallback = kind switch
            {
                ComponentKind.Article => "article",
                ComponentKind.CaseStudy => "case",
                _ => "quiz"
            };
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
                var lRes = comp.SetLayoutOverride(prop, val, layoutOverrideValidator);
                if (!lRes.IsSuccess) return lRes.Error!;
            }
        }

        var compAssetDir = !string.IsNullOrWhiteSpace(compSpec.SourceDirectory) ? compSpec.SourceDirectory : specRootDir;
        Task<Result<string?>> ResolveImageAsync(string? rawPath, CancellationToken token) =>
            WorkspaceAssetStaging.CopyConfinedImageAsync(
                rawPath, compAssetDir, storageDir, contentInspector, token, specRootDir, uploadVaultStore, vaultSessionId);

        if (comp.Kind == ComponentKind.Article && compSpec.Questions is { Count: > 0 })
            return new Error("Json.InvalidFieldForType", "Article component cannot specify 'questions[]'.", ErrorType.Validation);
        if (comp.Kind == ComponentKind.Quiz && (compSpec.Blocks is { Count: > 0 } || compSpec.Links is { Count: > 0 }))
            return new Error("Json.InvalidFieldForType", "Quiz component cannot specify article 'blocks[]' or 'links[]'.", ErrorType.Validation);

        if (comp.SupportsArticleBlocks)
        {
            foreach (var b in compSpec.Blocks ?? [])
            {
                var blockId = idGenerator.NewArticleBlockId();
                var blockRes = await SpecMaterializer.MaterializeArticleBlockAsync(
                    comp, blockId, b, compAssetDir, specRootDir, sidecarFileReader, ResolveImageAsync, ct);
                if (!blockRes.IsSuccess) return blockRes.Error!;

                var created = blockRes.Value;
                if (b.StageIndex > 0) created.SetStageIndex(b.StageIndex);
                var mdBlockAssets = new List<string>();
                WorkspaceAssetCollector.CollectMarkdownBlockAssets(created, mdBlockAssets);
                if (mdBlockAssets.Count > 0)
                {
                    var stageRes = await WorkspaceAssetStaging.StageMarkdownReferencedAssetsAsync(
                        mdBlockAssets, compAssetDir, storageDir, contentInspector, ct, specRootDir, uploadVaultStore, vaultSessionId);
                    if (!stageRes.IsSuccess) return stageRes.Error!;
                }

                if (!string.IsNullOrWhiteSpace(b.Ref))
                {
                    var refRes = created.SetRefKey(b.Ref);
                    if (!refRes.IsSuccess) return refRes.Error!;
                    if (created.RefKey is not null && !usedRefs.Add(created.RefKey))
                        return AddressErrors.DuplicateRef(created.RefKey);
                }

                addedBlocks.Add(blockId);
            }

            foreach (var l in compSpec.Links ?? [])
            {
                string? storedImg = null;
                if (!string.IsNullOrWhiteSpace(l.ImagePath))
                {
                    var imgRes = await ResolveImageAsync(l.ImagePath, ct);
                    if (!imgRes.IsSuccess) return imgRes.Error!;
                    storedImg = imgRes.Value;
                }
                var addRes = comp.AddOrReplaceLinkCard(new ArticleLinkCard(l.Id, l.Title, l.Text, storedImg));
                if (!addRes.IsSuccess) return addRes.Error!;
            }
        }

        if (comp.SupportsQuestions && comp.Quiz is not null)
        {
            var quiz = comp.Quiz;
            foreach (var qSpec in compSpec.Questions ?? [])
            {
                var qId = idGenerator.NewQuestionId();
                var matRes = await SpecMaterializer.MaterializeQuestionAsync(
                    qId, quiz.Id, quiz.Questions.Count + 1, qSpec, compAssetDir, specRootDir, sidecarFileReader, ResolveImageAsync, layoutOverrideValidator, ct);
                if (!matRes.IsSuccess) return matRes.Error!;
                if (qSpec.StageIndex > 0) matRes.Value.SetStageIndex(qSpec.StageIndex);

                var mdQuestionAssets = new List<string>();
                WorkspaceAssetCollector.CollectMarkdownQuestionAssets(matRes.Value, mdQuestionAssets);
                if (mdQuestionAssets.Count > 0)
                {
                    var stageRes = await WorkspaceAssetStaging.StageMarkdownReferencedAssetsAsync(
                        mdQuestionAssets, compAssetDir, storageDir, contentInspector, ct, specRootDir, uploadVaultStore, vaultSessionId);
                    if (!stageRes.IsSuccess) return stageRes.Error!;
                }

                if (matRes.Value.RefKey is not null && !usedRefs.Add(matRes.Value.RefKey))
                    return AddressErrors.DuplicateRef(matRes.Value.RefKey);

                var insRes = quiz.InsertQuestion(matRes.Value);
                if (!insRes.IsSuccess) return insRes.Error!;
                addedQuestions.Add(qId);
            }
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
            c.Kind switch
            {
                ComponentKind.Article => "article",
                ComponentKind.CaseStudy => "caseStudy",
                _ => $"quiz:{c.Quiz!.Type.ToString().ToLowerInvariant()}"
            },
            c.Kind switch
            {
                ComponentKind.Article => c.ArticleBlocks.Count,
                ComponentKind.CaseStudy => c.ArticleBlocks.Count + (c.Quiz?.Questions.Count ?? 0),
                _ => c.Quiz?.Questions.Count ?? 0
            })).ToList();

    private static void CleanupDirectory(string storageDir) =>
        TemporaryWorkspaceCleanup.TryDeleteDirectory(storageDir);
}
