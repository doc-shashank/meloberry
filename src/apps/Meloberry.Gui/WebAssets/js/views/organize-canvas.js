import { rpc, toast, esc } from "../rpc.js";
import { appState, subscribe } from "../state.js";

export function createOrganizeCanvasController(hostEl, {
  getDraft,
  mutate,
  onOpenFullEditor,
  onInsertStarter,
  onAddComponent,
  onAddSpec
}) {
  let disposed = false;
  let activeComponentId = "";
  let activeQuestionSpecId = "";
  let selectedSpec = null; // { compId, specId }
  let loadSeq = 0;

  const getActiveComponents = () => {
    const draft = getDraft();
    const comps = draft?.components || [];
    if (draft?.container === "session") return comps;
    return comps.slice(0, 1);
  };

  const resolveActive = () => {
    const comps = getActiveComponents();
    let comp = comps.find((c) => c.id === activeComponentId) || comps[0] || null;
    activeComponentId = comp?.id || "";
    if (comp?.kind === "quiz") {
      const specs = comp.orderedItems || comp.specs || [];
      const q = specs.find((s) => s.id === activeQuestionSpecId) || specs[0] || null;
      activeQuestionSpecId = q?.id || "";
    } else {
      activeQuestionSpecId = "";
    }
    return { comps, comp };
  };

  const postToFrame = (msg) => {
    const frame = hostEl.querySelector("#orgCanvasFrame");
    try {
      frame?.contentWindow?.postMessage(msg, "*");
    } catch {
      // Ignore if iframe is not ready
    }
  };

  const closePopover = () => {
    selectedSpec = null;
    const pop = hostEl.querySelector("#orgCanvasPopover");
    if (pop) pop.classList.add("hidden");
    postToFrame({ type: "mby-canvas-highlight", specId: null });
  };

  const openPopover = (compId, specId, iframeRect) => {
    const draft = getDraft();
    const comp = (draft?.components || []).find((c) => c.id === compId);
    const items = comp?.orderedItems || comp?.specs || [];
    const spec = items.find((s) => s.id === specId);
    if (!comp || !spec) return;

    selectedSpec = { compId, specId };
    postToFrame({ type: "mby-canvas-highlight", specId });

    const pop = hostEl.querySelector("#orgCanvasPopover");
    const frame = hostEl.querySelector("#orgCanvasFrame");
    if (!pop || !frame) return;

    const mode = String(spec.content?.mode || "none").toLowerCase();
    const isLinkedMode = mode === "imagefile" || mode === "markdownfile";
    const rawText = mode === "rawtext" ? (spec.content?.rawText || "") : "";
    const linkedPath = mode === "imagefile"
      ? (spec.content?.imagePath || "")
      : (mode === "markdownfile" ? (spec.content?.markdownFilePath || "") : "");
    const specIdx = items.findIndex((s) => s.id === specId);
    const totalSpecs = items.length;

    pop.innerHTML = `
      <div class="org-canvas-pop-head">
        <div class="row gap-6">
          <strong>${esc(spec.topic)}</strong>
          <span class="pill">${esc(mode === "none" ? "empty" : mode)}</span>
        </div>
        <div class="row gap-4">
          ${isLinkedMode ? "" : '<button type="button" class="btn btn-xs btn-ghost" id="cvPopFullEditor">Full Editor</button>'}
          <button type="button" class="btn btn-xs btn-ghost" id="cvPopClose" aria-label="Close">&times;</button>
        </div>
      </div>
      <div class="org-canvas-pop-body">
        ${isLinkedMode
          ? `<div class="muted" style="font-size:12px;line-height:1.45;">
              <div><strong>Linked ${mode === "imagefile" ? "Image" : "Markdown File"}</strong></div>
              <div class="mono" style="word-break:break-all;margin-top:4px;">${esc(linkedPath || "(attached file)")}</div>
              ${spec.content?.caption ? `<div style="margin-top:4px;">Caption: ${esc(spec.content.caption)}</div>` : ""}
              <div style="margin-top:6px;">Use Full Editor to modify linked file content or metadata.</div>
            </div>`
          : `<textarea id="cvPopTextarea" class="textarea" rows="5" placeholder="Write Markdown or content for this ${esc(spec.topic)}...">${esc(rawText)}</textarea>`}
      </div>
      <div class="org-canvas-pop-foot">
        <div class="row gap-4">
          <button type="button" class="btn btn-xs btn-ghost" id="cvPopUp" ${specIdx <= 0 ? "disabled" : ""} title="Move Up">&uarr;</button>
          <button type="button" class="btn btn-xs btn-ghost" id="cvPopDown" ${specIdx < 0 || specIdx >= totalSpecs - 1 ? "disabled" : ""} title="Move Down">&darr;</button>
          <button type="button" class="btn btn-xs btn-ghost" id="cvPopClone" title="Clone">Clone</button>
          <button type="button" class="btn btn-xs btn-danger-ghost" id="cvPopDelete" title="Delete">Delete</button>
        </div>
        ${isLinkedMode
          ? '<button type="button" class="btn btn-xs btn-primary" id="cvPopFullEditor">Open Full Editor</button>'
          : '<button type="button" class="btn btn-xs btn-primary" id="cvPopSave">Save</button>'}
      </div>
    `;

    pop.classList.remove("hidden");
    const fRect = frame.getBoundingClientRect();
    const anchorRight = fRect.left + (iframeRect?.right ?? 260);
    const anchorLeft = fRect.left + (iframeRect?.left ?? 40);
    const anchorTop = fRect.top + (iframeRect?.top ?? 40);
    const pw = pop.offsetWidth || 360;
    const ph = pop.offsetHeight || 240;
    const margin = 12;

    let left = anchorRight + margin;
    if (left + pw > window.innerWidth - margin) left = anchorLeft - pw - margin;
    left = Math.max(margin, Math.min(left, window.innerWidth - pw - margin));
    const top = Math.max(60, Math.min(anchorTop, window.innerHeight - ph - margin));

    pop.style.left = `${Math.round(left)}px`;
    pop.style.top = `${Math.round(top)}px`;

    const textarea = pop.querySelector("#cvPopTextarea");
    const doSave = async () => {
      const nextText = textarea?.value ?? "";
      await mutate({
        op: "set-content",
        componentId: comp.id,
        specId: spec.id,
        contentMode: nextText.trim() ? "rawText" : "none",
        rawText: nextText
      });
      closePopover();
    };

    pop.querySelector("#cvPopClose")?.addEventListener("click", closePopover);
    pop.querySelector("#cvPopSave")?.addEventListener("click", doSave);
    textarea?.addEventListener("keydown", (ev) => {
      if ((ev.ctrlKey || ev.metaKey) && ev.key === "Enter") {
        ev.preventDefault();
        void doSave();
      } else if (ev.key === "Escape") {
        ev.preventDefault();
        closePopover();
      }
    });
    pop.querySelector("#cvPopFullEditor")?.addEventListener("click", () => {
      closePopover();
      onOpenFullEditor?.(comp, spec);
    });
    pop.querySelector("#cvPopUp")?.addEventListener("click", async () => {
      if (specIdx <= 0) return;
      await mutate({ op: "move-spec", componentId: comp.id, specId: spec.id, targetComponentId: comp.id, targetIndex: specIdx - 1 });
      closePopover();
    });
    pop.querySelector("#cvPopDown")?.addEventListener("click", async () => {
      if (specIdx < 0 || specIdx >= totalSpecs - 1) return;
      await mutate({ op: "move-spec", componentId: comp.id, specId: spec.id, targetComponentId: comp.id, targetIndex: specIdx + 1 });
      closePopover();
    });
    pop.querySelector("#cvPopClone")?.addEventListener("click", async () => {
      await mutate({ op: "clone-spec", componentId: comp.id, specId: spec.id });
      closePopover();
    });
    pop.querySelector("#cvPopDelete")?.addEventListener("click", async () => {
      await mutate({ op: "rm-spec", componentId: comp.id, specId: spec.id });
      closePopover();
    });

    setTimeout(() => textarea?.focus(), 20);
  };

  const renderFilmstrip = () => {
    const strip = hostEl.querySelector("#orgCanvasFilmstrip");
    if (!strip) return;
    const draft = getDraft();
    const isSession = draft?.container === "session";
    const { comps, comp } = resolveActive();
    const activeIdx = comps.findIndex((c) => c.id === activeComponentId);
    const quizSpecs = comp?.kind === "quiz" ? (comp.orderedItems || comp.specs || []) : [];

    strip.innerHTML = `
      ${comp?.kind === "quiz" ? `
        <div class="org-filmstrip-subrow">
          <span class="muted" style="font-size:11px;font-weight:700;">Questions:</span>
          ${quizSpecs.map((q, idx) => `
            <button type="button" class="org-filmstrip-subpill ${q.id === activeQuestionSpecId ? "active" : ""}" data-cv-q="${esc(q.id)}">
              Q${idx + 1} · ${esc(q.topic)}
            </button>
          `).join("")}
          <button type="button" class="btn btn-xs btn-ghost" id="cvAddQuestionBtn">+ Question</button>
        </div>
      ` : ""}
      <div class="org-filmstrip-row">
        <button type="button" class="btn btn-xs btn-ghost" id="cvPrevComp" ${activeIdx <= 0 ? "disabled" : ""}>&larr; Prev</button>
        <div class="org-filmstrip-pills">
          ${comps.map((c, idx) => `
            <button type="button" class="org-filmstrip-pill ${c.id === activeComponentId ? "active" : ""}" data-cv-comp="${esc(c.id)}">
              <span class="muted">${idx + 1}.</span>
              <span>${esc(c.title || (c.kind === "quiz" ? "Quiz" : "Article"))}</span>
              <span class="pill">${esc(c.kind)}</span>
            </button>
          `).join("")}
        </div>
        <button type="button" class="btn btn-xs btn-ghost" id="cvNextComp" ${activeIdx < 0 || activeIdx >= comps.length - 1 ? "disabled" : ""}>Next &rarr;</button>
        ${isSession ? `<button type="button" class="btn btn-xs btn-primary" id="cvAddCompBtn">+ Slide</button>` : ""}
      </div>
    `;

    strip.querySelector("#cvPrevComp")?.addEventListener("click", () => {
      if (activeIdx > 0) {
        activeComponentId = comps[activeIdx - 1].id;
        activeQuestionSpecId = "";
        closePopover();
        renderFilmstrip();
        void loadCanvasHtml();
      }
    });
    strip.querySelector("#cvNextComp")?.addEventListener("click", () => {
      if (activeIdx >= 0 && activeIdx < comps.length - 1) {
        activeComponentId = comps[activeIdx + 1].id;
        activeQuestionSpecId = "";
        closePopover();
        renderFilmstrip();
        void loadCanvasHtml();
      }
    });
    for (const btn of strip.querySelectorAll("[data-cv-comp]")) {
      btn.addEventListener("click", () => {
        activeComponentId = btn.dataset.cvComp;
        activeQuestionSpecId = "";
        closePopover();
        renderFilmstrip();
        void loadCanvasHtml();
      });
    }
    for (const qBtn of strip.querySelectorAll("[data-cv-q]")) {
      qBtn.addEventListener("click", () => {
        activeQuestionSpecId = qBtn.dataset.cvQ;
        closePopover();
        renderFilmstrip();
        void loadCanvasHtml();
      });
    }
    strip.querySelector("#cvAddCompBtn")?.addEventListener("click", () => onAddComponent?.());
    strip.querySelector("#cvAddQuestionBtn")?.addEventListener("click", () => {
      if (comp) onAddSpec?.(comp);
    });
  };

  const loadCanvasHtml = async () => {
    if (disposed) return;
    const mySeq = ++loadSeq;
    resolveActive();
    try {
      const res = await rpc.call("draft.canvas.html", {
        workspacePath: appState.activeWorkspaceDir || undefined,
        componentId: activeComponentId || undefined,
        questionSpecId: activeQuestionSpecId || undefined,
        appTheme: appState.theme || "berry"
      });
      if (disposed || mySeq !== loadSeq) return;
      if (res?.activeComponentId) activeComponentId = res.activeComponentId;
      if (res?.activeQuestionSpecId) activeQuestionSpecId = res.activeQuestionSpecId;
      const frame = hostEl.querySelector("#orgCanvasFrame");
      if (frame && res?.html) {
        frame.srcdoc = res.html;
      }
      renderFilmstrip();
    } catch (err) {
      if (!disposed) toast(`Canvas preview failed: ${err.message}`, "err");
    }
  };

  const onWindowMessage = async (ev) => {
    if (disposed) return;
    const frame = hostEl.querySelector("#orgCanvasFrame");
    if (!frame || ev.source !== frame.contentWindow) return;
    const msg = ev.data;
    if (!msg || typeof msg !== "object") return;

    if (msg.type === "mby-canvas-select") {
      openPopover(msg.compId, msg.specId, msg.rect);
    } else if (msg.type === "mby-canvas-dismiss") {
      closePopover();
    } else if (msg.type === "mby-canvas-starter") {
      const draft = getDraft();
      const comp = (draft?.components || []).find((c) => c.id === msg.compId);
      const spec = (comp?.orderedItems || comp?.specs || []).find((s) => s.id === msg.specId);
      if (comp && spec) {
        await onInsertStarter?.(comp, spec);
      }
    }
  };

  const unsubTheme = subscribe((state, reason) => {
    if (disposed || reason !== "theme") return;
    postToFrame({ type: "mby-host-theme", theme: state.theme || "berry" });
  });

  window.addEventListener("message", onWindowMessage);

  hostEl.innerHTML = `
    <div class="org-canvas-shell">
      <iframe id="orgCanvasFrame" class="org-canvas-frame" title="Organization Canvas Preview"></iframe>
      <div id="orgCanvasFilmstrip" class="org-filmstrip"></div>
      <div id="orgCanvasPopover" class="org-canvas-popover hidden" role="dialog" aria-label="Quick spec editor"></div>
    </div>
  `;

  renderFilmstrip();
  void loadCanvasHtml();

  return {
    refresh() {
      if (disposed) return;
      closePopover();
      renderFilmstrip();
      void loadCanvasHtml();
    },
    dispose() {
      disposed = true;
      window.removeEventListener("message", onWindowMessage);
      unsubTheme?.();
    }
  };
}
