# Implementation Plan — Streamlined 10-Verb Agentic CLI & Full Validated Preset CRUD

## Goal Description

Streamline the `mby` CLI from **11 verbs / 53 leaf commands** down to a focused **10-verb / 34-leaf** surface tailored specifically for **Agentic Authoring + Review** (leaving visual editing, PDF coordinate/mask surgery, vault hygiene, and library/package import management to Meloberry Studio), while empowering AI agents and Studio users with **full validated Preset CRUD, structural application, and unified destructive-overwrite protection**:

1. **Prune Studio-overlapping and redundant CLI surfaces (-24 legacy leaves, -2 verbs `media` & `verify`):**
   - Remove `media` (all 5 leaves) and `verify` (1 leaf; `build --verify` is sole verification entry point).
   - Trim `session` (remove `rm`, `census`, `checkout --metadata-only`, and extract `preset` to top-level).
   - Trim `pdf` (keep `runtime <status|install>`, `unpack`, `outline`, `text`, `extract`, and `render`; remove `index`, `ls`, `get`, `ocr`, `latex`, and all 5 `masks` leaves).
   - Trim `pkg` (keep `export` and `open-for-edit`; remove `inspect` and `import`).
   - Trim `review` (keep `ingest` without optional `[webDir]`, `insights`, `dashboard`, `build`, `export`; remove `report`, `status`, `exams`, `reconcile`).
2. **Promote `preset` to a top-level 7-leaf verb (`mby preset <list|show|apply|save|export|import|rm>`):**
   - Full CRUD + structural application (`apply` by preset ID or `--file <.mbypreset>`, workflow or `--comp` scope; `save` from JSON/stdin OR `--from-session [sessionId] --name <name>`).
   - Strict internal validation (`PresetValidator` backed by `IContentSpecRegistry`) enforced across `SavePresetHandler`, `ImportPresetHandler`, `ExportPresetHandler`, `ApplyPresetHandler`, and `CreateManagedSessionHandler`.
   - **Unified destructive-overwrite guard (`Force = false` by default)** across BOTH CLI (`--force`) and Studio GUI (warning confirmation modal via `openConfirmModal(..., danger: true)` before sending `force: true`), paired with clear warnings in CLI help, `AGENTS.md`, `mby_builder.py`, and docs.
   - Add `mby spec preset --json` (`PresetSchemaTopicContributor`) and remove `VerifySchemaTopicContributor`.
   - Add lightweight preset helpers (`to_preset_dict`, `save_preset`, `apply_preset`) to `mby_builder.py`.
