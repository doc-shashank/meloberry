# Meloberry Analysis & Spaced-Repetition Extension Roadmap (Post-Phase 11)

Phase 11 delivers the local-first Spaced-Repetition baseline: runtime slide telemetry (`player.js`), idempotent SQLite persistence in `<app-data>/review_schedule.db`, `DynamicMultiplierReviewScheduler`, cross-workspace review deck compilation (`BuildReviewDeckWorkflow`), and thin CLI/GUI surfaces (`mby review`, Landing Page "Due Today" badge).

This document captures the known limitations of that starter implementation and concrete Phase 12+ extensions to close the loop between learner study telemetry and the AI authoring agent.

---

## 1. Current Gaps in the Phase 11 Baseline

* **Coarse grading signal in `player.js`**: Graded questions only record `isCorrect`, `firstTryCorrect`, and `checkAttempts`; flashcards only record a 2-state `known` / `needsReview` toggle. Composite specs (`case`, `relabel`, `match`, `classify`) collapse partial misses (for example, missing 1 of 8 diagram labels) into a single boolean `isCorrect: false`.
* **One-way AI authoring loop**: `review_schedule.db` sits outside the study project folder, `AGENTS.md` treats `mby analyze` purely as a pre-release QA check, and `WeakItemIds` are opaque IDs without prompts, options, chosen distractors, or source Markdown file paths.
* **Fragile identity across AI re-authoring**: Re-running `build_study.py` + `mby draft sync` / `draft finalize` can regenerate `QuestionId` values, silently orphaning existing SRS scheduling history until `--prune-orphans` removes it.
* **Offline & Android telemetry friction**: `file://` playback and Android `.mbypkg` playback lack a live `/api/analysis` endpoint and require manual `.analysis.json` export + `mby analyze --ingest`. Cross-workspace origin metadata (`sourceWorkspaceId`, `sourceQuestionId`) also needs explicit `.mbypkg` `v0` manifest/question support to enable automatic writeback from Android review decks.
* **No concept-level or distractor analytics**: Scheduling is keyed solely by `(WorkspaceId, QuestionId)` with no roll-up by component/topic or tracking of recurring wrong distractors.

---

## 2. Planned Extensions

### Extension A — Hydrated Agent Diagnostics (`mby review insights`)
* **Command**: `mby review insights --workspace <id|path> [--top 15] [--json]`
* **Behavior**: Joins `review_schedule.db` (highest lapses, lowest multiplier, overdue, slowest solve time) with `IWorkspaceRepository` and `draft.json` to emit a token-efficient JSON dossier containing:
  * `questionId`, `refKey`, `kind`, and source `./content/*.md` path
  * Question stem/prompt, paired article title, and explanation excerpt
  * `lapses`, `reps`, `multiplier`, `avgTimeSpentMs`, and most-selected wrong distractor indices/text
* **Goal**: Gives the authoring AI agent full diagnostic context in a single CLI call so it can fix ambiguous prompts or add targeted remedial callouts/mnemonics.

### Extension B — Workspace-Local Telemetry Sidecar & Event Stream
* Whenever `RecordAnalysisToScheduleHandler` ingests a session for a workspace with a known project root:
  * Write/update `.meloberry/study-summary.json` (due count, recent accuracy trend, top weak `refKey`s, last studied UTC timestamp).
  * Append a `study_session_completed` event to `.meloberry/events.jsonl`.
* **Goal**: Surfaces learner struggle signals directly inside the workspace folder where authoring agents already operate, without exposing `<app-data>/review_schedule.db`.

### Extension C — `refKey`-Anchored SRS Identity
* Add a nullable `RefKey` column (with index on `(WorkspaceId, RefKey)`) to `ReviewCards` in `review_schedule.db` (`PRAGMA user_version = 2`).
* On ingestion or `draft finalize`, reconcile cards by `(WorkspaceId, RefKey)` when `QuestionId` changes so AI edits or script rebuilds preserve scheduling intervals instead of resetting progress.

### Extension D — Granular Runtime Telemetry (`player.js`)
* Add optional 4-tier flashcard rating (`Again` / `Hard` / `Good` / `Easy`) alongside the quick 2-state toggle.
* Emit structured `subItemResults` for composite question types:
  * `case`: per-sub-question pass/fail and chosen option
  * `relabel`: missed pin IDs/labels
  * `match` / `classify`: missed pair/category IDs
  * `fill-blank`: missed blank indices
* Include optional `sourceWorkspaceId` / `sourceQuestionId` metadata in `.mbypkg` `v0` payloads so Android-exported review decks support automatic card writeback on report ingestion.

### Extension E — Authoring Agent Remediation Loop (`AGENTS.md` + Studio)
* Add a post-study remediation workflow to `AgentsMdRenderer` (`mby review insights` -> update `build_study.py` / Markdown with targeted drills and callouts -> `mby draft sync` -> `mby draft finalize`).
* Add a **"Copy Remediation Prompt"** button in Meloberry Studio's analysis/review view that packages the latest weak items into a ready-to-paste prompt for the authoring agent.
