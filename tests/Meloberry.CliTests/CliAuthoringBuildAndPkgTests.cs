using Meloberry.Application.Pdf.Documents;
using Meloberry.Application.Workspaces;
using Meloberry.Cli.Abstractions;
using Meloberry.Cli.Hosting;
using Meloberry.Domain.Analytics;
using Meloberry.Domain.ContentSpecs.Ir;
using Meloberry.Domain.ContentSpecs;
using Meloberry.Domain.Workspaces;
using Meloberry.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text;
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
    public async Task PythonBuilderSdk_All18Specs_EndToEndSmokeTest()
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

[Collection("CwdTests")]
public sealed class CliMediaLayoutAndPdfValidationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_phase3_5");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase3_MediaValidation_PaginationParity_And_MarkdownPruneProtection()
    {
        var createC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Media", "--topic", "Validation", "--title", "Phase3 Media", "--json"], createC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(createC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var filesDir = _fx.SubDir("media_files");
        var img1 = Path.Combine(filesDir, "img1.png");
        var img2 = Path.Combine(filesDir, "img2.png");
        var pdfFile = Path.Combine(filesDir, "sample.pdf");
        var txtFile = Path.Combine(filesDir, "plain.txt");
        await TestAssets.WritePngAsync(img1);
        await TestAssets.WritePngAsync(img2, extraSuffix: [0x01, 0x02]);
        await File.WriteAllBytesAsync(pdfFile, BuildSamplePdfBytes());
        await File.WriteAllTextAsync(txtFile, "plain text");

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var upload = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Orchestration.UploadSessionAssetHandler>();
        var library = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.GetMediaLibraryHandler>();
        var optimize = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.OptimizeMediaImageHandler>();

        // VER-37: invalid role rejected
        var badRoleRes = await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, img1, Role: "banana"));
        Assert.False(badRoleRes.IsSuccess);
        Assert.Contains("Media.InvalidRole", badRoleRes.Error!.Code);

        // Upload 2 images and 1 PDF
        Assert.True((await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, img1, Role: "asset"))).IsSuccess);
        Assert.True((await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, img2, Role: "asset"))).IsSuccess);
        var upPdfRes = await upload.HandleAsync(new Meloberry.Application.Orchestration.UploadSessionAssetCommand(sessionId, pdfFile, Role: "source"));
        Assert.True(upPdfRes.IsSuccess, upPdfRes.Error?.Description);
        var pdfSha = upPdfRes.Value.Sha256;

        // Media library filtering by MediaKind & SessionId
        var imgLib = await library.HandleAsync(new Meloberry.Application.Media.GetMediaLibraryQuery(MediaKind: "image"));
        Assert.Equal(2, imgLib.Assets.Count);
        var missingLib = await library.HandleAsync(new Meloberry.Application.Media.GetMediaLibraryQuery(SessionId: "Session_NONEXISTENT"));
        Assert.Empty(missingLib.Assets);
        var sessionLib = await library.HandleAsync(new Meloberry.Application.Media.GetMediaLibraryQuery(SessionId: sessionId));
        Assert.Equal(3, sessionLib.Assets.Count);

        // VER-67: optimize PDF returns Media.NotAnImage
        var optPdfRes = await optimize.HandleAsync(new Meloberry.Application.Media.OptimizeMediaImageCommand(Sha256: pdfSha));
        Assert.False(optPdfRes.IsSuccess);
        Assert.Contains("Media.NotAnImage", optPdfRes.Error!.Code);

        // VER-35: optimize .txt returns Media.InvalidImage
        var optTxtRes = await optimize.HandleAsync(new Meloberry.Application.Media.OptimizeMediaImageCommand(FilePath: txtFile));
        Assert.False(optTxtRes.IsSuccess);
        Assert.Contains("Media.InvalidImage", optTxtRes.Error!.Code);
    }

    [Fact]
    public async Task Phase4_BuildAndReviewThemeGuards_And_LayoutResetInheritance()
    {
        var ws = _fx.SubDir("p4_ws");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Theme Guard Session",
              "components": [{ "id": "a1", "kind": "article", "title": "A", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Hello." } }] }]
            }
            """);

        // VER-46: invalid theme rejected across build and review build
        foreach (var argv in new[]
        {
            new[] { "build", irPath, "--theme", "neon", "--json" },
            new[] { "review", "build", "--theme", "neon", "--json" }
        })
        {
            var c = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
        }

        // VER-18: layout reset preserves Tier-1 article override (verified directly via Application handlers used by Studio)
        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var setLayout = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Layouts.SetLayoutPropertyHandler>();
        var resetLayout = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Layouts.ResetLayoutProfileHandler>();
        var getLayout = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Layouts.GetLayoutBoundsHandler>();

        Assert.True((await setLayout.HandleAsync(new Meloberry.Application.Layouts.SetLayoutPropertyCommand("article", "blockSpacingPx", "36"))).IsSuccess);
        Assert.True((await setLayout.HandleAsync(new Meloberry.Application.Layouts.SetLayoutPropertyCommand("callout", "blockSpacingPx", "24"))).IsSuccess);
        Assert.True((await resetLayout.HandleAsync(new Meloberry.Application.Layouts.ResetLayoutProfileCommand("callout"))).IsSuccess);
        var calloutBounds = await getLayout.HandleAsync(new Meloberry.Application.Layouts.GetLayoutBoundsQuery("callout"));
        Assert.True(calloutBounds.IsSuccess);
        Assert.Equal("36", calloutBounds.Value.Properties.First(p => p.Property == "blockSpacingPx").CurrentValue);
    }

    [Fact]
    public async Task Phase5_PdfValidation_Offline_And_JsonHygiene()
    {
        var prevOffline = Environment.GetEnvironmentVariable("MBY_OFFLINE");
        Environment.SetEnvironmentVariable("MBY_OFFLINE", "1");
        try
        {
            var ws = _fx.SubDir("pdf_p5_ws");
            var pdfPath = Path.Combine(ws, "sample_p5.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildSamplePdfBytes());
            var badPdf = Path.Combine(ws, "not_a_pdf.pdf");
            await File.WriteAllTextAsync(badPdf, "this is not a pdf");

            // VER-08: missing & non-PDF files fail immediately without triggering downloads; outline accepts --offline
            var missC = new TestConsole();
            Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "extract", Path.Combine(ws, "missing.pdf"), "--workspace", ws, "--offline", "--json"], missC, _fx.AppDataDir));
            var badPdfC = new TestConsole();
            Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "outline", badPdf, "--workspace", ws, "--offline", "--json"], badPdfC, _fx.AppDataDir));

            // Index valid PDF via Application handler (pdf index moved to Studio)
            string docId;
            using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
            using (var scope = sp.CreateScope())
            {
                var ingest = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Media.IngestPdfWithCacheHandler>();
                var idxRes = await ingest.HandleAsync(new Meloberry.Application.Media.IngestPdfWithCacheCommand(pdfPath, ws, Offline: true));
                Assert.True(idxRes.IsSuccess, idxRes.Error?.Description);
                docId = idxRes.Value.Summary.DocumentId;
            }

            // VER-11: pdf unpack --json writes 0 bytes to stderr
            var unpackC = new TestConsole();
            Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
                ["pdf", "unpack", pdfPath, "--workspace", ws, "--pattern", "single", "--offline", "--json"], unpackC, _fx.AppDataDir));
            Assert.Equal(string.Empty, unpackC.StandardError);

            // VER-20, VER-23, VER-24, VER-87: invalid pages/flags/conflicts fail rc=2
            foreach (var argv in new[]
            {
                new[] { "pdf", "extract", docId, "--workspace", ws, "--obfuscate-labels", "--emit-boxes-json", "--json" },
                new[] { "pdf", "extract", docId, "--workspace", ws, "--emit-boxes-yaml", "--json" },
                new[] { "pdf", "render", docId, "--pages", "1,,2", "--json" },
                new[] { "pdf", "unpack", pdfPath, "--workspace", ws, "--split-level", "5", "--json" }
            })
            {
                var c = new TestConsole();
                Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(argv, c, _fx.AppDataDir));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MBY_OFFLINE", prevOffline);
        }
    }

    private static byte[] BuildSamplePdfBytes()
    {
        var rgbPixels = new byte[16 * 16 * 3];
        for (int i = 0; i < rgbPixels.Length; i += 3)
        {
            rgbPixels[i] = 45;
            rgbPixels[i + 1] = 120;
            rgbPixels[i + 2] = 220;
        }

        byte[] compressedImg;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(rgbPixels, 0, rgbPixels.Length);
            compressedImg = ms.ToArray();
        }

        string p1Content =
            "BT /F1 18 Tf 72 720 Td (Chapter 1: System Architecture) Tj ET\n" +
            "BT /F1 11 Tf 72 695 Td (This chapter introduces the core pipeline components.) Tj ET\n" +
            "q 220 0 0 160 80 500 cm /Im1 Do Q\n" +
            "BT /F1 11 Tf 82 478 Td (Fig. 2.1: Sample Architecture) Tj ET\n";

        using var pdf = new MemoryStream();
        void WriteAscii(string s)
        {
            var b = Encoding.Latin1.GetBytes(s);
            pdf.Write(b, 0, b.Length);
        }

        WriteAscii("%PDF-1.4\n");
        var offsets = new List<long>();
        void BeginObj(int id)
        {
            offsets.Add(pdf.Position);
            WriteAscii($"{id} 0 obj\n");
        }

        BeginObj(1); WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        BeginObj(2); WriteAscii("<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 612 792] >>\nendobj\n");
        BeginObj(3); WriteAscii("<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> /XObject << /Im1 6 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        BeginObj(4); WriteAscii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        BeginObj(5); WriteAscii($"<< /Length {Encoding.Latin1.GetByteCount(p1Content)} >>\nstream\n{p1Content}endstream\nendobj\n");
        BeginObj(6); WriteAscii($"<< /Type /XObject /Subtype /Image /Width 16 /Height 16 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressedImg.Length} >>\nstream\n");
        pdf.Write(compressedImg, 0, compressedImg.Length);
        WriteAscii("\nendstream\nendobj\n");

        long xrefOffset = pdf.Position;
        WriteAscii($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) WriteAscii($"{off:D10} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return pdf.ToArray();
    }
}

[Collection("CwdTests")]
public sealed class CliPackagingAndReviewParityTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_phase6_8");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Phase6_PackagingIntegrity_CoursePackEdit_BuildPreview_Verify_And_SessionDiagnostics()
    {
        var srcDir = _fx.SubDir("p6_src");
        var ir1 = Path.Combine(srcDir, "s1.json");
        var ir2 = Path.Combine(srcDir, "s2.json");
        const string validIrTemplate = """
            {
              "schemaVersion": "0.0",
              "title": "__TITLE__",
              "components": [
                {
                  "id": "art_1",
                  "kind": "article",
                  "title": "Notes",
                  "specs": [
                    { "id": "txt_1", "topic": "text", "data": { "text": "Deterministic study content." } }
                  ]
                }
              ]
            }
            """;
        await File.WriteAllTextAsync(ir1, validIrTemplate.Replace("__TITLE__", "Session One"));
        await File.WriteAllTextAsync(ir2, validIrTemplate.Replace("__TITLE__", "Session Two"));

        using var cwd = _fx.PushCwd(_fx.SubDir("p6_cwd"));

        // Build two persisted sessions
        var b1 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", _fx.SubDir("web1"), "--save-session", "--json"], b1, _fx.AppDataDir));
        var sid1 = JsonDocument.Parse(b1.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var b2 = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir2, "-o", _fx.SubDir("web2"), "--save-session", "--json"], b2, _fx.AppDataDir));
        var sid2 = JsonDocument.Parse(b2.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        // VER-85: duplicate session IDs in pkg export rejected
        var dupExportC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid1, sid1, "-o", Path.Combine(_fx.TempRoot, "dup.mbypkg"), "--json"], dupExportC, _fx.AppDataDir));
        Assert.Contains("Package.DuplicateSessionId", dupExportC.StandardError);

        // Export single session package + verify InspectPackageHandler (Studio) passes and detects tampering
        var singlePkg = Path.Combine(_fx.TempRoot, "single.mbypkg");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid1, "-o", singlePkg, "--json"], new TestConsole(), _fx.AppDataDir));

        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var inspectHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Packaging.InspectPackageHandler>();
            var okRes = await inspectHandler.HandleAsync(new Meloberry.Application.Packaging.InspectPackageQuery(singlePkg, CheckConflicts: true));
            Assert.True(okRes.IsSuccess && okRes.Value.IntegrityVerified);

            // VER-17: tampered workspace.json fails integrity verification
            var tamperedWsPkg = Path.Combine(_fx.TempRoot, "tampered_ws.mbypkg");
            await WorkspaceTestFixture.MutateZipAsync(singlePkg, tamperedWsPkg, async zip =>
            {
                var raw = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "workspace.json");
                await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, "workspace.json", raw.Replace("Session One", "Hacked One"));
            });
            var tampWsRes = await inspectHandler.HandleAsync(new Meloberry.Application.Packaging.InspectPackageQuery(tamperedWsPkg, CheckConflicts: true));
            Assert.True(tampWsRes.IsSuccess);
            Assert.False(tampWsRes.Value.IntegrityVerified);

            // VER-85: tampered manifest.json metadata also fails integrity verification
            var tamperedManifestPkg = Path.Combine(_fx.TempRoot, "tampered_manifest.mbypkg");
            await WorkspaceTestFixture.MutateZipAsync(singlePkg, tamperedManifestPkg, async zip =>
            {
                var raw = await WorkspaceTestFixture.ReadZipEntryTextAsync(zip, "manifest.json");
                await WorkspaceTestFixture.ReplaceZipEntryTextAsync(zip, "manifest.json", raw.Replace("Session One", "Spoofed Title"));
            });
            var tampManRes = await inspectHandler.HandleAsync(new Meloberry.Application.Packaging.InspectPackageQuery(tamperedManifestPkg, CheckConflicts: true));
            Assert.True(tampManRes.IsSuccess);
            Assert.False(tampManRes.Value.IntegrityVerified);
        }

        // VER-16: Course Pack rejected cleanly by pkg open-for-edit without leaking workspace
        var coursePkg = Path.Combine(_fx.TempRoot, "course.mbypkg");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sid1, sid2, "--title", "Dual Pack", "-o", coursePkg, "--json"], new TestConsole(), _fx.AppDataDir));
        var openCourseWs = Path.Combine(_fx.TempRoot, "should_not_create_course_edit");
        var openCourseC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "open-for-edit", coursePkg, "-o", openCourseWs, "--json"], openCourseC, _fx.AppDataDir));
        Assert.Contains("Package.CoursePackUnsupportedForSingleEdit", openCourseC.StandardError);
        Assert.False(Directory.Exists(openCourseWs));

        // VER-51: build --single-file --json succeeds and --preview is rejected
        var singleHtml = Path.Combine(_fx.TempRoot, "portable_preview.html");
        var singleC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", singleHtml, "--single-file", "--json"], singleC, _fx.AppDataDir));
        Assert.True(File.Exists(singleHtml));
        using (var singleDoc = JsonDocument.Parse(singleC.StandardOutput))
        {
            var data = singleDoc.RootElement.GetProperty("data");
            Assert.True(data.TryGetProperty("targetId", out _));
            Assert.True(data.TryGetProperty("webOutputPath", out _));
        }

        var prevRejectC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", singleHtml, "--single-file", "--preview", "--json"], prevRejectC, _fx.AppDataDir));

        // Obsolete --sync-draft flag is rejected cleanly
        var syncBuildC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["build", sid1, "-o", _fx.SubDir("web1_sync"), "--sync-draft", "--json"], syncBuildC, _fx.AppDataDir));
        Assert.Contains("Cli.ParseError", syncBuildC.StandardError);

        // VER-52: VerifyWebAppHandler --static-only fails on sabotaged index.html (standalone verify verb removed; build --verify is CLI owner)
        var sabWebDir = _fx.SubDir("sabotaged_web");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", ir1, "-o", sabWebDir, "--verify", "--static-only", "--json"], new TestConsole(), _fx.AppDataDir));
        await File.WriteAllTextAsync(Path.Combine(sabWebDir, "index.html"), "<!doctype html><html><body><h1>Empty</h1></body></html>");
        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var verifyHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Verification.VerifyWebAppHandler>();
            var sabRes = await verifyHandler.HandleAsync(new Meloberry.Application.Verification.VerifyWebAppCommand(sabWebDir, StaticOnly: true));
            Assert.True(sabRes.IsSuccess, sabRes.Error?.Description);
            Assert.False(sabRes.Value.Passed);
            Assert.Contains(sabRes.Value.BrokenAssets, msg => msg.Contains("styles.css", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(sabRes.Value.BrokenAssets, msg => msg.Contains("app.js", StringComparison.OrdinalIgnoreCase));

            // VER-56: invalid MBY_BROWSER_PATH fails instead of silently falling back
            var prevBrowserEnv = Environment.GetEnvironmentVariable("MBY_BROWSER_PATH");
            try
            {
                Environment.SetEnvironmentVariable("MBY_BROWSER_PATH", Path.Combine(_fx.TempRoot, "nonexistent_browser.exe"));
                var badBrowserRes = await verifyHandler.HandleAsync(new Meloberry.Application.Verification.VerifyWebAppCommand(_fx.SubDir("web1"), StaticOnly: false));
                Assert.False(badBrowserRes.IsSuccess);
                Assert.Equal("Verify.BrowserNotFound", badBrowserRes.Error!.Code);
                Assert.Contains("MBY_BROWSER_PATH", badBrowserRes.Error.Description);
            }
            finally
            {
                Environment.SetEnvironmentVariable("MBY_BROWSER_PATH", prevBrowserEnv);
            }
        }

        // VER-66 & VER-88: session create validates preset & title before creating directories
        var sessionsRoot = Path.Combine(_fx.AppDataDir, "sessions");
        var beforeCount = Directory.Exists(sessionsRoot) ? Directory.GetDirectories(sessionsRoot).Length : 0;
        var badPresetC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Test", "--topic", "Preset", "--preset", "no_such_preset", "--json"], badPresetC, _fx.AppDataDir));
        var badTitleC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Test", "--topic", "Title", "--title", "../../evil", "--json"], badTitleC, _fx.AppDataDir));
        Assert.Contains("Session.InvalidTitle", badTitleC.StandardError);
        var afterCount = Directory.Exists(sessionsRoot) ? Directory.GetDirectories(sessionsRoot).Length : 0;
        Assert.Equal(beforeCount, afterCount);

        // VER-70 & VER-71: newly created session immediately has <SessionId>.db; deleting storage is detected by info & update
        var newSessC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Test", "--topic", "EmptySess", "--title", "Empty Session", "--json"], newSessC, _fx.AppDataDir));
        var emptySid = JsonDocument.Parse(newSessC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        var checkEmptyC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["check", emptySid, "--json"], checkEmptyC, _fx.AppDataDir));

        Directory.Delete(Path.Combine(sessionsRoot, emptySid), recursive: true);
        var infoMissingDirC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "info", emptySid, "--json"], infoMissingDirC, _fx.AppDataDir));
        using (var infoDoc = JsonDocument.Parse(infoMissingDirC.StandardOutput))
        {
            var data = infoDoc.RootElement.GetProperty("data");
            Assert.Equal(emptySid, data.GetProperty("sessionId").GetString());
            Assert.Contains("missing on disk", data.GetProperty("diagnosticError").GetString(), StringComparison.OrdinalIgnoreCase);
        }

        var updateMissingDirC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "update", emptySid, "--title", "Renamed", "--json"], updateMissingDirC, _fx.AppDataDir));
        Assert.Contains("Session.StorageMissing", updateMissingDirC.StandardError);

        // VER-84: check on missing file returns NotFound
        var checkMissingC = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["check", Path.Combine(_fx.SubDir("no_file_dir"), "missing.json"), "--json"], checkMissingC, _fx.AppDataDir));
    }

    [Fact]
    public async Task Phase7And8_SpecReviewRoundTrip_TopicParity_Prime_Review_And_HelpCopy()
    {
        // VER-12: round-trip example from 'spec review --json' into 'review ingest -' yields cardsUpdated > 0
        var specReviewC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "review", "--json"], specReviewC, _fx.AppDataDir));
        string reviewExampleJson;
        using (var doc = JsonDocument.Parse(specReviewC.StandardOutput))
        {
            var schema = doc.RootElement.GetProperty("data").GetProperty("schemas")[0];
            reviewExampleJson = schema.GetProperty("example").GetRawText();
        }

        // Seed a real managed session matching the example slide refKey so N1-40/N2-23 target validation passes
        var reviewSeedWs = _fx.SubDir("ver12_review_seed");
        await TestAssets.WritePngAsync(Path.Combine(reviewSeedWs, "assets", "fig.png"));
        var reviewSeedJson = Path.Combine(reviewSeedWs, "session.json");
        await File.WriteAllTextAsync(reviewSeedJson, """
            {
              "schemaVersion": "0.0",
              "title": "Cardiology Review",
              "subject": "Cardiology",
              "topic": "Review",
              "components": [
                {
                  "id": "quiz_1",
                  "kind": "quiz",
                  "title": "Quiz 1",
                  "specs": [
                    {
                      "id": "relabel_1",
                      "topic": "relabel",
                      "data": {
                        "imagePath": "assets/fig.png",
                        "mode": "bank",
                        "boxes": [{ "label": "Selectin", "rect": [0.1, 0.1, 0.2, 0.2] }]
                      }
                    }
                  ]
                }
              ]
            }
            """);
        var seedSaveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", reviewSeedJson, "--json"], seedSaveC, _fx.AppDataDir));
        var seededWsId = JsonDocument.Parse(seedSaveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;
        var seededReviewExampleJson = reviewExampleJson
            .Replace("Session_20261201_120000_001", seededWsId, StringComparison.Ordinal)
            .Replace("quiz_1.relabel_1", "relabel_1", StringComparison.Ordinal);

        var ingestExC = new TestConsole(seededReviewExampleJson);
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["review", "ingest", "-", "--json"], ingestExC, _fx.AppDataDir));
        using (var ingDoc = JsonDocument.Parse(ingestExC.StandardOutput))
        {
            Assert.True(ingDoc.RootElement.GetProperty("data").GetProperty("cardsUpdated").GetInt32() > 0);
        }

        // VER-13: spec pkg reflects actual CLI subcommands (no export-course)
        var specPkgC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "pkg", "--json"], specPkgC, _fx.AppDataDir));
        Assert.Contains("open-for-edit", specPkgC.StandardOutput);
        Assert.DoesNotContain("export-course", specPkgC.StandardOutput);

        // VER-29: bare spec & prime expose all 26 topics (including 'review', excluding removed 'layouts'/'analyze')
        var bareSpecC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "--quiet", "--json"], bareSpecC, _fx.AppDataDir));
        var specTopics = JsonDocument.Parse(bareSpecC.StandardOutput).RootElement
            .GetProperty("data").GetProperty("topics").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Contains("review", specTopics);
        Assert.Contains("free-recall", specTopics);
        Assert.DoesNotContain("layouts", specTopics);
        Assert.DoesNotContain("analyze", specTopics);
        Assert.Equal(27, specTopics.Count);

        var docsWs = _fx.SubDir("prime_docs_ws");
        var customAgents = Path.Combine(docsWs, "CUSTOM_GUIDE.md");
        var primeDocsC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["prime", "--workspace", docsWs, "-o", customAgents, "--json"], primeDocsC, _fx.AppDataDir));
        using (var primeDoc = JsonDocument.Parse(primeDocsC.StandardOutput))
        {
            var data = primeDoc.RootElement.GetProperty("data");
            Assert.Equal(27, data.GetProperty("specTopics").GetArrayLength());
            // VER-26: exportedFiles[0] reports actual custom output filename, not hardcoded AGENTS.md
            Assert.Equal("CUSTOM_GUIDE.md", data.GetProperty("exportedFiles")[0].GetString());
            Assert.Contains("CUSTOM_GUIDE.md", data.GetProperty("guide").GetString());
        }

        // VER-27, VER-28, VER-61: spec human --schema + topic, empty topic, invalid subtype
        var specSchemaTopicC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["spec", "mcq", "--schema"], specSchemaTopicC, _fx.AppDataDir));
        Assert.Contains("[mcq]", specSchemaTopicC.StandardOutput);
        Assert.Contains("sessionIrJsonSchema", specSchemaTopicC.StandardOutput);

        var emptyTopicC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["spec", "", "--json"], emptyTopicC, _fx.AppDataDir));
        Assert.Contains("Schema.InvalidTopic", emptyTopicC.StandardError);

        var badSubtypeC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["spec", "mcq", "--subtype", "totally_bogus", "--json"], badSubtypeC, _fx.AppDataDir));
        Assert.Contains("Schema.UnknownSubtype", badSubtypeC.StandardError);

        // VER-31, VER-32, VER-57, VER-88: BuildAgentPromptHandler mode/role/plain-text/direct-invalid checks (handler kept for Studio)
        var promptCreateC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["session", "create", "--subject", "Prompt", "--topic", "Checks", "--title", "Prompt Check", "--json"], promptCreateC, _fx.AppDataDir));
        var promptSid = JsonDocument.Parse(promptCreateC.StandardOutput).RootElement.GetProperty("data").GetProperty("sessionId").GetString()!;

        using (var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir))
        using (var scope = sp.CreateScope())
        {
            var mutate = scope.ServiceProvider.GetRequiredService<MutateSessionAuthoringHandler>();
            var addComp = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
                new SessionMutation.AddComponent(ComponentKind.Quiz, "Q"), promptSid));
            Assert.True(addComp.IsSuccess, addComp.Error?.Description);
            using var badMcq = JsonDocument.Parse("""{"text":"Bad MCQ","options":[{"text":"Only 1","isCorrect":true}]}""");
            var addSpec = await mutate.HandleAsync(new MutateSessionAuthoringCommand(
                new SessionMutation.AddSpec(addComp.Value.TargetComponentId!, "mcq", 1, ContentMode: SpecContentMode.Data, Data: badMcq.RootElement.Clone()), promptSid));
            Assert.True(addSpec.IsSuccess, addSpec.Error?.Description);

            var promptHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.AgentBridge.BuildAgentPromptHandler>();
            Assert.False((await promptHandler.HandleAsync(new Meloberry.Application.AgentBridge.BuildAgentPromptQuery(SessionId: promptSid, Mode: ""))).IsSuccess);
            Assert.False((await promptHandler.HandleAsync(new Meloberry.Application.AgentBridge.BuildAgentPromptQuery(SessionId: promptSid, Mode: " direct "))).IsSuccess);
            Assert.False((await promptHandler.HandleAsync(new Meloberry.Application.AgentBridge.BuildAgentPromptQuery(SessionId: promptSid, Mode: "direct", EducatorRole: "Cardiologist"))).IsSuccess);

            var directRes = await promptHandler.HandleAsync(new Meloberry.Application.AgentBridge.BuildAgentPromptQuery(SessionId: promptSid, Mode: "direct", PlainText: true));
            Assert.True(directRes.IsSuccess, directRes.Error?.Description);
            var pt = directRes.Value.PlainText;
            Assert.Equal(pt.Length, directRes.Value.CharacterCount);
            Assert.Contains("1 invalid", pt);
            Assert.Contains("[INVALID CONTENT]", pt);
            Assert.Contains("- [!]", pt);
        }

        // VER-81: review ingest <dir> exits 2 when any file fails
        var batchAnalysisDir = _fx.SubDir("batch_analysis_dir");
        await File.WriteAllTextAsync(Path.Combine(batchAnalysisDir, "broken.analysis.json"), "{ not valid json");
        var batchIngestC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "ingest", batchAnalysisDir, "--json"], batchIngestC, _fx.AppDataDir));
        Assert.Contains("Analytics.PartialIngestFailure", batchIngestC.StandardError);

        // VER-50, VER-54: review option conflicts and empty -o
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "build", "--cram", "--kind", "mcq", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "build", "--leeches-only", "--json"], new TestConsole(), _fx.AppDataDir));
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["review", "export", "-o", "", "--json"], new TestConsole(), _fx.AppDataDir));

        // VER-88: review insights --quiet --prompt preserves remediationPrompt
        var qPromptC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["review", "insights", "--quiet", "--prompt", "--json"], qPromptC, _fx.AppDataDir));
        using (var qDoc = JsonDocument.Parse(qPromptC.StandardOutput))
        {
            Assert.True(qDoc.RootElement.GetProperty("data").TryGetProperty("remediationPrompt", out _));
        }

        // Phase 8 help & error copy checks
        var sessionHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "--help", "--json"], sessionHelpC, _fx.AppDataDir));
        Assert.DoesNotContain("--dir <folder>", sessionHelpC.StandardOutput);
        Assert.Contains("checkout", sessionHelpC.StandardOutput);

        var checkHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["check", "--help", "--json"], checkHelpC, _fx.AppDataDir));
        Assert.Contains("#c1", checkHelpC.StandardOutput);

        var presetApplyHelpC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["preset", "apply", "--help", "--json"], presetApplyHelpC, _fx.AppDataDir));
        Assert.Contains("preset apply", presetApplyHelpC.StandardOutput);
        Assert.Contains("--force", presetApplyHelpC.StandardOutput);
        Assert.Contains("destructive", presetApplyHelpC.StandardOutput, StringComparison.OrdinalIgnoreCase);

        var presetBadSubC = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["preset", "bogus", "--json"], presetBadSubC, _fx.AppDataDir));
        Assert.Contains("Unknown preset subcommand", presetBadSubC.StandardError);
    }
}

[Collection("CwdTests")]
public sealed class CliSubcommandValidationTests : IDisposable
{
    private readonly WorkspaceTestFixture _fx = new("mby_cli_qa_remediation");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task PerSubcommandValidation_RejectsCrossSubcommandOptions_AndAppDataConflict()
    {
        var c1 = new TestConsole();
        var exit1 = await CliApplicationRunner.ExecuteAsync(["pdf", "runtime", "status", "--obfuscate-labels", "--json"], c1, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, exit1);
        Assert.Contains("Cli.UnsupportedOption", c1.StandardError);

        var c2 = new TestConsole();
        var exit2 = await CliApplicationRunner.ExecuteAsync(["session", "list", "--single-file", "--json"], c2, _fx.AppDataDir);
        Assert.Equal(ExitCodes.ValidationError, exit2);
        Assert.Contains("Cli.UnsupportedOption", c2.StandardError);

        var c3 = new TestConsole();
        var exit3 = await CliApplicationRunner.ExecuteAsync(
            ["--version", "--app-data", _fx.SubDir("a1"), "--app-data-temp", _fx.SubDir("a2"), "--json"], c3);
        Assert.Equal(ExitCodes.ValidationError, exit3);
        Assert.Contains("Cli.InvalidArgs", c3.StandardError);
    }

    [Fact]
    public async Task CheckAndSessionSave_SupportCanonicalSessionJson_And_CanonicalErrorExitCodes()
    {
        var ws = _fx.SubDir("bp_ws");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Blueprint Session",
              "components": [
                {
                  "id": "quiz_1",
                  "kind": "quiz",
                  "title": "Check",
                  "specs": [
                    { "id": "m1", "topic": "mcq", "data": { "text": "Q?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                  ]
                }
              ]
            }
            """);

        var cBp = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["check", irPath, "--json"], cBp, _fx.AppDataDir));
        using (var doc = JsonDocument.Parse(cBp.StandardOutput))
        {
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("isReady").GetBoolean());
        }

        // Missing file -> Exit 3 (File.NotFound)
        var cMissing = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", Path.Combine(ws, "missing.json"), "--json"], cMissing, _fx.AppDataDir));
        Assert.Contains("File.NotFound", cMissing.StandardError);

        // Missing image -> Exit 3 (Asset.NotFound)
        var badImgPath = Path.Combine(ws, "missing_img.json");
        await File.WriteAllTextAsync(badImgPath, """
            {
              "schemaVersion": "0.0",
              "title": "Missing Img",
              "components": [{ "id": "art_1", "kind": "article", "title": "A", "specs": [{ "id": "img_1", "topic": "image", "data": { "imagePath": "assets/nope.png" } }] }]
            }
            """);
        var cImg = new TestConsole();
        Assert.Equal(ExitCodes.NotFound, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", badImgPath, "--json"], cImg, _fx.AppDataDir));
        Assert.Contains("Asset.NotFound", cImg.StandardError);

        // Path traversal -> Exit 2 (Asset.InvalidPath)
        var travPath = Path.Combine(ws, "trav_img.json");
        await File.WriteAllTextAsync(travPath, """
            {
              "schemaVersion": "0.0",
              "title": "Traversal Img",
              "components": [{ "id": "art_1", "kind": "article", "title": "A", "specs": [{ "id": "img_1", "topic": "image", "data": { "imagePath": "../../secret.png" } }] }]
            }
            """);
        var cTrav = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(
            ["session", "save", travPath, "--json"], cTrav, _fx.AppDataDir));
        Assert.Contains("Asset.InvalidPath", cTrav.StandardError);
    }

    [Fact]
    public async Task RemovedSpecIcons_And_ReviewConfig_AreRejected()
    {
        var sIcons = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["spec", "--icons", "--json"], sIcons, _fx.AppDataDir));
        Assert.Contains("Cli.ParseError", sIcons.StandardError);

        var rCfg = new TestConsole();
        Assert.Equal(ExitCodes.ValidationError, await CliApplicationRunner.ExecuteAsync(["review", "config", "--leech-threshold", "5", "--json"], rCfg, _fx.AppDataDir));
    }

    [Fact]
    public async Task PkgImport_DefaultsToManagedSessionsDir_NotCwd()
    {
        var ws = _fx.SubDir("pkg_imp_ws");
        var cwdDir = _fx.SubDir("pkg_imp_cwd");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Import Default Test",
              "components": [{ "id": "a1", "kind": "article", "title": "A", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Hello." } }] }]
            }
            """);

        var buildC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["build", irPath, "-o", Path.Combine(ws, "web"), "--save-session", "--json"], buildC, _fx.AppDataDir));
        var sessionId = JsonDocument.Parse(buildC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var pkgPath = Path.Combine(ws, "out.mbypkg");
        var expC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(
            ["pkg", "export", sessionId, "--platform", "desktop", "-o", pkgPath, "--json"], expC, _fx.AppDataDir));

        using var sp = CliApplicationRunner.BuildServiceProvider(_fx.AppDataDir);
        using var scope = sp.CreateScope();
        var importHandler = scope.ServiceProvider.GetRequiredService<Meloberry.Application.Packaging.ImportPackageHandler>();
        var impRes = await importHandler.HandleAsync(new Meloberry.Application.Packaging.ImportPackageCommand(pkgPath, null, Meloberry.Application.Packaging.PackageConflictPolicy.Copy));
        Assert.True(impRes.IsSuccess, impRes.Error?.Description);

        var importedDir = impRes.Value.StorageDirectory;
        var expectedSessionsRoot = Path.Combine(_fx.AppDataDir, "sessions");
        Assert.StartsWith(Path.GetFullPath(expectedSessionsRoot), Path.GetFullPath(importedDir), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetDirectories(cwdDir));
    }

    [Fact]
    public async Task ReviewInsights_ResolvesSessionWorkbench_ExcludesMasteredCards_And_PairsGroupedArticles()
    {
        var ws = _fx.SubDir("insights_ws");
        var irPath = Path.Combine(ws, "session.json");
        await File.WriteAllTextAsync(irPath, """
            {
              "schemaVersion": "0.0",
              "title": "Grouped Deck Insights",
              "components": [
                { "id": "art_acute", "kind": "article", "title": "Acute Inflammation", "specs": [{ "id": "t1", "topic": "text", "data": { "text": "Acute text." } }] },
                { "id": "art_repair", "kind": "article", "title": "Tissue Repair", "specs": [{ "id": "t2", "topic": "text", "data": { "text": "Repair text." } }] },
                { "id": "quiz_acute", "kind": "quiz", "title": "Acute Quiz", "specs": [
                  { "id": "q_weak", "topic": "mcq", "data": { "text": "Weak acute question?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } },
                  { "id": "q_mastered", "topic": "mcq", "data": { "text": "Mastered acute question?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                ] },
                { "id": "quiz_repair", "kind": "quiz", "title": "Repair Quiz", "specs": [
                  { "id": "q_rep", "topic": "mcq", "data": { "text": "Repair question?", "options": [{ "text": "A", "isCorrect": true }, { "text": "B", "isCorrect": false }] } }
                ] }
              ]
            }
            """);

        var saveC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "save", irPath, "--json"], saveC, _fx.AppDataDir));
        var sid = JsonDocument.Parse(saveC.StandardOutput).RootElement.GetProperty("data").GetProperty("targetId").GetString()!;

        var checkedOutDir = _fx.SubDir("insights_workbench");
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["session", "checkout", sid, "-o", checkedOutDir, "--json"], new TestConsole(), _fx.AppDataDir));

        var now = DateTimeOffset.UtcNow;
        var report = new SessionAnalysisReport(
            "1.0", sid, "Grouped Deck Insights",
            now.AddMinutes(-5).ToString("O"), now.ToString("O"), 300_000,
            new SessionAnalysisSummary(3, 1, 2, 0, 0, 0, new FlashcardRatingCounts(0, 0, 0, 0), 0),
            [
                new SlideAnalysisEntry(1, "s_1", "mcq", 5000, 1, 1, [2], [1], false, false, RefKey: "q_weak"),
                new SlideAnalysisEntry(2, "s_2", "mcq", 3000, 1, 0, [1], [1], true, true, RefKey: "q_mastered"),
                new SlideAnalysisEntry(3, "s_3", "mcq", 6000, 1, 1, [2], [1], false, false, RefKey: "q_rep")
            ],
            ["s_1", "s_3"]);

        var repPath = Path.Combine(ws, "run.analysis.json");
        await File.WriteAllTextAsync(repPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "ingest", repPath, "--json"], new TestConsole(), _fx.AppDataDir));

        // Resolve via checked-out workbench pointer (.meloberry-session)
        var insC = new TestConsole();
        Assert.Equal(ExitCodes.Success, await CliApplicationRunner.ExecuteAsync(["review", "insights", "--workspace", checkedOutDir, "--json"], insC, _fx.AppDataDir));
        using var doc = JsonDocument.Parse(insC.StandardOutput);
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(sid, data.GetProperty("workspaceFilter").GetString());
        var items = data.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());

        var refs = new Dictionary<string, string?>();
        foreach (var item in items.EnumerateArray())
            refs[item.GetProperty("refKey").GetString()!] = item.TryGetProperty("pairedArticleTitle", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

        Assert.DoesNotContain("q_mastered", refs.Keys);
        Assert.Equal("Acute Inflammation", refs["q_weak"]);
        Assert.Equal("Tissue Repair", refs["q_rep"]);
    }
}
