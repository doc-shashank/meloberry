# Meloberry Fuzz Audit Verification & Remediation Plan

**Target Version:** `0.5.5+`  
**Audit Inputs Verified:** `critical_blind_fuzz_report.md` (14 findings: `R1-1`–`R1-14`) and `critical_blind_fuzz_report2.md` (17 findings: `R2-1`–`R2-17`) — **31 findings total**.  
**Workflow Constraints:** Failing tests first (**Phase 0**), strict adherence to 2D Matrix Clean Architecture guardrails (`AGENTS.md`, `docs/ARCHITECTURE.md`, `CleanCliDependencyRuleTests.cs`), zero backward-compatibility shims, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`, and minimal, non-over-engineered fixes.

---

## 1. Architectural Assessment

**Verdict: The architecture is sound; no architectural refactor is required.**

Every verified defect stems from missing leaf-level validation, unguarded OS/filesystem boundaries, or inconsistent reuse of existing kernel primitives—not from structural flaws in Meloberry's 2D Matrix Modular Monolith. In fact, the existing layer/domain topology makes mitigation unusually clean:

| Layer / Domain | Role in Remediation | Guardrails Preserved |
| :--- | :--- | :--- |
| **`Meloberry.Domain.Kernel`** | Add small, pure, zero-dependency validators (`SessionIdValidator`, `WindowsPathSegmentValidator`, `MarkdownUrlPolicy`, `StorageCorruptionException`). | Zero third-party refs; no `System.Console`; no public entity setters. |
| **`Meloberry.Domain.{ContentSpecs,Pdf,Analytics}`** | Enforce domain invariants (`StudySession.Create` ID & description bounds, `FigureLabelMask` label bounds, `BoundingBox.ValidateWithinPage` finite checks, `LinkSpec` delegating to `MarkdownUrlPolicy`). | Strict domain isolation (`Pdf`/`Analytics` depend only on `Kernel` + self). |
| **`Meloberry.Application`** | Enforce session ID validation in `ManagedSessionResolver`; fix `WorkspaceApplyHandler` `CreatedWorkspace` semantics; validate `imagePath` & surface all issues in `CheckSessionReadinessHandler`; reorder validation before DB writes in `CreateManagedSessionHandler`; add `--force` overwrite guards & reparse-point-safe enumeration in `Orchestration`/`AgentBridge`; enforce page bounds in `ExtractEquationLatexHandler`. | Zero Infrastructure/SQLite/Markdig/SkiaSharp/Console/CWD/Env calls; cross-domain stays in `Application.Orchestration`. |
| **`Meloberry.Infrastructure`** | Harden `SqliteWorkspaceRepository.DeleteSessionAsync` confinement; add `Host` + CSRF/`Origin`/`Content-Type` checks in `LocalHttpServerLoop`/`WebAppAnalysisEndpointHandler`; replace regex-only SVG check with `XmlReader` validator & add raster dimension/codec caps in `MediaFileProbe`; reject SVG in `NativeImageProcessor.OptimizeImageAsync`; harden `MbypkgReader` (Windows segments + entry cap); catch Markdig depth errors & use `MarkdownUrlPolicy` in `SlidingWebAppGenerator`; harden `AnalysisReportStore`, `SqliteAppSettingsStore`, `SqliteReviewScheduleStore`. | Implementations stay behind Application ports; `StorageCorruptionException` keeps `Microsoft.Data.Sqlite` out of Application/CLI. |
| **`Meloberry.Cli`** | Fix negative numeric positional parsing in `CommandDispatcher`; validate `--app-data`/`--app-data-temp` regular-file & flag-consumption edge cases in `CliApplicationRunner`/`CommandDispatcher`; map `StorageCorruptionException`; remove misleading `[--workspace dir]` from `PdfCliCommand` usage; wire `--force` on overwrite-capable commands (`session checkout`, `session export-ir`, `prime docs`, `pkg open-for-edit`). | Infrastructure referenced only inside `Meloberry.Cli.Hosting`; `CleanCliDependencyRuleTests` remains 100% green with 0 exceptions. |

---

## 2. Complete Finding Verification Matrix (31 / 31 Verified)

### Report 1 (`critical_blind_fuzz_report.md`)

| ID | Severity | Status | Exact Root Cause in Codebase |
| :--- | :--- | :--- | :--- |
| **R1-1** | Critical | **Confirmed** | `ManagedSessionResolver.GetSessionDirectory` (`src/core/Meloberry.Application/Workspaces/ManagedSessionResolver.cs:26-30`) and `ResolveTargetSessionAsync` (`L124-138`) do `Path.Combine(SessionsDirectory, sessionId)` with zero validation. `SqliteWorkspaceRepository.cs:45,63,87` and `WorkspaceSessionDbStore.cs:26` then combine `Path.Combine(session.WorkingDirectory, $"{session.Id}.db")`, producing double-traversal. `StudySession.Create` (`StudySession.cs:43-50`) does not validate `id`. |
| **R1-2** | Critical | **Confirmed** | `SqliteWorkspaceRepository.DeleteSessionAsync` (`SqliteWorkspaceRepository.cs:52-72`) runs `Directory.Delete(storageDirectory, recursive: true)` without checking `PathConfinement.TryResolveInside(storageOptions.SessionsDirectory, ...)` and does not clean up an out-of-directory `.db` path if `row.DbPath` diverged. |
| **R1-3** | Critical | **Confirmed** | Same missing session-ID validation & confinement check in `ManagedSessionResolver.cs:26-30`, `ApplyDeclarativeSpecUseCase.cs:120-133`, and `SqliteWorkspaceRepository.DeleteSessionAsync:55-68`. `"."` resolves to `SessionsDirectory`; `".."` resolves to `AppDataDirectory`. |
| **R1-4** | High | **Confirmed** | Missing single-segment Windows-safe ID validation (`CON`, `NUL`, trailing dots `dot...`, `:`, `*`, `?`, length > 128, `/`) in `ManagedSessionResolver` / `StudySession.Create` causes unhandled `DirectoryNotFoundException`, `IOException`, or `SqliteException` (`Cli.UnexpectedError`), and `dot...` breaks Win32 deletion. |
| **R1-5** | Medium | **Confirmed** | `CheckSessionReadinessHandler.HandleAsync` (`SessionAuthoringUseCases.cs:668-688`) calls `sessionIrLoader.LoadJsonAsync(...)` and returns `EvaluateSessionIrReadiness(irRes)` without validating `imagePath` confinement, NTFS junctions, or `file://` schemes (unlike `WorkspaceAssetStaging.CopyConfinedImageAsync` during `build`). |
| **R1-6** | Medium | **Confirmed** | `CheckSessionReadinessHandler.EvaluateSessionIrReadiness` (`SessionAuthoringUseCases.cs:743-789`) only attaches issues matching `(c.Id, s.Id)` to `specReports`. Root-level issues (`ComponentId == null`) and component-level issues (`SpecId == null` or fallback `effectiveCompId` at `SessionIrLoader.cs:214,248`) increment `invalidSpecs += unmappedErrors` (`L781-784`) but are discarded from `SessionReadinessReport`, so `CheckCliCommand.BuildReadinessJsonPayload` (`CheckCliCommand.cs:189-212`) emits `incompleteComponents: []` with `invalidSpecs > 0`. |
| **R1-7** | Medium | **Confirmed** | `CreateManagedSessionHandler.HandleAsync` (`ManagedSessionWorkflows.cs:43-75`) calls `taxonomyRegistryStore.EnsureSubjectAndTopicAsync` (`L52`) *before* validating `Title` (`L61`) and resolving `PresetId` (`L67-75`). Additionally, `TaxonomyNameValidator.ValidateRequired` (`TaxonomyNameValidator.cs:21`) collapses `\r`/`\n`/`\t` to spaces via `\s+` instead of rejecting control characters like `SessionTitleValidator.cs:12`. |
| **R1-8** | Medium | **Confirmed** | `AnalysisReportStore.IsValidReport` (`AnalysisReportStore.cs:188-227`) does not validate `WorkspaceId` (allows `../../../../pwned_rep_ws`), nor bounds on `TotalDurationMs`, `IdlePausedMs`, `Summary.*`, `FlashcardRatings.*`, or `Slides[i].*` (allows negative / `int.MaxValue`). When `completedAtUtc` is omitted, `RecordAnalysisToScheduleHandler` (`ReviewScheduleUseCases.cs:23-25`) generates a fresh `DateTimeOffset.UtcNow` per run, bypassing deduplication in `HasIngestedReportAsync`. |
| **R1-9** | Low | **Confirmed** | `CheckoutAgentWorkbenchHandler.HandleAsync` (`ManagedSessionWorkflows.cs:201-211`) writes `session.json` unconditionally without checking for existing files or requiring `--force`. |
| **R1-10** | Low | **Confirmed** | `WorkspaceApplyHandler.MaterializeAndPersistSessionAsync` (`ApplyDeclarativeSpecUseCase.cs:120,215`) sets `isUpdatingExisting = !string.IsNullOrWhiteSpace(command.ExistingSessionId)` and returns `CreatedWorkspace: !isUpdatingExisting`, ignoring whether `existingEntry` (`L128`) or the target session DB actually existed on disk prior to the save. |
| **R1-11** | Low | **Confirmed (with POSIX caveat)** | `CommandDispatcher.TryParseArgs` (`CommandDispatcher.cs:848-854`) and `PreScanCommandOptionSets` (`L616`) treat every `-*` token (including negative numbers like `-999999` or `-1`) as an unknown short option. **Caveat:** Ignoring `--json` placed *after* `--` is standard POSIX end-of-options behavior (everything after `--` is a literal positional argument) and should **not** be broken; fixing negative-number parsing removes the need to use `--` for negative numbers altogether. |
| **R1-12** | Low | **Confirmed** | `PdfCliCommand.UsageText` (`PdfCliCommand.cs:14-15`) advertises `[--workspace dir]` globally even though `get`, `masks *`, `ocr`, `latex`, `cache clear`, `ls`, and `runtime *` reject `--workspace` via per-subcommand `AllowedValueOptions`. |
| **R1-13** | Low | **Confirmed** | `FigureLabelMask.Create` (`FigureLabelMask.cs:47`) trims `labelText` without checking max length or control characters. |
| **R1-14** | Low | **Confirmed** | `CliApplicationRunner.ExecuteAsync` (`CliApplicationRunner.cs:89-93`) and `CommandDispatcher.InvokeCommandAsync` (`CommandDispatcher.cs:556-572`) never check `File.Exists(fullPath)` before `Directory.CreateDirectory(options.AppDataDirectory)`, throwing unhandled `IOException` (`Cli.UnexpectedError`). |

