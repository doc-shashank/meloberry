import { rpc, toast, esc } from "../rpc.js";
import { copyToClipboard } from "../utils.js";
import { hydrateIcons } from "../icons.js";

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

function formatDurationMs(ms) {
  const sec = Math.max(0, Math.round((Number(ms) || 0) / 1000));
  if (sec < 60) return `${sec}s`;
  const mins = Math.floor(sec / 60);
  const rem = sec % 60;
  return rem > 0 ? `${mins}m ${rem}s` : `${mins}m`;
}

function formatShortDate(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return String(iso).slice(0, 10);
  return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

function formatShortDateTime(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return String(iso).slice(0, 16);
  return `${d.toLocaleDateString(undefined, { month: "short", day: "numeric" })} ${d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}`;
}

function buildForecastSvg(points) {
  const list = Array.isArray(points) ? points : [];
  if (list.length === 0) {
    return `<div class="an-panel-meta">No upcoming reviews scheduled yet.</div>`;
  }
  const w = 520;
  const h = 112;
  const padTop = 14;
  const padBottom = 22;
  const chartH = h - padTop - padBottom;
  const maxVal = Math.max(1, ...list.map((p) => Number(p.dueCount || 0)));
  const slotW = w / list.length;
  const barW = Math.max(10, slotW - 8);

  const bars = list.map((p, i) => {
    const val = Number(p.dueCount || 0);
    const barH = val > 0 ? Math.max(4, Math.round((val / maxVal) * chartH)) : 2;
    const x = Math.round(i * slotW + (slotW - barW) / 2);
    const y = padTop + (chartH - barH);
    const label = i === 0 ? "Today" : (i % 3 === 0 || i === list.length - 1 ? String(p.dateIso || "").slice(5) : "");
    return `
      <g>
        <title>${esc(p.dateIso)}: ${val} card(s) due</title>
        <rect class="${val > 0 ? "an-bar" : "an-bar-zero"}" x="${x}" y="${y}" width="${barW}" height="${barH}" rx="3" />
        ${val > 0 ? `<text class="an-axis-label" x="${x + barW / 2}" y="${Math.max(10, y - 3)}" text-anchor="middle">${val}</text>` : ""}
        ${label ? `<text class="an-axis-label" x="${x + barW / 2}" y="${h - 4}" text-anchor="middle">${esc(label)}</text>` : ""}
      </g>
    `;
  }).join("");

  return `
    <svg class="an-svg" viewBox="0 0 ${w} ${h}" role="img" aria-label="14-day review forecast bar chart">
      <line class="an-grid-line" x1="0" y1="${padTop + chartH}" x2="${w}" y2="${padTop + chartH}" />
      ${bars}
    </svg>
  `;
}

function buildAccuracyTrendSvg(points) {
  const list = Array.isArray(points) ? points : [];
  if (list.length === 0) {
    return `<div class="an-panel-meta">Complete a study session to plot your accuracy trend.</div>`;
  }
  const w = 520;
  const h = 94;
  const padX = 24;
  const padTop = 10;
  const padBottom = 20;
  const plotW = w - padX * 2;
  const plotH = h - padTop - padBottom;

  const coords = list.map((p, i) => {
    const pct = Math.max(0, Math.min(100, Number(p.accuracyPercent || 0)));
    const x = list.length === 1 ? padX + plotW / 2 : padX + (i / (list.length - 1)) * plotW;
    const y = padTop + plotH - (pct / 100) * plotH;
    return { x: Math.round(x * 10) / 10, y: Math.round(y * 10) / 10, pct, p };
  });

  const polyline = coords.map((c) => `${c.x},${c.y}`).join(" ");
  const dots = coords.map((c) => `
    <g>
      <title>${esc(c.p.dateIso)}: ${c.pct.toFixed(1)}% (${c.p.passedCount}/${c.p.reviewCount} passed)</title>
      <circle class="an-trend-dot" cx="${c.x}" cy="${c.y}" r="3.5" />
    </g>
  `).join("");

  const firstLbl = String(list[0].dateIso || "").slice(5);
  const lastLbl = String(list[list.length - 1].dateIso || "").slice(5);

  return `
    <svg class="an-svg" viewBox="0 0 ${w} ${h}" role="img" aria-label="Historical review accuracy trend">
      <line class="an-grid-line" x1="${padX}" y1="${padTop}" x2="${w - padX}" y2="${padTop}" />
      <line class="an-grid-line" x1="${padX}" y1="${padTop + plotH / 2}" x2="${w - padX}" y2="${padTop + plotH / 2}" />
      <line class="an-grid-line" x1="${padX}" y1="${padTop + plotH}" x2="${w - padX}" y2="${padTop + plotH}" />
      <text class="an-axis-label" x="0" y="${padTop + 3}">100%</text>
      <text class="an-axis-label" x="4" y="${padTop + plotH / 2 + 3}">50%</text>
      <text class="an-axis-label" x="10" y="${padTop + plotH + 3}">0%</text>
      ${coords.length > 1 ? `<polyline class="an-trend-line" points="${polyline}" />` : ""}
      ${dots}
      <text class="an-axis-label" x="${padX}" y="${h - 4}" text-anchor="start">${esc(firstLbl)}</text>
      ${list.length > 1 ? `<text class="an-axis-label" x="${w - padX}" y="${h - 4}" text-anchor="end">${esc(lastLbl)}</text>` : ""}
    </svg>
  `;
}

export function createAnalyticsController(
  containerEl,
  { onOpenReviewDeck, onOpenCramDeck, onOpenViewer, onRefreshReviewStatus }
) {
  let active = false;
  let loading = false;
  let errorMessage = "";
  let workspaceFilter = "";
  let windowDays = 30;
  let activeTab = "weak";
  let leechesOnly = false;
  let leechThreshold = loadLeechThreshold();
  let watchedImportDir = loadWatchedImportDir();
  let lastImportSummary = "";
  let dashboard = null;
  let insights = null;
  let reqSeq = 0;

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
            lastImportSummary = `Auto-synced ${syncRes.importedCount} new report(s) (${syncRes.totalCardsUpdated} card update(s)) from watched folder.`;
            toast(`Synced ${syncRes.importedCount} offline report(s).`, "ok");
            onRefreshReviewStatus?.();
          }
        } catch {
          // Non-fatal if watched folder was disconnected
        }
      }

      const [dashRes, insRes] = await Promise.all([
        rpc.call("analytics.dashboard", {
          workspaceId: workspaceFilter || undefined,
          windowDays: windowDays ?? undefined,
          leechThreshold
        }),
        rpc.call("analytics.insights", {
          workspaceId: workspaceFilter || undefined,
          top: 40,
          leechesOnly
        })
      ]);
      if (mySeq !== reqSeq) return;
      dashboard = dashRes;
      insights = insRes;
    } catch (err) {
      if (mySeq !== reqSeq) return;
      errorMessage = err?.message || "Failed to load analytics data.";
    } finally {
      if (mySeq === reqSeq) {
        loading = false;
        render();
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
      lastImportSummary = `Folder sync (${res.scannedCount} scanned): ${res.importedCount} imported (${res.totalCardsUpdated} card update(s)), ${res.duplicateCount} duplicate(s), ${res.errorCount} error(s).`;
      toast(lastImportSummary, res.errorCount > 0 && res.importedCount === 0 ? "error" : "ok");
      onRefreshReviewStatus?.();
      await loadData(false);
    } catch (err) {
      toast(err.message || "Folder sync failed.", "error");
    }
  };

  const buildSingleItemPrompt = (item) => {
    const lines = [
      `# Remediation Request — ${item.questionId}`,
      `- Workspace: ${item.workspaceTitle} (${item.workspaceId})`,
      item.refKey ? `- RefKey: ${item.refKey}` : null,
      `- Topic: ${item.topicTitle || "General"} · Kind: ${item.questionKind}`,
      item.pairedArticleTitle ? `- Paired Article: ${item.pairedArticleTitle}` : null,
      item.sourceFilePath ? `- Source File: ${item.sourceFilePath}` : null,
      `- Prompt: ${item.promptExcerpt}`,
      item.explanationExcerpt ? `- Current Explanation: ${item.explanationExcerpt}` : null,
      `- Telemetry: ${item.lapses} lapses, ${item.reps} reps, multiplier ${Number(item.multiplier || 2).toFixed(2)}, avg solve ${formatDurationMs(item.avgTimeSpentMs)}`,
      item.topDistractors?.length ? `- Top Wrong Distractors: ${item.topDistractors.join("; ")}` : null,
      item.topMissedSubItems?.length ? `- Missed Sub-Items: ${item.topMissedSubItems.join("; ")}` : null,
      "",
      "Please clarify the question stem/explanation, explicitly contrast the wrong distractors, and add a targeted mnemonic or callout while preserving the existing refKey."
    ].filter(Boolean);
    return lines.join("\n");
  };

  const renderWeakTab = () => {
    const items = insights?.items || [];
    const missingCount = Number(insights?.missingSourceCount || 0);
    return `
      <div class="an-diag-controls" style="justify-content:space-between;padding-bottom:10px;border-bottom:1px solid var(--border);">
        <div class="an-diag-controls">
          <label class="an-inline-check">
            <input type="checkbox" id="anLeechesOnlyChk" ${leechesOnly ? "checked" : ""} />
            <span>Leeches only (${leechThreshold}+ lapses)</span>
          </label>
          <span class="an-threshold-wrap">
            <span>Leech threshold</span>
            <input type="number" id="anLeechThresholdInput" class="an-threshold-input an-tabular" min="1" max="50" value="${leechThreshold}" />
            <button type="button" class="btn btn-xs btn-ghost" id="btnApplyLeechThreshold">Apply</button>
          </span>
        </div>
        <div class="an-diag-controls">
          <button type="button" class="btn btn-h30 btn-ghost" id="btnCopyAllRemediation" ${items.length === 0 ? "disabled" : ""}>Copy Remediation Prompt</button>
          <button type="button" class="btn btn-h30 btn-primary" id="btnBuildFocusedDrill" ${items.length === 0 ? "disabled" : ""}>Build Focused Drill</button>
        </div>
      </div>
      ${missingCount > 0 ? `<div class="an-row-meta" style="margin-top:8px;">Notice: ${missingCount} tracked item(s) belong to moved or deleted workspaces; prune them when building a review deck.</div>` : ""}
      ${items.length === 0
        ? `<div class="an-panel-meta" style="padding:18px 0;">${leechesOnly ? "No active leech cards in this scope." : "No weak items recorded in this scope yet."}</div>`
        : `<div class="an-rows">
            ${items.map((it, idx) => {
              const metaParts = [
                it.topicTitle || it.workspaceTitle,
                it.questionKind,
                `${it.lapses} lapse${it.lapses === 1 ? "" : "s"}`,
                `avg ${formatDurationMs(it.avgTimeSpentMs)}`,
                `mult ${Number(it.multiplier || 2).toFixed(2)}`
              ];
              if (it.refKey) metaParts.push(`ref:${it.refKey}`);
              return `
                <div class="an-row">
                  <div class="an-row-main">
                    <div class="an-row-stem">
                      ${it.isLeech ? `<span class="an-sig-bad">Leech</span> &middot; ` : ""}${esc(it.promptExcerpt)}
                    </div>
                    <div class="an-row-meta an-tabular">${esc(metaParts.join(" · "))}</div>
                    ${it.topMissedSubItems?.length ? `<div class="an-row-details"><strong>Missed sub-parts:</strong> ${esc(it.topMissedSubItems.join(" · "))}</div>` : ""}
                    ${it.topDistractors?.length ? `<div class="an-row-details"><strong>Top wrong choices:</strong> ${esc(it.topDistractors.join(" · "))}</div>` : ""}
                  </div>
                  <div class="an-row-actions">
                    <button type="button" class="btn btn-xs btn-ghost" data-copy-item-idx="${idx}">Copy Prompt</button>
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
    const defaultWs = workspaceFilter || wsOptions[0]?.id || "";
    const defaultDate = new Date(Date.now() + 14 * 86400_000).toISOString().slice(0, 10);
    const totalCards = Number(dashboard?.kpis?.totalTrackedCards || 0);

    return `
      <form id="anExamForm" class="an-exam-form">
        <label class="an-field">
          <span>Workspace</span>
          <select id="anExamWs" class="an-scope-select" style="min-width:0;max-width:none;width:100%;">
            ${wsOptions.length === 0
              ? `<option value="">No workspaces found</option>`
              : wsOptions.map((w) => `<option value="${esc(w.id)}" ${w.id === defaultWs ? "selected" : ""}>${esc(w.title)}</option>`).join("")}
          </select>
        </label>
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
        <button type="button" class="btn btn-h30 btn-primary" id="btnLaunchCramFromExam" ${totalCards === 0 ? "disabled" : ""}>Launch Weakest Items Cram Deck</button>
      </div>
      ${targets.length === 0
        ? `<div class="an-panel-meta" style="padding:14px 0;">No exam countdown targets configured yet.</div>`
        : `<div class="an-rows">
            ${targets.map((t) => {
              const targetMs = new Date(t.targetDateUtc).getTime();
              const daysLeft = Math.max(0, Math.ceil((targetMs - Date.now()) / 86400_000));
              const wsTopicCards = (dashboard?.topicMastery || [])
                .filter((tm) => tm.workspaceId === t.workspaceId)
                .reduce((acc, tm) => acc + Number(tm.cardCount || 0), 0);
              const pace = daysLeft > 0 ? Math.ceil(Math.max(1, wsTopicCards) / daysLeft) : wsTopicCards;
              const urgencyCls = daysLeft <= 5 ? "an-sig-bad" : (daysLeft <= 14 ? "an-sig-warn" : "an-sig-ok");
              const wsTitle = wsOptions.find((w) => w.id === t.workspaceId)?.title || t.workspaceId;
              return `
                <div class="an-row">
                  <div class="an-row-main">
                    <div class="an-row-stem">${esc(t.examName)}</div>
                    <div class="an-row-meta an-tabular">
                      ${esc(wsTitle)} &middot; <span class="${urgencyCls}">${daysLeft} day${daysLeft === 1 ? "" : "s"} left</span> (${esc(formatShortDate(t.targetDateUtc))}) &middot; Recommended pace: ${pace} card(s)/day (cap ${t.dailyCap})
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
              return `
                <div class="an-row">
                  <div class="an-row-main">
                    <div class="an-row-stem">${esc(s.title || s.workspaceId)}</div>
                    <div class="an-row-meta an-tabular">
                      ${esc(formatShortDateTime(s.completedAtUtc))} &middot; mode: ${esc(s.sessionMode)} &middot; active ${formatDurationMs(s.totalDurationMs)} &middot; ${scoreText}${s.weakItemCount > 0 ? ` &middot; ${s.weakItemCount} weak` : ""}
                    </div>
                  </div>
                </div>
              `;
            }).join("")}
          </div>`
      }
    `;
  };

  const bindEvents = () => {
    containerEl.querySelector("#anScopeSelect")?.addEventListener("change", (e) => {
      workspaceFilter = e.target.value || "";
      void loadData(false);
    });

    for (const btn of containerEl.querySelectorAll("[data-an-window]")) {
      btn.addEventListener("click", () => {
        const raw = btn.dataset.anWindow;
        windowDays = raw === "all" ? null : Number(raw);
        void loadData(false);
      });
    }

    containerEl.querySelector("#btnAnStartReview")?.addEventListener("click", () => {
      onOpenReviewDeck?.({ limit: 30, workspaceId: workspaceFilter || undefined });
    });

    containerEl.querySelector("#btnAnImportReport")?.addEventListener("click", () => {
      void handleImportFilesPicker();
    });

    containerEl.querySelector("#btnAnOpenSessionEmpty")?.addEventListener("click", () => {
      onOpenViewer?.();
    });

    containerEl.querySelector("#btnAnImportEmpty")?.addEventListener("click", () => {
      void handleImportFilesPicker();
    });

    containerEl.querySelector("#btnAnRetry")?.addEventListener("click", () => {
      void loadData(false);
    });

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
      onOpenCramDeck?.({
        limit: 30,
        workspaceId: workspaceFilter || undefined,
        leechesOnly
      });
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
      const wsId = containerEl.querySelector("#anExamWs")?.value?.trim();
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
      onOpenCramDeck?.({ limit: 30, workspaceId: workspaceFilter || undefined, leechesOnly: false });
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

    containerEl.querySelector("#btnDropzoneBrowse")?.addEventListener("click", () => {
      void handleImportFilesPicker();
    });

    const dz = containerEl.querySelector("#anDropzone");
    if (dz) {
      dz.addEventListener("dragover", (e) => {
        e.preventDefault();
        dz.classList.add("is-dragover");
      });
      dz.addEventListener("dragleave", () => dz.classList.remove("is-dragover"));
      dz.addEventListener("drop", (e) => {
        e.preventDefault();
        dz.classList.remove("is-dragover");
        void handleDroppedFiles(e.dataTransfer?.files);
      });
    }

    containerEl.querySelector("#btnPickWatchedFolder")?.addEventListener("click", () => {
      void handleChooseWatchedFolder();
    });
    containerEl.querySelector("#btnSyncWatchedNow")?.addEventListener("click", () => {
      void handleSyncWatchedFolderNow();
    });
    containerEl.querySelector("#btnClearWatchedFolder")?.addEventListener("click", () => {
      watchedImportDir = "";
      saveWatchedImportDir("");
      render();
    });
  };

  const render = () => {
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
    const isZeroState = !workspaceFilter && kpis.totalTrackedCards === 0 && recentSessions.length === 0;

    if (isZeroState) {
      containerEl.innerHTML = `
        <div class="an-shell">
          <div class="an-empty">
            <span class="an-empty-icon" data-icon="ui/analytics"></span>
            <h2>Study Analytics &amp; Spaced Repetition</h2>
            <p>
              Complete any lesson in the Viewer or import an offline/Android <code>.analysis.json</code> report to unlock streaks, accuracy trends, 14-day review forecasts, topic mastery maps, leech alerts, and one-click AI remediation prompts.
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

    const wsOptions = dashboard?.workspaceOptions || [];
    const topicMastery = dashboard?.topicMastery || [];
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
            <select id="anScopeSelect" class="an-scope-select" aria-label="Workspace scope">
              <option value="">All Workspaces</option>
              ${wsOptions.map((w) => `<option value="${esc(w.id)}" ${w.id === workspaceFilter ? "selected" : ""}>${esc(w.title)}</option>`).join("")}
            </select>
            <div class="an-seg" role="group" aria-label="Date range">
              ${windowOpts.map((opt) => `
                <button type="button" class="an-seg-btn ${windowDays === opt.val ? "active" : ""}" data-an-window="${opt.id}">${opt.label}</button>
              `).join("")}
            </div>
          </div>
          <div class="an-header-actions">
            <button type="button" id="btnAnImportReport" class="btn btn-h30 btn-ghost">Import Report</button>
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
            <div class="an-panel-head">
              <h3 class="an-panel-title">Knowledge Map (Topic Mastery)</h3>
              <span class="an-panel-meta an-tabular">${topicMastery.length} topic(s)</span>
            </div>
            ${topicMastery.length === 0
              ? `<div class="an-panel-meta">No topic telemetry recorded yet.</div>`
              : `<div class="an-topic-list">
                  ${topicMastery.map((tm) => {
                    const pct = Math.max(0, Math.min(100, Number(tm.masteryPercent || 0)));
                    const barCls = pct >= 75 ? "" : (pct >= 40 ? "is-warn" : "is-bad");
                    return `
                      <div class="an-topic-row">
                        <div class="an-topic-top">
                          <span class="an-topic-name" title="${esc(tm.topicTitle)}">${esc(tm.topicTitle)}</span>
                          <span class="an-topic-stats an-tabular">
                            ${pct.toFixed(0)}% &middot; ${tm.masteredCount}/${tm.cardCount} mastered${tm.dueCount > 0 ? ` &middot; ${tm.dueCount} due` : ""}${tm.leechCount > 0 ? ` &middot; <span class="an-sig-bad">${tm.leechCount} leech</span>` : ""}
                          </span>
                        </div>
                        <div class="an-bar-track"><div class="an-bar-fill ${barCls}" style="width:${pct}%"></div></div>
                      </div>
                    `;
                  }).join("")}
                </div>`
            }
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
    },
    refresh: () => {
      if (active) void loadData(false);
    }
  };
}
