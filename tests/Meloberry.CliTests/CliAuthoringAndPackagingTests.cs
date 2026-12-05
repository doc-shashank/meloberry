using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.TestSupport;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliEndToEndWorkflowTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_e2e");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ModularSession_AllComponents_E2E_ApplyCheckGetPatchBuildAnalyzePkgAndRm()
    {
        var cwdDir = _fx.SubDir("e2e_cwd");
        using var _ = _fx.PushCwd(cwdDir);

        // Reference Session B for cross-session mby://session/... link verification
        var dirB = Path.Combine(cwdDir, "session_b");
        Directory.CreateDirectory(dirB);
        await File.WriteAllTextAsync(Path.Combine(dirB, "_session.md"), "---\nkind: session\nname: Cardiology Reference\ndescription: ECG basics\n---\n");
        await File.WriteAllTextAsync(Path.Combine(dirB, "01-ecg.md"), "---\ntitle: ECG Basics\nref: ecg-basics\n---\n\nThe P wave reflects atrial depolarization.\n");

        var applyB = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["apply", "./session_b", "--json"], applyB, _fx.AppDataDir));
        var sessionBId = JsonDocument.Parse(applyB.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", sessionBId, "-o", $"./web/{sessionBId}_web", "--verify", "--static-only", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.True(File.Exists(Path.Combine(cwdDir, "web", $"{sessionBId}_web", "preview-index.js")));
        Assert.True(File.Exists(Path.Combine(cwdDir, "web", $"{sessionBId}_web", "preview-index.json")));

        // Golden modular Session A exercising all 6 article blocks + all 12 question types + native links
        var modDir = Path.Combine(cwdDir, "chapter_master");
        Directory.CreateDirectory(modDir);
        var assetsDir = Path.Combine(modDir, "assets");
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "diagram.png"));
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "opt1.png"));
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "spot.png"));
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "card.png"));
        await TestAssets.WriteMasksSidecarAsync(Path.Combine(assetsDir, "diagram.masks.json"), """
            {
              "boxes": [
                { "label": "Glomerulus", "rect": [0.15, 0.20, 0.25, 0.14] },
                { "label": "Proximal tubule", "rect": [0.55, 0.25, 0.25, 0.14] }
              ]
            }
            """);
        // Root-level *.masks.json sidecar must be ignored by directory loader
        await File.WriteAllTextAsync(Path.Combine(modDir, "root.masks.json"), """{"boxes":[{"label":"Ignored","rect":[0.1,0.1,0.2,0.2]}]}""");

        await File.WriteAllTextAsync(Path.Combine(modDir, "_session.md"), """
            ---
            kind: session
            name: Master Study Session
            description: Full CLI pipeline verification
            ---
            """);

        await File.WriteAllTextAsync(Path.Combine(modDir, "01-article.md"), $$"""
            ---
            title: Nephron Overview
            ref: art-main
            ---

            # Introduction

            The [Loop of Henle](mby://card/loop-card) links to [Diuretic Table](mby://article/art-two), [ECG](mby://session/{{sessionBId}}/ecg-basics), and [Future Neuro](mby://session/Session_Future_999/intro).

            ![Overview](assets/diagram.png "Fig. 1 Overview")

            :::warning Exam Trap
            Irreversible mitochondrial damage marks the point of no return.
            :::

            :::link{id="loop-card" title="Loop of Henle" image="assets/card.png"}
            Thick ascending limb reabsorbs $\text{Na}^+/\text{K}^+/2\text{Cl}^-$.
            :::

            :::table{ref="tbl-main" title="Loop vs Thiazide" stickyFirstCol=true hideableCols="2,3"}
            | Feature | Loop | Thiazide |
            | :--- | :--- | :--- |
            | Calcium | Decreased | Increased |
            :::footnote
            Key renal comparison.
            :::

            :::diagram-explore{ref="diag-1" image="assets/diagram.png" masks="assets/diagram.masks.json" title="Nephron"}
            - Glomerulus: Filters blood plasma.
            - Proximal tubule: Reabsorbs sodium and water.
            :::

            :::reveal{ref="rev-1" title="Clinical Pearl" showFirst=false}
            > Question: Why is glucose absent in urine?
            SGLT2 reabsorbs filtered glucose in the PCT.
            :::
            """);

        await File.WriteAllTextAsync(Path.Combine(modDir, "02-ref.md"), """
            ---
            title: Diuretic Summary
            ref: art-two
            ---

            Loop diuretics inhibit NKCC2 in the thick ascending limb.
            """);

        await File.WriteAllTextAsync(Path.Combine(modDir, "03-quiz.md"), """
            ---
            kind: quiz
            quizType: mixed
            title: All Question Types
            ref: quiz-main
            ---

            :::mcq{ref="q-mcq"}
            Which option shows the diagram?
            - [x] ![Opt1](assets/opt1.png) Loop diuretic
            - [ ] Thiazide diuretic
            :::

            :::flashcard{ref="q-fc"}
            Front prompt
            :::back
            Back answer
            :::

            :::fill-blank{ref="q-fb" fuzzy=true}
            Committed enzyme of glycolysis: {{phosphofructokinase-1 | PFK-1}}.
            :::

            :::assertion-reason{ref="q-ar" answer="both-no-explain" scheme="4opt"}
            A: Aspirin is avoided in viral illness in children.
            R: Aspirin acetylates COX enzymes irreversibly.
            :::

            :::spot-error{ref="q-spot" image="assets/spot.png" requireFix=false allowNoError=true}
            In [primary hyperparathyroidism], calcium is [high] and phosphate is [~~high~~ -> low].
            :::

            :::diff{ref="q-diff" mode="spot-wrong" title="Gram Comparison"}
            | Property | Gram+ | Gram- |
            | :--- | :--- | :--- |
            | Outer membrane | ~~Present~~ -> Absent \| None | Present |
            :::

            :::mechanism{ref="q-mech" title="RAAS Cascade"}
            1. Renin release
            2. Angiotensin I formation
            ! ANP activates renin
            :::

            :::relabel{ref="q-rel" image="assets/diagram.png" masks="assets/diagram.masks.json" mode="bank" style="blur"}
            prompt: Label the renal corpuscle.
            :::

            :::classify{ref="q-cls" title="Nephron Segments"}
            [Cortex]
            - Glomerulus
            - Proximal tubule

            [Medulla]
            - Collecting duct
            :::

            :::match{ref="q-mth" title="Hormones"}
            - ADH :: Increases AQP2 channels
            - Aldosterone :: Increases ENaC synthesis
            ! Renin :: Directly constricts bronchi
            :::

            :::numeric{ref="q-num" answer=125 tolerance="5%" unit="mL/min"}
            Normal adult GFR:
            :::

            :::case{ref="q-case" title="Acute Kidney Injury"}
            Patient has BUN:Cr ratio > 20:1 and FeNa < 1%.

            ::::mcq{explanation="Prerenal azotemia preserves tubular Na reabsorption."}
            Most likely category?
            - [x] Prerenal AKI
            - [ ] Intrinsic ATN
            ::::

            ::::numeric{answer=1 tolerance=0.2 unit="%"}
            FeNa threshold (%) below which prerenal AKI is favored:
            ::::
            :::
            """);

        // 1. apply (defaults storage under .meloberry/workspaces)
        var applyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["apply", "./chapter_master", "--json"], applyC, _fx.AppDataDir));
        string wsId;
        string storageDir;
        using (var doc = JsonDocument.Parse(applyC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            wsId = data.GetProperty("targetId").GetString()!;
            storageDir = data.GetProperty("storageDirectory").GetString()!;
            Assert.Contains(Path.Combine(".meloberry", "workspaces"), storageDir, StringComparison.OrdinalIgnoreCase);
        }

        // 2. ls discovers .meloberry/workspaces automatically
        var lsC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["ls", "--json"], lsC, _fx.AppDataDir));
        Assert.Contains(wsId, lsC.StandardOutput);

        // 3. check passes (clean with warning for future session link)
        var checkC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["check", wsId, "--json"], checkC, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(checkC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("isClean").GetBoolean());
            Assert.Equal(0, data.GetProperty("errorCount").GetInt32());
            Assert.Contains("Lint.UnresolvedSessionLink", data.GetProperty("issues").GetRawText());
        }

        // 4. get outline / ids / full (JSON + human)
        var getOutline = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", wsId, "--json"], getOutline, _fx.AppDataDir));
        Assert.DoesNotContain('\n', getOutline.StandardOutput.Trim());
        Assert.Contains("\"path\":\"c1.b1\"", getOutline.StandardOutput);

        var getIds = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", wsId, "--view", "ids", "--json"], getIds, _fx.AppDataDir));
        Assert.DoesNotContain("snippet", getIds.StandardOutput);
        Assert.Contains("\"path\":\"c3.q1\"", getIds.StandardOutput);

        var getFullHuman = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", wsId, "--view", "full"], getFullHuman, _fx.AppDataDir));
        Assert.Contains("Loop vs Thiazide", getFullHuman.StandardOutput);
        Assert.Contains("Gram Comparison", getFullHuman.StandardOutput);
        Assert.Contains("RAAS Cascade", getFullHuman.StandardOutput);
        Assert.Contains("Label the renal corpuscle.", getFullHuman.StandardOutput);

        var getFullJson = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", wsId, "--view", "full", "--json"], getFullJson, _fx.AppDataDir));
        foreach (var marker in new[] { "diagram-explore", "reveal", "fill-blank", "assertion-reason", "spot-error", "relabel", "classify", "match", "numeric", "case" })
            Assert.Contains(marker, getFullJson.StandardOutput);

        // 5. patch across components
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["patch", $"{wsId}#q-fb", "--set", "placeholder=Patched", "--set", "fuzzy=false", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["patch", $"{wsId}#q-spot", "--set", "imagePath=null", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["patch", $"{wsId}#q-diff", "--set", "title=Updated Gram", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["patch", $"{wsId}#q-rel", "--set", "style=whiteout", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["patch", $"{wsId}#q-num", "--set", "answer=120", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["patch", $"{wsId}#rev-1", "--set", "showFirst=true", "--json"], new TestConsole(), _fx.AppDataDir));

        // 6. build --verify --static-only + analyze --static-only
        var webOut = Path.Combine(cwdDir, "web", $"{wsId}_web");
        var buildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", wsId, "-o", webOut, "--verify", "--static-only", "--json"], buildC, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(buildC.StandardOutput).RootElement.GetProperty("data").GetProperty("verify").GetProperty("passed").GetBoolean());
        Assert.True(File.Exists(Path.Combine(webOut, "preview-index.js")));
        Assert.True(File.Exists(Path.Combine(webOut, "preview-index.json")));

        var js = await File.ReadAllTextAsync(Path.Combine(webOut, "app.js"));
        Assert.Contains($"../{sessionBId}_web/index.html#article=ecg-basics", js);
        Assert.Contains("../Session_Future_999_web/index.html#article=intro", js);
        Assert.Contains("https://github.com/doc-shashank/meloberry-cli/", js);

        var analyzeOk = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["analyze", webOut, "--static-only", "--json"], analyzeOk, _fx.AppDataDir));
        Assert.True(JsonDocument.Parse(analyzeOk.StandardOutput).RootElement.GetProperty("data").GetProperty("passed").GetBoolean());

        // 7. pkg export & import round-trip (import outside cwdDir so subsequent rm+get tests deleted state cleanly)
        var expC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pkg", "export", wsId, "android", "./master.mbypkg", "--json"], expC, _fx.AppDataDir));
        var reimpRoot = _fx.SubDir("reimported_outside_cwd");
        var impC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["pkg", "import", "./master.mbypkg", reimpRoot, "--json"], impC, _fx.AppDataDir));
        Assert.True(File.Exists(Path.Combine(reimpRoot, wsId, $"{wsId}.db")));

        // 8. rm deletes block then session B cleanly (session B has only one copy on disk)
        var rmBlock = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["rm", $"{wsId}#c1.b2", "--json"], rmBlock, _fx.AppDataDir));
        Assert.Contains("\"deletedId\":\"ArtComp_", rmBlock.StandardOutput);

        var rmSession = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["rm", sessionBId, "--json"], rmSession, _fx.AppDataDir));
        Assert.Contains("\"entityKind\":\"session\"", rmSession.StandardOutput);
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(["get", sessionBId, "--json"], new TestConsole(), _fx.AppDataDir));
    }

    [Fact]
    public async Task CliLintFailure_And_BrokenWebAssetAnalysis_EmitStructuredExit2Envelopes()
    {
        using var _ = _fx.PushCwd(_fx.TempRoot);
        var assetsDir = _fx.SubDir("bad_assets");
        await TestAssets.WritePngAsync(Path.Combine(assetsDir, "img.png"));

        var invalidSpec = """
            {
              "kind": "session",
              "name": "Broken All-Phases Session",
              "components": [
                {
                  "kind": "article",
                  "title": "Bad Article",
                  "blocks": [
                    { "kind": "text", "text": "Broken [card](mby://card/missing) and [art](mby://article/missing-art)." },
                    { "kind": "diagram-explore", "imagePath": "bad_assets/img.png", "hotspots": [] },
                    { "kind": "reveal", "steps": [{ "heading": "", "body": "" }] }
                  ]
                },
                {
                  "kind": "quiz",
                  "quizType": "mixed",
                  "title": "Bad Quiz",
                  "questions": [
                    { "type": "fill-blank", "text": "Missing any blank markers." },
                    { "type": "spot-error", "noError": true, "text": "Conflicting [valid] and [~~wrong~~ -> right]." },
                    { "type": "diff", "mode": "fill", "headers": ["A", "B"], "rows": [["NoBlank1", "NoBlank2"]] },
                    { "type": "mechanism", "steps": [{ "orderGroup": 1, "text": "Only one" }, { "isDistractor": true, "text": "Decoy" }] },
                    { "type": "relabel", "imagePath": "bad_assets/img.png", "mode": "bank", "style": "solid", "boxes": [{ "label": "Out", "x": 0.85, "y": 0.2, "w": 0.3, "h": 0.1 }] },
                    { "type": "classify", "buckets": ["B1", "B2"], "items": [{ "bucket": "B1", "text": "OnlyOne" }] },
                    { "type": "match", "pairs": [{ "left": "A", "right": "A" }], "distractors": ["D1"] },
                    { "type": "numeric", "text": "Val", "answer": 5, "tolerance": -2 },
                    { "type": "case", "stem": "", "questions": [{ "type": "mcq", "text": "Q1", "options": [{ "text": "X", "isCorrect": true }, { "text": "Y", "isCorrect": false }] }] }
                  ]
                }
              ]
            }
            """;

        var applyC = new TestConsole(invalidSpec);
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["apply", "-", "-o", _fx.WorkDir, "--json"], applyC, _fx.AppDataDir));
        var applyDoc = JsonDocument.Parse(applyC.StandardOutput);
        Assert.False(applyDoc.RootElement.GetProperty("data").GetProperty("lint").GetProperty("isClean").GetBoolean());
        var wsId = applyDoc.RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var checkC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["check", wsId, "--json"], checkC, _fx.AppDataDir));
        Assert.True(string.IsNullOrWhiteSpace(checkC.StandardOutput));
        using (var errDoc = JsonDocument.Parse(checkC.StandardError))
        {
            Assert.False(errDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("Lint.Failed", errDoc.RootElement.GetProperty("error").GetProperty("code").GetString());
            var issuesJson = errDoc.RootElement.GetProperty("data").GetProperty("issues").GetRawText();
            foreach (var code in new[]
            {
                "Lint.MissingLinkCard", "Lint.UnresolvedArticleLink",
                "Lint.EmptyDiagramHotspots", "Lint.EmptyRevealStep",
                "Lint.NoFillBlanks", "Lint.SpotErrorConflictingNoError",
                "Lint.DiffMissingBlanks", "Lint.InsufficientMechanismSteps", "Lint.InvalidRelabelBoxBounds",
                "Lint.EmptyClassifyBucket", "Lint.InsufficientMatchPairs", "Lint.InvalidNumericTolerance",
                "Lint.EmptyCaseStem", "Lint.InsufficientCaseQuestions"
            })
            {
                Assert.Contains(code, issuesJson);
            }
        }

        // Valid article-only build + corrupted asset triggers Verify.Failed exit 2
        var artDir = _fx.SubDir("art_only");
        await File.WriteAllTextAsync(Path.Combine(artDir, "_session.md"), "---\nkind: session\nname: Art Only\n---\n");
        await File.WriteAllTextAsync(Path.Combine(artDir, "01-read.md"), "---\ntitle: Pure Reading\n---\n\n![Pic](bad_assets/img.png)\n");
        await TestAssets.WritePngAsync(Path.Combine(artDir, "bad_assets", "img.png"));

        var webDir = Path.Combine(_fx.TempRoot, "art_web");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", "./art_only", "-o", webDir, "--verify", "--static-only", "--json"], new TestConsole(), _fx.AppDataDir));

        foreach (var assetFile in Directory.GetFiles(Path.Combine(webDir, "assets")))
            File.Delete(assetFile);

        var anFail = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["analyze", webDir, "--static-only", "--json"], anFail, _fx.AppDataDir));
        Assert.True(string.IsNullOrWhiteSpace(anFail.StandardOutput));
        using var verifyErr = JsonDocument.Parse(anFail.StandardError);
        Assert.False(verifyErr.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Verify.Failed", verifyErr.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.True(verifyErr.RootElement.GetProperty("data").GetProperty("brokenAssets").GetArrayLength() > 0);
    }
}

