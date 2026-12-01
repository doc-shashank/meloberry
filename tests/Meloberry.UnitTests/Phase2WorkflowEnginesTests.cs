using System.Collections.Concurrent;
using System.Net;
using Meloberry.Application.Abstractions;
using Meloberry.Application.UseCases.Drafts;
using Meloberry.Application.UseCases.Packaging;
using Meloberry.Domain.Common;
using Meloberry.Domain.Drafts;
using Meloberry.Domain.Scaffolding;
using Meloberry.Infrastructure;
using Meloberry.Infrastructure.Services;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

public sealed class Phase2WorkflowEnginesTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_phase2");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ActivateWorkspace_GeneratesAgentsMdAndControlBat_SupportsContainerSwitchAndIdempotency()
    {
        var fakeCliDir = _fx.SubDir("fake_cli");
        var fakeCliExe = Path.Combine(fakeCliDir, "mby.exe");
        await File.WriteAllTextAsync(fakeCliExe, "stub");

        using var sp = _fx.CreateProvider(configure: services =>
        {
            services.AddInfrastructure(opts =>
            {
                opts.AppDataDirectory = _fx.AppDataDir;
                opts.CliExecutablePath = fakeCliExe;
            });
        });

        using var scope = sp.CreateScope();
        var activate = scope.ServiceProvider.GetRequiredService<ActivateWorkspaceHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();

        var ws = Path.Combine(_fx.WorkDir, "new_activated_ws");
        Assert.False(Directory.Exists(ws));

        var res1 = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: ws,
            Container: BlueprintContainerKind.Session,
            Title: "Renal Physiology",
            Description: "Nephron transport and diuretics"));

        Assert.True(res1.IsSuccess, res1.Error?.Description);
        Assert.True(Directory.Exists(ws));
        Assert.True(File.Exists(res1.Value.AgentsMdPath));
        Assert.True(File.Exists(res1.Value.ControlBatPath));
        Assert.True(res1.Value.CliResolved);
        Assert.Equal(Path.GetFullPath(fakeCliExe), res1.Value.CliPath);
        Assert.Equal(BlueprintContainerKind.Session, res1.Value.Draft.Container);
        Assert.Equal("Renal Physiology", res1.Value.Draft.Title);
        Assert.True(res1.Value.Draft.AgentsMdExists);

        var agentsMd = await File.ReadAllTextAsync(res1.Value.AgentsMdPath);
        Assert.Contains(@".\mby-pc.bat", agentsMd);
        Assert.Contains("Live GUI Control Bridge", agentsMd);
        Assert.Contains("draft spec add", agentsMd);

        var batText = await File.ReadAllTextAsync(res1.Value.ControlBatPath);
        Assert.Contains("MBY_AGENT=1", batText);
        Assert.Contains("MBY_SIGNAL=1", batText);
        Assert.Contains("MBY_SIGNAL_DIR=%MBY_WS%", batText);
        Assert.Contains("--workspace \"%MBY_WS%\"", batText);
        Assert.Contains(Path.GetFullPath(fakeCliExe), batText);

        // Add custom component then re-activate idempotently — existing components must survive
        var addComp = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-comp",
            WorkspacePath: ws,
            ComponentKind: BlueprintComponentKind.Quiz,
            Title: "Diuretics Drill"));
        Assert.True(addComp.IsSuccess, addComp.Error?.Description);
        var countBefore = addComp.Value.Draft.Components!.Count;

        var res2 = await activate.HandleAsync(new ActivateWorkspaceCommand(WorkspacePath: ws));
        Assert.True(res2.IsSuccess, res2.Error?.Description);
        Assert.Equal(countBefore, res2.Value.Draft.Components!.Count);
        Assert.Equal("Renal Physiology", res2.Value.Draft.Title);

        // Container switch to StandaloneQuiz ensures a Quiz component is active
        var quizOnlyWs = Path.Combine(_fx.WorkDir, "standalone_quiz_ws");
        var resQuiz = await activate.HandleAsync(new ActivateWorkspaceCommand(
            WorkspacePath: quizOnlyWs,
            Container: BlueprintContainerKind.StandaloneQuiz,
            Title: "Pharmacology Rapid Quiz"));
        Assert.True(resQuiz.IsSuccess, resQuiz.Error?.Description);
        Assert.Equal(BlueprintContainerKind.StandaloneQuiz, resQuiz.Value.Draft.Container);
        Assert.Contains(resQuiz.Value.Draft.Components!, c => c.Kind == BlueprintComponentKind.Quiz);
    }

    [Fact]
    public void CliExecutableResolver_RespectsLookupPrecedenceIncludingSiblingCliInstallDir()
    {
        var root = _fx.SubDir("install_root");
        var guiDir = Directory.CreateDirectory(Path.Combine(root, "GUI")).FullName;
        var cliDir = Directory.CreateDirectory(Path.Combine(root, "CLI")).FullName;
        var pathDir = Directory.CreateDirectory(Path.Combine(root, "path_bin")).FullName;

        var pathMby = Path.Combine(pathDir, "mby.exe");
        File.WriteAllText(pathMby, "path");
        Assert.Equal(pathMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir));

        var siblingCliMby = Path.Combine(cliDir, "mby.exe");
        File.WriteAllText(siblingCliMby, "cli");
        Assert.Equal(siblingCliMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir));

        var appDir = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
        var versionedCli = Path.Combine(appDir, "mby-cli-0.1.0.exe");
        File.WriteAllText(versionedCli, "versioned");
        Assert.Equal(versionedCli, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, null, pathDir));

        var envMby = Path.Combine(_fx.SubDir("env_bin"), "mby.exe");
        File.WriteAllText(envMby, "env");
        Assert.Equal(envMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(null, guiDir, envMby, pathDir));

        var explicitMby = Path.Combine(_fx.SubDir("explicit_bin"), "mby.exe");
        File.WriteAllText(explicitMby, "explicit");
        Assert.Equal(explicitMby, WorkspaceAgentBridgeWriter.ResolveCliExecutablePath(explicitMby, guiDir, envMby, pathDir));
    }

    [Fact]
    public async Task FileSystemWorkspaceSignalWatcher_PublishesExternalSignals_SuppressesGuiEchoes_AndCatchesDirectDraftEdits()
    {
        var ws = _fx.SubDir("watched_ws");
        var bus = new InMemoryWorkspaceEventBus();
        var draftEvents = new ConcurrentQueue<DraftUpdatedEvent>();
        var webEvents = new ConcurrentQueue<WebAppBuiltEvent>();
        using var sub1 = bus.SubscribeDraftUpdated(e => draftEvents.Enqueue(e));
        using var sub2 = bus.SubscribeWebAppBuilt(e => webEvents.Enqueue(e));

        using var watcher = new FileSystemWorkspaceSignalWatcher(bus, debounceMs: 120);
        watcher.Watch(ws);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(ws)), watcher.WatchedDirectory);

        var metadataProvider = new AssemblyHostMetadataProvider(typeof(Phase2WorkflowEnginesTests).Assembly, "mby");
        var writer = new FileBuildSignalWriter(metadataProvider);

        // 1. Self-originated GUI signal + companion draft.json write must NOT echo
        var mbyDir = Path.Combine(ws, ".meloberry");
        Directory.CreateDirectory(mbyDir);
        await File.WriteAllTextAsync(Path.Combine(mbyDir, "draft.json"), """{"title":"From GUI"}""");
        await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "patch-meta",
            Summary: "GUI title update",
            Source: "gui",
            SignalDirectory: ws));

        await Task.Delay(350);
        Assert.Empty(draftEvents);

        // 2. External agent draft_updated signal triggers DraftUpdatedEvent
        await File.WriteAllTextAsync(Path.Combine(mbyDir, "draft.json"), """{"title":"From Agent"}""");
        await writer.WriteDraftUpdatedSignalAsync(new DraftSignalRequest(
            WorkspacePath: ws,
            Op: "add-spec",
            Summary: "Added callout block",
            TargetComponentId: "a1",
            TargetSpecId: "callout_1",
            Source: "agent",
            SignalDirectory: ws));

        var gotDraft = await WaitUntilAsync(() => !draftEvents.IsEmpty, TimeSpan.FromSeconds(4));
        Assert.True(gotDraft, "Expected DraftUpdatedEvent from external .mby-signal.txt");
        Assert.True(draftEvents.TryDequeue(out var draftEvt));
        Assert.Equal("add-spec", draftEvt.Op);
        Assert.Equal("a1", draftEvt.TargetComponentId);
        Assert.Equal("callout_1", draftEvt.TargetSpecId);
        Assert.Equal("agent", draftEvt.Source);

        // Wait briefly to confirm companion draft.json did not double-fire
        await Task.Delay(180);
        Assert.Empty(draftEvents);

        // 3. External webapp_built signal triggers WebAppBuiltEvent
        var fakeWebOut = _fx.SubDir("watched_web_out");
        await writer.WriteWebAppBuiltSignalAsync(new BuildSignalRequest(
            WorkspaceId: "Session_123",
            StorageDirectory: ws,
            WebOutputDirectory: fakeWebOut,
            Title: "Cardio Deck",
            SignalDirectory: ws,
            Source: "cli"));

        var gotWeb = await WaitUntilAsync(() => !webEvents.IsEmpty, TimeSpan.FromSeconds(4));
        Assert.True(gotWeb, "Expected WebAppBuiltEvent from external .mby-signal.txt");
        Assert.True(webEvents.TryDequeue(out var webEvt));
        Assert.Equal("Session_123", webEvt.WorkspaceId);
        Assert.Equal("Cardio Deck", webEvt.Title);

        // 4. Direct external edit to .meloberry/draft.json without writing .mby-signal.txt triggers fallback event
        await File.WriteAllTextAsync(Path.Combine(mbyDir, "draft.json"), """{"title":"Direct External Edit"}""");
        var gotFallback = await WaitUntilAsync(() => !draftEvents.IsEmpty, TimeSpan.FromSeconds(4));
        Assert.True(gotFallback, "Expected fallback DraftUpdatedEvent on direct .meloberry/draft.json edit");
        Assert.True(draftEvents.TryDequeue(out var fallbackEvt));
        Assert.Equal("external-file", fallbackEvt.Op);
    }

    [Fact]
    public async Task FinalizeDraft_ExportsWebApp_Mbypkg_AndBoth_AndParsesExportTargetStrictly()
    {
        Assert.Equal(DraftExportTarget.WebApp, DraftEnumParser.ParseOptionalExportTarget("webApp").Value);
        Assert.Equal(DraftExportTarget.Mbypkg, DraftEnumParser.ParseOptionalExportTarget("mbypkg").Value);
        Assert.Equal(DraftExportTarget.Both, DraftEnumParser.ParseOptionalExportTarget("both").Value);
        Assert.False(DraftEnumParser.ParseOptionalExportTarget("pdf").IsSuccess);

        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();

        var ws = _fx.SubDir("finalize_dual_ws");
        await SeedReadySessionDraftAsync(ws, mutate);

        // 1. WebApp only
        var webOut = _fx.SubDir("out_webapp_only");
        var webOnlyRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            OutputDirectory: webOut,
            ExportTarget: DraftExportTarget.WebApp,
            IncludeAllThemes: true));
        Assert.True(webOnlyRes.IsSuccess, webOnlyRes.Error?.Description);
        Assert.True(File.Exists(webOnlyRes.Value.IndexHtmlPath));
        Assert.Null(webOnlyRes.Value.PackagePath);
        Assert.Equal(DraftExportTarget.WebApp, webOnlyRes.Value.ExportTarget);

        // 2. Mbypkg only
        var pkgOnlyPath = Path.Combine(_fx.SubDir("out_pkg_only"), "study.mbypkg");
        var pkgOnlyRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            ExportTarget: DraftExportTarget.Mbypkg,
            PackageOutputPath: pkgOnlyPath,
            TargetPlatform: "android",
            IncludeLayout: true));
        Assert.True(pkgOnlyRes.IsSuccess, pkgOnlyRes.Error?.Description);
        Assert.Equal(string.Empty, pkgOnlyRes.Value.WebAppDirectory);
        Assert.Equal(string.Empty, pkgOnlyRes.Value.IndexHtmlPath);
        Assert.NotNull(pkgOnlyRes.Value.PackagePath);
        Assert.True(File.Exists(pkgOnlyRes.Value.PackagePath));
        Assert.Equal(DraftExportTarget.Mbypkg, pkgOnlyRes.Value.ExportTarget);

        // 3. Both WebApp + Mbypkg
        var bothWebOut = _fx.SubDir("out_both_web");
        var bothPkgPath = Path.Combine(_fx.SubDir("out_both_pkg"), "study_both.mbypkg");
        var bothRes = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            OutputDirectory: bothWebOut,
            IncludeAllThemes: true,
            ExportTarget: DraftExportTarget.Both,
            PackageOutputPath: bothPkgPath,
            TargetPlatform: "desktop"));
        Assert.True(bothRes.IsSuccess, bothRes.Error?.Description);
        Assert.True(File.Exists(bothRes.Value.IndexHtmlPath));
        Assert.NotNull(bothRes.Value.PackagePath);
        Assert.True(File.Exists(bothRes.Value.PackagePath));
        Assert.Equal(DraftExportTarget.Both, bothRes.Value.ExportTarget);
    }

    [Fact]
    public async Task OpenPackageForEditing_RejectsNonMbypkg_AndRoundTripsSessionAndQuizPreservingOrderContentAndAssets()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var openForEdit = scope.ServiceProvider.GetRequiredService<OpenPackageForEditingHandler>();

        // Reject non-.mbypkg extension
        var badFile = Path.Combine(_fx.WorkDir, "notes.zip");
        await File.WriteAllTextAsync(badFile, "not a package");
        var badRes = await openForEdit.HandleAsync(new OpenPackageForEditingCommand(badFile));
        Assert.False(badRes.IsSuccess);
        Assert.Equal("Package.InvalidExtension", badRes.Error!.Code);

        // Build rich session with image asset + article blocks + quiz questions -> export .mbypkg
        var srcWs = _fx.SubDir("src_roundtrip_ws");
        await SeedReadySessionDraftAsync(srcWs, mutate);
        var exportedPkg = Path.Combine(_fx.SubDir("exported_pkgs"), "cardio.mbypkg");
        var firstExport = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: srcWs,
            ExportTarget: DraftExportTarget.Mbypkg,
            PackageOutputPath: exportedPkg));
        Assert.True(firstExport.IsSuccess, firstExport.Error?.Description);

        // Reopen .mbypkg into a fresh edit workspace with Agent Bridge enabled
        var editWs = _fx.SubDir("edit_roundtrip_ws");
        var openRes = await openForEdit.HandleAsync(new OpenPackageForEditingCommand(
            PackagePath: firstExport.Value.PackagePath!,
            WorkingDirectory: editWs,
            ActivateAgentBridge: true));

        Assert.True(openRes.IsSuccess, openRes.Error?.Description);
        Assert.Equal(BlueprintContainerKind.Session, openRes.Value.Draft.Container);
        Assert.Equal("Cardiovascular Physiology", openRes.Value.Draft.Title);
        Assert.True(openRes.Value.CopiedAssetCount >= 1);
        Assert.True(File.Exists(openRes.Value.AgentsMdPath));
        Assert.True(File.Exists(openRes.Value.ControlBatPath));

        var comps = openRes.Value.Draft.Components!;
        Assert.Equal(2, comps.Count);
        Assert.Equal(BlueprintComponentKind.Article, comps[0].Kind);
        Assert.Equal("Hemodynamics", comps[0].Title);
        Assert.Equal(BlueprintComponentKind.Quiz, comps[1].Kind);
        Assert.Equal("Rapid Check", comps[1].Title);

        var articleItems = comps[0].OrderedItems!;
        Assert.Equal(["text", "callout", "image"], articleItems.Select(i => i.Topic).ToArray());
        Assert.Equal(BlueprintContentMode.ImageFile, articleItems[2].Content?.Mode);
        Assert.False(string.IsNullOrWhiteSpace(articleItems[2].Content?.ImagePath));
        Assert.True(File.Exists(Path.Combine(editWs, articleItems[2].Content!.ImagePath!.Replace('/', Path.DirectorySeparatorChar))));

        var quizItems = comps[1].OrderedItems!;
        Assert.Equal(["mcq", "flashcard"], quizItems.Select(i => i.Topic).ToArray());

        // Mutate the reopened draft (reorder components and add a new text block) and re-finalize to a new .mbypkg
        var addExtra = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: editWs,
            ComponentId: comps[0].Id,
            Topic: "text",
            ContentMode: BlueprintContentMode.RawText,
            RawText: "Added after reopening package for edit."));
        Assert.True(addExtra.IsSuccess, addExtra.Error?.Description);

        var moveQuizFirst = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "move-comp",
            WorkspacePath: editWs,
            ComponentId: comps[1].Id,
            TargetIndex: 0));
        Assert.True(moveQuizFirst.IsSuccess, moveQuizFirst.Error?.Description);

        var reExportPkg = Path.Combine(_fx.SubDir("reexported_pkgs"), "cardio_v2.mbypkg");
        var secondExport = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: editWs,
            ExportTarget: DraftExportTarget.Mbypkg,
            PackageOutputPath: reExportPkg));
        Assert.True(secondExport.IsSuccess, secondExport.Error?.Description);
        Assert.True(File.Exists(secondExport.Value.PackagePath));

        // Open v2 package and verify new order and added block survived round-trip
        var verifyWs = _fx.SubDir("verify_v2_ws");
        var openV2 = await openForEdit.HandleAsync(new OpenPackageForEditingCommand(
            PackagePath: secondExport.Value.PackagePath!,
            WorkingDirectory: verifyWs));
        Assert.True(openV2.IsSuccess, openV2.Error?.Description);
        Assert.Equal(BlueprintComponentKind.Quiz, openV2.Value.Draft.Components![0].Kind);
        Assert.Equal(BlueprintComponentKind.Article, openV2.Value.Draft.Components![1].Kind);
        Assert.Equal(4, openV2.Value.Draft.Components![1].OrderedItems!.Count);
        Assert.Contains("Added after reopening package for edit.", openV2.Value.Draft.Components![1].OrderedItems![3].Content?.RawText);
    }

    [Fact]
    public async Task OpenViewerTarget_ServesWebAppDirectoryAndMbypkg_AndCleansUpTempDirectoryOnClose()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateDraftHandler>();
        var finalize = scope.ServiceProvider.GetRequiredService<FinalizeDraftHandler>();
        var openViewer = scope.ServiceProvider.GetRequiredService<OpenViewerTargetHandler>();
        var closeViewer = scope.ServiceProvider.GetRequiredService<CloseViewerTargetHandler>();

        // Error validations
        var emptyDir = _fx.SubDir("not_a_webapp");
        var idxErr = await openViewer.HandleAsync(new OpenViewerTargetCommand(emptyDir));
        Assert.False(idxErr.IsSuccess);
        Assert.Equal("Viewer.IndexNotFound", idxErr.Error!.Code);

        var missingRes = await openViewer.HandleAsync(new OpenViewerTargetCommand(Path.Combine(_fx.WorkDir, "missing.mbypkg")));
        Assert.False(missingRes.IsSuccess);
        Assert.Equal("Viewer.TargetNotFound", missingRes.Error!.Code);

        var wrongFile = Path.Combine(_fx.WorkDir, "readme.txt");
        await File.WriteAllTextAsync(wrongFile, "hello");
        var unsupportedRes = await openViewer.HandleAsync(new OpenViewerTargetCommand(wrongFile));
        Assert.False(unsupportedRes.IsSuccess);
        Assert.Equal("Viewer.UnsupportedTarget", unsupportedRes.Error!.Code);

        // Build both a WebApp directory and a .mbypkg
        var ws = _fx.SubDir("viewer_src_ws");
        await SeedReadySessionDraftAsync(ws, mutate);
        var webOut = _fx.SubDir("viewer_web_out");
        var pkgPath = Path.Combine(_fx.SubDir("viewer_pkg_out"), "viewer_deck.mbypkg");
        var fin = await finalize.HandleAsync(new FinalizeDraftCommand(
            WorkspacePath: ws,
            OutputDirectory: webOut,
            IncludeAllThemes: true,
            ExportTarget: DraftExportTarget.Both,
            PackageOutputPath: pkgPath));
        Assert.True(fin.IsSuccess, fin.Error?.Description);

        using var http = new HttpClient();

        // 1. Open WebApp directory directly
        var openWeb = await openViewer.HandleAsync(new OpenViewerTargetCommand(webOut));
        Assert.True(openWeb.IsSuccess, openWeb.Error?.Description);
        Assert.Equal(ViewerTargetKind.WebAppDirectory, openWeb.Value.TargetKind);
        Assert.False(openWeb.Value.IsEphemeral);

        var webResp = await http.GetAsync(openWeb.Value.Url);
        Assert.Equal(HttpStatusCode.OK, webResp.StatusCode);
        var webHtml = await webResp.Content.ReadAsStringAsync();
        Assert.Contains("<!DOCTYPE html", webHtml, StringComparison.OrdinalIgnoreCase);

        // 2. Switch to .mbypkg target — serves ephemeral WebApp and creates temp dir
        var openPkg = await openViewer.HandleAsync(new OpenViewerTargetCommand(fin.Value.PackagePath!));
        Assert.True(openPkg.IsSuccess, openPkg.Error?.Description);
        Assert.Equal(ViewerTargetKind.Mbypkg, openPkg.Value.TargetKind);
        Assert.True(openPkg.Value.IsEphemeral);
        Assert.Equal("Cardiovascular Physiology", openPkg.Value.Title);

        var ephemeralWebRoot = openPkg.Value.ServedRootPath;
        var ephemeralParentRoot = Directory.GetParent(ephemeralWebRoot)!.FullName;
        Assert.True(Directory.Exists(ephemeralParentRoot));

        var pkgResp = await http.GetAsync(openPkg.Value.Url);
        Assert.Equal(HttpStatusCode.OK, pkgResp.StatusCode);
        var pkgHtml = await pkgResp.Content.ReadAsStringAsync();
        Assert.Contains("Cardiovascular Physiology", pkgHtml, StringComparison.OrdinalIgnoreCase);

        // 3. Close viewer — stops server and deletes ephemeral temp folder
        var closed = await closeViewer.HandleAsync();
        Assert.True(closed.IsSuccess);
        Assert.True(closed.Value);
        Assert.False(Directory.Exists(ephemeralParentRoot));
    }

    private static async Task SeedReadySessionDraftAsync(string ws, MutateDraftHandler mutate)
    {
        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        await File.WriteAllBytesAsync(Path.Combine(assetsDir, "heart.png"), ScaffoldGenerator.PlaceholderPngBytes);

        // Start from a clean, deterministic two-component draft via ReplaceDraft or MutateDraft
        var patch = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "patch-meta",
            WorkspacePath: ws,
            Title: "Cardiovascular Physiology",
            HasTitle: true,
            Description: "Core hemodynamics module",
            HasDescription: true,
            Container: BlueprintContainerKind.Session));
        Assert.True(patch.IsSuccess, patch.Error?.Description);

        // Remove default preset components to build deterministic components
        foreach (var existing in patch.Value.Draft.Components!.ToList())
        {
            var rm = await mutate.HandleAsync(new MutateDraftCommand(
                Op: "rm-comp",
                WorkspacePath: ws,
                ComponentId: existing.Id));
            Assert.True(rm.IsSuccess, rm.Error?.Description);
        }

        var addArt = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-comp",
            WorkspacePath: ws,
            ComponentKind: BlueprintComponentKind.Article,
            Title: "Hemodynamics"));
        Assert.True(addArt.IsSuccess, addArt.Error?.Description);
        var artId = addArt.Value.TargetComponentId!;

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: artId,
            Topic: "text",
            ContentMode: BlueprintContentMode.RawText,
            RawText: "Cardiac output equals heart rate multiplied by stroke volume."))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: artId,
            Topic: "callout",
            Subtype: "clinical",
            ContentMode: BlueprintContentMode.RawText,
            RawText: "Preload increases stroke volume via the Frank-Starling mechanism."))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: artId,
            Topic: "image",
            ContentMode: BlueprintContentMode.ImageFile,
            ImagePath: "assets/heart.png",
            Caption: "Pressure-volume loop",
            AltText: "PV loop diagram"))).IsSuccess);

        var addQuiz = await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-comp",
            WorkspacePath: ws,
            ComponentKind: BlueprintComponentKind.Quiz,
            Title: "Rapid Check"));
        Assert.True(addQuiz.IsSuccess, addQuiz.Error?.Description);
        var quizId = addQuiz.Value.TargetComponentId!;

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: quizId,
            Topic: "mcq",
            ContentMode: BlueprintContentMode.RawText,
            RawText: """
                Which variable directly determines preload?
                - [x] End-diastolic volume
                - [ ] Systemic vascular resistance
                :::explanation
                Preload reflects ventricular wall stretch at the end of diastole.
                """))).IsSuccess);

        Assert.True((await mutate.HandleAsync(new MutateDraftCommand(
            Op: "add-spec",
            WorkspacePath: ws,
            ComponentId: quizId,
            Topic: "flashcard",
            ContentMode: BlueprintContentMode.RawText,
            RawText: """
                :::front
                Formula for Mean Arterial Pressure (MAP)?
                :::back
                MAP = DBP + 1/3 (SBP - DBP)
                """))).IsSuccess);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
                return true;
            await Task.Delay(25);
        }
        return predicate();
    }
}
