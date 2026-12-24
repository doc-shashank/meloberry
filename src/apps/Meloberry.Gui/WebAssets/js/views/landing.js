import { esc } from "../rpc.js";
import { appState, subscribe } from "../state.js";
import { hydrateIcons } from "../icons.js";

const FOLLOWUPS = [
  "What's on your mind?",
  "What do you wanna build?",
  "How has been your day?",
  "What's the new idea?"
];

const SESSION_FOLLOWUP = FOLLOWUPS[Math.floor(Math.random() * FOLLOWUPS.length)];

const GLOSSARY = {
  webapp: {
    title: "What is a Meloberry WebApp?",
    body: "A self-contained, offline-ready interactive study deck (HTML/CSS/JS) combining rich teaching articles, diagrams, KaTeX math, and interactive practice quizzes that you can open directly in Meloberry or any browser."
  },
  melomg: {
    title: "What is Melomg?",
    body: "Meloberry's local PDF figure-extraction engine. It detects textbook diagrams, crops high-DPI figures, and optionally masks labels so you can turn them into interactive study questions."
  }
};

const WORKFLOWS = [
  {
    id: "create",
    title: "Create New",
    descHtml: `Create new study <span class="glossary-term" role="button" tabindex="0" data-glossary="webapp">WebApps</span>.`,
    icon: "ui/nav-setup",
    cta: "Start Project",
    accentBlue: false
  },
  {
    id: "edit",
    title: "Edit Existing",
    descHtml: `Open any Meloberry package and edit its content.`,
    icon: "ui/pencil",
    cta: "Open .mbypkg",
    accentBlue: false
  },
  {
    id: "viewer",
    title: "Viewer",
    descHtml: `View any <span class="glossary-term" role="button" tabindex="0" data-glossary="webapp">WebApp</span> directly inside here`,
    icon: "ui/nav-viewer",
    cta: "Open Reader",
    accentBlue: true
  },
  {
    id: "extractor",
    title: "Image Extractor",
    descHtml: `Extract any image from PDFs using <span class="glossary-term" role="button" tabindex="0" data-glossary="melomg">Melomg</span>.`,
    icon: "ui/wand",
    cta: "Extract Figures",
    accentBlue: true
  }
];

const LAYOUT_EDITOR_CARD = {
  id: "layout-editor",
  title: "Layout Editor",
  desc: "Customize typography, spacing, and visual styling across all 19 specs.",
  icon: "ui/nav-settings",
  cta: "Open Editor"
};

const MEDIA_LIBRARY_CARD = {
  id: "media-library",
  title: "Media Library",
  desc: "Browse deduplicated Vault uploads, optimize images, and prune unused session assets.",
  icon: "ui/folder-open",
  cta: "Open Library"
};

const MELOMG_SETTINGS_CARD = {
  id: "melomg-settings",
  title: "Melomg Settings",
  desc: "Configure ONNX models, extraction DPI, pixel boundaries, masking, and cache.",
  icon: "ui/wand",
  cta: "Open Settings"
};

function getTimeGreeting(date = new Date()) {
  const hour = date.getHours();
  if (hour >= 5 && hour < 12) return "Good Morning!";
  if (hour >= 12 && hour < 17) return "Good Afternoon!";
  if (hour >= 17 && hour < 21) return "Good Evening!";
  return "A Night's Work?";
}

function positionGlossaryPopover(popEl, anchorEl) {
  const r = anchorEl.getBoundingClientRect();
  const pw = popEl.offsetWidth || 300;
  const ph = popEl.offsetHeight || 140;
  const left = Math.min(window.innerWidth - pw - 12, Math.max(12, r.left));
  let top = r.bottom + 8;
  if (top + ph > window.innerHeight - 12) {
    top = Math.max(12, r.top - ph - 8);
  }
  popEl.style.left = `${left}px`;
  popEl.style.top = `${top}px`;
}

