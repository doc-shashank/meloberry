using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Diagnostics;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;
using Meloberry.Infrastructure.Services;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class AgenticPipelineOverhaulTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_agentic_overhaul");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task All19TopicStarters_ParseAndValidateCleanly()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var schemaHandler = scope.ServiceProvider.GetRequiredService<GetSchemaHandler>();
        var specLoader = scope.ServiceProvider.GetRequiredService<IDeclarativeSpecLoader>();

        var schemaRes = await schemaHandler.HandleAsync(new GetSchemaQuery(["@content"], IncludeTemplates: true));
        Assert.True(schemaRes.IsSuccess, schemaRes.Error?.Description);
        var contentSchemas = schemaRes.Value.Schemas
            .Where(s => s.Category is "block" or "question")
            .ToList();
        Assert.Equal(19, contentSchemas.Count);

        foreach (var def in contentSchemas)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.MarkdownHint), $"Missing MarkdownHint for '{def.Topic}'");
            Assert.False(string.IsNullOrWhiteSpace(def.MarkdownStarter), $"Missing MarkdownStarter for '{def.Topic}'");

            var wrapped = MarkdownSmartWrapper.SmartWrapSingleFragment(
                def.Topic, subtype: null, def.MarkdownStarter!, imagePath: null, caption: null, alt: null, out _);
            var parsed = await specLoader.ParseFragmentAsync(def.Topic, wrapped);
            Assert.True(parsed.IsSuccess, $"Topic '{def.Topic}' starter failed to parse: {parsed.Error?.Code} - {parsed.Error?.Description}");
        }
    }

    [Fact]
    public void MarkdownSmartWrapper_AvoidsDoubleFence_ReconcilesSubtype_AndReplacesPlaceholderImage()
    {
        // 1. Unwrapped fragment with :::explanation and single trailing ::: should NOT get double :::
        var unwrappedMcq = "Which ion?\n- [x] Na+\n- [ ] K+\n:::explanation\nRapid influx.\n:::";
        var wrappedMcq = MarkdownSmartWrapper.SmartWrapSingleFragment("mcq", "multi", unwrappedMcq, null, null, null, out _);
        Assert.StartsWith(":::mcq{multi=true}", wrappedMcq);
        Assert.False(wrappedMcq.EndsWith(":::\n:::"), $"Double closing fence detected:\n{wrappedMcq}");

        // 2. Pre-fenced :::mcq without {multi=true} reconciles draft subtype "multi"
        var preFenced = ":::mcq\nPick two:\n- [x] A\n- [x] B\n- [ ] C\n:::";
        var reconciled = MarkdownSmartWrapper.SmartWrapSingleFragment("mcq", "multi", preFenced, null, null, null, out _);
        Assert.StartsWith(":::mcq{multi=true}", reconciled);

        // 3. Pre-fenced :::diagram-explore with placeholder image replaces placeholder when real image is attached
        var preFencedDiagram = ":::diagram-explore{image=\"assets/placeholder.png\"}\nboxes:\n  - label: \"A\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::";
        var withRealImg = MarkdownSmartWrapper.SmartWrapSingleFragment("diagram-explore", null, preFencedDiagram, "assets/heart.png", null, null, out _);
        Assert.Contains("image=\"assets/heart.png\"", withRealImg);
        Assert.DoesNotContain("assets/placeholder.png", withRealImg);
    }

    [Fact]
    public async Task MarkdownSpecParser_ProvidesActionableHintsForMcqBlockquoteAndStrayFence()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var specLoader = scope.ServiceProvider.GetRequiredService<IDeclarativeSpecLoader>();

        var badMcq = await specLoader.ParseFragmentAsync("mcq", ":::mcq\nStem?\n- [x] A\n- [ ] B\n> **Explanation:** No.\n:::");
        Assert.False(badMcq.IsSuccess);
        Assert.Equal("Markdown.InvalidMcq", badMcq.Error!.Code);
        Assert.Contains(":::explanation", badMcq.Error.Hint ?? string.Empty);

        var strayFence = await specLoader.LoadFromTextAsync("---\nkind: quiz\n---\n:::mcq\nStem?\n- [x] A\n- [ ] B\n:::explanation\nWhy.\n:::\n:::");
        Assert.False(strayFence.IsSuccess);
        Assert.Equal("Markdown.UnexpectedContentInQuiz", strayFence.Error!.Code);
        Assert.Contains("inline dividers", strayFence.Error.Hint ?? string.Empty);
    }

    [Fact]
    public async Task CheckDraftReadiness_ValidatesSyntax_And_FinalizePreservesFailedStage()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var readiness = scope.ServiceProvider.GetRequiredService<CheckDraftReadinessHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();

        var ws = _fx.SubDir("readiness_syntax_ws");
        var act = await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.StandaloneQuiz, "Quiz"));
        Assert.True(act.IsSuccess, act.Error?.Description);
        var qCompId = act.Value.Draft.Components!.First(c => c.Kind == BlueprintComponentKind.Quiz).Id;

        var addBad = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: qCompId,
            Topic: "mcq",
            ContentMode: BlueprintContentMode.RawText,
            RawText: ":::mcq\nStem?\n- [x] A\n- [ ] B\n> **Explanation:** Invalid blockquote\n:::"));
        Assert.True(addBad.IsSuccess, addBad.Error?.Description);

        var readyRes = await readiness.HandleAsync(new CheckDraftReadinessQuery(ws));
        Assert.True(readyRes.IsSuccess, readyRes.Error?.Description);
        Assert.False(readyRes.Value.IsReady);
        Assert.Equal(1, readyRes.Value.InvalidSpecs);
        var badSpec = readyRes.Value.Components.First(c => c.ComponentId == qCompId).Specs.Single(s => s.SpecId == addBad.Value.TargetSpecId);
        Assert.False(badSpec.IsValid);
        Assert.Equal("Markdown.InvalidMcq", badSpec.ValidationErrorCode);

        var finRes = await finalize.HandleAsync(new FinalizeDraftCommand(ws, AllowPlaceholders: true));
        Assert.False(finRes.IsSuccess);
        Assert.Contains("Preserved staging files", finRes.Error!.Hint ?? string.Empty);
        var buildSrc = Path.Combine(ws, ".meloberry", "build-src");
        Assert.True(Directory.Exists(buildSrc));
        Assert.NotEmpty(Directory.GetDirectories(buildSrc, "stage_*"));
    }

    [Fact]
    public async Task AgentsMd_InMarkdownMode_IsCompactAndCliFirst()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var prime = scope.ServiceProvider.GetRequiredService<GetPrimeGuideHandler>();

        var res = await prime.HandleAsync(new GetPrimeGuideQuery(
            Topics: ["@content"],
            Container: "session",
            Format: "agents-md",
            AuthoringFormat: "markdownDirectory"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.True(res.Value.Guide.Length < 16000, $"Expected compact AGENTS.md (<16KB), got {res.Value.Guide.Length} chars");
        Assert.Contains("inline dividers", res.Value.Guide);
        Assert.DoesNotContain("<details><summary>Example JSON</summary>", res.Value.Guide);
    }

    [Fact]
    public async Task BatchDraftMutations_DryRunRollback_Chaining_And_SyncDraftFromSource()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var batch = scope.ServiceProvider.GetRequiredService<BatchDraftMutationsHandler>();
        var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();
        var sync = scope.ServiceProvider.GetRequiredService<SyncDraftFromSourceHandler>();

        var ws = _fx.SubDir("batch_sync_ws");
        await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "Initial"));

        // 1. Failing batch rolls back atomically (draft remains untouched)
        var badBatch = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            Steps:
            [
                new DraftBatchStep("patch-meta", Title: "Should Not Persist"),
                new DraftBatchStep("add-comp", Kind: "quiz", Title: "Bad Quiz"),
                new DraftBatchStep("add-spec", ComponentId: "$prev.compId", Topic: "mcq", RawMarkdown: ":::mcq\nOnly one option\n- [x] A\n:::")
            ]));
        Assert.False(badBatch.IsSuccess);
        var afterFail = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.Equal("Initial", afterFail.Value.Draft.Title);
        Assert.Equal(2, afterFail.Value.Draft.Components!.Count);

        // 2. Valid batch with $prev.compId chaining succeeds
        var goodBatch = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            Steps:
            [
                new DraftBatchStep("patch-meta", Title: "Batch Title"),
                new DraftBatchStep("add-comp", Kind: "quiz", Title: "Quiz 1"),
                new DraftBatchStep("add-spec", ComponentId: "$prev.compId", Topic: "mcq", RawMarkdown: ":::mcq\nQ1?\n- [x] Yes\n- [ ] No\n:::explanation\nBecause.\n:::")
            ]));
        Assert.True(goodBatch.IsSuccess, goodBatch.Error?.Description);
        Assert.Equal(3, goodBatch.Value.StepsApplied);

        // 3. SyncDraftFromSource projects ./study_src/ while preserving WorkflowMode
        var studySrc = Path.Combine(ws, "study_src");
        Directory.CreateDirectory(studySrc);
        await File.WriteAllTextAsync(Path.Combine(studySrc, "_session.md"), "---\ntitle: Synced Title\ndescription: Synced desc\n---\n");
        await File.WriteAllTextAsync(Path.Combine(studySrc, "01_intro.md"), "# Intro\n\nHello synced world.\n");

        var syncRes = await sync.HandleAsync(new SyncDraftFromSourceCommand("./study_src", ws));
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Description);
        Assert.Equal("Synced Title", syncRes.Value.Draft.Title);
        Assert.Single(syncRes.Value.Draft.Components!);
    }

    [Fact]
    public async Task FileBuildSignalWriter_AppendsEventsWithoutClobbering()
    {
        var ws = _fx.SubDir("signal_preserve_ws");
        var writer = new FileBuildSignalWriter(new AssemblyHostMetadataProvider(typeof(FileBuildSignalWriter).Assembly, "mby"));

        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_1",
            StorageDirectory: ws,
            WebOutputDirectory: Path.Combine(ws, "dist_web"),
            Title: "Cardiac Deck",
            SignalDirectory: ws));

        var sigPath = await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "add-spec",
            Summary: "Added mcq",
            SignalDirectory: ws));

        var lines = await File.ReadAllLinesAsync(sigPath);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"event\":\"webapp_built\"", lines[0]);
        Assert.Contains("\"workspaceId\":\"Session_1\"", lines[0]);
        Assert.Contains("\"title\":\"Cardiac Deck\"", lines[0]);
        Assert.Contains("\"event\":\"draft_updated\"", lines[1]);
        Assert.Contains("\"op\":\"add-spec\"", lines[1]);
    }

    [Fact]
    public async Task DraftContentValidator_ValidatesRelabel_Placeholders_And_SpotErrorSpans()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var validator = scope.ServiceProvider.GetRequiredService<IDraftContentValidator>();
        var ws = _fx.SubDir("validator_regressions_ws");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig.png"));

        var validRelabel = new BlueprintSpecInstance(
            Id: "relabel_1",
            Topic: "relabel",
            InstanceNumber: 1,
            Subtype: null,
            Content: new BlueprintContentSource(
                Mode: BlueprintContentMode.RawText,
                RawText: ":::relabel{image=\"assets/fig.png\"}\nboxes:\n  - label: \"Aorta\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::"));

        var placeholderImgBlock = new BlueprintSpecInstance(
            Id: "image_1",
            Topic: "image",
            InstanceNumber: 1,
            Subtype: null,
            Content: new BlueprintContentSource(
                Mode: BlueprintContentMode.ImageFile,
                ImagePath: "assets/placeholder.png"));

        var badSpotError = new BlueprintSpecInstance(
            Id: "spot-error_1",
            Topic: "spot-error",
            InstanceNumber: 1,
            Subtype: null,
            Content: new BlueprintContentSource(
                Mode: BlueprintContentMode.RawText,
                RawText: ":::spot-error\nOnly [~~one~~ -> fix] candidate.\n:::"));

        var draft = WorkspaceDraft.Rehydrate(new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: "Validator Test",
            AllowPlaceholdersOnFinalize: false,
            WorkingDirectory: ws,
            Components:
            [
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Quiz", [], [validRelabel, badSpotError]),
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Article", [], [placeholderImgBlock])
            ]));

        var issues = await validator.ValidateDraftAsync(draft, ws);
        Assert.DoesNotContain(issues, i => i.ErrorCode == "Lint.RelabelMissingImage");
        Assert.Contains(issues, i => i.ErrorCode is "Lint.SpotErrorSpans" or "Markdown.InvalidSpotError");
        Assert.Contains(issues, i => i.ErrorCode == "Draft.ImageNotFound");

        var draftAllowPlaceholders = WorkspaceDraft.Rehydrate(draft.ToSnapshot() with
        {
            AllowPlaceholdersOnFinalize = true,
            Components =
            [
                new BlueprintComponent("a1", BlueprintComponentKind.Article, "Article", [], [placeholderImgBlock]),
                new BlueprintComponent("q1", BlueprintComponentKind.Quiz, "Quiz", [], [validRelabel])
            ]
        });

        var placeholderIssues = await validator.ValidateDraftAsync(draftAllowPlaceholders, ws);
        Assert.Empty(placeholderIssues);
    }

    [Fact]
    public async Task SignalWatcher_TailsNewEventsFromEof_WatchesAssets_And_RollsBackTransaction()
    {
        var ws = _fx.SubDir("signal_watcher_regressions_ws");
        using var sp = _fx.CreateProvider();
        var bus = sp.GetRequiredService<IWorkspaceEventBus>();
        var builtEvents = new List<WebAppBuiltEvent>();
        var assetEvents = new List<WorkspaceAssetsUpdatedEvent>();
        using var sub1 = bus.SubscribeWebAppBuilt(e => builtEvents.Add(e));
        using var sub2 = bus.SubscribeAssetsUpdated(e => assetEvents.Add(e));

        var writer = new FileBuildSignalWriter(new AssemblyHostMetadataProvider(typeof(FileBuildSignalWriter).Assembly, "mby"));
        // Pre-existing event before Watch() must be ignored (EOF seeding)
        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_Prior",
            StorageDirectory: ws,
            WebOutputDirectory: Path.Combine(ws, "prior_web"),
            Title: "Prior Deck",
            SignalDirectory: ws,
            Source: "cli"));

        using var watcher = new FileSystemWorkspaceSignalWatcher(bus, debounceMs: 25);
        watcher.Watch(ws);
        await Task.Delay(120);
        Assert.Empty(builtEvents);

        // Appending webapp_built followed immediately by draft_updated preserves BOTH events in .meloberry/events.jsonl
        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_2",
            StorageDirectory: ws,
            WebOutputDirectory: Path.Combine(ws, "dist_web"),
            Title: "Renal Deck",
            SignalDirectory: ws,
            Source: "build"));

        await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "sync",
            Summary: "Synced",
            SignalDirectory: ws,
            Source: "build"));

        await Task.Delay(220);
        Assert.Single(builtEvents);
        Assert.Equal("Session_2", builtEvents[0].WorkspaceId);
        Assert.Equal("Renal Deck", builtEvents[0].Title);

        // Direct asset file creation under assets/ emits debounced WorkspaceAssetsUpdatedEvent
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllBytesAsync(Path.Combine(assetsDir, "fig_cardiac.png"), [0x89, 0x50, 0x4E, 0x47]);
        await Task.Delay(450);
        Assert.Contains(assetEvents, e => e.ChangedRelativePaths.Any(p => p.Contains("fig_cardiac.png", StringComparison.OrdinalIgnoreCase)));

        // Transaction rollback should restore/remove .meloberry/events.jsonl
        var txMgr = sp.GetRequiredService<IChainTransactionManager>();
        var txWriter = new FileBuildSignalWriter(new AssemblyHostMetadataProvider(typeof(FileBuildSignalWriter).Assembly, "mby"), txMgr);
        var eventsPath = FileBuildSignalWriter.ResolveEventsFilePath(ws);
        using (var tx = txMgr.Begin())
        {
            await txWriter.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
                WorkspaceId: "Session_RolledBack",
                StorageDirectory: ws,
                WebOutputDirectory: Path.Combine(ws, "dist_rb"),
                Title: "Should Rollback",
                SignalDirectory: ws));
            Assert.Contains("Session_RolledBack", await File.ReadAllTextAsync(eventsPath));
            // Dispose without Commit -> Rollback
        }
        Assert.DoesNotContain("Session_RolledBack", await File.ReadAllTextAsync(eventsPath));
    }

    [Fact]
    public async Task SyncDraftFromSource_PreservesRichBlocksAndQuestions()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var sync = scope.ServiceProvider.GetRequiredService<SyncDraftFromSourceHandler>();

        var ws = _fx.SubDir("sync_rich_ws");
        await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "Initial"));
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig.png"));

        var studySrc = Path.Combine(ws, "study_src");
        Directory.CreateDirectory(studySrc);
        await File.WriteAllTextAsync(Path.Combine(studySrc, "_session.md"), "---\nkind: session\nname: Rich Sync\norder:\n  - 01_article.md\n  - 02_quiz.md\n---\n");
        await File.WriteAllTextAsync(Path.Combine(studySrc, "01_article.md"),
            "---\nkind: article\ntitle: Rich Article\n---\n\n" +
            ":::table{title=\"Electrolytes\"}\n| Ion | Value |\n| --- | --- |\n| Na+ | 140 |\n:::\n\n" +
            ":::diagram-explore{image=\"assets/fig.png\"}\nboxes:\n  - label: \"Valve\"\n    note: \"Mitral\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::\n\n" +
            ":::reveal{title=\"Steps\"}\n> Step 1\nBody 1\n:::\n\n" +
            ":::link{id=\"card1\" title=\"Ref\"}\nSee details\n:::\n");
        await File.WriteAllTextAsync(Path.Combine(studySrc, "02_quiz.md"),
            "---\nkind: quiz\ntitle: Rich Quiz\n---\n\n" +
            ":::mcq{image=\"assets/fig.png\"}\nPick one\n- [x] A\n- [ ] B\n:::\n\n" +
            ":::flashcard\n:::front\n![](assets/fig.png)\nFront text\n:::back\nBack text\n:::\n\n" +
            ":::relabel{image=\"assets/fig.png\"}\nboxes:\n  - label: \"Aorta\"\n    rect: [0.1, 0.2, 0.3, 0.4]\n:::\n\n" +
            ":::spot-error\nThe [~~left~~ -> right] [ventricle] pumps.\n:::\n\n" +
            ":::case{title=\"Case 1\"}\nPatient stem.\n::::mcq\nSub Q?\n- [x] Yes\n- [ ] No\n::::\n:::\n");

        var syncRes = await sync.HandleAsync(new SyncDraftFromSourceCommand("./study_src", ws));
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Description);

        var comps = syncRes.Value.Draft.Components!;
        Assert.Equal(2, comps.Count);

        var artItems = comps[0].OrderedItems!;
        Assert.Contains(artItems, i => i.Topic == "table" && i.Content!.RawText!.Contains("Electrolytes"));
        Assert.Contains(artItems, i => i.Topic == "diagram-explore" && i.Content!.RawText!.Contains("Valve"));
        Assert.Contains(artItems, i => i.Topic == "reveal" && i.Content!.RawText!.Contains("Step 1"));
        Assert.Contains(artItems, i => i.Topic == "link" && i.Content!.RawText!.Contains("id=\"card1\""));

        var quizItems = comps[1].OrderedItems!;
        Assert.Contains(quizItems, i => i.Topic == "mcq" && i.Content!.RawText!.Contains("image=\"assets/fig.png\""));
        Assert.Contains(quizItems, i => i.Topic == "flashcard" && i.Content!.RawText!.Contains("assets/fig.png"));
        Assert.Contains(quizItems, i => i.Topic == "relabel" && i.Content!.RawText!.Contains("Aorta"));
        Assert.Contains(quizItems, i => i.Topic == "spot-error" && i.Content!.RawText!.Contains("[~~left~~ -> right]"));
        Assert.Contains(quizItems, i => i.Topic == "case" && i.Content!.RawText!.Contains("::::mcq"));
    }

    [Fact]
    public async Task BatchDraftMutations_Replace_InvalidKind_And_CancelRollback()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var batch = scope.ServiceProvider.GetRequiredService<BatchDraftMutationsHandler>();
        var getDraft = scope.ServiceProvider.GetRequiredService<GetDraftHandler>();

        var ws = _fx.SubDir("batch_regressions_ws");
        await activate.HandleAsync(new ActivateWorkspaceCommand(ws, BlueprintContainerKind.Session, "BeforeBatch"));

        // 1. Unrecognized add-comp kind fails validation
        var badKind = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            Steps: [new DraftBatchStep("add-comp", Kind: "quizz", Title: "Typo")]));
        Assert.False(badKind.IsSuccess);
        Assert.Equal("Cli.InvalidArgs", badKind.Error!.Code);

        // 2. replace preserves Attachments, CopiedFolders, and expands Selections when OrderedItems is []
        var replacement = new WorkspaceDraftSnapshot(
            Container: BlueprintContainerKind.Session,
            Title: "Replaced Title",
            Attachments: [new DraftSourceAttachment("notes.md", "notes.md", "notes.md")],
            CopiedFolders: ["assets"],
            Components:
            [
                new BlueprintComponent(
                    Id: "custom_q",
                    Kind: BlueprintComponentKind.Quiz,
                    Title: "Custom Quiz",
                    Selections: [new BlueprintSelection("mcq", Enabled: true, DesiredCount: 2, Notes: "Keep note", Modes: ["single"])],
                    OrderedItems: [])
            ]);

        var replaceRes = await batch.HandleAsync(new BatchDraftMutationsCommand(
            WorkspacePath: ws,
            ValidateContent: false,
            Steps: [new DraftBatchStep("replace", ReplacementDraft: replacement)]));
        Assert.True(replaceRes.IsSuccess, replaceRes.Error?.Description);

        var afterReplace = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.Equal("Replaced Title", afterReplace.Value.Draft.Title);
        Assert.Single(afterReplace.Value.Draft.Attachments!);
        Assert.Single(afterReplace.Value.Draft.CopiedFolders!);
        Assert.Equal("custom_q", afterReplace.Value.Draft.Components![0].Id);
        Assert.Equal(2, afterReplace.Value.Draft.Components[0].OrderedItems!.Count);
        Assert.Equal("Keep note", afterReplace.Value.Draft.Components[0].Selections[0].Notes);

        // 3. Pre-cancelled token aborts before touching draft.json
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            batch.HandleAsync(new BatchDraftMutationsCommand(
                WorkspacePath: ws,
                ValidateContent: false,
                Steps:
                [
                    new DraftBatchStep("patch-meta", Title: "Mid-Replay Partial"),
                    new DraftBatchStep("add-comp", Kind: "article", Title: "Second Step")
                ]),
                cts.Token));

        var afterCancel = await getDraft.HandleAsync(new GetDraftQuery(ws));
        Assert.Equal("Replaced Title", afterCancel.Value.Draft.Title);
    }

    [Fact]
    public void MarkdownSmartWrapper_HandlesUnquotedAndSingleQuotedImageAttributes()
    {
        var unquoted = ":::relabel{image=assets/fig.png}\nboxes:\n  - label: \"A\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::";
        var wrappedUnquoted = MarkdownSmartWrapper.SmartWrapSingleFragment("relabel", null, unquoted, "assets/other.png", null, null, out _);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(wrappedUnquoted, @"\bimage="));
        Assert.Contains("image=assets/fig.png", wrappedUnquoted);

        var singleQuoted = ":::relabel{image='assets/placeholder.png'}\nboxes:\n  - label: \"A\"\n    rect: [0.1, 0.1, 0.2, 0.2]\n:::";
        var wrappedSingle = MarkdownSmartWrapper.SmartWrapSingleFragment("relabel", null, singleQuoted, "assets/real.png", null, null, out _);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(wrappedSingle, @"\bimage="));
        Assert.Contains("image=\"assets/real.png\"", wrappedSingle);
    }
}
