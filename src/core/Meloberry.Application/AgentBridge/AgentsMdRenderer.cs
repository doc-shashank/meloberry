using System.Text;
using Meloberry.Application.ContentSpecs;

namespace Meloberry.Application.AgentBridge;

public sealed record AgentsMdRenderInput(
    string ExecutableName,
    string Version,
    string? WorkspacePath,
    IReadOnlyList<string>? ExtraSections = null,
    int CliCommandCount = 0);

public static class AgentsMdRenderer
{
    private const string Cmd = "mby";

    public static string Render(AgentsMdRenderInput input, IContentSpecRegistry specRegistry)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(specRegistry);

        var sb = new StringBuilder();
        sb.AppendLine("# AGENTS.md — Meloberry Workspace Contract");
        sb.AppendLine();
        sb.AppendLine($"Generated natively by **{input.ExecutableName} v{input.Version}**. Read the exported specification docs in `./docs/` and author study sessions using `./mby_builder.py` -> `./session.json`.");
        sb.AppendLine();

        AppendToolsetSection(sb, input, Cmd);
        AppendContractSection(sb, Cmd, specRegistry);
        AppendWorkflowSection(sb, Cmd);
        AppendDocsIndexSection(sb, Cmd, specRegistry);

        if (input.ExtraSections is { Count: > 0 })
        {
            foreach (var extra in input.ExtraSections.Where(s => !string.IsNullOrWhiteSpace(s)))
            {
                sb.AppendLine(extra.TrimEnd());
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    private static void AppendToolsetSection(StringBuilder sb, AgentsMdRenderInput input, string cmd)
    {
        sb.AppendLine("## 1. Workspace & Toolset");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(input.WorkspacePath))
        {
            sb.AppendLine($"- **Workspace Root**: `{input.WorkspacePath}`");
        }

        sb.AppendLine($"- **CLI Command**: `{cmd}` (always pass `--json` or set `MBY_AGENT=1`; default JSON is compact — add `--verbose` for full payloads or `--quiet` for minimal counts)");
        sb.AppendLine($"- **Python Builder SDK**: `./{WorkspaceDocsRenderer.BuilderSdkFileName}` (zero-dependency Python 3.10+ SDK)");
        sb.AppendLine($"- **Reference Docs**: `./{WorkspaceDocsRenderer.IndexDocPath}`, `./{WorkspaceDocsRenderer.PythonSdkDocPath}`, `./{WorkspaceDocsRenderer.ArticleBlocksDocPath}`, `./{WorkspaceDocsRenderer.QuizQuestionsDocPath}`");
        sb.AppendLine();
    }

    private static void AppendContractSection(StringBuilder sb, string cmd, IContentSpecRegistry specRegistry)
    {
        var blocks = specRegistry.All.Where(m => string.Equals(m.Category, "block", StringComparison.OrdinalIgnoreCase)).Select(m => $"`{m.Topic}`").ToList();
        var questions = specRegistry.All.Where(m => string.Equals(m.Category, "question", StringComparison.OrdinalIgnoreCase)).Select(m => $"`{m.Topic}`").ToList();

        sb.AppendLine("## 2. Execution Contract & Authoring Rules");
        sb.AppendLine();
        sb.AppendLine("- **Exit Codes**: `0` Ok, `1` IO/Error, `2` Lint/Validation, `3` NotFound, `4` Conflict, `5` Unauthorized.");
        sb.AppendLine("- **Strict Topic Scope**:");
        sb.AppendLine($"  - **Article blocks ({blocks.Count})** *(valid in `article` and `caseStudy`)*: {string.Join(", ", blocks)}.");
        sb.AppendLine($"  - **Quiz questions ({questions.Count})** *(valid in `quiz` and `caseStudy`)*: {string.Join(", ", questions)}.");
        sb.AppendLine("- **Curriculum Design**: Presets (`" + cmd + " preset list --json`) provide validated structural starters, not full textbook arcs. For large source material, outline your pedagogical modules (paired articles + quizzes) before authoring specs.");
        sb.AppendLine("- **WARNING — Destructive `preset apply`**: `" + cmd + " preset apply` replaces all existing components, blocks, questions, and link cards in scope with empty `PendingSpecs` placeholders. Overwriting authored content requires `--force` (blocked with exit `4` / `Preset.OverwriteRequiresForce` otherwise) and may lead to unintended outcomes.");
        sb.AppendLine("- **PDF Ligature & OCR Proofreading**: PDF-extracted captions and mask labels may contain font-ligature or OCR glitches (e.g., `fbrin` -> `fibrin`, `fow` -> `flow`). Always proofread and clean extracted text before embedding.");
        sb.AppendLine("- **Assets**: Any workspace-relative image or mask path works directly (`.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.bmp`, `.svg`), including `.meloberry/sources/<slug>/...` straight from `mby pdf unpack` or `assets/...`. Do NOT bulk-copy unused figures into `assets/`; `session save` and `build` automatically bundle only referenced images.");
        sb.AppendLine("- **Attaching Source PDFs**: `mby pdf unpack` and `mby pdf extract` extract text and figures locally without attaching the PDF to the session. To attach a source PDF to the session, pass `--attach-source <pdf>` on `mby session save` (or on `mby build` together with `--save-session` or `--session <id>`), or upload via Meloberry Studio.");
        sb.AppendLine();
    }

    private static void AppendWorkflowSection(StringBuilder sb, string cmd)
    {
        sb.AppendLine("## 3. Canonical Authoring & Validation Workflow");
        sb.AppendLine();
        sb.AppendLine("- **Target Container**: Study Session (Articles, Quizzes, & Case Studies)");
        sb.AppendLine($"- **Refresh Docs / SDK (if missing)**: `{cmd} prime --workspace . --json`");
        sb.AppendLine($"- **Step 1 — Author via Python SDK**: Write long prose/tables in `./content/*.md`, wire components & questions in `./build_study.py` using `from mby_builder import Session`, and run `python build_study.py` to emit `./session.json`.");
        sb.AppendLine($"- **Step 2 — Validate Session**: `{cmd} check ./session.json --json` *(exits `2` on any missing/invalid spec; pass `--readiness` for a non-failing completeness report)*");
        sb.AppendLine($"- **Step 3 — Save & Build**: `{cmd} session save ./session.json --json` *(saves the session, updating the checked-out session in place if linked)* -> `{cmd} build ./session.json --all-themes --verify --json` *(compiles & runs headless QA in one turn; pass `--skip-invalid` only for opt-in partial builds)*");
        sb.AppendLine($"- **Post-Study Remediation Loop**: Ingest exported attempt telemetry via `{cmd} review ingest <file|dir|-> --json`, inspect `.meloberry/study-summary.json` or run `{cmd} review insights --workspace . --limit 15 --json` to retrieve weak/leech prompts, recurring distractors, and missed sub-items -> strengthen explanations, callouts, or mnemonics in `build_study.py` / `./content/*.md` (preserving explicit component and spec `id=` values so spaced-repetition history stays linked) -> `{cmd} session save ./session.json --json` -> `{cmd} build --all-themes --verify --json`.");
        sb.AppendLine();
    }

    private static void AppendDocsIndexSection(StringBuilder sb, string cmd, IContentSpecRegistry specRegistry)
    {
        int blockCount = specRegistry.All.Count(m => string.Equals(m.Category, "block", StringComparison.OrdinalIgnoreCase));
        int questionCount = specRegistry.All.Count(m => string.Equals(m.Category, "question", StringComparison.OrdinalIgnoreCase));

        sb.AppendLine("## 4. Exported Specification Docs & Secondary Tools");
        sb.AppendLine();
        sb.AppendLine("Full definitions, subtypes, enums, good practices, and pitfalls are exported into `./docs/`:");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.IndexDocPath}`](./{WorkspaceDocsRenderer.IndexDocPath}) — Scope matrix & workflow overview");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.PythonSdkDocPath}`](./{WorkspaceDocsRenderer.PythonSdkDocPath}) — Complete `mby_builder.py` Python SDK API & examples");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.ArticleBlocksDocPath}`](./{WorkspaceDocsRenderer.ArticleBlocksDocPath}) — Exhaustive reference for all {blockCount} article blocks");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.QuizQuestionsDocPath}`](./{WorkspaceDocsRenderer.QuizQuestionsDocPath}) — Exhaustive reference for all {questionCount} quiz questions");
        sb.AppendLine($"- Quick terminal lookup: `{cmd} spec` (compact index), `{cmd} spec mcq relabel --json`, `{cmd} spec preset --json`, or `{cmd} spec --schema --json` (machine-readable JSON Schema).");
        sb.AppendLine();
        sb.AppendLine("### Secondary CLI Tools (discover flags on demand via `mby help <cmd> [subcmd] --json`)");
        sb.AppendLine($"- **Sessions & Taxonomy**: Run `{cmd} session taxonomy --json` first to reuse canonical Subject & Topic names before `{cmd} session create --subject \"<Subject>\" --topic \"<Topic>\" --title \"<Title>\" --json`. Inspect/export sessions with `{cmd} session list --json`, `{cmd} session info <sessionId> --json`, `{cmd} session export-ir <sessionId> -o ./session.json --json`, `{cmd} session checkout <sessionId> -o ./agent-work --json`.");
        sb.AppendLine($"- **Presets (validated blueprints)**: `{cmd} preset <list|show|apply|save|export|import|rm> --json` *(destructive overwrite guard on `apply`: `--force` required when authored content exists; use `mby spec preset --json` for schema)*.");
        sb.AppendLine($"- **Builds & Packages**: `{cmd} build --help --json` (owns `--verify`), `{cmd} pkg <export|open-for-edit> --help --json` *(use Meloberry Studio to inspect/import packages, delete sessions, or manage Vault uploads)*.");
        sb.AppendLine($"- **Attempt Telemetry & Review**: `{cmd} review ingest <file|dir|-> --json`, `{cmd} review insights --workspace . --json`, `{cmd} review dashboard --json`, `{cmd} review build [--cram] --json`, `{cmd} review export --platform <p> [--cram] --json` *(discover all commands via `{cmd} help --json`)*.");
        sb.AppendLine();
    }

    public static string BuildLiveCliWorkflowSection(bool pdfRuntimeReady = true)
    {
        var installHint = pdfRuntimeReady
            ? string.Empty
            : $"\n  - `{Cmd} pdf runtime install` *(run once to install optional figure-detection models for enhanced PDF figure extraction)*";

        var pdfLines = $"""
          - **Native PDF Unpack, Text, Figure & Render Engine (`{Cmd} pdf`)**:
            - `{Cmd} pdf runtime status --json`{installHint}
            - **One-Shot Unpack (recommended for textbook PDFs)**: `{Cmd} pdf unpack <pdf> --workspace . --pattern sections --json` *(extracts structured text + figures into `.meloberry/sources/<slug>/` and returns a compact manifest with section paths & token counts; supports `--pattern sections|pages|single`, `--pages 1-5`, `--no-figures`, `--offline`)*
            - **Fast Outline / Text to File**: `{Cmd} pdf outline <pdf|docId> --source auto|bookmarks|headings --json` or `{Cmd} pdf text <pdf|docId> --pages 1-5 -o ./source.md --json`
            - **Targeted Figure Extraction & Page Rendering**: `{Cmd} pdf extract <pdf|docId> [selectors...] --workspace . --emit-boxes-json --for relabel --json`, `{Cmd} pdf render <pdf|docId> --pages 1-3 --json` *(use Meloberry Studio PDF Workbench for interactive masks, OCR, and LaTeX)*
          """;

        return $$"""
        ## 5. CLI & PDF Extraction Workflow
        {{pdfLines}}
        """;
    }

    public static string BuildEditingExistingPackageSection(string sourcePackagePath) =>
        $$"""
        ## 6. Editing Existing `.mbypkg` Package

        - **Source Package**: `{{sourcePackagePath}}`
        - This workspace was unpacked from an existing `.mbypkg` archive into `./session.json` and `./assets/`.
        - Edit `./session.json`, validate with `{{Cmd}} check ./session.json --json`, and save with `{{Cmd}} session save ./session.json --json`.
        - **Re-export & overwrite the original `.mbypkg`**:
          - `{{Cmd}} pkg export <SessionId> -o "{{sourcePackagePath}}" --include-layout --json`
        - **Export to a new WebApp** (without overwriting the original):
          - `{{Cmd}} build ./session.json --all-themes --verify --json`
        """;
}
