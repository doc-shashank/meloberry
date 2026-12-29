# Meloberry

> **Pre-release Notice:** Actively being developed so there will be a lot of breaking changes. Uninstalling the previous installation before installing a new build is recommended.

**Meloberry** is a local-first study authoring studio, native PDF figure/mask intelligence engine, and deterministic WebApp compiler. Content authors and AI coding agents supply structured study material—articles, diagrams, clinical cases, and interactive quizzes—via JSON, Markdown, or the desktop studio, while Meloberry owns themes, bounded layout profiles, lint validation, portable `.mbypkg` packaging, and offline HTML/CSS/JS rendering.

---

## Highlights

- **18 Content Specs & 3 Component Kinds:** Author **Study Sessions** (`Session_*`, combining `article`, `quiz`, and `caseStudy` components) across **7 article block specs** (`text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`) and **11 question specs** (`mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `classify`, `match`, `numeric`).
- **Two Unified Authoring Surfaces (Windows x64):**
  - **Meloberry CLI (`mby`)** — `.NET 10` 10-verb Author + Attempt-Reviewer CLI designed for AI agents and scripts (`--json`, `stdin` via `-`, subcommand-scoped `--help --json`, unified `<SessionId>.db` persistence via `mby session save`, top-level validated `mby preset` CRUD with destructive overwrite guard, canonical `session.json` IR + `mby_builder.py`, `AGENTS.md` contract generation, native `mby pdf` unpack/outline/text/extract/render engine, `mby build --verify` headless Edge/Chrome CDP QA, and `mby review` attempt-telemetry ingestion + SRS insights/dashboard/cram).
  - **Meloberry GUI Studio (`Meloberry.exe`)** — Single-instance Win32 + WebView2 desktop studio for Windows with a centered Home screen (*Create new sessions*, *All sessions*, *Analytics & Review*, *Media vault*, *Layout Editor*, *Reader*), lossless auto-save authoring backed directly by `<SessionId>.db` + `PendingSpecs`, partial-view Study Reader, a **Contextual Sliding PDF Figure & Mask Workbench**, an embedded **Layout Editor**, 4 themes (*Berry*, *Light*, *Dark*, *Paper*), and live cross-process sync over `.meloberry/events.jsonl`.
- **Integrated Native PDF Intelligence Engine:** Built-in PDFium rendering, text/table extraction, surgical bounding-box & rectangle/polygon label masking, and on-demand DirectML/CPU ONNX DocLayout-YOLO detection (`mby pdf` + GUI PDF Workbench & Settings Modal) with automatic 2-minute idle GPU VRAM eviction and in-place Vault PDF indexing.
- **Deterministic Offline WebApps:** Tree-shaken standalone HTML/CSS/JS bundles with KaTeX math subsetting, full-text search index, 4-theme `postMessage` bridge (`--all-themes`), spaced-repetition review decks (`mby review`), and portable `.mbypkg` v0 archives.

---

## Prerequisites

- **Runtime:** [.NET 10 SDK / Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- **Windows GUI:** [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) (pre-installed on Windows 10/11)
- **Headless Verification (`--verify` / `--headless`):** Microsoft Edge or Google Chrome (or set `MBY_BROWSER_PATH`)
- **Neural PDF Figure Detection (Optional):** Built-in PDFium extraction works out of the box; run `mby pdf runtime install` (or click **Download DirectML / CPU** inside Studio Settings) once to download the pinned ONNX Runtime and DocLayout-YOLO weights into `%LOCALAPPDATA%\Meloberry\studio\onnx\`.

---

## Quick Start

### Build & Verify from Source

```powershell
# Run full verification gate (version sync + Meloberry.sln build + all 4 test suites)
dotnet test Meloberry.sln --nologo
# Or via the workspace toolchain beside the repo:
powershell -NoProfile -ExecutionPolicy Bypass -File ../scripts/master_script.ps1 d verify
```

### Using the CLI (`mby`)

```bash
# Export workspace AGENTS.md, mby_builder.py SDK, and ./docs/
mby prime --workspace . --json

# Inspect all spec topics and starter templates
mby spec --templates --json

# Unpack a textbook PDF into structured sections + extracted figures
mby pdf unpack ./chapter1.pdf --workspace . --pattern sections --json

# One-shot compile & headless CDP verification from canonical session.json
mby build ./session.json -o ./study_web --all-themes --verify --json
```

### Launching the Desktop Studio (`Meloberry.Gui`)

```powershell
dotnet run --project src/apps/Meloberry.Gui/Meloberry.Gui.csproj -- --workspace ./my_study
```

### Windows Installer

A unified Inno Setup 6 installer (`installer/meloberry.iss`) is built via `../scripts/master_script.ps1 d installer` into `app/installers/`:
- **Meloberry** (`Meloberry-<ver>-Setup.exe`): Unified installer bundling **Meloberry GUI Studio (`Meloberry.exe`)**, **Meloberry CLI (`mby.exe`)**, and the integrated **Native PDF Engine** with shared core libraries, optional `PATH` registration, Explorer context menu, and docs (`docs/GUI.md` + `docs/cli/*.md`) into `{autopf}\Meloberry`.

---

## Documentation Index

| Guide | Audience | Contents |
| :--- | :--- | :--- |
| [docs/README.md](docs/README.md) | Everyone | Documentation hub linking all CLI, GUI, architecture, and release guides |
| [docs/cli/README.md](docs/cli/README.md) | CLI Users & AI Agents | Addressing, global flags, environment variables, JSON envelopes, exit codes |
| [docs/cli/COMMANDS.md](docs/cli/COMMANDS.md) | CLI Users & AI Agents | Complete reference for all 10 `mby` commands (`prime`, `spec`, `session`, `preset`, `pdf`, `check`, `build`, `pkg`, `review`, `version`) |
| [docs/cli/JSON_AND_PACKAGES.md](docs/cli/JSON_AND_PACKAGES.md) | CLI Users & AI Agents | Strict JSON/Markdown schemas, `.mbypreset`, `.meloberry/events.jsonl`, `.mbypkg` v0, error codes |
| [docs/cli/LAYOUTS_LINT_AND_WEBAPP.md](docs/cli/LAYOUTS_LINT_AND_WEBAPP.md) | CLI Users & AI Agents | Two-tier 22-target layout system, all core properties, lint codes, WebApp output, CDP verifier & telemetry |
| [docs/cli/AI_AGENT_PLAYBOOK.md](docs/cli/AI_AGENT_PLAYBOOK.md) | AI Agents | Minimal-token 3-step workflows (`check` → `session save` → `build`/`pkg export`), `mby preset`, `mby pdf` |
| [docs/GUI.md](docs/GUI.md) | Studio Users & Contributors | Win32 + WebView2 Studio guide, CLI flags, Auto-save Studio, Partial Study Reader, Contextual PDF Workbench, Layout Editor, JSON-RPC & live sync |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Contributors | Clean Architecture rules, 11 vertical domains, DI roots, ports/adapters, unified `<SessionId>.db` + `PendingSpecs`, rollback, test suites |
| [docs/BUILD_AND_RELEASE.md](docs/BUILD_AND_RELEASE.md) | Maintainers | External workspace `../scripts/` toolchain, Inno Setup 6 unified installer (`installer/meloberry.iss`), and release checklist |
| [AGENTS.md](AGENTS.md) | Coding Agents | Monorepo directives, architecture invariants, and verification commands |
| [ANALYSIS_EXTENSION.md](ANALYSIS_EXTENSION.md) | Contributors | Post-Phase 11 spaced-repetition & AI-agent telemetry extension roadmap |

---

## License

**Meloberry** (`doc-shashank/meloberry`) — <https://github.com/doc-shashank/meloberry>
Copyright (C) 2025-2026 Shashank Agrahari

This program is free software: you can redistribute it and/or modify it under the terms of the **GNU Affero General Public License** as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See [LICENSE.txt](LICENSE.txt) for the full license text.