### Report 2 (`critical_blind_fuzz_report2.md`)

| ID | Severity | Status | Exact Root Cause in Codebase |
| :--- | :--- | :--- | :--- |
| **R2-1** | High | **Confirmed** | `WebAppAnalysisEndpointHandler.HandlePostAsync` (`WebAppAnalysisEndpointHandler.cs:13-87`) performs zero `Content-Type`, `Origin`, `Referer`, or `Sec-Fetch-Site` checks before persisting reports and returning `exitAfterFirstAnalysis = true` (terminating `analyze live`). `LocalHttpServerLoop.RunAsync` (`LocalHttpServerLoop.cs:59-143`) performs zero `Host` header validation, allowing DNS rebinding (`Host: evil.attacker.example`). |
| **R2-2** | High | **Confirmed** | `MediaFileProbe.DangerousSvgRegex()` (`MediaFileProbe.cs:19-20, 99-120`) is a single regex on raw undecoded UTF-8 text. Entity/whitespace-obfuscated `javascript:` URIs, SMIL `<set>`/`<animate>` event injection, nested `data:image/svg+xml`, external `<style>@import`/`<use href>`/`<feImage href>`, XML `<!DOCTYPE>`/`<!ENTITY>` (XXE & Billion Laughs), and `<meta http-equiv="refresh">` all pass through `media upload`, `pkg import`, and `build`. |
| **R2-3** | High | **Confirmed** | `ScanUnusedSessionAssetsHandler.ResolveTargetDirectoryAsync` (`SessionAssetHygieneUseCases.cs:217-222`) passes raw `explicitSessionId` to `ManagedSessionResolver.ResolveTargetSessionAsync`, so `media assets prune "..\media_victim"` resolves outside `sessions/` and deletes `media_victim\assets\*`. |
| **R2-4** | High | **Confirmed** | `ExportWorkspaceDocsHandler.HandleAsync` (`ExportWorkspaceDocsUseCase.cs:43-48,68`) writes to `Path.Combine(fullWs, relPath)` without `PathConfinement.TryResolveInside(fullWs, ...)` (following `<ws>\docs` NTFS junctions) and silently overwrites existing `AGENTS.md`, `mby_builder.py`, and `docs/*.md` without `--force`. |
| **R2-5** | Medium | **Confirmed** | `MbypkgReader.IsSafeArchiveRelativePath` (`MbypkgReader.cs:886-894`) and `IsSafeSingleSegmentId` (`L951-957`) do not reject Windows reserved device names (`CON`, `NUL`, `COM1`, etc., with or without extensions) or trailing dots/spaces (`dot...`), allowing broken disk entries and crashing `Directory.CreateDirectory` / `File.WriteAllBytesAsync` on `assets/dot.../a.png`. |
| **R2-6** | Medium | **Confirmed** | `ScanUnusedSessionAssetsHandler.HandleAsync` (`SessionAssetHygieneUseCases.cs:103`) calls `Directory.EnumerateFiles(assetsRoot, "*", SearchOption.AllDirectories)`, following NTFS directory junctions recursively (crashing with `PathTooLongException` / `Cli.UnexpectedError` on cyclic junctions and leaking outside files on non-cyclic junctions). |
| **R2-7** | Medium | **Confirmed** | `SlidingWebAppGenerator.RenderSafeMarkdownHtml` (`SlidingWebAppGenerator.cs:44`) calls `Markdown.ToHtml(markdown, MarkdownPipeline)` without guarding against Markdig nesting/complexity depth exceptions (`deep_list` 150, `deep_quote` 500, `redos_brace` 500 pipes), causing unhandled `Cli.UnexpectedError` in `mby build`. |
| **R2-8** | Medium | **Confirmed** | `SlidingWebAppGenerator.RenderSafeMarkdownHtml` (`SlidingWebAppGenerator.cs:48-55`) and `LinkSpec.IsUnsafeHref` (`LinkSpec.cs:219-225`) use a 3-scheme denylist (`javascript:`, `vbscript:`, `data:`) on single-pass HTML-decoded URLs without percent-decoding, permitting `file:///`, protocol-relative `//evil.example`, and percent/double-entity obfuscated schemes (`java%09script:`, `&amp;#0000106avascript:`). |
| **R2-9** | Medium | **Confirmed** | `MbypkgReader.VerifyArchiveIntegrityAsync` (`MbypkgReader.cs:633-644`) enforces `MaxEntryBytes` (50 MB) and `MaxTotalBytes` (250 MB) but has no maximum entry-count limit (`MaxArchiveEntries`), accepting 3,000+ entries. |
| **R2-10** | Medium | **Confirmed** | (1) `AnalysisReportStore.IsValidReport` (`L188-227`) accepts `"completedAtUtc": "not-a-date"`. (2) `SqliteReviewScheduleStore.ParseUtc` (`SqliteReviewScheduleStore.cs:1257-1258`) calls throwing `DateTimeOffset.Parse` on DB values (`NextDueAtUtc`, `ReviewedAtUtc`, etc.), crashing `review` commands. (3) Non-SQLite `app_settings.db` (`SqliteAppSettingsStore.cs:33-52`) and `review_schedule.db` throw raw `SqliteException` (code 26) -> `Cli.UnexpectedError`. |
| **R2-11** | Low | **Confirmed** | `ExtractEquationLatexHandler.HandleAsync` (`ExtractEquationLatexUseCase.cs:36-70`) never calls `regionPts.ValidateWithinPage(page.WidthPts, page.HeightPts)` on either the figure-override path (`L43`) or the `docId + --page + --box` path (`L60-64`). |
| **R2-12** | Low | **Confirmed (with PS 5.1 caveat)** | `CliApplicationRunner` (`L166,172`) and `CommandDispatcher` (`L869,877`) already reject `""` when present in `argv[]`; the observed `"consumes 'session'"` on Windows PowerShell 5.1 happens because PS 5.1 drops empty `""` arguments before calling `mby.exe` (so `mby.exe` receives `--app-data session list`). However, `--app-data` / `--app-data-temp` *do* blindly consume a following `--flag` token (e.g. `--app-data --json`), and pointing `--app-data-temp` to an existing regular file crashes with `Cli.UnexpectedError` (same as `R1-14`). |
| **R2-13** | Low | **Confirmed** | `MediaFileProbe.TryValidateRasterImageFile` (`MediaFileProbe.cs:180-233`) checks only `fs.Length >= 45`, `IHDR` magic, and `width > 0 && height > 0`, with no upper dimension/megapixel limit and no `SKCodec` validation, letting 70-byte `65535×65535` IHDR decompression-bomb metadata into the vault (`SqliteUploadVaultStore.cs:831-838`). |
| **R2-14** | Low | **Confirmed** | `NativeImageProcessor.OptimizeImageAsync` (`NativeImageProcessor.cs:145-157`) explicitly returns `Success` with `0×0` dimensions and `WasModified: false` for `.svg` instead of returning a `Media.UnsupportedFormat` validation error. |
| **R2-15** | Low | **Confirmed** | `SqliteWorkspaceRepository.UpdateSessionMetadataAsync` (`L250-252`), `StudySession.SetDescription` (`L70-74`), and `CreateManagedSessionHandler` (`L107`) apply no max length or control-character policy to session descriptions. |
| **R2-16** | Low | **Confirmed** | `OpenPackageForEditingHandler.HandleAsync` (`OpenPackageForEditingUseCase.cs:111-115`) and `SessionCliCommand.HandleExportIrAsync` (`SessionCliCommand.cs:542-551`) overwrite existing target files unconditionally without warning or `--force`. |
| **R2-17** | Low | **Confirmed** | `ScanUnusedSessionAssetsHandler.HandleAsync` (`SessionAssetHygieneUseCases.cs:103,130-154`) enumerates `"*"` inside `assets/` and flags any unreferenced file (including arbitrary `.txt` user files) for deletion during `media assets prune`. |

