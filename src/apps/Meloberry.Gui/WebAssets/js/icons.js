const iconCache = new Map();
const inflight = new Map();

export async function loadUiIcon(name) {
  const clean = String(name || "").replace(/^ui\//i, "").replace(/\.svg$/i, "").trim();
  if (!clean) return "";
  if (iconCache.has(clean)) return iconCache.get(clean);
  if (inflight.has(clean)) return inflight.get(clean);

  const p = fetch(`icons/ui/${encodeURIComponent(clean)}.svg`)
    .then(async (resp) => {
      if (!resp.ok) return "";
      const text = await resp.text();
      iconCache.set(clean, text);
      return text;
    })
    .catch(() => "")
    .finally(() => inflight.delete(clean));

  inflight.set(clean, p);
  return p;
}

export async function hydrateIcons(root = document) {
  const slots = Array.from(root.querySelectorAll("[data-icon]"));
  await Promise.all(
    slots.map(async (el) => {
      const key = el.getAttribute("data-icon");
      if (!key) return;
      const svg = await loadUiIcon(key);
      if (svg) el.innerHTML = svg;
    })
  );
}

export function getCachedUiIcon(name) {
  const clean = String(name || "").replace(/^ui\//i, "").replace(/\.svg$/i, "").trim();
  return iconCache.get(clean) || "";
}

export async function preloadCommonIcons() {
  const names = [
    "article", "quiz", "bell", "nav-settings", "check-circle",
    "chevron-down", "chevron-right", "chevron-up", "close",
    "code", "copy", "file", "folder", "folder-open", "pencil",
    "refresh", "save", "wand", "back", "block-generic",
    "question-generic", "arrow-up", "nav-viewer", "nav-setup", "nav-prompt"
  ];
  await Promise.all(names.map(loadUiIcon));
}
