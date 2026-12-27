using System.Text.RegularExpressions;
using Meloberry.Application;
using Meloberry.Application.Kernel;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Kernel;
using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.Media;
using Meloberry.Infrastructure.Workspaces;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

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
        Assert.Contains("analyze.ingest", caps);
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
