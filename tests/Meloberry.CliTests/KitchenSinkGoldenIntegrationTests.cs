using System.Text.Json;
using System.Text.RegularExpressions;
using Meloberry.Application.Analytics;
using Meloberry.Application.ContentSpecs;
using Meloberry.Application.Kernel;
using Meloberry.Application.Layouts;
using Meloberry.Application.Orchestration;
using Meloberry.Application.Verification;
using Meloberry.Application.WebApp;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.Kernel;
using Meloberry.Domain.Layouts;
using Meloberry.Infrastructure.Layouts;
using Meloberry.Infrastructure.WebApp;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed partial class KitchenSinkGoldenIntegrationTests : IDisposable
{
    [GeneratedRegex(@"""generatedAtUtc"":""[^""]+""", RegexOptions.Compiled)]
    private static partial Regex GeneratedAtUtcRegex();

    private readonly WorkspaceTestFixture _fx = new("mby_kitchen_sink_golden");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task KitchenSink_All19Specs_BuildVerifyPackageRoundTrip_And_UiBuilders_HoldGoldenInvariants()
    {
        var ws = _fx.SubDir("kitchen_ws");
        await SeedKitchenSinkWorkspaceAsync(ws);

        // 1. Validate & save declarative session.json covering all 18 content specs (7 article + 11 quiz) + caseStudy component + KaTeX + hover links + images
        var manifestPath = Path.Combine(ws, "session.json");
        var readyC = new TestConsole();
        var readyExit = await CliApplicationRunner.ExecuteAsync(
            ["check", manifestPath, "--readiness", "--json"],
            readyC, _fx.AppDataDir);
        Assert.True(readyExit == ExitCodes.Success, $"check --readiness failed: {readyC.StandardOutput}\n{readyC.StandardError}");
        using (var readyDoc = JsonDocument.Parse(readyC.StandardOutput))
        {
            var data = readyDoc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("isReady").GetBoolean());
            Assert.Equal(22, data.GetProperty("totalSpecs").GetInt32());
            Assert.Equal(22, data.GetProperty("filledSpecs").GetInt32());
            Assert.Equal(0, data.GetProperty("invalidSpecs").GetInt32());
        }

        var lintC = new TestConsole();
        var lintExit = await CliApplicationRunner.ExecuteAsync(
            ["check", manifestPath, "--json"],
            lintC, _fx.AppDataDir);
        Assert.True(lintExit == ExitCodes.Success, $"check failed: {lintC.StandardOutput}\n{lintC.StandardError}");

        var saveC = new TestConsole();
        var saveExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "save", manifestPath, "--json"],
            saveC, _fx.AppDataDir);
        Assert.True(saveExit == ExitCodes.Success, $"session save failed ({saveExit}): {saveC.StandardOutput}\n{saveC.StandardError}");
        var sessionId = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;
        Assert.StartsWith("Session_", sessionId, StringComparison.Ordinal);

        // 2. Build WebApp with --all-themes --verify --static-only
        var webOut1 = Path.Combine(_fx.TempRoot, "dist_web_1");
        var build1C = new TestConsole();
        var build1Exit = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionId, "-o", webOut1, "--all-themes", "--verify", "--static-only", "--json"],
            build1C, _fx.AppDataDir);
        Assert.True(build1Exit == ExitCodes.Success, $"build 1 failed ({build1Exit}): {build1C.StandardOutput}\n{build1C.StandardError}");
        using (var build1Doc = JsonDocument.Parse(build1C.StandardOutput))
        {
            Assert.True(build1Doc.RootElement.GetProperty("data").GetProperty("verify").GetProperty("passed").GetBoolean());
        }

        var workspaceStorageDir = Path.Combine(_fx.AppDataDir, "sessions", sessionId);
        Assert.True(Directory.Exists(workspaceStorageDir));

        // 3. Verify mby build directly against persisted managed session produces deterministic golden output
        var webOut2 = Path.Combine(_fx.TempRoot, "dist_web_2");
        var buildC = new TestConsole();
        var buildExit = await CliApplicationRunner.ExecuteAsync(
            ["build", sessionId, "-o", webOut2, "--all-themes", "--verify", "--static-only", "--json"],
            buildC, _fx.AppDataDir);
        Assert.True(buildExit == ExitCodes.Success, $"mby build failed ({buildExit}): {buildC.StandardOutput}\n{buildC.StandardError}");

        await AssertWebAppGoldenStructureAndDeterminismAsync(webOut1, webOut2);

        // 4. Optional headless CDP browser oracle (runs whenever Edge/Chrome is installed; gracefully skips ONLY if browser binary is absent)
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var verifier = scope.ServiceProvider.GetRequiredService<IHeadlessWebAppVerifier>();
            var cdpRes = await verifier.VerifyAsync(webOut1, staticOnly: false, timeoutSeconds: 45);
            if (!cdpRes.IsSuccess)
            {
                Assert.Equal("Verify.BrowserNotFound", cdpRes.Error!.Code);
            }
            else
            {
                var rep = cdpRes.Value;
                Assert.True(rep.Passed,
                    $"Headless CDP verification failed. ConsoleErrors=[{string.Join("; ", rep.ConsoleErrors)}], " +
                    $"BrokenAssets=[{string.Join("; ", rep.BrokenAssets)}], " +
                    $"OverflowIssues=[{string.Join("; ", rep.OverflowIssues)}], " +
                    $"KatexErrors=[{string.Join("; ", rep.KatexErrors)}]");
                Assert.Empty(rep.ConsoleErrors);
                Assert.Empty(rep.BrokenAssets);
                Assert.Empty(rep.KatexErrors);
                Assert.True(rep.SlidesChecked >= 2);
                Assert.True(rep.ImagesChecked >= 1);
            }
        }

        // 5. .mbypkg export -> import -> Markdown projection round-trip
        var pkgPath = Path.Combine(_fx.TempRoot, "kitchen_sink.mbypkg");
        var importDest = _fx.SubDir("imported_pkg");

        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var setLayout = scope.ServiceProvider.GetRequiredService<SetLayoutPropertyHandler>();
            Assert.True((await setLayout.HandleAsync(new SetLayoutPropertyCommand("mcq", "optionColumns", "2"))).IsSuccess);
        }

        using (_fx.PushCwd(ws))
        {
            var expC = new TestConsole();
            var expExit = await CliApplicationRunner.ExecuteAsync(
                ["pkg", "export", sessionId, "--platform", "desktop", "-o", pkgPath, "--include-layout", "--json"],
                expC, _fx.AppDataDir);
            Assert.True(expExit == ExitCodes.Success, $"pkg export failed ({expExit}): {expC.StandardOutput}\n{expC.StandardError}");
            Assert.True(File.Exists(pkgPath));

            var impC = new TestConsole();
            var impExit = await CliApplicationRunner.ExecuteAsync(
                ["pkg", "import", pkgPath, importDest, "--copy", "--json"],
                impC, _fx.AppDataDir);
            Assert.True(impExit == ExitCodes.Success, $"pkg import failed ({impExit}): {impC.StandardOutput}\n{impC.StandardError}");

            string importedId;
            using (var impDoc = JsonDocument.Parse(impC.StandardOutput))
            {
                var data = impDoc.RootElement.GetProperty("data");
                importedId = data.GetProperty("importedId").GetString()!;
                Assert.True(data.GetProperty("includedLayout").GetBoolean());
            }

            // Project imported workspace to canonical JSON Session IR and verify round-trip parseability
            using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
            using var scope = sp.CreateScope();
            var resolver = scope.ServiceProvider.GetRequiredService<EntityAddressResolver>();
            var irLoader = scope.ServiceProvider.GetRequiredService<ISessionIrLoader>();

            var importedStorageDir = Path.Combine(importDest, importedId);
            var resolvedRes = await resolver.ResolveAsync(importedStorageDir);
            Assert.True(resolvedRes.IsSuccess, resolvedRes.Error?.Description);
            Assert.NotNull(resolvedRes.Value.Session);

            var projectedJson = WorkspaceIrProjector.ProjectSessionToIrJson(resolvedRes.Value.Session!);
            Assert.Contains("vwf_card", projectedJson, StringComparison.Ordinal);

            var irRoundTripDir = _fx.SubDir("ir_roundtrip");
            var irPath = Path.Combine(irRoundTripDir, "session.json");
            await File.WriteAllTextAsync(irPath, projectedJson);

            var reloadedRes = await irLoader.LoadFileAsync(irPath);
            Assert.True(reloadedRes.IsSuccess, $"JSON Session IR round-trip reload failed: {string.Join("; ", reloadedRes.Issues.Select(i => $"{i.Path}: {i.Message}"))}");
            Assert.NotNull(reloadedRes.Spec?.Components);
            Assert.Equal(3, reloadedRes.Spec!.Components!.Count);
            Assert.Equal(6, reloadedRes.Spec.Components[0].Blocks!.Count);
            Assert.Single(reloadedRes.Spec.Components[0].Links!);
            Assert.Equal(11, reloadedRes.Spec.Components[1].Questions!.Count);
        }

        // 6. Smoke-check LayoutEditorPageBuilder (HTTP + HostBridge) and DraftCanvasPageBuilder (all 7 blocks + all 12 quiz specs)
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var meta = scope.ServiceProvider.GetRequiredService<IHostMetadataProvider>().GetMetadata();
            var layoutEditor = scope.ServiceProvider.GetRequiredService<ILayoutEditorPageBuilder>();

            var httpHtml = layoutEditor.BuildHtml("relabel", meta, "golden-csrf", LayoutEditorTransportMode.Http, "berry");
            Assert.Contains("Meloberry Layout Editor", httpHtml);
            Assert.Contains("golden-csrf", httpHtml);
            foreach (var target in LayoutBoundsCatalog.AllSpecTargets)
                Assert.Matches($@"\bid\s*:\s*['""]{System.Text.RegularExpressions.Regex.Escape(target)}['""]", httpHtml);

            var bridgeHtml = layoutEditor.BuildHtml("mcq", meta, null, LayoutEditorTransportMode.HostBridge, "dark");
            Assert.Contains("mby-layout-dirty", bridgeHtml);
            Assert.Contains("data-app-theme=\"dark\"", bridgeHtml);

            var getEditor = await scope.ServiceProvider.GetRequiredService<GetSessionEditorHandler>().HandleAsync(new GetSessionEditorQuery(SessionId: sessionId));
            Assert.True(getEditor.IsSuccess, getEditor.Error?.Description);
            var artComp = getEditor.Value.Session.Components!.Single(c => c.Kind == ComponentKind.Article);
            var quizComp = getEditor.Value.Session.Components!.Single(c => c.Kind == ComponentKind.Quiz);

            var canvasHandler = scope.ServiceProvider.GetRequiredService<GetSessionCanvasHtmlHandler>();
            var artCanvas = await canvasHandler.HandleAsync(new GetSessionCanvasHtmlQuery(SessionId: sessionId, ComponentId: artComp.Id, AppTheme: "paper"));
            Assert.True(artCanvas.IsSuccess, artCanvas.Error?.Description);
            Assert.Contains("data-app-theme=\"paper\"", artCanvas.Value.Html);
            Assert.Contains("vwf_card", artCanvas.Value.Html);
            Assert.Contains("data-canvas-spec-id", artCanvas.Value.Html);

            Assert.Equal(11, quizComp.OrderedItems!.Count);

            foreach (var qSpec in quizComp.OrderedItems)
            {
                var qCanvas = await canvasHandler.HandleAsync(new GetSessionCanvasHtmlQuery(SessionId: sessionId, ComponentId: quizComp.Id, QuestionSpecId: qSpec.Id, AppTheme: "berry"));
                Assert.True(qCanvas.IsSuccess, $"Canvas build failed for quiz spec '{qSpec.Id}' ({qSpec.Topic}): {qCanvas.Error?.Description}");
                Assert.Contains($"\"specId\":\"{qSpec.Id}\"", qCanvas.Value.Html);
            }
        }
    }

    private static async Task AssertWebAppGoldenStructureAndDeterminismAsync(string webOut1, string webOut2)
    {
        var files1 = Directory.EnumerateFiles(webOut1, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(webOut1, p).Replace('\\', '/'))
            .Where(p => !p.StartsWith("reports/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        var files2 = Directory.EnumerateFiles(webOut2, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(webOut2, p).Replace('\\', '/'))
            .Where(p => !p.StartsWith("reports/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(files1, files2);

        // Core emitted files
        Assert.Contains("index.html", files1);
        Assert.Contains("styles.css", files1);
        Assert.Contains("app.js", files1);
        Assert.Contains("katex/katex.min.js", files1);
        Assert.Contains("katex/katex.min.css", files1);

        // Every content spec & auxiliary runtime component should be emitted for the kitchen-sink deck
        var expectedComponentAssets = new[]
        {
            "components/auxiliary/media-zoom.css",
            "components/auxiliary/media-zoom.js",
            "components/auxiliary/links.css",
            "components/auxiliary/links.js",
            "components/auxiliary/quiz-bundle.css",
            "components/auxiliary/quiz-bundle.js",
            "components/auxiliary/graded-core.css",
            "components/auxiliary/graded-core.js",
            "components/auxiliary/rating-row.css",
            "components/auxiliary/dnd-shuffle.css",
            "components/auxiliary/dnd-shuffle.js",
            "components/blocks/article.css",
            "components/blocks/callout.css",
            "components/blocks/callout.js",
            "components/blocks/table.css",
            "components/blocks/table.js",
            "components/blocks/diagram-explore.css",
            "components/blocks/diagram-explore.js",
            "components/blocks/reveal.css",
            "components/blocks/reveal.js",
            "components/questions/choice-grid.css",
            "components/questions/mcq.js",
            "components/questions/assertion-reason.css",
            "components/questions/assertion-reason.js",
            "components/questions/flashcard.css",
            "components/questions/flashcard.js",
            "components/questions/numeric.css",
            "components/questions/numeric.js",
            "components/questions/recall-utils.js",
            "components/questions/blank-input.css",
            "components/questions/no-error.css",
            "components/questions/fill-blank.css",
            "components/questions/fill-blank.js",
            "components/questions/spot-error.css",
            "components/questions/spot-error.js",
            "components/questions/diff.css",
            "components/questions/diff.js",
            "components/questions/relabel.css",
            "components/questions/relabel.js",
            "components/questions/mechanism.css",
            "components/questions/mechanism.js",
            "components/questions/classify.css",
            "components/questions/classify.js",
            "components/questions/match.css",
            "components/questions/match.js",
            "components/questions/case.css",
            "components/questions/case.js"
        };

        foreach (var compAsset in expectedComponentAssets)
        {
            Assert.Contains(compAsset, files1);
            var full1 = Path.Combine(webOut1, compAsset.Replace('/', Path.DirectorySeparatorChar));
            var full2 = Path.Combine(webOut2, compAsset.Replace('/', Path.DirectorySeparatorChar));
            var text1 = await File.ReadAllTextAsync(full1);
            var text2 = await File.ReadAllTextAsync(full2);
            Assert.False(string.IsNullOrWhiteSpace(text1), $"Component asset '{compAsset}' was empty.");
            Assert.Equal(text1, text2);
        }

        // All 4 themes must be present in styles.css and identical across deterministic rebuilds
        var styles1 = await File.ReadAllTextAsync(Path.Combine(webOut1, "styles.css"));
        var styles2 = await File.ReadAllTextAsync(Path.Combine(webOut2, "styles.css"));
        Assert.Equal(styles1, styles2);
        Assert.Contains(":root", styles1);
        Assert.Contains("html[data-theme=\"light\"]", styles1);
        Assert.Contains("html[data-theme=\"dark\"]", styles1);
        Assert.Contains("html[data-theme=\"paper\"]", styles1);

        var index1 = await File.ReadAllTextAsync(Path.Combine(webOut1, "index.html"));
        var index2 = await File.ReadAllTextAsync(Path.Combine(webOut2, "index.html"));
        Assert.Equal(index1, index2);
        Assert.Contains("katex/katex.min.css", index1);
        Assert.Contains("app.js", index1);

        var appJs1 = await File.ReadAllTextAsync(Path.Combine(webOut1, "app.js"));
        var appJs2 = await File.ReadAllTextAsync(Path.Combine(webOut2, "app.js"));
        Assert.Equal(
            GeneratedAtUtcRegex().Replace(appJs1, "\"generatedAtUtc\":\"<ts>\""),
            GeneratedAtUtcRegex().Replace(appJs2, "\"generatedAtUtc\":\"<ts>\""));
        Assert.Contains("vwf_card", appJs1);
        Assert.Contains("mby-theme-override", appJs1);
    }

    private static async Task SeedKitchenSinkWorkspaceAsync(string ws)
    {
        var assetsDir = Path.Combine(ws, "assets");
        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(contentDir);

        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "fig_hemo.png"));

        // Plain Markdown prose bodyFile for the text block
        await File.WriteAllTextAsync(Path.Combine(contentDir, "art_text.md"),
            """
            ## Primary Hemostasis

            Platelet adhesion depends on [vWF](mby://card/vwf_card) and shear force $\tau = \mu \frac{du}{dy}$.

            $$
            CO = HR \times SV
            $$
            """);

        var sessionJson = """
            {
              "schemaVersion": "0.0",
              "title": "Kitchen Sink All 19 Specs",
              "description": "Golden verification fixture covering all 7 article blocks and all 12 quiz question types.",
              "components": [
                {
                  "kind": "article",
                  "id": "art_ks",
                  "title": "All 7 Article Specs",
                  "specs": [
                    { "id": "ks_text", "topic": "text", "bodyFile": "content/art_text.md" },
                    {
                      "id": "ks_image",
                      "topic": "image",
                      "data": { "imagePath": "assets/fig_hemo.png", "caption": "Hemostasis Fig", "alt": "Hemostasis diagram" }
                    },
                    {
                      "id": "ks_callout",
                      "topic": "callout",
                      "data": {
                        "tone": "clinical",
                        "title": "Clinical Pearl",
                        "text": "Bernard-Soulier syndrome lacks **GpIb**, impairing adhesion to vWF."
                      }
                    },
                    {
                      "id": "ks_table",
                      "topic": "table",
                      "data": {
                        "title": "Platelet Receptors",
                        "stickyFirstCol": true,
                        "hideableCols": [2],
                        "headers": ["Receptor", "Ligand"],
                        "alignments": ["left", "left"],
                        "rows": [["GpIb", "vWF"], ["GpIIb/IIIa", "Fibrinogen"]],
                        "footnote": "Key receptors in primary hemostasis."
                      }
                    },
                    {
                      "id": "ks_diag",
                      "topic": "diagram-explore",
                      "data": {
                        "imagePath": "assets/fig_hemo.png",
                        "title": "Platelet Diagram",
                        "caption": "Endothelial interface",
                        "alt": "Hemostasis diagram",
                        "hotspots": [
                          { "label": "GpIb", "rect": [0.1, 0.1, 0.25, 0.25], "note": "Binds von Willebrand factor on exposed collagen." },
                          { "label": "GpIIb/IIIa", "rect": [0.55, 0.45, 0.3, 0.25], "note": "Cross-links adjacent platelets via fibrinogen." }
                        ]
                      }
                    },
                    {
                      "id": "ks_reveal",
                      "topic": "reveal",
                      "data": {
                        "title": "Activation Cascade",
                        "showFirst": true,
                        "steps": [
                          { "heading": "Step 1: Adhesion", "body": "GpIb binds vWF on subendothelial collagen." },
                          { "heading": "Step 2: Aggregation", "body": "GpIIb/IIIa links platelets via fibrinogen." }
                        ]
                      }
                    },
                    {
                      "id": "ks_link",
                      "topic": "link",
                      "data": {
                        "id": "vwf_card",
                        "title": "von Willebrand Factor",
                        "text": "Multimeric glycoprotein bridging subendothelial collagen and platelet **GpIb**."
                      }
                    }
                  ]
                },
                {
                  "kind": "quiz",
                  "id": "quiz_ks",
                  "title": "All 12 Quiz Specs",
                  "specs": [
                    {
                      "id": "ks_mcq",
                      "topic": "mcq",
                      "data": {
                        "isMultiCorrect": true,
                        "text": "Select true statements about primary hemostasis:",
                        "options": [
                          { "text": "GpIb binds vWF", "isCorrect": true },
                          { "text": "GpIIb/IIIa binds fibrinogen", "isCorrect": true },
                          { "text": "Factor VIII cleaves fibrin", "isCorrect": false }
                        ],
                        "explanation": "Both GpIb and GpIIb/IIIa mediate primary plug formation."
                      }
                    },
                    {
                      "id": "ks_fc",
                      "topic": "flashcard",
                      "data": {
                        "front": { "text": "Primary hemostasis defect with giant platelets?", "position": "belowImage" },
                        "back": { "text": "**Bernard-Soulier syndrome** (GpIb deficiency)." }
                      }
                    },
                    {
                      "id": "ks_fb",
                      "topic": "fill-blank",
                      "data": {
                        "fuzzy": true,
                        "text": "Adhesion requires {{vWF | von Willebrand factor}} and energy $\\Delta G < 0$.",
                        "explanation": "vWF links collagen to GpIb."
                      }
                    },
                    {
                      "id": "ks_ar",
                      "topic": "assertion-reason",
                      "data": {
                        "answer": "both-explain",
                        "scheme": "4opt",
                        "assertion": "Aspirin prolongs bleeding time.",
                        "reason": "Aspirin irreversibly acetylates platelet COX-1, blocking TXA2 synthesis.",
                        "explanation": "Loss of TXA2 impairs platelet aggregation."
                      }
                    },
                    {
                      "id": "ks_se",
                      "topic": "spot-error",
                      "data": {
                        "requireFix": true,
                        "allowNoError": true,
                        "text": "In [primary hemostasis], [GpIb] binds [~~fibrinogen~~ -> vWF] on exposed collagen.",
                        "explanation": "GpIb binds vWF; GpIIb/IIIa binds fibrinogen."
                      }
                    },
                    {
                      "id": "ks_diff",
                      "topic": "diff",
                      "data": {
                        "mode": "fill",
                        "title": "Primary vs Secondary Hemostasis",
                        "headers": ["Feature", "Primary", "Secondary"],
                        "alignments": ["left", "left", "left"],
                        "rows": [
                          ["Key Cell/Protein", "{{Platelets}}", "{{Fibrin}}"],
                          ["Main Test", "{{Bleeding time}}", "{{PT/aPTT}}"]
                        ]
                      }
                    },
                    {
                      "id": "ks_mech",
                      "topic": "mechanism",
                      "data": {
                        "title": "Coagulation Sequence",
                        "steps": [
                          { "orderGroup": 1, "text": "Endothelial injury exposes tissue factor", "isDistractor": false },
                          { "orderGroup": 2, "text": "Factor VIIa activates Factor X", "isDistractor": false },
                          { "orderGroup": 2, "text": "Platelet surface provides phospholipid", "isDistractor": false },
                          { "orderGroup": 3, "text": "Thrombin converts fibrinogen to fibrin", "isDistractor": false },
                          { "orderGroup": 0, "text": "Plasmin dissolves the clot immediately", "isDistractor": true }
                        ]
                      }
                    },
                    {
                      "id": "ks_rel",
                      "topic": "relabel",
                      "data": {
                        "imagePath": "assets/fig_hemo.png",
                        "mode": "bank",
                        "style": "blur",
                        "prompt": "Label the highlighted hemostasis structures:",
                        "distractors": ["Factor XII"],
                        "boxes": [
                          { "label": "GpIb", "rect": [0.1, 0.1, 0.25, 0.25] },
                          { "label": "Fibrinogen", "rect": [0.55, 0.45, 0.3, 0.25] }
                        ]
                      }
                    },
                    {
                      "id": "ks_cls",
                      "topic": "classify",
                      "data": {
                        "title": "Coagulation Pathways",
                        "buckets": ["Intrinsic", "Extrinsic"],
                        "items": [
                          { "bucket": "Intrinsic", "text": "Factor XII" },
                          { "bucket": "Intrinsic", "text": "Factor XI" },
                          { "bucket": "Extrinsic", "text": "Factor VII" }
                        ]
                      }
                    },
                    {
                      "id": "ks_match",
                      "topic": "match",
                      "data": {
                        "title": "Receptors and Roles",
                        "pairs": [
                          { "left": "GpIb", "right": "Platelet adhesion" },
                          { "left": "GpIIb/IIIa", "right": "Platelet aggregation" }
                        ],
                        "distractors": ["Plasminogen activation"]
                      }
                    },
                    {
                      "id": "ks_num",
                      "topic": "numeric",
                      "data": {
                        "prompt": "Upper limit of normal bleeding time in minutes?",
                        "answer": 9,
                        "tolerance": 10,
                        "toleranceMode": "percent",
                        "unit": "min"
                      }
                    }
                  ]
                },
                {
                  "id": "ks_case",
                  "kind": "caseStudy",
                  "title": "Mucocutaneous Bleeding Vignette",
                  "specs": [
                    {
                      "id": "ks_case_stem",
                      "topic": "text",
                      "data": {
                        "text": "A 16-year-old presents with epistaxis, prolonged bleeding time, and abnormal ristocetin cofactor assay."
                      }
                    },
                    {
                      "id": "ks_case_mcq",
                      "topic": "mcq",
                      "data": {
                        "text": "Most likely diagnosis?",
                        "options": [
                          { "text": "von Willebrand disease", "isCorrect": true },
                          { "text": "Hemophilia A", "isCorrect": false }
                        ]
                      }
                    },
                    {
                      "id": "ks_case_num",
                      "topic": "numeric",
                      "data": {
                        "prompt": "Lower limit of normal platelet count?",
                        "answer": 150,
                        "tolerance": 5,
                        "toleranceMode": "percent",
                        "unit": "x10^9/L"
                      }
                    },
                    {
                      "id": "ks_case_fb",
                      "topic": "fill-blank",
                      "data": {
                        "text": "The deficient bridge glycoprotein is {{vWF | von Willebrand factor}}."
                      }
                    }
                  ]
                }
              ]
            }
            """;

        await File.WriteAllTextAsync(Path.Combine(ws, "session.json"), sessionJson);
    }
}