[Collection("CwdTests")]
public sealed partial class WrapperEditModeWorkflowTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_wrapper_e2e");

    [GeneratedRegex(@"_[0-9a-f]{8}_[0-9a-f]{8}\.", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DoubleHashRegex();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task ExternalSqliteWorkspace_WrapperEditMode_RoundTripPreservesIdsAssetsAndBuildsCleanly()
    {
        var authorAppData = _fx.SubDir("author_appdata");
        var wrapperAppData = _fx.SubDir("wrapper_appdata");
        var externalStore = _fx.SubDir("external_store");
        var authorSrc = _fx.SubDir("author_src");
        var unrelatedCwd = _fx.SubDir("unrelated_cwd");

        await TestAssets.WritePngAsync(Path.Combine(authorSrc, "diagram.png"), [0x01, 0x02]);
        await TestAssets.WritePngAsync(Path.Combine(authorSrc, "card_keep.png"), [0x03, 0x04]);

        var initialSpecPath = Path.Combine(authorSrc, "session.json");
        await File.WriteAllTextAsync(initialSpecPath, """
        {
          "kind": "session",
          "name": "Renal Edit Session",
          "description": "Original description",
          "components": [
            {
              "kind": "article",
              "ref": "art-main",
              "title": "Nephron Basics",
              "links": [
                { "id": "card-keep", "title": "Loop Card", "text": "Original loop summary.", "imagePath": "card_keep.png" },
                { "id": "card-drop", "title": "Obsolete Card", "text": "To be removed." }
              ],
              "blocks": [
                { "kind": "text", "ref": "blk-text", "text": "See [Loop](mby://card/card-keep) and [Old](mby://card/card-drop)." },
                { "kind": "image", "ref": "blk-img", "imagePath": "diagram.png", "caption": "Original diagram", "alt": "Nephron" },
                {
                  "kind": "table",
                  "ref": "blk-tbl",
                  "title": "Diuretics",
                  "stickyFirstCol": true,
                  "hideableCols": [2],
                  "headers": ["Drug", "Site"],
                  "alignments": ["left", "left"],
                  "rows": [["Furosemide", "TAL"]]
                }
              ]
            },
            {
              "kind": "quiz",
              "ref": "quiz-main",
              "title": "Renal Check",
              "quizType": "mixed",
              "questions": [
                {
                  "type": "mcq",
                  "ref": "q-keep",
                  "text": "Primary site of loop diuretics?",
                  "options": [
                    { "text": "Thick ascending limb", "isCorrect": true },
                    { "text": "Glomerulus", "isCorrect": false }
                  ]
                },
                {
                  "type": "relabel",
                  "ref": "q-rel",
                  "imagePath": "diagram.png",
                  "prompt": "Identify nephron parts.",
                  "mode": "bank",
                  "style": "blur",
                  "boxes": [
                    { "label": "Glomerulus", "rect": [0.10, 0.15, 0.20, 0.10] },
                    { "label": "PCT", "rect": [0.50, 0.20, 0.20, 0.10] }
                  ]
                },
                {
                  "type": "case",
                  "ref": "q-case",
                  "title": "AKI Vignette",
                  "stem": "Patient presents with oliguria and BUN:Cr > 20.",
                  "questions": [
                    {
                      "type": "mcq",
                      "text": "Initial likely etiology?",
                      "options": [
                        { "text": "Prerenal", "isCorrect": true },
                        { "text": "Postrenal", "isCorrect": false }
                      ]
                    },
                    {
                      "type": "numeric",
                      "text": "FeNa threshold (%)?",
                      "answer": 1,
                      "tolerance": 0.2,
                      "unit": "%"
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        var applyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["apply", initialSpecPath, "-o", externalStore, "--json"], applyC, authorAppData));
        string wsId;
        string storageDir;
        using (var applyDoc = JsonDocument.Parse(applyC.StandardOutput))
        {
            var data = applyDoc.RootElement.GetProperty("data");
            wsId = data.GetProperty("targetId").GetString()!;
            storageDir = data.GetProperty("storageDirectory").GetString()!;
        }

        using var cwdScope = _fx.PushCwd(unrelatedCwd);

        // Wrapper opens unregistered external workspace folder directly (no prior mby ls)
        var openC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", storageDir, "--view", "spec", "--json"], openC, wrapperAppData));
        Assert.DoesNotContain("payloadJson", openC.StandardOutput, StringComparison.OrdinalIgnoreCase);

        string artCompId, quizCompId, textBlockId, tableBlockId, mcqQId, relabelQId, caseQId;
        string existingRelabelAsset, existingKeepCardAsset;
        using (var openDoc = JsonDocument.Parse(openC.StandardOutput))
        {
            var data = openDoc.RootElement.GetProperty("data");
            var spec = data.GetProperty("spec");
            var idMap = data.GetProperty("idMap");

            Assert.Equal(wsId, idMap.GetProperty("id").GetString());
            var compMaps = idMap.GetProperty("components");
            artCompId = compMaps[0].GetProperty("id").GetString()!;
            quizCompId = compMaps[1].GetProperty("id").GetString()!;
            textBlockId = compMaps[0].GetProperty("blocks")[0].GetProperty("id").GetString()!;
            tableBlockId = compMaps[0].GetProperty("blocks")[2].GetProperty("id").GetString()!;
            mcqQId = compMaps[1].GetProperty("questions")[0].GetProperty("id").GetString()!;
            relabelQId = compMaps[1].GetProperty("questions")[1].GetProperty("id").GetString()!;
            caseQId = compMaps[1].GetProperty("questions")[2].GetProperty("id").GetString()!;

            existingKeepCardAsset = spec.GetProperty("components")[0].GetProperty("links")[0].GetProperty("imagePath").GetString()!;
            existingRelabelAsset = spec.GetProperty("components")[1].GetProperty("questions")[1].GetProperty("imagePath").GetString()!;
            Assert.StartsWith("assets/", existingKeepCardAsset);
            Assert.StartsWith("assets/", existingRelabelAsset);
        }

        // Stage wrapper edit batch with new assets in staging dir
        var stagingDir = _fx.SubDir("wrapper_staging");
        await TestAssets.WritePngAsync(Path.Combine(stagingDir, "new_card.png"), [0x11, 0x22]);
        await TestAssets.WritePngAsync(Path.Combine(stagingDir, "case_sub.png"), [0x33, 0x44]);

        var batchOps = new object[]
        {
            new
            {
                op = "patch",
                addr = textBlockId,
                data = new { text = "Updated prose linking [Loop](mby://card/card-keep) and [New Card](mby://card/card-added)." }
            },
            new
            {
                op = "patch",
                addr = artCompId,
                data = new
                {
                    links = new object[]
                    {
                        new { id = "card-keep", title = "Loop Card (Edited)", text = "Refined NKCC2 mechanism.", imagePath = existingKeepCardAsset },
                        new { id = "card-added", title = "Added Card", text = "Brand new hover note.", imagePath = "new_card.png" }
                    }
                }
            },
            new
            {
                op = "patch",
                addr = tableBlockId,
                data = new
                {
                    title = "Diuretics (Updated)",
                    headers = new[] { "Drug", "Site" },
                    rows = new[]
                    {
                        new[] { "Furosemide", "TAL" },
                        new[] { "Hydrochlorothiazide", "DCT" }
                    }
                }
            },
            new
            {
                op = "patch",
                addr = relabelQId,
                data = new
                {
                    imagePath = existingRelabelAsset,
                    prompt = "Label updated nephron segments.",
                    style = "whiteout"
                }
            },
            new
            {
                op = "patch",
                addr = caseQId,
                data = new
                {
                    stem = "Updated AKI vignette with urine sodium < 20 mEq/L.",
                    questions = new object[]
                    {
                        new
                        {
                            type = "mcq",
                            text = "Updated diagnostic question?",
                            imagePath = "case_sub.png",
                            options = new object[]
                            {
                                new { text = "Prerenal azotemia", isCorrect = true },
                                new { text = "ATN", isCorrect = false }
                            }
                        },
                        new
                        {
                            type = "flashcard",
                            front = new { text = "Urinary Na in prerenal AKI?" },
                            back = new { text = "< 20 mEq/L" }
                        },
                        new
                        {
                            type = "numeric",
                            text = "Typical FeNa cutoff (%):",
                            answer = 1,
                            tolerance = 0.2,
                            unit = "%"
                        }
                    }
                }
            },
            new
            {
                op = "apply",
                addr = quizCompId,
                spec = new
                {
                    questions = new object[]
                    {
                        new
                        {
                            type = "numeric",
                            text = "Normal GFR (mL/min)?",
                            answer = 125,
                            tolerance = "5%",
                            unit = "mL/min"
                        }
                    }
                }
            },
            new
            {
                op = "patch",
                addr = quizCompId,
                move = "1:shift"
            }
        };

        var opsPath = Path.Combine(stagingDir, "ops.json");
        await File.WriteAllTextAsync(opsPath, JsonSerializer.Serialize(batchOps, new JsonSerializerOptions { WriteIndented = true }));

        var batchC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["batch", opsPath, "--json"], batchC, wrapperAppData));
        using (var batchDoc = JsonDocument.Parse(batchC.StandardOutput))
        {
            var data = batchDoc.RootElement.GetProperty("data");
            Assert.False(data.GetProperty("rolledBack").GetBoolean());
            Assert.Equal(7, data.GetProperty("stepCount").GetInt32());
        }

        // Verify persisted state, preserved IDs, and edits via --view spec
        var afterC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", storageDir, "--view", "spec", "--json"], afterC, wrapperAppData));
        using (var afterDoc = JsonDocument.Parse(afterC.StandardOutput))
        {
            var data = afterDoc.RootElement.GetProperty("data");
            var spec = data.GetProperty("spec");
            var idMap = data.GetProperty("idMap");

            // Session & component IDs preserved, components reordered (quiz now first, article second)
            Assert.Equal(wsId, idMap.GetProperty("id").GetString());
            Assert.Equal(quizCompId, idMap.GetProperty("components")[0].GetProperty("id").GetString());
            Assert.Equal(artCompId, idMap.GetProperty("components")[1].GetProperty("id").GetString());

            // Untouched MCQ ID preserved + new question appended
            var quizMapQs = idMap.GetProperty("components")[0].GetProperty("questions");
            Assert.Equal(4, quizMapQs.GetArrayLength());
            Assert.Equal(mcqQId, quizMapQs[0].GetProperty("id").GetString());
            Assert.Equal(relabelQId, quizMapQs[1].GetProperty("id").GetString());
            Assert.Equal(caseQId, quizMapQs[2].GetProperty("id").GetString());

            var quizSpec = spec.GetProperty("components")[0];
            var relabelSpec = quizSpec.GetProperty("questions")[1];
            Assert.Equal("whiteout", relabelSpec.GetProperty("style").GetString());
            Assert.Equal(existingRelabelAsset, relabelSpec.GetProperty("imagePath").GetString());

            var caseSpec = quizSpec.GetProperty("questions")[2];
            var caseSubs = caseSpec.GetProperty("questions");
            Assert.Equal(3, caseSubs.GetArrayLength());
            Assert.Equal("mcq", caseSubs[0].GetProperty("type").GetString());
            Assert.StartsWith("assets/case_sub_", caseSubs[0].GetProperty("imagePath").GetString());
            Assert.Equal("flashcard", caseSubs[1].GetProperty("type").GetString());
            Assert.Equal("numeric", caseSubs[2].GetProperty("type").GetString());

            var artSpec = spec.GetProperty("components")[1];
            Assert.Contains("Updated prose", artSpec.GetProperty("blocks")[0].GetProperty("text").GetString());
            Assert.Equal("Diuretics (Updated)", artSpec.GetProperty("blocks")[2].GetProperty("title").GetString());
            Assert.Equal(2, artSpec.GetProperty("blocks")[2].GetProperty("rows").GetArrayLength());

            var links = artSpec.GetProperty("links");
            Assert.Equal(2, links.GetArrayLength());
            Assert.Equal("card-keep", links[0].GetProperty("id").GetString());
            Assert.Equal("Loop Card (Edited)", links[0].GetProperty("title").GetString());
            Assert.Equal(existingKeepCardAsset, links[0].GetProperty("imagePath").GetString());
            Assert.Equal("card-added", links[1].GetProperty("id").GetString());
            Assert.StartsWith("assets/new_card_", links[1].GetProperty("imagePath").GetString());
        }

        // Assert zero double-hashed filenames in assets/
        var assetFiles = Directory.GetFiles(Path.Combine(storageDir, "assets")).Select(Path.GetFileName).ToList();
        Assert.NotEmpty(assetFiles);
        Assert.DoesNotContain(assetFiles, f => f is not null && DoubleHashRegex().IsMatch(f));

        // Lint & static-only build pass cleanly via direct folder path
        var checkC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["check", storageDir, "--json"], checkC, wrapperAppData));
        using (var checkDoc = JsonDocument.Parse(checkC.StandardOutput))
        {
            var checkData = checkDoc.RootElement.GetProperty("data");
            Assert.True(checkData.GetProperty("isClean").GetBoolean());
            Assert.Equal(0, checkData.GetProperty("errorCount").GetInt32());
        }

        var webOut = Path.Combine(_fx.TempRoot, "wrapper_built_web");
        var buildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["build", storageDir, "-o", webOut, "--static-only", "--json"], buildC, wrapperAppData));
        using (var buildDoc = JsonDocument.Parse(buildC.StandardOutput))
        {
            Assert.True(buildDoc.RootElement.GetProperty("data").GetProperty("verify").GetProperty("passed").GetBoolean());
        }
    }

    [Fact]
    public async Task MbypkgSandbox_WrapperEditMode_RoundTripPreservesMetadataEditsAssetsLinksAndLayouts()
    {
        var authorAppData = _fx.SubDir("pkg_author_appdata");
        var authorWork = _fx.SubDir("pkg_author_work");
        var authorSrc = _fx.SubDir("pkg_author_src");

        await TestAssets.WritePngAsync(Path.Combine(authorSrc, "hero.png"), [0x21, 0x22]);

        // Configure non-default global layout override in author environment
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["layout", "set", "mcq", "optionColumns", "2", "--json"], new TestConsole(), authorAppData));

        var specPath = Path.Combine(authorSrc, "session.json");
        await File.WriteAllTextAsync(specPath, """
        {
          "kind": "session",
          "name": "Android Package Session",
          "components": [
            {
              "kind": "article",
              "ref": "art-pkg",
              "title": "Cardiology Intro",
              "layoutOverrides": { "cardMaxWidthPx": "960" },
              "links": [
                { "id": "ecg-card", "title": "ECG Note", "text": "P wave = atrial depolarization.", "imagePath": "hero.png" }
              ],
              "blocks": [
                { "kind": "text", "ref": "b-intro", "text": "Review [ECG Note](mby://card/ecg-card)." },
                { "kind": "image", "ref": "b-hero", "imagePath": "hero.png", "caption": "ECG trace" }
              ]
            },
            {
              "kind": "quiz",
              "ref": "qz-pkg",
              "title": "ECG Quiz",
              "quizType": "mcq",
              "questions": [
                {
                  "type": "mcq",
                  "ref": "q-ecg",
                  "text": "What does the P wave represent?",
                  "layoutOverrides": { "optionGapPx": "20" },
                  "options": [
                    { "text": "Atrial depolarization", "isCorrect": true },
                    { "text": "Ventricular depolarization", "isCorrect": false }
                  ]
                }
              ]
            }
          ]
        }
        """);

        var applyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["apply", specPath, "-o", authorWork, "--json"], applyC, authorAppData));
        var origWsId = JsonDocument.Parse(applyC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var pkgPath = Path.Combine(_fx.TempRoot, "study_android.mbypkg");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", origWsId, "android", pkgPath, "--include-layout", "--json"], new TestConsole(), authorAppData));

        // Wrapper Sandbox 1: isolated temp workspace + temp --app-data
        var sandbox1Work = _fx.SubDir("sandbox1_work");
        var sandbox1AppData = _fx.SubDir("sandbox1_appdata");
        var import1C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "import", pkgPath, sandbox1Work, "--app-data", sandbox1AppData, "--json"], import1C));

        string importedId, targetPlatform;
        bool includedLayout;
        using (var impDoc = JsonDocument.Parse(import1C.StandardOutput))
        {
            var data = impDoc.RootElement.GetProperty("data");
            importedId = data.GetProperty("importedId").GetString()!;
            targetPlatform = data.GetProperty("targetPlatform").GetString()!;
            includedLayout = data.GetProperty("includedLayout").GetBoolean();
        }
        Assert.Equal(origWsId, importedId);
        Assert.Equal("android", targetPlatform);
        Assert.True(includedLayout);

        // Wrapper reads via --view spec
        var read1C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["get", importedId, "--view", "spec", "--app-data", sandbox1AppData, "--json"], read1C));

        string artCompId, textBlockId, mcqQId, existingCardImg;
        using (var read1Doc = JsonDocument.Parse(read1C.StandardOutput))
        {
            var data = read1Doc.RootElement.GetProperty("data");
            var idMap = data.GetProperty("idMap");
            var spec = data.GetProperty("spec");
            artCompId = idMap.GetProperty("components")[0].GetProperty("id").GetString()!;
            textBlockId = idMap.GetProperty("components")[0].GetProperty("blocks")[0].GetProperty("id").GetString()!;
            mcqQId = idMap.GetProperty("components")[1].GetProperty("questions")[0].GetProperty("id").GetString()!;
            existingCardImg = spec.GetProperty("components")[0].GetProperty("links")[0].GetProperty("imagePath").GetString()!;
        }

        // Wrapper stages edits + new link card asset in sandbox staging dir
        var stageDir = _fx.SubDir("sandbox1_stage");
        await TestAssets.WritePngAsync(Path.Combine(stageDir, "qrs_card.png"), [0x55, 0x66]);
        var opsPath = Path.Combine(stageDir, "save_ops.json");
        await File.WriteAllTextAsync(opsPath, JsonSerializer.Serialize(new object[]
        {
            new
            {
                op = "patch",
                addr = textBlockId,
                data = new { text = "Edited sandbox text with [ECG](mby://card/ecg-card) and [QRS](mby://card/qrs-card)." }
            },
            new
            {
                op = "patch",
                addr = artCompId,
                data = new
                {
                    links = new object[]
                    {
                        new { id = "ecg-card", title = "ECG Note (Saved)", text = "Updated P wave card.", imagePath = existingCardImg },
                        new { id = "qrs-card", title = "QRS Complex", text = "Ventricular depolarization.", imagePath = "qrs_card.png" }
                    }
                }
            },
            new
            {
                op = "patch",
                addr = mcqQId,
                data = new { text = "Edited: What does the P wave signify?" }
            }
        }));

        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["batch", opsPath, "--app-data", sandbox1AppData, "--json"], new TestConsole()));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", importedId, "--app-data", sandbox1AppData, "--json"], new TestConsole()));

        // Re-export directly back over the original .mbypkg using preserved platform + --include-layout
        var exportArgs = new List<string> { "pkg", "export", importedId, targetPlatform, pkgPath, "--app-data", sandbox1AppData, "--json" };
        if (includedLayout) exportArgs.Add("--include-layout");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(exportArgs.ToArray(), new TestConsole()));

        // Brand-new Verification Sandbox 2
        var sandbox2Work = _fx.SubDir("sandbox2_work");
        var sandbox2AppData = _fx.SubDir("sandbox2_appdata");
        var import2C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "import", pkgPath, sandbox2Work, "--app-data", sandbox2AppData, "--json"], import2C));

        string reimportedStorage;
        using (var imp2Doc = JsonDocument.Parse(import2C.StandardOutput))
        {
            var data = imp2Doc.RootElement.GetProperty("data");
            Assert.Equal("android", data.GetProperty("targetPlatform").GetString());
            Assert.True(data.GetProperty("includedLayout").GetBoolean());
            reimportedStorage = data.GetProperty("storageDirectory").GetString()!;
        }

        // Verify global layout profile survived round-trip
        var layoutC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["layout", "get", "mcq", "--app-data", sandbox2AppData, "--json"], layoutC));
        using (var layoutDoc = JsonDocument.Parse(layoutC.StandardOutput))
        {
            var props = layoutDoc.RootElement.GetProperty("data").GetProperty("properties");
            var optCols = props.EnumerateArray().Single(p => p.GetProperty("property").GetString() == "optionColumns");
            Assert.Equal("2", optCols.GetProperty("currentValue").GetString());
        }

        // Verify all edits, assets, links, and entity layout overrides survived round-trip
        var verifyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["get", importedId, "--view", "spec", "--app-data", sandbox2AppData, "--json"], verifyC));
        using (var vDoc = JsonDocument.Parse(verifyC.StandardOutput))
        {
            var spec = vDoc.RootElement.GetProperty("data").GetProperty("spec");
            var art = spec.GetProperty("components")[0];
            Assert.Equal("960", art.GetProperty("layoutOverrides").GetProperty("cardMaxWidthPx").GetString());
            Assert.Contains("Edited sandbox text", art.GetProperty("blocks")[0].GetProperty("text").GetString());

            var links = art.GetProperty("links");
            Assert.Equal(2, links.GetArrayLength());
            Assert.Equal("ECG Note (Saved)", links[0].GetProperty("title").GetString());
            Assert.Equal("qrs-card", links[1].GetProperty("id").GetString());
            var qrsImg = links[1].GetProperty("imagePath").GetString()!;
            Assert.True(File.Exists(Path.Combine(reimportedStorage, qrsImg.Replace('/', Path.DirectorySeparatorChar))));

            var mcq = spec.GetProperty("components")[1].GetProperty("questions")[0];
            Assert.Equal("Edited: What does the P wave signify?", mcq.GetProperty("text").GetString());
            Assert.Equal("20", mcq.GetProperty("layoutOverrides").GetProperty("optionGapPx").GetString());
        }

        var finalCheckC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", importedId, "--app-data", sandbox2AppData, "--json"], finalCheckC));
        Assert.True(JsonDocument.Parse(finalCheckC.StandardOutput).RootElement.GetProperty("data").GetProperty("isClean").GetBoolean());
    }

    [Fact]
    public async Task AtomicSaveRollback_MidBatchFailure_RestoresDbLinksAndAssetsBitForBit()
    {
        var appData = _fx.SubDir("rb_appdata");
        var workRoot = _fx.SubDir("rb_work");
        var srcDir = _fx.SubDir("rb_src");

        await TestAssets.WritePngAsync(Path.Combine(srcDir, "orig.png"), [0x77, 0x88]);
        var specPath = Path.Combine(srcDir, "session.json");
        await File.WriteAllTextAsync(specPath, """
        {
          "kind": "session",
          "name": "Rollback Safety Session",
          "components": [
            {
              "kind": "article",
              "ref": "art-rb",
              "title": "Immutable Before Failure",
              "links": [
                { "id": "orig-card", "title": "Original Card", "text": "Keep intact.", "imagePath": "orig.png" }
              ],
              "blocks": [
                { "kind": "text", "ref": "b-rb", "text": "Original text referencing [Orig](mby://card/orig-card)." }
              ]
            },
            {
              "kind": "quiz",
              "ref": "qz-rb",
              "title": "Quiz",
              "quizType": "mcq",
              "questions": [
                {
                  "type": "mcq",
                  "ref": "q-rb",
                  "text": "Original MCQ prompt?",
                  "options": [
                    { "text": "Yes", "isCorrect": true },
                    { "text": "No", "isCorrect": false }
                  ]
                }
              ]
            }
          ]
        }
        """);

        var applyC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["apply", specPath, "-o", workRoot, "--json"], applyC, appData));
        string wsId, storageDir;
        using (var doc = JsonDocument.Parse(applyC.StandardOutput))
        {
            var data = doc.RootElement.GetProperty("data");
            wsId = data.GetProperty("targetId").GetString()!;
            storageDir = data.GetProperty("storageDirectory").GetString()!;
        }

        // Capture pre-save canonical spec + bit-for-bit DB and assets snapshot
        var preSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", storageDir, "--view", "spec", "--json"], preSpecC, appData));

        string artCompId, textBlockId, mcqQId;
        using (var preDoc = JsonDocument.Parse(preSpecC.StandardOutput))
        {
            var idMap = preDoc.RootElement.GetProperty("data").GetProperty("idMap");
            artCompId = idMap.GetProperty("components")[0].GetProperty("id").GetString()!;
            textBlockId = idMap.GetProperty("components")[0].GetProperty("blocks")[0].GetProperty("id").GetString()!;
            mcqQId = idMap.GetProperty("components")[1].GetProperty("questions")[0].GetProperty("id").GetString()!;
        }

        SqliteConnection.ClearAllPools();
        var dbPath = Path.Combine(storageDir, $"{wsId}.db");
        var preDbBytes = await File.ReadAllBytesAsync(dbPath);
        var assetsDir = Path.Combine(storageDir, "assets");
        var preAssets = SnapshotDirectoryBytes(assetsDir);

        // Build failing mid-batch Edit Mode save (step 0 adds a new image & mutates links; step 1 mutates text & MCQ; step 2 fails validation)
        var stageDir = _fx.SubDir("rb_stage");
        await TestAssets.WritePngAsync(Path.Combine(stageDir, "should_be_removed.png"), [0xAA, 0xBB, 0xCC]);
        var badOpsPath = Path.Combine(stageDir, "failing_ops.json");
        await File.WriteAllTextAsync(badOpsPath, JsonSerializer.Serialize(new object[]
        {
            new
            {
                op = "patch",
                addr = artCompId,
                data = new
                {
                    links = new object[]
                    {
                        new { id = "temp-card", title = "Temp", text = "Should roll back.", imagePath = "should_be_removed.png" }
                    }
                }
            },
            new
            {
                op = "patch",
                addr = textBlockId,
                data = new { text = "Mutated text that must NOT persist." }
            },
            new
            {
                op = "patch",
                addr = mcqQId,
                data = new { unknownInvalidField = "boom" }
            }
        }));

        var failC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["batch", badOpsPath, "--json"], failC, appData));
        Assert.Contains("rolled back", failC.StandardError, StringComparison.OrdinalIgnoreCase);

        // Verify bit-for-bit restoration of DB and assets/
        SqliteConnection.ClearAllPools();
        var postDbBytes = await File.ReadAllBytesAsync(dbPath);
        Assert.Equal(preDbBytes, postDbBytes);

        var postAssets = SnapshotDirectoryBytes(assetsDir);
        Assert.Equal(preAssets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase), postAssets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
        foreach (var (fileName, bytes) in preAssets)
            Assert.Equal(bytes, postAssets[fileName]);

        // Verify logical spec + links match pre-save state identically
        var postSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["get", storageDir, "--view", "spec", "--json"], postSpecC, appData));
        Assert.Equal(preSpecC.StandardOutput, postSpecC.StandardOutput);
    }

    private static Dictionary<string, byte[]> SnapshotDirectoryBytes(string directory)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory)) return result;
        foreach (var file in Directory.EnumerateFiles(directory))
            result[Path.GetFileName(file)] = File.ReadAllBytes(file);
        return result;
    }
}
