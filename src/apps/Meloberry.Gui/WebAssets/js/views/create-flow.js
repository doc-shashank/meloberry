import { rpc, toast, esc } from "../rpc.js";
import { appState, setState, ensureSchemaCatalog, recordRecentWorkspace, addNotification } from "../state.js";
import { renderOrganizeView, renderFinalizeView } from "./organize-shared.js";

const CONTAINERS = [
  { id: "session", name: "Session", desc: "Combine multiple Articles and Quizzes in one study deck." },
  { id: "standaloneArticle", name: "Article", desc: "Focused single study article with rich blocks and diagrams." },
  { id: "standaloneQuiz", name: "Quiz", desc: "Standalone practice quiz with interactive question formats." }
];

export function createCreateFlowController(containerEl, { onOpenInViewer, onStepperUpdate, onWorkspaceChanged }) {
  let stage = "setup";
  let selectedContainer = "session";
  let dirInput = "";
  let titleInput = "";
  let descInput = "";
  let inputsSynced = false;
  let busy = false;
  let active = false;
  let renderToken = 0;
  let cleanupStage = null;

  const syncContainerFromDraft = () => {
    const raw = String(appState.draft?.container || "").trim();
    if (!raw) {
      selectedContainer = "session";
      return;
    }
    const match = CONTAINERS.find((c) => c.id.toLowerCase() === raw.toLowerCase());
    selectedContainer = match ? match.id : "session";
  };

  const syncInputsFromState = () => {
    dirInput = appState.activeWorkspaceDir || "";
    titleInput = appState.draft?.title || "";
    descInput = appState.draft?.description || "";
    syncContainerFromDraft();
    inputsSynced = true;
  };

  const getStepper = () => {
    const activated = Boolean(appState.draft && appState.activeWorkspaceDir);
    return {
      visible: true,
      activeStepId: stage,
      steps: [
        { id: "setup", label: "Setup", enabled: true },
        { id: "organize", label: "Organize", enabled: activated },
        { id: "finalize", label: "Finalize", enabled: activated }
      ]
    };
  };

  const setStage = (nextStage) => {
    stage = nextStage;
    render();
  };

  const render = () => {
    active = true;
    renderToken++;
    cleanupStage?.();
    cleanupStage = null;
    onStepperUpdate?.(getStepper());

    if (stage === "setup") {
      renderSetup(containerEl);
    } else if (stage === "organize") {
      cleanupStage = renderOrganizeView(containerEl, {
        onBack: () => setStage("setup"),
        onContinueToFinalize: () => setStage("finalize")
      });
    } else {
      cleanupStage = renderFinalizeView(containerEl, {
        defaultTarget: "webApp",
        onBack: () => setStage("organize"),
        onOpenInViewer
      });
    }
  };

  const renderSetup = (host) => {
    if (!inputsSynced) syncInputsFromState();
    const act = appState.activation;
    host.innerHTML = `
      <div class="setup-grid">
        <header class="step-hero">
          <h1 class="step-hero-title">Setup Workspace</h1>
          <p class="step-hero-sub">Pick an active project folder, choose your study container, and enable live AI-agent sync.</p>
        </header>

        <section class="card">
          <div class="card-head">
            <h3>1. Project Directory &amp; Metadata</h3>
          </div>
          <div class="row gap-8">
            <input class="input" style="flex:1 1 auto" type="text" id="setup-dir" value="${esc(dirInput)}" placeholder="Choose a project directory..." />
            <button class="btn btn-h30 btn-ghost" type="button" id="setup-browse">Browse Folder</button>
          </div>
          <div class="form-grid mt-8">
            <label class="field">
              <span>Project Title (optional)</span>
              <input class="input" type="text" id="setup-title" value="${esc(titleInput)}" placeholder="e.g. Cardiac Physiology" />
            </label>
            <label class="field">
              <span>Description (optional)</span>
              <input class="input" type="text" id="setup-desc" value="${esc(descInput)}" placeholder="Short study overview" />
            </label>
          </div>
        </section>

        <section class="card">
          <div class="card-head">
            <h3>2. Choose Container</h3>
          </div>
          <div class="setup-container-grid" style="display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:10px;">
            ${CONTAINERS.map((c) => `
              <button type="button" class="card ${selectedContainer === c.id ? "drop-target-active" : ""}" style="text-align:left;cursor:pointer;display:flex;flex-direction:column;gap:4px;" data-container="${c.id}">
                <strong style="font-size:13.5px;color:${selectedContainer === c.id ? "var(--accent)" : "var(--text)"}">${esc(c.name)}</strong>
                <span class="muted">${esc(c.desc)}</span>
              </button>
            `).join("")}
          </div>

          <div class="row-between wrap gap-8 mt-8" style="padding-top:10px;border-top:1px solid var(--border);">
            <div class="row gap-6 wrap">
              ${act ? `
                <span class="pill pill-ok">AGENTS.md ready</span>
                <span class="pill pill-ok">mby-pc.bat ready</span>
                <span class="pill ${appState.liveSyncActive ? "pill-ok" : ""}">Live Sync ${appState.liveSyncActive ? "On" : "Off"}</span>
              ` : `<span class="muted">Exports <code>AGENTS.md</code> &amp; <code>mby-pc.bat</code> and starts live cross-process sync.</span>`}
            </div>
            <button class="btn btn-h32 btn-primary" type="button" id="setup-activate" ${busy ? "disabled" : ""}>
              ${busy ? "Activating..." : "Activate Project"}
            </button>
          </div>

          ${act && !act.cliResolved ? `
            <div class="outdated-bar mt-8" style="border-radius:8px;">
              <span><strong>CLI notice:</strong> <code>mby</code> executable was not found automatically on PATH. <code>mby-pc.bat</code> was exported and will fall back to <code>mby</code> on PATH.</span>
            </div>
          ` : ""}
        </section>
      </div>
    `;

    host.querySelector("#setup-dir")?.addEventListener("input", (e) => {
      dirInput = e.target.value;
    });
    host.querySelector("#setup-title")?.addEventListener("input", (e) => {
      titleInput = e.target.value;
    });
    host.querySelector("#setup-desc")?.addEventListener("input", (e) => {
      descInput = e.target.value;
    });

    host.querySelector("#setup-browse")?.addEventListener("click", async () => {
      const token = renderToken;
      try {
        const res = await rpc.call("shell.dialog.openFolder", { title: "Select Project Directory" });
        if (res?.path) {
          const norm = (p) => String(p || "").trim().replace(/[\\/]+/g, "\\").replace(/\\+$/, "").toLowerCase();
          const changed = norm(res.path) !== norm(appState.activeWorkspaceDir);
          dirInput = res.path;
          if (changed) {
            let dirRes = null;
            try {
              dirRes = await rpc.call("workspace.directory.set", { directory: res.path });
            } catch {
              dirRes = null;
            }
            const nextDir = dirRes?.directory || res.path;
            dirInput = nextDir;

            let nextDraft = null;
            try {
              const draftRes = await rpc.call("draft.get", { workspacePath: nextDir });
              nextDraft = draftRes?.draft || null;
            } catch {
              nextDraft = null;
            }

            titleInput = nextDraft?.title || "";
            descInput = nextDraft?.description || "";
            inputsSynced = true;
            setState({
              activeWorkspaceDir: nextDir,
              watchedDirectory: dirRes?.watchedDirectory || "",
              liveSyncActive: Boolean(dirRes?.liveSyncActive),
              draft: nextDraft,
              activation: null,
              lastEditPackagePath: "",
              pendingExternalDraft: null,
              lastPulseIds: new Set()
            }, "dir-picked");
            syncContainerFromDraft();
            onWorkspaceChanged?.();
            if (active && token === renderToken) render();
          } else {
            const dirEl = host.querySelector("#setup-dir");
            if (dirEl) dirEl.value = res.path;
            setState({ activeWorkspaceDir: res.path }, "dir-picked");
          }
        }
      } catch (err) {
        toast(err.message, "error");
      }
    });

    for (const card of host.querySelectorAll("[data-container]")) {
      card.addEventListener("click", () => {
        selectedContainer = card.dataset.container;
        dirInput = host.querySelector("#setup-dir").value;
        titleInput = host.querySelector("#setup-title").value;
        descInput = host.querySelector("#setup-desc").value;
        renderSetup(host);
      });
    }

    host.querySelector("#setup-activate")?.addEventListener("click", async () => {
      const dir = host.querySelector("#setup-dir").value.trim();
      dirInput = dir;
      titleInput = host.querySelector("#setup-title").value.trim();
      descInput = host.querySelector("#setup-desc").value.trim();
      if (!dir) {
        toast("Choose a project directory first.", "warn");
        return;
      }

      const token = renderToken;
      busy = true;
      renderSetup(host);
      try {
        await ensureSchemaCatalog();
        const res = await rpc.call("workflow.activate", {
          workspacePath: dir,
          container: selectedContainer,
          title: titleInput,
          description: descInput
        });

        dirInput = res.workspacePath || dir;
        titleInput = res.draft?.title || "";
        descInput = res.draft?.description || "";
        inputsSynced = true;
        recordRecentWorkspace(res.workspacePath);
        setState({
          activeWorkspaceDir: res.workspacePath,
          watchedDirectory: res.watchedDirectory || res.workspacePath,
          liveSyncActive: Boolean(res.liveSyncActive),
          draft: res.draft,
          activation: res,
          lastEditPackagePath: ""
        }, "workflow-activated");
        onWorkspaceChanged?.();

        addNotification({ title: "Workspace Activated", message: res.workspacePath, kind: "ok" });
        toast("Project activated with live sync.", "ok");
        busy = false;
        if (active && token === renderToken && stage === "setup") {
          setStage("organize");
        }
      } catch (err) {
        toast(err.message, "error");
        busy = false;
        if (active && token === renderToken && stage === "setup") {
          renderSetup(host);
        }
      } finally {
        busy = false;
      }
    });
  };

  return {
    render,
    setStage,
    getStepper,
    onDeactivate: () => {
      active = false;
      renderToken++;
      cleanupStage?.();
      cleanupStage = null;
    },
    onWorkspaceSwitched: (isActive = true) => {
      syncInputsFromState();
      if (!appState.draft && stage !== "setup") {
        stage = "setup";
      }
      if (isActive) render();
    },
    onEscape: () => cleanupStage?.onEscape?.() || false,
    onDraftExternalUpdate: () => {
      if (stage === "organize" || stage === "finalize") {
        if (cleanupStage?.onExternalDraftUpdate) {
          cleanupStage.onExternalDraftUpdate();
        } else {
          render();
        }
      }
    }
  };
}
