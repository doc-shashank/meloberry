import { rpc, toast, esc } from "../rpc.js";
import { appState, setState, ensureSchemaCatalog, recordRecentWorkspace, addNotification } from "../state.js";
import { renderOrganizeView, renderFinalizeView } from "./organize-shared.js";

const CONTAINERS = [
  { id: "session", name: "Session", desc: "Combine multiple Articles and Quizzes in one study deck." },
  { id: "standaloneArticle", name: "Article", desc: "Focused single study article with rich blocks and diagrams." },
  { id: "standaloneQuiz", name: "Quiz", desc: "Standalone practice quiz with interactive question formats." }
];

export function createCreateFlowController(containerEl, { onOpenInViewer, onStepperUpdate }) {
  let stage = "setup";
  let selectedContainer = "session";
  let titleInput = "";
  let descInput = "";
  let busy = false;
  let cleanupStage = null;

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
    cleanupStage?.();
    cleanupStage = null;
    stage = nextStage;
    render();
  };

  const render = () => {
    onStepperUpdate?.(getStepper());

    if (stage === "setup") {
      renderSetup(containerEl);
    } else if (stage === "organize") {
      cleanupStage = renderOrganizeView(containerEl, {
        onBack: () => setStage("setup"),
        onContinueToFinalize: () => setStage("finalize")
      });
    } else {
      renderFinalizeView(containerEl, {
        defaultTarget: "webApp",
        onBack: () => setStage("organize"),
        onOpenInViewer
      });
    }
  };

  const renderSetup = (host) => {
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
            <input class="input" style="flex:1 1 auto" type="text" id="setup-dir" value="${esc(appState.activeWorkspaceDir)}" placeholder="Choose a project directory..." />
            <button class="btn btn-h30 btn-ghost" type="button" id="setup-browse">Browse Folder</button>
          </div>
          <div class="form-grid mt-8">
            <label class="field">
              <span>Project Title (optional)</span>
              <input class="input" type="text" id="setup-title" value="${esc(titleInput || appState.draft?.title || "")}" placeholder="e.g. Cardiac Physiology" />
            </label>
            <label class="field">
              <span>Description (optional)</span>
              <input class="input" type="text" id="setup-desc" value="${esc(descInput || appState.draft?.description || "")}" placeholder="Short study overview" />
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

    host.querySelector("#setup-browse")?.addEventListener("click", async () => {
      const res = await rpc.call("shell.dialog.openFolder", { title: "Select Project Directory" });
      if (res?.path) {
        host.querySelector("#setup-dir").value = res.path;
        setState({ activeWorkspaceDir: res.path }, "dir-picked");
      }
    });

    for (const card of host.querySelectorAll("[data-container]")) {
      card.addEventListener("click", () => {
        selectedContainer = card.dataset.container;
        titleInput = host.querySelector("#setup-title").value;
        descInput = host.querySelector("#setup-desc").value;
        renderSetup(host);
      });
    }

    host.querySelector("#setup-activate")?.addEventListener("click", async () => {
      const dir = host.querySelector("#setup-dir").value.trim();
      titleInput = host.querySelector("#setup-title").value.trim();
      descInput = host.querySelector("#setup-desc").value.trim();
      if (!dir) {
        toast("Choose a project directory first.", "warn");
        return;
      }

      busy = true;
      renderSetup(host);
      try {
        await ensureSchemaCatalog();
        const res = await rpc.call("workflow.activate", {
          workspacePath: dir,
          container: selectedContainer,
          title: titleInput || undefined,
          description: descInput || undefined
        });

        recordRecentWorkspace(res.workspacePath);
        setState({
          activeWorkspaceDir: res.workspacePath,
          watchedDirectory: res.watchedDirectory || res.workspacePath,
          liveSyncActive: Boolean(res.liveSyncActive),
          draft: res.draft,
          activation: res,
          lastEditPackagePath: ""
        }, "workflow-activated");

        addNotification({ title: "Workspace Activated", message: res.workspacePath, kind: "ok" });
        toast("Project activated with live sync.", "ok");
        setStage("organize");
      } catch (err) {
        toast(err.message, "error");
        busy = false;
        renderSetup(host);
      } finally {
        busy = false;
      }
    });
  };

  return {
    render,
    setStage,
    getStepper,
    onDraftExternalUpdate: () => {
      if (stage === "organize") render();
    }
  };
}