3. **Delete 100%-orphaned Core handlers** (`GetSessionCensusHandler`, `ListDocumentsHandler`, `VerifySchemaTopicContributor`) per `AGENTS.md` Rule 1 while preserving every handler still referenced by Meloberry Studio GUI or internal workflows.
4. **Execution & Delivery Constraints:**
   - **TDD — Failing tests implemented first** before modifying production code.
   - **Strict architectural guardrails** (`CleanCliDependencyRuleTests`, zero warnings with `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, zero `#pragma warning disable` / `<NoWarn>`, zero backward-compatibility shims, `AGENTS.md` kept synchronized).
   - **Export final plan** to repository root as [`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md).
   - **Open a GitHub PR** on a dedicated feature branch with a clear Windows PC testing checklist (since Windows-only tests cannot execute on this Linux VM).

---

## Target Command Surface Overview

```mermaid
flowchart LR
    CLI["mby CLI (10 Verbs / 34 Leaves)"]
    CLI --> prime["prime (1)"]
    CLI --> spec["spec (1) [+preset, -verify]"]
    CLI --> session["session (8): list, create, info, update, save, export-ir, checkout, taxonomy"]
    CLI --> preset["preset (7): list, show, apply, save, export, import, rm"]
    CLI --> pdf["pdf (7): runtime status/install, unpack, outline, text, extract, render"]
    CLI --> check["check (1)"]
    CLI --> build["build (1) [owns --verify]"]
    CLI --> pkg["pkg (2): export, open-for-edit"]
    CLI --> review["review (5): ingest, insights, dashboard, build, export"]
    CLI --> version["version (1)"]
```

---

## Key Design Decisions & Breaking Changes

> [!WARNING]
> **Breaking CLI & RPC Changes (Zero Backward Compatibility per `AGENTS.md` Rule 1)**
> - Removed top-level verbs: `media`, `verify`.
> - Removed subcommands/flags: `session rm`, `session census`, `session checkout --metadata-only`, `session preset ...` (promoted to top-level `mby preset ...`), `pdf index/ls/get/ocr/latex/masks`, `pkg inspect/import`, `review report/status/exams/reconcile`, and `review ingest`'s optional `[webDir]` second positional argument.
> - Removed schema topic: `mby spec verify` (replaced by `mby spec build` flags + new `mby spec preset`).
> - Removed orphaned Application handlers: `GetSessionCensusHandler` and `ListDocumentsHandler` (zero GUI callers).
> - GUI RPC `preset.apply` now accepts an optional `force` boolean (default `false`) and returns `Preset.OverwriteRequiresForce` when authored content would be replaced without `force: true`.

> [!IMPORTANT]
> **Component IDs vs. Spec IDs in `PresetValidator`**
> - Built-in presets in [`BuiltInPresetsCatalog.cs`](src/core/Meloberry.Domain/Workspaces/Presets/BuiltInPresetsCatalog.cs) and Studio GUI snapshots use short component IDs such as `a1`, `q1`, `cs1` (and runtime IDs like `C_...`).
> - To keep Studio's "Save to Library" / "Export `.mbypreset`" and built-in presets working without breaking GUI tests, `PresetValidator` enforces:
>   - **Component IDs** (when provided): unique within the preset and matching `^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$`.
>   - **Spec IDs** (when provided): unique within their component, matching `^[a-z0-9][a-z0-9_-]{0,31}$` (case-insensitively normalized), and **rejecting reserved positional slugs (`c<n>`, `q<n>`)**.
>   - `topic` registered in `IContentSpecRegistry`, strict component scope (`article` = 7 blocks, `quiz` = 11 questions, `caseStudy` = all 18), valid `ModeGroups` subtype tokens (including single-select conflict checks), non-negative `stageIndex`, `>= 1` component on workflow presets, non-empty component titles, and built-in ID protection.

> [!CAUTION]
> **Destructive Warning on `preset apply` (CLI & Studio GUI)**
> - Applying a preset to an existing session (or component via `--comp`) **replaces all existing components/blocks/questions/link cards in scope with empty `PendingSpecs` placeholders**.
> - **CLI:** `mby preset apply` rejects overwriting authored content with exit code `4` (`Preset.OverwriteRequiresForce`) unless `--force` is passed.
> - **Studio GUI:** [`presets-menu.js`](src/apps/Meloberry.Gui/WebAssets/js/domains/authoring/presets-menu.js) checks whether the active session has authored content (and also handles `Preset.OverwriteRequiresForce` fallback from [`AuthoringRpcController.cs`](src/apps/Meloberry.Gui/Bridge/Controllers/Authoring/AuthoringRpcController.cs)) and displays a destructive confirmation modal via [`openConfirmModal`](src/apps/Meloberry.Gui/WebAssets/js/core/modal.js) (`danger: true`) warning that existing authored content will be permanently replaced and may lead to unintended outcomes before invoking `preset.apply` with `force: true`.
> - **Docs & SDK:** CLI `--help`, `AGENTS.md`, `docs/cli/COMMANDS.md`, `docs/cli/AI_AGENT_PLAYBOOK.md`, and `mby_builder.py` docstrings explicitly include this warning.

---

## Execution Phases & Agent Ownership Split (Strict TDD & Guardrails Order)

- **Lead Agent (Coordinator):** Executes **Phase 0** (branch setup & root `IMPLEMENTATION_PLAN.md` export) and **Phase 1** (authors and verifies all failing tests first — Red Phase).
- **Single Dedicated Subagent (`Model: "pro"` — Gemini Neon High flagship reasoning tier, `Workspace: "inherit"`):** Takes over after Phase 1 is verified red and executes **Phase 2** (production implementation across Core, GUI, CLI, `mby_builder.py`, and docs) and **Phase 3** (automated Linux verification and opening the GitHub PR).
- **Lead Agent (Final Audit):** Audits the subagent's diff, verification output, and PR, then creates the walkthrough summary.

### Phase 0 — Branch Setup & Root Plan Export *(Owner: Lead Agent)*
1. Create feature branch `refactor/agentic-cli-10-verbs-presets` from current HEAD.
2. Export this finalized plan to `IMPLEMENTATION_PLAN.md` at the repository root.

---

### Phase 1 — Failing Tests First (Red Phase) *(Owner: Lead Agent)*

Implement and update all tests **before** modifying production code, then run `dotnet test` / `dotnet build` / `python3` to verify the new/updated tests fail for the expected reasons:

1. **Unit Tests (`tests/Meloberry.UnitTests/`):**
   - **[NEW] `PresetValidationAndApplyTests.cs`**:
     - Verify all 9 built-in presets in `BuiltInPresetsCatalog` pass `PresetValidator`.
     - Reject invalid workflow/component presets: blank name, empty components, invalid `ComponentKind`, blank component title, duplicate component ID, unknown topic, scope violations (`mcq` in `article`, `callout` in `quiz`), unknown subtype token, conflicting single-select subtypes (`mcq` with `"single multi"`), subtype on topic without `ModeGroups` (`text`), negative `stageIndex`, duplicate spec ID, reserved positional spec ID (`c1`, `q1`), built-in preset ID overwrite.
     - Verify `SavePresetHandler` rejects invalid presets (both JSON/stdin and `--from-session`), and persists valid presets via `FromSessionId`.
     - Verify `ImportPresetHandler` and `ExportPresetHandler` reject invalid preset structures.
     - Verify `ApplyPresetHandler`:
       - Succeeds with `Force: false` when target session/component is empty or contains only empty `PendingSpecs`.
       - Fails with `Preset.OverwriteRequiresForce` (`ErrorType.Conflict`) when `Force: false` and target session (or `--comp`) contains authored `ArticleBlocks`, `Questions`, or `LinkCards`.
       - Succeeds and replaces content when `Force: true`.
   - **[MODIFY] `ContentSpecsAndMarkdownTests.cs`**, **[MODIFY] `Pdf/WorkspaceAndLintTests.cs`**, **[MODIFY] `Pdf/BugFixRegressionTests.cs`**:
     - Remove test assertions exclusively exercising deleted orphaned handlers (`GetSessionCensusHandler`, `ListDocumentsHandler`).
2. **CLI Tests (`tests/Meloberry.CliTests/`):**
   - Update contract/help/regression suites to assert:
     - Exact **10 top-level verbs**: `prime`, `spec`, `session`, `preset`, `pdf`, `check`, `build`, `pkg`, `review`, `version`.
     - Rejection of removed verbs (`media`, `verify`) and removed subcommands (`session rm/census/preset`, `session checkout --metadata-only`, `pdf index/ls/get/ocr/latex/masks`, `pkg inspect/import`, `review report/status/exams/reconcile`, `review ingest` with 2nd `[webDir]` arg).
     - `mby pdf render <pdfPath>` continues to work end-to-end.
     - Full `mby preset <list|show|apply|save|export|import|rm>` end-to-end contracts (including validation failures, `--from-session`, `--file`, `--comp`, `--force` conflict on authored content, and built-in ID protection).
     - `mby spec preset --json` succeeds and `mby spec verify --json` fails as unknown topic.
3. **GUI Tests (`tests/Meloberry.GuiTests/`):**
   - Update `GuiRpcRouterAndControllersTests.cs` / add preset RPC tests verifying:
     - `preset.apply` without `force` returns `Preset.OverwriteRequiresForce` when session has authored blocks/questions, and succeeds on empty/pending-only sessions.
     - `preset.apply` with `force: true` replaces authored content as expected.
     - `preset.save` / `preset.import` / `preset.export` reject invalid preset payloads (bad topic, scope mismatch, bad subtype).
4. **Python SDK Tests (`tests/Meloberry.UnitTests/` or `tests/TestSupport/`):**
   - Add automated `python3` unittest script verifying `Session.to_preset_dict()`, `Session.save_preset()`, and `Session.apply_preset()` on [`mby_builder.py`](src/core/Meloberry.Application/AgentBridge/Resources/mby_builder.py).

---

### Phase 2 — Production Implementation (Green Phase) *(Owner: Single Subagent — `pro` / Gemini Neon High)*

#### 2.1 Domain & Application — Preset Validation, Overwrite Guard, & Schema Topics
- **[MODIFY] `src/core/Meloberry.Domain/Workspaces/Presets/PresetModels.cs`**: Add `PresetErrors.OverwriteRequiresForce` (`ErrorType.Conflict`) and `PresetErrors.ValidationFailed` (`ErrorType.Validation`).
- **[NEW] `src/core/Meloberry.Application/Workspaces/Presets/PresetValidator.cs`**: Strict domain & `IContentSpecRegistry` validator (`ValidateWorkflowPreset`, `ValidateComponentPreset`, `ValidatePresetFile`).
- **[MODIFY] `src/core/Meloberry.Application/Workspaces/Presets/SavePresetHandler.cs`**: Support `FromSessionId` / `WorkspacePath` / `Name` / `Description` and enforce `PresetValidator`.
- **[MODIFY] `src/core/Meloberry.Application/Workspaces/Presets/ImportPresetHandler.cs`**: Enforce `PresetValidator`.
- **[MODIFY] `src/core/Meloberry.Application/Workspaces/Presets/ExportPresetHandler.cs`**: Enforce `PresetValidator`.
- **[MODIFY] `src/core/Meloberry.Application/Workspaces/Presets/ApplyPresetHandler.cs`**: Add `bool Force = false` to `ApplyPresetCommand`, enforce `PresetValidator`, and block overwriting authored content (`ArticleBlocks`, `Questions`, `LinkCards`) unless `Force` is `true`.
- **[MODIFY] `src/core/Meloberry.Application/Orchestration/ManagedSessionWorkflows.cs`**: Validate custom presets in `CreateManagedSessionHandler`.
- **[NEW] `src/core/Meloberry.Application/Workspaces/Presets/PresetSchemaTopicContributor.cs`**: Register `preset` schema topic (`mby spec preset --json`).
- **[DELETE] `src/core/Meloberry.Application/Orchestration/VerifySchemaTopicContributor.cs`**.
- **[MODIFY] `src/core/Meloberry.Application/Packaging/PackagingSchemaTopicContributor.cs`** & **`src/core/Meloberry.Application/Orchestration/ReviewSchemaTopicContributor.cs`**: Sync to pruned subcommands.

#### 2.2 Core Orphaned Handler Cleanup
- **[DELETE] `src/core/Meloberry.Application/ContentSpecs/GetSessionCensusUseCase.cs`**.
- **[MODIFY] `src/core/Meloberry.Application/Pdf/Documents/DocumentQueryAndDeleteUseCases.cs`**: Remove `ListDocumentsQuery` and `ListDocumentsHandler` (keep `DeleteTargetHandler`).
- **[MODIFY] `src/core/Meloberry.Application/DependencyInjection.cs`**: Remove deleted handler/contributor registrations & `"session.census"` capability; register `PresetSchemaTopicContributor`.

#### 2.3 Studio GUI — Preset Overwrite Warning Modal
- **[MODIFY] `src/apps/Meloberry.Gui/Bridge/Controllers/Authoring/AuthoringRpcController.cs`**: Read `force` (default `false`) in `preset.apply` and pass to `ApplyPresetCommand`.
- **[MODIFY] `src/apps/Meloberry.Gui/WebAssets/js/domains/authoring/presets-menu.js`**: Check authored content via `hasAuthoredContent(appState.draft)` (plus `Preset.OverwriteRequiresForce` error fallback) and prompt via `openConfirmModal(..., danger: true)` before invoking `preset.apply` with `force: true`.

#### 2.4 CLI Pruning & New `mby preset` Verb (`Meloberry.Cli`)
- **[MODIFY] `src/apps/Meloberry.Cli/Hosting/CliApplicationRunner.cs`**: Register exact 10 verbs.
- **[DELETE] `src/apps/Meloberry.Cli/Commands/Media/MediaCliCommand.cs`** & **`src/apps/Meloberry.Cli/Commands/Packaging/VerifyCliCommand.cs`**.
- **[NEW] `src/apps/Meloberry.Cli/Commands/Sessions/PresetCliCommand.cs`**: Full 7-leaf `preset <list|show|apply|save|export|import|rm>` with strict option validation and destructive `--force` warnings.
- **[MODIFY] `src/apps/Meloberry.Cli/Commands/Sessions/SessionCliCommand.cs`**: Trim to 8 leaves (`list`, `create`, `info`, `update`, `save`, `export-ir`, `checkout` without `--metadata-only`, `taxonomy`).
- **[MODIFY] `src/apps/Meloberry.Cli/Commands/Pdf/PdfCliCommand.cs`** (+ `PdfExtractionSubcommands.cs`, `PdfSurgicalSubcommands.cs`, `PdfCommandHelpers.cs`): Trim to 7 leaves (`runtime status`, `runtime install`, `unpack`, `outline`, `text`, `extract`, `render`).
- **[MODIFY] `src/apps/Meloberry.Cli/Commands/Packaging/PkgCliCommand.cs`**: Trim to 2 leaves (`export`, `open-for-edit`).
- **[MODIFY] `src/apps/Meloberry.Cli/Commands/Analytics/ReviewCliCommand.cs`**: Trim to 5 leaves (`ingest` without `[webDir]`, `insights`, `dashboard`, `build`, `export`).
- **[MODIFY] `src/apps/Meloberry.Cli/Commands/Specs/SpecCliCommand.cs`**: Update workflow topics list (`preset, pkg, build, review`).

#### 2.5 Agent Bridge, Python SDK (`mby_builder.py`), & Docs Synchronization
- **[MODIFY] `src/core/Meloberry.Application/AgentBridge/Resources/mby_builder.py`**: Add `to_preset_dict()`, `save_preset()`, and `@classmethod apply_preset()` (with destructive warning docstring).
- **[MODIFY] `AgentsMdRenderer.cs`**, **`WorkspaceDocsRenderer.cs`**, **`PromptRenderer.cs`**: Sync to 10-verb CLI, document Python SDK preset helpers, and warn about destructive `preset apply --force`.
- **[MODIFY] Repository Docs**: `AGENTS.md`, `README.md`, `docs/cli/COMMANDS.md`, `docs/cli/AI_AGENT_PLAYBOOK.md`, `docs/cli/LAYOUTS_LINT_AND_WEBAPP.md`, `docs/cli/README.md`, `docs/ARCHITECTURE.md`, `docs/GUI.md`.

---

## Architectural Guardrails Checklist

Every edit strictly upholds `AGENTS.md`:
- Zero backward-compatibility shims, deprecated aliases, or fallback parsers (Rule 1).
- `AGENTS.md` updated in lockstep (Rule 2).
- `Meloberry.Domain` remains zero-dependency with non-public entity constructors/setters (Rule 3).
- `Meloberry.Application` remains free of Infrastructure/CLI/GUI/SQLite/Console/Env/CWD dependencies; `Workspaces.Presets` only references `Kernel`, `ContentSpecs`, `Workspaces` (0 vertical isolation exceptions, Rule 4).
- `Meloberry.Cli` outside `Meloberry.Cli.Hosting` and `Meloberry.Gui` outside `Meloberry.Gui.Hosting` never reference Infrastructure/SQLite/PDFium/ONNX/SkiaSharp (Rule 3).
- `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` passes with **0 warnings** and **zero `#pragma warning disable` / `<NoWarn>`** (Rule 4).
- Security invariants preserved (`PathConfinement`, `AtomicFileWriter`, strict input validation, Rule 4).

---

## Phase 3 — Verification & GitHub PR *(Owner: Single Subagent — `pro` / Gemini Neon High, followed by Lead Agent Final Audit)*

### Automated Verification (Executed on Linux VM)
1. **Red Phase verification:** Confirm newly added/updated tests fail before production implementation.
2. **Full Solution Compile (0 warnings):**
   ```bash
   dotnet build Meloberry.sln -p:EnableWindowsTargeting=true --nologo
   ```
3. **Core Unit Tests (`net10.0`):**
   ```bash
   dotnet test tests/Meloberry.UnitTests/Meloberry.UnitTests.csproj --nologo
   ```
4. **Python SDK Unit Tests:**
   ```bash
   python3 -m unittest tests/TestSupport/test_mby_builder_presets.py -v
   ```
5. **Frontend syntax/lint check:** Verify `presets-menu.js` parses cleanly with Node/Biome.

### GitHub Pull Request & Windows PC Verification Handoff
1. Push branch `refactor/agentic-cli-10-verbs-presets` to `origin`.
2. Open PR via `gh pr create` with a **Windows PC Verification Checklist**:
   - `pwsh -NoProfile -File scripts/verify-all.ps1` (runs `UnitTests`, `CliTests`, `GuiTests`, `ArchitectureTests`, and version checks).
   - Manual GUI check: click a preset in Studio with authored content → confirm danger modal appears; click Cancel → content preserved; click Replace & Apply → preset applied; test on an empty session → applies directly without friction.
   - Manual CLI smoke check: `mby help --json`, `mby preset <list|show|save|apply|export|import|rm> --json`, `mby spec preset --json`, `mby pdf render <pdfPath> --pages 1 --json`.
