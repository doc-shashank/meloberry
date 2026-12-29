import { rpc, toast, esc } from "../../core/rpc.js";
import { appState, setState, notify, getEffectiveExportDirectory } from "../../core/state.js";
import { hydrateIcons } from "../../core/icons.js";
import { openConfirmModal } from "../../core/modal.js";
import { openInputPromptModal } from "./agent-prompt-modal.js";

function hasAuthoredContent(draft) {
  const components = Array.isArray(draft?.components) ? draft.components : [];
  return components.some((comp) => {
    if (Array.isArray(comp?.articleBlocks) && comp.articleBlocks.length > 0) return true;
    if (Array.isArray(comp?.quiz?.questions) && comp.quiz.questions.length > 0) return true;
    if (Array.isArray(comp?.linkCards) && comp.linkCards.length > 0) return true;
    const items = Array.isArray(comp?.orderedItems) ? comp.orderedItems : [];
    return items.some((item) => {
      const mode = String(item?.content?.mode || "none").toLowerCase();
      return mode !== "" && mode !== "none";
    });
  });
}

function confirmPresetOverwrite(presetName) {
  return openConfirmModal({
    title: "Replace Existing Content?",
    message: `Applying '${presetName}' will permanently replace all existing authored content in this session with empty PendingSpecs placeholders.`,
    detail: "This destructive action discards your authored blocks, questions, and link cards in scope and may lead to unintended outcomes.",
    confirmLabel: "Replace & Apply",
    cancelLabel: "Cancel",
    danger: true
  });
}

