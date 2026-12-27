import { esc } from "../../core/rpc.js";
import { appState, subscribe } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";

const SUB_PROMPTS = [
  "How has been your day?",
  "What's on your mind?",
  "What do you want to learn?",
  "Why not start now!"
];

function getTimeGreeting(now = new Date()) {
  const hour = now.getHours();
  if (hour >= 5 && hour < 12) return "Good morning!";
  if (hour >= 12 && hour < 17) return "Good afternoon!";
  if (hour >= 17 && hour < 22) return "Good evening!";
  return "A night's work?";
}

function pickSubPrompt(previous = "") {
  const choices = SUB_PROMPTS.filter((p) => p !== previous);
  const pool = choices.length > 0 ? choices : SUB_PROMPTS;
  return pool[Math.floor(Math.random() * pool.length)];
}

export function createHomeLibraryController(
  containerEl,
  {
    onCreateNew,
    onOpenAllSessions,
    onSelectWorkflow
  }
) {
  let active = false;
  let subPrompt = pickSubPrompt();
  let activatedOnce = false;

  subscribe((_state, reason) => {
    if (!active) return;
    if (reason === "review-status" || reason === "sessions-catalog") {
      render();
    }
  });

  const render = () => {
    const greeting = getTimeGreeting();
    const dueCount = Number(appState.reviewStatus?.dueCount || 0);

    containerEl.innerHTML = `
      <div class="home-landing-center">
        <header class="home-hero">
          <h1 class="home-title">${esc(greeting)}</h1>
          <p class="home-sub">${esc(subPrompt)}</p>
        </header>

        <nav class="home-actions-stack" aria-label="Primary actions">
          <button type="button" id="homeActCreate" class="home-action-btn is-primary">
            <span class="home-action-icon" data-icon="ui/create"></span>
            <span class="home-action-copy">
              <span class="home-action-title">Create new sessions</span>
              <span class="home-action-sub">Start from scratch, a preset, or PDFs.</span>
            </span>
          </button>

          <button type="button" id="homeActSessions" class="home-action-btn">
            <span class="home-action-icon" data-icon="ui/folder-open"></span>
            <span class="home-action-copy">
              <span class="home-action-title">All sessions</span>
              <span class="home-action-sub">Browse, search, import, or bundle your study sessions.</span>
            </span>
          </button>

          <button type="button" id="homeActAnalytics" class="home-action-btn">
            <span class="home-action-icon" data-icon="ui/analytics"></span>
            <span class="home-action-copy">
              <span class="home-action-title">
                <span>Analytics &amp; Review</span>
                ${dueCount > 0 ? `<span class="pill pill-accent">${dueCount} due</span>` : ""}
              </span>
              <span class="home-action-sub">Daily review queue, leech diagnostics, and exam cram.</span>
            </span>
          </button>

          <button type="button" id="homeActPdfWorkbench" class="home-action-btn">
            <span class="home-action-icon" data-icon="ui/pdf-file"></span>
            <span class="home-action-copy">
              <span class="home-action-title">PDF Workbench</span>
              <span class="home-action-sub">Extract figures, tables, equations, or chapters from any PDF.</span>
            </span>
          </button>

          <button type="button" id="homeActMedia" class="home-action-btn">
            <span class="home-action-icon" data-icon="ui/image"></span>
            <span class="home-action-copy">
              <span class="home-action-title">Media vault</span>
              <span class="home-action-sub">Manage deduplicated PDFs and images in the Vault.</span>
            </span>
          </button>

          <button type="button" id="homeActLayout" class="home-action-btn accent-blue">
            <span class="home-action-icon" data-icon="ui/layout-editor"></span>
            <span class="home-action-copy">
              <span class="home-action-title">Layout Editor</span>
              <span class="home-action-sub">Customize typography, spacing, and card themes.</span>
            </span>
          </button>

          <button type="button" id="homeActViewer" class="home-action-btn accent-blue">
            <span class="home-action-icon" data-icon="ui/viewer"></span>
            <span class="home-action-copy">
              <span class="home-action-title">Reader</span>
              <span class="home-action-sub">Open a standalone .mbypkg archive or WebApp folder.</span>
            </span>
          </button>
        </nav>
      </div>
    `;

    hydrateIcons(containerEl);
    bindEvents();
  };

  const bindEvents = () => {
    containerEl.querySelector("#homeActCreate")?.addEventListener("click", () => onCreateNew?.());
    containerEl.querySelector("#homeActSessions")?.addEventListener("click", () => onOpenAllSessions?.());
    containerEl.querySelector("#homeActAnalytics")?.addEventListener("click", () => onSelectWorkflow?.("analytics"));
    containerEl.querySelector("#homeActPdfWorkbench")?.addEventListener("click", () => onSelectWorkflow?.("pdf-workbench"));
    containerEl.querySelector("#homeActMedia")?.addEventListener("click", () => onSelectWorkflow?.("media-library"));
    containerEl.querySelector("#homeActLayout")?.addEventListener("click", () => onSelectWorkflow?.("layout-editor"));
    containerEl.querySelector("#homeActViewer")?.addEventListener("click", () => onSelectWorkflow?.("viewer"));
  };

  return {
    render,
    onActivate: () => {
      active = true;
      if (activatedOnce) {
        subPrompt = pickSubPrompt(subPrompt);
        const subEl = containerEl.querySelector(".home-sub");
        if (subEl) subEl.textContent = subPrompt;
      }
      activatedOnce = true;
    },
    onDeactivate: () => {
      active = false;
    }
  };
}
