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

        var cliLabel = input.CliCommandCount > 0
            ? $"{input.CliCommandCount}-verb streamlined CLI"
            : "streamlined CLI";
        sb.AppendLine($"- **CLI Command**: `{cmd}` ({cliLabel}; always pass `--json` or set `MBY_AGENT=1`; `--json` returns compact summaries by default — add `--verbose` for full payloads or `--quiet` for minimal counts)");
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
        sb.AppendLine($"  - **Article blocks ({blocks.Count})**: {string.Join(", ", blocks)}.");
        sb.AppendLine($"  - **Quiz questions ({questions.Count})**: {string.Join(", ", questions)}.");
        sb.AppendLine("- **Curriculum Design**: Presets (`" + cmd + " preset list --json`) provide structural starters, not full textbook arcs. For large source material, outline your pedagogical modules (paired articles + quizzes) before authoring specs.");
        sb.AppendLine("- **PDF Ligature & OCR Proofreading**: PDF-extracted captions and mask labels may contain font-ligature or OCR glitches (e.g., `fbrin` -> `fibrin`, `fow` -> `flow`). Always proofread and clean extracted text before embedding.");
        sb.AppendLine("- **Assets**: Any workspace-relative image/mask path (including `.meloberry/sources/<slug>/...` straight from `mby pdf unpack` or `assets/...`) works directly and is magic-byte verified (`.png/.jpg/.jpeg/.gif/.webp/.bmp/.svg`). Do NOT bulk-copy unused figures into `assets/`; `draft finalize` stages and Vault-deduplicates only referenced images.");
        sb.AppendLine("- **PDF Cache vs Media Vault**: `mby pdf unpack` / `index` stores extraction indexes in `pdf_cache` only (it does not attach the PDF to the session's Media Vault). To attach the source PDF to the published session, pass `--attach-source <pdf>` on `mby draft finalize` or run `mby media upload <pdf> --session <id> --json`.");
        sb.AppendLine("- **Never block on servers**: pass `--no-wait` on `build --preview` or `layout edit`.");
        sb.AppendLine();
    }

    private static void AppendWorkflowSection(StringBuilder sb, string cmd)
    {
        sb.AppendLine("## 3. Canonical Authoring & Validation Workflow");
        sb.AppendLine();
        sb.AppendLine("- **Target Container**: Study Session (Articles + Quizzes)");
        sb.AppendLine($"- **Inspect Draft (outline default)**: `{cmd} draft get --workspace . --json` *(pass `--view full` for inline data)*");
        sb.AppendLine($"- **Refresh Docs / SDK (if missing)**: `{cmd} prime --workspace . --json`");
        sb.AppendLine($"- **Author via Python SDK**: Write long prose/tables in `./content/*.md`, wire components & questions in `./build_study.py` using `from mby_builder import Session`, and run `python build_study.py` to emit canonical `./session.json` (`schemaVersion: \"0.0\"`).");
        sb.AppendLine($"- **Pre-Flight Dry-Run (All Errors at Once)**: `{cmd} draft sync ./session.json --dry-run --workspace . --json`");
        sb.AppendLine($"- **Apply Draft**: `{cmd} draft sync ./session.json --workspace . --json`");
        sb.AppendLine($"- **Strict Lint Gate & Finalize**: `{cmd} check draft --workspace . --json` *(exits `2` on any missing/invalid spec; use `{cmd} check draft --readiness --workspace . --json` for non-failing status)* -> `{cmd} draft finalize --workspace . --all-themes --verify --json` *(updates the workspace's bound session in place; pass `--new-session` to create a separate copy or `--attach-source <pdf>` to save the source PDF in the Media Vault)*");
        sb.AppendLine($"- **Headless QA**: `{cmd} verify ./dist_web --json`");
        sb.AppendLine($"- **Post-Study Remediation Loop**: Inspect `.meloberry/study-summary.json` or run `{cmd} review insights --workspace . --limit 15 --json` to retrieve hydrated weak/leech prompts, recurring distractors, and missed sub-items -> strengthen explanations, callouts, or mnemonics in `build_study.py` / `./content/*.md` (preserving `refKey` values so SRS history reconciles) -> `{cmd} draft sync ./session.json --workspace . --json` -> `{cmd} draft finalize --workspace . --all-themes --verify --json`.");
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
        sb.AppendLine($"- Quick terminal lookup: `{cmd} spec` (compact index), `{cmd} spec mcq relabel --json`, or `{cmd} spec --schema --json` (Draft 2020-12 JSON Schema).");
        sb.AppendLine();
        sb.AppendLine("### Secondary CLI Tools (discover flags on demand via `mby help <cmd> [subcmd] --json`)");
        sb.AppendLine($"- **Surgical & Batch Draft Edits**: `{cmd} draft --help --json` (`draft patch`, `draft comp`, `draft spec`, `draft batch` for edits without regenerating `session.json`).");
        sb.AppendLine($"- **Media & Upload Vault**: `{cmd} media library --json`, `{cmd} media upload <file> --session <id> --json`, `{cmd} media assets list --unused --json`, `{cmd} media assets prune --json`, `{cmd} media optimize <sha256|file> --json`, `{cmd} media cleanup --json`.");
        sb.AppendLine($"- **Taxonomy & Session Creation**: Always run `{cmd} taxonomy list --json` first to reuse canonical Subject & Topic names before running `{cmd} session create --subject \"<Subject>\" --topic \"<Topic>\" --title \"<Title>\" --json`. Inspect sessions with `{cmd} session census --json`, `{cmd} session list --json`, `{cmd} session info <sessionId> --json`.");
        sb.AppendLine($"- **Curriculum Presets**: `{cmd} preset list --json`, `{cmd} preset show <id> --json`, `{cmd} preset apply <id> --workspace . --json`.");
        sb.AppendLine($"- **Layout Profiles**: `{cmd} layout get --json` (non-default overrides), `{cmd} layout get mcq --json`, `{cmd} layout set <target> <prop> <val> --json`, `{cmd} layout --help --json`.");
        sb.AppendLine($"- **One-Shot Build & Packages**: `{cmd} build --help --json` (ephemeral/single-file WebApp builds), `{cmd} pkg --help --json` (`.mbypkg` v0 export, course pack, inspect, import, `open-for-edit`).");
        sb.AppendLine($"- **Spaced-Repetition & Diagnostics**: `{cmd} review status --json`, `{cmd} review insights --workspace . --json`, `{cmd} review dashboard --json`, `{cmd} review config --leech-threshold <n> --json`, `{cmd} review exam list --json`, `{cmd} review build --cram --json`, `{cmd} review reconcile <wsId> --json`, `{cmd} review --help --json`.");
        sb.AppendLine();
    }

    public static string BuildLiveCliWorkflowSection(bool pdfRuntimeReady = true)
    {
        var installHint = pdfRuntimeReady
            ? string.Empty
            : $"\n  - `{Cmd} pdf runtime install` *(run once to download the ONNX runtime & DocLayout-YOLO weights for neural figure detection)*";

        var pdfLines = $"""
          - **Native PDF Unpack, Text, Figure & Mask Engine (`{Cmd} pdf`)**:
            - `{Cmd} pdf runtime status --json`{installHint}
            - **One-Shot Unpack (recommended for textbook PDFs)**: `{Cmd} pdf unpack <pdf> --workspace . --pattern sections --json` *(extracts structured text + figures into `.meloberry/sources/<slug>/` and returns a compact manifest with section paths & token counts; supports `--pattern sections|pages|single`, `--pages 1-5`, `--no-figures`, `--offline`)*
            - **Fast Outline / Text to File**: `{Cmd} pdf text <pdf|docId> --headings-only --json` or `{Cmd} pdf text <pdf|docId> --pages 1-5 -o ./source.md --json`
            - **Targeted Figure Extraction**: `{Cmd} pdf index <pdf> --workspace . --json` -> `{Cmd} pdf extract <pdf|docId> [selectors...] --workspace . --emit-boxes-json --for relabel --json`
            - **Surgical Page Render, Outline, OCR, LaTeX & Mask Editing**: `{Cmd} pdf outline <docId|pdf> --json`, `{Cmd} pdf render <pdf|docId> --pages 1-3 --json`, `{Cmd} pdf ocr <figureId> --json`, `{Cmd} pdf latex <figureId|docId> --json`, `{Cmd} pdf ls --json`, `{Cmd} pdf get <docId|figureId> --view full --json`, `{Cmd} pdf add <docId> --page 1 --box x,y,w,h --json`, `{Cmd} pdf patch <figureId> --box x,y,w,h --json`, `{Cmd} pdf masks <auto|list|add|rm|clear> <figureId> --json`
            - **PDF-to-Draft Bridge**: `{Cmd} pdf apply-spec <figureId> --topic image --workspace . --json`, `{Cmd} pdf batch-apply <items.json|-> --workspace . --json`, `{Cmd} pdf unpack-draft <docId|pdf> --workspace . --json`, `{Cmd} pdf resolve-citation --page 1 --doc <docId> --json`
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
        - This workspace was unpacked from an existing `.mbypkg` archive into `.meloberry/draft.json` and `./assets/`.
        - Inspect and edit the draft using `{{Cmd}} draft get --workspace . --json` and `{{Cmd}} draft sync ./session.json --workspace . --json` (or `{{Cmd}} draft comp` / `{{Cmd}} draft spec`).
        - **Re-export & overwrite the original `.mbypkg`**:
          - `{{Cmd}} draft finalize --workspace . --export-target mbypkg --package-out "{{sourcePackagePath}}" --include-layout --json`
        - **Export to a new WebApp** (without overwriting the original):
          - `{{Cmd}} draft finalize --workspace . --export-target webApp --all-themes --include-layout --json`
        """;
}
