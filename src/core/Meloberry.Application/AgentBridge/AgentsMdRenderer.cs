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

        sb.AppendLine($"- **CLI Command**: `{cmd}` (pass `--json` or set `MBY_AGENT=1`; default JSON is compact — add `--verbose` for full details or `--quiet` for minimal counts). Discover commands via `{cmd} --help`, `{cmd} <command> --help`, and `{cmd} <command> <subcommand> --help`.");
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
        sb.AppendLine("- **Exit Codes**: `0` Ok, `1` IO/Error, `2` Validation, `3` NotFound, `4` Conflict, `5` Unauthorized.");
        sb.AppendLine("- **Strict Topic Scope**:");
        sb.AppendLine($"  - **Article blocks ({blocks.Count})** *(valid in `article` and `caseStudy`)*: {string.Join(", ", blocks)}.");
        sb.AppendLine($"  - **Quiz questions ({questions.Count})** *(valid in `quiz` and `caseStudy`)*: {string.Join(", ", questions)}.");
        sb.AppendLine("- **Curriculum Design**: Presets (`" + cmd + " preset list --json`) provide starter blueprints. For large sources, outline paired articles and quizzes before authoring.");
        sb.AppendLine("- **Destructive `preset apply`**: Replaces all items in scope with empty starter placeholders; overwriting existing authored content requires `--force` (otherwise exits `4`).");
        sb.AppendLine("- **PDF Proofreading**: Proofread extracted figure captions and mask labels for OCR/ligature glitches (e.g., `fbrin` -> `fibrin`, `fow` -> `flow`) before embedding.");
        sb.AppendLine("- **Assets**: Reference workspace-relative image paths directly (such as `assets/...` or paths returned by `mby pdf unpack` / `mby pdf extract`); `session save` and `build` bundle only referenced images.");
        sb.AppendLine("- **Attaching Source PDFs**: Pass `--attach-source <pdf>` on `mby session save` (or on `mby build` with `--save-session` / `--session <id>`).");
        sb.AppendLine();
    }

    private static void AppendWorkflowSection(StringBuilder sb, string cmd)
    {
        sb.AppendLine("## 3. Canonical Authoring & Validation Workflow");
        sb.AppendLine();
        sb.AppendLine("- **Target Container**: Study Session (Articles, Quizzes, & Case Studies)");
        sb.AppendLine($"- **Refresh Docs / SDK (if missing)**: `{cmd} prime --workspace . --json`");
        sb.AppendLine($"- **Step 1 — Author via Python SDK**: Write long prose/tables in `./content/*.md`, wire components & questions in `./build_study.py` using `from mby_builder import Session`, and run `python build_study.py` to emit `./session.json`.");
        sb.AppendLine($"- **Step 2 — Validate Session**: `{cmd} check ./session.json --json` *(exits `2` on any missing/invalid item; pass `--readiness` to always exit `0` with a completeness report)*");
        sb.AppendLine($"- **Step 3 — Save & Build**: `{cmd} session save ./session.json --json` *(saves the session, updating the checked-out session in place if linked)* -> `{cmd} build ./session.json --all-themes --verify --json` *(compiles the WebApp and runs automated verification; pass `--skip-invalid` only for opt-in partial builds)*");
        sb.AppendLine($"- **Post-Study Remediation Loop**: Import exported attempt reports via `{cmd} review ingest <file|dir|-> --json`, run `{cmd} review insights --workspace . --limit 15 --json` to retrieve weak/leech prompts, recurring distractors, and missed sub-items -> strengthen explanations, callouts, or mnemonics in `build_study.py` / `./content/*.md` (preserving explicit component and item `id=` values so review history stays linked) -> `{cmd} session save ./session.json --json` -> `{cmd} build ./session.json --all-themes --verify --json`.");
        sb.AppendLine();
    }

    private static void AppendDocsIndexSection(StringBuilder sb, string cmd, IContentSpecRegistry specRegistry)
    {
        int blockCount = specRegistry.All.Count(m => string.Equals(m.Category, "block", StringComparison.OrdinalIgnoreCase));
        int questionCount = specRegistry.All.Count(m => string.Equals(m.Category, "question", StringComparison.OrdinalIgnoreCase));

        sb.AppendLine("## 4. Exported Specification Docs & CLI Discovery");
        sb.AppendLine();
        sb.AppendLine("Full definitions, subtypes, enums, good practices, and pitfalls are exported into `./docs/`:");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.IndexDocPath}`](./{WorkspaceDocsRenderer.IndexDocPath}) — Scope matrix & workflow overview");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.PythonSdkDocPath}`](./{WorkspaceDocsRenderer.PythonSdkDocPath}) — Complete `mby_builder.py` Python SDK API & examples");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.ArticleBlocksDocPath}`](./{WorkspaceDocsRenderer.ArticleBlocksDocPath}) — Reference for all {blockCount} article blocks");
        sb.AppendLine($"- [`./{WorkspaceDocsRenderer.QuizQuestionsDocPath}`](./{WorkspaceDocsRenderer.QuizQuestionsDocPath}) — Reference for all {questionCount} quiz questions");
        sb.AppendLine($"- Quick terminal lookup: `{cmd} spec` (compact index), `{cmd} spec mcq relabel --json`, `{cmd} spec preset --json`, or `{cmd} spec --schema --json` (JSON Schema).");
        sb.AppendLine();
        sb.AppendLine($"### CLI Commands (discover flags via `{cmd} <command> --help` or `{cmd} <command> <subcommand> --help`)");
        sb.AppendLine($"- **Sessions & Taxonomy**: `{cmd} session taxonomy --json` (reuse canonical Subject/Topic), `{cmd} session --help --json`.");
        sb.AppendLine($"- **Presets**: `{cmd} preset --help --json` (`{cmd} spec preset --json` for preset format).");
        sb.AppendLine($"- **Builds & Packages**: `{cmd} build --help --json`, `{cmd} pkg --help --json`.");
        sb.AppendLine($"- **Telemetry & Review**: `{cmd} review --help --json`.");
        sb.AppendLine();
    }

    public static string BuildLiveCliWorkflowSection(bool pdfRuntimeReady = true)
    {
        var installHint = pdfRuntimeReady
            ? string.Empty
            : $"\n  - `{Cmd} pdf runtime install` *(run once to install optional figure-detection models for automatic PDF figure extraction)*";

        var pdfLines = $"""
          - **PDF Extraction (`{Cmd} pdf --help`)**:
            - `{Cmd} pdf runtime status --json`{installHint}
            - `{Cmd} pdf unpack <pdf> --workspace . --pattern sections --json` *(extracts section Markdown and figure images, returning a manifest of output paths)*
            - `{Cmd} pdf outline <pdf|docId> --source auto|bookmarks|headings --json` | `{Cmd} pdf text <pdf|docId> --pages 1-5 -o ./source.md --json`
            - `{Cmd} pdf extract <pdf|docId> [selectors...] --workspace . --emit-boxes-json --for relabel --json` | `{Cmd} pdf render <pdf|docId> --pages 1-3 --json`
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
