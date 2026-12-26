import { esc } from "./rpc.js";

const CHEVRON_SVG = `<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg>`;

let activeCloseFn = null;

function registerOpenMenu(closeFn) {
  if (activeCloseFn && activeCloseFn !== closeFn) {
    try { activeCloseFn(); } catch { /* ignore */ }
  }
  activeCloseFn = closeFn;
}

function clearOpenMenu(closeFn) {
  if (activeCloseFn === closeFn) activeCloseFn = null;
}

/**
 * Mounts a themed custom select dropdown matching .dropdown-menu tokens.
 * Replaces native OS <select> popups across Setup, Finalize, Course Pack modal, and Analytics.
 */
export function mountCustomSelect(hostEl, {
  id = "",
  value = "",
  options = [], // [{ value, label, description?, disabled? }]
  placeholder = "Select...",
  ariaLabel = "Select option",
  compact = false,
  disabled = false,
  onChange = null
} = {}) {
  if (!hostEl) return { setValue() {}, setOptions() {}, destroy() {} };

  let currentValue = String(value ?? "");
  let currentOptions = Array.isArray(options) ? options : [];
  let isOpen = false;
  let highlightedIdx = -1;

  const wrap = document.createElement("div");
  wrap.className = `mby-select ${compact ? "is-compact" : ""}`;
  if (id) wrap.dataset.selectId = id;

  const trigger = document.createElement("button");
  trigger.type = "button";
  trigger.className = "mby-select-trigger";
  if (id) trigger.id = id;
  trigger.setAttribute("role", "combobox");
  trigger.setAttribute("aria-haspopup", "listbox");
  trigger.setAttribute("aria-expanded", "false");
  trigger.setAttribute("aria-label", ariaLabel);
  trigger.disabled = Boolean(disabled);

  const menu = document.createElement("div");
  menu.className = "dropdown-menu mby-select-menu hidden";
  menu.setAttribute("role", "listbox");

  wrap.appendChild(trigger);
  wrap.appendChild(menu);
  hostEl.innerHTML = "";
  hostEl.appendChild(wrap);

  const getSelectedOption = () =>
    currentOptions.find((o) => String(o.value ?? "") === currentValue) || null;

  const renderTrigger = () => {
    const sel = getSelectedOption();
    const label = sel ? sel.label : placeholder;
    trigger.innerHTML = `
      <span class="mby-select-value ${sel ? "" : "is-placeholder"}">${esc(label)}</span>
      <span class="mby-select-caret">${CHEVRON_SVG}</span>
    `;
    trigger.title = label;
  };

  const renderMenu = () => {
    menu.innerHTML = currentOptions.map((opt, idx) => {
      const optVal = String(opt.value ?? "");
      const isSelected = optVal === currentValue;
      const isHi = idx === highlightedIdx;
      return `
        <button type="button"
                class="dropdown-item mby-select-opt ${isSelected ? "active" : ""} ${isHi ? "is-highlighted" : ""}"
                role="option"
                aria-selected="${isSelected ? "true" : "false"}"
                data-opt-idx="${idx}"
                ${opt.disabled ? "disabled" : ""}>
          <span>${esc(opt.label)}</span>
          ${opt.description ? `<small>${esc(opt.description)}</small>` : ""}
        </button>
      `;
    }).join("");

    for (const btn of menu.querySelectorAll("[data-opt-idx]")) {
      btn.addEventListener("mousedown", (e) => e.preventDefault());
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        const idx = Number(btn.dataset.optIdx);
        const opt = currentOptions[idx];
        if (!opt || opt.disabled) return;
        selectValue(String(opt.value ?? ""));
      });
    }
  };

  const close = () => {
    if (!isOpen) return;
    isOpen = false;
    menu.classList.add("hidden");
    wrap.classList.remove("is-open");
    trigger.setAttribute("aria-expanded", "false");
    document.removeEventListener("mousedown", onDocMouseDown, true);
    clearOpenMenu(close);
  };

  const open = () => {
    if (disabled || isOpen) return;
    registerOpenMenu(close);
    isOpen = true;
    highlightedIdx = Math.max(0, currentOptions.findIndex((o) => String(o.value ?? "") === currentValue));
    renderMenu();
    menu.classList.remove("hidden");
    wrap.classList.add("is-open");
    trigger.setAttribute("aria-expanded", "true");

    // Flip upward if overflowing bottom viewport
    menu.classList.remove("dropdown-up");
    const rect = menu.getBoundingClientRect();
    if (rect.bottom > window.innerHeight - 10) {
      menu.classList.add("dropdown-up");
    }
    document.addEventListener("mousedown", onDocMouseDown, true);
  };

  const selectValue = (nextVal) => {
    const changed = nextVal !== currentValue;
    currentValue = nextVal;
    renderTrigger();
    close();
    if (changed) onChange?.(currentValue, getSelectedOption());
  };

  const onDocMouseDown = (e) => {
    if (!wrap.contains(e.target)) close();
  };

  trigger.addEventListener("click", (e) => {
    e.stopPropagation();
    if (isOpen) close();
    else open();
  });

  trigger.addEventListener("keydown", (e) => {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      if (!isOpen) {
        open();
        return;
      }
      const delta = e.key === "ArrowDown" ? 1 : -1;
      if (currentOptions.length > 0) {
        highlightedIdx = (highlightedIdx + delta + currentOptions.length) % currentOptions.length;
        renderMenu();
      }
    } else if (e.key === "Enter" || e.key === " ") {
      e.preventDefault();
      if (!isOpen) {
        open();
      } else if (highlightedIdx >= 0 && currentOptions[highlightedIdx] && !currentOptions[highlightedIdx].disabled) {
        selectValue(String(currentOptions[highlightedIdx].value ?? ""));
      }
    } else if (e.key === "Escape" && isOpen) {
      e.preventDefault();
      e.stopPropagation();
      close();
    }
  });

  renderTrigger();

  return {
    getValue: () => currentValue,
    setValue: (v) => {
      currentValue = String(v ?? "");
      renderTrigger();
      if (isOpen) renderMenu();
    },
    setOptions: (nextOpts, nextVal) => {
      currentOptions = Array.isArray(nextOpts) ? nextOpts : [];
      if (nextVal !== undefined) currentValue = String(nextVal ?? "");
      renderTrigger();
      if (isOpen) renderMenu();
    },
    destroy: () => {
      close();
    }
  };
}

