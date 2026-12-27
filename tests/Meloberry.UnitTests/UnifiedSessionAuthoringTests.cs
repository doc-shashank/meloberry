using System.Text.Json;
using Meloberry.Application.AgentBridge;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Workspaces;
using Meloberry.Application.Workspaces.Presets;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Workspaces;
using Meloberry.Domain.Workspaces.Presets;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.UnitTests;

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
