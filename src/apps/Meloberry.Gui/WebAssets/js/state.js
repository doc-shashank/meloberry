import { rpc } from "./rpc.js";

const STORAGE_THEME_KEY = "meloberry.gui.theme";
const STORAGE_RECENTS_KEY = "meloberry.gui.recentWorkspaces";
const STORAGE_LAST_WS_KEY = "meloberry.gui.lastWorkspace";
const STORAGE_DOWNLOAD_DIR_KEY = "meloberry.gui.downloadDirectory";
const VALID_THEMES = new Set(["berry", "light", "dark", "paper"]);

function loadSavedDownloadDirectory() {
  try {
    return (localStorage.getItem(STORAGE_DOWNLOAD_DIR_KEY) || "").trim();
  } catch {
    return "";
  }
}

function loadSavedTheme() {
  try {
    const raw = localStorage.getItem(STORAGE_THEME_KEY);
    if (raw && VALID_THEMES.has(raw)) return raw;
  } catch { /* ignore storage restrictions */ }
  return "berry";
}

function loadRecentWorkspaces() {
  try {
    const raw = localStorage.getItem(STORAGE_RECENTS_KEY);
    const parsed = raw ? JSON.parse(raw) : [];
    return Array.isArray(parsed) ? parsed.filter((x) => typeof x === "string" && x.trim()) : [];
  } catch {
    return [];
  }
}

export const appState = {
  activeView: "landing",
  theme: loadSavedTheme(),
  hostVersion: "",
  hostInfo: null,
  borderlessChrome: true,
  activeWorkspaceDir: "",
  watchedDirectory: "",
  liveSyncActive: false,
  downloadDirectory: loadSavedDownloadDirectory(),
  defaultDownloadsDirectory: "",
  melomgAvailable: false,
  melomgChecked: false,
  melomgStatus: null,
  toolchain: {
    checked: false,
    cliInstalled: false,
    cliPath: null,
    melomgInstalled: false,
    melomgRuntimeReady: false,
    melomgEngine: "",
    melomgDiagnostic: ""
  },
  draft: null,
  activation: null,
  lastEditPackagePath: "",
  recentWorkspaces: loadRecentWorkspaces(),
  notifications: [],
  activityLog: [],
  workflowStepper: {
    visible: false,
    steps: [],
    activeStepId: "",
    badgeText: ""
  },
  schemaCatalog: {
    loaded: false,
    schemas: [],
    byTopic: new Map(),
    icons: {}
  },
  isDragging: false,
  pendingExternalDraft: null,
  lastPulseIds: new Map(),
  reviewStatus: {
    loaded: false,
    dueCount: 0,
    totalTrackedCards: 0,
    nextDueAtUtc: null
  }
};

const listeners = new Set();

export function subscribe(listener) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export function notify(reason = "update") {
  for (const listener of listeners) {
    try {
      listener(appState, reason);
    } catch (err) {
      console.error("State subscriber error:", err);
    }
  }
}

export function setState(patch, reason = "update") {
  Object.assign(appState, patch);
  notify(reason);
}

export function setTheme(theme) {
  const next = VALID_THEMES.has(theme) ? theme : "berry";
  document.documentElement.classList.add("theme-switching");
  document.documentElement.dataset.theme = next;
  void document.documentElement.offsetHeight;
  requestAnimationFrame(() => {
    document.documentElement.classList.remove("theme-switching");
  });
  try {
    localStorage.setItem(STORAGE_THEME_KEY, next);
  } catch { /* ignore */ }
  if (rpc.isAvailable) {
    rpc.call("shell.window.setTheme", { theme: next }).catch(() => {});
  }
  setState({ theme: next }, "theme");
}

export function setDownloadDirectory(dirPath) {
  const clean = String(dirPath || "").trim();
  try {
    if (clean) localStorage.setItem(STORAGE_DOWNLOAD_DIR_KEY, clean);
    else localStorage.removeItem(STORAGE_DOWNLOAD_DIR_KEY);
  } catch { /* ignore */ }
  setState({ downloadDirectory: clean }, "download-dir");
}

export function getEffectiveDownloadDirectory() {
  return appState.downloadDirectory || appState.defaultDownloadsDirectory || "";
}

export function isSpecFilled(spec) {
  const mode = String(spec?.content?.mode || "none").toLowerCase();
  if (mode === "rawtext") return Boolean(spec?.content?.rawText?.trim());
  if (mode === "markdownfile") return Boolean(spec?.content?.markdownFilePath?.trim());
  if (mode === "imagefile") {
    if (!spec?.content?.imagePath?.trim()) return false;
    const topic = String(spec?.topic || "").trim().toLowerCase();
    if (topic !== "image" && topic !== "link") return Boolean(spec?.content?.rawText?.trim());
    return true;
  }
  return false;
}

