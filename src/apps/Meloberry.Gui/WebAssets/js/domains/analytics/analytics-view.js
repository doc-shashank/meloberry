import { rpc, toast, esc } from "../../core/rpc.js";
import { copyToClipboard } from "../../core/utils.js";
import { hydrateIcons } from "../../core/icons.js";
import { mountCustomSelect } from "../../core/dropdown.js";
import { getEffectiveExportDirectory } from "../../core/state.js";
import {
  formatDurationMs,
  formatShortDate,
  formatShortDateTime,
  buildForecastSvg,
  buildAccuracyTrendSvg
} from "./analytics-charts.js";

const STORAGE_WATCHED_IMPORT_DIR = "meloberry.gui.analytics.watchedImportDir";
const STORAGE_LEECH_THRESHOLD = "meloberry.gui.analytics.leechThreshold";

function loadWatchedImportDir() {
  try { return (localStorage.getItem(STORAGE_WATCHED_IMPORT_DIR) || "").trim(); } catch { return ""; }
}
function saveWatchedImportDir(dir) {
  try {
    if (dir) localStorage.setItem(STORAGE_WATCHED_IMPORT_DIR, dir);
    else localStorage.removeItem(STORAGE_WATCHED_IMPORT_DIR);
  } catch { /* ignore */ }
}
function loadLeechThreshold() {
  try {
    const raw = parseInt(localStorage.getItem(STORAGE_LEECH_THRESHOLD) || "4", 10);
    return Number.isFinite(raw) && raw >= 1 && raw <= 50 ? raw : 4;
  } catch { return 4; }
}
function saveLeechThreshold(n) {
  try { localStorage.setItem(STORAGE_LEECH_THRESHOLD, String(n)); } catch { /* ignore */ }
}

