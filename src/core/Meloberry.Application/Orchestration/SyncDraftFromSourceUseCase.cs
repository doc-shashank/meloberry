using Meloberry.Application.AgentBridge;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Drafting.Drafts;
using Meloberry.Domain.Drafting.Scaffolding;
using Meloberry.Domain.Kernel;

namespace Meloberry.Application.Orchestration;

public sealed record SyncDraftFromSourceCommand(
    string Target,
    string? WorkspacePath = null,
    bool EmitSignal = false,
    string? SignalDirectory = null,
    string? Source = null,
    bool SuppressSignal = false,
    bool DryRun = false);

public sealed class SyncDraftFromSourceHandler(
    IWorkingDirectoryProvider workingDirectoryProvider,
    IDraftRepository draftRepository,
    IWorkspaceRepository workspaceRepository,
    IDeclarativeSpecLoader specLoader,
    IBuildSignalWriter? signalWriter = null,
    IWorkspaceEventBus? eventBus = null,
    ISignalPolicy? signalPolicy = null,
    ISessionManifestParser? manifestParser = null,
    IDraftContentValidator? contentValidator = null)
{
    public async Task<Result<GetDraftResponse>> HandleAsync(
        SyncDraftFromSourceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.Target))
            return new Error("Cli.InvalidArgs", "Provide a source path (./session.yaml, ./study_src/, ./study.md, ./spec.json) or workspace ID to sync.", ErrorType.Validation);

        var wsRes = DraftValidationHelpers.ResolveExistingWorkspace(workingDirectoryProvider, command.WorkspacePath);
        if (!wsRes.IsSuccess) return wsRes.Error!;
        var fullWs = wsRes.Value;

        var existingDraft = await draftRepository.LoadOrCreateDefaultAsync(fullWs, cancellationToken);
        var existingSnap = existingDraft.ToSnapshot();

        var target = command.Target.Trim();
        WorkspaceDraft? projected = null;
        bool isYamlManifest = target.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
                              target.EndsWith(".yml", StringComparison.OrdinalIgnoreCase);

        if (isYamlManifest && manifestParser is not null)
        {
            var resolvedManifest = Path.IsPathRooted(target)
                ? Path.GetFullPath(target)
                : Path.GetFullPath(Path.Combine(fullWs, target));

            var parseRes = await manifestParser.ParseFileAsync(resolvedManifest, fullWs, cancellationToken);
            var allIssues = new List<DraftSpecValidationIssue>(parseRes.Issues);

            if (parseRes.Draft is not null && contentValidator is not null)
            {
                var contentIssues = await contentValidator.ValidateDraftAsync(parseRes.Draft, fullWs, cancellationToken);
                allIssues.AddRange(contentIssues);
            }

            if (allIssues.Count > 0)
            {
                var first = allIssues[0];
                var capped = allIssues.Take(50).ToList();
                var msg = allIssues.Count == 1
                    ? $"Manifest validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Manifest validation failed ({allIssues.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                return new Error(first.ErrorCode, msg, ErrorType.Validation, Hint: first.Hint,
                    Data: new DraftValidationErrorData(allIssues.Count, capped));
            }

            projected = parseRes.Draft!;
        }

        // 1. Try existing SQLite workspace ID first
        if (projected is null)
        {
            var sessionCtx = await workspaceRepository.FindSessionAsync(target, cancellationToken);
            if (sessionCtx is not null)
            {
                if (!command.DryRun)
                    CopyWorkspaceAssetsIfNeeded(sessionCtx.StorageDirectory, fullWs);
                projected = WorkspaceToDraftProjector.ProjectSession(sessionCtx.Session, fullWs);
            }
            else
            {
                var quizCtx = await workspaceRepository.FindQuizContainerAsync(target, cancellationToken);
                if (quizCtx is not null)
                {
                    if (!command.DryRun)
                        CopyWorkspaceAssetsIfNeeded(quizCtx.StorageDirectory, fullWs);
                    projected = WorkspaceToDraftProjector.ProjectQuiz(quizCtx.Quiz, fullWs);
                }
            }
        }

        // 2. Otherwise load declarative spec from file/directory
        if (projected is null)
        {
            var resolvedTarget = Path.IsPathRooted(target)
                ? Path.GetFullPath(target)
                : Path.GetFullPath(Path.Combine(fullWs, target));

            var loadRes = await specLoader.LoadAsync(resolvedTarget, cancellationToken);
            if (!loadRes.IsSuccess)
                return loadRes.Error!;

            projected = ProjectSpecToDraft(loadRes.Value, fullWs);
        }

        if (command.DryRun && !isYamlManifest && contentValidator is not null)
        {
            var contentIssues = await contentValidator.ValidateDraftAsync(projected, fullWs, cancellationToken);
            if (contentIssues.Count > 0)
            {
                var first = contentIssues[0];
                var capped = contentIssues.Take(50).ToList();
                var msg = contentIssues.Count == 1
                    ? $"Draft validation failed on {first.ComponentId}.{first.SpecId}: {first.Message}"
                    : $"Draft validation failed ({contentIssues.Count} issue(s)). First on {first.ComponentId}.{first.SpecId}: {first.Message}";
                return new Error(first.ErrorCode, msg, ErrorType.Validation, Hint: first.Hint,
                    Data: new DraftValidationErrorData(contentIssues.Count, capped));
            }
        }

        // Preserve user/workspace preferences from existing draft
        var projectedSnap = projected.ToSnapshot();
        var mergedSnap = projectedSnap with
        {
            WorkflowMode = existingSnap.WorkflowMode,
            AuthoringFormat = existingSnap.AuthoringFormat,
            UseMelomgForPdfs = existingSnap.UseMelomgForPdfs,
            AllowPlaceholdersOnFinalize = existingSnap.AllowPlaceholdersOnFinalize,
            Attachments = existingSnap.Attachments,
            CopiedFolders = existingSnap.CopiedFolders,
            SourceText = existingSnap.SourceText,
            WorkingDirectory = fullWs
        };

        var mergedDraft = WorkspaceDraft.Rehydrate(mergedSnap, workingDirectoryOverride: fullWs);
        if (command.DryRun)
        {
            bool dryAgentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
            return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: dryAgentsExists) with { WorkingDirectory = fullWs });
        }

        await draftRepository.SaveAsync(fullWs, mergedDraft, cancellationToken);

        string? signalPath = null;
        bool autoSignal = signalPolicy?.IsAutoSignalEnabled == true;
        bool shouldEmit = !command.SuppressSignal && (command.EmitSignal || !string.IsNullOrWhiteSpace(command.SignalDirectory) || autoSignal);
        if (shouldEmit && signalWriter is not null)
        {
            signalPath = await signalWriter.WriteDraftUpdatedSignalAsync(
                new DraftSignalRequest(
                    WorkspacePath: fullWs,
                    Op: "sync",
                    Summary: $"Synced draft from '{target}'.",
                    Source: command.Source ?? "sync",
                    SignalDirectory: command.SignalDirectory ?? signalPolicy?.DefaultSignalDirectory ?? fullWs),
                cancellationToken);
        }

        eventBus?.PublishDraftUpdated(new DraftUpdatedEvent(
            WorkspacePath: fullWs,
            Op: "sync",
            Summary: $"Synced draft from '{target}'.",
            Source: command.Source ?? "sync",
            SignalPath: signalPath));

        bool agentsExists = workingDirectoryProvider.FileExists(Path.Combine(fullWs, "AGENTS.md"));
        return new GetDraftResponse(fullWs, mergedDraft.ToSnapshot(agentsMdExistsOverride: agentsExists) with { WorkingDirectory = fullWs });
    }

    private static void CopyWorkspaceAssetsIfNeeded(string storageDirectory, string fullWs)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory)) return;
        var normStorage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storageDirectory));
        var normTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullWs));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normStorage, normTarget, comparison)) return;

        var srcAssets = Path.Combine(normStorage, "assets");
        if (!Directory.Exists(srcAssets)) return;

        var dstAssets = Path.Combine(normTarget, "assets");
        foreach (var srcFile in Directory.EnumerateFiles(srcAssets, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcAssets, srcFile);
            var dstFile = Path.Combine(dstAssets, rel);
            var dstDir = Path.GetDirectoryName(dstFile);
            if (!string.IsNullOrWhiteSpace(dstDir))
                Directory.CreateDirectory(dstDir);
            File.Copy(srcFile, dstFile, overwrite: true);
        }
    }

    private static bool IsQuizKind(string? kind) =>
        kind is not null &&
        (string.Equals(kind, "quiz", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(kind, "mcq", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(kind, "flashcard", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(kind, "mixed", StringComparison.OrdinalIgnoreCase));

    private static WorkspaceDraft ProjectSpecToDraft(DeclarativeApplySpec spec, string fullWs)
    {
        var isQuiz = IsQuizKind(spec.Kind) ||
                     (string.IsNullOrWhiteSpace(spec.Kind) && spec.Questions is { Count: > 0 } && spec.Components is not { Count: > 0 });
        var container = BlueprintContainerKind.Session;

        var components = new List<BlueprintComponent>();
        if (isQuiz)
        {
            components.Add(ProjectQuizComponent("q1", spec.Title ?? spec.Name ?? "Quiz", spec.Questions));
        }
        else if (spec.Components is { Count: > 0 })
        {
            int a = 0, q = 0;
            foreach (var comp in spec.Components)
            {
                if (IsQuizKind(comp.Kind) || (comp.Questions is { Count: > 0 } && comp.Blocks is not { Count: > 0 }))
                {
                    q++;
                    components.Add(ProjectQuizComponent($"q{q}", comp.Title ?? $"Quiz {q}", comp.Questions));
                }
                else
                {
                    a++;
                    components.Add(ProjectArticleComponent($"a{a}", comp.Title ?? $"Article {a}", comp.Blocks, comp.Links));
                }
            }
        }
        else if (spec.Blocks is { Count: > 0 } || spec.Links is { Count: > 0 })
        {
            components.Add(ProjectArticleComponent("a1", spec.Title ?? spec.Name ?? "Article 1", spec.Blocks, spec.Links));
        }

        var snapshot = new WorkspaceDraftSnapshot(
            Container: container,
            Title: spec.Title ?? spec.Name ?? "Study Module",
            Description: spec.Description,
            WorkingDirectory: fullWs,
            Components: components);

        return WorkspaceDraft.Rehydrate(snapshot, workingDirectoryOverride: fullWs);
    }

    private static BlueprintComponent ProjectArticleComponent(
        string id,
        string title,
        IReadOnlyList<DeclarativeArticleBlockSpec>? blocks,
        IReadOnlyList<DeclarativeLinkCardSpec>? links = null)
    {
        var items = new List<BlueprintSpecInstance>();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (blocks is not null)
        {
            int idx = 0;
            foreach (var b in blocks)
            {
                idx++;
                var topic = (b.Kind ?? "text").Trim().ToLowerInvariant();
                counts.TryGetValue(topic, out int n);
                n++;
                counts[topic] = n;

                var blockKind = MapTopicToBlockKind(topic);
                CalloutTone? calloutTone = null;
                string? subtype = null;
                if (blockKind == ArticleBlockKind.Callout)
                {
                    calloutTone = ArticleBlock.TryParseCalloutTone(b.Tone, out var parsedTone)
                        ? parsedTone
                        : CalloutTone.Pearl;
                    subtype = ArticleBlock.CalloutToneToString(calloutTone.Value);
                }

                var domainBlock = ArticleBlock.Rehydrate(
                    id: $"b{idx}",
                    componentId: id,
                    index: idx,
                    kind: blockKind,
                    textContent: b.Text,
                    imagePath: NormalizeRelativeAssetPath(b.ImagePath),
                    refKey: b.Ref,
                    caption: b.Caption,
                    alt: b.Alt,
                    calloutTone: calloutTone,
                    calloutTitle: b.Title,
                    payloadJson: b.PayloadJson);

                if (blockKind == ArticleBlockKind.Image)
                {
                    items.Add(new BlueprintSpecInstance(
                        Id: $"{topic}_{n}",
                        Topic: topic,
                        InstanceNumber: n,
                        Subtype: null,
                        Content: new BlueprintContentSource(
                            Mode: BlueprintContentMode.ImageFile,
                            ImagePath: NormalizeRelativeAssetPath(b.ImagePath),
                            Caption: string.IsNullOrWhiteSpace(b.Caption) ? null : b.Caption.Trim(),
                            AltText: string.IsNullOrWhiteSpace(b.Alt) ? null : b.Alt.Trim())));
                }
                else
                {
                    var markdown = WorkspaceMarkdownProjector.ProjectBlockToMarkdown(domainBlock);
                    items.Add(new BlueprintSpecInstance(
                        Id: $"{topic}_{n}",
                        Topic: topic,
                        InstanceNumber: n,
                        Subtype: subtype,
                        Content: new BlueprintContentSource(
                            Mode: BlueprintContentMode.RawText,
                            RawText: markdown)));
                }
            }
        }

        if (links is not null)
        {
            foreach (var link in links)
            {
                const string topic = "link";
                counts.TryGetValue(topic, out int n);
                n++;
                counts[topic] = n;

                var card = new ArticleLinkCard(
                    link.Id,
                    link.Title,
                    link.Text,
                    NormalizeRelativeAssetPath(link.ImagePath));
                var markdown = WorkspaceMarkdownProjector.ProjectLinkCardToMarkdown(card);
                items.Add(new BlueprintSpecInstance(
                    Id: $"{topic}_{n}",
                    Topic: topic,
                    InstanceNumber: n,
                    Subtype: null,
                    Content: new BlueprintContentSource(
                        Mode: BlueprintContentMode.RawText,
                        RawText: markdown)));
            }
        }

        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.Article,
            Title: title,
            Selections: [],
            OrderedItems: items);
    }

    private static BlueprintComponent ProjectQuizComponent(string id, string title, IReadOnlyList<JsonQuestionSpec>? questions)
    {
        var items = new List<BlueprintSpecInstance>();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (questions is not null)
        {
            int idx = 0;
            foreach (var q in questions)
            {
                idx++;
                var topic = (q.Type ?? "mcq").Trim().ToLowerInvariant();
                counts.TryGetValue(topic, out int n);
                n++;
                counts[topic] = n;

                var domainQuestion = RehydrateSpecToDomainQuestion(q, $"q{idx}", id, idx);
                var raw = domainQuestion is not null
                    ? WorkspaceMarkdownProjector.ProjectQuestionToMarkdown(domainQuestion)
                    : $":::{topic}\n{q.Text ?? string.Empty}\n:::";

                items.Add(new BlueprintSpecInstance(
                    Id: $"{topic}_{n}",
                    Topic: topic,
                    InstanceNumber: n,
                    Subtype: InferQuestionSubtype(q, domainQuestion),
                    Content: new BlueprintContentSource(
                        Mode: BlueprintContentMode.RawText,
                        RawText: raw)));
            }
        }

        return new BlueprintComponent(
            Id: id,
            Kind: BlueprintComponentKind.Quiz,
            Title: title,
            Selections: [],
            OrderedItems: items);
    }

    private static ArticleBlockKind MapTopicToBlockKind(string topic) =>
        ArticleBlock.TryParseKind(topic, out var kind) ? kind : ArticleBlockKind.Text;

    private static Question? RehydrateSpecToDomainQuestion(
        JsonQuestionSpec q,
        string questionId,
        string containerId,
        int index)
    {
        if (!Quiz.TryParseQuestionType(q.Type, out var qType))
            return null;

        if (qType == QuestionType.Mcq)
        {
            var opts = (q.Options ?? [])
                .Select((o, i) => McqOption.Create(
                    o.Index > 0 ? o.Index : i + 1,
                    o.Text,
                    NormalizeRelativeAssetPath(o.ImagePath),
                    o.IsCorrect))
                .ToList();

            return McqQuestion.Rehydrate(
                questionId,
                containerId,
                index,
                q.Text ?? string.Empty,
                q.MaxOptions ?? McqQuestion.DefaultMaxOptions,
                q.IsMultiCorrect,
                opts,
                q.LayoutOverrides,
                NormalizeRelativeAssetPath(q.ImagePath),
                q.Explanation,
                q.Ref);
        }

        if (qType == QuestionType.Flashcard)
        {
            var front = FlashcardSide.Rehydrate(
                q.Front?.Text,
                NormalizeRelativeAssetPath(q.Front?.ImagePath),
                ParseMediaPosition(q.Front?.TextPosition),
                !string.IsNullOrWhiteSpace(q.Front?.TextPosition));
            var back = FlashcardSide.Rehydrate(
                q.Back?.Text,
                NormalizeRelativeAssetPath(q.Back?.ImagePath),
                ParseMediaPosition(q.Back?.TextPosition),
                !string.IsNullOrWhiteSpace(q.Back?.TextPosition));

            return FlashcardQuestion.Rehydrate(
                questionId,
                containerId,
                index,
                front,
                back,
                q.LayoutOverrides,
                q.Ref);
        }

        var payloadJson = q.PayloadJson ?? "{}";
        if (qType == QuestionType.CaseGroup &&
            q.SubQuestions is { Count: > 0 } &&
            Phase1PayloadCodec.TryDeserialize<CaseGroupPayload>(payloadJson, out var casePayload) &&
            casePayload is not null)
        {
            var subList = new List<CaseSubQuestion>(q.SubQuestions.Count);
            for (int sIdx = 0; sIdx < q.SubQuestions.Count; sIdx++)
            {
                var subSpec = q.SubQuestions[sIdx];
                var subDomain = RehydrateSpecToDomainQuestion(subSpec, $"{questionId}_sub{sIdx}", containerId, sIdx + 1);
                if (subDomain is McqQuestion smcq)
                {
                    subList.Add(new CaseSubQuestion(
                        sIdx,
                        "mcq",
                        Mcq: new CaseSubMcqData(
                            smcq.Text,
                            smcq.MaxOptions,
                            smcq.IsMultiCorrect,
                            smcq.Options.Select(o => new CaseSubMcqOption(o.Index, o.Text, o.ImagePath, o.IsCorrect)).ToList(),
                            smcq.ImagePath,
                            smcq.Explanation)));
                }
                else if (subDomain is FlashcardQuestion sfc)
                {
                    subList.Add(new CaseSubQuestion(
                        sIdx,
                        "flashcard",
                        Flashcard: new CaseSubFlashcardData(
                            new(sfc.Front.Text, sfc.Front.ImagePath, FlashcardSide.PositionToWireString(sfc.Front.Position)),
                            new(sfc.Back.Text, sfc.Back.ImagePath, FlashcardSide.PositionToWireString(sfc.Back.Position)))));
                }
                else if (subDomain is PayloadQuestion spq)
                {
                    subList.Add(new CaseSubQuestion(
                        sIdx,
                        Question.ToWireString(spq.Type),
                        PayloadJson: spq.PayloadJson));
                }
            }

            payloadJson = Phase1PayloadCodec.Serialize(casePayload with { Questions = subList });
        }

        return PayloadQuestion.Rehydrate(
            questionId,
            containerId,
            index,
            qType,
            payloadJson,
            q.LayoutOverrides,
            q.Ref);
    }

    private static MediaPosition ParseMediaPosition(string? raw) =>
        FlashcardSide.TryParsePosition(raw, out var pos) ? pos : MediaPosition.TextBelowImage;

    private static string? InferQuestionSubtype(JsonQuestionSpec spec, Question? question) =>
        spec.IsMultiCorrect
            ? "multi"
            : question is not null ? WorkspaceToDraftProjector.InferQuestionSubtype(question) : null;

    private static string? NormalizeRelativeAssetPath(string? rawPath) =>
        ContentTopicCatalog.NormalizeRelativeAssetPath(rawPath);
}