---

## 3. Phased Implementation Plan (Strict TDD: Failing Tests First)

### Phase 0 — Failing Tests First (Mandatory Gate Before Any `src/` Edits)

Write comprehensive failing regression tests covering all 31 findings across **two dedicated test files** (zero modifications to existing frozen tests):

1. **`tests/Meloberry.UnitTests/FuzzRemediationRegressionTests.cs`**
   - **Session ID & Path Segment Guards (`R1-1`, `R1-2`, `R1-3`, `R1-4`, `R2-3`, `R2-5`):**
     - `SessionIdValidator` rejects `../escaped`, `..\\escaped`, `Session_A/../B`, `C:\abs`, `.`, `..`, `CON`, `NUL`, `COM1`, `LPT9`, `CON.png`, `dot...`, `trailing `, `a:b`, `bad*name?`, `sub/nested`, length > 128, control chars; accepts valid IDs (`Session_20261227_120000_001`, `my-session_1`).
     - `ManagedSessionResolver.ResolveTargetSessionAsync` & `GetSessionDirectory` reject traversal/reserved IDs before touching disk.
     - `SqliteWorkspaceRepository.DeleteSessionAsync` refuses to delete any directory not strictly inside `SessionsDirectory` (cannot wipe `sessions/` or `appData/` or sibling directories).
     - `StudySession.Create` rejects invalid session IDs and descriptions exceeding `MaxDescriptionLength` (`R2-15`).
     - `MbypkgReader` rejects archives containing `assets/CON.png`, `assets/NUL.png`, `assets/dot...`, `assets/dot.../a.png`, and archives exceeding `MaxArchiveEntries` (`R2-5`, `R2-9`).
   - **SVG Sanitizer, Raster Bomb & Optimize (`R2-2`, `R2-13`, `R2-14`):**
     - `MediaFileProbe.TryDetectImageExtension` rejects all 6 SVG bypass classes (HTML-entity/whitespace `javascript:`, SMIL `<set attributeName="onmouseover">`, nested `data:image/svg+xml`, external `<style>@import`/`<use href="https://...">`/`<feImage>`, `<!DOCTYPE>`/XXE/Billion Laughs, `<meta http-equiv="refresh">`) while still accepting clean `<svg>` diagrams with local `url(#grad)` and `<use href="#sym"/>`.
     - `MediaFileProbe.TryValidateRasterImageFile` & `SqliteUploadVaultStore.IngestFileAsync` reject a 70-byte PNG with patched `65535×65535` IHDR dimensions (`R2-13`).
     - `NativeImageProcessor.OptimizeImageAsync` returns `Media.UnsupportedFormat` for `.svg` (`R2-14`).
   - **Markdown Depth, URL Allowlist & Check Readiness (`R1-5`, `R1-6`, `R2-7`, `R2-8`):**
     - `SlidingWebAppGenerator.RenderSafeMarkdownHtml` rewrites `file:///C:/Windows/win.ini`, `//evil.example/x`, `java%09script:alert(1)`, `%09javascript:alert(1)`, `&amp;#0000106avascript:alert(1)` to `#`, while preserving `https://`, `mailto:`, `#frag`, `mby://`, and relative paths (`R2-8`).
     - `SlidingWebAppGenerator.GenerateForSessionAsync` returns a clean validation `Result.Failure` (`Build.MarkdownTooComplex`) instead of throwing on 150-level lists, 500-level blockquotes, and 500-pipe cloze braces (`R2-7`).
     - `CheckSessionReadinessHandler` reports `isReady: false` with `Asset.InvalidPath` for `../../../../outside.png`, `C:/abs.png`, `file:///...`, and NTFS directory junctions (`R1-5`), and surfaces root/component-level validation errors (`schemaVersion: "999.999"`, reserved component IDs `c1`/`q1`, unknown property) inside the readiness report (`R1-6`).
   - **Taxonomy, Description, Masks, Latex & Analytics (`R1-7`, `R1-8`, `R1-13`, `R2-10`, `R2-11`, `R2-15`):**
     - `CreateManagedSessionHandler` leaves zero orphaned taxonomy rows in `app_settings.db` when `Title` is invalid or `PresetId` is missing; `TaxonomyNameValidator` rejects control characters (`\r`, `\n`, `\t`) (`R1-7`).
     - `AnalysisReportStore.ParseAndValidateReport` rejects traversal `workspaceId`, negative/extreme `flashcardRatings` and `slideIndex`, and non-ISO `completedAtUtc` (`R1-8`, `R2-10`); re-ingesting identical report without `completedAtUtc` (if accepted via deterministic hash or rejected if required — see Phase 4 decision) does not duplicate `sessionsInWindow` (`R1-8`).
     - Corrupted `review_schedule.db` (`NextDueAtUtc = "not-a-date"` and non-SQLite file) and non-SQLite `app_settings.db` throw `StorageCorruptionException` instead of raw `FormatException`/`SqliteException` (`R2-10`).
     - `FigureLabelMask.Create` rejects labels > 200 chars or containing control chars (`R1-13`).
     - `ExtractEquationLatexHandler` rejects `--box` exceeding page bounds or overflowing `1e308` with `Figure.BoundingBoxOutOfPageBounds` / `Figure.InvalidBoundingBox` (`R2-11`).
   - **Filesystem Hygiene & Junction Safety (`R2-4`, `R2-6`, `R2-17`):**
     - `ExportWorkspaceDocsHandler` rejects `<ws>\docs` NTFS junction escaping outside `<ws>` (`R2-4`).
     - `ScanUnusedSessionAssetsHandler` skips cyclic and non-cyclic NTFS junctions without crashing or leaking outside files (`R2-6`), and ignores arbitrary non-asset files (e.g., `assets/not_an_image.txt`) so `PruneUnusedSessionAssetsHandler` never deletes them (`R2-17`).

