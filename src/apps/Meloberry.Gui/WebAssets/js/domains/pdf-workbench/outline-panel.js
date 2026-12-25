import { esc } from "../../core/rpc.js";

export function renderOutlineNodeHtml(node, selectedOutlineKeys, depth = 0) {
  const key = `${node.title}::${node.startPage}-${node.endPage}`;
  const checked = selectedOutlineKeys.has(key);
  const counts = [];
  if (node.figureCount > 0) counts.push(`${node.figureCount} fig`);
  if (node.tableCount > 0) counts.push(`${node.tableCount} tbl`);
  if (node.equationCount > 0) counts.push(`${node.equationCount} eq`);
  return `
    <div class="pdf-wb-outline-item" style="margin-left:${Math.min(depth, 3) * 10}px;">
      <input type="checkbox" data-wb-outline-key="${esc(key)}" ${checked ? "checked" : ""} style="margin-top:2px;" />
      <div style="flex:1 1 auto;min-width:0;cursor:pointer;" data-wb-outline-jump="${node.startPage}">
        <div style="font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;" title="${esc(node.title)}">${esc(node.title)}</div>
        <div class="pdf-wb-outline-meta">
          <span>p. ${node.startPage}${node.endPage > node.startPage ? `–${node.endPage}` : ""}</span>
          ${counts.length > 0 ? `<span>&middot; ${counts.join(", ")}</span>` : ""}
        </div>
      </div>
    </div>
    ${(node.children || []).map((c) => renderOutlineNodeHtml(c, selectedOutlineKeys, depth + 1)).join("")}
  `;
}

export function renderOutlineRailHtml({ outlineState, selectedOutlineKeys, unpackOpts, unpacking }) {
  if (!outlineState || outlineState.loading) {
    return '<div class="muted" style="font-size:12px;">Loading document outline...</div>';
  }
  const nodes = outlineState.nodes || [];
  return `
    <div class="row-between">
      <strong style="font-size:12px;">Chapters &amp; Sections (${nodes.length})</strong>
      <div class="row gap-4">
        <button type="button" class="btn btn-xs btn-ghost" id="wbOutlineSelectAll">All</button>
        <button type="button" class="btn btn-xs btn-ghost" id="wbOutlineSelectNone">None</button>
      </div>
    </div>
    <div class="pdf-wb-outline-list" style="flex:1 1 auto;min-height:0;">
      ${nodes.length === 0
        ? '<div class="muted" style="font-size:11.5px;line-height:1.45;">No bookmarks or headings detected. You can still unpack the entire PDF below.</div>'
        : nodes.map((n) => renderOutlineNodeHtml(n, selectedOutlineKeys, 0)).join("")}
    </div>
    <div class="pdf-wb-unpack-panel">
      <strong style="font-size:11.5px;">Include in Study Draft</strong>
      <div class="row gap-8 wrap" style="font-size:11.5px;">
        <label class="check-label"><input type="checkbox" id="wbUnpackText" ${unpackOpts.includeText ? "checked" : ""} /> Text</label>
        <label class="check-label"><input type="checkbox" id="wbUnpackFigs" ${unpackOpts.includeFigures ? "checked" : ""} /> Figures</label>
        <label class="check-label"><input type="checkbox" id="wbUnpackTables" ${unpackOpts.includeTables ? "checked" : ""} /> Tables</label>
        <label class="check-label"><input type="checkbox" id="wbUnpackEqs" ${unpackOpts.includeEquations ? "checked" : ""} /> Equations</label>
      </div>
      <button type="button" id="wbBtnUnpackSelected" class="btn btn-xs btn-primary" ${unpacking ? "disabled" : ""}>
        ${unpacking ? "Unpacking..." : (selectedOutlineKeys.size > 0 ? `Unpack ${selectedOutlineKeys.size} Section(s) to Draft` : "Unpack Full PDF to Draft")}
      </button>
    </div>
  `;
}
