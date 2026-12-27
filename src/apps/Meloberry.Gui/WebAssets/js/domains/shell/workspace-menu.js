import { rpc, toast, esc } from "../../core/rpc.js";
import { copyToClipboard } from "../../core/utils.js";
import { appState, setState } from "../../core/state.js";

const $ = (id) => document.getElementById(id);

let agentsProbeSeq = 0;
let inspectAgentsReqId = 0;
let switchSeq = 0;

export async function probeAgentsContract(workspaceDir) {
  const dir = String(workspaceDir || "").trim();
  const seq = ++agentsProbeSeq;
  if (!dir || !rpc.isAvailable) {
    setState({ agentsContract: { exists: false, path: "" } }, "agents-contract");
    return;
  }
  try {
    const res = await rpc.call("workspace.agents.read", { workspacePath: dir });
    if (seq !== agentsProbeSeq) return;
    setState({
      agentsContract: {
        exists: Boolean(res?.exists),
        path: res?.path || ""
      }
    }, "agents-contract");
  } catch {
    if (seq !== agentsProbeSeq) return;
    setState({ agentsContract: { exists: false, path: "" } }, "agents-contract");
  }
}

export async function openInspectAgentsModal() {
  const modal = $("inspectAgentsModal");
  const code = $("inspectModalCode");
  const desc = $("inspectModalDesc");
  if (!modal || !code) return;
  const myReqId = ++inspectAgentsReqId;
  const targetDir = appState.activation?.workspacePath || appState.activeWorkspaceDir || "";

  desc.textContent = targetDir
    ? `Workspace contract for ${targetDir}`
    : "Workspace contract preview";
  code.textContent = "Loading AGENTS.md...";
  modal.classList.remove("hidden");

  try {
    const res = await rpc.call("workspace.agents.read", {
      workspacePath: targetDir || undefined
    });
    if (myReqId !== inspectAgentsReqId || modal.classList.contains("hidden")) return;
    code.textContent = res?.content || "No AGENTS.md content returned.";
  } catch (err) {
    if (myReqId !== inspectAgentsReqId || modal.classList.contains("hidden")) return;
    code.textContent = `Error: ${err.message}`;
  }
}

