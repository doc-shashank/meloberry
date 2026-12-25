import { esc } from "../../core/rpc.js";
import { appState } from "../../core/state.js";

const $ = (id) => document.getElementById(id);

export function renderNotifications() {
  const badge = $("notifBadge");
  const list = $("notifList");
  const unread = appState.notifications.filter((n) => n.unread).length;
  if (badge) {
    badge.textContent = String(unread);
    badge.classList.toggle("hidden", unread === 0);
  }
  if (!list) return;
  if (!appState.notifications.length) {
    list.innerHTML = `<div class="muted" style="padding:10px">No notifications yet.</div>`;
    return;
  }
  list.innerHTML = appState.notifications
    .map(
      (n) => `
      <div class="notif-item ${n.unread ? "unread" : ""} kind-${esc(n.kind)}" data-notif-id="${esc(n.id)}">
        <div class="notif-item-top">
          <span class="notif-title-wrap">
            <span class="notif-kind-dot kind-${esc(n.kind)}"></span>
            <span>${esc(n.title)}</span>
          </span>
          <span class="notif-time muted">${esc(n.time)}</span>
        </div>
        ${n.message ? `<div class="muted">${esc(n.message)}</div>` : ""}
      </div>
    `
    )
    .join("");

  for (const row of list.querySelectorAll("[data-notif-id]")) {
    row.addEventListener("click", () => {
      const id = row.dataset.notifId;
      let changed = false;
      appState.notifications = appState.notifications.map((n) => {
        if (n.id === id && n.unread) {
          changed = true;
          return { ...n, unread: false };
        }
        return n;
      });
      if (changed) renderNotifications();
    });
  }
}

export function renderActivityList() {
  const list = $("agentActivityList");
  if (!list) return;
  if (!appState.activityLog.length) {
    list.innerHTML = `<div class="muted" style="padding:10px">No external workspace events yet.</div>`;
    return;
  }
  list.innerHTML = appState.activityLog
    .map(
      (a) => `
      <div class="notif-item kind-${esc(a.kind)}">
        <div class="notif-item-top">
          <span>${esc(a.summary)}</span>
          <span class="notif-time muted">${esc(a.time)}</span>
        </div>
        <div class="muted">Source: ${esc(a.source)}</div>
      </div>
    `
    )
    .join("");
}

export function bindNotificationControls({ closeHeaderPopovers }) {
  $("btnNotifications")?.addEventListener("click", (e) => {
    e.stopPropagation();
    closeHeaderPopovers("notificationsPopover");
    const pop = $("notificationsPopover");
    if (!pop) return;
    const willOpen = pop.classList.contains("hidden");
    pop.classList.toggle("hidden");
    if (willOpen && appState.notifications.some((n) => n.unread)) {
      appState.notifications = appState.notifications.map((n) => (n.unread ? { ...n, unread: false } : n));
      renderNotifications();
    }
  });
  $("btnNotifReadAll")?.addEventListener("click", () => {
    appState.notifications = appState.notifications.map((n) => ({ ...n, unread: false }));
    renderNotifications();
  });
  $("btnNotifClear")?.addEventListener("click", () => {
    appState.notifications = [];
    renderNotifications();
  });
}