2. **`tests/Meloberry.CliTests/CliFuzzRemediationRegressionTests.cs`**
   - **End-to-end CLI Session Traversal & Destruction (`R1-1`, `R1-2`, `R1-3`, `R1-4`, `R2-3`):**
     - `build --session "../../../escaped"`, `session save --session "C:\abs"`, `session rm "."`, `session rm ".."`, `build --session "CON"`, `build --session "dot..."`, `build --session "NUL"`, `build --session "a:b"`, `media assets prune "..\victim"` all return exit `2` (`Session.InvalidId`) with zero files created/deleted outside `sessions/`.
   - **CLI Check, Taxonomy, CreatedWorkspace & Parsing (`R1-5`, `R1-6`, `R1-7`, `R1-10`, `R1-11`, `R1-12`, `R1-14`, `R2-12`):**
     - `mby check ./bad_img.json --json` fails with exit `2` and lists `Asset.InvalidPath`; root/component error JSON payload includes `issues[]` when `incompleteComponents` is empty (`R1-5`, `R1-6`).
     - `build --session <newValidId>` and `session save --session <newValidId>` return `createdWorkspace: true` on first creation and `false` on subsequent update (`R1-10`).
     - `layout set article blockSpacingPx -999999 --json` and `pdf masks rm fig_fake -1 --json` parse negative numbers as positional arguments (reaching bounds validation, not `Unknown option`) (`R1-11`).
     - `mby pdf --help` does not advertise `[--workspace dir]` on the global usage line (`R1-12`).
     - `--app-data <existingFile>` and `--app-data-temp <existingFile>` return exit `2` (`Cli.InvalidPath`) instead of `Cli.UnexpectedError`; `--app-data --json` returns `Cli.InvalidArgs` instead of consuming `--json` (`R1-14`, `R2-12`).
     - Non-SQLite `app_settings.db` / `review_schedule.db` return structured `Storage.DatabaseCorrupted` error instead of `Cli.UnexpectedError` (`R2-10`).
   - **Overwrite Protection with `--force` (`R1-9`, `R2-4`, `R2-16`):**
     - `session checkout`, `prime docs`, `session export-ir -o`, and `pkg open-for-edit -o` refuse to overwrite pre-existing files (`File.AlreadyExists`, exit `2`, with hint to pass `--force`), and succeed cleanly when `--force` is passed.
   - **Live Server CSRF & DNS Rebinding (`R2-1`):**
     - `POST /api/analysis` with `Origin: https://evil.example` and `Content-Type: text/plain` returns `415`/`403`, writes zero files to `reports/`, and does **not** terminate `analyze live`.
     - `POST /api/analysis` with `Origin: https://evil.example` and `Content-Type: application/json` returns `403`.
     - `GET /` with `Host: evil.attacker.example` returns `403`.
     - Legitimate same-origin `POST /api/analysis` with `Host: 127.0.0.1:<port>` and `Content-Type: application/json` succeeds (`200`).