export function createAnalyticsController(
  containerEl,
  { onOpenReviewDeck, onOpenCramDeck, onOpenViewer, onRefreshReviewStatus }
) {
  let active = false;
  let loading = false;
  let errorMessage = "";
  let subjectFilter = "";
  let topicFilter = "";
  let workspaceFilter = "";
  let drillSubject = ""; // For Mastery panel Subject -> Topic drill-down
  let windowDays = 30;
  let activeTab = "weak";
  let leechesOnly = false;
  let leechThreshold = loadLeechThreshold();
  let watchedImportDir = loadWatchedImportDir();
  let lastImportSummary = "";
  let dashboard = null;
  let insights = null;
  let reqSeq = 0;
  let examTargetWsId = "";
  let mountedSelects = [];

  const destroySelects = () => {
    for (const s of mountedSelects) {
      try { s?.destroy?.(); } catch { /* ignore */ }
    }
    mountedSelects = [];
  };

  const getScopeParams = () => ({
    subject: subjectFilter || undefined,
    topic: topicFilter || undefined,
    workspaceId: workspaceFilter || undefined
  });

  const loadData = async (autoSyncFolder = false) => {
    if (!rpc.isAvailable) return;
    const mySeq = ++reqSeq;
    loading = true;
    errorMessage = "";
    render();

    try {
      if (autoSyncFolder && watchedImportDir) {
        try {
          const syncRes = await rpc.call("analytics.ingestFolder", { folderPath: watchedImportDir });
          if (syncRes && syncRes.importedCount > 0) {
            const updatedCards = Number(syncRes.totalCardsUpdated || 0);
            lastImportSummary = `Auto-synced ${syncRes.importedCount} new report(s) (${updatedCards} card update(s)) from watched folder.`;
            toast(`Synced ${syncRes.importedCount} offline report(s).`, "ok");
            onRefreshReviewStatus?.();
          }
        } catch {
          // Non-fatal if watched folder was disconnected
        }
      }

      const scope = getScopeParams();
      const [dashRes, insRes] = await Promise.all([
        rpc.call("analytics.dashboard", {
          ...scope,
          windowDays: windowDays ?? undefined,
          leechThreshold
        }),
        rpc.call("analytics.insights", {
          ...scope,
          top: 40,
          leechesOnly
        })
      ]);
      if (!active || mySeq !== reqSeq) return;
      dashboard = dashRes;
      insights = insRes;
    } catch (err) {
      if (!active || mySeq !== reqSeq) return;
      errorMessage = err?.message || "Failed to load analytics data.";
    } finally {
      if (mySeq === reqSeq) {
        loading = false;
        if (active) render();
      }
    }
  };

  const handleImportFilesPicker = async () => {
    if (!rpc.isAvailable) return;
    try {
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Import Meloberry Study Report (.analysis.json)",
        filter: "Analysis Reports (*.analysis.json;*.json)|*.analysis.json;*.json|All Files (*.*)|*.*"
      });
      if (!picked?.path) return;
      const res = await rpc.call("analytics.ingestReport", {
        filePath: picked.path,
        sourceOrigin: "studio-file-import"
      });
      const note = res.alreadyIngested
        ? `Skipped duplicate report (${res.title || res.workspaceId}).`
        : `Imported '${res.title || res.workspaceId}': ${res.cardsUpdated} card(s) updated${res.reconciledRefKeys > 0 ? `, ${res.reconciledRefKeys} refKey(s) reconciled` : ""}.`;
      lastImportSummary = note;
      toast(note, res.alreadyIngested ? "info" : "ok");
      onRefreshReviewStatus?.();
      await loadData(false);
    } catch (err) {
      toast(err.message || "Could not import report.", "error");
    }
  };

  const handleDroppedFiles = async (fileList) => {
    const files = Array.from(fileList || []).filter((f) => /\.json$/i.test(f.name));
    if (files.length === 0) {
      toast("Drop one or more .analysis.json files.", "warn");
      return;
    }
    let imported = 0;
    let duplicates = 0;
    let failed = 0;
    let cardsUpdated = 0;
    for (const file of files) {
      try {
        const text = await file.text();
        const res = await rpc.call("analytics.ingestReport", {
          inlineJson: text,
          sourceOrigin: "studio-dropzone"
        });
        if (res.alreadyIngested) duplicates++;
        else {
          imported++;
          cardsUpdated += Number(res.cardsUpdated || 0);
        }
      } catch {
        failed++;
      }
    }
    lastImportSummary = `Drop import: ${imported} imported (${cardsUpdated} card update(s)), ${duplicates} duplicate(s), ${failed} error(s).`;
    toast(lastImportSummary, failed > 0 && imported === 0 ? "error" : "ok");
    onRefreshReviewStatus?.();
    await loadData(false);
  };

  const handleChooseWatchedFolder = async () => {
    if (!rpc.isAvailable) return;
    try {
      const picked = await rpc.call("shell.dialog.openFolder", {
        title: "Select Offline / Android Reports Import Folder"
      });
      if (!picked?.path) return;
      watchedImportDir = picked.path;
      saveWatchedImportDir(watchedImportDir);
      await handleSyncWatchedFolderNow();
    } catch (err) {
      toast(err.message || "Could not pick folder.", "error");
    }
  };

  const handleSyncWatchedFolderNow = async () => {
    if (!watchedImportDir) return;
    try {
      const res = await rpc.call("analytics.ingestFolder", { folderPath: watchedImportDir });
      const scanned = Number(res.scannedFiles ?? 0);
      const imported = Number(res.importedCount ?? 0);
      const updated = Number(res.totalCardsUpdated ?? 0);
      const duplicates = Number(res.duplicateCount ?? 0);
      const failed = Number(res.failedCount ?? 0);
      lastImportSummary = `Folder sync (${scanned} scanned): ${imported} imported (${updated} card update(s)), ${duplicates} duplicate(s), ${failed} error(s).`;
      toast(lastImportSummary, failed > 0 && imported === 0 ? "error" : "ok");
      onRefreshReviewStatus?.();
      await loadData(false);
    } catch (err) {
      toast(err.message || "Folder sync failed.", "error");
    }
  };

  const handleExportReviewPack = async () => {
    if (!rpc.isAvailable) return;
    try {
      const defaultDir = getEffectiveExportDirectory();
      const dateStamp = new Date().toISOString().slice(0, 10).replace(/-/g, "");
      const picked = await rpc.call("shell.dialog.saveFile", {
        title: "Export Spaced-Repetition Review Pack (.mbypkg)",
        filter: "Meloberry Package (*.mbypkg)|*.mbypkg",
        defaultFileName: `review-deck-${dateStamp}.mbypkg`,
        initialDirectory: defaultDir || undefined
      });
      if (!picked?.path) return;
      const res = await rpc.call("review.exportDeck", {
        outputPath: picked.path,
        ...getScopeParams(),
        limit: 50,
        targetPlatform: "android",
        includeLayout: true,
        defaultExportDirectory: defaultDir || undefined
      });
      toast(`Exported Review Pack (${res?.includedCount ?? 0} card(s)) to ${res?.packagePath || picked.path}.`, "ok");
    } catch (err) {
      toast(err?.message || "Could not export review pack.", "error");
    }
  };

  const handleRepairCardLinks = async () => {
    if (!rpc.isAvailable) return;
    try {
      const res = await rpc.call("review.reconcile", {
        workspaceId: workspaceFilter || undefined
      });
      const count = Number(res?.reconciledCount ?? 0);
      const scanned = Number(res?.scannedWorkspaces ?? 0);
      toast(
        count > 0
          ? `Repaired ${count} card link(s) across ${scanned} session(s).`
          : `Checked ${scanned} session(s) — all card links are already synchronized.`,
        "ok"
      );
      onRefreshReviewStatus?.();
      await loadData(false);
    } catch (err) {
      toast(err?.message || "Failed to repair card links.", "error");
    }
  };

  const buildSingleItemPrompt = (item) => {
    const lines = [
      `# Remediation Request — ${item.questionId}`,
      `- Session: ${item.workspaceTitle} (${item.workspaceId})`,
      item.refKey ? `- RefKey: ${item.refKey}` : null,
      item.topicTitle ? `- Topic: ${item.topicTitle}` : null,
      `- Type: ${item.questionKind} | Lapses: ${item.lapses} | Multiplier: ${Number(item.multiplier).toFixed(2)}x | Avg Time: ${formatDurationMs(item.avgTimeSpentMs)}`,
      `- Question Prompt: ${item.promptExcerpt}`,
      item.topDistractors?.length ? `- Frequent Distractors: ${item.topDistractors.join(", ")}` : null,
      item.topMissedSubItems?.length ? `- Frequently Missed Sub-Items: ${item.topMissedSubItems.join(", ")}` : null,
      "",
      "Please strengthen the explanation and add a targeted reinforcement item to resolve this misconception."
    ].filter(Boolean);
    return lines.join("\n");
  };

  const renderWeakTab = () => {
    const items = insights?.items || [];
    const totalReturned = items.length;
    const missingSource = Number(insights?.missingSourceCount || 0);

    return `
      <div class="an-diag-controls" style="justify-content:space-between;padding-bottom:10px;border-bottom:1px solid var(--border);">
        <div class="an-diag-controls">
          <label class="an-inline-check">
            <input type="checkbox" id="anLeechesOnlyChk" ${leechesOnly ? "checked" : ""} />
            <span>Leeches only</span>
          </label>
          <span class="an-threshold-wrap">
            <span>Leech threshold</span>
            <input type="number" id="anLeechThresholdInput" class="an-threshold-input an-tabular" min="1" max="50" value="${leechThreshold}" />
            <button type="button" id="btnApplyLeechThreshold" class="btn btn-xs btn-ghost">Apply</button>
          </span>
        </div>
        <div class="an-diag-controls">
          <button type="button" id="btnAnRepairLinks" class="btn btn-xs btn-ghost" title="Repair tracked card links after editing session drafts">Repair Card Links</button>
          <button type="button" id="btnCopyAllRemediation" class="btn btn-xs btn-ghost" ${totalReturned === 0 ? "disabled" : ""}>Copy AI Remediation Prompt</button>
          <button type="button" id="btnBuildFocusedDrill" class="btn btn-xs btn-primary" ${totalReturned === 0 ? "disabled" : ""}>Practice Cram Deck</button>
        </div>
      </div>
      ${missingSource > 0 ? `<div class="an-panel-meta" style="margin-top:8px;">${missingSource} item(s) reference moved or deleted sessions.</div>` : ""}
      ${totalReturned === 0
        ? `<div class="an-panel-meta" style="padding:18px 0;">${leechesOnly ? "No active leech cards in this scope." : "No weak cards flagged yet — keep studying!"}</div>`
        : `<div class="an-rows">
            ${items.map((it, idx) => {
              const distText = it.topDistractors?.length ? `Trap: ${it.topDistractors.join(", ")}` : "";
              const subText = it.topMissedSubItems?.length ? `Missed: ${it.topMissedSubItems.join(", ")}` : "";
              const trap = [distText, subText].filter(Boolean).join(" · ");
              const userResp = it.latestUserResponse
                ? `Answer: ${String(it.latestUserResponse).slice(0, 160)}${String(it.latestUserResponse).length > 160 ? "…" : ""}`
                : "";
              const photoNote = Array.isArray(it.latestResponseAttachmentPaths) && it.latestResponseAttachmentPaths.length > 0
                ? `Attached Photos (${it.latestResponseAttachmentPaths.length}): ${it.latestResponseAttachmentPaths.join(", ")}`
                : "";
              const aiFb = it.latestAiFeedback
                ? `AI Feedback${it.latestAiFeedback.scorePercent != null ? ` (${Math.round(it.latestAiFeedback.scorePercent)}%)` : ""}: ${String(it.latestAiFeedback.critiqueMarkdown || "").slice(0, 160)}`
                : "";
              return `
                <div class="an-row">
                  <div class="an-row-main">
                    <div class="an-row-stem">${esc(it.promptExcerpt || it.questionId)}</div>
                    <div class="an-row-meta an-tabular">
                      ${it.isLeech ? `<span class="an-sig-bad">LEECH</span> &middot; ` : ""}${esc(it.questionKind)} &middot; ${it.lapses} lapse${it.lapses === 1 ? "" : "s"} &middot; ${Number(it.multiplier).toFixed(2)}x &middot; avg ${formatDurationMs(it.avgTimeSpentMs)}${it.topicTitle ? ` &middot; ${esc(it.topicTitle)}` : ""}
                    </div>
                    ${trap ? `<div class="an-row-trap">${esc(trap)}</div>` : ""}
                    ${userResp ? `<div class="an-panel-meta" style="margin-top:4px;">${esc(userResp)}</div>` : ""}
                    ${photoNote ? `<div class="an-panel-meta" style="margin-top:4px;">${esc(photoNote)}</div>` : ""}
                    ${aiFb ? `<div class="an-row-trap" style="color:var(--accent);margin-top:4px;">${esc(aiFb)}</div>` : ""}
                  </div>
                  <div class="an-row-actions">
                    <button type="button" class="btn btn-xs btn-ghost" data-copy-item-idx="${idx}">Copy AI Prompt</button>
                  </div>
                </div>
              `;
            }).join("")}
          </div>`
      }
    `;
  };

  const renderExamTab = () => {
    const targets = dashboard?.examTargets || [];
    const wsOptions = dashboard?.workspaceOptions || [];
    if (!examTargetWsId || !wsOptions.some((w) => w.id === examTargetWsId)) {
      examTargetWsId = workspaceFilter || wsOptions[0]?.id || "";
    }
    const defaultDate = new Date(Date.now() + 14 * 86400_000).toISOString().slice(0, 10);
    const totalCards = Number(dashboard?.kpis?.totalTrackedCards || 0);
    const dueTodayCount = Number(dashboard?.kpis?.dueTodayCount || 0);

    return `
      <form id="anExamForm" class="an-exam-form">
        <div class="an-field">
          <span>Session</span>
          <div id="anExamWsHost"></div>
        </div>
        <label class="an-field">
          <span>Exam Name</span>
          <input id="anExamName" type="text" class="input" placeholder="e.g. Pharmacology Midterm" required />
        </label>
        <label class="an-field">
          <span>Exam Date</span>
          <input id="anExamDate" type="date" class="input an-tabular" value="${defaultDate}" required />
        </label>
        <label class="an-field">
          <span>Daily Cap</span>
          <input id="anExamCap" type="number" class="input an-tabular" min="1" max="500" value="40" />
        </label>
        <button type="submit" class="btn btn-h30 btn-primary" ${wsOptions.length === 0 ? "disabled" : ""}>Save Target</button>
      </form>
      <div class="an-diag-controls" style="justify-content:space-between;padding:10px 0;border-bottom:1px solid var(--border);">
        <div class="an-cram-note">
          Exam Cram decks launch in <strong>non-destructive practice mode</strong> by default — session accuracy is logged without shortening long-term SRS intervals.
        </div>
        <div class="row gap-8 wrap">
          <button type="button" class="btn btn-h30 btn-ghost" id="btnExportReviewPackExam" ${dueTodayCount === 0 ? "disabled" : ""} title="${dueTodayCount === 0 ? "No due review cards to export" : "Export due review pack (.mbypkg)"}">Export Review Pack (.mbypkg)</button>
          <button type="button" class="btn btn-h30 btn-primary" id="btnLaunchCramFromExam" ${totalCards === 0 ? "disabled" : ""}>Launch Weakest Items Cram Deck</button>
        </div>
      </div>
      ${targets.length === 0
        ? `<div class="an-panel-meta" style="padding:14px 0;">No exam countdown targets configured yet.</div>`
        : `<div class="an-rows">
            ${targets.map((t) => {
              const targetMs = new Date(t.targetDateUtc).getTime();
              const hasValidDate = Number.isFinite(targetMs);
              const daysLeft = hasValidDate ? Math.max(0, Math.ceil((targetMs - Date.now()) / 86400_000)) : null;
              const wsTopicCards = (dashboard?.topicMastery || [])
                .filter((tm) => tm.workspaceId === t.workspaceId)
                .reduce((acc, tm) => acc + Number(tm.cardCount || 0), 0);
              const pace = hasValidDate
                ? (daysLeft > 0 ? Math.ceil(Math.max(1, wsTopicCards) / daysLeft) : wsTopicCards)
                : null;
              const urgencyCls = !hasValidDate
                ? "an-sig-muted"
                : (daysLeft <= 5 ? "an-sig-bad" : (daysLeft <= 14 ? "an-sig-warn" : "an-sig-ok"));
              const countdownLabel = hasValidDate
                ? `${daysLeft} day${daysLeft === 1 ? "" : "s"} left`
                : "Date TBD";
              const paceLabel = hasValidDate ? `${pace} card(s)/day` : "—";
              const wsTitle = wsOptions.find((w) => w.id === t.workspaceId)?.title || t.workspaceId;
              return `
                <div class="an-row">
                  <div class="an-row-main">
                    <div class="an-row-stem">${esc(t.examName)}</div>
                    <div class="an-row-meta an-tabular">
                      ${esc(wsTitle)} &middot; <span class="${urgencyCls}">${countdownLabel}</span> (${esc(hasValidDate ? formatShortDate(t.targetDateUtc) : "Date TBD")}) &middot; Recommended pace: ${paceLabel} (cap ${t.dailyCap})
                    </div>
                  </div>
                  <div class="an-row-actions" style="flex-direction:row;">
                    <button type="button" class="btn btn-xs btn-primary" data-cram-ws="${esc(t.workspaceId)}">Cram Deck</button>
                    <button type="button" class="btn btn-xs btn-ghost" data-del-exam-ws="${esc(t.workspaceId)}">Remove</button>
                  </div>
                </div>
              `;
            }).join("")}
          </div>`
      }
    `;
  };

  const renderHistoryTab = () => {
    const sessions = dashboard?.recentSessions || [];
    return `
      <div class="an-sync-grid">
        <div id="anDropzone" class="an-dropzone" tabindex="0">
          <div class="an-dropzone-title">Offline &amp; Android Report Dropzone</div>
          <div class="an-dropzone-sub">Drag and drop exported <code>.analysis.json</code> files here to ingest results and update spaced-repetition cards automatically.</div>
          <button type="button" class="btn btn-xs btn-primary" id="btnDropzoneBrowse" style="margin-top:4px;">Choose .analysis.json...</button>
        </div>
        <div class="an-watched-box">
          <div class="an-dropzone-title">Watched Import Folder</div>
          <div class="an-dropzone-sub">Automatically ingests new <code>.analysis.json</code> files (e.g., synced from Android) whenever you open Analytics.</div>
          <div class="an-watched-path an-tabular">${watchedImportDir ? esc(watchedImportDir) : `<span class="muted">Not configured</span>`}</div>
          <div class="an-diag-controls">
            <button type="button" class="btn btn-xs btn-ghost" id="btnPickWatchedFolder">${watchedImportDir ? "Change Folder..." : "Choose Folder..."}</button>
            ${watchedImportDir ? `<button type="button" class="btn btn-xs btn-primary" id="btnSyncWatchedNow">Sync Now</button><button type="button" class="btn btn-xs btn-ghost" id="btnClearWatchedFolder">Clear</button>` : ""}
          </div>
        </div>
      </div>
      ${lastImportSummary ? `<div class="an-import-log an-tabular" style="margin-top:10px;">${esc(lastImportSummary)}</div>` : ""}
      ${sessions.length === 0
        ? `<div class="an-panel-meta" style="padding:14px 0;">No study sessions ingested yet.</div>`
        : `<div class="an-rows">
            ${sessions.map((s) => {
              const accCls = s.gradedTotal === 0 ? "" : (s.gradedAccuracyPercent >= 80 ? "an-sig-ok" : (s.gradedAccuracyPercent >= 60 ? "an-sig-warn" : "an-sig-bad"));
              const scoreText = s.gradedTotal > 0
                ? `<span class="${accCls}">${Number(s.gradedAccuracyPercent).toFixed(1)}%</span> (${s.gradedCorrectFinal}/${s.gradedTotal}, first-try ${s.gradedCorrectFirstTry})`
                : `${s.flashcardTotal} flashcard(s)`;
              const taxText = s.subject ? `${esc(s.subject)}${s.topic ? ` / ${esc(s.topic)}` : ""} &middot; ` : "";
              return `
                <div class="an-row">
                  <div class="an-row-main">
                    <div class="an-row-stem">${esc(s.title || s.workspaceId)}</div>
                    <div class="an-row-meta an-tabular">
                      ${taxText}${esc(formatShortDateTime(s.completedAtUtc))} &middot; mode: ${esc(s.sessionMode)} &middot; active ${formatDurationMs(s.totalDurationMs)} &middot; ${scoreText}${s.weakItemCount > 0 ? ` &middot; ${s.weakItemCount} weak` : ""}
                    </div>
                  </div>
                </div>
              `;
            }).join("")}
          </div>`
      }
    `;
  };

  const renderMasteryPanel = () => {
    const subjectMastery = Array.isArray(dashboard?.subjectMastery) ? dashboard.subjectMastery : [];
    const activeDrill = subjectFilter || drillSubject;
    const drilledObj = activeDrill
      ? subjectMastery.find((s) => String(s.subject || "").toLowerCase() === activeDrill.toLowerCase())
      : null;

    if (drilledObj) {
      const topics = Array.isArray(drilledObj.topics) ? drilledObj.topics : [];
      return `
        <div class="an-panel-head">
          <div class="row gap-6 wrap">
            ${!subjectFilter ? `<button type="button" class="btn btn-xs btn-ghost" id="btnAnMasteryBack">&larr; Subjects</button>` : ""}
            <h3 class="an-panel-title">${esc(drilledObj.subject)} &rsaquo; Topic Mastery</h3>
          </div>
          <span class="an-panel-meta an-tabular">${topics.length} topic(s)</span>
        </div>
        ${topics.length === 0
          ? `<div class="an-panel-meta">No topic telemetry recorded for this subject yet.</div>`
          : `<div class="an-topic-list">
              ${topics.map((tm) => {
                const pct = Math.max(0, Math.min(100, Number(tm.masteryPercent || 0)));
                const barCls = pct >= 75 ? "" : (pct >= 40 ? "is-warn" : "is-bad");
                return `
                  <button type="button" class="an-topic-row an-mastery-btn" data-an-pick-topic="${esc(tm.topic)}" data-an-pick-subject="${esc(drilledObj.subject)}">
                    <div class="an-topic-top">
                      <span class="an-topic-name" title="${esc(tm.topic)}">${esc(tm.topic)}</span>
                      <span class="an-topic-stats an-tabular">
                        ${pct.toFixed(0)}% &middot; ${tm.masteredCount}/${tm.cardCount} mastered${tm.dueCount > 0 ? ` &middot; ${tm.dueCount} due` : ""}${tm.leechCount > 0 ? ` &middot; <span class="an-sig-bad">${tm.leechCount} leech</span>` : ""}
                      </span>
                    </div>
                    <div class="an-bar-track"><div class="an-bar-fill ${barCls}" style="width:${pct}%"></div></div>
                  </button>
                `;
              }).join("")}
            </div>`
        }
      `;
    }

    return `
      <div class="an-panel-head">
        <h3 class="an-panel-title">Subject Mastery</h3>
        <span class="an-panel-meta an-tabular">${subjectMastery.length} subject(s)</span>
      </div>
      ${subjectMastery.length === 0
        ? `<div class="an-panel-meta">No mastery telemetry recorded yet.</div>`
        : `<div class="an-topic-list">
            ${subjectMastery.map((sm) => {
              const pct = Math.max(0, Math.min(100, Number(sm.masteryPercent || 0)));
              const barCls = pct >= 75 ? "" : (pct >= 40 ? "is-warn" : "is-bad");
              return `
                <button type="button" class="an-topic-row an-mastery-btn" data-an-drill-subject="${esc(sm.subject)}" title="Click to view Topic Mastery for ${esc(sm.subject)}">
                  <div class="an-topic-top">
                    <span class="an-topic-name">${esc(sm.subject)} <span class="muted" style="font-weight:500;font-size:11.5px;">(${sm.topicCount} topic${sm.topicCount === 1 ? "" : "s"})</span></span>
                    <span class="an-topic-stats an-tabular">
                      ${pct.toFixed(0)}% &middot; ${sm.masteredCount}/${sm.cardCount} mastered${sm.dueCount > 0 ? ` &middot; ${sm.dueCount} due` : ""}${sm.leechCount > 0 ? ` &middot; <span class="an-sig-bad">${sm.leechCount} leech</span>` : ""}
                    </span>
                  </div>
                  <div class="an-bar-track"><div class="an-bar-fill ${barCls}" style="width:${pct}%"></div></div>
                </button>
              `;
            }).join("")}
          </div>`
      }
    `;
  };

  const bindEvents = () => {
    const taxonomyOptions = Array.isArray(dashboard?.taxonomyOptions) ? dashboard.taxonomyOptions : [];
    const wsOptions = Array.isArray(dashboard?.workspaceOptions) ? dashboard.workspaceOptions : [];

    const subjectSelectHost = containerEl.querySelector("#anSubjectScopeHost");
    if (subjectSelectHost) {
      mountedSelects.push(mountCustomSelect(subjectSelectHost, {
        id: "anSubjectScope",
        value: subjectFilter,
        options: [
          { value: "", label: "All Subjects" },
          ...taxonomyOptions.map((s) => ({ value: s.subject, label: s.subject }))
        ],
        ariaLabel: "Filter by Subject",
        compact: true,
        onChange: (val) => {
          subjectFilter = val;
          topicFilter = "";
          workspaceFilter = "";
          drillSubject = val;
          void loadData(false);
        }
      }));
    }

    const topicSelectHost = containerEl.querySelector("#anTopicScopeHost");
    if (topicSelectHost) {
      const selectedSubjObj = taxonomyOptions.find((s) => String(s.subject).toLowerCase() === subjectFilter.toLowerCase());
      const topicList = selectedSubjObj ? selectedSubjObj.topics : [];
      mountedSelects.push(mountCustomSelect(topicSelectHost, {
        id: "anTopicScope",
        value: topicFilter,
        options: [
          { value: "", label: "All Topics" },
          ...topicList.map((t) => ({ value: t, label: t }))
        ],
        ariaLabel: "Filter by Topic",
        compact: true,
        disabled: !subjectFilter || topicList.length === 0,
        onChange: (val) => {
          topicFilter = val;
          workspaceFilter = "";
          void loadData(false);
        }
      }));
    }

    const sessionSelectHost = containerEl.querySelector("#anSessionScopeHost");
    if (sessionSelectHost) {
      const filteredWs = wsOptions.filter((w) => {
        if (subjectFilter && String(w.subject || "").toLowerCase() !== subjectFilter.toLowerCase()) return false;
        if (topicFilter && String(w.topic || "").toLowerCase() !== topicFilter.toLowerCase()) return false;
        return true;
      });
      mountedSelects.push(mountCustomSelect(sessionSelectHost, {
        id: "anSessionScope",
        value: workspaceFilter,
        options: [
          { value: "", label: "All Sessions" },
          ...filteredWs.map((w) => ({ value: w.id, label: w.title }))
        ],
        ariaLabel: "Filter by Session",
        compact: true,
        onChange: (val) => {
          workspaceFilter = val;
          void loadData(false);
        }
      }));
    }

    const examWsHost = containerEl.querySelector("#anExamWsHost");
    if (examWsHost) {
      mountedSelects.push(mountCustomSelect(examWsHost, {
        id: "anExamWs",
        value: examTargetWsId,
        options: wsOptions.length > 0
          ? wsOptions.map((w) => ({ value: w.id, label: w.title }))
          : [{ value: "", label: "No sessions found", disabled: true }],
        ariaLabel: "Exam Target Session",
        compact: true,
        disabled: wsOptions.length === 0,
        onChange: (val) => { examTargetWsId = val; }
      }));
    }

    containerEl.querySelector("#btnAnMasteryBack")?.addEventListener("click", () => {
      drillSubject = "";
      render();
    });

    for (const btn of containerEl.querySelectorAll("[data-an-drill-subject]")) {
      btn.addEventListener("click", () => {
        drillSubject = btn.dataset.anDrillSubject || "";
        render();
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-an-pick-topic]")) {
      btn.addEventListener("click", () => {
        const subj = btn.dataset.anPickSubject || "";
        const top = btn.dataset.anPickTopic || "";
        if (subj && subj !== "Uncategorized") subjectFilter = subj;
        if (top && top !== "General") topicFilter = top;
        workspaceFilter = "";
        void loadData(false);
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-an-window]")) {
      btn.addEventListener("click", () => {
        const raw = btn.dataset.anWindow;
        windowDays = raw === "all" ? null : Number(raw);
        void loadData(false);
      });
    }

    containerEl.querySelector("#btnAnStartReview")?.addEventListener("click", () => {
      onOpenReviewDeck?.({ limit: 30, ...getScopeParams() });
    });

    containerEl.querySelector("#btnAnExportReviewPack")?.addEventListener("click", () => void handleExportReviewPack());
    containerEl.querySelector("#btnExportReviewPackExam")?.addEventListener("click", () => void handleExportReviewPack());
    containerEl.querySelector("#btnAnRepairLinks")?.addEventListener("click", () => void handleRepairCardLinks());
    containerEl.querySelector("#btnAnImportReport")?.addEventListener("click", () => void handleImportFilesPicker());
    containerEl.querySelector("#btnAnOpenSessionEmpty")?.addEventListener("click", () => onOpenViewer?.());
    containerEl.querySelector("#btnAnImportEmpty")?.addEventListener("click", () => void handleImportFilesPicker());
    containerEl.querySelector("#btnAnRetry")?.addEventListener("click", () => void loadData(false));

    containerEl.querySelector("#anKpiLeechCard")?.addEventListener("click", () => {
      activeTab = "weak";
      leechesOnly = !leechesOnly;
      void loadData(false);
    });

    for (const tabBtn of containerEl.querySelectorAll("[data-an-tab]")) {
      tabBtn.addEventListener("click", () => {
        activeTab = tabBtn.dataset.anTab;
        render();
      });
    }

    containerEl.querySelector("#anLeechesOnlyChk")?.addEventListener("change", (e) => {
      leechesOnly = Boolean(e.target.checked);
      void loadData(false);
    });

    containerEl.querySelector("#btnApplyLeechThreshold")?.addEventListener("click", async () => {
      const inp = containerEl.querySelector("#anLeechThresholdInput");
      const val = Math.max(1, Math.min(50, parseInt(inp?.value || "4", 10) || 4));
      leechThreshold = val;
      saveLeechThreshold(val);
      try {
        await rpc.call("analytics.leechThreshold.set", { leechThreshold: val });
        toast(`Leech threshold updated to ${val} lapses.`, "ok");
        await loadData(false);
      } catch (err) {
        toast(err.message || "Failed to update threshold.", "error");
      }
    });

    containerEl.querySelector("#btnCopyAllRemediation")?.addEventListener("click", async () => {
      const prompt = insights?.remediationPrompt || "";
      if (!prompt) return;
      await copyToClipboard(prompt);
      toast("Copied AI remediation prompt to clipboard.", "ok");
    });

    containerEl.querySelector("#btnBuildFocusedDrill")?.addEventListener("click", () => {
      onOpenCramDeck?.({ limit: 30, ...getScopeParams(), leechesOnly });
    });

    for (const btn of containerEl.querySelectorAll("[data-copy-item-idx]")) {
      btn.addEventListener("click", async () => {
        const idx = Number(btn.dataset.copyItemIdx);
        const item = insights?.items?.[idx];
        if (!item) return;
        await copyToClipboard(buildSingleItemPrompt(item));
        toast("Copied item remediation prompt.", "ok");
      });
    }

    containerEl.querySelector("#anExamForm")?.addEventListener("submit", async (e) => {
      e.preventDefault();
      const wsId = examTargetWsId;
      const examName = containerEl.querySelector("#anExamName")?.value?.trim();
      const dateStr = containerEl.querySelector("#anExamDate")?.value?.trim();
      const dailyCap = parseInt(containerEl.querySelector("#anExamCap")?.value || "40", 10) || 40;
      if (!wsId || !examName || !dateStr) return;
      try {
        await rpc.call("analytics.examTarget.set", {
          workspaceId: wsId,
          examName,
          targetDateUtc: `${dateStr}T00:00:00Z`,
          dailyCap
        });
        toast(`Saved exam target '${examName}'.`, "ok");
        await loadData(false);
      } catch (err) {
        toast(err.message || "Failed to save exam target.", "error");
      }
    });

    containerEl.querySelector("#btnLaunchCramFromExam")?.addEventListener("click", () => {
      onOpenCramDeck?.({ limit: 30, ...getScopeParams(), leechesOnly: false });
    });

    for (const btn of containerEl.querySelectorAll("[data-cram-ws]")) {
      btn.addEventListener("click", () => {
        onOpenCramDeck?.({ limit: 30, workspaceId: btn.dataset.cramWs, leechesOnly: false });
      });
    }

    for (const btn of containerEl.querySelectorAll("[data-del-exam-ws]")) {
      btn.addEventListener("click", async () => {
        try {
          await rpc.call("analytics.examTarget.delete", { workspaceId: btn.dataset.delExamWs });
          toast("Removed exam target.", "ok");
          await loadData(false);
        } catch (err) {
          toast(err.message || "Could not remove exam target.", "error");
        }
      });
    }

    containerEl.querySelector("#btnDropzoneBrowse")?.addEventListener("click", () => void handleImportFilesPicker());

    const dz = containerEl.querySelector("#anDropzone");
    if (dz) {
      dz.addEventListener("dragover", (e) => { e.preventDefault(); dz.classList.add("is-dragover"); });
      dz.addEventListener("dragleave", () => dz.classList.remove("is-dragover"));
      dz.addEventListener("drop", (e) => {
        e.preventDefault();
        dz.classList.remove("is-dragover");
        void handleDroppedFiles(e.dataTransfer?.files);
      });
    }

    containerEl.querySelector("#btnPickWatchedFolder")?.addEventListener("click", () => void handleChooseWatchedFolder());
    containerEl.querySelector("#btnSyncWatchedNow")?.addEventListener("click", () => void handleSyncWatchedFolderNow());
    containerEl.querySelector("#btnClearWatchedFolder")?.addEventListener("click", () => {
      watchedImportDir = "";
      saveWatchedImportDir("");
      render();
    });
  };

  const render = () => {
    destroySelects();
    if (loading && !dashboard) {
      containerEl.innerHTML = `
        <div class="an-shell">
          <div class="an-kpi-strip">
            <div class="an-kpi"><div class="an-skeleton-row"></div></div>
            <div class="an-kpi"><div class="an-skeleton-row"></div></div>
            <div class="an-kpi"><div class="an-skeleton-row"></div></div>
            <div class="an-kpi"><div class="an-skeleton-row"></div></div>
          </div>
          <div class="an-panel">
            <div class="an-skeleton-row"></div>
            <div class="an-skeleton-row"></div>
            <div class="an-skeleton-row"></div>
          </div>
        </div>
      `;
      return;
    }

    if (errorMessage) {
      containerEl.innerHTML = `
        <div class="an-shell">
          <div class="an-empty">
            <h2>Could not load Analytics</h2>
            <p>${esc(errorMessage)}</p>
            <button type="button" id="btnAnRetry" class="btn btn-h30 btn-primary">Retry</button>
          </div>
        </div>
      `;
      bindEvents();
      return;
    }

    const kpis = dashboard?.kpis || {
      totalTrackedCards: 0, dueTodayCount: 0, overdueCount: 0,
      currentStreakDays: 0, bestStreakDays: 0,
      recentFirstTryAccuracyPercent: 0, recentFinalAccuracyPercent: 0,
      activeLeechCount: 0, totalReviewsInWindow: 0, sessionsInWindow: 0
    };
    const recentSessions = dashboard?.recentSessions || [];
    const hasAnyFilter = Boolean(subjectFilter || topicFilter || workspaceFilter);
    const isZeroState = !hasAnyFilter && kpis.totalTrackedCards === 0 && recentSessions.length === 0;

    if (isZeroState) {
      containerEl.innerHTML = `
        <div class="an-shell">
          <div class="an-empty">
            <span class="an-empty-icon" data-icon="ui/analytics"></span>
            <h2>Study Analytics &amp; Spaced Repetition</h2>
            <p>
              Complete any lesson in the Viewer or import an offline/Android <code>.analysis.json</code> report to unlock streaks, accuracy trends, 14-day review forecasts, Subject &amp; Topic mastery maps, leech alerts, and one-click AI remediation prompts.
            </p>
            <div class="row gap-8 wrap" style="justify-content:center;margin-top:6px;">
              <button type="button" id="btnAnOpenSessionEmpty" class="btn btn-h30 btn-primary">Open a Study Session</button>
              <button type="button" id="btnAnImportEmpty" class="btn btn-h30 btn-ghost">Import .analysis.json Report</button>
            </div>
          </div>
        </div>
      `;
      hydrateIcons(containerEl);
      bindEvents();
      return;
    }

    const windowOpts = [
      { id: "7", label: "7d", val: 7 },
      { id: "30", label: "30d", val: 30 },
      { id: "90", label: "90d", val: 90 },
      { id: "all", label: "All", val: null }
    ];

    const dueSignal = kpis.overdueCount > 0
      ? `<span class="an-sig-bad">${kpis.overdueCount} overdue</span>`
      : (kpis.dueTodayCount > 0 ? `<span class="an-sig-warn">Ready to review</span>` : `<span class="an-sig-ok">Caught up</span>`);

    const accSignal = kpis.sessionsInWindow === 0
      ? "No graded runs in window"
      : `First-try <span class="an-tabular">${Number(kpis.recentFirstTryAccuracyPercent).toFixed(1)}%</span> &middot; ${kpis.sessionsInWindow} session(s)`;

    const leechSignal = kpis.activeLeechCount > 0
      ? `<span class="an-sig-bad">Action needed</span> &middot; Click to filter`
      : `<span class="an-sig-ok">None flagged</span> (${leechThreshold}+ lapses)`;

    containerEl.innerHTML = `
      <div class="an-shell">
        <div class="an-header">
          <div class="an-header-left">
            <div class="an-cascade-bar">
              <div id="anSubjectScopeHost" class="an-cascade-slot"></div>
              <div id="anTopicScopeHost" class="an-cascade-slot"></div>
              <div id="anSessionScopeHost" class="an-cascade-slot"></div>
            </div>
            <div class="an-seg" role="group" aria-label="Date range">
              ${windowOpts.map((opt) => `
                <button type="button" class="an-seg-btn ${windowDays === opt.val ? "active" : ""}" data-an-window="${opt.id}">${opt.label}</button>
              `).join("")}
            </div>
          </div>
          <div class="an-header-actions">
            <button type="button" id="btnAnImportReport" class="btn btn-h30 btn-ghost">Import Report</button>
            <button type="button" id="btnAnExportReviewPack" class="btn btn-h30 btn-ghost" ${kpis.dueTodayCount === 0 ? "disabled" : ""} title="Export due cards as a portable .mbypkg for Android/offline study">Export Review Pack</button>
            <button type="button" id="btnAnStartReview" class="btn btn-h30 btn-primary" ${kpis.dueTodayCount === 0 ? "disabled" : ""}>
              Start Daily Review${kpis.dueTodayCount > 0 ? ` (${kpis.dueTodayCount})` : ""}
            </button>
          </div>
        </div>

        <div class="an-kpi-strip">
          <div class="an-kpi">
            <div class="an-kpi-label"><span>Due Today</span></div>
            <div class="an-kpi-val an-tabular">${kpis.dueTodayCount}</div>
            <div class="an-kpi-sub">${dueSignal} &middot; <span class="an-tabular">${kpis.totalTrackedCards}</span> tracked</div>
          </div>
          <div class="an-kpi">
            <div class="an-kpi-label"><span>Study Streak</span></div>
            <div class="an-kpi-val an-tabular">${kpis.currentStreakDays}d</div>
            <div class="an-kpi-sub">Best <span class="an-tabular">${kpis.bestStreakDays}d</span> &middot; <span class="an-tabular">${kpis.totalReviewsInWindow}</span> reviews</div>
          </div>
          <div class="an-kpi">
            <div class="an-kpi-label"><span>Recent Accuracy</span></div>
            <div class="an-kpi-val an-tabular">${kpis.sessionsInWindow > 0 ? `${Number(kpis.recentFinalAccuracyPercent).toFixed(1)}%` : "—"}</div>
            <div class="an-kpi-sub">${accSignal}</div>
          </div>
          <button type="button" id="anKpiLeechCard" class="an-kpi ${leechesOnly ? "is-filtered" : ""}">
            <div class="an-kpi-label"><span>Active Leech Alerts</span></div>
            <div class="an-kpi-val an-tabular">${kpis.activeLeechCount}</div>
            <div class="an-kpi-sub">${leechSignal}</div>
          </button>
        </div>

        <div class="an-split">
          <div class="an-panel">
            <div class="an-panel-head">
              <h3 class="an-panel-title">14-Day Forecast &amp; Accuracy Trend</h3>
              <span class="an-panel-meta an-tabular">${windowDays ? `Last ${windowDays} days` : "All time"}</span>
            </div>
            <div class="an-charts-stack">
              <div class="an-chart-wrap">
                <div class="an-chart-caption"><span>Upcoming Daily Review Load</span><span class="an-tabular">Next 14 days</span></div>
                ${buildForecastSvg(dashboard?.forecast14Days)}
              </div>
              <div class="an-chart-wrap">
                <div class="an-chart-caption"><span>Review Pass Rate</span><span class="an-tabular">${(dashboard?.accuracyTrend || []).length} active day(s)</span></div>
                ${buildAccuracyTrendSvg(dashboard?.accuracyTrend)}
              </div>
            </div>
          </div>

          <div class="an-panel">
            ${renderMasteryPanel()}
          </div>
        </div>

        <div class="an-panel">
          <div class="an-diag-head">
            <div class="an-seg" role="tablist" aria-label="Diagnostics views">
              <button type="button" class="an-seg-btn ${activeTab === "weak" ? "active" : ""}" data-an-tab="weak" role="tab" aria-selected="${activeTab === "weak"}">Weak &amp; Leech Items</button>
              <button type="button" class="an-seg-btn ${activeTab === "exam" ? "active" : ""}" data-an-tab="exam" role="tab" aria-selected="${activeTab === "exam"}">Exam Countdown &amp; Cram</button>
              <button type="button" class="an-seg-btn ${activeTab === "history" ? "active" : ""}" data-an-tab="history" role="tab" aria-selected="${activeTab === "history"}">Session History &amp; Offline Sync</button>
            </div>
            <span class="an-panel-meta an-tabular">${loading ? "Refreshing..." : ""}</span>
          </div>
          <div>
            ${activeTab === "weak" ? renderWeakTab() : (activeTab === "exam" ? renderExamTab() : renderHistoryTab())}
          </div>
        </div>
      </div>
    `;

    hydrateIcons(containerEl);
    bindEvents();
  };

  return {
    render,
    onActivate: () => {
      active = true;
      void loadData(true);
    },
    onDeactivate: () => {
      active = false;
      destroySelects();
    },
    refresh: () => {
      if (active) void loadData(false);
    }
  };
}
