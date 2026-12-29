using System.Diagnostics;
using System.Text.Json;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Meloberry.CliTests;

[Collection("CwdTests")]
public sealed class CliAuthoringAndPackagingTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_authoring");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task SessionJson_CheckMultiError_ThenValidSaveAndBuildStaticOnly_WorksEndToEnd()
    {
        var ws = _fx.SubDir("json_e2e_ws");
        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(contentDir);
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(contentDir, "intro.md"), "## Hemostasis\n\nPrimary platelet plug formation.");

        // 1. Check with 2 scope errors -> returns BOTH errors at once without persisting
        var badJsonPath = Path.Combine(ws, "bad.json");
        await File.WriteAllTextAsync(badJsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Bad Session",
              "components": [
                {
                  "kind": "article",
                  "id": "a1",
                  "title": "Article 1",
                  "specs": [
                    { "id": "m1", "topic": "mechanism", "data": { "steps": [{ "orderGroup": 1, "text": "A" }, { "orderGroup": 2, "text": "B" }] } },
                    { "id": "d1", "topic": "diff", "data": { "mode": "fill", "headers": ["F", "A"], "rows": [["X", "{{Y}}"]] } }
                  ]
                }
              ]
            }
            """);

        var checkBadC = new TestConsole();
        var checkBadExit = await CliApplicationRunner.ExecuteAsync(
            ["check", badJsonPath, "--json"],
            checkBadC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, checkBadExit);
        var rawBad = string.IsNullOrWhiteSpace(checkBadC.StandardError) ? checkBadC.StandardOutput : checkBadC.StandardError;
        using (var doc = JsonDocument.Parse(rawBad))
        {
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.True(rawBad.Contains("m1", StringComparison.Ordinal) || rawBad.Contains("quiz", StringComparison.OrdinalIgnoreCase));
        }

        // 2. Valid session.json -> check passes, session save persists, and build --verify --static-only succeeds
        var validJsonPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(validJsonPath, """
            {
              "schemaVersion": "0.0",
              "title": "Hemostasis Module",
              "description": "Primary & secondary hemostasis",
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
                  "title": "Concept Check",
                  "specs": [
                    {
                      "id": "q_gp1b",
                      "topic": "mcq",
                      "data": {
                        "text": "Platelet adhesion receptor?",
                        "options": [
                          { "text": "GpIb", "isCorrect": true },
                          { "text": "GpIa", "isCorrect": false }
                        ],
                        "explanation": "GpIb binds vWF."
                      }
                    }
                  ]
                }
              ]
            }
            """);

        var checkOkC = new TestConsole();
        var checkOkExit = await CliApplicationRunner.ExecuteAsync(
            ["check", validJsonPath, "--json"],
            checkOkC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, checkOkExit);

        var saveC = new TestConsole();
        var saveExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "save", validJsonPath, "--json"],
            saveC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, saveExit);
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var outWeb = Path.Combine(ws, "dist_web");
        var buildC = new TestConsole();
        var buildExit = await CliApplicationRunner.ExecuteAsync(
            ["build", sid, "-o", outWeb, "--all-themes", "--verify", "--static-only", "--json"],
            buildC, _fx.AppDataDir);
        Assert.True(buildExit == ExitCodes.Success, $"build failed ({buildExit}): {buildC.StandardOutput}\n{buildC.StandardError}");
        Assert.True(File.Exists(Path.Combine(outWeb, "index.html")));
    }

    [Fact]
    public async Task PythonBuilderSdk_All19Specs_EndToEndSmokeTest()
    {
        var pythonExe = FindPythonExecutable();
        if (pythonExe is null)
            return; // Gracefully skip if Python 3 is not installed on PATH

        var ws = _fx.SubDir("py_sdk_e2e_ws");
        var primeC = new TestConsole();
        var primeExit = await CliApplicationRunner.ExecuteAsync(["prime", "--workspace", ws, "--json"], primeC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.Success, primeExit);

        var assetsDir = Path.Combine(ws, "assets");
        Directory.CreateDirectory(assetsDir);
        var pngPath = Path.Combine(assetsDir, "fig1.png");
        var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(pngPath, pngBytes);

        var contentDir = Path.Combine(ws, "content");
        Directory.CreateDirectory(contentDir);
        Directory.CreateDirectory(Path.Combine(ws, "assets"));
        await File.WriteAllTextAsync(Path.Combine(contentDir, "intro.md"), "## Overview\n\nAll 18 specs + caseStudy smoke test.");
        await File.WriteAllTextAsync(Path.Combine(contentDir, "file_table.md"), "| Col1 | Col2 |\n| --- | --- |\n| X | Y |");
        await File.WriteAllTextAsync(Path.Combine(contentDir, "file_callout.md"), "Callout loaded from file.");
        await File.WriteAllTextAsync(Path.Combine(contentDir, "file_link.md"), "Hover definition loaded from file.");

        var scriptPath = Path.Combine(ws, "build_study.py");
        await File.WriteAllTextAsync(scriptPath, """
            from mby_builder import Session, blank, error

            # Verify client-side validation catches missing assets, box note, pixel coords, empty case_study, and conflicts
            bad = Session("Bad Validation Check")
            with bad.article("Bad Art", id="Bad Comp!") as ba:
                ba.diagram_explore("assets/missing.png", boxes=[{"label": "A", "rect": [120, 40, 80, 30]}])
            with bad.quiz("Bad Quiz", id="q_bad") as bq:
                assert not hasattr(bq, "case"), "Legacy Quiz.case() must be removed in favor of Session.case_study()"
                bq.mcq("Prompt", [("A", True), ("B", False)], image="assets/no_such_img.png")
                bq.relabel("assets/fig1.png", boxes=[{"label": "P", "rect": [0.1, 0.1, 0.2, 0.2]}], include=["P"])
                fb_auto = bq.fill_blank(f"Auto ID uses component prefix: {blank('ok')}.")
                assert fb_auto == "q_bad_fill_blank_1", fb_auto
            with bad.case_study("Incomplete Case", id="cs_bad") as bcs:
                bcs.text("Only vignette text without any questions.")
            bad_errs = bad.validate()
            assert any("Component 'Bad Art': id" in e for e in bad_errs), bad_errs
            assert any("requires a non-empty 'note'" in e for e in bad_errs), bad_errs
            assert any("normalized 0..1" in e for e in bad_errs), bad_errs
            assert any("assets/missing.png" in e for e in bad_errs), bad_errs
            assert any("assets/no_such_img.png" in e for e in bad_errs), bad_errs
            assert any("'include' can only be used with 'masks'" in e for e in bad_errs), bad_errs
            assert any("at least 1 quiz question" in e for e in bad_errs), bad_errs

            s = Session("All 18 Specs + CaseStudy Smoke", description="End-to-end Python SDK verification")

            with s.article("All 7 Article Blocks", id="art_all") as a:
                a.text(file="content/intro.md", id="blk_text")
                a.image("assets/fig1.png", caption="Sample Figure", alt="Sample", id="blk_img")
                a.callout("clinical", "Clinical pearl text.", title="Pearl", id="blk_callout")
                a.callout("pearl", file="content/file_callout.md", title="From File", id="blk_callout_file")
                a.table("| A | B |\n| --- | --- |\n| 1 | 2 |", title="Table", hideable_cols=[2], sticky_first_col=True, id="blk_table")
                a.table(file="content/file_table.md", title="File Table", hideable_cols=[2], sticky_first_col=True, id="blk_table_file")
                a.diagram_explore("assets/fig1.png", boxes=[{"label": "Node A", "rect": [0.1, 0.1, 0.2, 0.2], "note": "Note A"}], id="blk_diag")
                a.reveal([("Step 1", "First detail"), ("Step 2", "Second detail")], show_first=True, id="blk_reveal")
                a.link("card_a", "Definition for card A.", title="Card A", id="blk_link")
                a.link("card_file", file="content/file_link.md", title="Card File", id="blk_link_file")

            with s.quiz("All 11 Quiz Questions", id="quiz_all") as q:
                q.mcq("Pick correct:", [("Right", True), ("Wrong", False)], explanation="Because.", id="q_mcq")
                q.flashcard("Front term", "Back definition", id="q_fc")
                q.fill_blank(f"Answer is {blank('sodium', aliases=['Na+'])}.", id="q_fb")
                q.assertion_reason("A statement.", "R statement.", "both-explain", id="q_ar")
                q.spot_error(f"The [left ventricle] pumps into {error('pulmonary artery', fix='aorta')}.", require_fix=True, id="q_se")
                q.diff("| Feature | A | B |\n| --- | --- | --- |\n| Speed | {{Fast}} | {{Slow}} |", mode="fill", id="q_diff")
                q.mechanism(["Step 1", "Step 2", "Step 3"], distractors=["Decoy"], id="q_mech")
                q.relabel("assets/fig1.png", boxes=[{"label": "Part A", "rect": [0.1, 0.1, 0.2, 0.2]}], prompt="Label:", mode="bank", style="blur", id="q_rel")
                q.classify({"Group A": ["Item 1"], "Group B": ["Item 2"]}, id="q_cls")
                q.match([("Term 1", "Def 1"), ("Term 2", "Def 2")], distractors=["Extra"], id="q_match")
                q.numeric("Compute 2+2:", answer=4, tolerance=0, tolerance_mode="absolute", unit="units", id="q_num")

            with s.case_study("Clinical Vignette", id="cs_all") as cs:
                cs.text("A 58-year-old presents with substernal chest pain.", id="cs_vig")
                cs.image("assets/fig1.png", caption="ECG", alt="ECG", id="cs_ecg")
                cs.mcq("Most likely artery?", [("LAD", True), ("RCA", False)], id="cs_mcq")
                cs.numeric("Normal heart rate lower bound?", answer=60, tolerance=5, tolerance_mode="absolute", unit="bpm", id="cs_num")

            assert s.validate() == []
            s.write("session.json")
            """);

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            WorkingDirectory = ws,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(scriptPath);
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert.True(proc.ExitCode == 0, $"python build_study.py failed ({proc.ExitCode}): {stdout}\n{stderr}");

        var manifestPath = Path.Combine(ws, "session.json");
        Assert.True(File.Exists(manifestPath));

        var checkC = new TestConsole();
        var checkExit = await CliApplicationRunner.ExecuteAsync(
            ["check", manifestPath, "--json"],
            checkC, _fx.AppDataDir);
        Assert.True(checkExit == ExitCodes.Success, $"check failed: {checkC.StandardOutput}\n{checkC.StandardError}");

        var saveC = new TestConsole();
        var saveExit = await CliApplicationRunner.ExecuteAsync(
            ["session", "save", manifestPath, "--json"],
            saveC, _fx.AppDataDir);
        Assert.True(saveExit == ExitCodes.Success, $"session save failed: {saveC.StandardOutput}\n{saveC.StandardError}");
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var outWeb = Path.Combine(ws, "dist_web");
        var buildC = new TestConsole();
        var buildExit = await CliApplicationRunner.ExecuteAsync(
            ["build", sid, "-o", outWeb, "--static-only", "--verify", "--json"],
            buildC, _fx.AppDataDir);
        Assert.True(buildExit == ExitCodes.Success, $"build failed: {buildC.StandardOutput}\n{buildC.StandardError}");
        Assert.True(File.Exists(Path.Combine(outWeb, "index.html")));
    }

    [Fact]
    public async Task CliPkg_Inspect_ExportCourse_AndConflictFlagsCopyAndOverwrite_WorkEndToEnd()
    {
        var ws = _fx.SubDir("cli_pkg_p3");
        using var cwd = _fx.PushCwd(ws);

        var s1Json = Path.Combine(ws, "s1.json");
        var s2Json = Path.Combine(ws, "s2.json");
        await File.WriteAllTextAsync(s1Json, """
            {
              "schemaVersion": "0.0",
              "title": "Course Part 1",
              "components": [{ "id": "a1", "kind": "article", "title": "Intro", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Part 1 body." } }] }]
            }
            """);
        await File.WriteAllTextAsync(s2Json, """
            {
              "schemaVersion": "0.0",
              "title": "Course Part 2",
              "components": [{ "id": "quiz_p2", "kind": "quiz", "title": "Quiz", "specs": [{ "id": "mcq_p2", "topic": "mcq", "data": { "text": "2+2?", "options": [{ "text": "4", "isCorrect": true }, { "text": "5", "isCorrect": false }] } }] }]
            }
            """);

        var b1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["build", s1Json, "-o", Path.Combine(ws, "w1"), "--save-session", "--json"], b1, _fx.AppDataDir));
        var s1Id = JsonDocument.Parse(b1.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var b2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["build", s2Json, "-o", Path.Combine(ws, "w2"), "--save-session", "--json"], b2, _fx.AppDataDir));
        var s2Id = JsonDocument.Parse(b2.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var coursePkg = Path.Combine(ws, "bundle.mbypkg");
        var expC = new TestConsole();
        var expExit = await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", s1Id, s2Id, "--title", "CLI Course", "-o", coursePkg, "--json"],
            expC, _fx.AppDataDir);
        Assert.True(expExit == ExitCodes.Success, $"pkg export course failed: {expC.StandardOutput}\n{expC.StandardError}");
        Assert.True(File.Exists(coursePkg));

        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var inspectHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Packaging.InspectPackageHandler>();
            var importHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Packaging.ImportPackageHandler>();

            var inspRes = await inspectHandler.HandleAsync(new Meloberry.Application.Packaging.InspectPackageQuery(coursePkg, IncludeCoverThumbnail: false, CheckConflicts: true));
            Assert.True(inspRes.IsSuccess, inspRes.Error?.Description);
            Assert.Equal("course", inspRes.Value.Kind);
            Assert.True(inspRes.Value.IntegrityVerified);
            Assert.Equal(2, inspRes.Value.Preview.SessionCount);

            // Default import fails on conflict
            var failRes = await importHandler.HandleAsync(new Meloberry.Application.Packaging.ImportPackageCommand(coursePkg, _fx.SubDir("imp_cli_fail"), Meloberry.Application.Packaging.PackageConflictPolicy.Fail));
            Assert.False(failRes.IsSuccess);
            Assert.Equal(Meloberry.Domain.Kernel.ErrorType.Conflict, failRes.Error!.Type);

            // Copy succeeds with remapped IDs
            var copyRes = await importHandler.HandleAsync(new Meloberry.Application.Packaging.ImportPackageCommand(coursePkg, _fx.SubDir("imp_cli_copy"), Meloberry.Application.Packaging.PackageConflictPolicy.Copy));
            Assert.True(copyRes.IsSuccess, copyRes.Error?.Description);
            Assert.Equal(2, copyRes.Value.Sessions!.Count);
            Assert.NotEqual(s1Id, copyRes.Value.ImportedId);

            // Overwrite succeeds in place
            var owRes = await importHandler.HandleAsync(new Meloberry.Application.Packaging.ImportPackageCommand(coursePkg, _fx.SubDir("imp_cli_ow"), Meloberry.Application.Packaging.PackageConflictPolicy.Overwrite));
            Assert.True(owRes.IsSuccess, owRes.Error?.Description);
        }

        // Single-file portable HTML export via CLI build --single-file --static-only (ephemeral by default)
        var singleHtmlOut = Path.Combine(ws, "handout.html");
        var sfC = new TestConsole();
        var sfExit = await CliApplicationRunner.ExecuteAsync(
            ["build", s1Json, "-o", singleHtmlOut, "--single-file", "--static-only", "--json"],
            sfC, _fx.AppDataDir);
        Assert.True(sfExit == ExitCodes.Success, $"build --single-file failed: {sfC.StandardOutput}\n{sfC.StandardError}");
        Assert.True(File.Exists(singleHtmlOut));
        var sfHtml = await File.ReadAllTextAsync(singleHtmlOut);
        Assert.Contains("id=\"readerControlsBtn\"", sfHtml);
        Assert.Contains("id=\"printSheetBtn\"", sfHtml);
        Assert.DoesNotContain("src=\"app.js\"", sfHtml);
    }

    [Fact]
    public async Task Phase2_Parity_LinkWarnings_InPlaceSessionSave_AttachSource_And_EphemeralBuild()
    {
        var ws = _fx.SubDir("phase2_ws");
        var pdfSource = Path.Combine(ws, "source_ch2.pdf");
        await File.WriteAllBytesAsync(pdfSource, "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n%%EOF\n"u8.ToArray());

        // 1. Cross-component duplicate ref is caught on session save / build
        var dupJson = Path.Combine(ws, "dup.json");
        await File.WriteAllTextAsync(dupJson, """
            {
              "schemaVersion": "0.0",
              "title": "Duplicate Ref Parity",
              "components": [
                { "id": "art_1", "kind": "article", "title": "Art 1", "specs": [{ "id": "reveal_1", "topic": "reveal", "data": { "steps": [{ "heading": "S1", "body": "B1" }] } }] },
                { "id": "art_2", "kind": "article", "title": "Art 2", "specs": [{ "id": "reveal_1", "topic": "reveal", "data": { "steps": [{ "heading": "S2", "body": "B2" }] } }] }
              ]
            }
            """);
        var dupSaveC = new TestConsole();
        var dupSaveExit = await CliApplicationRunner.ExecuteAsync(["session", "save", dupJson, "--json"], dupSaveC, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, dupSaveExit);
        Assert.Contains("Address.DuplicateRef", dupSaveC.StandardOutput + dupSaveC.StandardError);

        // 2. Unused link card surfaces non-blocking Lint.UnusedLinkCard warning
        var warnJson = Path.Combine(ws, "warn.json");
        await File.WriteAllTextAsync(warnJson, """
            {
              "schemaVersion": "0.0",
              "title": "Idempotent Study",
              "components": [
                {
                  "id": "art_1",
                  "kind": "article",
                  "title": "Art 1",
                  "specs": [
                    { "id": "art_1_text_1", "topic": "text", "data": { "text": "See [used](mby://card/used_card)." } },
                    { "id": "art_1_link_1", "topic": "link", "data": { "id": "used_card", "text": "Used hover definition." } },
                    { "id": "art_1_link_2", "topic": "link", "data": { "id": "orphan_card", "text": "Unreferenced hover definition." } }
                  ]
                },
                {
                  "id": "art_2",
                  "kind": "article",
                  "title": "Art 2",
                  "specs": [
                    { "id": "art_2_reveal_1", "topic": "reveal", "data": { "steps": [{ "heading": "Step", "body": "Detail" }] } }
                  ]
                }
              ]
            }
            """);

        // 3. One-shot mby build is ephemeral by default (0 sessions persisted)
        var ephOut = Path.Combine(ws, "eph_web");
        var ephC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["build", warnJson, "-o", ephOut, "--json"], ephC, _fx.AppDataDir));
        var listAfterEph = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "list", "--all", "--json"], listAfterEph, _fx.AppDataDir));
        Assert.Equal(0, JsonDocument.Parse(listAfterEph.StandardOutput).RootElement.GetProperty("data").GetProperty("count").GetInt32());

        // 4. session save creates session + attaches source; session save --session <id> updates in place; session save without --session creates a 2nd session
        var save1C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", warnJson, "--attach-source", pdfSource, "--json"],
            save1C, _fx.AppDataDir));
        using var save1Doc = JsonDocument.Parse(save1C.StandardOutput);
        var save1Data = save1Doc.RootElement.GetProperty("data");
        var sid1 = save1Data.GetProperty("targetId").GetString()!;
        Assert.Contains("Lint.UnusedLinkCard", save1C.StandardOutput);
        Assert.Equal("source_ch2.pdf", save1Data.GetProperty("attachedSources")[0].GetString());

        var checkSessC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["check", sid1, "--json"], checkSessC, _fx.AppDataDir));
        Assert.Contains("Lint.UnusedLinkCard", checkSessC.StandardOutput);

        var save2C = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", warnJson, "--session", sid1, "--json"],
            save2C, _fx.AppDataDir));
        var sid2 = JsonDocument.Parse(save2C.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;
        Assert.Equal(sid1, sid2);

        var listAfterSave2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "list", "--all", "--json"], listAfterSave2, _fx.AppDataDir));
        Assert.Equal(1, JsonDocument.Parse(listAfterSave2.StandardOutput).RootElement.GetProperty("data").GetProperty("count").GetInt32());

        var saveNewC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", warnJson, "--json"],
            saveNewC, _fx.AppDataDir));
        var sid3 = JsonDocument.Parse(saveNewC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;
        Assert.NotEqual(sid1, sid3);

        var listAfterNew = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "list", "--all", "--json"], listAfterNew, _fx.AppDataDir));
        Assert.Equal(2, JsonDocument.Parse(listAfterNew.StandardOutput).RootElement.GetProperty("data").GetProperty("count").GetInt32());
    }

    private static string? FindPythonExecutable()
    {
        foreach (var candidate in new[] { "python", "python3" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--version");
                using var p = Process.Start(psi);
                if (p is not null && p.WaitForExit(3000) && p.ExitCode == 0)
                    return candidate;
            }
            catch
            {
                // try next candidate
            }
        }
        return null;
    }
}
