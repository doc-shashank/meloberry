# Meloberry

> **Pre-release Notice:** Actively being developed so there will be a lot of breaking changes. Uninstalling the previous installation before installing a new build is recommended.

**Meloberry** is a local-first study authoring studio and deterministic WebApp compiler. Content authors and AI coding agents supply structured study material—articles, diagrams, clinical cases, and interactive quizzes—via JSON, Markdown, or the desktop studio, while Meloberry owns themes, bounded layout profiles, lint validation, portable `.mbypkg` packaging, and offline HTML/CSS/JS rendering.

---

## Highlights

- **19 Content Specs & 2 Container Kinds:** Author **Study Sessions** (`Session_*`, combining Article and Quiz components) or **Standalone Quizzes** (`Set_*`) across **7 article block specs** (`text`, `image`, `callout`, `table`, `diagram-explore`, `reveal`, `link`) and **12 question specs** (`mcq`, `flashcard`, `fill-blank`, `assertion-reason`, `spot-error`, `diff`, `mechanism`, `relabel`, `case`, `classify`, `match`, `numeric`).
- **Two Authoring Surfaces (Windows x64):**
  - **Meloberry CLI (`mby`)** — `.NET 10` CLI designed for AI agents and scripts (`--json`, `stdin` via `-`, atomic `batch` / `draft batch` transactions, `AGENTS.md` contract generation, and headless Edge/Chrome CDP verification).
  - **Meloberry GUI Studio (`Meloberry.exe`)** — Single-instance Win32 + WebView2 desktop studio for Windows with 4 workflows (*Create New*, *Edit Existing*, *Viewer*, *Image Extractor*), an embedded **19-Spec Layout Editor**, 4 themes (*Berry*, *Light*, *Dark*, *Paper*), and live cross-process sync over `.meloberry/events.jsonl`.
- **Optional PDF Figure Extraction (`melomg`):** Subprocess integration with standalone `melomg.exe` for ONNX-powered figure detection, extraction, and label masking from PDFs.
- **Deterministic Offline WebApps:** Tree-shaken standalone HTML/CSS/JS bundles with KaTeX math subsetting, full-text search index, 4-theme `postMessage` bridge (`--all-themes`), spaced-repetition review decks (`mby review`), and portable `.mbypkg` v0 archives.

---

## Prerequisites

- **Runtime:** [.NET 10 SDK / Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- **Windows GUI:** [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) (pre-installed on Windows 10/11)
- **Headless Verification (`--verify` / `--headless`):** Microsoft Edge or Google Chrome (or set `MBY_BROWSER_PATH`)
- **PDF Figure Extraction (`mby pdf` / GUI Image Extractor):** Optional standalone `melomg.exe` (installed via `Meloberry-MELOMG-<ver>-Setup.exe` or `MELOMG_EXE`); run `mby pdf install` (or use the GUI) to download the ONNX runtime and YOLO model.

---

## Quick Start

### Build & Verify from Source

```powershell
# Initialize submodules (if not already cloned with --recursive)
git submodule update --init --recursive

# Run full verification gate (Meloberry.sln + modules/melomg/Melomg.sln + cleanliness)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/verify-all.ps1
```

### Using the CLI (`mby`)

```bash
# Compact AI-agent grammar card (also printed by `mby` or `mby --help`)
mby prime

# Inspect all 29 spec topics, templates, and SVG icons
mby spec --templates --icons --json

# One-shot compile & headless CDP verification from a Markdown directory
mby build ./articles/ -o ./study_web --all-themes --verify --json
```

### Launching the Desktop Studio (`Meloberry.Gui`)

```powershell
dotnet run --project src/apps/Meloberry.Gui/Meloberry.Gui.csproj -- --workspace ./my_study
```

### Windows Installers

Pre-configured Inno Setup 6 installers are built via `scripts/build-installers.ps1` into `app/installers/`:
- **Meloberry** (`Meloberry-<ver>-Setup.exe`): Unified installer bundling **Meloberry GUI Studio (`Meloberry.exe`)** and **Meloberry CLI (`mby.exe`)** with shared core libraries, optional `PATH` registration, Explorer context menu, and docs (`docs/GUI.md` + `docs/cli/*.md`) into `{autopf}\Meloberry`.
- **Meloberry MELOMG** (`Meloberry-MELOMG-<ver>-Setup.exe`): Independent optional installer for `melomg.exe` + PDFium/ONNX libraries + `docs/*.md`, defaulting to `{MeloberryInstallDir}\MELOMG` with Windows registry auto-discovery.

---

## Documentation Index

| Guide | Audience | Contents |
| :--- | :--- | :--- |
| [docs/README.md](docs/README.md) | Everyone | Documentation hub linking all CLI, GUI, architecture, and release guides |
| [docs/cli/README.md](docs/cli/README.md) | CLI Users & AI Agents | Addressing, global flags, environment variables, JSON envelopes, exit codes |
| [docs/cli/COMMANDS.md](docs/cli/COMMANDS.md) | CLI Users & AI Agents | Complete reference for all 12 `mby` commands (`prime` through `version`, including `review`) |
| [docs/cli/JSON_AND_PACKAGES.md](docs/cli/JSON_AND_PACKAGES.md) | CLI Users & AI Agents | Strict JSON/Markdown schemas, `.mbypreset`, `.meloberry/events.jsonl`, `.mbypkg` v0, error codes |
| [docs/cli/LAYOUTS_LINT_AND_WEBAPP.md](docs/cli/LAYOUTS_LINT_AND_WEBAPP.md) | CLI Users & AI Agents | Two-tier 20-target layout system, all 21 properties, lint codes, WebApp output, CDP verifier & telemetry |
| [docs/cli/AI_AGENT_PLAYBOOK.md](docs/cli/AI_AGENT_PLAYBOOK.md) | AI Agents | Minimal-token Live Agent & one-shot workflows, `draft batch`, `draft sync`, `mby pdf` |
| [docs/GUI.md](docs/GUI.md) | Studio Users & Contributors | Win32 + WebView2 Studio guide, CLI flags, 4 workflows, direct-core Layout Editor, JSON-RPC & live sync |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Contributors | Clean Architecture rules, DI roots, ports/adapters, SQLite v2 schemas, rollback, test suites |
| [docs/BUILD_AND_RELEASE.md](docs/BUILD_AND_RELEASE.md) | Maintainers | `scripts/` reference, Inno Setup 6 installers, and release version-bump checklist |
| [AGENTS.md](AGENTS.md) | Coding Agents | Monorepo directives, submodule rules, and verification commands |
| [ANALYSIS_EXTENSION.md](ANALYSIS_EXTENSION.md) | Contributors | Post-Phase 11 spaced-repetition & AI-agent telemetry extension roadmap |

---

## License

**Meloberry** (`doc-shashank/meloberry`) — <https://github.com/doc-shashank/meloberry>
Copyright (C) 2025-2026 Shashank Agrahari

This program is free software: you can redistribute it and/or modify it under the terms of the **GNU Affero General Public License** as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See [LICENSE.txt](LICENSE.txt) for the full license text.
