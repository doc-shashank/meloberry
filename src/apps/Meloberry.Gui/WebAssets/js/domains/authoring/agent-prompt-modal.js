import { rpc, toast } from "../../core/rpc.js";
import { copyToClipboard } from "../../core/utils.js";

let activeInputPromptCleanup = null;

export function openInputPromptModal({ title, message, placeholder = "", initialValue = "" }) {
  activeInputPromptCleanup?.(null);
  return new Promise((resolve) => {
    const modal = document.getElementById("inputPromptModal");
    const titleEl = document.getElementById("inputModalTitle");
    const msgEl = document.getElementById("inputModalMessage");
    const field = document.getElementById("inputModalField");
    const btnOk = document.getElementById("btnInputModalOk");
    const btnCancel = document.getElementById("btnInputModalCancel");
    if (!modal || !field) {
      resolve(null);
      return;
    }

    titleEl.textContent = title || "Input";
    msgEl.textContent = message || "";
    field.placeholder = placeholder;
    field.value = initialValue;

    let settled = false;
    const onWindowKeyDown = (e) => {
      if (e.key === "Escape") {
        e.preventDefault();
        e.stopImmediatePropagation();
        cleanup(null);
      }
    };

    const cleanup = (val) => {
      if (settled) return;
      settled = true;
      if (activeInputPromptCleanup === cleanup) {
        activeInputPromptCleanup = null;
      }
      window.removeEventListener("keydown", onWindowKeyDown, true);
      modal.classList.add("hidden");
      btnOk.onclick = null;
      btnCancel.onclick = null;
      modal.onclick = null;
      field.onkeydown = null;
      resolve(val);
    };
    activeInputPromptCleanup = cleanup;

    btnOk.onclick = () => cleanup(field.value.trim() || null);
    btnCancel.onclick = () => cleanup(null);
    modal.onclick = (e) => {
      if (e.target === modal) cleanup(null);
    };
    field.onkeydown = (e) => {
      if (e.key === "Enter") {
        e.preventDefault();
        cleanup(field.value.trim() || null);
      }
    };
    window.addEventListener("keydown", onWindowKeyDown, true);

    modal.classList.remove("hidden");
    setTimeout(() => field.focus(), 30);
  });
}

let activeAgentPromptReqId = 0;

export async function openAgentPromptModal({ workspacePath, sourcePkgPath = "", onOpenOrganize } = {}) {
  const modal = document.getElementById("agentPromptModal");
  const codeEl = document.getElementById("agentPromptCode");
  const btnCopy = document.getElementById("btnCopyAgentPrompt");
  const btnOpenOrg = document.getElementById("btnOpenOrganizeFromPrompt");
  const btnDone = document.getElementById("btnDoneAgentPromptModal");
  const btnClose = document.getElementById("btnCloseAgentPromptModal");
  if (!modal || !codeEl) return;

  const reqId = ++activeAgentPromptReqId;
  const closeModal = () => {
    activeAgentPromptReqId++;
    modal.classList.add("hidden");
  };
  codeEl.textContent = "Generating AI agent handoff prompt...";
  modal.classList.remove("hidden");

  btnClose.onclick = closeModal;
  btnDone.onclick = closeModal;
  modal.onclick = (e) => {
    if (e.target === modal) closeModal();
  };
  btnOpenOrg.onclick = () => {
    closeModal();
    onOpenOrganize?.();
  };
  btnCopy.onclick = async () => {
    if (await copyToClipboard(codeEl.textContent || "")) {
      toast("Copied AI handoff prompt.", "ok");
    } else {
      toast("Clipboard unavailable.", "warn");
    }
  };

  try {
    const res = await rpc.call("prime.generate", {
      format: "prompt",
      mode: "liveAgent",
      workspacePath: workspacePath || undefined,
      plainText: false
    });
    if (reqId !== activeAgentPromptReqId || modal.classList.contains("hidden")) return;
    const basePrompt = res?.guide || "No prompt content returned.";
    const pkgNote = sourcePkgPath
      ? `\n\n## Editing Existing .mbypkg Package\n- Source package: \`${sourcePkgPath}\`\n- Re-export & overwrite original package when done:\n  \`mby draft finalize --workspace . --export-target mbypkg --package-out "${sourcePkgPath}" --include-layout --json\`\n`
      : "";
    codeEl.textContent = basePrompt + pkgNote;
  } catch (err) {
    if (reqId !== activeAgentPromptReqId || modal.classList.contains("hidden")) return;
    codeEl.textContent = `Error generating prompt: ${err.message}`;
  }
}