export function createPresetsMenuController({ getMenuEl, isDisposed, closePopovers, onApplied }) {
  let presets = [];

  const loadPresets = async () => {
    try {
      const res = await rpc.call("preset.list");
      if (isDisposed()) return;
      presets = Array.isArray(res?.presets) ? res.presets : [];
      render();
    } catch {
      if (isDisposed()) return;
      presets = [];
    }
  };

  const saveCurrentPreset = async () => {
    const currentDraft = appState.draft;
    if (!currentDraft) return;
    const name = await openInputPromptModal({
      title: "Save Workflow Preset",
      message: "Save the current card & spec structure as a reusable preset:",
      placeholder: "e.g. Clinical Case + Quiz",
      initialValue: currentDraft.title || "Custom Study Preset"
    });
    if (!name) return;

    const sanitizedComponents = (currentDraft.components || []).map((comp) => ({
      ...comp,
      orderedItems: Array.isArray(comp.orderedItems)
        ? comp.orderedItems.map(({ content, ...rest }) => rest)
        : comp.orderedItems
    }));
    const presetObj = {
      formatVersion: 0,
      scope: "workflow",
      name,
      description: currentDraft.description || `${sanitizedComponents.length} component(s)`,
      workflowPreset: {
        id: "",
        name,
        description: currentDraft.description || `${sanitizedComponents.length} component(s)`,
        components: sanitizedComponents
      }
    };

    try {
      await rpc.call("preset.save", { preset: presetObj });
      toast(`Saved preset '${name}'.`, "ok");
      notify("presets-changed");
      await loadPresets();
    } catch (err) {
      toast(err.message, "error");
    }
  };

  const importPresetFile = async () => {
    try {
      const picked = await rpc.call("shell.dialog.openFile", {
        title: "Import Meloberry Preset (.mbypreset)",
        filter: "Meloberry Preset (*.mbypreset)|*.mbypreset|All Files (*.*)|*.*"
      });
      if (!picked?.path) return;
      const imported = await rpc.call("preset.import", { filePath: picked.path });
      toast(`Imported preset '${imported?.name || picked.path.split(/[\\/]/).pop()}'.`, "ok");
      notify("presets-changed");
      await loadPresets();
    } catch (err) {
      toast(err?.message || "Failed to import preset.", "error");
    }
  };

  const exportPresetFile = async () => {
    const currentDraft = appState.draft;
    if (!currentDraft) return;
    const slug = (currentDraft.title || "study-preset")
      .toLowerCase()
      .replace(/[^a-z0-9_-]+/g, "-")
      .replace(/^-+|-+$/g, "") || "study-preset";
    try {
      const picked = await rpc.call("shell.dialog.saveFile", {
        title: "Export Workflow Preset (.mbypreset)",
        filter: "Meloberry Preset (*.mbypreset)|*.mbypreset",
        defaultFileName: `${slug}.mbypreset`,
        initialDirectory: getEffectiveExportDirectory() || undefined
      });
      if (!picked?.path) return;
      const res = await rpc.call("preset.export", {
        outputFilePath: picked.path,
        sessionId: appState.activeSessionId || undefined,
        workspacePath: appState.activeWorkspaceDir || undefined,
        name: currentDraft.title || undefined,
        description: currentDraft.description || undefined
      });
      toast(`Exported preset to ${res?.savedPath || picked.path}.`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to export preset.", "error");
    }
  };

  const render = () => {
    const menu = getMenuEl();
    if (!menu) return;
    const presetRows = presets.length
      ? presets
          .map(
            (p) => `
          <div class="dropdown-item dropdown-item-row" data-preset-row="${esc(p.id)}">
            <button type="button" style="border:none;background:transparent;color:inherit;font:inherit;text-align:left;flex:1 1 auto;cursor:pointer;padding:0;" data-apply-preset="${esc(p.id)}">
              <span>${esc(p.name)}</span>
            </button>
            ${!p.isBuiltIn ? `<button type="button" class="preset-del-btn" data-del-preset="${esc(p.id)}" title="Delete preset">&times;</button>` : ""}
          </div>
        `
          )
          .join("")
      : `<div class="muted" style="padding:8px 10px;">No saved presets yet.</div>`;

    menu.innerHTML = `
      ${presetRows}
      <div class="menu-divider"></div>
      <button type="button" class="dropdown-item dropdown-item-row" id="btnSavePresetMenu">
        <span class="dropdown-item-head">
          <span class="icon-slot" data-icon="ui/save"></span>
          <span>Save to Library</span>
        </span>
      </button>
      <button type="button" class="dropdown-item dropdown-item-row" id="btnImportPresetMenu">
        <span class="dropdown-item-head">
          <span class="icon-slot" data-icon="ui/folder-open"></span>
          <span>Import .mbypreset...</span>
        </span>
      </button>
      <button type="button" class="dropdown-item dropdown-item-row" id="btnExportPresetMenu">
        <span class="dropdown-item-head">
          <span class="icon-slot" data-icon="ui/package-edit"></span>
          <span>Export as .mbypreset...</span>
        </span>
      </button>
    `;
    hydrateIcons(menu);

    menu.querySelector("#btnSavePresetMenu")?.addEventListener("click", () => {
      closePopovers();
      void saveCurrentPreset();
    });
    menu.querySelector("#btnImportPresetMenu")?.addEventListener("click", () => {
      closePopovers();
      void importPresetFile();
    });
    menu.querySelector("#btnExportPresetMenu")?.addEventListener("click", () => {
      closePopovers();
      void exportPresetFile();
    });

    for (const btn of menu.querySelectorAll("[data-apply-preset]")) {
      btn.addEventListener("click", async () => {
        closePopovers();
        const presetId = btn.dataset.applyPreset;
        const presetName = presets.find((p) => p.id === presetId)?.name || presetId;
        const baseParams = {
          presetId,
          sessionId: appState.activeSessionId || undefined,
          workspacePath: appState.activeWorkspaceDir || undefined
        };

        let force = false;
        if (hasAuthoredContent(appState.draft)) {
          const confirmed = await confirmPresetOverwrite(presetName);
          if (!confirmed || isDisposed()) return;
          force = true;
        }

        const applyWith = async (useForce) => {
          const params = useForce ? { ...baseParams, force: true } : baseParams;
          const res = await rpc.call("preset.apply", params);
          const nextSession = res?.session || res?.draft;
          if (nextSession) setState({ draft: nextSession, lastPulseIds: new Map() }, "preset-applied");
          toast("Preset applied.", "ok");
          if (!isDisposed()) onApplied?.();
        };

        try {
          await applyWith(force);
        } catch (err) {
          if (!force && err?.code === "Preset.OverwriteRequiresForce") {
            const confirmed = await confirmPresetOverwrite(presetName);
            if (!confirmed || isDisposed()) return;
            try {
              await applyWith(true);
            } catch (retryErr) {
              toast(retryErr.message, "error");
            }
            return;
          }
          toast(err.message, "error");
        }
      });
    }

    for (const btn of menu.querySelectorAll("[data-del-preset]")) {
      btn.addEventListener("click", async (e) => {
        e.stopPropagation();
        try {
          await rpc.call("preset.delete", { presetId: btn.dataset.delPreset });
          toast("Preset deleted.", "ok");
          notify("presets-changed");
          if (!isDisposed()) await loadPresets();
        } catch (err) {
          toast(err.message, "error");
        }
      });
    }
  };

  return { loadPresets, render, saveCurrentPreset };
}
