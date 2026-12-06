# AI Agent Playbook

Minimal-token recipes for AI coding agents authoring study WebApps with `mby`.

---

## 1. Bootstrap Context in One Call

```bash
mby prime --json
# Or target specific specs in an AGENTS.md contract:
mby prime --topics mcq,flashcard,diagram-explore --container session --format agents-md -o ./AGENTS.md --json
```

---

## 2. Canonical Live Agent Workflow (Studio-Synced)

When working in a workspace opened in Meloberry Studio, `mby` automatically emits `.meloberry/events.jsonl` signals so the Studio UI updates live:

```bash
# 1. Inspect current draft
mby draft get --workspace . --json

# 2. Batch-author components, specs, and content atomically
mby draft batch ./draft-plan.json --workspace . --json

# 3. Verify readiness & content validation before finalizing
mby check --readiness --workspace . --json

# 4. Compile WebApp + all 4 themes + headless CDP verification
mby draft finalize --workspace . --all-themes --verify --json
```

### Syncing Draft <-> Workspace / Source
- `mby draft sync <src|wsId> --workspace . --json` — Re-projects an existing workspace or Markdown/JSON source back into `.meloberry/draft.json`.
- `mby build <target> --sync-draft --json` or `mby apply <src> --sync-draft --json` — Updates `.meloberry/draft.json` alongside a build/apply.

---

## 3. Low-Token PDF Figure Extraction (`mby pdf`)

```bash
# 1. Check melomg availability & ONNX runtime
mby pdf status --json

# 2. Index figures in a textbook chapter
mby pdf index ./chapter4.pdf --workspace . --json

# 3. Extract specific figures with optional label obfuscation (writes assets/ + .masks.json + emits assets_updated)
mby pdf extract ./chapter4.pdf "Figure 4.1" "Figure 4.2" --workspace . --obfuscate-labels --json
```

Use the generated `assets/*.png` and `.masks.json` sidecars directly in `relabel` or `diagram-explore` specs.

---

## 4. One-Shot Ephemeral Compile & Verify

```bash
mby build ./articles/ -o ./dist_web --ephemeral --all-themes --verify --json
```