**Phase 0 Gate:** Run `dotnet test Meloberry.sln --nologo` and confirm the new tests fail for the expected root causes while all existing tests remain green.

---

### Phase 1 — Kernel Primitives, Session ID Confinement & Path Safety (`R1-1`, `R1-2`, `R1-3`, `R1-4`, `R1-10`, `R2-3`, `R2-5`, `R2-9`, `R2-15`)

1. **`src/core/Meloberry.Domain/Kernel/PathSafetyValidators.cs`** *(new pure-Domain file)*:
   - `WindowsPathSegmentValidator.IsSafeSegment(string? segment)`:
     - Rejects null/empty/whitespace, `.`, `..`, control chars, `/`, `\`, `:`, `*`, `?`, `"`, `<`, `>`, `|`, trailing `.` or `' '`, length > 128, and Windows reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`COM9`, `LPT1`–`LPT9`) checked against both the full segment and the base name before the first `.` (blocks `CON.png`, `NUL.txt`, `COM1.db`).
   - `SessionIdValidator.Validate(string? rawSessionId)`:
     - Trims input, enforces `WindowsPathSegmentValidator.IsSafeSegment`, rejects `..` substring, enforces safe character set (`^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$` with no trailing `.`), returns `Error("Session.InvalidId", ..., ErrorType.Validation)`.
   - `SessionDescriptionValidator.ValidateOptional(string? rawDesc)`:
     - Enforces `MaxLength = 4000` (sufficient for rich study notes, prevents unbounded 20 KB+ abuse), returns `Error("Session.InvalidDescription", ..., ErrorType.Validation)`.
   - `StorageCorruptionException`: tiny domain exception carrying `ErrorCode = "Storage.DatabaseCorrupted"` + `DatabasePath` + recovery hint.
2. **Apply `SessionIdValidator` everywhere sessions are resolved, created, mutated, or deleted:**
   - `StudySession.Create` (`StudySession.cs`): validate `id` via `SessionIdValidator.Validate(id)`; validate `description` in `SetDescription` via `SessionDescriptionValidator`.
   - `ManagedSessionResolver` (`ManagedSessionResolver.cs`): validate `sessionId` in `GetSessionDirectory`, `ResolveTargetSessionAsync`, and `ReadPointerSessionIdFromFile`; ensure resolved directory passes `PathConfinement.TryResolveInside(storagePaths.SessionsDirectory, id, out var fullDir)`.
   - `WorkspaceApplyHandler.MaterializeAndPersistSessionAsync` (`ApplyDeclarativeSpecUseCase.cs`):
     - Validate `command.ExistingSessionId` with `SessionIdValidator.Validate` before computing paths or creating directories.
     - Fix **`R1-10`**: determine `bool alreadyExisted = isUpdatingExisting && (existingEntry is not null || File.Exists(Path.Combine(finalStorageDir, $"{sessionId}.db")));` and return `CreatedWorkspace: !alreadyExisted`.
   - `SqliteWorkspaceRepository` (`SqliteWorkspaceRepository.cs`):
     - Validate `sessionId` in `DeleteSessionAsync`, `SaveSessionDocumentAsync`, `LoadSessionDocumentAsync`, `UpdateSessionMetadataAsync` (including `SessionDescriptionValidator` for `--desc`, fixing `R2-15`).
     - In `DeleteSessionAsync`: require `PathConfinement.TryResolveInside(storageOptions.SessionsDirectory, sessionId, out var confinedSessionDir)` AND verify `storageDirectory` resolves strictly inside `SessionsDirectory` before calling `Directory.Delete`. Also delete `dbPath` only if confined inside `SessionsDirectory` (prevents orphaned `.db` files without ever touching external files).
   - `SessionCliCommand.HandleRemoveAsync` (`SessionCliCommand.cs`): validate `sessionId` up front via `SessionIdValidator` so invalid IDs fail with `Session.InvalidId` (exit `2`).
   - `CreateManagedSessionHandler` (`ManagedSessionWorkflows.cs`): validate `command.Description` via `SessionDescriptionValidator`.
3. **Apply `WindowsPathSegmentValidator` & entry cap in `MbypkgReader.cs` (`R2-5`, `R2-9`):**
   - Add `private const int MaxArchiveEntries = 1000;` and check `archive.Entries.Count > MaxArchiveEntries` at the top of `VerifyArchiveIntegrityAsync`, returning `Error("Package.TooManyEntries", ..., ErrorType.Validation)`.
   - Update `IsSafeArchiveRelativePath` to validate every `/`-separated segment with `WindowsPathSegmentValidator.IsSafeSegment(seg)`.
   - Update `IsSafeSingleSegmentId` to delegate to `SessionIdValidator.Validate(id).IsSuccess`.

---

### Phase 2 — HTTP Security, SVG Sanitizer, Raster Bomb & Image Optimize (`R2-1`, `R2-2`, `R2-13`, `R2-14`)

1. **Loopback `Host` validation & `POST /api/analysis` CSRF hardening (`R2-1`):**
   - `LocalHttpServerLoop.cs`: add `IsValidLoopbackHost(HttpListenerRequest request, int listeningPort)` — validates `Host` header is `127.0.0.1`, `localhost`, or `[::1]` (and if port is present, matches `listeningPort`). Enforce in `LocalHttpServerLoop.RunAsync` before invoking `handleRequestAsync` (returns `403 Forbidden`), automatically protecting `analyze live`, `build --preview`, `layout edit`, and `verify` against DNS rebinding.
   - `WebAppAnalysisEndpointHandler.cs`: pass the listener's bound `Uri baseUrl` (or `int listeningPort`) into `HandlePostAsync` and enforce *before* reading the body or signaling exit:
     1. `Content-Type` media type must be `application/json` (ignoring `; charset=...` parameters) -> else `415 Unsupported Media Type`. (Blocks all CORS simple-request CSRF such as `text/plain`, `application/x-www-form-urlencoded`, `multipart/form-data`.)
     2. If `Origin` header is present, it must parse as `http://127.0.0.1:<port>`, `http://localhost:<port>`, or `http://[::1]:<port>` matching the active listener -> else `403 Forbidden`.
     3. If `Sec-Fetch-Site` header is present and not `same-origin` or `none` -> `403 Forbidden`.
     4. If `Origin` is absent and `Referer` is present, its origin must match the active loopback listener -> else `403 Forbidden`.
     5. Never emit permissive `Access-Control-Allow-Origin` headers.
   - Verify `player.js:303` (`Content-Type: application/json`, same-origin `fetch('/api/analysis')`) and `CliLayoutEditorTests.cs:178` continue passing seamlessly.
