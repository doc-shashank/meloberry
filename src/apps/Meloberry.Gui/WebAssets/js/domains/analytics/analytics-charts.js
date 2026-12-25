import { esc } from "../../core/rpc.js";

export function formatDurationMs(ms) {
  const sec = Math.max(0, Math.round((Number(ms) || 0) / 1000));
  if (sec < 60) return `${sec}s`;
  const mins = Math.floor(sec / 60);
  const rem = sec % 60;
  return rem > 0 ? `${mins}m ${rem}s` : `${mins}m`;
}

export function formatShortDate(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return String(iso).slice(0, 10);
  return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

export function formatShortDateTime(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return String(iso).slice(0, 16);
  return `${d.toLocaleDateString(undefined, { month: "short", day: "numeric" })} ${d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}`;
}

export function buildForecastSvg(points) {
  const list = Array.isArray(points) ? points : [];
  if (list.length === 0) {
    return `<div class="an-panel-meta">No upcoming reviews scheduled yet.</div>`;
  }
  const w = 520;
  const h = 112;
  const padTop = 14;
  const padBottom = 22;
  const chartH = h - padTop - padBottom;
  const maxVal = Math.max(1, ...list.map((p) => Number(p.dueCount || 0)));
  const slotW = w / list.length;
  const barW = Math.max(10, slotW - 8);

  const bars = list.map((p, i) => {
    const val = Number(p.dueCount || 0);
    const barH = val > 0 ? Math.max(4, Math.round((val / maxVal) * chartH)) : 2;
    const x = Math.round(i * slotW + (slotW - barW) / 2);
    const y = padTop + (chartH - barH);
    const label = i === 0 ? "Today" : (i % 3 === 0 || i === list.length - 1 ? String(p.dateIso || "").slice(5) : "");
    return `
      <g>
        <title>${esc(p.dateIso)}: ${val} card(s) due</title>
        <rect class="${val > 0 ? "an-bar" : "an-bar-zero"}" x="${x}" y="${y}" width="${barW}" height="${barH}" rx="3" />
        ${val > 0 ? `<text class="an-axis-label" x="${x + barW / 2}" y="${Math.max(10, y - 3)}" text-anchor="middle">${val}</text>` : ""}
        ${label ? `<text class="an-axis-label" x="${x + barW / 2}" y="${h - 4}" text-anchor="middle">${esc(label)}</text>` : ""}
      </g>
    `;
  }).join("");

  return `
    <svg class="an-svg" viewBox="0 0 ${w} ${h}" role="img" aria-label="14-day review forecast bar chart">
      <line class="an-grid-line" x1="0" y1="${padTop + chartH}" x2="${w}" y2="${padTop + chartH}" />
      ${bars}
    </svg>
  `;
}

export function buildAccuracyTrendSvg(points) {
  const list = Array.isArray(points) ? points : [];
  if (list.length === 0) {
    return `<div class="an-panel-meta">Complete a study session to plot your accuracy trend.</div>`;
  }
  const w = 520;
  const h = 94;
  const padX = 24;
  const padTop = 10;
  const padBottom = 20;
  const plotW = w - padX * 2;
  const plotH = h - padTop - padBottom;

  const coords = list.map((p, i) => {
    const pct = Math.max(0, Math.min(100, Number(p.accuracyPercent || 0)));
    const x = list.length === 1 ? padX + plotW / 2 : padX + (i / (list.length - 1)) * plotW;
    const y = padTop + plotH - (pct / 100) * plotH;
    return { x: Math.round(x * 10) / 10, y: Math.round(y * 10) / 10, pct, p };
  });

  const polyline = coords.map((c) => `${c.x},${c.y}`).join(" ");
  const dots = coords.map((c) => `
    <g>
      <title>${esc(c.p.dateIso)}: ${c.pct.toFixed(1)}% (${c.p.passedCount}/${c.p.reviewCount} passed)</title>
      <circle class="an-trend-dot" cx="${c.x}" cy="${c.y}" r="3.5" />
    </g>
  `).join("");

  const firstLbl = String(list[0].dateIso || "").slice(5);
  const lastLbl = String(list[list.length - 1].dateIso || "").slice(5);

  return `
    <svg class="an-svg" viewBox="0 0 ${w} ${h}" role="img" aria-label="Historical review accuracy trend">
      <line class="an-grid-line" x1="${padX}" y1="${padTop}" x2="${w - padX}" y2="${padTop}" />
      <line class="an-grid-line" x1="${padX}" y1="${padTop + plotH / 2}" x2="${w - padX}" y2="${padTop + plotH / 2}" />
      <line class="an-grid-line" x1="${padX}" y1="${padTop + plotH}" x2="${w - padX}" y2="${padTop + plotH}" />
      <text class="an-axis-label" x="0" y="${padTop + 3}">100%</text>
      <text class="an-axis-label" x="4" y="${padTop + plotH / 2 + 3}">50%</text>
      <text class="an-axis-label" x="10" y="${padTop + plotH + 3}">0%</text>
      ${coords.length > 1 ? `<polyline class="an-trend-line" points="${polyline}" />` : ""}
      ${dots}
      <text class="an-axis-label" x="${padX}" y="${h - 4}" text-anchor="start">${esc(firstLbl)}</text>
      ${list.length > 1 ? `<text class="an-axis-label" x="${w - padX}" y="${h - 4}" text-anchor="end">${esc(lastLbl)}</text>` : ""}
    </svg>
  `;
}
