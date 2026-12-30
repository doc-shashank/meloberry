using Meloberry.Application.AgentBridge;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Application.Workspaces;
using Meloberry.Application;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Workspaces;
using Meloberry.Infrastructure;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Meloberry.UnitTests.Kernel;

public sealed class DomainAndOrderingTests
{
    [Fact]
    public void QuizQuestionReordering_SupportsExchangeShiftUpShiftDownInsertAndDelete()
    {
        var quiz = Quiz.Create("Set_1", "mcq", "C:\\temp\\Set_1").Value;
        for (int i = 1; i <= 6; i++)
            Assert.True(quiz.InsertQuestion(McqQuestion.CreateNew($"Q_{i}", quiz.Id, 1)).IsSuccess);

        // Shift forward: 2 -> 6 shifts 3,4,5,6 up to 2,3,4,5
        Assert.True(quiz.ReorderQuestion("Q_2", 6, ReorderMode.Shift).IsSuccess);
        Assert.Equal(["Q_1", "Q_3", "Q_4", "Q_5", "Q_6", "Q_2"], quiz.Questions.Select(q => q.Id).ToArray());

        // Shift backward: Q_2 (now at 6) -> 1 shifts items 1..5 down to 2..6
        Assert.True(quiz.ReorderQuestion("Q_2", 1, ReorderMode.Shift).IsSuccess);
        Assert.Equal(["Q_2", "Q_1", "Q_3", "Q_4", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());

        // Exchange: Q_2 (index 1) <-> Q_4 (index 4)
        Assert.True(quiz.ReorderQuestion("Q_2", 4, ReorderMode.Exchange).IsSuccess);
        Assert.Equal(["Q_4", "Q_1", "Q_3", "Q_2", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());

        // Insert at occupied index 2 -> shifts 2..6 down (n+1)
        Assert.True(quiz.InsertQuestion(McqQuestion.CreateNew("Q_NEW", quiz.Id, 1), 2).IsSuccess);
        Assert.Equal(["Q_4", "Q_NEW", "Q_1", "Q_3", "Q_2", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());

        // Delete middle item Q_1 (at index 3) -> shifts subsequent items up (n-1)
        Assert.True(quiz.DeleteQuestion("Q_1").IsSuccess);
        Assert.Equal(["Q_4", "Q_NEW", "Q_3", "Q_2", "Q_5", "Q_6"], quiz.Questions.Select(q => q.Id).ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6], quiz.Questions.Select(q => q.Index).ToArray());
    }

    [Fact]
    public void OutOfIndexBounds_ReturnedForComponentsQuestionsBlocksAndOptions()
    {
        var session = StudySession.Create("Session_1", "C:\\temp\\Session_1").Value;
        Assert.Equal("Index.OutOfIndexBounds", session.AddComponent("Component_1", ComponentKind.Article, targetIndex: 2).Error!.Code);

        var comp = session.AddComponent("Component_1", ComponentKind.Article).Value;
        Assert.Equal("Index.OutOfIndexBounds", comp.AddTextBlock("ArtComp_1", "Hello", 0).Error!.Code);
        Assert.Equal("Index.OutOfIndexBounds", comp.AddTextBlock("ArtComp_1", "Hello", 2).Error!.Code);

        var mcqComp = session.AddComponent("Component_2", ComponentKind.Quiz, QuizType.Mcq).Value;
        var q = (McqQuestion)mcqComp.Quiz!.InsertQuestion(McqQuestion.CreateNew("Q_1", mcqComp.Quiz.Id, 1)).Value;
        Assert.Equal(4, q.MaxOptions);
        Assert.Equal("Index.OutOfIndexBounds", q.SetOption(5, "Out of bounds", null).Error!.Code);
    }

    [Fact]
    public void McqRules_Default4Options_ErrorOnShrink_AutoUnmarkPreviousOnSingleCorrect()
    {
        var q = McqQuestion.CreateNew("Q_1", "Set_1", 1);
        Assert.Equal(4, q.MaxOptions);

        Assert.True(q.SetOption(1, "A", null).IsSuccess);
        Assert.True(q.SetOption(2, "B", null).IsSuccess);
        Assert.True(q.SetOption(3, "C", null).IsSuccess);

        // Decreasing max options below populated option 3 must error (Conflict)
        var shrinkFail = q.SetMaxOptions(2);
        Assert.False(shrinkFail.IsSuccess);
        Assert.Equal(ErrorType.Conflict, shrinkFail.Error!.Type);

        // Single-correct markcorrect replaces previous selection
        Assert.True(q.MarkCorrect(1).IsSuccess);
        Assert.True(q.Options.Single(o => o.Index == 1).IsCorrect);

        Assert.True(q.MarkCorrect(2).IsSuccess);
        Assert.False(q.Options.Single(o => o.Index == 1).IsCorrect);
        Assert.True(q.Options.Single(o => o.Index == 2).IsCorrect);

        // tomultiple enables multiple correct answers
        q.ConvertToMultiple();
        Assert.True(q.MarkCorrect(1).IsSuccess);
        Assert.True(q.Options.Single(o => o.Index == 1).IsCorrect);
        Assert.True(q.Options.Single(o => o.Index == 2).IsCorrect);

        // Reverting to single while 2 correct fails
        Assert.Equal(ErrorType.Conflict, q.ConvertToSingle().Error!.Type);
    }

    [Fact]
    public void FlashcardAndLayoutBounds_EnforceDefaultsAndAllowedRanges()
    {
        var card = FlashcardQuestion.CreateNew("Q_1", "Set_1", 1);
        Assert.Equal(MediaPosition.TextBelowImage, card.Front.Position);
        Assert.Equal(MediaPosition.TextBelowImage, card.Back.Position);

        Assert.Equal(MediaPosition.TextAboveImage, card.SetSidePosition(FlashcardFace.Front, MediaPosition.TextAboveImage));
        Assert.Equal(MediaPosition.TextBelowImage, card.Back.Position);

        var profile = LayoutProfile.CreateDefault("mcq").Value;
        Assert.Equal("840", profile.GetValue("cardMaxWidthPx"));
        Assert.Equal("Layout.OutOfBounds", profile.SetProperty("cardMaxWidthPx", "5000").Error!.Code);
        Assert.Equal("Layout.OutOfBounds", profile.SetProperty("optionColumns", "3").Error!.Code);
        Assert.Equal("2", profile.SetProperty("optionColumns", "2").Value);
    }

    [Fact]
    public void QuizReplaceQuestionAt_ReassignsContainerIdOnReplacementQuestion()
    {
        var quiz = Quiz.Create("Set_Target", "mixed", "C:\\temp\\Set_Target").Value;
        Assert.True(quiz.InsertQuestion(McqQuestion.CreateNew("Q_Orig", quiz.Id, 1)).IsSuccess);

        var replacement = McqQuestion.CreateNew("Q_Replacement", "Set_ForeignContainer", 1);
        Assert.Equal("Set_ForeignContainer", replacement.ContainerId);

        var res = quiz.ReplaceQuestionAt("Q_Orig", replacement);
        Assert.True(res.IsSuccess, res.Error?.Description);
        var stored = Assert.Single(quiz.Questions);
        Assert.Equal("Q_Replacement", stored.Id);
        Assert.Equal("Set_Target", stored.ContainerId);
    }
}

public sealed class MonotonicIdGeneratorTests
{
    [Fact]
    public void RapidSequentialGeneration_ProducesZeroCollisionsAndExpectedPrefixes()
    {
        var generator = new MonotonicTimestampIdGenerator();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < 200; i++)
        {
            var sId = generator.NewSessionId();
            var cId = generator.NewComponentId();
            var aId = generator.NewArticleBlockId();
            var qId = generator.NewQuestionId();

            Assert.StartsWith("Session_", sId);
            Assert.StartsWith("Component_", cId);
            Assert.StartsWith("ArtComp_", aId);
            Assert.StartsWith("Q_", qId);

            Assert.True(ids.Add(sId));
            Assert.True(ids.Add(cId));
            Assert.True(ids.Add(aId));
            Assert.True(ids.Add(qId));
        }

        Assert.Equal(800, ids.Count);
    }

    [Fact]
    public async Task ConcurrentMultiInstanceGeneration_WithSharedAppDataLease_ProducesZeroCollisions()
    {
        var appDataDir = Path.Combine(Path.GetTempPath(), $"mby_lease_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(appDataDir);
        try
        {
            var opts = new MeloberryStorageOptions { AppDataDirectory = appDataDir };
            var generators = Enumerable.Range(0, 4)
                .Select(_ => new MonotonicTimestampIdGenerator(opts))
                .ToArray();

            var tasks = generators.Select(gen => Task.Run(() =>
            {
                var local = new List<string>(150);
                for (int i = 0; i < 150; i++)
                    local.Add(gen.NewQuestionId());
                return local;
            })).ToArray();

            var results = await Task.WhenAll(tasks);
            var allIds = results.SelectMany(x => x).ToList();
            Assert.Equal(600, allIds.Count);
            Assert.Equal(600, allIds.Distinct(StringComparer.Ordinal).Count());
            Assert.True(File.Exists(Path.Combine(appDataDir, ".mby_id_clock")));
        }
        finally
        {
            if (Directory.Exists(appDataDir))
                Directory.Delete(appDataDir, recursive: true);
        }
    }
}

public sealed class ReorganizationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_reorg");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void DomainTransferBlockAndQuestion_EnforceTypeSafetyBoundsAndExactOrder()
    {
        var session = StudySession.Create("Session_1", "C:\\temp\\Session_1").Value;
        var art1 = session.AddComponent("Component_1", ComponentKind.Article).Value;
        var art2 = session.AddComponent("Component_2", ComponentKind.Article).Value;
        var qzMcq = session.AddComponent("Component_3", ComponentKind.Quiz, QuizType.Mcq).Value;
        var qzMixed = session.AddComponent("Component_4", ComponentKind.Quiz, QuizType.Mixed).Value;

        var b1 = art1.AddTextBlock("ArtComp_1", "One").Value;
        var b2 = art1.AddTextBlock("ArtComp_2", "Two").Value;
        var b3 = art2.AddTextBlock("ArtComp_3", "Three").Value;

        var sameRes = session.TransferBlock(b1.Id, art1.Id, art1.Id, art1.ArticleBlocks.Count + 1);
        Assert.True(sameRes.IsSuccess);
        Assert.Equal([b2.Id, b1.Id], art1.ArticleBlocks.Select(b => b.Id).ToArray());

        var xferBlock = session.TransferBlock(b1.Id, art1.Id, art2.Id, 1);
        Assert.True(xferBlock.IsSuccess);
        Assert.Equal(1, xferBlock.Value);
        Assert.Equal([b2.Id], art1.ArticleBlocks.Select(b => b.Id).ToArray());
        Assert.Equal([b1.Id, b3.Id], art2.ArticleBlocks.Select(b => b.Id).ToArray());
        Assert.Equal(art2.Id, b1.ComponentId);

        var fc = qzMixed.Quiz!.InsertQuestion(FlashcardQuestion.CreateNew("Q_1", qzMixed.Quiz.Id, 1)).Value;
        var mcq = qzMixed.Quiz!.InsertQuestion(McqQuestion.CreateNew("Q_2", qzMixed.Quiz.Id, 1)).Value;
        var mismatch = session.TransferQuestion(fc.Id, qzMixed.Id, qzMcq.Id);
        Assert.False(mismatch.IsSuccess);
        Assert.Equal("Quiz.QuestionTypeMismatch", mismatch.Error!.Code);
        Assert.Equal(2, qzMixed.Quiz.Questions.Count);
        Assert.Empty(qzMcq.Quiz!.Questions);

        var okQ = session.TransferQuestion(mcq.Id, qzMixed.Id, qzMcq.Id, 1);
        Assert.True(okQ.IsSuccess);
        Assert.Equal(qzMcq.Quiz.Id, mcq.ContainerId);
        Assert.Single(qzMcq.Quiz.Questions);
        Assert.Single(qzMixed.Quiz.Questions);

        Assert.Equal("Reorder.CountMismatch", session.ReorderComponentsExact([art1.Id]).Error!.Code);
        Assert.Equal("Reorder.DuplicateId", session.ReorderComponentsExact([art1.Id, art1.Id, qzMcq.Id, qzMixed.Id]).Error!.Code);
        Assert.Equal("Reorder.UnknownId", session.ReorderComponentsExact([art1.Id, art2.Id, qzMcq.Id, "Component_999"]).Error!.Code);
        Assert.True(session.ReorderComponentsExact([qzMixed.Id, art2.Id, art1.Id, qzMcq.Id]).IsSuccess);
        Assert.Equal([1, 2, 3, 4], session.Components.Select(c => c.Index).ToArray());
    }


    [Fact]
    public void CriticalHighRegressions_DomainInvariantsAndScaffolding()
    {
        // 1. IndexedListReorderer: null ID returns Reorder.UnknownId without mutating indices
        var session = StudySession.Create("Session_reorder_test", "C:\\temp\\Session_reorder_test").Value;
        var c1 = session.AddComponent("Component_1", ComponentKind.Article).Value;
        var c2 = session.AddComponent("Component_2", ComponentKind.Article).Value;
        var nullRes = session.ReorderComponentsExact(["Component_2", null!]);
        Assert.False(nullRes.IsSuccess);
        Assert.Equal("Reorder.UnknownId", nullRes.Error!.Code);
        Assert.Equal(1, c1.Index);
        Assert.Equal(2, c2.Index);

        // 2. SessionComponent: Tier-2 per-spec overrides accepted on Article & Quiz
        Meloberry.Domain.Layouts.LayoutBoundsCatalog.RegisterEntityOverrideValidator();
        var artOverride = c1.SetLayoutOverride("hotspotPinSizePx", "30");
        Assert.True(artOverride.IsSuccess, artOverride.Error?.Description);
        var quizComp = session.AddComponent("Component_3", ComponentKind.Quiz, QuizType.Mixed).Value;
        var quizOverride = quizComp.SetLayoutOverride("bucketColumns", "3");
        Assert.True(quizOverride.IsSuccess, quizOverride.Error?.Description);

        // 3. PayloadRules.ResolveHotspotsFromSidecar: blank sidecar label does not wildcard-match
        var blankBox = new Meloberry.Domain.ContentSpecs.Payloads.RelabelBox(0, "", [], [0.1, 0.1, 0.2, 0.2]);
        var matchRes = Meloberry.Domain.ContentSpecs.Payloads.PayloadRules.ResolveHotspotsFromSidecar(
            [blankBox],
            [new Meloberry.Domain.ContentSpecs.Payloads.DiagramHotspotAnnotation("Aorta", "Main artery")]);
        Assert.False(matchRes.IsSuccess);
        Assert.Equal("DiagramExplore.UnmatchedHotspot", matchRes.Error!.Code);

        // 4. ContentSpecStarterFactory: fill-blank starter emits canonical inline {{blank}} template
        bool dummyPh = false;
        var starter = Meloberry.Domain.ContentSpecs.ContentSpecStarterFactory.BuildPlaceholderData("fill-blank", null, "fb_1", ref dummyPh);
        Assert.Contains("{{", starter["text"]!.GetValue<string>(), StringComparison.Ordinal);

        // 5. Plan 2 Domain regressions: currency math spans & backtick fence
        var pipeCells = Meloberry.Domain.ContentSpecs.Payloads.PayloadRules.SplitPipeRow("| Item | Cost $50 | Discount <$100 |");
        Assert.Equal(3, pipeCells.Count);

        Assert.False(Meloberry.Domain.ContentSpecs.Specs.Link.MarkdownFenceHelper.TryOpenCodeFence("```inline code```", out _));
        Assert.True(Meloberry.Domain.ContentSpecs.Specs.Link.MarkdownFenceHelper.TryOpenCodeFence("```csharp", out _));
    }
}

public sealed class KernelHardeningTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"mby_kernel_harden_{Guid.NewGuid():N}");

    public KernelHardeningTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    private string SubDir(string name)
    {
        var dir = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task MutableWorkingDirectoryProvider_And_JsonInputLoader_ResolveRelativePathsAgainstActiveDirectory()
    {
        var dirA = SubDir("ws_a");
        var dirB = SubDir("ws_b");
        var subInB = Path.Combine(dirB, "nested");
        Directory.CreateDirectory(subInB);

        var sessionInB = Path.Combine(dirB, "session.json");
        await File.WriteAllTextAsync(sessionInB, """{"schemaVersion":"0.0","title":"FromDirB","components":[{"id":"a1","kind":"article","title":"Intro","specs":[{"id":"t1","topic":"text","data":{"text":"Hello"}}]}]}""");

        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(o => o.AppDataDirectory = SubDir("rel_appdata"));
        services.AddMutableWorkingDirectory(dirA);

        using var sp = services.BuildServiceProvider();
        var provider = sp.GetRequiredService<IMutableWorkingDirectoryProvider>();
        Assert.False(provider.FileExists("session.json"));
        Assert.False(provider.DirectoryExists("nested"));

        var switched = provider.SetActiveDirectory(dirB);
        Assert.True(switched.IsSuccess);
        Assert.True(provider.FileExists("session.json"));
        Assert.True(provider.DirectoryExists("nested"));
        Assert.Equal(Path.GetFullPath(sessionInB), provider.ResolvePath("session.json"));

        // Invalid path characters must return false without throwing
        Assert.False(provider.FileExists("bad\0file.json"));
        Assert.False(provider.DirectoryExists("bad\0dir"));

        using var scope = sp.CreateScope();
        var readiness = scope.ServiceProvider.GetRequiredService<CheckSessionReadinessHandler>();
        var wsLoaded = await readiness.HandleAsync(new CheckSessionReadinessQuery(Target: "session.json"));
        Assert.True(wsLoaded.IsSuccess, wsLoaded.Error?.Description);
        Assert.True(wsLoaded.Value.IsReady);
    }

    [Fact]
    public async Task ChainTransactionManager_NestedCommitMergesIntoOuterScope_AndOuterRollbackRestoresAll()
    {
        var appData = SubDir("tx_appdata");
        var txRoot = SubDir("tx_temp");
        var work = SubDir("tx_work");

        var sharedFile = Path.Combine(work, "shared.txt");
        var innerExisting = Path.Combine(work, "inner_existing.txt");
        var innerNew = Path.Combine(work, "inner_new.txt");

        await File.WriteAllTextAsync(sharedFile, "v0");
        await File.WriteAllTextAsync(innerExisting, "orig");

        var opts = new MeloberryStorageOptions { AppDataDirectory = appData };
        var diag = new KernelDiagnosticsSink(opts);
        var txMgr = new ChainTransactionManager(opts, diag, txRoot);

        using (var outer = txMgr.Begin())
        {
            txMgr.BackupFileForRollback(sharedFile);
            await File.WriteAllTextAsync(sharedFile, "v1");

            using (var inner = txMgr.Begin())
            {
                txMgr.BackupFileForRollback(sharedFile);
                await File.WriteAllTextAsync(sharedFile, "v2");

                txMgr.BackupFileForRollback(innerExisting);
                await File.WriteAllTextAsync(innerExisting, "changed");

                txMgr.BackupFileForRollback(innerNew);
                await File.WriteAllTextAsync(innerNew, "created_inside_inner");

                inner.Commit();
            }

            // Inner committed, so changes are currently visible on disk
            Assert.Equal("v2", await File.ReadAllTextAsync(sharedFile));
            Assert.Equal("changed", await File.ReadAllTextAsync(innerExisting));
            Assert.True(File.Exists(innerNew));

            // Now outer rolls back: outer baseline ("v0") must win for sharedFile,
            // and inner's changes to innerExisting & innerNew must also be undone.
            outer.Rollback();
        }

        Assert.Equal("v0", await File.ReadAllTextAsync(sharedFile));
        Assert.Equal("orig", await File.ReadAllTextAsync(innerExisting));
        Assert.False(File.Exists(innerNew));
        Assert.Empty(Directory.GetDirectories(txRoot, "mby_tx_*"));
    }

    [Fact]
    public async Task TransactionJanitor_SweepsUnlockedOrphans_AndSkipsLiveTransactions()
    {
        var appData = SubDir("janitor_appdata");
        var txRoot = SubDir("janitor_tx_root");

        // Create a simulated dead orphan from a prior crash (unlocked .tx.lock)
        var orphanDir = Path.Combine(txRoot, "mby_tx_orphan_dead");
        Directory.CreateDirectory(orphanDir);
        await File.WriteAllTextAsync(Path.Combine(orphanDir, ActiveChainTransaction.LockFileName), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(orphanDir, "stale.bak"), "orphan");

        var opts = new MeloberryStorageOptions { AppDataDirectory = appData };
        var diag = new KernelDiagnosticsSink(opts);
        var txMgr = new ChainTransactionManager(opts, diag, txRoot);

        // Start a live transaction (its Begin triggers one-shot sweep, which cleans the orphan while keeping itself)
        using var liveScope = txMgr.Begin();
        Assert.False(Directory.Exists(orphanDir));

        var liveDirs = Directory.GetDirectories(txRoot, "mby_tx_*");
        Assert.Single(liveDirs);
        var liveDir = liveDirs[0];

        // Create a second dead orphan while liveScope is active, then explicitly sweep
        var orphanDir2 = Path.Combine(txRoot, "mby_tx_orphan_dead2");
        Directory.CreateDirectory(orphanDir2);
        await File.WriteAllTextAsync(Path.Combine(orphanDir2, ActiveChainTransaction.LockFileName), string.Empty);

        int swept = TransactionJanitor.SweepOrphanedTransactions(diag, txRoot);
        Assert.Equal(1, swept);
        Assert.False(Directory.Exists(orphanDir2));
        Assert.True(Directory.Exists(liveDir));

        var events = diag.GetRecentEvents();
        Assert.Contains(events, e => e.Source == nameof(TransactionJanitor) && e.Severity == KernelDiagnosticSeverity.Info);

        liveScope.Commit();
        Assert.False(Directory.Exists(liveDir));
    }

    [Fact]
    public async Task MonotonicTimestampIdGenerator_NamedMutex_ProducesUniqueIdsWithoutLockFile()
    {
        var appData = SubDir("id_mutex_appdata");
        var opts = new MeloberryStorageOptions { AppDataDirectory = appData };
        var generators = Enumerable.Range(0, 4)
            .Select(_ => new MonotonicTimestampIdGenerator(opts))
            .ToArray();

        var tasks = generators.Select(g => Task.Run(() =>
            Enumerable.Range(0, 25).Select(_ => g.NewSessionId()).ToList())).ToArray();

        var allIds = (await Task.WhenAll(tasks)).SelectMany(x => x).ToList();

        Assert.Equal(100, allIds.Count);
        Assert.Equal(100, allIds.Distinct(StringComparer.Ordinal).Count());
        Assert.All(allIds, id => Assert.Matches(new Regex(@"^Session_\d{8}_\d{6}_\d{3}$"), id));
        Assert.True(File.Exists(Path.Combine(appData, ".mby_id_clock")));
        Assert.False(File.Exists(Path.Combine(appData, ".mby_id_clock.lock")));
    }

    [Fact]
    public void KernelDiagnosticsSink_LazyCreatesLog_CapsRingBuffer_AndRotatesAtThreshold()
    {
        var appData = SubDir("diag_appdata");
        var opts = new MeloberryStorageOptions { AppDataDirectory = appData };
        var sink = new KernelDiagnosticsSink(opts, TimeProvider.System, maxRingBufferEntries: 256, maxLogFileBytes: 1024);

        // Lazy creation: no logs/ folder until first event
        Assert.False(Directory.Exists(opts.LogsDirectory));
        Assert.Empty(sink.GetRecentEvents());

        for (int i = 0; i < 300; i++)
        {
            sink.Record(KernelDiagnosticSeverity.Warning, "TestSource", $"Diagnostic event #{i:D3} with padding payload");
        }

        var recent = sink.GetRecentEvents();
        Assert.Equal(256, recent.Count);
        Assert.Contains("#044", recent[0].Message);
        Assert.Contains("#299", recent[^1].Message);

        Assert.True(File.Exists(sink.LogFilePath));
        Assert.True(File.Exists(sink.BackupLogFilePath));
    }

    [Fact]
    public async Task SqliteAppSettingsStore_RunsContributorsOnceUnderConcurrency_AndCreatesDomainTables()
    {
        var appData = SubDir("sqlite_init_appdata");
        var opts = new MeloberryStorageOptions { AppDataDirectory = appData };
        var countingContributor = new CountingSchemaContributor();

        var store = new SqliteAppSettingsStore(
            opts,
            [
                new LayoutsAppSettingsSchemaContributor(),
                new WorkspacesAppSettingsSchemaContributor(),
                new MediaAppSettingsSchemaContributor(),
                countingContributor
            ]);

        var initTasks = Enumerable.Range(0, 12)
            .Select(_ => store.EnsureInitializedAsync())
            .ToArray();
        await Task.WhenAll(initTasks);

        Assert.Equal(1, countingContributor.InvocationCount);

        await using var conn = await store.OpenConfiguredAppConnectionAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            tables.Add(reader.GetString(0));

        Assert.Contains("LayoutProfiles", tables);
        Assert.Contains("WorkspaceRegistry", tables);
        Assert.Contains("GuiPresenceHint", tables);
        Assert.Contains("VaultAssets", tables);
        Assert.Contains("SessionAssetLinks", tables);
    }

    [Fact]
    public void AssemblyHostMetadataProvider_AggregatesSortedCapabilitiesIncludingNativePdf()
    {
        var services = new ServiceCollection();
        services.AddApplication();
        services.AddInfrastructure(o => o.AppDataDirectory = SubDir("caps_appdata"));

        using var sp = services.BuildServiceProvider();
        var meta = sp.GetRequiredService<IHostMetadataProvider>().GetMetadata();

        Assert.NotNull(meta.Capabilities);
        var caps = meta.Capabilities!;
        Assert.Equal(caps.OrderBy(c => c, StringComparer.Ordinal).ToArray(), caps);
        Assert.Equal(caps.Distinct(StringComparer.Ordinal).Count(), caps.Count);

        Assert.Contains("session.save", caps);
        Assert.Contains("batch.atomic", caps);
        Assert.Contains("review.ingest", caps);
        Assert.Contains("pdf.index", caps);
        Assert.Contains("pdf.extract", caps);
        Assert.Contains("pdf.text", caps);
        Assert.Contains("pdf.unpack", caps);
        Assert.Contains("pdf.render", caps);
        Assert.Contains("pdf.masks", caps);
        Assert.Contains("pdf.model", caps);
        Assert.Contains("pdf.runtime", caps);
    }

    [Fact]
    public void EntityLayoutValidationRegistry_ExplicitStartupRegistration_ValidatesWithoutReflection()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        var session = StudySession.Create("Session_20261225_120000_001", _tempRoot).Value;
        var comp = session.AddComponent("Component_1", ComponentKind.Article, null).Value;

        var ok = comp.SetLayoutOverride("hotspotPinSizePx", "30");
        Assert.True(ok.IsSuccess, ok.Error?.Description);
        Assert.NotEmpty(EntityLayoutValidationRegistry.GetAllLayoutPropertyDescriptors());
    }

    private sealed class CountingSchemaContributor : IAppSettingsSchemaContributor
    {
        private int _count;
        public int InvocationCount => Volatile.Read(ref _count);

        public Task EnsureSchemaAsync(SqliteConnection conn, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }
    }
}

public sealed class KernelSecurityAndIoGuardsTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_phase1_guards");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PathConfinement_RejectsNtfsJunctionEscape_AcrossAllResolutionMethods()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var ws = _fx.SubDir("junction_ws");
        var outside = _fx.SubDir("outside_secret");
        var secretFile = Path.Combine(outside, "secret.md");
        await File.WriteAllTextAsync(secretFile, "TOP_SECRET_OUTSIDE_CONTENT");

        var junctionPath = Path.Combine(ws, "linked_out");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{outside}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using (var proc = Process.Start(psi)!)
        {
            await proc.WaitForExitAsync();
            Assert.Equal(0, proc.ExitCode);
        }

        try
        {
            Assert.False(PathConfinement.TryResolveInside(ws, "linked_out/secret.md", out _));
            Assert.False(PathConfinement.TryResolveInside(ws, "linked_out/nonexistent_tail.md", out _));
            Assert.False(PathConfinement.TryResolveInsideAllowingAbsolute(ws, Path.Combine(junctionPath, "secret.md"), out _));
            Assert.False(PathConfinement.TryResolveRelativeInsideRoot(ws, "linked_out/secret.md", ws, out _));

            // Junction targeting protected directory is also detected by IsSameOrInsideDirectory
            Assert.True(PathConfinement.IsSameOrInsideDirectory(outside, junctionPath));
            Assert.True(PathConfinement.IsSameOrInsideDirectory(outside, Path.Combine(junctionPath, "sub")));
        }
        finally
        {
            if (Directory.Exists(junctionPath))
                Directory.Delete(junctionPath, recursive: false);
        }
    }

    [Fact]
    public async Task JsonInputLoader_And_ExportPresetHandler_RejectDirectoriesAsFilePaths()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var existingDir = _fx.SubDir("dir_as_file");

        // VER-30: JsonInputLoader (via CheckSessionReadinessHandler) rejects existing directory with Cli.InvalidPath (Validation)
        var readiness = scope.ServiceProvider.GetRequiredService<CheckSessionReadinessHandler>();
        var readRes = await readiness.HandleAsync(new CheckSessionReadinessQuery(Target: existingDir));
        Assert.False(readRes.IsSuccess);
        Assert.Equal("Cli.InvalidPath", readRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, readRes.Error.Type);

        // VER-74: ExportPresetHandler rejects existing directory without writing <dir>.mbypreset
        var exportHandler = scope.ServiceProvider.GetRequiredService<ExportPresetHandler>();
        var ws = _fx.SubDir("ws_preset");
        var exportRes = await exportHandler.HandleAsync(new ExportPresetCommand(
            OutputFilePath: existingDir,
            WorkspacePath: ws));
        Assert.False(exportRes.IsSuccess);
        Assert.Equal(ErrorType.Validation, exportRes.Error!.Type);
        Assert.False(File.Exists(existingDir + ".mbypreset"));
    }

    [Fact]
    public async Task MbypkgReader_RejectsZeroByteCorruptArchives_DirectoryPackage_And_FileDestination()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var inspect = scope.ServiceProvider.GetRequiredService<InspectPackageHandler>();
        var import = scope.ServiceProvider.GetRequiredService<ImportPackageHandler>();

        var ioDir = _fx.SubDir("pkg_io");
        var zeroFile = Path.Combine(ioDir, "empty.mbypkg");
        await File.WriteAllBytesAsync(zeroFile, []);
        var corruptFile = Path.Combine(ioDir, "corrupt.mbypkg");
        await File.WriteAllTextAsync(corruptFile, "not a zip archive at all");
        var existingFile = Path.Combine(ioDir, "blocker.txt");
        await File.WriteAllTextAsync(existingFile, "i am a regular file");

        var rZero = await inspect.HandleAsync(new InspectPackageQuery(zeroFile));
        Assert.False(rZero.IsSuccess);
        Assert.Equal("Package.Invalid", rZero.Error!.Code);
        Assert.Equal(ErrorType.Validation, rZero.Error.Type);

        var rCorrupt = await inspect.HandleAsync(new InspectPackageQuery(corruptFile));
        Assert.False(rCorrupt.IsSuccess);
        Assert.Equal("Package.Invalid", rCorrupt.Error!.Code);
        Assert.Equal(ErrorType.Validation, rCorrupt.Error.Type);

        var rDir = await inspect.HandleAsync(new InspectPackageQuery(ioDir));
        Assert.False(rDir.IsSuccess);
        Assert.Equal("Package.Invalid", rDir.Error!.Code);
        Assert.Equal(ErrorType.Validation, rDir.Error.Type);

        var rImpCorrupt = await import.HandleAsync(new ImportPackageCommand(corruptFile, existingFile));
        Assert.False(rImpCorrupt.IsSuccess);
        Assert.Equal(ErrorType.Validation, rImpCorrupt.Error!.Type);
    }

    [Fact]
    public async Task PullAndCheckout_RejectProtectedSessionsStorage_And_ExistingRegularFile()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();

        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var checkout = scope.ServiceProvider.GetRequiredService<CheckoutAgentWorkbenchHandler>();
        var pull = scope.ServiceProvider.GetRequiredService<PullSessionMetadataHandler>();
        var storagePaths = scope.ServiceProvider.GetRequiredService<IStoragePathProvider>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Guard Test", Subject: "Security", Topic: "Guards"))).Value;

        // VER-04: pull into managed SessionsDirectory must fail with Session.ProtectedStorage
        var badPullProtected = await pull.HandleAsync(new PullSessionMetadataCommand(
            created.SessionId,
            Path.Combine(storagePaths.SessionsDirectory, "nested_pull")));
        Assert.False(badPullProtected.IsSuccess);
        Assert.Equal("Session.ProtectedStorage", badPullProtected.Error!.Code);
        Assert.Equal(ErrorType.Validation, badPullProtected.Error.Type);

        // VER-40: checkout & pull into existing regular file must return Session.InvalidDirectory (Validation, not IOException)
        var blockerFile = Path.Combine(_fx.SubDir("file_targets"), "existing.txt");
        await File.WriteAllTextAsync(blockerFile, "not a dir");

        var badCheckoutFile = await checkout.HandleAsync(new CheckoutAgentWorkbenchCommand(created.SessionId, blockerFile));
        Assert.False(badCheckoutFile.IsSuccess);
        Assert.Equal("Session.InvalidDirectory", badCheckoutFile.Error!.Code);
        Assert.Equal(ErrorType.Validation, badCheckoutFile.Error.Type);

        var badPullFile = await pull.HandleAsync(new PullSessionMetadataCommand(created.SessionId, blockerFile));
        Assert.False(badPullFile.IsSuccess);
        Assert.Equal("Session.InvalidDirectory", badPullFile.Error!.Code);
        Assert.Equal(ErrorType.Validation, badPullFile.Error.Type);
    }
}