2. **Strict `XmlReader`-based SVG validator (`R2-2`):**
   - In `MediaFileProbe.cs`, replace `DangerousSvgRegex()` with `IsSafeSvgDocument(string svgText)`:
     - Cap SVG byte length (e.g., `MaxSvgBytes = 5 * 1024 * 1024`) and XML node count (`MaxSvgNodes = 50_000`).
     - Parse with `XmlReader.Create(new StringReader(svgText), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxSvgBytes, MaxCharactersFromEntities = 0, IgnoreComments = true })`.
     - Reject any `XmlException` (automatically rejects `<!DOCTYPE>`, XXE, Billion Laughs, and malformed XML).
     - Require root local name == `svg` (case-insensitive).
     - Block dangerous element local names: `script`, `foreignObject`, `iframe`, `frame`, `frameset`, `object`, `embed`, `applet`, `meta`, `base`, `link`, `form`, `input`, `button`, `textarea`, `select`, `handler`, `listener`, `audio`, `video`, `source`.
     - For SMIL animation elements (`set`, `animate`, `animateMotion`, `animateTransform`, `animateColor`, `discard`): reject if `attributeName` starts with `on` or targets `href`, `xlink:href`, `src`, `style`, `from`, `to`, or `values` containing `javascript:`/`vbscript:`/`data:`/`http:`/`https:` (simplest & cleanest: block `set`/`animate*` targeting any event or URL/style attribute, or inspect `to`/`from`/`values` with the same URI checker).
     - On every element, iterate all attributes (XML entity references are already decoded by `XmlReader`):
       - Reject any attribute whose local name starts with `on` (e.g. `onload`, `onmouseover`, `onbegin`).
       - For `href`, `src`, `action`, `formaction`, `data` (including `xlink:href`): strip all ASCII whitespace & control chars; allow **only** `#<localId>` or safe raster data URIs (`data:image/png;base64,`, `data:image/jpeg;base64,`, `data:image/jpg;base64,`, `data:image/gif;base64,`, `data:image/webp;base64,`, `data:image/bmp;base64,`). Reject everything else (`javascript:`, `vbscript:`, `data:image/svg+xml`, `data:text/html`, `http://`, `https://`, `file://`, `//`).
       - For `style` attribute and `<style>` element text: normalize CSS escape sequences & whitespace; reject `@import`, `expression(`, `javascript:`, `vbscript:`, `-moz-binding`, `behavior:`, and any `url(...)` whose target is not a local fragment `#...`.
   - Because `MediaFileProbe.TryDetectImageExtension` is called by `SqliteUploadVaultStore`, `FileContentInspector`, and `MbypkgReader`, this single implementation closes the bypass across `media upload`, `pkg import`, and `build` (including `--single-file`).
3. **Raster decompression-bomb guard (`R2-13`):**
   - In `MediaFileProbe.TryValidateRasterImageFile`:
     - Enforce `MaxRasterDimension = 16384` and `MaxRasterPixels = 100_000_000L` (100 MP). Reject immediately if `width > MaxRasterDimension || height > MaxRasterDimension || (long)width * height > MaxRasterPixels`.
     - Validate container decodability via `using var codec = SKCodec.Create(filePath)` ensuring `codec is not null && codec.Info.Width == width && codec.Info.Height == height` (catches 70-byte forged-IHDR PNG stubs where Skia refuses the malformed/truncated stream or disagrees with the header).
4. **Reject SVG in `NativeImageProcessor.OptimizeImageAsync` (`R2-14`):**
   - Replace the silent no-op branch (`NativeImageProcessor.cs:145-157`) with:
     ```csharp
     if (srcExt == ".svg")
         return new Error("Media.UnsupportedFormat", "SVG vector images cannot be raster-optimized; pass a PNG, JPEG, WebP, or BMP image.", ErrorType.Validation);
     ```

---

### Phase 3 — Markdown Safety, `mby check` Readiness & Overwrite/Junction Hygiene (`R1-5`, `R1-6`, `R1-9`, `R2-4`, `R2-6`, `R2-7`, `R2-8`, `R2-16`, `R2-17`)

1. **Strict URL Allowlist (`R2-8`):**
   - Add `src/core/Meloberry.Domain/Kernel/MarkdownUrlPolicy.cs`:
     - `IsSafeLinkHref(string? rawUrl)` and `IsSafeImageSrc(string? rawUrl)`:
       - Iteratively HTML-decode (up to 3 passes via `WebUtility.HtmlDecode`), then percent-decode control/whitespace (`%00`–`%20`), then strip all whitespace & control chars.
       - Reject protocol-relative URLs (`//...`).
       - Extract scheme if a `:` appears before the first `/`, `?`, or `#`:
         - For `href`: allow **only** `http`, `https`, `mailto`, `mby`. (Blocks `file:`, `javascript:`, `vbscript:`, `data:`, `blob:`, and all obfuscated variants.)
         - For `src`: allow **only** `http`, `https` (plus relative paths without scheme; inline `data:` is produced only *after* sanitization by `BuildInlineDataUriRewriter`).
       - Allow `#fragment` and relative paths without scheme or `//`.
   - Use `MarkdownUrlPolicy.IsSafeLinkHref` / `IsSafeImageSrc` in both `SlidingWebAppGenerator.RenderSafeMarkdownHtml` (`SlidingWebAppGenerator.cs:48-55`) and `LinkSpec.IsUnsafeHref` (`LinkSpec.cs:219-225`).
2. **Markdig Depth-Limit & Complexity Handling (`R2-7`):**
   - Add a dedicated internal exception (`MarkdownComplexityException`) or helper in `SlidingWebAppGenerator.RenderSafeMarkdownHtml` that catches Markdig depth/nesting exceptions (`InvalidOperationException` / `ArgumentException` / `StackOverflow`-guard pre-check on excessive nesting depth > 64 for lists/blockquotes or > 128 unescaped `|` in a single line) and converts them into a clean `Result.Failure(new Error("Build.MarkdownTooComplex", ..., ErrorType.Validation))` returned from `SlidingWebAppGenerator.GenerateForSessionAsync` (and `DraftCanvasPageBuilder`).
   - Optionally validate the same Markdown depth rule in `LintHandler` so `mby check` catches it early too.
