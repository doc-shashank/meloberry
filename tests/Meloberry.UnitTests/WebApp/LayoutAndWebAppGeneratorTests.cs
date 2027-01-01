using Meloberry.Application.Analytics;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Packaging;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Layouts;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace Meloberry.UnitTests.WebApp;

public sealed class LayoutAndWebAppTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_layout_webapp");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task LayoutProfiles_And_EditorBuilder_EnforceAtomicityBoundsGlobalsAndParity()
    {
        using var sp = _fx.CreateProvider();
        var saveHandler = sp.GetRequiredService<SaveLayoutProfilesHandler>();
        var setHandler = sp.GetRequiredService<SetLayoutPropertyHandler>();
        var resetHandler = sp.GetRequiredService<ResetLayoutProfileHandler>();
        var getBounds = sp.GetRequiredService<GetLayoutBoundsHandler>();

        // Atomic failure on mixed valid + out-of-bounds leaves DB unchanged
        var failSave = await saveHandler.HandleAsync(new SaveLayoutProfilesCommand(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["mcq"] = new Dictionary<string, string> { ["optionGapPx"] = "16", ["cardMaxWidthPx"] = "99999" }
        }));
        Assert.True(failSave.IsSuccess && !failSave.Value.Saved);
        Assert.Equal("12", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("mcq"))).Value.Properties.First(p => p.Property == "optionGapPx").CurrentValue);

        // Valid batch saves atomically across global + component profiles
        var okSave = await saveHandler.HandleAsync(new SaveLayoutProfilesCommand(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["global"] = new Dictionary<string, string> { ["themeMode"] = "dark", ["slideTransitionMs"] = "375" },
            ["mcq"] = new Dictionary<string, string> { ["optionGapPx"] = "16" },
            ["article"] = new Dictionary<string, string> { ["blockSpacingPx"] = "28" }
        }));
        Assert.True(okSave.IsSuccess && okSave.Value.Saved);
        var allProps = (await getBounds.HandleAsync(new GetLayoutBoundsQuery(null))).Value.Properties;
        Assert.Equal("16", allProps.First(p => p.TargetType == "mcq" && p.Property == "optionGapPx").CurrentValue);
        Assert.Equal("28", allProps.First(p => p.TargetType == "article" && p.Property == "blockSpacingPx").CurrentValue);
        Assert.Equal("dark", allProps.First(p => p.TargetType == "global" && p.Property == "themeMode").CurrentValue);
        Assert.Equal("375", allProps.First(p => p.TargetType == "global" && p.Property == "slideTransitionMs").CurrentValue);

        // Reset guards + scoped reset preserving globals + full global reset
        Assert.Equal("Layout.EmptyResetKeys", (await resetHandler.HandleAsync(new ResetLayoutProfileCommand("mcq", []))).Error!.Code);
        Assert.Equal("Layout.UnknownProperty", (await resetHandler.HandleAsync(new ResetLayoutProfileCommand("mcq", ["notAProperty"]))).Error!.Code);
        Assert.True((await resetHandler.HandleAsync(new ResetLayoutProfileCommand("mcq", ["optionGapPx"]))).IsSuccess);
        var afterScoped = (await getBounds.HandleAsync(new GetLayoutBoundsQuery("mcq"))).Value.Properties;
        Assert.Equal("12", afterScoped.First(p => p.Property == "optionGapPx").CurrentValue);
        Assert.Equal("dark", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("global"))).Value.Properties.First(p => p.Property == "themeMode").CurrentValue);

        Assert.True((await resetHandler.HandleAsync(new ResetLayoutProfileCommand("global", null))).IsSuccess);
        Assert.Equal("berry", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("global"))).Value.Properties.First(p => p.Property == "themeMode").CurrentValue);

        // LayoutBoundsCatalog checks
        Assert.Equal("Layout.GlobalPropertyOnEntity", LayoutBoundsCatalog.ValidateAndResolveForEntityOverride("mcq", "themeMode", "dark").Error!.Code);
        Assert.Equal("Layout.GlobalPropertyOnEntity", LayoutBoundsCatalog.ValidateAndResolveForEntityOverride(["mcq", "flashcard"], "slideTransitionMs", "500").Error!.Code);
        Assert.Equal("Layout.OutOfBounds", LayoutBoundsCatalog.ValidateAndResolve(["mcq", "flashcard"], "flipDurationMs", "9999").Error!.Code);

        // Tool metadata & LayoutEditorPageBuilder HTML checks
        var domainMeta = new AssemblyHostMetadataProvider(typeof(Meloberry.Domain.Kernel.Result).Assembly, "mby").GetMetadata();
        var appMeta = new AssemblyHostMetadataProvider(typeof(Meloberry.Application.DependencyInjection).Assembly, "mby").GetMetadata();
        var infraMeta = sp.GetRequiredService<IHostMetadataProvider>().GetMetadata();
        Assert.Matches(@"^\d+\.\d+\.\d+", domainMeta.Version);
        Assert.Equal(domainMeta.Version, appMeta.Version);
        Assert.Equal(domainMeta.Version, infraMeta.Version);
        Assert.Equal("Meloberry", infraMeta.AppName);
        Assert.Equal("Meloberry", infraMeta.ProductName);
        Assert.Equal("mby", infraMeta.ExecutableName);
        Assert.Equal("https://github.com/doc-shashank/meloberry/", infraMeta.RepositoryUrl);

        var editorHtml = sp.GetRequiredService<ILayoutEditorPageBuilder>().BuildHtml("relabel", infraMeta, "csrf-sample-123");
        Assert.Contains($"<meta name=\"generator\" content=\"Meloberry (mby) {infraMeta.Version}\"", editorHtml);
        Assert.Contains("EDITOR_CSRF_TOKEN = \"csrf-sample-123\"", editorHtml);
        Assert.Contains("X-Mby-Editor-Token", editorHtml);
        Assert.Contains($"mby v{infraMeta.Version}", editorHtml);
        Assert.Contains("<span class=\"ed-title\">Meloberry Layout Editor</span>", editorHtml);
        Assert.DoesNotContain("ed-ver-pill", editorHtml);
        Assert.Contains("data-theme=\"paper\"", editorHtml);
        Assert.Contains("id=\"specPickerBtn\"", editorHtml);
        Assert.Contains("id=\"modeSeg\"", editorHtml);
        Assert.Contains("id=\"edPopover\"", editorHtml);
        Assert.Contains("data-edit-zone", editorHtml);
        foreach (var targetId in LayoutBoundsCatalog.AllSpecTargets)
            Assert.Matches($@"\bid\s*:\s*['""]{System.Text.RegularExpressions.Regex.Escape(targetId)}['""]", editorHtml);

        var bridgeHtml = sp.GetRequiredService<ILayoutEditorPageBuilder>().BuildHtml("relabel", infraMeta, null, LayoutEditorTransportMode.HostBridge);
        Assert.DoesNotContain("<span class=\"ed-title\">Meloberry Layout Editor</span>", bridgeHtml);
        Assert.DoesNotContain("ed-ver-pill", bridgeHtml);
        Assert.Contains("mby-layout-dirty", bridgeHtml);
    }

    [Fact]
    public async Task WebAppGenerator_SanitizesXss_BundlesKatexForNestedMath_ExcludesUnusedAssets_And_FormatsReports()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var setLayout = scope.ServiceProvider.GetRequiredService<SetLayoutPropertyHandler>();
        var reportStore = scope.ServiceProvider.GetRequiredService<IAnalysisReportStore>();
        var analyze = scope.ServiceProvider.GetRequiredService<AnalyzeWebAppHandler>();
        var webGen = scope.ServiceProvider.GetRequiredService<IWebAppGenerator>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        // 1. Math only in callout title still bundles KaTeX
        var titleMathApplied = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Title Math","components":[{"id":"art_tm","kind":"article","title":"Title Math","specs":[{"id":"s_call","topic":"callout","data":{"tone":"pearl","title":"$\\text{Na}^+$ Channel","text":"Plain body."}}]}]}""", _fx.WorkDir))).Value;
        var titleMathWeb = Path.Combine(_fx.TempRoot, "web_title_math");
        Assert.True((await build.HandleAsync(new BuildWebAppCommand(titleMathApplied.TargetId, titleMathWeb, StaticVerifyOnly: true, ThemeOverride: "paper"))).IsSuccess);
        Assert.True(File.Exists(Path.Combine(titleMathWeb, "katex", "katex.min.js")));
        Assert.Contains("data-theme=\"paper\"", await File.ReadAllTextAsync(Path.Combine(titleMathWeb, "index.html")));

        // 2. XSS stripping, double-dot filename encoding, defaultTextPosition, KaTeX inside fill-blank/spot-error, unused asset exclusion
        var srcDir = _fx.SubDir("web_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "diagram..final v2.png"));
        var specPath = Path.Combine(srcDir, "spec.json");
        await File.WriteAllTextAsync(specPath, """
        {
          "schemaVersion": "0.0",
          "title": "Web Security & Math",
          "components": [
            {
              "id": "quiz_sec",
              "kind": "quiz",
              "title": "Web Security & Math",
              "specs": [
                { "id": "s_fc", "topic": "flashcard", "data": { "front": { "text": "<script>alert(1)</script> [x](javascript:alert(2)) [svg](data:image/svg+xml,<svg onload=alert(1)>) [xhtml](data:application/xhtml+xml,<html/>)", "imagePath": "diagram..final v2.png" }, "back": { "text": "Back **safe**" } } },
                { "id": "s_fb", "topic": "fill-blank", "data": { "text": "Compute value: {{$\\sqrt{4}$ | 2}}." } },
                { "id": "s_se", "topic": "spot-error", "data": { "requireFix": true, "text": "Given [x is real], result is [~~2~~ -> $\\sqrt{4}$]." } }
              ]
            }
          ]
        }
        """);
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("flashcard", "defaultTextPosition", "aboveImage"))).IsSuccess);
        var applied = (await apply.HandleAsync(new ApplySpecCommand(specPath, WorkingDirectory: _fx.WorkDir))).Value;
        await TestAssets.WritePngAsync(Path.Combine(applied.StorageDirectory, "assets", "unused.png"));

        var webOut = Path.Combine(_fx.TempRoot, "web_sec");
        var built = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, webOut, StaticVerifyOnly: true));
        Assert.True(built.IsSuccess && built.Value.Verify?.Passed == true);
        Assert.False(File.Exists(Path.Combine(webOut, "assets", "unused.png")));
        Assert.True(File.Exists(Path.Combine(webOut, "katex", "katex.min.js")));

        var html = await File.ReadAllTextAsync(built.Value.IndexHtmlPath);
        var js = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        var expectedCoreVer = sp.GetRequiredService<IHostMetadataProvider>().GetMetadata().Version;
        Assert.Contains($"<meta name=\"generator\" content=\"Meloberry (mby) {expectedCoreVer}\"", html);
        Assert.DoesNotContain("<script>alert(1)</script>", js);
        Assert.DoesNotContain("javascript:alert(2)", js);
        Assert.DoesNotContain("data:image/svg+xml", js);
        Assert.DoesNotContain("data:application/xhtml+xml", js);
        Assert.Contains("aboveImage", js);
        Assert.Contains("diagram_final%20v2", js);
        Assert.Contains("primaryAnswerHtml", js);
        Assert.Contains("primaryCorrectionHtml", js);

        // 3. Corrupted in-DB FillBlank payload does not crash WebAppGenerator
        var corruptStorage = _fx.SubDir("work", "Session_20261124_120000_993");
        Directory.CreateDirectory(Path.Combine(corruptStorage, "assets"));
        var corruptQuiz = Quiz.Rehydrate("Component_20261124_120000_993", QuizType.Mixed, corruptStorage,
            [PayloadQuestion.Rehydrate("Q_20261124_120000_993", "Component_20261124_120000_993", 1, QuestionType.FillBlank, """{"text":"Enzyme is {{PFK-1}}."}""")], "Corrupt");
        var corruptComp = SessionComponent.Rehydrate("Component_20261124_120000_993", "Session_20261124_120000_993", 1, ComponentKind.Quiz, corruptQuiz, [], title: "Corrupt");
        var corruptSession = StudySession.Rehydrate("Session_20261124_120000_993", corruptStorage, corruptComp.Id, [corruptComp], "Corrupt");
        await repo.CreateSessionAsync(corruptSession);
        Assert.True((await webGen.GenerateForSessionAsync(corruptSession, corruptStorage, new Dictionary<string, LayoutProfile>(), Path.Combine(_fx.TempRoot, "corrupt_web"))).IsSuccess);

        // 4. SessionAnalysisReport & AnalyzeWebAppHandler multi-run aggregation + Graded labels
        var sampleReport = new SessionAnalysisReport(
            "1.0", applied.TargetId, "Web Check",
            "2026-11-24T00:00:00Z", "2026-11-24T00:01:00Z", 60000,
            new SessionAnalysisSummary(2, 1, 1, 1, 100.0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 1),
            [new SlideAnalysisEntry(1, "Question_1", "fill-blank", 15000, 1, 1, null, null, true, true, null, null)],
            []);
        var mdReport = sampleReport.ToMarkdownReport(Meloberry.Domain.ContentSpecs.DomainContentSpecRegistry.QuestionKindCatalog);
        Assert.Contains("- **Graded Questions:**", mdReport);
        Assert.DoesNotContain("- **MCQs:**", mdReport);

        var reportsWeb = _fx.SubDir("reports_web");
        var jsonOpts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        Assert.True((await reportStore.SaveReportToWebAppDirectoryAsync(reportsWeb, JsonSerializer.Serialize(sampleReport, jsonOpts))).IsSuccess);
        await Task.Delay(15);
        Assert.True((await reportStore.SaveReportToWebAppDirectoryAsync(reportsWeb, JsonSerializer.Serialize(sampleReport with { CompletedAtUtc = "2026-11-24T00:02:00Z" }, jsonOpts))).IsSuccess);

        var aggRes = await analyze.HandleAsync(new AnalyzeWebAppQuery(reportsWeb, IncludeAllRuns: true));
        Assert.True(aggRes.IsSuccess);
        Assert.Equal(2, aggRes.Value.TotalRunsFound);
        Assert.Contains("- **Average Graded Accuracy:**", aggRes.Value.MarkdownSummary);
        Assert.DoesNotContain("- **Average MCQ Accuracy:**", aggRes.Value.MarkdownSummary);
    }

    [Fact]
    public async Task HeadlessCdpVerifier_PassesMasterShowcaseAll18Components_And_CatchesQ2Overflow()
    {
        using var sp = _fx.CreateProvider("appdata_cdp");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var verifier = scope.ServiceProvider.GetRequiredService<IHeadlessWebAppVerifier>();

        var modDir = _fx.SubDir("cdp_master");
        await TestAssets.WritePngAsync(Path.Combine(modDir, "assets", "heart.png"));
        var irPath = Path.Combine(modDir, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Master CDP Showcase",
              "components": [
                {
                  "id": "art-master",
                  "kind": "article",
                  "title": "Master Article Blocks",
                  "specs": [
                    { "id": "s_txt", "topic": "text", "data": { "text": "# Overview\n\nNormal paragraph with $x^2 + y^2 = z^2$ and [Pearl Card](mby://card/card-1)." } },
                    { "id": "s_img", "topic": "image", "data": { "imagePath": "assets/heart.png", "caption": "Fig. 1 Cardiac chambers", "alt": "Heart Diagram" } },
                    { "id": "s_call", "topic": "callout", "data": { "tone": "pearl", "title": "Serum $\\text{Na}^+$ Note", "text": "Hyponatremia shifts water intracellularly." } },
                    { "id": "s_lnk", "topic": "link", "data": { "id": "card-1", "title": "Pearl Card", "text": "Quick reference card with $\\Delta G$." } },
                    { "id": "s_tbl", "topic": "table", "data": { "title": "Serum $\\text{Ca}^{2+}$ Balance", "stickyFirstCol": true, "hideableCols": [2, 3], "caption": "Key changes", "headers": ["Condition", "Serum $\\text{K}^+$", "Serum $\\text{Ca}^{2+}$"], "alignments": ["left", "center", "center"], "rows": [["Loop diuretics", "Decreased", "Decreased"], ["Thiazides", "Decreased", "Increased"]], "footnote": "Monitor ECG for U waves." } },
                    { "id": "s_diag", "topic": "diagram-explore", "data": { "imagePath": "assets/heart.png", "title": "Chambers", "hotspots": [{ "label": "Right Atrium", "rect": [0.15, 0.20, 0.22, 0.18], "note": "Receives venous return ($\\text{SVC}/\\text{IVC}$)." }, { "label": "Left Ventricle", "rect": [0.55, 0.45, 0.25, 0.22], "note": "Pumps oxygenated blood into the aorta." }] } },
                    { "id": "s_rev", "topic": "reveal", "data": { "title": "Frank-Starling Check", "showFirst": false, "steps": [{ "heading": "Step 1: Preload Increase", "body": "Increased end-diastolic volume stretches sarcomeres." }, { "heading": "Step 2: Stroke Volume", "body": "$\\Delta SV$ increases proportionally." }] } }
                  ]
                },
                {
                  "id": "quiz-master",
                  "kind": "quiz",
                  "title": "Master Interactive Quiz",
                  "specs": [
                    { "id": "s_mcq1", "topic": "mcq", "data": { "text": "Question 1 prompt?", "options": [{ "text": "Correct 1", "isCorrect": true }, { "text": "Wrong 1", "isCorrect": false }], "explanation": "Q1 explanation text." } },
                    { "id": "s_mcq2", "topic": "mcq", "data": { "text": "Question 2 prompt?", "options": [{ "text": "Correct 2", "isCorrect": true }, { "text": "Wrong 2", "isCorrect": false }], "explanation": "Q2 explanation text." } },
                    { "id": "s_fc", "topic": "flashcard", "data": { "front": { "text": "Front term" }, "back": { "text": "Back definition" } } },
                    { "id": "s_fb", "topic": "fill-blank", "data": { "fuzzy": true, "text": "Formula $\\frac{1}{\\sqrt{2}}$ evaluates to {{0.707 | $\\frac{\\sqrt{2}}{2}$}}." } },
                    { "id": "s_ar", "topic": "assertion-reason", "data": { "assertion": "Aspirin is avoided in children with viral illness.", "reason": "Aspirin acetylates COX-1 irreversibly.", "answer": "both-no-explain", "scheme": "4opt" } },
                    { "id": "s_se", "topic": "spot-error", "data": { "requireFix": true, "allowNoError": true, "text": "In [primary hyperparathyroidism], calcium is [elevated] and phosphate is [~~elevated~~ -> decreased]." } },
                    { "id": "s_diff1", "topic": "diff", "data": { "mode": "spot-wrong", "allowNoError": true, "title": "Gram $\\text{Wall}$", "headers": ["Property", "Gram+", "Gram-"], "rows": [["Outer membrane", "~~Present~~ -> $\\text{Absent}$", "Present"]] } },
                    { "id": "s_diff2", "topic": "diff", "data": { "mode": "fill", "bank": true, "title": "Acid-Base", "headers": ["Disorder", "Primary"], "rows": [["Respiratory Acidosis", "{{$\\text{PaCO}_2$ rise | High PaCO2}}"]] } },
                    { "id": "s_diff3", "topic": "diff", "data": { "mode": "rearrange", "title": "Diabetes", "headers": ["Feature", "Type 1", "Type 2"], "rows": [["Onset", "Childhood", "Adulthood"]] } },
                    { "id": "s_mech", "topic": "mechanism", "data": { "title": "RAAS Pathway", "steps": [{ "orderGroup": 1, "text": "Renin release" }, { "orderGroup": 2, "text": "Angiotensin I formation" }, { "orderGroup": 3, "text": "Efferent vasoconstriction" }, { "orderGroup": 3, "text": "Aldosterone secretion" }, { "orderGroup": 0, "text": "ANP stimulates renin", "isDistractor": true }] } },
                    { "id": "s_rel1", "topic": "relabel", "data": { "imagePath": "assets/heart.png", "mode": "bank", "style": "blur", "prompt": "Match the labels ($\\text{Na}^+$).", "distractors": ["Collecting duct"], "boxes": [{ "label": "Proximal tubule", "rect": [0.10, 0.15, 0.30, 0.18] }, { "label": "Glomerulus", "rect": [0.55, 0.45, 0.30, 0.18] }], "explanation": "Proximal tubule reabsorbs $\\text{Na}^+$." } },
                    { "id": "s_rel2", "topic": "relabel", "data": { "imagePath": "assets/heart.png", "mode": "reveal", "style": "whiteout", "prompt": "Tap masks to reveal.", "boxes": [{ "label": "Loop of Henle", "rect": [0.20, 0.30, 0.28, 0.18] }] } },
                    { "id": "s_cls", "topic": "classify", "data": { "title": "Circuit Classification", "buckets": ["Pulmonary", "Systemic"], "items": [{ "bucket": "Pulmonary", "text": "Right Ventricle" }, { "bucket": "Pulmonary", "text": "Pulmonary Trunk" }, { "bucket": "Systemic", "text": "Left Ventricle" }], "explanation": "Right ventricle pumps to pulmonary trunk." } },
                    { "id": "s_mat", "topic": "match", "data": { "title": "Valves", "pairs": [{ "left": "Mitral", "right": "Left atrium to left ventricle" }, { "left": "Tricuspid", "right": "Right atrium to right ventricle" }], "distractors": ["Aortic valve"], "explanation": "Mitral is bicuspid." } },
                    { "id": "s_num", "topic": "numeric", "data": { "prompt": "Estimate resting stroke volume ($\\text{SV}$):", "answer": 70, "tolerance": 10, "toleranceMode": "percent", "unit": "mL", "explanation": "Normal SV is ~70 mL." } }
                  ]
                },
                {
                  "id": "case_murmur",
                  "kind": "caseStudy",
                  "title": "Valvular Murmur Case",
                  "specs": [
                    { "id": "cs_vignette", "topic": "text", "data": { "text": "A 72-year-old presents with systolic murmur radiating to the carotids." } },
                    { "id": "cs_q1", "topic": "mcq", "data": { "text": "Which lesion is most likely?", "options": [{ "text": "Aortic stenosis", "isCorrect": true }, { "text": "Mitral regurgitation", "isCorrect": false }], "explanation": "Classic presentation of aortic stenosis." } },
                    { "id": "cs_q2", "topic": "numeric", "data": { "prompt": "Upper valve area threshold ($\\text{cm}^2$) for severe AS:", "answer": 1, "tolerance": 0.5, "toleranceMode": "absolute", "unit": "cm2", "explanation": "Severe AS area is < 1.0 cm2." } }
                  ]
                }
              ]
            }
            """);

        var applied = await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var webDir = Path.Combine(_fx.TempRoot, "web_master");
        var built = await build.HandleAsync(new BuildWebAppCommand(applied.Value.TargetId, webDir, StaticVerifyOnly: true));
        Assert.True(built.IsSuccess && built.Value.Verify?.Passed == true);

        // Verify componentIndex lives in app.js (not index.html) and Phase 1 widget improvements emit properly
        var appJs = await File.ReadAllTextAsync(Path.Combine(webDir, "app.js"));
        Assert.Contains("\"componentIndex\":2", appJs);
        var classifyJs = await File.ReadAllTextAsync(Path.Combine(webDir, "components", "questions", "classify.js"));
        var matchJs = await File.ReadAllTextAsync(Path.Combine(webDir, "components", "questions", "match.js"));
        var numericJs = await File.ReadAllTextAsync(Path.Combine(webDir, "components", "questions", "numeric.js"));
        Assert.Contains("shuffleArray", classifyJs);
        Assert.DoesNotContain("Math.random()", classifyJs);
        Assert.Contains("shuffleArray", matchJs);
        Assert.DoesNotContain("Math.random()", matchJs);
        Assert.Contains("toPrecision(6)", numericJs);
        Assert.Contains("off by ", numericJs);

        // Run 1: Live headless CDP check across all 6 blocks + all 12 question types
        var cdpRes = await verifier.VerifyAsync(webDir, staticOnly: false, timeoutSeconds: 45);
        if (!cdpRes.IsSuccess && cdpRes.Error?.Code == "Verify.BrowserNotFound")
            return;

        Assert.True(cdpRes.IsSuccess, cdpRes.Error?.Description);
        Assert.True(cdpRes.Value.Passed,
            $"CDP failed: console=[{string.Join("; ", cdpRes.Value.ConsoleErrors)}], overflow=[{string.Join("; ", cdpRes.Value.OverflowIssues)}], broken=[{string.Join("; ", cdpRes.Value.BrokenAssets)}], katex=[{string.Join("; ", cdpRes.Value.KatexErrors)}]");
        Assert.Equal(3, cdpRes.Value.SlidesChecked);
        Assert.Empty(cdpRes.Value.ConsoleErrors);
        Assert.Empty(cdpRes.Value.OverflowIssues);
        Assert.Empty(cdpRes.Value.BrokenAssets);
        Assert.Empty(cdpRes.Value.KatexErrors);

        // Run 2: Negative test injecting unbreakable overflow specifically into Q2
        var appJsPath = Path.Combine(webDir, "app.js");
        var mutatedJs = appJs.Replace("Question 2 prompt?", new string('W', 180), StringComparison.Ordinal);
        Assert.NotEqual(appJs, mutatedJs);
        await File.WriteAllTextAsync(appJsPath, mutatedJs);

        var overflowRes = await verifier.VerifyAsync(webDir, staticOnly: false, timeoutSeconds: 45);
        Assert.True(overflowRes.IsSuccess, overflowRes.Error?.Description);
        Assert.False(overflowRes.Value.Passed);
        Assert.Contains(overflowRes.Value.OverflowIssues, msg => msg.Contains("Q2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebAppGenerator_TreeShakesComponentsThemesNullsAndStaleFiles()
    {
        using var sp = _fx.CreateProvider("appdata_treeshake");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var setLayout = scope.ServiceProvider.GetRequiredService<SetLayoutPropertyHandler>();

        // 1. Text-only article session (berry theme)
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("global", "themeMode", "berry"))).IsSuccess);
        var textApplied = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Plain Notes","components":[{"id":"art_plain","kind":"article","title":"Plain Notes","specs":[{"id":"s_txt","topic":"text","data":{"text":"Just plain prose without math, images, or links."}}]}]}""", _fx.WorkDir))).Value;
        var textWeb = Path.Combine(_fx.TempRoot, "web_text_only");
        var textBuilt = await build.HandleAsync(new BuildWebAppCommand(textApplied.TargetId, textWeb, StaticVerifyOnly: true));
        Assert.True(textBuilt.IsSuccess && textBuilt.Value.Verify?.Passed == true);

        Assert.True(File.Exists(Path.Combine(textWeb, "components", "blocks", "article.css")));
        Assert.False(Directory.Exists(Path.Combine(textWeb, "components", "questions")));
        Assert.False(Directory.Exists(Path.Combine(textWeb, "components", "auxiliary")));
        Assert.False(Directory.Exists(Path.Combine(textWeb, "katex")));
        Assert.True(File.Exists(Path.Combine(textWeb, "preview-index.json")));
        Assert.True(File.Exists(Path.Combine(textWeb, "preview-index.js")));

        var textCss = await File.ReadAllTextAsync(Path.Combine(textWeb, "styles.css"));
        // All 4 theme token blocks are emitted by default so student reader theme switching always works offline
        Assert.Contains("data-theme=\"dark\"", textCss);
        Assert.Contains("data-theme=\"light\"", textCss);
        Assert.Contains("data-theme=\"paper\"", textCss);
        Assert.Contains("@media print", textCss);

        var textHtml = await File.ReadAllTextAsync(textBuilt.Value.IndexHtmlPath);
        Assert.DoesNotContain("imageZoomModal", textHtml);
        Assert.DoesNotContain("linkPreviewPopover", textHtml);
        Assert.Contains("id=\"mby-ico-save\"", textHtml);
        Assert.Contains("id=\"readerControlsBtn\"", textHtml);
        Assert.Contains("id=\"printSheetBtn\"", textHtml);
        Assert.Contains("id=\"resumeBanner\"", textHtml);

        var textJs = await File.ReadAllTextAsync(Path.Combine(textWeb, "app.js"));
        Assert.DoesNotContain("\"relabel\":null", textJs);
        Assert.DoesNotContain("\"flashcard\":null", textJs);
        Assert.DoesNotContain("\"layout\":", textJs);
        Assert.DoesNotContain("\"layoutOverrides\":", textJs);
        Assert.Contains("\"profiles\":", textJs);
        Assert.Contains("ensureSlideRendered", textJs);
        var searchFeaturePath = Path.Combine(textWeb, "components", "features", "search.js");
        Assert.True(File.Exists(searchFeaturePath));
        Assert.Contains("getSearchIndex", await File.ReadAllTextAsync(searchFeaturePath));
        Assert.DoesNotContain("mby-ico-zoom", textHtml);

        // 1b. Root DATA.profiles deduplicates global profile overrides, static spec fields, & CaseGroup target inheritance
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("mcq", "optionGapPx", "16"))).IsSuccess);
        var dedupRes = await apply.HandleAsync(new ApplySpecCommand(null, """
            {
              "schemaVersion": "0.0",
              "title": "Dedup Check",
              "components": [
                {
                  "id": "quiz_dedup",
                  "kind": "quiz",
                  "title": "Dedup Check",
                  "specs": [
                    {
                      "id": "s_mcq1",
                      "topic": "mcq",
                      "data": {
                        "text": "Q1?",
                        "options": [
                          { "text": "A", "isCorrect": true },
                          { "text": "B", "isCorrect": false }
                        ]
                      }
                    },
                    {
                      "id": "s_mcq2",
                      "topic": "mcq",
                      "layoutOverrides": { "cardMaxWidthPx": "720" },
                      "data": {
                        "text": "Q2?",
                        "options": [
                          { "text": "C", "isCorrect": true },
                          { "text": "D", "isCorrect": false }
                        ]
                      }
                    },
                    {
                      "id": "s_ar",
                      "topic": "assertion-reason",
                      "data": {
                        "assertion": "Statement one.",
                        "reason": "Statement two.",
                        "answer": "both-explain",
                        "scheme": "4opt"
                      }
                    },
                    {
                      "id": "s_diff",
                      "topic": "diff",
                      "data": {
                        "mode": "spot-wrong",
                        "title": "Plain Title",
                        "headers": ["Col A", "Col B"],
                        "rows": [["Same", "~~Bad~~ -> Good"]]
                      }
                    }
                  ]
                },
                {
                  "id": "case_inh",
                  "kind": "caseStudy",
                  "title": "Case Inheritance",
                  "layoutOverrides": { "cardMaxWidthPx": "760" },
                  "specs": [
                    { "id": "cs_v", "topic": "text", "data": { "text": "Clinical scenario." } },
                    {
                      "id": "cs_fc",
                      "topic": "flashcard",
                      "data": {
                        "front": { "text": "Sub front" },
                        "back": { "text": "Sub back" }
                      }
                    },
                    {
                      "id": "cs_mcq",
                      "topic": "mcq",
                      "data": {
                        "text": "Sub MCQ?",
                        "options": [
                          { "text": "Yes", "isCorrect": true },
                          { "text": "No", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """, _fx.WorkDir));
        Assert.True(dedupRes.IsSuccess, dedupRes.Error?.Description);
        var dedupApplied = dedupRes.Value;
        var dedupWeb = Path.Combine(_fx.TempRoot, "web_dedup");
        var dedupBuilt = await build.HandleAsync(new BuildWebAppCommand(dedupApplied.TargetId, dedupWeb, StaticVerifyOnly: true));
        Assert.True(dedupBuilt.IsSuccess && dedupBuilt.Value.Verify?.Passed == true);
        var dedupJs = await File.ReadAllTextAsync(Path.Combine(dedupWeb, "app.js"));
        Assert.Contains("\"optionGapPx\":\"16\"", dedupJs);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(dedupJs, "\"optionGapPx\":\"16\""));
        Assert.Contains("\"layoutOverrides\":{\"cardMaxWidthPx\":\"720\"}", dedupJs);
        Assert.DoesNotContain("\"options\":[{\"code\":", dedupJs);
        Assert.DoesNotContain("\"rowsRaw\":", dedupJs);
        Assert.DoesNotContain("\"alignments\":", dedupJs);
        Assert.DoesNotContain("\"titleHtml\":", dedupJs);
        Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("mcq", "optionGapPx", "12"))).IsSuccess);

        // 2. Standalone imageless MCQ quiz
        var mcqApplied = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Solo MCQ","components":[{"id":"solo_mcq","kind":"quiz","title":"Solo MCQ","specs":[{"id":"s_mcq","topic":"mcq","data":{"text":"2 + 2 = ?","options":[{"text":"4","isCorrect":true},{"text":"5","isCorrect":false}]}}]}]}""", _fx.WorkDir))).Value;
        var mcqWeb = Path.Combine(_fx.TempRoot, "web_solo_mcq");
        var mcqBuilt = await build.HandleAsync(new BuildWebAppCommand(mcqApplied.TargetId, mcqWeb, StaticVerifyOnly: true));
        Assert.True(mcqBuilt.IsSuccess && mcqBuilt.Value.Verify?.Passed == true);

        Assert.True(File.Exists(Path.Combine(mcqWeb, "components", "auxiliary", "graded-core.css")));
        Assert.True(File.Exists(Path.Combine(mcqWeb, "components", "auxiliary", "graded-core.js")));
        Assert.True(File.Exists(Path.Combine(mcqWeb, "components", "questions", "choice-grid.css")));
        Assert.True(File.Exists(Path.Combine(mcqWeb, "components", "questions", "mcq.js")));
        Assert.False(Directory.Exists(Path.Combine(mcqWeb, "components", "blocks")));
        Assert.False(File.Exists(Path.Combine(mcqWeb, "components", "auxiliary", "media-zoom.js")));
        Assert.True(File.Exists(Path.Combine(mcqWeb, "components", "auxiliary", "quiz-bundle.js")));
        Assert.False(File.Exists(Path.Combine(mcqWeb, "components", "questions", "flashcard.js")));
        Assert.False(File.Exists(Path.Combine(mcqWeb, "preview-index.json")));
        Assert.False(File.Exists(Path.Combine(mcqWeb, "preview-index.js")));

        // 3. Transitive case-study dependencies (CaseStudy hosting text vignette + Set1 mcq + Set2 fill-blank)
        var caseApplied = (await apply.HandleAsync(new ApplySpecCommand(null, """
            {
              "schemaVersion": "0.0",
              "title": "Case Transitive Check",
              "components": [
                {
                  "id": "case_trans",
                  "kind": "caseStudy",
                  "title": "Clinical Vignette",
                  "specs": [
                    { "id": "cs_v", "topic": "text", "data": { "text": "A patient presents with acute dyspnea." } },
                    {
                      "id": "cs_q1",
                      "topic": "mcq",
                      "data": {
                        "text": "First-line bedside imaging?",
                        "options": [
                          { "text": "Chest radiograph", "isCorrect": true },
                          { "text": "MRI brain", "isCorrect": false }
                        ]
                      }
                    },
                    {
                      "id": "cs_q2",
                      "topic": "fill-blank",
                      "data": { "text": "Normal arterial pH is approximately {{7.40}}." }
                    }
                  ]
                }
              ]
            }
            """, _fx.WorkDir))).Value;
        var caseWeb = Path.Combine(_fx.TempRoot, "web_case_transitive");
        var caseBuilt = await build.HandleAsync(new BuildWebAppCommand(caseApplied.TargetId, caseWeb, StaticVerifyOnly: true));
        Assert.True(caseBuilt.IsSuccess && caseBuilt.Value.Verify?.Passed == true);

        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "case.css")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "case.js")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "mcq.js")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "choice-grid.css")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "fill-blank.css")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "fill-blank.js")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "recall-utils.js")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "questions", "blank-input.css")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "auxiliary", "graded-core.css")));
        Assert.True(File.Exists(Path.Combine(caseWeb, "components", "auxiliary", "graded-core.js")));

        Assert.False(File.Exists(Path.Combine(caseWeb, "components", "questions", "relabel.js")));
        Assert.False(File.Exists(Path.Combine(caseWeb, "components", "questions", "diff.js")));
        Assert.False(File.Exists(Path.Combine(caseWeb, "components", "questions", "mechanism.js")));
        Assert.False(File.Exists(Path.Combine(caseWeb, "components", "questions", "flashcard.js")));
        Assert.False(File.Exists(Path.Combine(caseWeb, "components", "auxiliary", "media-zoom.js")));

        // 4. Stale file cleanup on rebuild into the same output directory
        var heavyDir = _fx.SubDir("heavy_src");
        await TestAssets.WritePngAsync(Path.Combine(heavyDir, "organ.png"));
        var heavyJsonPath = Path.Combine(heavyDir, "session.json");
        await File.WriteAllTextAsync(heavyJsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Heavy Math + Relabel",
              "components": [
                {
                  "id": "quiz_heavy",
                  "kind": "quiz",
                  "title": "Heavy Math + Relabel",
                  "specs": [
                    {
                      "id": "s_rel",
                      "topic": "relabel",
                      "data": {
                        "imagePath": "organ.png",
                        "prompt": "Identify $\\alpha$ structure:",
                        "boxes": [{ "label": "Cortex", "rect": [0.1, 0.1, 0.3, 0.3] }]
                      }
                    }
                  ]
                }
              ]
            }
            """);
        var heavyApplied = (await apply.HandleAsync(new ApplySpecCommand(heavyJsonPath, WorkingDirectory: _fx.WorkDir))).Value;
        var reuseWeb = Path.Combine(_fx.TempRoot, "web_reuse");

        var firstBuild = await build.HandleAsync(new BuildWebAppCommand(heavyApplied.TargetId, reuseWeb, StaticVerifyOnly: true));
        Assert.True(firstBuild.IsSuccess && firstBuild.Value.Verify?.Passed == true);
        Assert.True(File.Exists(Path.Combine(reuseWeb, "katex", "katex.min.js")));
        Assert.True(File.Exists(Path.Combine(reuseWeb, "katex", "fonts", "KaTeX_Main-Regular.woff2")));
        Assert.True(File.Exists(Path.Combine(reuseWeb, "katex", "fonts", "KaTeX_AMS-Regular.woff2")));
        Assert.True(File.Exists(Path.Combine(reuseWeb, "components", "questions", "relabel.js")));

        // Drop a stale file into reuseWeb/assets and reports/verify.latest.json, then rebuild with text-only session
        await TestAssets.WritePngAsync(Path.Combine(reuseWeb, "assets", "stale_orphan.png"));
        Directory.CreateDirectory(Path.Combine(reuseWeb, "reports"));
        var sentinelReport = Path.Combine(reuseWeb, "reports", "keep_me.json");
        await File.WriteAllTextAsync(sentinelReport, "{}");

        var secondBuild = await build.HandleAsync(new BuildWebAppCommand(textApplied.TargetId, reuseWeb, StaticVerifyOnly: true));
        Assert.True(secondBuild.IsSuccess && secondBuild.Value.Verify?.Passed == true);
        Assert.False(Directory.Exists(Path.Combine(reuseWeb, "katex")));
        Assert.False(Directory.Exists(Path.Combine(reuseWeb, "components", "questions")));
        Assert.False(File.Exists(Path.Combine(reuseWeb, "assets", "stale_orphan.png")));
        Assert.True(File.Exists(sentinelReport));

        // 5. Standard KaTeX font bundle is copied whenever math is present (including Fraktur/AMS/Script)
        var fancyMathApplied = (await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Fancy Math","components":[{"id":"art_fm","kind":"article","title":"Fancy Math","specs":[{"id":"s_txt","topic":"text","data":{"text":"Lie algebra $\\mathfrak{g} \\subset \\mathbb{R}^n$."}}]}]}""", _fx.WorkDir))).Value;
        var fancyWeb = Path.Combine(_fx.TempRoot, "web_fancy_math");
        Assert.True((await build.HandleAsync(new BuildWebAppCommand(fancyMathApplied.TargetId, fancyWeb, StaticVerifyOnly: true))).IsSuccess);
        Assert.True(File.Exists(Path.Combine(fancyWeb, "katex", "fonts", "KaTeX_Main-Regular.woff2")));
        Assert.True(File.Exists(Path.Combine(fancyWeb, "katex", "fonts", "KaTeX_Fraktur-Regular.woff2")));
        Assert.True(File.Exists(Path.Combine(fancyWeb, "katex", "fonts", "KaTeX_AMS-Regular.woff2")));
    }

    [Fact]
    public async Task AnalyzeWebApp_AllRuns_ExcludesZeroMcqRunsFromAverageAccuracy_AndShowsNaWhenNoneGraded()
    {
        using var sp = _fx.CreateProvider("appdata_analyze_ungraded");
        using var scope = sp.CreateScope();
        var analyze = scope.ServiceProvider.GetRequiredService<AnalyzeWebAppHandler>();

        var mixedWebDir = _fx.SubDir("web_mixed_runs");
        var mixedReportsDir = Path.Combine(mixedWebDir, "reports");
        Directory.CreateDirectory(mixedReportsDir);

        await File.WriteAllTextAsync(Path.Combine(mixedReportsDir, "run1_graded.analysis.json"), """
        {
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_110000_001",
          "title": "Mixed Runs",
          "startedAtUtc": "2026-11-29T09:00:00Z",
          "completedAtUtc": "2026-11-29T09:05:00Z",
          "totalDurationMs": 2000,
          "summary": { "totalSlides": 2, "gradedTotal": 2, "gradedCorrectFirstTry": 2, "gradedCorrectFinal": 2, "gradedAccuracyPercent": 100, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 0 },
          "slides": [],
          "weakItemIds": []
        }
        """);
        await File.WriteAllTextAsync(Path.Combine(mixedReportsDir, "run2_ungraded.analysis.json"), """
        {
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_110000_001",
          "title": "Mixed Runs",
          "startedAtUtc": "2026-11-29T10:00:00Z",
          "completedAtUtc": "2026-11-29T10:05:00Z",
          "totalDurationMs": 4000,
          "summary": { "totalSlides": 1, "gradedTotal": 0, "gradedCorrectFirstTry": 0, "gradedCorrectFinal": 0, "gradedAccuracyPercent": 0, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 1 },
          "slides": [],
          "weakItemIds": []
        }
        """);

        var mixedRes = await analyze.HandleAsync(new AnalyzeWebAppQuery(mixedWebDir, IncludeAllRuns: true));
        Assert.True(mixedRes.IsSuccess, mixedRes.Error?.Description);
        Assert.Contains("**Average Graded Accuracy:** 100.0%", mixedRes.Value.MarkdownSummary);

        var ungradedOnlyDir = _fx.SubDir("web_ungraded_only");
        var ungradedReportsDir = Path.Combine(ungradedOnlyDir, "reports");
        Directory.CreateDirectory(ungradedReportsDir);

        await File.WriteAllTextAsync(Path.Combine(ungradedReportsDir, "run1.analysis.json"), """
        {
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_110000_002",
          "title": "Article Only",
          "startedAtUtc": "2026-11-29T09:00:00Z",
          "completedAtUtc": "2026-11-29T09:05:00Z",
          "totalDurationMs": 1000,
          "summary": { "totalSlides": 1, "gradedTotal": 0, "gradedCorrectFirstTry": 0, "gradedCorrectFinal": 0, "gradedAccuracyPercent": 0, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 1 },
          "slides": [],
          "weakItemIds": []
        }
        """);
        await File.WriteAllTextAsync(Path.Combine(ungradedReportsDir, "run2.analysis.json"), """
        {
          "schemaVersion": "1.0",
          "workspaceId": "Session_20261129_110000_002",
          "title": "Article Only",
          "startedAtUtc": "2026-11-29T10:00:00Z",
          "completedAtUtc": "2026-11-29T10:05:00Z",
          "totalDurationMs": 3000,
          "summary": { "totalSlides": 1, "gradedTotal": 0, "gradedCorrectFirstTry": 0, "gradedCorrectFinal": 0, "gradedAccuracyPercent": 0, "flashcardTotal": 0, "flashcardRatings": { "again": 0, "hard": 0, "good": 0, "easy": 0 }, "articleSlidesViewed": 1 },
          "slides": [],
          "weakItemIds": []
        }
        """);

        var ungradedRes = await analyze.HandleAsync(new AnalyzeWebAppQuery(ungradedOnlyDir, IncludeAllRuns: true));
        Assert.True(ungradedRes.IsSuccess, ungradedRes.Error?.Description);
        Assert.Contains("**Average Graded Accuracy:** N/A", ungradedRes.Value.MarkdownSummary);
    }

    [Fact]
    public async Task WebAppQuizBundle_RefreshPills_CoercesAnsweredToStrictBoolean()
    {
        using var sp = _fx.CreateProvider("appdata_quiz_pills");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();

        var specJson = """
        {
          "schemaVersion": "0.0",
          "title": "6-Question Pill Test",
          "components": [
            {
              "id": "quiz_bundle",
              "kind": "quiz",
              "title": "Quiz Bundle",
              "specs": [
                { "id": "s_1", "topic": "mcq", "data": { "text": "Q1?", "options": [{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}] } },
                { "id": "s_2", "topic": "mcq", "data": { "text": "Q2?", "options": [{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}] } },
                { "id": "s_3", "topic": "mcq", "data": { "text": "Q3?", "options": [{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}] } },
                { "id": "s_4", "topic": "mcq", "data": { "text": "Q4?", "options": [{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}] } },
                { "id": "s_5", "topic": "mcq", "data": { "text": "Q5?", "options": [{"text":"A","isCorrect":true},{"text":"B","isCorrect":false}] } },
                { "id": "s_6", "topic": "numeric", "data": { "prompt": "Q6?", "answer": 42, "tolerance": 5, "toleranceMode": "percent", "unit": "mL" } }
              ]
            }
          ]
        }
        """;
        var applied = await apply.HandleAsync(new ApplySpecCommand(null, specJson, _fx.WorkDir));
        Assert.True(applied.IsSuccess, applied.Error?.Description);

        var webOut = Path.Combine(_fx.TempRoot, "web_quiz_pills");
        var built = await build.HandleAsync(new BuildWebAppCommand(applied.Value.TargetId, webOut, StaticVerifyOnly: true));
        Assert.True(built.IsSuccess && built.Value.Verify?.Passed == true);

        var appJs = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        Assert.Matches(@"(?:Boolean|!!)\s*\(", appJs);
        Assert.Contains("refreshBottomQuestionStrip", appJs);
    }

    [Fact]
    public async Task LayoutSystem_SupportsAll19Specs_TwoTierInheritance_Persistence_And_MbypkgV2RoundTrip()
    {
        using var sp = _fx.CreateProvider();
        var setHandler = sp.GetRequiredService<SetLayoutPropertyHandler>();
        var getBounds = sp.GetRequiredService<GetLayoutBoundsHandler>();
        var resetHandler = sp.GetRequiredService<ResetLayoutProfileHandler>();
        var apply = sp.GetRequiredService<ApplySpecHandler>();
        var buildWebApp = sp.GetRequiredService<BuildWebAppHandler>();
        var exportPkg = sp.GetRequiredService<ExportPackageHandler>();
        var importPkg = sp.GetRequiredService<ImportPackageHandler>();

        Assert.Equal(18, LayoutBoundsCatalog.AllSpecTargets.Count);

        // Tier-1 base update propagates to uncustomized Tier-2 spec queries
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("article", "cardMaxWidthPx", "980"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("mcq", "cardPaddingPx", "40"))).IsSuccess);

        var diagramBounds = (await getBounds.HandleAsync(new GetLayoutBoundsQuery("diagram-explore"))).Value.Properties;
        Assert.Equal("980", diagramBounds.First(p => p.Property == "cardMaxWidthPx").CurrentValue);
        Assert.Equal("26", diagramBounds.First(p => p.Property == "hotspotPinSizePx").CurrentValue);

        var classifyBounds = (await getBounds.HandleAsync(new GetLayoutBoundsQuery("classify"))).Value.Properties;
        Assert.Equal("40", classifyBounds.First(p => p.Property == "cardPaddingPx").CurrentValue);
        Assert.Equal("2", classifyBounds.First(p => p.Property == "bucketColumns").CurrentValue);

        // Set all 8 new spec-specific properties
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("diagram-explore", "hotspotPinSizePx", "34"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("reveal", "revealStepGapPx", "22"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("link", "linkCardMaxWidthPx", "640"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("fill-blank", "blankInputMinWidthPx", "160"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("classify", "bucketColumns", "3"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("match", "matchGapPx", "18"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("numeric", "numericInputWidthPx", "240"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("case-study", "caseStemMaxHeightPx", "480"))).IsSuccess);

        // Verify default unbounded query returns global + base + all 19 specs
        var allSpecs = (await getBounds.HandleAsync(new GetLayoutBoundsQuery(null))).Value.Properties;
        Assert.Contains(allSpecs, p => p.TargetType == "global");
        foreach (var spec in LayoutBoundsCatalog.AllSpecTargets)
            Assert.Contains(allSpecs, p => p.TargetType == spec);

        // Export .mbypkg with --include-layout, build WebApp, reset DB, then import and verify per-spec overrides survive
        var ws = await apply.HandleAsync(new ApplySpecCommand(null, """{"schemaVersion":"0.0","title":"Spec Layout Pkg","components":[{"id":"art_sl","kind":"article","title":"Spec Layout Pkg","specs":[{"id":"s_txt","topic":"text","data":{"text":"Hello."}}]}]}""", _fx.WorkDir));
        Assert.True(ws.IsSuccess);
        var webOut = Path.Combine(_fx.TempRoot, "spec_layouts_web");
        var buildRes = await buildWebApp.HandleAsync(new BuildWebAppCommand(ws.Value.TargetId, webOut));
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Description);
        var appJs = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        Assert.Contains("\"hotspotPinSizePx\":\"34\"", appJs);
        Assert.Contains("\"revealStepGapPx\":\"22\"", appJs);
        Assert.Contains("\"linkCardMaxWidthPx\":\"640\"", appJs);
        Assert.Matches(@"applySlideLayoutVars\(\s*\w+\s*,\s*resolveSlideLayout\(\s*\w+\s*,\s*['""]article['""]\s*,\s*\w+\.kind\s*\)\s*\)", appJs);

        var pkgPath = Path.Combine(_fx.TempRoot, "spec_layouts.mbypkg");
        var expRes = await exportPkg.HandleAsync(new ExportPackageCommand(ws.Value.TargetId, pkgPath, "desktop", IncludeLayout: true));
        Assert.True(expRes.IsSuccess, expRes.Error?.Description);

        foreach (var t in LayoutBoundsCatalog.AllValidTargets)
            Assert.True((await resetHandler.HandleAsync(new ResetLayoutProfileCommand(t))).IsSuccess);

        Assert.Equal("2", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("classify"))).Value.Properties.First(p => p.Property == "bucketColumns").CurrentValue);

        var impRes = await importPkg.HandleAsync(new ImportPackageCommand(pkgPath, Path.Combine(_fx.TempRoot, "imported_spec_pkg"), PackageConflictPolicy.Overwrite));
        Assert.True(impRes.IsSuccess, impRes.Error?.Description);
        Assert.Equal("34", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("diagram-explore"))).Value.Properties.First(p => p.Property == "hotspotPinSizePx").CurrentValue);
        Assert.Equal("3", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("classify"))).Value.Properties.First(p => p.Property == "bucketColumns").CurrentValue);
        Assert.Equal("480", (await getBounds.HandleAsync(new GetLayoutBoundsQuery("case-study"))).Value.Properties.First(p => p.Property == "caseStemMaxHeightPx").CurrentValue);
    }

    [Fact]
    public async Task LayoutBoundsCatalog_And_WebApp_SupportBooleanAndColorProperties()
    {
        // Boolean validation & normalization
        var boolTrue = LayoutBoundsCatalog.ValidateAndResolve("mcq", "showTypeTab", "TRUE");
        Assert.True(boolTrue.IsSuccess);
        Assert.Equal(("showTypeTab", "true"), boolTrue.Value);

        var boolFalse = LayoutBoundsCatalog.ValidateAndResolve("table", "tableZebraStriping", " False ");
        Assert.True(boolFalse.IsSuccess);
        Assert.Equal(("tableZebraStriping", "false"), boolFalse.Value);

        Assert.Equal("Layout.OutOfBounds", LayoutBoundsCatalog.ValidateAndResolve("mcq", "showTypeTab", "yes").Error!.Code);

        // Color validation, normalization & CSS injection rejection
        var colorTheme = LayoutBoundsCatalog.ValidateAndResolve("mcq", "cardBgColor", "THEME");
        Assert.True(colorTheme.IsSuccess);
        Assert.Equal(("cardBgColor", "theme"), colorTheme.Value);

        var colorHex = LayoutBoundsCatalog.ValidateAndResolve("mcq", "promptTextColor", " #A1B2C3 ");
        Assert.True(colorHex.IsSuccess);
        Assert.Equal(("promptTextColor", "#a1b2c3"), colorHex.Value);

        Assert.Equal("Layout.OutOfBounds", LayoutBoundsCatalog.ValidateAndResolve("mcq", "cardBgColor", "#123").Error!.Code);
        Assert.Equal("Layout.OutOfBounds", LayoutBoundsCatalog.ValidateAndResolve("mcq", "cardBgColor", "red; background:url(x)").Error!.Code);
        Assert.Equal("Layout.OutOfBounds", LayoutBoundsCatalog.ValidateAndResolve("mcq", "cardBgColor", "#gggggg").Error!.Code);

        // GetLayoutBoundsHandler DTO formatting + WebApp parity
        using var sp = _fx.CreateProvider();
        var setHandler = sp.GetRequiredService<SetLayoutPropertyHandler>();
        var getBounds = sp.GetRequiredService<GetLayoutBoundsHandler>();
        var apply = sp.GetRequiredService<ApplySpecHandler>();
        var buildWebApp = sp.GetRequiredService<BuildWebAppHandler>();

        var mcqBounds = (await getBounds.HandleAsync(new GetLayoutBoundsQuery("mcq"))).Value.Properties;
        var showTabDto = mcqBounds.First(p => p.Property == "showTypeTab");
        Assert.Equal("boolean", showTabDto.ValueType);
        Assert.Equal("true | false", showTabDto.AllowedBounds);

        var cardBgDto = mcqBounds.First(p => p.Property == "cardBgColor");
        Assert.Equal("color", cardBgDto.ValueType);
        Assert.Equal("theme | #RRGGBB", cardBgDto.AllowedBounds);

        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("mcq", "promptTextColor", "#2563EB"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("mcq", "promptFontFamily", "serif"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("mcq", "cardBorderRadiusPx", "24"))).IsSuccess);
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("mcq", "showTypeTab", "false"))).IsSuccess);

        var ws = await apply.HandleAsync(new ApplySpecCommand(null,
            """{"schemaVersion":"0.0","title":"Custom Style MCQ","components":[{"id":"q_csm","kind":"quiz","title":"Custom Style MCQ","specs":[{"id":"s_mcq","topic":"mcq","data":{"text":"1 + 1 = ?","options":[{"text":"2","isCorrect":true},{"text":"3","isCorrect":false}]}}]}]}""", _fx.WorkDir));
        Assert.True(ws.IsSuccess);
        var webOut = Path.Combine(_fx.TempRoot, "custom_style_web");
        var built = await buildWebApp.HandleAsync(new BuildWebAppCommand(ws.Value.TargetId, webOut, StaticVerifyOnly: true));
        Assert.True(built.IsSuccess && built.Value.Verify?.Passed == true);

        var appJs = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        Assert.Contains("\"promptTextColor\":\"#2563eb\"", appJs);
        Assert.Contains("\"promptFontFamily\":\"serif\"", appJs);
        Assert.Contains("\"cardBorderRadiusPx\":\"24\"", appJs);
        Assert.Contains("\"showTypeTab\":\"false\"", appJs);
    }

    [Fact]
    public async Task SessionCanvasPageBuilder_RendersFilledAndEmptySpecsWithThemeAndHitTargets()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var createSession = scope.ServiceProvider.GetRequiredService<CreateManagedSessionHandler>();
        var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
        var canvasHandler = scope.ServiceProvider.GetRequiredService<GetSessionCanvasHtmlHandler>();

        var created = (await createSession.HandleAsync(new CreateManagedSessionCommand(
            Title: "Renal Canvas",
            Subject: "Physiology",
            Topic: "Renal"))).Value;

        var addComp = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddComponent(ComponentKind.Article, "Renal Physiology"),
            SessionId: created.SessionId));
        Assert.True(addComp.IsSuccess);
        var compId = addComp.Value.TargetComponentId!;

        var addFilled = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "text"),
            SessionId: created.SessionId));
        Assert.True(addFilled.IsSuccess);
        var filledSpecId = addFilled.Value.TargetSpecId!;

        var setFilled = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.SetSpecContent(
                compId,
                filledSpecId,
                SpecContentMode.Data,
                Data: JsonSerializer.SerializeToElement(new { text = "## Glomerular Filtration\n\nPlasma is filtered across the glomerular capillary wall." })),
            SessionId: created.SessionId));
        Assert.True(setFilled.IsSuccess);

        var addEmpty = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
            new SessionMutation.AddSpec(compId, "callout"),
            SessionId: created.SessionId));
        Assert.True(addEmpty.IsSuccess);

        var res = await canvasHandler.HandleAsync(new GetSessionCanvasHtmlQuery(
            SessionId: created.SessionId,
            ComponentId: compId,
            AppTheme: "dark"));
        Assert.True(res.IsSuccess);
        Assert.Equal(compId, res.Value.ActiveComponentId);
        Assert.Contains("data-app-theme=\"dark\"", res.Value.Html);
        Assert.Contains($"\"specId\":\"{filledSpecId}\"", res.Value.Html);
        Assert.Contains("dataset.canvasSpecId", res.Value.Html);
        Assert.Contains("Glomerular Filtration", res.Value.Html);
        Assert.Contains("cv-empty-placeholder", res.Value.Html);
        Assert.Contains("+ Starter", res.Value.Html);
        // Tree-shaking: simple text article does not inject unrelated quiz modules
        Assert.DoesNotContain("MBY.questions.diff", res.Value.Html);
        Assert.DoesNotContain("MBY.questions.mechanism", res.Value.Html);
    }

    [Fact]
    public async Task WebAppGenerator_PreservesTier2ArticleOverrides_And_PrunesEmptyNestedAssetSubdirs()
    {
        using var sp = _fx.CreateProvider();
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>();

        var srcDir = _fx.SubDir("nested_src");
        var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(Path.Combine(srcDir, "fig1.png"), pngBytes);

        var appliedRes = await apply.HandleAsync(new ApplySpecCommand(
            null,
            """{"schemaVersion":"0.0","title":"Tier2 Article Override","components":[{"id":"art_t2","kind":"article","title":"Tier2 Article Override","specs":[{"id":"s_img","topic":"image","data":{"imagePath":"fig1.png","alt":"Figure"}}]}]}""",
            WorkingDirectory: _fx.WorkDir,
            AssetBaseDirectoryOverride: srcDir));
        Assert.True(appliedRes.IsSuccess, appliedRes.Error?.Description);
        var applied = appliedRes.Value;

        var sessionCtx = await repo.FindSessionAsync(applied.TargetId);
        Assert.NotNull(sessionCtx);
        var artComp = sessionCtx!.Session.Components[0];
        Assert.True(artComp.SetLayoutOverride("hotspotPinSizePx", "34", Meloberry.Domain.Layouts.LayoutBoundsCatalog.EntityOverrideValidator).IsSuccess);

        // Also seed a nested assets/ch1/fig_nested.png inside the workspace storage to verify nested subpath preservation
        var nestedStorageDir = Path.Combine(sessionCtx.StorageDirectory, "assets", "ch1");
        Directory.CreateDirectory(nestedStorageDir);
        await File.WriteAllBytesAsync(Path.Combine(nestedStorageDir, "fig_nested.png"), pngBytes);
        Assert.True(artComp.AddImageBlock("ArtComp_nested_1", "assets/ch1/fig_nested.png", caption: "Nested", alt: "Nested").IsSuccess);

        await repo.SaveSessionAsync(sessionCtx.Session);

        var outWeb = Path.Combine(_fx.TempRoot, "web_tier2_art");
        var buildRes1 = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, outWeb, StaticVerifyOnly: true));
        Assert.True(buildRes1.IsSuccess, buildRes1.Error?.Description);

        var appJs = await File.ReadAllTextAsync(Path.Combine(outWeb, "app.js"));
        Assert.Contains("\"hotspotPinSizePx\":\"34\"", appJs);
        Assert.True(File.Exists(Path.Combine(outWeb, "assets", "ch1", "fig_nested.png")));

        // Seed an unreferenced nested folder and verify rebuild removes empty nested asset subdirectories
        var staleSubdir = Path.Combine(outWeb, "assets", "stale_dir");
        Directory.CreateDirectory(staleSubdir);
        await File.WriteAllBytesAsync(Path.Combine(staleSubdir, "old.png"), pngBytes);

        var buildRes2 = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, outWeb, StaticVerifyOnly: true));
        Assert.True(buildRes2.IsSuccess, buildRes2.Error?.Description);
        Assert.False(Directory.Exists(staleSubdir));
    }

    [Fact]
    public async Task WebAppGenerator_SingleFilePortableHtml_InlinesAssetsKatexCssJs_AndPassesStaticAndCdpVerification()
    {
        using var sp = _fx.CreateProvider("appdata_single_file");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();
        var verifier = scope.ServiceProvider.GetRequiredService<IHeadlessWebAppVerifier>();

        var srcDir = _fx.SubDir("sf_src");
        await TestAssets.WritePngAsync(Path.Combine(srcDir, "chart.png"));
        var irPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Single File Study Pack",
              "description": "Portable math and diagram study sheet",
              "components": [
                {
                  "id": "art_sf",
                  "kind": "article",
                  "title": "Thermodynamics",
                  "specs": [
                    { "id": "txt_sf", "topic": "text", "data": { "text": "Gibbs free energy: $\\Delta G = \\Delta H - T\\Delta S$." } },
                    { "id": "img_sf", "topic": "image", "data": { "imagePath": "chart.png", "caption": "Reaction coordinate" } },
                    { "id": "rev_sf", "topic": "reveal", "data": { "title": "Steps", "steps": [{ "heading": "Step 1", "body": "Enthalpy change" }, { "heading": "Step 2", "body": "Entropy term" }] } }
                  ]
                },
                {
                  "id": "quiz_sf",
                  "kind": "quiz",
                  "title": "Quick Check",
                  "specs": [
                    { "id": "mcq_sf", "topic": "mcq", "data": { "text": "Spontaneous when $\\Delta G$ is?", "options": [{ "text": "Negative", "isCorrect": true }, { "text": "Positive", "isCorrect": false }], "explanation": "$\\Delta G < 0$ is exergonic." } }
                  ]
                }
              ]
            }
            """);

        var applied = (await apply.HandleAsync(new ApplySpecCommand(irPath, WorkingDirectory: _fx.WorkDir))).Value;
        var outHtml = Path.Combine(_fx.TempRoot, "portable_study.html");
        var built = await build.HandleAsync(new BuildWebAppCommand(applied.TargetId, outHtml, StaticVerifyOnly: true, SingleFile: true));
        Assert.True(built.IsSuccess, built.Error?.Description);
        Assert.True(built.Value.SingleFile);
        Assert.Equal(outHtml, built.Value.IndexHtmlPath);
        Assert.True(File.Exists(outHtml));
        Assert.True(built.Value.Verify?.Passed == true);

        // No external sidecar files next to single-file HTML
        Assert.False(File.Exists(Path.Combine(_fx.TempRoot, "styles.css")));
        Assert.False(File.Exists(Path.Combine(_fx.TempRoot, "app.js")));
        Assert.False(Directory.Exists(Path.Combine(_fx.TempRoot, "katex")));

        var html = await File.ReadAllTextAsync(outHtml);
        Assert.Contains("data:image/png;base64,", html);
        Assert.Contains("data:font/woff2;base64,", html);
        Assert.Contains("mby_reader_prefs_v1", html);
        Assert.Contains("mby_progress_v1:", html);
        Assert.Contains("data-print-mode=\"worksheet\"", html);
        Assert.Contains("data-print-mode=\"answer-key\"", html);
        Assert.DoesNotContain("href=\"styles.css\"", html);
        Assert.DoesNotContain("src=\"app.js\"", html);

        // Exercise full headless CDP check if Edge/Chrome is installed on this host
        var cdpRes = await verifier.VerifyAsync(outHtml, staticOnly: false, timeoutSeconds: 45);
        if (cdpRes.IsSuccess)
        {
            Assert.True(cdpRes.Value.Passed,
                $"Single-file CDP failed: console=[{string.Join("; ", cdpRes.Value.ConsoleErrors)}], broken=[{string.Join("; ", cdpRes.Value.BrokenAssets)}], overflow=[{string.Join("; ", cdpRes.Value.OverflowIssues)}], katex=[{string.Join("; ", cdpRes.Value.KatexErrors)}]");
        }
        else
        {
            Assert.Equal("Verify.BrowserNotFound", cdpRes.Error!.Code);
        }
    }

    [Fact]
    public async Task SparseLayoutProfiles_Tier1ChangesCascadeToCustomizedTier2_AndEmptyResetDeletesRow()
    {
        using var sp = _fx.CreateProvider("appdata_sparse_layout");
        var setHandler = sp.GetRequiredService<SetLayoutPropertyHandler>();
        var getBounds = sp.GetRequiredService<GetLayoutBoundsHandler>();
        var resetHandler = sp.GetRequiredService<ResetLayoutProfileHandler>();
        var repo = sp.GetRequiredService<ILayoutRepository>();

        // 1. Customize an unrelated property on Tier-2 (callout)
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("callout", "cardMaxWidthPx", "820"))).IsSuccess);

        var afterTier2Set = await repo.GetAllProfilesAsync();
        Assert.True(afterTier2Set.TryGetValue("callout", out var calloutProfile));
        Assert.Single(calloutProfile.ExplicitOverrides);
        Assert.Equal("820", calloutProfile.ExplicitOverrides["cardMaxWidthPx"]);

        // 2. Update Tier-1 (article) blockSpacingPx — must still cascade into customized Tier-2 (callout)
        Assert.True((await setHandler.HandleAsync(new SetLayoutPropertyCommand("article", "blockSpacingPx", "36"))).IsSuccess);

        var calloutBounds = (await getBounds.HandleAsync(new GetLayoutBoundsQuery("callout"))).Value.Properties;
        Assert.Equal("820", calloutBounds.First(p => p.Property == "cardMaxWidthPx").CurrentValue);
        Assert.Equal("36", calloutBounds.First(p => p.Property == "blockSpacingPx").CurrentValue);

        // 3. Partial reset of callout explicit override clears its persisted row and restores full inheritance
        var resetRes = await resetHandler.HandleAsync(new ResetLayoutProfileCommand("callout", ["cardMaxWidthPx"]));
        Assert.True(resetRes.IsSuccess, resetRes.Error?.Description);
        Assert.Empty(resetRes.Value.ExplicitOverrides);

        var afterReset = await repo.GetAllProfilesAsync();
        Assert.False(afterReset.ContainsKey("callout"));
        var calloutAfterReset = (await getBounds.HandleAsync(new GetLayoutBoundsQuery("callout"))).Value.Properties;
        Assert.Equal("36", calloutAfterReset.First(p => p.Property == "blockSpacingPx").CurrentValue);
    }

    [Fact]
    public async Task WebAppGenerator_StandaloneMcqWithShuffleOptions_BundlesShuffleArrayHelper()
    {
        using var sp = _fx.CreateProvider("appdata_mcq_shuffle_only");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();

        // Standalone MCQ with shuffleOptions=true (no DnD specs) must still bundle MBY.helpers.shuffleArray implementation
        var mcqApplied = (await apply.HandleAsync(new ApplySpecCommand(null, """
            {
              "schemaVersion": "0.0",
              "title": "Shuffle MCQ Only",
              "components": [
                {
                  "id": "quiz_shuf",
                  "kind": "quiz",
                  "title": "Shuffled MCQ",
                  "specs": [
                    {
                      "id": "mcq_shuf_1",
                      "topic": "mcq",
                      "data": {
                        "text": "Pick the correct chamber.",
                        "shuffleOptions": true,
                        "options": [
                          { "text": "Left ventricle", "isCorrect": true },
                          { "text": "Right atrium", "isCorrect": false },
                          { "text": "Left atrium", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """, _fx.WorkDir))).Value;

        var mcqOut = Path.Combine(_fx.TempRoot, "web_mcq_shuffle_only");
        var mcqBuilt = await build.HandleAsync(new BuildWebAppCommand(mcqApplied.TargetId, mcqOut, StaticVerifyOnly: true));
        Assert.True(mcqBuilt.IsSuccess, mcqBuilt.Error?.Description);
        var allMcqJs = string.Join("\n", Directory.GetFiles(mcqOut, "*.js", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("MBY.helpers.shuffleArray =", allMcqJs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebAppGenerator_StandaloneCaseStudy_BundlesQuizTrackScreenCss()
    {
        using var sp = _fx.CreateProvider("appdata_case_only_css");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();

        // Standalone caseStudy (no separate quiz bundle) must still bundle screen layout CSS for .mby-quiz-viewport / .mby-quiz-track
        var caseApplied = (await apply.HandleAsync(new ApplySpecCommand(null, """
            {
              "schemaVersion": "0.0",
              "title": "Standalone Case Study",
              "components": [
                {
                  "id": "case_only",
                  "kind": "caseStudy",
                  "title": "Vignette",
                  "specs": [
                    { "id": "cv_1", "topic": "text", "data": { "text": "Patient presents with chest pain." } },
                    {
                      "id": "cq_1",
                      "topic": "mcq",
                      "data": {
                        "text": "Next best step?",
                        "options": [
                          { "text": "12-lead ECG", "isCorrect": true },
                          { "text": "MRI knee", "isCorrect": false }
                        ]
                      }
                    }
                  ]
                }
              ]
            }
            """, _fx.WorkDir))).Value;

        var caseOut = Path.Combine(_fx.TempRoot, "web_case_only_css");
        var caseBuilt = await build.HandleAsync(new BuildWebAppCommand(caseApplied.TargetId, caseOut, StaticVerifyOnly: true));
        Assert.True(caseBuilt.IsSuccess, caseBuilt.Error?.Description);
        var allCaseCss = string.Join("\n", Directory.GetFiles(caseOut, "*.css", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains(".mby-quiz-viewport { width: 100%; height: 100%;", allCaseCss, StringComparison.Ordinal);
        Assert.Contains(".mby-quiz-track { display: flex;", allCaseCss, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebAppGenerator_DiffWithMathOnlyInDistractors_BundlesKatex()
    {
        using var sp = _fx.CreateProvider("appdata_diff_dist_math");
        using var scope = sp.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<ApplySpecHandler>();
        var build = scope.ServiceProvider.GetRequiredService<BuildWebAppHandler>();

        // Diff question with LaTeX ONLY inside distractors must bundle KaTeX
        var diffApplied = (await apply.HandleAsync(new ApplySpecCommand(null, """
            {
              "schemaVersion": "0.0",
              "title": "Diff Distractor Math",
              "components": [
                {
                  "id": "quiz_diff_math",
                  "kind": "quiz",
                  "title": "Diff",
                  "specs": [
                    {
                      "id": "diff_m1",
                      "topic": "diff",
                      "data": {
                        "mode": "fill",
                        "bank": true,
                        "title": "Compare Reactions",
                        "headers": ["Feature", "Exergonic", "Endergonic"],
                        "rows": [
                          ["Spontaneity", "{{Spontaneous}}", "{{Non-spontaneous}}"]
                        ],
                        "distractors": ["$\\Delta G = 0$"]
                      }
                    }
                  ]
                }
              ]
            }
            """, _fx.WorkDir))).Value;

        var diffOut = Path.Combine(_fx.TempRoot, "web_diff_distractor_math");
        var diffBuilt = await build.HandleAsync(new BuildWebAppCommand(diffApplied.TargetId, diffOut, StaticVerifyOnly: true));
        Assert.True(diffBuilt.IsSuccess, diffBuilt.Error?.Description);
        Assert.True(
            File.Exists(Path.Combine(diffOut, "katex", "katex.min.js")),
            "KaTeX must be bundled when math appears exclusively inside diff distractors.");
    }
}
