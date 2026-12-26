using Meloberry.Application.Drafting;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Workspaces;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class ManagedSessionsAndVaultTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_managed_vault");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task UploadVault_DeduplicatesIdenticalContentAcrossSessions_And_PrunesOnlyWhenLastReferenceRemoved()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var uploadAsset = scope.ServiceProvider.GetRequiredService<UploadSessionAssetHandler>();
        var vault = scope.ServiceProvider.GetRequiredService<IUploadVaultStore>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var s1 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Biology 101", Subject: "Biology", Topic: "Cell Biology"))).Value;
        var s2 = (await createSession.HandleAsync(new CreateManagedSessionCommand(Title: "Biology 102", Subject: "Biology", Topic: "Genetics"))).Value;

        var srcDir = _fx.SubDir("vault_inputs");
        var fileA = Path.Combine(srcDir, "cell_diagram_v1.png");
        var fileB = Path.Combine(srcDir, "cell_diagram_copy.png");
        await TestAssets.WritePngAsync(fileA);
        File.Copy(fileA, fileB);

        var up1 = await uploadAsset.HandleAsync(new UploadSessionAssetCommand(s1.SessionId, fileA, "source"));
        Assert.True(up1.IsSuccess, up1.Error?.Description);
        Assert.False(up1.Value.Deduplicated);
        Assert.Equal(64, up1.Value.Sha256.Length);
        Assert.True(File.Exists(up1.Value.VaultFilePath));

        var up2 = await uploadAsset.HandleAsync(new UploadSessionAssetCommand(s2.SessionId, fileB, "source"));
        Assert.True(up2.IsSuccess, up2.Error?.Description);
        Assert.True(up2.Value.Deduplicated);
        Assert.Equal(up1.Value.Sha256, up2.Value.Sha256);
        Assert.Equal(up1.Value.VaultFilePath, up2.Value.VaultFilePath);

        // Deleting first session must keep the shared physical Vault file because s2 still links it
        await repo.DeleteSessionAsync(s1.SessionId);
        Assert.True(File.Exists(up1.Value.VaultFilePath));
        Assert.Single(await vault.ListSessionUploadsAsync(s2.SessionId));

        // Deleting second session removes the final reference, leaving an orphan until media cleanup runs (VER-39)
        await repo.DeleteSessionAsync(s2.SessionId);
        Assert.Empty(await vault.ListSessionUploadsAsync(s2.SessionId));
        Assert.True(File.Exists(up1.Value.VaultFilePath));
        var overview = await vault.GetLibraryOverviewAsync();
        Assert.Equal(1, overview.OrphanedAssetCount);

        var cleanup = await vault.PruneOrphanedAssetsAsync();
        Assert.Equal(1, cleanup.RemovedAssetCount);
        Assert.False(File.Exists(up1.Value.VaultFilePath));
        Assert.Null(await vault.ResolveVaultFilePathAsync(up1.Value.Sha256));
    }

    [Fact]
    public async Task ManagedSession_UpdatesInPlaceWithStableSessionId_AcrossRepeatedFinalizes()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var draftRepo = scope.ServiceProvider.GetRequiredService<IDraftRepository>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Stable Session V1",
            EnsureDefaultComponent: true,
            Subject: "Physiology",
            Topic: "Homeostasis"))).Value;

        var initialDraft = (await draftRepo.LoadOrCreateDefaultAsync(created.StorageDirectory)).Value;
        Assert.True(initialDraft.AddSpec(initialDraft.Components[0].Id, "text", 1, null, null, null, null).IsSuccess);
        await draftRepo.SaveAsync(created.StorageDirectory, initialDraft);

        var webOut1 = _fx.SubDir("stable_web_1");
        var fin1 = await finalize.HandleAsync(new FinalizeDraftCommand(
            SessionId: created.SessionId,
            AllowPlaceholders: true,
            OutputDirectory: webOut1));
        Assert.True(fin1.IsSuccess, fin1.Error?.Description);
        Assert.Equal(created.SessionId, fin1.Value.TargetId);

        // Edit the draft title and finalize again; the session ID must stay identical
        var draft = (await draftRepo.LoadOrCreateDefaultAsync(created.StorageDirectory)).Value;
        Assert.True(draft.PatchMetadata(
            title: "Stable Session V2",
            hasTitle: true,
            description: "Updated in place",
            hasDescription: true,
            workflowMode: null,
            usePdfExtraction: null,
            allowPlaceholdersOnFinalize: null,
            sourceText: null,
            hasSourceText: false).IsSuccess);
        await draftRepo.SaveAsync(created.StorageDirectory, draft);

        var webOut2 = _fx.SubDir("stable_web_2");
        var fin2 = await finalize.HandleAsync(new FinalizeDraftCommand(
            SessionId: created.SessionId,
            AllowPlaceholders: true,
            OutputDirectory: webOut2));
        Assert.True(fin2.IsSuccess, fin2.Error?.Description);
        Assert.Equal(created.SessionId, fin2.Value.TargetId);

        var entry = await repo.GetCatalogEntryAsync(created.SessionId);
        Assert.NotNull(entry);
        Assert.Equal("Stable Session V2", entry!.Title);
        Assert.Equal("Ready", entry.Status);
        Assert.Single(await repo.ListWorkspacesAsync(includeAll: true));
    }

    [Fact]
    public async Task CorruptedSessionMetadata_ReportsDamagedDiagnostics_And_CanStillBeDeletedSafely()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var draftRepo = scope.ServiceProvider.GetRequiredService<IDraftRepository>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Tamper Test",
            EnsureDefaultComponent: true,
            Subject: "Pathology",
            Topic: "Diagnostics"))).Value;

        var initialDraft = (await draftRepo.LoadOrCreateDefaultAsync(created.StorageDirectory)).Value;
        Assert.True(initialDraft.AddSpec(initialDraft.Components[0].Id, "text", 1, null, null, null, null).IsSuccess);
        await draftRepo.SaveAsync(created.StorageDirectory, initialDraft);

        var fin = await finalize.HandleAsync(new FinalizeDraftCommand(
            SessionId: created.SessionId,
            AllowPlaceholders: true,
            OutputDirectory: _fx.SubDir("tamper_web")));
        Assert.True(fin.IsSuccess, fin.Error?.Description);

        // Voluntarily corrupt the managed session SQLite file
        var dbPath = Path.Combine(created.StorageDirectory, $"{created.SessionId}.db");
        await File.WriteAllTextAsync(dbPath, "corrupted-not-a-sqlite-db");

        var diag = await repo.FindSessionWithDiagnosticsAsync(created.SessionId);
        Assert.False(diag.IsSuccess);
        Assert.Equal("Session.MetadataDamaged", diag.Error!.Code);

        var catalogEntry = await repo.GetCatalogEntryAsync(created.SessionId);
        Assert.NotNull(catalogEntry);
        Assert.Equal("Damaged", catalogEntry!.Status);
        Assert.False(string.IsNullOrWhiteSpace(catalogEntry.LastError));

        // Deletion must succeed cleanly without trying to parse the corrupted database
        await repo.DeleteSessionAsync(created.SessionId);
        Assert.Null(await repo.GetCatalogEntryAsync(created.SessionId));
        Assert.False(Directory.Exists(created.StorageDirectory));
    }

    [Fact]
    public async Task Resolver_NeverAutoTargetsGuiSession_And_CheckoutAndPullWorkCleanly()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var uploadAsset = scope.ServiceProvider.GetRequiredService<UploadSessionAssetHandler>();
        var checkout = scope.ServiceProvider.GetRequiredService<CheckoutAgentWorkbenchHandler>();
        var pull = scope.ServiceProvider.GetRequiredService<PullSessionMetadataHandler>();
        var resolver = scope.ServiceProvider.GetRequiredService<ManagedSessionResolver>();
        var storagePaths = scope.ServiceProvider.GetRequiredService<IStoragePathProvider>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Neuroanatomy",
            GuiProcessId: Environment.ProcessId,
            Subject: "Anatomy",
            Topic: "Neuroanatomy"))).Value;

        var imgPath = Path.Combine(_fx.SubDir("neuro_src"), "brain.png");
        await TestAssets.WritePngAsync(imgPath);
        Assert.True((await uploadAsset.HandleAsync(new UploadSessionAssetCommand(created.SessionId, imgPath))).IsSuccess);

        // Ambiguous resolution in an unlinked directory must NOT auto-target the GUI active session
        var unlinkedDir = _fx.SubDir("unlinked_agent_dir");
        var ambiguous = await resolver.ResolveTargetSessionAsync(explicitSessionId: null, workingDirectory: unlinkedDir);
        Assert.False(ambiguous.IsSuccess);
        Assert.Equal("Session.TargetRequired", ambiguous.Error!.Code);
        Assert.Contains(created.SessionId, ambiguous.Error.Description);
        Assert.Contains("[open in Studio]", ambiguous.Error.Description);

        // Checkout inside protected LocalAppData/sessions must be rejected
        var badCheckout = await checkout.HandleAsync(new CheckoutAgentWorkbenchCommand(
            created.SessionId,
            Path.Combine(storagePaths.SessionsDirectory, "nested_bad")));
        Assert.False(badCheckout.IsSuccess);
        Assert.Equal("Session.ProtectedStorage", badCheckout.Error!.Code);

        // Disposable workbench checkout writes pointer, AGENTS.md, uploads, and draft snapshot
        var workbenchDir = _fx.SubDir("agent_workbench");
        var coRes = await checkout.HandleAsync(new CheckoutAgentWorkbenchCommand(created.SessionId, workbenchDir));
        Assert.True(coRes.IsSuccess, coRes.Error?.Description);
        Assert.True(File.Exists(coRes.Value.PointerFilePath));
        Assert.True(File.Exists(coRes.Value.AgentsMdPath));
        Assert.Equal(1, coRes.Value.CopiedUploadCount);
        Assert.True(File.Exists(coRes.Value.DraftSnapshotPath!));

        // Resolver now picks up the .meloberry-session pointer inside the workbench
        var resolvedFromPointer = await resolver.ResolveTargetSessionAsync(explicitSessionId: null, workingDirectory: workbenchDir);
        Assert.True(resolvedFromPointer.IsSuccess);
        Assert.Equal(created.SessionId, resolvedFromPointer.Value.SessionId);
        Assert.Equal("pointer", resolvedFromPointer.Value.Source);

        // Pull metadata + uploads to a target folder
        var pullDir = _fx.SubDir("pulled_meta");
        var pullRes = await pull.HandleAsync(new PullSessionMetadataCommand(created.SessionId, pullDir, IncludeUploads: true));
        Assert.True(pullRes.IsSuccess, pullRes.Error?.Description);
        Assert.True(File.Exists(pullRes.Value.MetadataFilePath));
        Assert.True(File.Exists(pullRes.Value.DraftFilePath!));
        Assert.Equal(1, pullRes.Value.CopiedUploadCount);
    }
}