export function isDraftReadyForFinalize(draft) {
  const comps = Array.isArray(draft?.components) ? draft.components : [];
  if (comps.length === 0) return false;
  for (const comp of comps) {
    const items = Array.isArray(comp?.orderedItems) ? comp.orderedItems : [];
    if (items.length === 0) return false;
    for (const spec of items) {
      if (!isSpecFilled(spec)) return false;
    }
  }
  return true;
}

export function loadLastWorkspace() {
  try {
    const raw = localStorage.getItem(STORAGE_LAST_WS_KEY);
    return raw && raw.trim() ? raw.trim() : "";
  } catch {
    return "";
  }
}

export function recordRecentWorkspace(dirPath) {
  const clean = String(dirPath || "").trim();
  if (!clean) return;
  const next = [clean, ...appState.recentWorkspaces.filter((p) => p.toLowerCase() !== clean.toLowerCase())].slice(0, 8);
  try {
    localStorage.setItem(STORAGE_RECENTS_KEY, JSON.stringify(next));
    localStorage.setItem(STORAGE_LAST_WS_KEY, clean);
  } catch { /* ignore */ }
  appState.recentWorkspaces = next;
}

export function removeRecentWorkspace(dirPath) {
  const clean = String(dirPath || "").trim();
  if (!clean) return;
  const next = appState.recentWorkspaces.filter((p) => p.toLowerCase() !== clean.toLowerCase());
  try {
    localStorage.setItem(STORAGE_RECENTS_KEY, JSON.stringify(next));
    const currentLast = localStorage.getItem(STORAGE_LAST_WS_KEY) || "";
    if (currentLast.trim().toLowerCase() === clean.toLowerCase()) {
      if (next.length > 0) localStorage.setItem(STORAGE_LAST_WS_KEY, next[0]);
      else localStorage.removeItem(STORAGE_LAST_WS_KEY);
    }
  } catch { /* ignore */ }
  appState.recentWorkspaces = next;
}

export function addNotification({ title, message, kind = "info", code = "" }) {
  const entry = {
    id: `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`,
    title: title || "Notice",
    message: message || "",
    kind,
    code,
    unread: true,
    time: new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })
  };
  appState.notifications = [entry, ...appState.notifications].slice(0, 40);
  notify("notifications");
}

export function addActivityEntry({ summary, source = "agent", kind = "info" }) {
  const entry = {
    id: `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`,
    summary: summary || "Workspace updated",
    source,
    kind,
    time: new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" })
  };
  appState.activityLog = [entry, ...appState.activityLog].slice(0, 40);
  notify("activity");
}

export async function ensureSchemaCatalog() {
  if (appState.schemaCatalog.loaded) return appState.schemaCatalog;

  const data = await rpc.call("spec.get", {
    topics: ["@content"],
    includeIcons: true,
    includeTemplates: true
  });

  const schemas = Array.isArray(data?.schemas) ? data.schemas : [];
  const byTopic = new Map();
  for (const item of schemas) {
    if (item?.topic) {
      byTopic.set(item.topic.toLowerCase(), item);
    }
  }

  appState.schemaCatalog = {
    loaded: true,
    schemas,
    byTopic,
    icons: data?.icons || {}
  };
  notify("schema-loaded");
  return appState.schemaCatalog;
}

export function getTopicsForComponentKind(kind) {
  const normalized = String(kind || "").toLowerCase();
  const targetCategory = normalized === "quiz" ? "question" : "block";
  return appState.schemaCatalog.schemas.filter(
    (s) => String(s?.category || "").toLowerCase() === targetCategory
  );
}

export function getTopicDefinition(topic) {
  if (!topic) return null;
  return appState.schemaCatalog.byTopic.get(String(topic).toLowerCase()) || null;
}

export function getTopicIconSvg(topic) {
  if (!topic) return "";
  const key = String(topic).toLowerCase();
  const icons = appState.schemaCatalog.icons || {};
  return icons[key] || icons[topic] || "";
}

export function resolveSpecIconSvg(topic, subtype) {
  if (!topic) return "";
  const def = getTopicDefinition(topic);
  const rawSub = String(subtype || "").trim();
  if (def && rawSub && Array.isArray(def.modeGroups)) {
    const tokens = rawSub.split(/[\s,]+/).filter(Boolean).map((t) => t.toLowerCase());
    if (tokens.length === 1) {
      for (const grp of def.modeGroups) {
        if (!Array.isArray(grp?.options)) continue;
        const match = grp.options.find((o) => String(o?.key || "").toLowerCase() === tokens[0]);
        if (match?.iconKey) {
          const svg = getTopicIconSvg(match.iconKey);
          if (svg) return svg;
        }
      }
    }
  }
  return getTopicIconSvg(topic);
}
