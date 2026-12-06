# Meloberry Architecture

Meloberry follows **Clean Architecture** with strict compile-time project references and IL-level dependency rules enforced by `tests/Meloberry.ArchitectureTests/CleanCliDependencyRuleTests.cs`.

---

## Layer & Dependency Matrix

| Layer / Project | TFM | Allowed Dependencies | Forbidden Dependencies |
| :--- | :--- | :--- | :--- |
| `Meloberry.Domain` | `net10.0` | None (pure .NET BCL) | Any project or NuGet package, `System.Console` |
| `Meloberry.Application` | `net10.0` | `Meloberry.Domain`, `Microsoft.Extensions.DependencyInjection.Abstractions` | Infrastructure, CLI, GUI, Melomg, SQLite, Markdig, `System.Console`, `Environment.GetEnvironmentVariable`, `Directory.GetCurrentDirectory` |
| `Meloberry.Infrastructure` | `net10.0` | `Meloberry.Application`, `Markdig`, `Microsoft.Data.Sqlite`, DI Abstractions | CLI, GUI, `Melomg.*` |
| `Meloberry.Cli` | `net10.0` | `Meloberry.Application`, `Meloberry.Infrastructure` (`Hosting/` only), DI | `Melomg.*`, WinRT, ONNX Runtime |
| `Meloberry.Gui` | `net10.0-windows` | `Meloberry.Application`, `Meloberry.Infrastructure` (`Hosting/` only), `Microsoft.Web.WebView2`, DI | WinForms, WPF, `Melomg.*`, WinRT, ONNX Runtime |
| `modules/melomg/src/*` | `net10.0` / `net10.0-windows10.0.19041.0` | Internal to `modules/melomg` | Any `Meloberry.*` project (strict submodule boundary) |

---

## DI Composition Roots & Key Ports

- **Application (`AddApplication()`):** Registers all use-case handlers (`ApplyDeclarativeSpecHandler`, `PatchEntityHandler`, `BatchOperationsHandler`, `ActivateWorkspaceHandler`, `MutateDraftHandler`, `FinalizeDraftHandler`, `BatchDraftMutationsHandler`, `SyncDraftFromSourceHandler`, `BuildWebAppHandler`, `GetLayoutBoundsHandler`, `GetLayoutEditorHtmlHandler`, `ExtractPdfFiguresHandler`, `GetPrimeGuideHandler`, `GetSchemaHandler`, etc.).
- **Infrastructure (`AddInfrastructure()` & `AddProcessMelomgExtraction()`):**
  - **Persistence:** `SqliteWorkspaceRepository`, `SqliteLayoutRepository`, `JsonDraftRepository`, `JsonPresetRepository`, `ChainTransactionManager`, `AtomicFileWriter`, `SqliteSchemaHelper`.
  - **Authoring & Validation:** `DeclarativeSpecLoader`, `MarkdownSpecParser`, `DraftContentValidator`, `FileContentInspector`, `WorkspacePdfDiscoveryService`.
  - **Web & Verification:** `SlidingWebAppGenerator`, `LayoutEditorPageBuilder` (`Http` & `HostBridge` modes), `HttpLocalWebHost`, `ViewerSessionManager`, `CdpHeadlessWebAppVerifier`, `EmbeddedSpecIconProvider`.
  - **Signals & Subprocesses:** `FileBuildSignalWriter`, `FileSystemWorkspaceSignalWatcher`, `WorkspaceAgentBridgeWriter`, `ProcessMelomgAdapter` (invokes standalone `melomg.exe --json`).

---

## SQLite Schemas

### Workspace Database (`<id>.db`, `PRAGMA user_version = 2`)
- **`WorkspaceMeta`**: `Id`, `Kind` (`session` | `quiz`), `SubType`, `ActiveComponentId`, `Name`, `Description`
- **`Components`**: `Id`, `SortIndex`, `Kind` (`Article` | `Quiz`), `QuizType`, `LayoutOverridesJson`, `Title`, `RefKey`, `LinksJson`
- **`ArticleBlocks`**: `Id`, `ComponentId`, `SortIndex`, `BlockKind`, `TextContent`, `ImagePath`, `RefKey`, `Caption`, `Alt`, `CalloutTone`, `CalloutTitle`, `PayloadJson`
- **`Questions`**: `Id`, `ContainerId`, `SortIndex`, `QuestionType`, `PromptText`, `MaxOptions`, `IsMultiCorrect`, `FrontText`, `FrontImagePath`, `FrontPosition`, `BackText`, `BackImagePath`, `BackPosition`, `LayoutOverridesJson`, `PromptImagePath`, `Explanation`, `RefKey`, `PayloadJson`
- **`McqOptions`**: `QuestionId`, `OptionIndex`, `OptionText`, `ImagePath`, `IsCorrect`

### App Settings Database (`<app-data>/app_settings.db`)
- **`LayoutProfiles`**: `TargetType` (Tier-1 `article`/`mcq`/`flashcard` or Tier-2 17 per-spec targets; 20 total), `PropertiesJson`, `UpdatedAtUtc`
- **`WorkspaceRegistry`**: `WorkspaceId`, `Kind`, `SubType`, `DbPath`, `StorageDirectory`, `UpdatedAtUtc`, `ItemCount`, `DbLastWriteUtc`
- **`EntityIndex`**: `EntityId` -> `WorkspaceId` fast lookup

---

## Atomic Transactions & Rollback (`ChainTransactionManager`)

`batch` (and multi-step mutations) execute inside `ChainTransactionManager`. Before mutating any workspace directory or SQLite file, `NotifyWorkspaceMutating` snapshots the workspace directory and `app_settings.db` state. On any step failure, `ChainTransactionManager` clears targeted SQLite connection pools (`SqliteConnection.ClearPool`) and restores the pre-transaction snapshot, guaranteeing zero partial writes.

---

## WebApp Tree-Shaking & KaTeX Subsetting

`SlidingWebAppGenerator` inspects the compiled workspace's `WebAppFeatureSet` and emits **only** the CSS and JS modules required by the content specs actually present (e.g., omitting `classify`, `match`, or `relabel` runtime code when unused). When math delimiters (`$...$` / `$$...$$`) are absent, KaTeX assets are omitted completely.

---

## Test Suites

`Meloberry.sln` includes 4 Meloberry test suites (plus 3 standalone suites in `modules/melomg/Melomg.sln`):
1. `tests/Meloberry.UnitTests` — Domain invariants, payloads, lint rules, Markdown/JSON parsing, SQLite persistence, and packaging.
2. `tests/Meloberry.CliTests` — End-to-end `mby` CLI contracts, `prime` token budget, `draft`/`preset`/`batch`, and `HttpLocalWebHost` layout editor tests.
3. `tests/Meloberry.GuiTests` — Headless `RpcRouter`, all 6 RPC controllers, `ViewerSessionManager`, `Win32SynchronizationContext`, and `ProcessMelomgAdapter` argument tests.
4. `tests/Meloberry.ArchitectureTests` — Clean Architecture layer rules, `Melomg` submodule isolation, and unified assembly version checks.