/**
 * Mounts a themed combobox for Subject / Topic selection with inline canonical creation
 * and active/orphaned status badges.
 */
export function mountTaxonomyCombobox(hostEl, {
  id = "",
  value = "",
  suggestions = [], // [{ value, label?, orphaned?, count? }]
  placeholder = "Type or select...",
  ariaLabel = "Taxonomy value",
  disabled = false,
  onChange = null
} = {}) {
  if (!hostEl) return { setValue() {}, setSuggestions() {}, destroy() {} };

  let currentValue = String(value ?? "");
  let currentSuggestions = Array.isArray(suggestions) ? suggestions : [];
  let isOpen = false;
  let highlightedIdx = -1;

  const wrap = document.createElement("div");
  wrap.className = "mby-combobox";

  const inputRow = document.createElement("div");
  inputRow.className = "mby-combobox-input-wrap";

  const input = document.createElement("input");
  input.type = "text";
  input.className = "input mby-combobox-input";
  if (id) input.id = id;
  input.value = currentValue;
  input.placeholder = placeholder;
  input.disabled = Boolean(disabled);
  input.autocomplete = "off";
  input.setAttribute("role", "combobox");
  input.setAttribute("aria-autocomplete", "list");
  input.setAttribute("aria-expanded", "false");
  input.setAttribute("aria-label", ariaLabel);

  const toggleBtn = document.createElement("button");
  toggleBtn.type = "button";
  toggleBtn.className = "mby-combobox-toggle";
  toggleBtn.tabIndex = -1;
  toggleBtn.disabled = Boolean(disabled);
  toggleBtn.innerHTML = CHEVRON_SVG;
  toggleBtn.setAttribute("aria-label", `Toggle ${ariaLabel} options`);

  const menu = document.createElement("div");
  menu.className = "dropdown-menu mby-select-menu hidden";
  menu.setAttribute("role", "listbox");

  inputRow.appendChild(input);
  inputRow.appendChild(toggleBtn);
  wrap.appendChild(inputRow);
  wrap.appendChild(menu);
  hostEl.innerHTML = "";
  hostEl.appendChild(wrap);

  const getFilteredItems = () => {
    const q = currentValue.trim().toLowerCase();
    const matched = currentSuggestions.filter((s) => {
      const name = String(s.value || s.label || "");
      return !q || name.toLowerCase().includes(q);
    });
    const exactExists = q.length > 0 && currentSuggestions.some(
      (s) => String(s.value || s.label || "").trim().toLowerCase() === q
    );
    const items = matched.map((s) => ({
      kind: "existing",
      value: String(s.value || s.label || ""),
      orphaned: Boolean(s.orphaned),
      count: Number(s.count ?? 0)
    }));
    if (q.length > 0 && !exactExists) {
      items.push({
        kind: "create",
        value: currentValue.trim()
      });
    }
    return items;
  };

  const renderMenu = () => {
    const items = getFilteredItems();
    if (items.length === 0) {
      menu.innerHTML = `<div class="muted" style="padding:7px 10px;font-size:12px;">Type a name to create a new entry.</div>`;
      return;
    }
    menu.innerHTML = items.map((it, idx) => {
      const isHi = idx === highlightedIdx;
      if (it.kind === "create") {
        return `
          <button type="button" class="dropdown-item dropdown-item-row mby-combo-create ${isHi ? "is-highlighted" : ""}" role="option" data-combo-idx="${idx}">
            <span>+ Create &ldquo;${esc(it.value)}&rdquo;</span>
            <span class="pill pill-accent">New</span>
          </button>
        `;
      }
      const isExact = it.value.toLowerCase() === currentValue.trim().toLowerCase();
      return `
        <button type="button" class="dropdown-item dropdown-item-row ${isExact ? "active" : ""} ${isHi ? "is-highlighted" : ""}" role="option" data-combo-idx="${idx}">
          <span>${esc(it.value)}</span>
          ${it.orphaned
            ? `<span class="pill">Orphaned</span>`
            : (it.count > 0 ? `<small>${it.count}</small>` : "")}
        </button>
      `;
    }).join("");

    for (const btn of menu.querySelectorAll("[data-combo-idx]")) {
      btn.addEventListener("mousedown", (e) => e.preventDefault());
      btn.addEventListener("click", (e) => {
        e.stopPropagation();
        const idx = Number(btn.dataset.comboIdx);
        const it = items[idx];
        if (!it) return;
        currentValue = it.value;
        input.value = currentValue;
        close();
        onChange?.(currentValue);
      });
    }
  };

  const close = () => {
    if (!isOpen) return;
    isOpen = false;
    menu.classList.add("hidden");
    wrap.classList.remove("is-open");
    input.setAttribute("aria-expanded", "false");
    document.removeEventListener("mousedown", onDocMouseDown, true);
    clearOpenMenu(close);
  };

  const open = () => {
    if (disabled) return;
    registerOpenMenu(close);
    isOpen = true;
    highlightedIdx = -1;
    renderMenu();
    menu.classList.remove("hidden");
    wrap.classList.add("is-open");
    input.setAttribute("aria-expanded", "true");
    menu.classList.remove("dropdown-up");
    const rect = menu.getBoundingClientRect();
    if (rect.bottom > window.innerHeight - 10) {
      menu.classList.add("dropdown-up");
    }
    document.addEventListener("mousedown", onDocMouseDown, true);
  };

  const onDocMouseDown = (e) => {
    if (!wrap.contains(e.target)) close();
  };

  input.addEventListener("focus", () => open());
  input.addEventListener("input", () => {
    currentValue = input.value;
    highlightedIdx = -1;
    if (!isOpen) open();
    else renderMenu();
    onChange?.(currentValue);
  });
  input.addEventListener("keydown", (e) => {
    const items = getFilteredItems();
    if (e.key === "ArrowDown") {
      e.preventDefault();
      if (!isOpen) open();
      if (items.length > 0) {
        highlightedIdx = (highlightedIdx + 1) % items.length;
        renderMenu();
      }
    } else if (e.key === "ArrowUp") {
      e.preventDefault();
      if (!isOpen) open();
      if (items.length > 0) {
        highlightedIdx = (highlightedIdx - 1 + items.length) % items.length;
        renderMenu();
      }
    } else if (e.key === "Enter" && isOpen && highlightedIdx >= 0 && items[highlightedIdx]) {
      e.preventDefault();
      currentValue = items[highlightedIdx].value;
      input.value = currentValue;
      close();
      onChange?.(currentValue);
    } else if (e.key === "Escape" && isOpen) {
      e.preventDefault();
      e.stopPropagation();
      close();
    }
  });

  toggleBtn.addEventListener("mousedown", (e) => e.preventDefault());
  toggleBtn.addEventListener("click", (e) => {
    e.stopPropagation();
    if (isOpen) close();
    else {
      input.focus();
      open();
    }
  });

  return {
    getValue: () => currentValue,
    setValue: (v) => {
      currentValue = String(v ?? "");
      input.value = currentValue;
      if (isOpen) renderMenu();
    },
    setSuggestions: (next) => {
      currentSuggestions = Array.isArray(next) ? next : [];
      if (isOpen) renderMenu();
    },
    setDisabled: (flag) => {
      disabled = Boolean(flag);
      input.disabled = disabled;
      toggleBtn.disabled = disabled;
      if (disabled) close();
    },
    destroy: () => close()
  };
}
