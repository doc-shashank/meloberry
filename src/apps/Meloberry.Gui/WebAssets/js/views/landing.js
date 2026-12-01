import { esc } from "../rpc.js";
import { appState } from "../state.js";
import { hydrateIcons } from "../icons.js";

const WORKFLOWS = [
  {
    id: "create",
    title: "Create New",
    desc: "Initialize a study workspace, organize Articles & Quizzes with live AI sync, and build WebApps or .mbypkg.",
    icon: "ui/nav-setup",
    cta: "Start Project",
    accentBlue: false
  },
  {
    id: "edit",
    title: "Edit Existing",
    desc: "Reopen any .mbypkg archive into the visual organizer, refine specs or assets, and export an updated build.",
    icon: "ui/pencil",
    cta: "Open .mbypkg",
    accentBlue: false
  },
  {
    id: "viewer",
    title: "Viewer",
    desc: "Read and practice built WebApp folders or .mbypkg packages in a distraction-free full-bleed reader.",
    icon: "ui/nav-viewer",
    cta: "Open Reader",
    accentBlue: true
  },
  {
    id: "extractor",
    title: "Image Extractor",
    desc: "Detect, filter, mask, and extract textbook figures from PDFs via MELOMG and attach them to your workspace.",
    icon: "ui/wand",
    cta: "Extract Figures",
    accentBlue: true
  }
];

function formatEngineBadge(status, available) {
  if (!available) return "MELOMG: Not Detected";
  const raw = String(status?.activeInferenceEngine || "").toLowerCase();
  if (raw.includes("directml") || raw.includes("dml")) return "MELOMG: DirectML";
  if (raw.includes("cpu")) return "MELOMG: CPU";
  if (raw.includes("fallback") || raw.includes("managed")) return "MELOMG: Fallback";
  return `MELOMG: ${status?.activeInferenceEngine || "Ready"}`;
}

export function createLandingController(containerEl, { onSelectWorkflow }) {
  const render = () => {
    const activeDir = appState.activeWorkspaceDir
      ? appState.activeWorkspaceDir.split(/[\\/]/).filter(Boolean).pop() || appState.activeWorkspaceDir
      : "";

    containerEl.innerHTML = `
      <div class="landing-shell">
        <header class="landing-hero">
          <h1 class="landing-title">What would you like to build today?</h1>
          <p class="landing-sub">Choose a workflow to author interactive study decks, edit existing packages, preview builds, or extract PDF figures.</p>
        </header>

        <div class="landing-grid">
          ${WORKFLOWS.map((wf) => {
            let statusText = "Ready";
            if (wf.id === "create") {
              statusText = activeDir ? `Active: ${activeDir}` : "New or existing folder";
            } else if (wf.id === "edit") {
              statusText = appState.lastEditPackagePath ? "Recent .mbypkg loaded" : ".mbypkg archives";
            } else if (wf.id === "viewer") {
              statusText = activeDir ? "Discovers workspace builds" : "WebApp or .mbypkg";
            } else if (wf.id === "extractor") {
              statusText = formatEngineBadge(appState.melomgStatus, appState.melomgAvailable);
            }

            return `
              <button type="button" class="landing-card ${wf.accentBlue ? "accent-blue" : ""}" data-wf-card="${wf.id}">
                <div class="landing-card-top">
                  <span class="landing-icon" data-icon="${wf.icon}"></span>
                  <span class="pill ${wf.id === "extractor" && appState.melomgAvailable ? "pill-ok" : ""}">${esc(statusText)}</span>
                </div>
                <div class="landing-card-body">
                  <div class="landing-card-title">${esc(wf.title)}</div>
                  <div class="landing-card-desc">${esc(wf.desc)}</div>
                </div>
                <div class="landing-card-foot">
                  <span>Workflow</span>
                  <span class="landing-card-cta">
                    <span>${esc(wf.cta)}</span>
                    <span class="icon-slot" data-icon="ui/chevron-right"></span>
                  </span>
                </div>
              </button>
            `;
          }).join("")}
        </div>
      </div>
    `;

    hydrateIcons(containerEl);
    for (const card of containerEl.querySelectorAll("[data-wf-card]")) {
      card.addEventListener("click", () => onSelectWorkflow?.(card.dataset.wfCard));
    }
  };

  return { render };
}
