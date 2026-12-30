using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Media;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs.Payloads;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces.Presets;
using Meloberry.Domain.Workspaces;
using Meloberry.Infrastructure.ContentSpecs;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;
using System.Text.Json;
using Xunit;

namespace Meloberry.UnitTests.Workspaces;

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
    public async Task ManagedSession_UpdatesInPlaceWithStableSessionId_AcrossRepeatedBuilds()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var buildWeb = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Stable Session V1",
            EnsureDefaultComponent: true,
            Subject: "Physiology",
            Topic: "Homeostasis"))).Value;

        var compId = created.Session.Components![0].Id;
        using var txtDoc = JsonDocument.Parse("""{"text":"Homeostasis keeps internal variables stable."}""");
        var addRes = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text", 1, ContentMode: SpecContentMode.Data, Data: txtDoc.RootElement.Clone()),
            created.SessionId));
        Assert.True(addRes.IsSuccess, addRes.Error?.Description);

        var webOut1 = _fx.SubDir("stable_web_1");
        var build1 = await buildWeb.HandleAsync(new BuildWebAppCommand(created.SessionId, webOut1));
        Assert.True(build1.IsSuccess, build1.Error?.Description);
        Assert.Equal(created.SessionId, build1.Value.TargetId);

        // Edit the session title in place and rebuild; the session ID must stay identical
        var patchRes = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.PatchMeta(Title: "Stable Session V2", HasTitle: true, Description: "Updated in place", HasDescription: true),
            created.SessionId));
        Assert.True(patchRes.IsSuccess, patchRes.Error?.Description);

        var webOut2 = _fx.SubDir("stable_web_2");
        var build2 = await buildWeb.HandleAsync(new BuildWebAppCommand(created.SessionId, webOut2));
        Assert.True(build2.IsSuccess, build2.Error?.Description);
        Assert.Equal(created.SessionId, build2.Value.TargetId);

        var entry = await repo.GetCatalogEntryAsync(created.SessionId);
        Assert.NotNull(entry);
        Assert.Equal("Stable Session V2", entry!.Title);
        Assert.Equal("Active", entry.Status);
        Assert.Equal(0, entry.PendingSpecCount);
        Assert.Single(await repo.ListWorkspacesAsync(includeAll: true));
    }

    [Fact]
    public async Task CorruptedSessionMetadata_ReportsDamagedDiagnostics_And_CanStillBeDeletedSafely()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Tamper Test",
            EnsureDefaultComponent: true,
            Subject: "Pathology",
            Topic: "Diagnostics"))).Value;

        using var txtDoc = JsonDocument.Parse("""{"text":"Diagnostics text."}""");
        var addRes = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(created.Session.Components![0].Id, "text", 1, ContentMode: SpecContentMode.Data, Data: txtDoc.RootElement.Clone()),
            created.SessionId));
        Assert.True(addRes.IsSuccess, addRes.Error?.Description);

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

        // Disposable workbench checkout writes pointer, AGENTS.md, uploads, and canonical session.json
        var workbenchDir = _fx.SubDir("agent_workbench");
        var coRes = await checkout.HandleAsync(new CheckoutAgentWorkbenchCommand(created.SessionId, workbenchDir));
        Assert.True(coRes.IsSuccess, coRes.Error?.Description);
        Assert.True(File.Exists(coRes.Value.PointerFilePath));
        Assert.True(File.Exists(coRes.Value.AgentsMdPath));
        Assert.Equal(1, coRes.Value.CopiedUploadCount);
        Assert.True(File.Exists(coRes.Value.SessionJsonPath!));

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
        Assert.True(File.Exists(pullRes.Value.SessionJsonPath!));
        Assert.Equal(1, pullRes.Value.CopiedUploadCount);
    }
}

public sealed class UnifiedSessionAuthoringTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_unified_authoring");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PendingSpecs_AutoSave_PromoteToTypedEntities_PreservingSortIndexAndRefKey()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var editor = scope.ServiceProvider.GetRequiredService<GetSessionEditorHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "Auto-Save Session",
            Subject: "Pharmacology",
            Topic: "Autonomics"))).Value;

        var quizId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quick Quiz"), created.SessionId))).Value.TargetComponentId!;

        // 1. Add first valid MCQ
        using var q1Valid = JsonDocument.Parse("""{"text":"Q1 valid?","options":[{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}]}""");
        var add1 = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(quizId, "mcq", 1, ContentMode: SpecContentMode.Data, Data: q1Valid.RootElement.Clone()),
            created.SessionId));
        Assert.True(add1.IsSuccess, add1.Error?.Description);
        var q1Id = add1.Value.TargetSpecId!;

        // 2. Add second empty MCQ -> stored in PendingSpecs at SortIndex 2
        var add2 = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(quizId, "mcq", 1), created.SessionId));
        Assert.True(add2.IsSuccess, add2.Error?.Description);
        var q2Id = add2.Value.TargetSpecId!;

        // 3. Add third valid MCQ at SortIndex 3
        using var q3Valid = JsonDocument.Parse("""{"text":"Q3 valid?","options":[{"text":"C","isCorrect":true},{"text":"D","isCorrect":false}]}""");
        var add3 = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(quizId, "mcq", 1, ContentMode: SpecContentMode.Data, Data: q3Valid.RootElement.Clone()),
            created.SessionId));
        Assert.True(add3.IsSuccess, add3.Error?.Description);
        var q3Id = add3.Value.TargetSpecId!;

        var docMid = await repo.LoadSessionDocumentAsync(created.SessionId);
        Assert.NotNull(docMid);
        var pending = Assert.Single(docMid!.PendingSpecs);
        Assert.Equal(q2Id, pending.Id);
        Assert.Equal(2, docMid.Session.Components[0].Quiz!.Questions.Count);

        var entryMid = await repo.GetCatalogEntryAsync(created.SessionId);
        Assert.Equal("Active", entryMid!.Status);
        Assert.Equal(1, entryMid.PendingSpecCount);

        // 4. Promote q2 to valid -> removed from PendingSpecs and stays in middle position (index 1)
        using var q2Valid = JsonDocument.Parse("""{"text":"Q2 promoted?","options":[{"text":"E","isCorrect":true},{"text":"F","isCorrect":false}]}""");
        var promote = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.SetSpecContent(quizId, q2Id, SpecContentMode.Data, Data: q2Valid.RootElement.Clone()),
            created.SessionId));
        Assert.True(promote.IsSuccess, promote.Error?.Description);
        Assert.True(promote.Value.Readiness.IsReady);

        var docAfter = await repo.LoadSessionDocumentAsync(created.SessionId);
        Assert.Empty(docAfter!.PendingSpecs);
        var orderedQuestions = docAfter.Session.Components[0].Quiz!.Questions.OrderBy(q => q.Index).ToList();
        Assert.Equal(3, orderedQuestions.Count);
        Assert.Equal([q1Id, q2Id, q3Id], orderedQuestions.Select(q => q.Id).ToArray());

        var originalRefKey = orderedQuestions[1].RefKey;
        Assert.False(string.IsNullOrWhiteSpace(originalRefKey));

        // 5. Demote q2 temporarily back to invalid -> moves to PendingSpecs while preserving RefKey
        using var q2Invalid = JsonDocument.Parse("""{"text":"","options":[]}""");
        var demote = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.SetSpecContent(quizId, q2Id, SpecContentMode.Data, Data: q2Invalid.RootElement.Clone()),
            created.SessionId));
        Assert.True(demote.IsSuccess, demote.Error?.Description);
        Assert.False(demote.Value.Readiness.IsReady);

        var docDemoted = await repo.LoadSessionDocumentAsync(created.SessionId);
        var demotedPending = Assert.Single(docDemoted!.PendingSpecs);
        Assert.Equal(q2Id, demotedPending.Id);
        Assert.Equal(originalRefKey, demotedPending.RefKey);

        // Editor snapshot still merges in original order [q1, q2, q3]
        var snap = (await editor.HandleAsync(new GetSessionEditorQuery(created.SessionId))).Value;
        Assert.Equal([q1Id, q2Id, q3Id], snap.Session.Components![0].OrderedItems.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task SessionRenderSanitizer_FiltersInvalidItems_DropsEmptyAndIncompleteContainers_StripsDanglingLinks_AndGuardsAllEmpty()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var buildWeb = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var exportPkg = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "Sanitizer Session",
            Subject: "Pathology",
            Topic: "Inflammation"))).Value;

        var art1 = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Valid Article"), created.SessionId))).Value.TargetComponentId!;
        var art2 = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Empty Pending Article"), created.SessionId))).Value.TargetComponentId!;
        var quiz1 = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Partial Quiz"), created.SessionId))).Value.TargetComponentId!;
        var case1 = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.CaseStudy, "Incomplete Case"), created.SessionId))).Value.TargetComponentId!;

        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(art1, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Valid text block." })), created.SessionId));
        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(art1, "link", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { id = "dangling_link", title = "Go", text = $"See [dropped](mby://article/{art2})." })), created.SessionId));
        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(art1, "callout", 1), created.SessionId));

        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(art2, "text", 1), created.SessionId));

        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(quiz1, "mcq", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Valid Q?", options = new[] { new { text = "A", isCorrect = true }, new { text = "B", isCorrect = false } } })), created.SessionId));
        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(quiz1, "mcq", 1), created.SessionId));

        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(case1, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Vignette without questions." })), created.SessionId));

        var strictBuild = await buildWeb.HandleAsync(new BuildWebAppCommand(created.SessionId, _fx.SubDir("strict_fail")));
        Assert.False(strictBuild.IsSuccess);
        Assert.Equal(ErrorType.Validation, strictBuild.Error!.Type);

        var strictPkg = await exportPkg.HandleAsync(new ExportPackageCommand(created.SessionId, Path.Combine(_fx.TempRoot, "strict.mbypkg")));
        Assert.False(strictPkg.IsSuccess);

        var doc = await repo.LoadSessionDocumentAsync(created.SessionId);
        var sanitized = await SessionRenderSanitizer.SanitizeAsync(doc!.Session, doc.PendingSpecs, doc.StorageDirectory, lint);
        Assert.True(sanitized.IsSuccess, sanitized.Error?.Description);
        Assert.Equal(2, sanitized.Value.SanitizedSession.Components.Count);
        Assert.Empty(sanitized.Value.SanitizedSession.Components[0].LinkCards);
        Assert.Contains(sanitized.Value.SkippedItems, s => s.Code == "Article.Empty" && s.ComponentId == art2);
        Assert.Contains(sanitized.Value.SkippedItems, s => s.Code == "CaseStudy.Incomplete" && s.ComponentId == case1);
        Assert.Contains(sanitized.Value.SkippedItems, s => s.Code == "Lint.UnresolvedArticleLink");

        var partialBuild = await buildWeb.HandleAsync(new BuildWebAppCommand(created.SessionId, _fx.SubDir("partial_web"), SkipInvalid: true));
        Assert.True(partialBuild.IsSuccess, partialBuild.Error?.Description);
        Assert.NotNull(partialBuild.Value.SkippedItems);
        Assert.NotEmpty(partialBuild.Value.SkippedItems!);

        var partialPkg = await exportPkg.HandleAsync(new ExportPackageCommand(created.SessionId, Path.Combine(_fx.TempRoot, "partial.mbypkg"), SkipInvalid: true));
        Assert.True(partialPkg.IsSuccess, partialPkg.Error?.Description);
        Assert.NotNull(partialPkg.Value.SkippedItems);
        Assert.NotEmpty(partialPkg.Value.SkippedItems!);

        var emptyOnly = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "All Pending",
            PresetId: "session-standard-study",
            Subject: "Pathology",
            Topic: "Empty"))).Value;
        var emptyBuild = await buildWeb.HandleAsync(new BuildWebAppCommand(emptyOnly.SessionId, _fx.SubDir("empty_web"), SkipInvalid: true));
        Assert.False(emptyBuild.IsSuccess);
        Assert.Equal("Session.NoRenderableContent", emptyBuild.Error!.Code);
    }

    [Fact]
    public async Task ReconcileRefKeyWorkflow_ProtectsSrsCardsForQuestionsTemporarilyInPendingSpecs()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var recorder = scope.ServiceProvider.GetRequiredService<RecordAnalysisToScheduleHandler>();
        var reconcile = scope.ServiceProvider.GetRequiredService<ReconcileRefKeyWorkflow>();
        var scheduleStore = scope.ServiceProvider.GetRequiredService<IReviewScheduleStore>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var created = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "SRS Protection",
            Subject: "Cardiology",
            Topic: "Arrhythmias"))).Value;

        var quizId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quiz"), created.SessionId))).Value.TargetComponentId!;
        var addQ = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(quizId, "mcq", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "Pacemaker?", options = new[] { new { text = "SA node", isCorrect = true }, new { text = "AV node", isCorrect = false } } })),
            created.SessionId));
        var qId = addQ.Value.TargetSpecId!;

        var docBefore = await repo.LoadSessionDocumentAsync(created.SessionId);
        var qEntity = docBefore!.Session.Components[0].Quiz!.Questions[0];
        var refKey = qEntity.RefKey!;

        var now = DateTimeOffset.UtcNow;
        var report = new SessionAnalysisReport(
            SchemaVersion: SessionAnalysisReport.CurrentSchemaVersion,
            WorkspaceId: created.SessionId,
            Title: "SRS Protection",
            StartedAtUtc: now.AddMinutes(-1).ToString("O"),
            CompletedAtUtc: now.ToString("O"),
            TotalDurationMs: 5000,
            Summary: new SessionAnalysisSummary(1, 1, 1, 0, 100.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            Slides: [new SlideAnalysisEntry(1, qId, "mcq", 5000, 1, CheckAttempts: 1, FirstTryCorrect: true, IsCorrect: true, ComponentId: quizId, TopicTitle: "Quiz", RefKey: refKey)],
            WeakItemIds: []);
        Assert.True((await recorder.HandleAsync(new RecordAnalysisToScheduleCommand(report, ReviewedAtUtcOverride: now))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.SetSpecContent(quizId, qId, SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "", options = Array.Empty<object>() })),
            created.SessionId))).IsSuccess);

        await reconcile.ReconcileWorkspaceAsync(created.SessionId);
        var cards = await scheduleStore.GetAllCardsAsync(workspaceIdFilter: created.SessionId);
        Assert.Single(cards);
        Assert.Equal(refKey, cards[0].RefKey);
    }

    [Fact]
    public async Task Presets_BuiltIns_CaseStudyConversion_ApplyToDb_ExportImport_And_BuiltInGuard_Work()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var listHandler = scope.ServiceProvider.GetRequiredService<ListPresetsHandler>();
        var saveHandler = scope.ServiceProvider.GetRequiredService<SavePresetHandler>();
        var deleteHandler = scope.ServiceProvider.GetRequiredService<DeletePresetHandler>();
        var applyHandler = scope.ServiceProvider.GetRequiredService<ApplyPresetHandler>();
        var exportHandler = scope.ServiceProvider.GetRequiredService<ExportPresetHandler>();
        var importHandler = scope.ServiceProvider.GetRequiredService<ImportPresetHandler>();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();

        var listed = (await listHandler.HandleAsync()).Value;
        Assert.True(listed.Presets.Count >= 4);

        var visualClinical = listed.Presets.Single(p => p.Id == "session-visual-clinical");
        Assert.Contains(visualClinical.Components!, c => c.Kind == ComponentKind.CaseStudy);
        Assert.DoesNotContain(visualClinical.Components!.SelectMany(c => c.OrderedItems ?? []), i => i.Topic == "case");

        var examDrill = listed.Presets.Single(p => p.Id == "quiz-exam-drill");
        Assert.Contains(examDrill.Components!, c => c.Kind == ComponentKind.CaseStudy);
        Assert.DoesNotContain(examDrill.Components!.SelectMany(c => c.OrderedItems ?? []), i => i.Topic == "case");

        var delBuiltIn = await deleteHandler.HandleAsync(new DeletePresetCommand("session-standard-study"));
        Assert.False(delBuiltIn.IsSuccess);

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Preset Target",
            Subject: "Medicine",
            Topic: "Presets"))).Value;
        var applied = await applyHandler.HandleAsync(new ApplyPresetCommand(
            PresetId: "session-standard-study",
            SessionId: created.SessionId));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        Assert.Equal(2, applied.Value.Session.Components!.Count);
        Assert.True(applied.Value.Session.PendingSpecCount > 0);

        var presetFile = Path.Combine(_fx.TempRoot, "custom.mbypreset");
        var exported = await exportHandler.HandleAsync(new ExportPresetCommand(
            OutputFilePath: presetFile,
            SessionId: created.SessionId,
            Name: "My Custom Study",
            Description: "Reusable layout",
            SaveToLibrary: true));
        Assert.True(exported.IsSuccess, exported.Error?.Description);
        Assert.True(File.Exists(presetFile));

        var imported = await importHandler.HandleAsync(new ImportPresetCommand(presetFile));
        Assert.True(imported.IsSuccess, imported.Error?.Description);
        Assert.True((await deleteHandler.HandleAsync(new DeletePresetCommand(imported.Value.Id))).IsSuccess);

        var customJson = JsonSerializer.Serialize(new WorkflowPreset(
            Id: "custom-saved",
            Name: "Saved Custom",
            Description: "Test",
            Components: [new PresetComponent("c1", ComponentKind.Article, "Intro", [new PresetSpecItem("s1", "text", 1)])]),
            MeloberryJsonOptions.StrictCamelCase);
        var saved = await saveHandler.HandleAsync(new SavePresetCommand(InlineJson: customJson));
        Assert.True(saved.IsSuccess, saved.Error?.Description);
    }

    [Fact]
    public async Task OpenPackageForEditing_EmitsCanonicalSessionJson_And_BuildAgentPrompt_ReadsUnifiedSession()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var exportPkg = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var openEdit = scope.ServiceProvider.GetRequiredService<OpenPackageForEditingHandler>();
        var buildPrompt = scope.ServiceProvider.GetRequiredService<BuildAgentPromptHandler>();

        var created = (await create.HandleAsync(new CreateManagedSessionCommand(
            Title: "Roundtrip Module",
            Subject: "Anatomy",
            Topic: "Thorax"))).Value;
        var artId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Mediastinum"), created.SessionId))).Value.TargetComponentId!;
        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(artId, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "The mediastinum lies between the pleural cavities." })),
            created.SessionId));

        var promptRes = await buildPrompt.HandleAsync(new BuildAgentPromptQuery(
            SessionId: created.SessionId,
            Mode: "liveAgent",
            EducatorRole: "Anatomy Professor"));
        Assert.True(promptRes.IsSuccess, promptRes.Error?.Description);
        Assert.Contains("Roundtrip Module", promptRes.Value.Markdown);
        Assert.Contains("Anatomy Professor", promptRes.Value.Markdown);
        Assert.True(promptRes.Value.Readiness.IsReady);

        var badRole = await buildPrompt.HandleAsync(new BuildAgentPromptQuery(
            SessionId: created.SessionId,
            Mode: "direct",
            EducatorRole: "Professor"));
        Assert.False(badRole.IsSuccess);

        var pkgPath = Path.Combine(_fx.TempRoot, "roundtrip.mbypkg");
        Assert.True((await exportPkg.HandleAsync(new ExportPackageCommand(created.SessionId, pkgPath))).IsSuccess);

        var editDir = _fx.SubDir("opened_edit_dir");
        var opened = await openEdit.HandleAsync(new OpenPackageForEditingCommand(pkgPath, editDir, ActivateAgentBridge: true));
        Assert.True(opened.IsSuccess, opened.Error?.Description);
        Assert.True(File.Exists(Path.Combine(editDir, "session.json")));
        Assert.True(File.Exists(Path.Combine(editDir, "AGENTS.md")));
        Assert.False(Directory.Exists(Path.Combine(editDir, ".meloberry")));

        Assert.True(SessionEnumParser.TryParseComponentKind("case-study", out var cs) && cs == ComponentKind.CaseStudy);
        Assert.False(SessionEnumParser.TryParseWorkflowMode("classic", out _));
        var plain = PromptRenderer.ToPlainText("```json\n{\"a\":1}\n```\n**Bold**");
        Assert.DoesNotContain("```", plain);
        Assert.Contains("Bold", plain);
    }
}

