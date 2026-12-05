import { rpc, toast } from "../rpc.js";

const $ = (id) => document.getElementById(id);

export function initLayoutEditorModal() {
  const triggerBtn = $("btnOpenLayoutEditor");
  const modal = $("layoutEditorModal");
  const closeBtn = $("btnCloseLayoutEditorModal");
  const frame = $("layoutEditorFrame");
  if (!triggerBtn || !modal || !closeBtn || !frame) return;

  let isOpen = false;
  let isClosing = false;

  async function openLayoutEditor(target = "text") {
    if (isOpen) return;
    triggerBtn.disabled = true;
    try {
      const res = await rpc.call("layout.editor.start", { targetComponent: target });
      const url = res?.url;
      if (!url) {
        toast("Layout editor did not return a valid URL.", "error");
        return;
      }
      frame.src = url;
      modal.classList.remove("hidden");
      isOpen = true;
    } catch (err) {
      toast(err?.message || "Failed to start Layout Editor.", "error");
    } finally {
      triggerBtn.disabled = false;
    }
  }

  async function closeLayoutEditor() {
    if (!isOpen || isClosing) return;
    isClosing = true;
    modal.classList.add("hidden");
    frame.src = "about:blank";
    isOpen = false;
    try {
      await rpc.call("layout.editor.stop");
    } catch {
      // Best-effort cleanup
    } finally {
      isClosing = false;
    }
  }

  triggerBtn.addEventListener("click", () => openLayoutEditor("text"));
  closeBtn.addEventListener("click", () => closeLayoutEditor());
  modal.addEventListener("click", (e) => {
    if (e.target === modal) closeLayoutEditor();
  });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && isOpen) closeLayoutEditor();
  });
}