export function bindWorkspaceMenuControls({
  closeHeaderPopovers,
  onOpenSessionForEdit,
  onCheckoutAiWorkbench
}) {
  const closeWsMenus = () => {
    closeHeaderPopovers();
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("wsRecentSubmenu")?.classList.add("hidden");
  };

  const renderSwitchSessionMenu = async (menu) => {
    const seq = ++switchSeq;
    menu.innerHTML = `<div class="muted" style="padding:8px 10px;font-size:12px;">Loading sessions...</div>`;
    let sessions = Array.isArray(appState.sessionsCatalog) ? appState.sessionsCatalog : [];
    try {
      const res = await rpc.call("session.list", { includeAll: true });
      if (seq !== switchSeq) return;
      if (Array.isArray(res?.sessions)) {
        sessions = res.sessions;
        setState({ sessionsCatalog: sessions }, "sessions-catalog");
      }
    } catch {
      if (seq !== switchSeq) return;
      // Fall back to cached sessionsCatalog
    }
    if (seq !== switchSeq || menu.classList.contains("hidden")) return;

    menu.innerHTML = sessions.length
      ? `<div class="dropdown-heading">Switch Study Session</div>` + sessions
          .map((s) => {
            const isCurrent = s.id === appState.activeSessionId;
            return `
            <button type="button" class="dropdown-item dropdown-item-row ${isCurrent ? "active" : ""}" data-switch-session="${esc(s.id)}">
              <div style="display:flex;flex-direction:column;min-width:0;flex:1 1 auto;text-align:left;">
                <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${esc(s.title || s.id)}</span>
                <small>${esc(s.status || "Active")} &middot; ${Number(s.articleCount || 0)} art &middot; ${Number(s.questionCount || 0)} q</small>
              </div>
            </button>
          `;
          })
          .join("")
      : `<div class="muted" style="padding:8px 10px;font-size:12px;">No saved sessions yet.</div>`;

    for (const btn of menu.querySelectorAll("[data-switch-session]")) {
      btn.addEventListener("click", () => {
        closeWsMenus();
        onOpenSessionForEdit?.(btn.dataset.switchSession);
      });
    }
  };

  $("btnWorkspaceMenu")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("wsUnifiedMenu");
    const menu = $("wsUnifiedMenu");
    if (!menu) return;
    const willOpen = menu.classList.contains("hidden");
    menu.classList.toggle("hidden", !willOpen);
    $("wsRecentSubmenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", String(willOpen));
  });

  $("btnMenuRecentWorkspaces")?.addEventListener("click", (e) => {
    e.stopPropagation();
    const sub = $("wsRecentSubmenu");
    const mainMenu = $("wsUnifiedMenu");
    if (!sub || !mainMenu) return;
    const willOpen = sub.classList.contains("hidden");
    sub.classList.toggle("hidden", !willOpen);
    $("btnMenuRecentWorkspaces")?.setAttribute("aria-expanded", String(willOpen));
    if (willOpen) {
      const mainRect = mainMenu.getBoundingClientRect();
      const wrapRect = $("wsMenuWrap")?.getBoundingClientRect();
      if (wrapRect) {
        const subWidth = sub.offsetWidth || 260;
        let desiredLeft = Math.round(mainRect.width + 6);
        if (wrapRect.left + desiredLeft + subWidth > window.innerWidth - 12) {
          const flippedLeft = Math.round(mainRect.left - wrapRect.left - subWidth - 6);
          if (wrapRect.left + flippedLeft >= 12) {
            desiredLeft = flippedLeft;
          } else {
            desiredLeft = Math.round(Math.max(12, window.innerWidth - subWidth - 12) - wrapRect.left);
          }
        }
        const maxTop = Math.max(0, window.innerHeight - wrapRect.top - (sub.offsetHeight || 220) - 12);
        const desiredTop = Math.max(0, Math.min(Math.round(e.currentTarget.offsetTop), Math.round(maxTop)));
        sub.style.left = `${desiredLeft}px`;
        sub.style.top = `${desiredTop}px`;
      }
      void renderSwitchSessionMenu(sub);
    } else {
      switchSeq++;
    }
  });

  $("btnMenuCheckoutAi")?.addEventListener("click", () => {
    if (!appState.activeSessionId) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    onCheckoutAiWorkbench?.(appState.activeSessionId, appState.activeSession?.title || appState.draft?.title || "");
  });

  $("btnMenuPullSession")?.addEventListener("click", async () => {
    if (!appState.activeSessionId) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    try {
      const picked = await rpc.call("shell.dialog.openFolder", {
        title: "Choose Folder to Pull Session Metadata"
      });
      if (!picked?.path) return;
      const res = await rpc.call("session.pull", {
        sessionId: appState.activeSessionId,
        outputDirectory: picked.path,
        includeUploads: false
      });
      toast(`Pulled session metadata to ${res?.outputDirectory || picked.path}.`, "ok");
    } catch (err) {
      toast(err?.message || "Failed to pull session metadata.", "error");
    }
  });

  $("btnMenuInspectAgents")?.addEventListener("click", () => {
    if ($("btnMenuInspectAgents")?.disabled) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    openInspectAgentsModal();
  });

  $("btnMenuOpenAgentsFolder")?.addEventListener("click", async () => {
    if ($("btnMenuOpenAgentsFolder")?.disabled) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    const dir = appState.activation?.workspacePath || appState.activeWorkspaceDir;
    if (dir) {
      try {
        await rpc.call("shell.openPath", { path: dir });
      } catch (err) {
        toast(err.message, "error");
      }
    }
  });

  $("btnMenuReloadDraft")?.addEventListener("click", async () => {
    if ($("btnMenuReloadDraft")?.disabled) return;
    $("wsUnifiedMenu")?.classList.add("hidden");
    $("btnWorkspaceMenu")?.setAttribute("aria-expanded", "false");
    if (appState.activeSessionId && onOpenSessionForEdit) {
      const ok = await onOpenSessionForEdit(appState.activeSessionId);
      if (ok) toast("Reloaded session from disk.", "ok");
      return;
    }
    const dir = appState.activeWorkspaceDir;
    if (!dir) return;
    try {
      const res = await rpc.call("session.editor.get", { workspacePath: dir });
      if (res?.session) {
        setState({ draft: res.session }, "draft-reloaded");
        toast("Reloaded session from disk.", "ok");
      }
    } catch (err) {
      toast(err?.message || "Failed to reload session.", "error");
    }
  });

  $("btnCloseInspectModal")?.addEventListener("click", () => $("inspectAgentsModal")?.classList.add("hidden"));
  $("btnDoneInspectModal")?.addEventListener("click", () => $("inspectAgentsModal")?.classList.add("hidden"));
  $("btnCopyInspectModal")?.addEventListener("click", async () => {
    const text = $("inspectModalCode")?.textContent || "";
    if (await copyToClipboard(text)) toast("Copied AGENTS.md.", "ok");
    else toast("Clipboard unavailable.", "warn");
  });
  $("inspectAgentsModal")?.addEventListener("click", (e) => {
    if (e.target === $("inspectAgentsModal")) $("inspectAgentsModal")?.classList.add("hidden");
  });
}
