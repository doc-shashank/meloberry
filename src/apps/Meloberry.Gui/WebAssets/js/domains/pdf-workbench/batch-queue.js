import { esc } from "../../core/rpc.js";

export function renderBatchTrayHtml({ batchQueue, batchApplying }) {
  const entries = Array.from(batchQueue.values());
  const topicOptions = [
    ["image", "Image"],
    ["table", "Table"],
    ["equation", "Equation"],
    ["relabel", "Relabel"],
    ["diagram-explore", "Diagram"],
    ["question-image", "Q-Image"]
  ];
  return `
    <div class="pdf-wb-batch-tray" id="wbBatchTray">
      <div class="pdf-wb-batch-chips">
        <strong style="font-size:12px;">Batch Queue (${entries.length}):</strong>
        ${entries.map((item) => `
          <span class="pdf-wb-batch-chip">
            <span>${esc(item.label)} (p.${item.pageNumber})</span>
            <select data-wb-batch-topic="${esc(item.figureId)}" aria-label="Spec type for ${esc(item.label)}">
              ${topicOptions.map(([val, lbl]) => `<option value="${val}" ${item.specTopic === val ? "selected" : ""}>${lbl}</option>`).join("")}
            </select>
            <button type="button" class="btn btn-xs btn-ghost" style="padding:0 4px;height:20px;" data-wb-batch-rm="${esc(item.figureId)}" title="Remove from queue">&times;</button>
          </span>
        `).join("")}
      </div>
      <div class="row gap-6">
        <button type="button" id="wbBatchClearBtn" class="btn btn-xs btn-ghost">Clear</button>
        <button type="button" id="wbBatchSendBtn" class="btn btn-xs btn-primary" ${batchApplying ? "disabled" : ""}>
          ${batchApplying ? "Adding..." : `Add ${entries.length} Item(s) to Session`}
        </button>
      </div>
    </div>
  `;
}