public sealed class AddressPatchAndLintTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_addr_lint");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task LintMatrix_CoversAllBlockAndQuestionTypes_Links_Warnings_And_ExportBuildGuards()
    {
        using var sp = _fx.CreateProvider("appdata_lint");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();
        var export = scope.ServiceProvider.GetRequiredService<ExportPackageHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("lint_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "img.png"));

        // 1. Export/build blocked by Lint.Failed (e.g. broken native link), succeed once fixed
        var mcqApply = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Broken Link","components":[{"id":"art_bad","kind":"article","title":"Art","specs":[{"id":"s_txt","topic":"text","data":{"text":"See [missing](mby://card/nope)."}}]}]}""", _fx.WorkDir))).Value;
        Assert.Equal("Lint.Failed", (await export.HandleAsync(new ExportPackageCommand(mcqApply.TargetId))).Error!.Code);
        Assert.Equal("Lint.Failed", (await build.HandleAsync(new BuildWebAppCommand(mcqApply.TargetId))).Error!.Code);
        var fixedMcqApply = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Good Quiz","components":[{"id":"q_good","kind":"quiz","title":"Quiz","specs":[{"id":"s_mcq","topic":"mcq","data":{"text":"2+2?","maxOptions":4,"options":[{"text":"3","isCorrect":false},{"text":"4","isCorrect":true}]}}]}]}""", _fx.WorkDir))).Value;
        var fixedLint = (await lint.HandleAsync(new LintCommand(fixedMcqApply.TargetId))).Value;
        Assert.True(fixedLint.IsClean && fixedLint.WarningCount == 1);

        // 2. Session with lint-level errors (unresolved links, duplicate classify/match items, excessive distractors, insufficient case sub-questions)
        var badSpecPath = await WriteTempJsonAsync(srcDir, "broken_all.json", """
        {
          "schemaVersion": "0.0",
          "title": "Broken All",
          "components": [
            {
              "id": "bad_art",
              "kind": "article",
              "title": "Bad Article",
              "specs": [
                { "id": "s_links", "topic": "text", "data": { "text": "Bad [c](mby://card/missing), [a](mby://article/nope), [s](mby://session/Session_Future_001)." } },
                { "id": "s_img", "topic": "image", "data": { "imagePath": "img.png", "alt": "Diag" } }
              ]
            },
            {
              "id": "bad_quiz",
              "kind": "quiz",
              "title": "Bad Quiz",
              "specs": [
                { "id": "s_mech_dup", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "Same" }, { "orderGroup": 2, "text": "same" }] } },
                { "id": "s_mech_dist", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "O1" }, { "orderGroup": 2, "text": "O2" }, { "isDistractor": true, "text": "D1" }, { "isDistractor": true, "text": "D2" }, { "isDistractor": true, "text": "D3" }] } },
                { "id": "s_cls_dup", "topic": "classify", "data": { "buckets": ["B1", "B2"], "items": [{ "bucket": "B1", "text": "Dup" }, { "bucket": "B2", "text": "Dup" }] } }
              ]
            },
            {
              "id": "empty_case",
              "kind": "caseStudy",
              "title": "Incomplete Case",
              "specs": [
                { "id": "cs_vig", "topic": "text", "data": { "text": "Only vignette, no questions." } }
              ]
            }
          ]
        }
        """);

        var badApplied = (await apply.HandleAsync(new ApplySpecCommand(badSpecPath, WorkingDirectory: _fx.WorkDir))).Value;
        var report = (await lint.HandleAsync(new LintCommand(badApplied.TargetId))).Value;
        Assert.False(report.IsClean);

        foreach (var code in new[]
        {
            "Lint.MissingLinkCard", "Lint.UnresolvedArticleLink", "Lint.UnresolvedSessionLink",
            "Lint.DuplicateMechanismStep", "Lint.ExcessiveMechanismDistractors",
            "Lint.DuplicateClassifyItem", "Lint.EmptyComponent"
        })
        {
            Assert.Contains(report.Issues, i => i.Code == code);
        }

        // 3. Broken image file on disk + null Quiz component + corrupt in-DB FillBlank payload
        foreach (var file in Directory.GetFiles(Path.Combine(badApplied.StorageDirectory, "assets")))
            File.Delete(file);
        var brokenImgReport = (await lint.HandleAsync(new LintCommand(badApplied.TargetId))).Value;
        Assert.Contains(brokenImgReport.Issues, i => i.Code == "Lint.BrokenImageFile");

        var nullQuizStorage = _fx.SubDir("work", "Session_20261124_000001_001");
        Directory.CreateDirectory(Path.Combine(nullQuizStorage, "assets"));
        var nullComp = SessionComponent.Rehydrate("Component_20261124_000001_001", "Session_20261124_000001_001", 1, ComponentKind.Quiz, quiz: null, articleBlocks: []);
        await repo.CreateSessionAsync(StudySession.Rehydrate("Session_20261124_000001_001", nullQuizStorage, nullComp.Id, [nullComp], "Null Quiz"));
        Assert.Contains((await lint.HandleAsync(new LintCommand("Session_20261124_000001_001"))).Value.Issues, i => i.Code == "Lint.EmptyComponent");

        var corruptStorage = _fx.SubDir("work", "Session_20261124_120000_993");
        Directory.CreateDirectory(Path.Combine(corruptStorage, "assets"));
        var corruptQuiz = Quiz.Rehydrate("Component_20261124_120000_993", QuizType.Mixed, corruptStorage,
            [PayloadQuestion.Rehydrate("Q_20261124_120000_993", "Component_20261124_120000_993", 1, QuestionType.FillBlank, """{"text":"Enzyme is {{PFK-1}}."}""")], "Corrupt");
        var corruptComp = SessionComponent.Rehydrate("Component_20261124_120000_993", "Session_20261124_120000_993", 1, ComponentKind.Quiz, corruptQuiz, [], title: "Corrupt");
        await repo.CreateSessionAsync(StudySession.Rehydrate("Session_20261124_120000_993", corruptStorage, corruptComp.Id, [corruptComp], "Corrupt"));
        Assert.Contains((await lint.HandleAsync(new LintCommand("Session_20261124_120000_993"))).Value.Issues, i => i.Code == "Lint.InvalidQuestionPayload");

        // 4. Phase 3 Max* lint warnings when density thresholds are exceeded
        var denseHotspots = string.Join(",", Enumerable.Range(1, PayloadRules.MaxHotspots + 1).Select(idx => $"{{\"label\":\"H{idx}\",\"note\":\"Note {idx}\",\"rect\":[0.1,0.1,0.1,0.1]}}"));
        var denseSteps = string.Join(",", Enumerable.Range(1, PayloadRules.MaxRevealSteps + 1).Select(idx => $"{{\"heading\":\"S{idx}\",\"body\":\"B{idx}\"}}"));
        var denseBuckets = string.Join(",", Enumerable.Range(1, PayloadRules.MaxClassifyBuckets + 1).Select(idx => $"\"B{idx}\""));
        var denseItems = string.Join(",", Enumerable.Range(1, PayloadRules.MaxClassifyItems + 1).Select(idx => $"{{\"bucket\":\"B{(idx % (PayloadRules.MaxClassifyBuckets + 1)) + 1}\",\"text\":\"Item {idx}\"}}"));
        var densePairs = string.Join(",", Enumerable.Range(1, PayloadRules.MaxMatchPairs + 1).Select(idx => $"{{\"left\":\"L{idx}\",\"right\":\"R{idx}\"}}"));
        var denseSpecPath = await WriteTempJsonAsync(srcDir, "dense_warnings.json", $$"""
        {
          "schemaVersion": "0.0",
          "title": "Dense Warnings",
          "components": [
            {
              "id": "dense_art",
              "kind": "article",
              "title": "Dense Article",
              "specs": [
                { "id": "s_diag", "topic": "diagram-explore", "data": { "imagePath": "img.png", "hotspots": [{{denseHotspots}}] } },
                { "id": "s_rev", "topic": "reveal", "data": { "steps": [{{denseSteps}}] } }
              ]
            },
            {
              "id": "dense_quiz",
              "kind": "quiz",
              "title": "Dense Quiz",
              "specs": [
                { "id": "s_cls", "topic": "classify", "data": { "buckets": [{{denseBuckets}}], "items": [{{denseItems}}] } },
                { "id": "s_mat", "topic": "match", "data": { "pairs": [{{densePairs}}] } }
              ]
            }
          ]
        }
        """);
        var denseApplied = (await apply.HandleAsync(new ApplySpecCommand(denseSpecPath, WorkingDirectory: _fx.WorkDir))).Value;
        var denseReport = (await lint.HandleAsync(new LintCommand(denseApplied.TargetId))).Value;
        Assert.True(denseReport.IsClean);
        foreach (var warnCode in new[]
        {
            "Lint.ExcessiveDiagramHotspots",
            "Lint.ExcessiveRevealSteps",
            "Lint.ExcessiveClassifyBuckets",
            "Lint.ExcessiveClassifyItems",
            "Lint.ExcessiveMatchPairs"
        })
        {
            Assert.Single(denseReport.Issues, i => i.Severity == "Warning" && i.Code == warnCode);
        }
    }

    [Fact]
    public async Task AddressResolver_ResolvesManagedSessionIdAndSubPaths_AndRejectsUnregisteredAppData()
    {
        string storageDir;
        string sessionId;

        using (var sp1 = _fx.CreateProvider("appdata_managed_resolver"))
        using (var scope1 = sp1.CreateScope())
        {
            var apply = scope1.ServiceProvider.GetRequiredService<ApplySpecHandler>();
            var applied = await apply.HandleAsync(new ApplySpecCommand(
                null,
                """{"schemaVersion":"0.0","title":"Managed","components":[{"id":"intro","kind":"article","title":"Intro","specs":[{"id":"b_intro","topic":"text","data":{"text":"Hello managed"}}]}]}"""));
            Assert.True(applied.IsSuccess, applied.Error?.Description);
            storageDir = applied.Value.StorageDirectory;
            sessionId = applied.Value.TargetId;

            var resolver = scope1.ServiceProvider.GetRequiredService<EntityAddressResolver>();

            var directRes = await resolver.ResolveAsync(sessionId);
            Assert.True(directRes.IsSuccess, directRes.Error?.Description);
            Assert.Equal("session", directRes.Value.EntityKind);
            Assert.Equal(sessionId, directRes.Value.WorkspaceId);

            var pathRes = await resolver.ResolveAsync(storageDir);
            Assert.True(pathRes.IsSuccess, pathRes.Error?.Description);
            Assert.Equal(sessionId, pathRes.Value.WorkspaceId);

            var subRes = await resolver.ResolveAsync($"{sessionId}#c1.b1");
            Assert.True(subRes.IsSuccess, subRes.Error?.Description);
            Assert.Equal("articleBlock", subRes.Value.EntityKind);
            Assert.Equal("Hello managed", subRes.Value.ArticleBlock?.TextContent);

            var refRes = await resolver.ResolveAsync($"{sessionId}#b_intro");
            Assert.True(refRes.IsSuccess, refRes.Error?.Description);
            Assert.Equal("articleBlock", refRes.Value.EntityKind);
        }

        // An isolated fresh AppData catalog must NOT perform hidden disk scanning
        using var sp2 = _fx.CreateProvider("appdata_isolated_resolver");
        using var scope2 = sp2.CreateScope();
        var isolatedResolver = scope2.ServiceProvider.GetRequiredService<EntityAddressResolver>();
        Assert.False((await isolatedResolver.ResolveAsync(storageDir)).IsSuccess);
    }

    [Fact]
    public async Task Lint_DetectsDuplicateLinkCardIdAcrossArticles_And_RejectsDuplicateClassifyBucketIds()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var lint = scope.ServiceProvider.GetRequiredService<LintHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        // Fix #6: Duplicate hover link card IDs across two articles in one session
        var dupDir = _fx.SubDir("dup_link_cards");
        var dupIrPath = Path.Combine(dupDir, "session.json");
        await File.WriteAllTextAsync(dupIrPath, """
            {
              "schemaVersion": "0.0",
              "title": "Dup Links",
              "components": [
                {
                  "id": "art_a",
                  "kind": "article",
                  "title": "Article A",
                  "specs": [
                    { "id": "t_a", "topic": "text", "data": { "text": "See [note](mby://card/dup-note)." } },
                    { "id": "l_a", "topic": "link", "data": { "id": "dup-note", "title": "First", "text": "First body." } }
                  ]
                },
                {
                  "id": "art_b",
                  "kind": "article",
                  "title": "Article B",
                  "specs": [
                    { "id": "t_b", "topic": "text", "data": { "text": "See [note](mby://card/dup-note)." } },
                    { "id": "l_b", "topic": "link", "data": { "id": "dup-note", "title": "Second", "text": "Second body." } }
                  ]
                }
              ]
            }
            """);
        var dupApply = await apply.HandleAsync(new ApplySpecCommand(dupIrPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(dupApply.IsSuccess, dupApply.Error?.Description);
        var dupLint = await lint.HandleAsync(new LintCommand(dupApply.Value.TargetId));
        Assert.True(dupLint.IsSuccess);
        Assert.Contains(dupLint.Value.Issues, i => i.Code == "Lint.DuplicateLinkCardId");

        // Non-canonical object classify buckets / bucketId rejected on apply
        var objectBucketApplyJson = """
        {
          "schemaVersion": "0.0",
          "title": "Object Classify Apply",
          "components": [
            {
              "id": "quiz_bad_cls",
              "kind": "quiz",
              "title": "Object Classify Apply",
              "specs": [
                {
                  "id": "s_bad_cls",
                  "topic": "classify",
                  "data": {
                    "title": "Sort Ions",
                    "buckets": [
                      { "bucketId": 0, "name": "Cations" },
                      { "bucketId": 1, "name": "Anions" }
                    ],
                    "items": [
                      { "text": "Na+", "bucketId": 0 }
                    ]
                  }
                }
              ]
            }
          ]
        }
        """;
        var objectBucketApplyRes = await apply.HandleAsync(new ApplySpecCommand(null, objectBucketApplyJson, _fx.WorkDir));
        Assert.False(objectBucketApplyRes.IsSuccess);

        var validClassifyJson = """
        {
          "schemaVersion": "0.0",
          "title": "Valid Classify",
          "components": [
            {
              "id": "quiz_cls",
              "kind": "quiz",
              "title": "Valid Classify",
              "specs": [
                {
                  "id": "s_cls",
                  "topic": "classify",
                  "data": {
                    "title": "Sort Ions",
                    "buckets": ["Cations", "Anions"],
                    "items": [
                      { "text": "Na+", "bucket": "Cations" },
                      { "text": "Cl-", "bucket": "Anions" }
                    ]
                  }
                }
              ]
            }
          ]
        }
        """;
        var validApplyRes = await apply.HandleAsync(new ApplySpecCommand(null, validClassifyJson, _fx.WorkDir));
        Assert.True(validApplyRes.IsSuccess, validApplyRes.Error?.Description);
        var quizId = validApplyRes.Value.TargetId;

        // Fix #9c: Corrupted DB with duplicate classify bucketId caught by Lint
        var loadedSession = await repo.FindSessionAsync(quizId);
        Assert.NotNull(loadedSession);
        var pq = Assert.IsType<PayloadQuestion>(loadedSession!.Session.Components[0].Quiz!.Questions[0]);
        var corruptedPayload = PayloadCodec.Serialize(new ClassifyPayload(
            "Sort Ions",
            [new ClassifyBucket(0, "Cations"), new ClassifyBucket(0, "Anions")],
            [new ClassifyItem(0, 0, "Na+"), new ClassifyItem(1, 0, "Cl-")],
            null));
        Assert.True(pq.SetPayloadJson(corruptedPayload).IsSuccess);
        await repo.SaveSessionAsync(loadedSession.Session);

        var corruptLint = await lint.HandleAsync(new LintCommand(quizId));
        Assert.True(corruptLint.IsSuccess);
        Assert.Contains(corruptLint.Value.Issues, i => i.Code == "Lint.DuplicateClassifyBucket" && i.Message.Contains("bucketId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MarkdownProjection_RoundTripsBracketAlt()
    {
        using var sp = _fx.CreateProvider("appdata_md_assets_and_alt");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("md_alt_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "ph_curve.png"));

        var initialSpec = """
        {
          "schemaVersion": "0.0",
          "title": "Acid-Base",
          "components": [
            {
              "id": "art_ab",
              "kind": "article",
              "title": "Acid-Base",
              "specs": [
                { "id": "img_ph", "topic": "image", "data": { "imagePath": "ph_curve.png", "alt": "Graph of [H+] vs pH" } }
              ]
            }
          ]
        }
        """;
        var applied = await apply.HandleAsync(new ApplySpecCommand(null, initialSpec, _fx.WorkDir, AssetBaseDirectoryOverride: srcDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        var wsId = applied.Value.TargetId;

        var wsRecord = await repo.FindSessionAsync(wsId);
        Assert.NotNull(wsRecord);

        // B10: JSON Session IR projection -> apply round-trips image alt containing [H+]
        var exportDir = _fx.SubDir("ir_alt_roundtrip_export");
        var irJson = WorkspaceIrProjector.ProjectSessionToIrJson(wsRecord!.Session);
        var irPath = Path.Combine(exportDir, "session.json");
        await File.WriteAllTextAsync(irPath, irJson);
        var assetsSrc = Path.Combine(wsRecord.StorageDirectory, "assets");
        if (Directory.Exists(assetsSrc))
        {
            var assetsDst = Path.Combine(exportDir, "assets");
            Directory.CreateDirectory(assetsDst);
            foreach (var f in Directory.GetFiles(assetsSrc))
                File.Copy(f, Path.Combine(assetsDst, Path.GetFileName(f)), overwrite: true);
        }
        Assert.Contains("Graph of [H+] vs pH", irJson, StringComparison.Ordinal);

        var roundTripped = await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(roundTripped.IsSuccess, roundTripped.Error?.Description);

        var rtSession = await repo.FindSessionAsync(roundTripped.Value.TargetId);
        Assert.NotNull(rtSession);
        Assert.Equal("Graph of [H+] vs pH", rtSession!.Session.Components[0].ArticleBlocks[0].Alt);
    }

    [Fact]
    public async Task DeletedWorkspaceEntityIndex_BehavesCleanly()
    {
        var cwdDir = _fx.SubDir("patch_cwd");
        await TestAssets.WritePngAsync(Path.Combine(cwdDir, "cwd_diagram.png"));

        using var sp = _fx.CreateProvider("appdata_links_and_index", s =>
            s.AddSingleton<IWorkingDirectoryProvider>(new FixedWorkingDirectoryProvider(cwdDir)));
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var applied = await apply.HandleAsync(new ApplySpecCommand(null, """
        {
          "schemaVersion": "0.0",
          "title": "Links & Index",
          "components": [
            {
              "id": "art_idx",
              "kind": "article",
              "title": "Art",
              "specs": [
                { "id": "s_txt", "topic": "text", "data": { "text": "See [card](mby://card/card_old)." } },
                { "id": "s_diag", "topic": "diagram-explore", "data": { "imagePath": "cwd_diagram.png", "hotspots": [ { "label": "Node", "note": "N", "rect": [0.1, 0.1, 0.2, 0.2] } ] } },
                { "id": "s_lnk", "topic": "link", "data": { "id": "card_old", "title": "Old", "text": "Old body" } }
              ]
            }
          ]
        }
        """, WorkingDirectory: _fx.WorkDir, AssetBaseDirectoryOverride: cwdDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);
        var wsId = applied.Value.TargetId;

        // Verify deleted workspaces are cleanly ignored by session lookup and session-scoped addressing
        var sessionCtx = await repo.FindSessionAsync(wsId);
        Assert.NotNull(sessionCtx);
        var resolver = scope.ServiceProvider.GetRequiredService<EntityAddressResolver>();
        var compId = sessionCtx!.Session.Components[0].Id;

        var unscopedRes = await resolver.ResolveAsync(compId);
        Assert.False(unscopedRes.IsSuccess);

        var scopedBeforeDelete = await resolver.ResolveAsync($"{wsId}#c1");
        Assert.True(scopedBeforeDelete.IsSuccess, scopedBeforeDelete.Error?.Description);

        Directory.Delete(sessionCtx.StorageDirectory, recursive: true);
        Assert.Null(await repo.FindSessionAsync(wsId));
        var scopedAfterDelete = await resolver.ResolveAsync($"{wsId}#c1");
        Assert.False(scopedAfterDelete.IsSuccess);
    }

    private sealed class FixedWorkingDirectoryProvider(string currentDir) : IWorkingDirectoryProvider
    {
        public string GetCurrentDirectory() => currentDir;
        public string NormalizeDirectoryPath(string? explicitPath)
        {
            if (string.IsNullOrWhiteSpace(explicitPath))
                return currentDir;
            var trimmed = explicitPath.Trim();
            return Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(currentDir, trimmed));
        }
        public bool DirectoryExists(string path) => Directory.Exists(path);
        public bool FileExists(string path) => File.Exists(path);
    }

    private static async Task<string> WriteTempJsonAsync(string dir, string name, string content)
    {
        var path = Path.Combine(dir, name);
        await File.WriteAllTextAsync(path, content);
        return path;
    }
}

public sealed class SessionManifestAndDocsTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_manifest_docs");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public void SessionAuthoringErrors_InvalidTopic_IncludesComponentContextAndOppositeKindHint()
    {
        var err = SessionAuthoringErrors.InvalidTopic("mechanism", ComponentKind.Article, "a2", "Hemostasis");
        Assert.Equal("Session.InvalidTopic", err.Code);
        Assert.Contains("a2", err.Description);
        Assert.Contains("Hemostasis", err.Description);
        Assert.NotNull(err.Hint);
        Assert.Contains("quiz-only", err.Hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WorkspaceDocsRenderer_EmitsAllFiveFilesIncludingPythonSdk_InParityWithContentSpecRegistry()
    {
        var registry = ContentSpecRegistry.Default;
        var files = WorkspaceDocsRenderer.RenderAll(registry);
        Assert.Equal(5, files.Count);
        Assert.True(files.ContainsKey("mby_builder.py"));
        Assert.True(files.ContainsKey("docs/INDEX.md"));
        Assert.True(files.ContainsKey("docs/python-sdk.md"));
        Assert.True(files.ContainsKey("docs/article-blocks.md"));
        Assert.True(files.ContainsKey("docs/quiz-questions.md"));

        var sdk = files["mby_builder.py"];
        var indexDoc = files["docs/INDEX.md"];
        var pythonDoc = files["docs/python-sdk.md"];
        var blocksDoc = files["docs/article-blocks.md"];
        var questionsDoc = files["docs/quiz-questions.md"];
        var agentsMd = AgentsMdRenderer.Render(new AgentsMdRenderInput("mby", "0.4.0", ".", CliCommandCount: 12), registry);

        Assert.Contains("class Session:", sdk);
        Assert.Contains("class Article(_ComponentBase):", sdk);
        Assert.Contains("class Quiz(_ComponentBase):", sdk);
        Assert.Contains("class CaseStudy(_ComponentBase):", sdk);
        Assert.DoesNotContain("class CaseBuilder:", sdk);
        Assert.DoesNotContain("def case(", sdk);
        Assert.Contains("case_study(", pythonDoc);
        Assert.DoesNotContain("q.case(", pythonDoc);

        foreach (var module in registry.All)
        {
            var topicToken = $"`{module.Topic}`";
            var pyMethod = module.Topic.Replace('-', '_');
            Assert.Contains(topicToken, indexDoc);
            Assert.Contains(topicToken, agentsMd);
            Assert.Contains($"def {pyMethod}(", sdk);

            if (string.Equals(module.Category, "block", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains(topicToken, blocksDoc);
            }
            else if (string.Equals(module.Category, "question", StringComparison.OrdinalIgnoreCase))
            {
                Assert.Contains(topicToken, questionsDoc);
            }
        }
    }

    [Fact]
    public async Task SessionIrLoader_ParsesValidJson_AndCollectsAllErrorsOnInvalidIr()
    {
        var ws = _fx.SubDir("ir_ws");
        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(contentDir);
        await File.WriteAllTextAsync(Path.Combine(contentDir, "intro.md"), "## Intro\n\nHemostasis overview.");

        var validJson = """
            {
              "schemaVersion": "0.0",
              "title": "Hemostasis",
              "description": "Coagulation module",
              "components": [
                {
                  "kind": "article",
                  "id": "art_hemo",
                  "title": "Primary Hemostasis",
                  "specs": [
                    { "id": "intro_block", "topic": "text", "bodyFile": "content/intro.md" }
                  ]
                },
                {
                  "kind": "quiz",
                  "id": "quiz_hemo",
                  "title": "Check",
                  "specs": [
                    {
                      "id": "q_gp1b",
                      "topic": "mcq",
                      "data": {
                        "text": "Platelet receptor?",
                        "options": [
                          { "text": "GpIb", "isCorrect": true },
                          { "text": "GpIa", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """;

        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, validJson);

        var loader = new SessionIrLoader();
        var ok = await loader.LoadFileAsync(irPath, ws);
        Assert.Empty(ok.Issues);
        Assert.NotNull(ok.Document);
        Assert.Equal("Hemostasis", ok.Document!.Title);
        Assert.Equal(2, ok.Document.Components.Count);
        Assert.Equal("intro_block", ok.Document.Components[0].Specs[0].Id);
        Assert.Equal("q_gp1b", ok.Document.Components[1].Specs[0].Id);

        // Invalid IR with 2 scope errors -> both collected at once
        var badJson = """
            {
              "schemaVersion": "0.0",
              "title": "Broken",
              "components": [
                {
                  "kind": "article",
                  "id": "a1",
                  "title": "Art 1",
                  "specs": [
                    { "id": "bad_mech", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "A" }, { "orderGroup": 2, "text": "B" }] } },
                    { "id": "bad_diff", "topic": "diff", "data": { "mode": "fill", "headers": ["F", "A"], "rows": [["X", "{{Y}}"]] } }
                  ]
                }
              ]
            }
            """;
        var badPath = Path.Combine(ws, "bad.json");
        await File.WriteAllTextAsync(badPath, badJson);
        var bad = await loader.LoadFileAsync(badPath, ws);
        Assert.Equal(2, bad.Issues.Count);
        Assert.All(bad.Issues, i => Assert.Equal("Draft.InvalidTopic", i.ErrorCode));
        Assert.All(bad.Issues, i => Assert.Contains("quiz-only", i.Hint ?? "", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ActivateWorkspace_WithPresetId_PrePopulatesSessionAndEmitsDocsAndSdk()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();

        var ws = Path.Combine(_fx.WorkDir, "preset_ws");
        var res = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Title: "Cardiology",
            HasTitle: true,
            PresetId: "session-standard-study"));

        Assert.True(res.IsSuccess, res.Error?.Description);
        Assert.NotNull(res.Value.Session);
        Assert.Equal("Cardiology", res.Value.Session!.Title);
        Assert.NotNull(res.Value.Session.Components);
        Assert.Equal(2, res.Value.Session.Components!.Count);
        Assert.True(File.Exists(Path.Combine(ws, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(ws, "mby_builder.py")));
        Assert.True(File.Exists(Path.Combine(ws, "docs", "INDEX.md")));

        // Re-activating with a different PresetId must NOT clobber existing components
        var res2 = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            SessionId: res.Value.Session.SessionId,
            PresetId: "quiz-exam-drill"));
        Assert.True(res2.IsSuccess, res2.Error?.Description);
        Assert.Equal(2, res2.Value.Session!.Components!.Count);
        Assert.Equal("Core Concepts", res2.Value.Session.Components[0].Title);
    }

    [Fact]
    public async Task SessionIrLoader_PreservesNotesAndSubtype_AndRejectsUnmappedKeysAndBadSchemaVersion()
    {
        var ws = _fx.SubDir("ir_edge_ws");
        Directory.CreateDirectory(Path.Combine(ws, "content"));
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(ws, "content", "intro.md"), "## Kinematics\n\nVelocity formula.");
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig1.png"));

        var json = """
            {
              "schemaVersion": "0.0",
              "title": "Wave \\nu Overview",
              "description": "Path C:\\new\\test",
              "components": [
                {
                  "kind": "article",
                  "id": "art_1",
                  "title": "First Article",
                  "specs": [
                    {
                      "id": "s1",
                      "topic": "text",
                      "notes": "High yield focus",
                      "subtype": "compact",
                      "bodyFile": "content/intro.md"
                    }
                  ]
                },
                {
                  "kind": "article",
                  "id": "art_2",
                  "title": "Second Article",
                  "specs": [
                    {
                      "id": "s2",
                      "topic": "text",
                      "data": { "text": "Line 1\nLine 2" }
                    }
                  ]
                }
              ]
            }
            """;
        var path = Path.Combine(ws, "valid_edges.json");
        await File.WriteAllTextAsync(path, json);

        var loader = new SessionIrLoader();
        var ok = await loader.LoadFileAsync(path, ws);
        Assert.Empty(ok.Issues);
        Assert.NotNull(ok.Document);
        Assert.Equal(@"Wave \nu Overview", ok.Document!.Title);
        Assert.Equal(@"Path C:\new\test", ok.Document.Description);
        var textItem = Assert.Single(ok.Document.Components[0].Specs, i => i.Topic == "text");
        Assert.Equal("High yield focus", textItem.Notes);
        Assert.Equal("compact", textItem.Subtype);
        Assert.Equal("content/intro.md", textItem.BodyFile);

        // 2. Unmapped property & wrong schemaVersion rejected with exact JSON paths
        var badJson = """
            {
              "schemaVersion": "1.0",
              "title": "Bad",
              "unknownTop": true,
              "components": [
                {
                  "kind": "quiz",
                  "id": "quiz_1",
                  "title": "Quiz",
                  "specs": [
                    { "id": "q_bad", "topic": "mcq", "data": { "text": "Q?", "extraField": 123, "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                  ]
                }
              ]
            }
            """;
        var badPath = Path.Combine(ws, "bad_edges.json");
        await File.WriteAllTextAsync(badPath, badJson);
        var bad = await loader.LoadFileAsync(badPath, ws);
        Assert.Contains(bad.Issues, i => i.Path == "$.schemaVersion");
        Assert.Contains(bad.Issues, i => i.Path == "$.unknownTop" && i.ErrorCode == "Json.UnknownProperty");
        Assert.Contains(bad.Issues, i => i.Path.Contains("extraField") && i.ErrorCode == "Json.UnknownProperty");
    }

    [Fact]
    public async Task PrimeDocsExport_PreservesExistingStudioExtraSectionsInAgentsMd()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var exportDocs = scope.ServiceProvider.GetRequiredService<ExportWorkspaceDocsHandler>();

        var ws = Path.Combine(_fx.WorkDir, "prime_preserve_ws");
        var actRes = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Title: "Preserve Test",
            SourcePackagePath: Path.Combine(ws, "orig.mbypkg")));
        Assert.True(actRes.IsSuccess, actRes.Error?.Description);

        var primeRes = await exportDocs.HandleAsync(new ExportWorkspaceDocsCommand(
            WorkspacePath: ws,
            Force: true));
        Assert.True(primeRes.IsSuccess, primeRes.Error?.Description);

        var agentsMd = await File.ReadAllTextAsync(Path.Combine(ws, "AGENTS.md"));
        Assert.Contains("## 5. CLI & PDF Extraction Workflow", agentsMd);
        Assert.DoesNotContain("## 6. Editing Existing `.mbypkg` Package", agentsMd);
    }

    [Fact]
    public async Task SessionAuthoring_RunsFullContentLint_And_OutOfBoundsErrorReportsValuesAndRange()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var create = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var created = (await create.HandleAsync(new CreateManagedSessionCommand(Title: "Lint Coverage Check", Subject: "General", Topic: "Lint"))).Value;
        var ws = created.StorageDirectory;
        await TestAssets.WritePngAsync(Path.Combine(ws, "assets", "fig1.png"));

        var aId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Art"), created.SessionId))).Value.TargetComponentId!;
        await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(aId, "text", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "See [missing](mby://card/nonexistent_card)." })), created.SessionId));
        var diagMut = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(aId, "diagram-explore", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new
                {
                    imagePath = "assets/fig1.png",
                    hotspots = new[] { new { label = "A", rect = new[] { 120.0, 40.0, 80.0, 30.0 }, note = "Pixel coords" } }
                })), created.SessionId));
        Assert.True(diagMut.IsSuccess);

        var qId = (await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Quiz, "Quiz"), created.SessionId))).Value.TargetComponentId!;
        var matchMut = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(qId, "match", 1, ContentMode: SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new
                {
                    pairs = new[]
                    {
                        new { left = "Alpha", right = "Same" },
                        new { left = "Beta", right = "Same" }
                    }
                })), created.SessionId));
        Assert.True(matchMut.IsSuccess);

        var allSpecs = matchMut.Value.Readiness.Components.SelectMany(c => c.Specs).ToList();
        Assert.Contains(allSpecs, s => s.ValidationErrorCode == "Lint.DuplicateMatchItem");
        Assert.Contains(allSpecs, s => s.ValidationErrorCode == "Lint.MissingLinkCard");
        var boundsSpec = Assert.Single(allSpecs, s => s.Topic == "diagram-explore");
        Assert.False(boundsSpec.IsValid);
        Assert.Contains("[120, 40, 80, 30]", boundsSpec.Reason ?? string.Empty);
        Assert.Contains("0..1", boundsSpec.Reason ?? string.Empty);

        // N3: Slugify truncates cleanly on word boundary up to 48 chars
        var slug = RefKeyValidator.Slugify("Hemostasis and Thrombosis Coagulation Cascade Clinical Review", "study_module");
        Assert.True(slug.Length <= 48, $"Slug too long: {slug}");
        Assert.Equal("hemostasis_and_thrombosis_coagulation_cascade", slug);
    }
}