3. **`mby check` Asset-Path Validation & Unmapped Issue Surfacing (`R1-5`, `R1-6`):**
   - **`R1-5`:** In `CheckSessionReadinessHandler.HandleAsync` (`SessionAuthoringUseCases.cs:668-688`), after `sessionIrLoader.LoadJsonAsync(...)` produces `irRes.Document`, walk every spec's `data` object (and nested `options[]`/`front`/`back`) for `imagePath` / `masksPath` fields and validate each non-empty path using `ConfinedFileResolver.TryResolveConfinedInputFile` / `PathConfinement.TryResolveInside(baseDir, ...)` (plus rejecting `file://` URIs and absolute paths). Append `SessionIrValidationIssue(path, "Asset.InvalidPath", ..., compId, specId)` directly into `issues` before calling `EvaluateSessionIrReadiness`.
   - **`R1-6`:** Add an optional `IReadOnlyList<SessionReadinessIssue>? Issues = null` (or `UnmappedIssues`) property on `SessionReadinessReport` (`Domain/Workspaces/SessionAuthoringModels.cs`). Populate it in `EvaluateSessionIrReadiness` with every issue that was not attached to a specific spec row (root-level issues like `schemaVersion`, `__proto__`, and component-level issues like reserved `c1`/`q1` or unknown component keys). Emit `issues` in `CheckCliCommand.BuildReadinessJsonPayload` (when non-empty) and render them in `FormatReadiness` so `mby check --json` never reports `invalidSpecs > 0` with empty details.