export function createLandingController(containerEl, { onSelectWorkflow, onOpenReviewDeck }) {
  let activeGlossaryKey = null;

  const closeGlossary = () => {
    activeGlossaryKey = null;
    document.getElementById("glossaryPopover")?.classList.add("hidden");
  };

  const openGlossary = (key, anchorEl) => {
    const entry = GLOSSARY[key];
    const pop = document.getElementById("glossaryPopover");
    if (!entry || !pop) return;

    if (activeGlossaryKey === key && !pop.classList.contains("hidden")) {
      closeGlossary();
      return;
    }

    activeGlossaryKey = key;
    pop.innerHTML = `
      <div class="popover-head">
        <strong>${esc(entry.title)}</strong>
        <button type="button" class="btn btn-xs btn-ghost" id="glossaryPopClose" aria-label="Close">&times;</button>
      </div>
      <div class="glossary-popover-body">${esc(entry.body)}</div>
    `;
    pop.classList.remove("hidden");
    positionGlossaryPopover(pop, anchorEl);
    pop.querySelector("#glossaryPopClose")?.addEventListener("click", (ev) => {
      ev.stopPropagation();
      closeGlossary();
    });
  };

  document.addEventListener("click", (e) => {
    if (!e.target.closest("#glossaryPopover") && !e.target.closest("[data-glossary]")) {
      closeGlossary();
    }
  });

  subscribe((_state, reason) => {
    if ((reason === "toolchain" || reason === "melomg-installed" || reason === "boot" || reason === "review-status") && appState.activeView === "landing") {
      render();
    }
  });

  const render = () => {
    closeGlossary();
    const greeting = getTimeGreeting();
    const showMelomgSettings = Boolean(appState.melomgAvailable);
    const reviewStatus = appState.reviewStatus || { loaded: false, dueCount: 0, totalTrackedCards: 0 };
    const dueCount = Number(reviewStatus.dueCount || 0);
    const trackedCount = Number(reviewStatus.totalTrackedCards || 0);
    const reviewBadgeHtml = dueCount > 0
      ? `
          <button type="button" id="landingDueBadge" class="landing-due-badge" title="Build and open your cross-workspace spaced-repetition review deck">
            <span class="landing-due-dot" aria-hidden="true"></span>
            <span>Due Today (${dueCount})</span>
            <span class="icon-slot" data-icon="ui/chevron-right"></span>
          </button>
        `
      : trackedCount > 0
        ? `
          <span class="landing-due-badge landing-due-caught-up" title="${trackedCount} tracked spaced-repetition card(s)">
            <span>Due Today (0) &middot; All caught up</span>
          </span>
        `
        : "";

    containerEl.innerHTML = `
      <div class="landing-shell">
        <header class="landing-hero">
          <h1 class="landing-title">${esc(greeting)} ${esc(SESSION_FOLLOWUP)}</h1>
          <p class="landing-sub">Choose what you want to do from the 4 workflows here.</p>
          ${reviewBadgeHtml}
        </header>

        <div class="landing-layout">
          <div class="landing-grid">
            ${WORKFLOWS.map((wf) => `
              <div class="landing-card ${wf.id === "create" ? "landing-card-featured" : ""} ${wf.accentBlue ? "accent-blue" : ""}" role="button" tabindex="0" data-wf-card="${wf.id}">
                <div class="landing-card-top">
                  <span class="landing-icon" data-icon="${wf.icon}"></span>
                </div>
                <div class="landing-card-body">
                  <div class="landing-card-title">${esc(wf.title)}</div>
                  <div class="landing-card-desc">${wf.descHtml}</div>
                </div>
                <div class="landing-card-foot">
                  <span class="landing-card-cta">
                    <span>${esc(wf.cta)}</span>
                    <span class="icon-slot" data-icon="ui/chevron-right"></span>
                  </span>
                </div>
              </div>
            `).join("")}
          </div>

          <div class="landing-side-rail">
            <div class="landing-card landing-layout-editor-card" role="button" tabindex="0" data-wf-card="${LAYOUT_EDITOR_CARD.id}">
              <div class="landing-card-top">
                <span class="landing-icon" data-icon="${LAYOUT_EDITOR_CARD.icon}"></span>
              </div>
              <div class="landing-card-body">
                <div class="landing-card-title">${esc(LAYOUT_EDITOR_CARD.title)}</div>
                <div class="landing-card-desc">${esc(LAYOUT_EDITOR_CARD.desc)}</div>
              </div>
              <div class="landing-card-foot">
                <span class="landing-card-cta">
                  <span>${esc(LAYOUT_EDITOR_CARD.cta)}</span>
                  <span class="icon-slot" data-icon="ui/chevron-right"></span>
                </span>
              </div>
            </div>

            <div class="landing-card landing-media-library-card" role="button" tabindex="0" data-wf-card="${MEDIA_LIBRARY_CARD.id}">
              <div class="landing-card-top">
                <span class="landing-icon" data-icon="${MEDIA_LIBRARY_CARD.icon}"></span>
              </div>
              <div class="landing-card-body">
                <div class="landing-card-title">${esc(MEDIA_LIBRARY_CARD.title)}</div>
                <div class="landing-card-desc">${esc(MEDIA_LIBRARY_CARD.desc)}</div>
              </div>
              <div class="landing-card-foot">
                <span class="landing-card-cta">
                  <span>${esc(MEDIA_LIBRARY_CARD.cta)}</span>
                  <span class="icon-slot" data-icon="ui/chevron-right"></span>
                </span>
              </div>
            </div>

            ${showMelomgSettings ? `
              <div class="landing-card landing-melomg-settings-card accent-blue" role="button" tabindex="0" data-wf-card="${MELOMG_SETTINGS_CARD.id}">
                <div class="landing-card-top">
                  <span class="landing-icon" data-icon="${MELOMG_SETTINGS_CARD.icon}"></span>
                </div>
                <div class="landing-card-body">
                  <div class="landing-card-title">${esc(MELOMG_SETTINGS_CARD.title)}</div>
                  <div class="landing-card-desc">${esc(MELOMG_SETTINGS_CARD.desc)}</div>
                </div>
                <div class="landing-card-foot">
                  <span class="landing-card-cta">
                    <span>${esc(MELOMG_SETTINGS_CARD.cta)}</span>
                    <span class="icon-slot" data-icon="ui/chevron-right"></span>
                  </span>
                </div>
              </div>
            ` : ""}
          </div>
        </div>
      </div>
    `;

    hydrateIcons(containerEl);

    containerEl.querySelector("#landingDueBadge")?.addEventListener("click", () => {
      closeGlossary();
      onOpenReviewDeck?.();
    });

    for (const term of containerEl.querySelectorAll("[data-glossary]")) {
      term.addEventListener("click", (e) => {
        e.stopPropagation();
        openGlossary(term.dataset.glossary, term);
      });
      term.addEventListener("keydown", (e) => {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          e.stopPropagation();
          openGlossary(term.dataset.glossary, term);
        }
      });
    }

    for (const card of containerEl.querySelectorAll("[data-wf-card]")) {
      card.addEventListener("click", (e) => {
        if (e.target.closest("[data-glossary]")) return;
        closeGlossary();
        onSelectWorkflow?.(card.dataset.wfCard);
      });
      card.addEventListener("keydown", (e) => {
        if (e.target.closest("[data-glossary]")) return;
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          closeGlossary();
          onSelectWorkflow?.(card.dataset.wfCard);
        }
      });
    }
  };

  return {
    render,
    onDeactivate: closeGlossary
  };
}