4. **Junction-Safe Asset Enumeration & Non-Asset Protection (`R2-6`, `R2-17`):**
   - In `ScanUnusedSessionAssetsHandler.HandleAsync` (`SessionAssetHygieneUseCases.cs:103`):
     - Replace `Directory.EnumerateFiles(assetsRoot, "*", SearchOption.AllDirectories)` with a small iterative stack-based directory walker that checks `(File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0` and skips any reparse-point directory/file, plus checks `PathConfinement.TryResolveInside(assetsRoot, ...)`. (Eliminates cyclic junction crashes and outside-file leaks.)
     - Restrict scanned files in `assets/` to known Meloberry asset extensions (`.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, `.bmp`, `.svg`) and known companion sidecars (`.meta.json`, `.coords.json`, `.md` matching an image stem — note: do **not** treat standalone unrelated `.txt` files as prunable media assets). This directly prevents `media assets prune` from deleting arbitrary user files like `assets/not_an_image.txt`.
5. **Junction Confinement & `--force` Overwrite Guards (`R1-9`, `R2-4`, `R2-16`):**
   - **`R2-4` (`ExportWorkspaceDocsHandler`):** Before writing each file in `ExportWorkspaceDocsHandler.HandleAsync`, verify `PathConfinement.TryResolveInside(fullWs, relPath, out var targetFile)` (blocks `<ws>\docs` NTFS junctions!). Add `bool Force = false` to `ExportWorkspaceDocsCommand`: if `!Force` and any target file (`AGENTS.md`, `mby_builder.py`, `docs/*.md`, or explicit `-o`) already exists, return `Error("File.AlreadyExists", ..., ErrorType.Validation, Hint: "Pass '--force' to overwrite existing files.")`. Wire `--force` in `PrimeCliCommand`.
   - **`R1-9` (`CheckoutAgentWorkbenchHandler`):** Add `bool Force = false` to `CheckoutAgentWorkbenchCommand` (and `PullSessionMetadataCommand`): check if `session.json` (or existing workbench files) already exist when `!Force` -> return `File.AlreadyExists` with `--force` hint; pass `Force: command.Force` down to `ExportWorkspaceDocsCommand`. Wire `--force` in `SessionCliCommand` (`session checkout`).
   - **`R2-16` (`OpenPackageForEditingHandler` & `SessionCliCommand.HandleExportIrAsync`):** Add `bool Force = false` to `OpenPackageForEditingCommand` (`pkg open-for-edit -o <dir> [--force]`) and `session export-ir [id] -o <file> [--force]`; refuse to overwrite pre-existing `session.json` / target file unless `--force` is passed.
   - *Note:* Verify existing CLI/Unit/GUI tests for `prime docs`, `session checkout`, `session export-ir`, and `pkg open-for-edit` to ensure all existing callers either target fresh directories/files or pass `Force: true` where intended (never weaken existing test assertions!).

---

### Phase 4 — Taxonomy Atomicity, Analytics Validation, DB Corruption & PDF Bounds (`R1-7`, `R1-8`, `R1-13`, `R2-10`, `R2-11`)

1. **Taxonomy Validation & Ordering (`R1-7`):**
   - In `TaxonomyNameValidator.ValidateRequired` (`TaxonomyNameValidator.cs`): reject control characters (`raw.Any(char.IsControl)`) before collapsing spaces, returning `Error("Taxonomy.InvalidName", $"{fieldName} cannot contain control characters or newlines.", ErrorType.Validation)`.
   - In `CreateManagedSessionHandler.HandleAsync` (`ManagedSessionWorkflows.cs:43-76`): validate `Title`, `Description`, and resolve `PresetId` **before** calling `taxonomyRegistryStore.EnsureSubjectAndTopicAsync`. Better yet, let `workspaceRepository.SaveSessionDocumentAsync` (which already calls `EnsureSubjectAndTopicAsync` at `SqliteWorkspaceRepository.cs:38`) handle persistence only after all validation succeeds—zero orphaned taxonomy rows on any failure!
2. **Analytics Report Validation & Deterministic Deduplication (`R1-8`, `R2-10`):**
   - In `AnalysisReportStore.IsValidReport` (`AnalysisReportStore.cs:188-227`):
     - Validate `WorkspaceId` via `SessionIdValidator.Validate(r.WorkspaceId)` (blocks `../../../../pwned_rep_ws`).
     - Validate `CompletedAtUtc`: if non-empty, must parse cleanly as `DateTimeOffset` with `DateTimeStyles.RoundtripKind` (rejects `"not-a-date"`). Same for `StartedAtUtc` when non-empty.
     - Validate non-negative and sane upper bounds on numeric fields:
       - `TotalDurationMs >= 0`, `IdlePausedMs >= 0`
       - `Summary`: `TotalSlides >= 0`, `GradedTotal >= 0`, `GradedCorrectFirstTry >= 0`, `GradedCorrectFinal >= 0`, `FlashcardTotal >= 0`, `ArticleSlidesViewed >= 0`, `GradedAccuracyPercent` finite and in `[0, 100]`
       - `Summary.FlashcardRatings`: `Again`, `Hard`, `Good`, `Easy` each in `[0, 1_000_000]` (rejects `-5` and `int.MaxValue`)
       - Each `Slides[i]`: `SlideIndex >= 0`, `ActiveTimeSpentMs >= 0`, `VisitedCount >= 0`, `IdlePausedMs >= 0`, optional `CheckAttempts >= 0`, `FlipCount >= 0`, and if `SourceWorkspaceId` is non-empty, validate with `SessionIdValidator`.
   - In `RecordAnalysisToScheduleHandler.HandleAsync` (`ReviewScheduleUseCases.cs:23-25`):
     - When `report.CompletedAtUtc` is omitted/blank and `ReviewedAtUtcOverride` is null, compute a **deterministic content-based dedup key** (e.g., `"hash:" + sha256(canonical JSON of workspaceId + title + summary + slides)`) for `CompletedAtUtc` / `HasIngestedReportAsync` while using `DateTimeOffset.UtcNow` for `reviewedAtUtc`! That way ingesting the exact same report twice without `completedAtUtc` returns `alreadyIngested: true` on the second run and never double-counts `sessionsInWindow` (while still allowing omitted `completedAtUtc` if any caller relies on it).
3. **Database Corruption Resilience (`R2-10`):**
   - In `SqliteAppSettingsStore.cs` (`EnsureInitializedAsync` & `OpenConfiguredAppConnectionAsync`): catch `SqliteException ex when ex.SqliteErrorCode is 11 or 26` (`SQLITE_CORRUPT` / `SQLITE_NOTADB`) and throw `StorageCorruptionException(options.AppSettingsDbPath, ex.Message, ex)`.
   - In `SqliteReviewScheduleStore.cs`:
     - Catch `SqliteException ex when ex.SqliteErrorCode is 11 or 26` on connection open / query initialization and throw `StorageCorruptionException(options.ReviewScheduleDbPath, ex.Message, ex)`.
     - Update `ParseUtc(string raw)` (`SqliteReviewScheduleStore.cs:1257-1258`) to use `DateTimeOffset.TryParse`; if invalid, throw `StorageCorruptionException(options.ReviewScheduleDbPath, $"Corrupted timestamp '{raw}' in review_schedule.db.")`.
   - In `CommandDispatcher.ExecuteAsync` (`CommandDispatcher.cs:215-222`): catch `StorageCorruptionException ex` before the generic `Exception` catch and return `CliResultExtensions.WriteValidationError` / `WriteFailureError` with code `Storage.DatabaseCorrupted` and actionable recovery hint (instead of `Cli.UnexpectedError`).
4. **PDF Mask Label Bound & Latex Page Bounds (`R1-13`, `R2-11`):**
   - `FigureLabelMask.cs`: add `public const int MaxLabelLength = 200;`; in `FigureLabelMask.Create`, reject control characters or `trimmed.Length > MaxLabelLength` with `FigureErrors.InvalidMaskLabel(...)`.
   - `BoundingBox.cs`: in `ValidateWithinPage`, also guard `!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) || !double.IsFinite(Height) || !double.IsFinite(Right) || !double.IsFinite(Bottom)` so `1e308` overflow is always rejected cleanly.
   - `ExtractEquationLatexHandler.HandleAsync` (`ExtractEquationLatexUseCase.cs`):
     - On the figure-target branch (`L37-50`), when `command.RegionPts is not null`, look up `owner.Document.FindPage(owner.Figure.PageNumber)` and validate `command.RegionPts.ValidateWithinPage(page.WidthPts, page.HeightPts)`.
     - On the `docId + --page + --box` branch (`L52-70`), look up `doc.FindPage(command.PageNumber.Value)` and validate `command.RegionPts.ValidateWithinPage(page.WidthPts, page.HeightPts)`.

---

### Phase 5 — CLI Parser & Help Contract Polish (`R1-11`, `R1-12`, `R1-14`, `R2-12`)

1. **Negative Numeric Positional Parsing (`R1-11`):**
   - In `CommandDispatcher.cs`, add helper `private static bool LooksLikeNegativeNumber(string token)`:
     - Returns `true` when `token.Length > 1 && token[0] == '-' && (char.IsAsciiDigit(token[1]) || (token[1] == '.' && token.Length > 2 && char.IsAsciiDigit(token[2])))` and `double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _)`.
   - In `PreScanCommandOptionSets` (`L616`) and `TryParseArgs` (`L848`): only treat `token[0] == '-'` as an unknown short flag when `!LooksLikeNegativeNumber(token)`. Negative numbers fall through to `rawPositionals.Add(token)`.
   - Keep `--` strictly POSIX-compliant (tokens after `--` are always literal positionals).
2. **`--app-data` / `--app-data-temp` Validation (`R1-14`, `R2-12`):**
   - In `CliApplicationRunner.ExtractAppDataArgs` (`L136-155`) and `CommandDispatcher.TryParseArgs` (`L791-812`):
     - If the next token after `--app-data` / `--app-data-temp` starts with `--` (e.g., `--app-data --json`), treat the option as missing its directory value (`Cli.InvalidArgs`) instead of silently consuming the flag as a path.
   - Add `ValidateAppDataDirectoryPath(string rawPath, out string? fullPath, out string? errorCode, out string? errorMessage)` in `CliApplicationRunner` (and invoke from both `CliApplicationRunner.ExecuteAsync` and `CommandDispatcher.InvokeCommandAsync`):
     - Reject null bytes / invalid path chars (`Path.GetFullPath` catch -> `Cli.InvalidPath`).
     - Reject `File.Exists(fullPath)` -> `Error("Cli.InvalidPath", $"App data path '{fullPath}' points to an existing file, not a directory.", ErrorType.Validation)` (exit `2`, never `Cli.UnexpectedError`).
3. **`mby pdf --help` Usage Accuracy (`R1-12`):**
   - Update `PdfCliCommand.UsageText` (`PdfCliCommand.cs:14-15`) from:
     `"pdf <runtime|unpack|outline|text|index|extract|render|ocr|latex|masks|ls|get|cache> [args...] [--workspace dir] [--json]"`
     to:
     `"pdf <runtime|unpack|outline|text|index|extract|render|ocr|latex|masks|ls|get|cache> [args...] [options]"`
     so top-level help does not misrepresent `--workspace` as supported on every subcommand.

---

## 4. Verification & Final Gate Checklist

1. **Phase 0 Red Run:** Run `dotnet test Meloberry.sln --nologo` after adding the two regression test files; verify all new tests fail for the exact targeted defects and zero pre-existing tests fail.
2. **Implement Phases 1–5** incrementally without touching or weakening any pre-existing test or `Meloberry.ArchitectureTests`.
3. **Architecture & Warning Gate:**
   - Run `dotnet test tests/Meloberry.ArchitectureTests --nologo` -> **100% pass, 0 exceptions**.
   - Run `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1` -> **0 compiler warnings (`TreatWarningsAsErrors`), 100% pass across Unit, CLI, GUI, and Architecture suites**.
4. **Live Smoke Spot-Check:** Verify `mby.exe` against the high-severity vectors (session traversal, `analyze live` cross-origin `text/plain` POST + bad `Host`, SVG XXE/SMIL/entity payloads, `media assets prune "..\victim"`, `prime docs` junction, and `mby check` invalid `imagePath`).
