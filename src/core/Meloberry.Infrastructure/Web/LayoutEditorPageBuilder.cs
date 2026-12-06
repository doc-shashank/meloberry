using System.Net;
using System.Text.Json;
using Meloberry.Application.Abstractions;

namespace Meloberry.Infrastructure.Web;

/// <summary>
/// Generates the canvas-first, direct-manipulation Layout Editor served by <c>mby layout edit</c>
/// and Desktop Studio (<see cref="LayoutEditorTransportMode.HostBridge"/>).
/// Reuses <see cref="WebAppSharedStyles"/> so previewed cards match <c>mby build</c> 1:1.
/// </summary>
public sealed class LayoutEditorPageBuilder : ILayoutEditorPageBuilder
{
    public string BuildHtml(
        string initialComponent,
        HostMetadata toolMetadata,
        string? csrfToken = null,
        LayoutEditorTransportMode transportMode = LayoutEditorTransportMode.Http)
    {
        var encodedInitial = JsonSerializer.Serialize(initialComponent);
        var encodedCsrf = JsonSerializer.Serialize(csrfToken ?? string.Empty);
        var encodedTransport = JsonSerializer.Serialize(transportMode == LayoutEditorTransportMode.HostBridge ? "bridge" : "http");
        var encodedTitleVersion = WebUtility.HtmlEncode($"{toolMetadata.ExecutableName} v{toolMetadata.Version}");
        var titleBrandHtml = transportMode == LayoutEditorTransportMode.Http
            ? """<span class="ed-title">Meloberry Layout Editor</span>"""
            : string.Empty;

        return $$"""
<!DOCTYPE html>
<html lang="en" data-theme="berry">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <meta name="generator" content="{{WebUtility.HtmlEncode($"{toolMetadata.ProductName} ({toolMetadata.ExecutableName}) {toolMetadata.Version}")}}" />
  <link rel="icon" href="data:," />
  <title>Meloberry Component Layout Editor — {{encodedTitleVersion}}</title>
  <style>
{{WebAppSharedStyles.BuildEditorCss()}}
html, body { height: 100%; overflow: hidden; }
.ed-shell { display: flex; flex-direction: column; height: 100vh; overflow: hidden; }
.ed-topbar { flex-shrink: 0; display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; padding: 10px 18px; background: var(--surface); border-bottom: 1px solid var(--border); position: relative; z-index: 40; }
.ed-brand-group, .ed-top-controls, .ed-actions { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.ed-title { font-size: 15px; font-weight: 800; color: var(--accent); letter-spacing: -0.02em; margin-right: 4px; }
.ed-dirty-pill { padding: 3px 9px; border-radius: 999px; background: var(--callout-pearl-bg); color: var(--callout-pearl); border: 1px solid var(--border); font-size: 11px; font-weight: 700; }
.ed-inline-ctrl { display: flex; align-items: center; gap: 6px; font-size: 12px; font-weight: 700; color: var(--muted); }
.ed-seg-group { display: inline-flex; border: 1px solid var(--border); border-radius: 9px; overflow: hidden; background: var(--bg); }
.ed-seg-btn { padding: 5px 10px; border: none; background: transparent; color: var(--muted); font-size: 12px; font-weight: 600; cursor: pointer; white-space: nowrap; }
.ed-seg-btn.active { background: var(--accent); color: #ffffff; }
.ed-speed-range { width: 84px; accent-color: var(--accent); }
.ed-speed-num { width: 58px; padding: 4px 6px; border-radius: 8px; border: 1px solid var(--border); background: var(--bg); color: var(--text); font-size: 12px; font-weight: 700; text-align: right; }
.ed-mini-btn { padding: 5px 10px; border-radius: 8px; border: 1px solid var(--border); background: var(--bg); color: var(--text); font-size: 12px; font-weight: 600; cursor: pointer; }
.ed-mini-btn:hover { border-color: var(--accent); color: var(--accent); }
.ed-mini-btn.active { background: var(--accent-soft); border-color: var(--accent); color: var(--accent); }

/* Top-Strip Spec Dropdown */
.ed-spec-picker { position: relative; }
.ed-spec-picker-btn { display: inline-flex; align-items: center; gap: 8px; padding: 6px 12px; border-radius: 9px; border: 1.5px solid var(--border); background: var(--bg); color: var(--text); font-size: 12.5px; font-weight: 700; cursor: pointer; transition: border-color 140ms ease, background 140ms ease; }
.ed-spec-picker-btn:hover, .ed-spec-picker-btn[aria-expanded="true"] { border-color: var(--accent); background: var(--accent-soft); color: var(--accent); }
.ed-spec-picker-cat { font-size: 10.5px; font-weight: 800; text-transform: uppercase; letter-spacing: 0.04em; opacity: 0.72; }
.ed-spec-picker-menu { position: absolute; top: calc(100% + 6px); left: 0; width: 290px; max-height: min(72vh, 520px); display: flex; flex-direction: column; background: var(--surface); border: 1px solid var(--border); border-radius: 12px; box-shadow: 0 18px 42px rgba(15, 10, 20, 0.22); z-index: 80; overflow: hidden; }
.ed-spec-search-wrap { padding: 8px; border-bottom: 1px solid var(--border); background: var(--bg); }
.ed-spec-search { width: 100%; padding: 6px 10px; border-radius: 8px; border: 1px solid var(--border); background: var(--surface); color: var(--text); font-size: 12.5px; outline: none; }
.ed-spec-search:focus { border-color: var(--accent); }
.ed-spec-list { overflow-y: auto; padding: 6px; display: flex; flex-direction: column; gap: 8px; }
.ed-spec-group-lbl { font-size: 10px; font-weight: 800; letter-spacing: 0.06em; text-transform: uppercase; color: var(--muted); padding: 4px 8px 2px; }
.ed-spec-item { width: 100%; display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 7px 10px; border-radius: 8px; border: 1px solid transparent; background: transparent; color: var(--text); font-size: 12.5px; font-weight: 650; text-align: left; cursor: pointer; }
.ed-spec-item:hover, .ed-spec-item.focused { background: var(--bg); border-color: var(--border); }
.ed-spec-item.active { background: var(--accent); color: #ffffff; border-color: var(--accent); }
.ed-spec-dot { width: 7px; height: 7px; border-radius: 50%; background: var(--callout-pearl); flex-shrink: 0; }
.ed-spec-item.active .ed-spec-dot { background: #ffffff; }

/* Full-Bleed Canvas Stage */
.ed-stage { flex: 1; min-height: 0; display: flex; flex-direction: column; overflow: hidden; background: var(--bg); position: relative; }
.ed-stage-bar { flex-shrink: 0; display: flex; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap; padding: 8px 18px; border-bottom: 1px solid var(--border); background: var(--surface); font-size: 12px; }
.ed-stage-left, .ed-stage-right { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.ed-breadcrumb { font-weight: 700; color: var(--text); display: inline-flex; align-items: center; gap: 6px; }
.ed-breadcrumb-hint { font-weight: 500; color: var(--muted); font-size: 11.5px; }
.ed-status { font-size: 11.5px; color: var(--muted); }
.ed-status.ok { color: var(--ok); font-weight: 700; }
.ed-status.err { color: var(--bad); font-weight: 700; }
.ed-preview-scroll { flex: 1; min-height: 0; overflow: auto; padding: 28px 24px 56px; display: flex; flex-direction: column; align-items: center; position: relative; }
.ed-slide-demo-wrap { width: 100%; display: flex; justify-content: center; transition: transform var(--slide-ms) cubic-bezier(0.22, 1, 0.36, 1), opacity 160ms ease; }
.ed-slide-demo-wrap.is-sliding { transform: translateX(36px); opacity: 0.35; }
.ed-mcq-question-note { margin-top: 12px; padding-top: 12px; border-top: 1px dashed var(--border); font-size: 12px; color: var(--muted); }

/* Direct-Manipulation Hover & Selection Overlays */
.ed-mode-edit .mby-card, .ed-mode-edit .mby-flashcard-scene { cursor: pointer; }
.ed-zone-hover { outline: 2px dashed var(--select) !important; outline-offset: 2px; }
.ed-zone-selected { outline: 2.5px solid var(--accent) !important; outline-offset: 2px; }
.ed-frame-hover { box-shadow: 0 0 0 2px var(--select), inset 0 0 0 12px color-mix(in srgb, var(--select) 8%, transparent) !important; }
.ed-hover-tag { position: fixed; z-index: 65; pointer-events: none; padding: 3px 9px; border-radius: 6px; background: var(--accent); color: #ffffff; font-size: 11px; font-weight: 800; letter-spacing: 0.02em; box-shadow: 0 4px 12px rgba(15, 10, 20, 0.22); white-space: nowrap; }

/* Anchored Floating Popover Card */
.ed-popover { position: fixed; z-index: 75; width: 320px; max-width: calc(100vw - 24px); max-height: min(76vh, 540px); display: flex; flex-direction: column; background: var(--surface); border: 1px solid var(--border); border-radius: 14px; box-shadow: 0 20px 50px rgba(15, 10, 20, 0.26); overflow: hidden; }
.ed-pop-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 10px 14px; border-bottom: 1px solid var(--border); background: var(--bg); }
.ed-pop-title { font-size: 13px; font-weight: 800; color: var(--text); }
.ed-pop-close { width: 24px; height: 24px; border-radius: 6px; border: 1px solid var(--border); background: var(--surface); color: var(--muted); font-weight: 800; cursor: pointer; display: inline-flex; align-items: center; justify-content: center; }
.ed-pop-close:hover { border-color: var(--accent); color: var(--accent); }
.ed-pop-body { flex: 1; overflow-y: auto; padding: 12px 14px; display: flex; flex-direction: column; gap: 11px; }
.ed-pop-footer { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 9px 14px; border-top: 1px solid var(--border); background: var(--bg); }
.ed-pop-field { display: flex; flex-direction: column; gap: 6px; padding-bottom: 9px; border-bottom: 1px solid var(--border); }
.ed-pop-field:last-child { border-bottom: none; padding-bottom: 0; }
.ed-pop-field-top { display: flex; align-items: center; justify-content: space-between; gap: 6px; }
.ed-pop-label { font-size: 12px; font-weight: 700; color: var(--text); }
.ed-pop-val { font-family: ui-monospace, Consolas, monospace; font-size: 11px; color: var(--muted); }
.ed-slider-row { display: flex; align-items: center; gap: 7px; }
.ed-slider { flex: 1; accent-color: var(--accent); min-width: 0; }
.ed-num-input { width: 62px; padding: 4px 6px; border-radius: 7px; border: 1px solid var(--border); background: var(--bg); color: var(--text); font-size: 12px; font-weight: 700; text-align: right; }
.ed-unit { font-size: 11px; font-weight: 700; color: var(--muted); min-width: 18px; }
.ed-color-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
.ed-theme-pill { padding: 4px 9px; border-radius: 999px; border: 1.5px solid var(--border); background: var(--bg); color: var(--text); font-size: 11px; font-weight: 700; cursor: pointer; }
.ed-theme-pill.active { border-color: var(--accent); background: var(--accent-soft); color: var(--accent); }
.ed-swatch { width: 20px; height: 20px; border-radius: 50%; border: 1.5px solid var(--border); cursor: pointer; padding: 0; flex-shrink: 0; }
.ed-swatch.active { box-shadow: 0 0 0 2px var(--surface), 0 0 0 4px var(--accent); }
.ed-color-native { width: 28px; height: 24px; padding: 0; border: 1px solid var(--border); border-radius: 6px; background: transparent; cursor: pointer; }
.ed-color-hex { font-family: ui-monospace, Consolas, monospace; font-size: 11px; color: var(--muted); }
.mby-zoom-modal { background: rgba(0, 0, 0, 0.92); }
.mby-zoom-stage, .mby-zoom-stage:active { cursor: default; padding: 16px; }
.mby-zoom-img { transition: transform 140ms ease; }
  </style>
</head>
<body>
  <div class="ed-shell">
    <header class="ed-topbar">
      <div class="ed-brand-group">
        {{titleBrandHtml}}
        <div class="ed-spec-picker">
          <button id="specPickerBtn" type="button" class="ed-spec-picker-btn" aria-haspopup="listbox" aria-expanded="false">
            <span id="specPickerCat" class="ed-spec-picker-cat">Article</span>
            <span id="specPickerLabel">Text</span>
            <span aria-hidden="true">▾</span>
          </button>
          <div id="specPickerMenu" class="ed-spec-picker-menu hidden" role="listbox" aria-label="Select layout spec">
            <div class="ed-spec-search-wrap">
              <input id="specSearchInput" class="ed-spec-search" type="search" placeholder="Filter 19 specs..." autocomplete="off" />
            </div>
            <div id="specPickerList" class="ed-spec-list"></div>
          </div>
        </div>
        <span id="dirtyBadge" class="ed-dirty-pill hidden">Unsaved edits</span>
      </div>
      <div class="ed-top-controls">
        <div class="ed-inline-ctrl">
          <div id="modeSeg" class="ed-seg-group" role="group" aria-label="Editor interaction mode">
            <button type="button" class="ed-seg-btn active" data-mode="edit" title="Click elements on the card to edit styles (Alt+Click to interact)">Edit ✎</button>
            <button type="button" class="ed-seg-btn" data-mode="interact" title="Interact with card widgets normally">Interact ▶</button>
          </div>
        </div>
        <div class="ed-inline-ctrl">
          <span>Theme:</span>
          <div id="themeSeg" class="ed-seg-group" role="group" aria-label="Theme mode">
            <button type="button" class="ed-seg-btn" data-theme-val="berry">Berry</button>
            <button type="button" class="ed-seg-btn" data-theme-val="light">Light</button>
            <button type="button" class="ed-seg-btn" data-theme-val="dark">Dark</button>
            <button type="button" class="ed-seg-btn" data-theme-val="paper">Paper</button>
          </div>
        </div>
        <div class="ed-inline-ctrl">
          <span>Slide:</span>
          <input id="globalSlideRange" class="ed-speed-range" type="range" min="100" max="1200" step="1" value="380" aria-label="Slide transition duration slider" />
          <input id="globalSlideNum" class="ed-speed-num" type="number" min="100" max="1200" value="380" aria-label="Slide transition milliseconds" />
          <span id="globalSlideVal" class="ed-unit">ms</span>
          <button id="testSlideBtn" type="button" class="ed-mini-btn">Test Slide ↔</button>
        </div>
        <div class="ed-actions">
          <button id="resetCompBtn" type="button" class="mby-nav-btn">Reset Component</button>
          <button id="saveAllBtn" type="button" class="mby-nav-btn primary">Save Layout</button>
        </div>
      </div>
    </header>
    <main id="edStage" class="ed-stage ed-mode-edit">
      <div class="ed-stage-bar">
        <div class="ed-stage-left">
          <span id="stageBreadcrumb" class="ed-breadcrumb">Text</span>
          <span id="stageHint" class="ed-breadcrumb-hint">Hover &amp; click any element on the card to edit its style</span>
          <div id="imageScopeHost"></div>
        </div>
        <div class="ed-stage-right">
          <div id="stageQuickActions"></div>
          <span id="saveStatus" class="ed-status">Loaded persistent storage.</span>
        </div>
      </div>
      <div id="previewScroll" class="ed-preview-scroll">
        <div id="previewStage" class="ed-slide-demo-wrap"></div>
      </div>
    </main>
  </div>
  <div id="edHoverTag" class="ed-hover-tag hidden"></div>
  <div id="edPopover" class="ed-popover hidden" role="dialog" aria-label="Element style inspector">
    <div class="ed-pop-head">
      <span id="edPopTitle" class="ed-pop-title">Element</span>
      <button id="edPopClose" type="button" class="ed-pop-close" aria-label="Close popover">✕</button>
    </div>
    <div id="edPopBody" class="ed-pop-body"></div>
    <div class="ed-pop-footer">
      <span id="edPopScope" class="ed-pop-val"></span>
      <button id="edPopResetBtn" type="button" class="ed-mini-btn">Reset Element</button>
    </div>
  </div>
  <div id="editorZoomModal" class="mby-zoom-modal hidden" role="dialog" aria-modal="true" aria-label="Image zoom preview">
    <div class="mby-zoom-topbar">
      <span id="editorZoomTitle" class="mby-zoom-pill">Preview Zoom</span>
      <div class="mby-zoom-actions">
        <button id="edZoomInBtn" type="button" class="mby-zoom-btn">+</button>
        <button id="edZoomOutBtn" type="button" class="mby-zoom-btn">−</button>
        <button id="edZoomResetBtn" type="button" class="mby-zoom-btn">Reset</button>
        <button id="edZoomCloseBtn" type="button" class="mby-zoom-btn">Close</button>
      </div>
    </div>
    <div id="editorZoomStage" class="mby-zoom-stage"><img id="editorZoomImg" class="mby-zoom-img" alt="Zoomed preview diagram" /></div>
  </div>
  <script>
{{WebAppSharedStyles.BuildEditorCoreJs()}}
    const INITIAL_COMPONENT = {{encodedInitial}};
    const EDITOR_CSRF_TOKEN = {{encodedCsrf}};
    const TRANSPORT_MODE = {{encodedTransport}};
    let _bridgeSeq = 0;
    const _bridgePending = new Map();
    if (TRANSPORT_MODE === 'bridge') {
      window.addEventListener('message', async e => {
        if (e.source !== window.parent) return;
        const msg = e.data;
        if (!msg) return;
        if (msg.type === 'mby-layout-rpc-res' && typeof msg.id === 'number') {
          const entry = _bridgePending.get(msg.id);
          if (!entry) return;
          _bridgePending.delete(msg.id);
          clearTimeout(entry.timer);
          if (msg.error) entry.reject(new Error(msg.error));
          else entry.resolve(msg.result);
        } else if (msg.type === 'mby-layout-cmd' && msg.action === 'saveAndNotify' && typeof msg.id === 'number') {
          const res = await saveAllLayouts();
          window.parent.postMessage({ type: 'mby-layout-cmd-res', id: msg.id, ok: res.ok, error: res.error || null }, '*');
        }
      });
    }
    function callParentBridge(action, payload) {
      return new Promise((resolve, reject) => {
        const id = ++_bridgeSeq;
        const timer = setTimeout(() => {
          if (_bridgePending.delete(id)) reject(new Error('Layout bridge request timed out.'));
        }, 15000);
        _bridgePending.set(id, { resolve, reject, timer });
        window.parent.postMessage({ type: 'mby-layout-rpc', id, action, payload }, '*');
      });
    }
    const layoutApi = {
      async loadAll() {
        if (TRANSPORT_MODE === 'bridge') return await callParentBridge('loadAll', {});
        const res = await fetch('/api/layout');
        if (!res.ok) throw new Error('HTTP ' + res.status);
        return await res.json();
      },
      async saveAll(profiles) {
        if (TRANSPORT_MODE === 'bridge') return await callParentBridge('saveAll', { profiles });
        const res = await fetch('/api/layout', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-Mby-Editor-Token': EDITOR_CSRF_TOKEN },
          body: JSON.stringify({ profiles })
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) data._httpStatus = res.status;
        return data;
      },
      async resetTarget(targetType, keys) {
        if (TRANSPORT_MODE === 'bridge') return await callParentBridge('resetTarget', { targetType, keys });
        const res = await fetch('/api/layout/reset', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-Mby-Editor-Token': EDITOR_CSRF_TOKEN },
          body: JSON.stringify({ targetType, keys })
        });
        const data = await res.json().catch(() => ({}));
        if (!res.ok) data._httpStatus = res.status;
        return data;
      }
    };

    const COMPONENTS = [
      // Article Blocks (7)
      { id: 'text', group: 'article', label: 'Text', profile: 'text' },
      { id: 'image', group: 'article', label: 'Image', profile: 'image' },
      { id: 'callout', group: 'article', label: 'Callout', profile: 'callout' },
      { id: 'table', group: 'article', label: 'Table', profile: 'table' },
      { id: 'diagram-explore', group: 'article', label: 'Diagram Explore', profile: 'diagram-explore' },
      { id: 'reveal', group: 'article', label: 'Reveal', profile: 'reveal' },
      { id: 'link', group: 'article', label: 'Link', profile: 'link' },
      // Quiz Questions (12)
      { id: 'mcq', group: 'quiz', label: 'MCQ', profile: 'mcq' },
      { id: 'flashcard', group: 'quiz', label: 'Flashcard', profile: 'flashcard' },
      { id: 'fill-blank', group: 'quiz', label: 'Fill-Blank', profile: 'fill-blank' },
      { id: 'assertion-reason', group: 'quiz', label: 'Assertion-Reason', profile: 'assertion-reason' },
      { id: 'spot-error', group: 'quiz', label: 'Spot-Error', profile: 'spot-error' },
      { id: 'diff', group: 'quiz', label: 'Diff', profile: 'diff' },
      { id: 'mechanism', group: 'quiz', label: 'Mechanism', profile: 'mechanism' },
      { id: 'relabel', group: 'quiz', label: 'Relabel', profile: 'relabel' },
      { id: 'classify', group: 'quiz', label: 'Classify', profile: 'classify' },
      { id: 'match', group: 'quiz', label: 'Match', profile: 'match' },
      { id: 'numeric', group: 'quiz', label: 'Numeric', profile: 'numeric' },
      { id: 'case', group: 'quiz', label: 'Case', profile: 'case' }
    ];

    const QUICK_SWATCHES = ['#b8295b', '#2563eb', '#0f766e', '#b45309', '#7c3aed', '#dc2626', '#1f2937', '#ffffff'];

    const ZONE_DEFS = {
      'card-frame': { label: 'Card Frame', fields: [
        { key: 'cardMaxWidthPx', label: 'Max Width', unit: 'px' },
        { key: 'cardPaddingPx', label: 'Inner Padding', unit: 'px' },
        { key: 'cardBorderRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'cardBorderWidthPx', label: 'Border Width', unit: 'px' },
        { key: 'cardBgColor', label: 'Background Color', unit: '' },
        { key: 'cardBorderColor', label: 'Border Color', unit: '' },
        { key: 'cardShadow', label: 'Elevation Shadow', unit: '' },
        { key: 'contentAlign', label: 'Content Alignment', unit: '' },
        { key: 'blockSpacingPx', label: 'Block Spacing', unit: 'px' }
      ]},
      'type-tab': { label: 'Type Tab', fields: [
        { key: 'showTypeTab', label: 'Show Type Tab', unit: '' },
        { key: 'typeTabFontSizePx', label: 'Font Size', unit: 'px' },
        { key: 'typeTabTextColor', label: 'Text Color', unit: '' },
        { key: 'typeTabBgColor', label: 'Background Color', unit: '' }
      ]},
      'heading': { label: 'Heading / Prompt', fields: [
        { key: 'promptFontSizePx', label: 'Font Size', unit: 'px' },
        { key: 'promptFontFamily', label: 'Font Family', unit: '' },
        { key: 'promptFontWeight', label: 'Font Weight', unit: '' },
        { key: 'promptLineHeight', label: 'Line Height', unit: '' },
        { key: 'promptTextColor', label: 'Text Color', unit: '' }
      ]},
      'body-text': { label: 'Body Text', fields: [
        { key: 'bodyFontSizePx', label: 'Font Size', unit: 'px' },
        { key: 'bodyFontFamily', label: 'Font Family', unit: '' },
        { key: 'bodyLineHeight', label: 'Line Height', unit: '' },
        { key: 'bodyTextColor', label: 'Text Color', unit: '' },
        { key: 'blockSpacingPx', label: 'Block Spacing', unit: 'px' }
      ]},
      'inline-code': { label: 'Inline Code', fields: [
        { key: 'inlineCodeFontSizePct', label: 'Font Size', unit: '%' },
        { key: 'inlineCodeTextColor', label: 'Text Color', unit: '' },
        { key: 'inlineCodeBgColor', label: 'Background Color', unit: '' }
      ]},
      'code-block': { label: 'Code Block', fields: [
        { key: 'codeBlockFontSizePx', label: 'Font Size', unit: 'px' },
        { key: 'codeBlockPaddingPx', label: 'Padding', unit: 'px' },
        { key: 'codeBlockRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'codeBlockAccentColor', label: 'Accent Bar Color', unit: '' }
      ]},
      'blockquote': { label: 'Blockquote', fields: [
        { key: 'blockquoteBorderWidthPx', label: 'Accent Bar Width', unit: 'px' },
        { key: 'blockquoteAccentColor', label: 'Accent Color', unit: '' },
        { key: 'blockquoteBgColor', label: 'Background Color', unit: '' }
      ]},
      'media-figure': { label: 'Image & Figure', fields: [
        { key: 'imageMaxHeightPx', label: 'Image Max Height', unit: 'px' },
        { key: 'imageBorderRadiusPx', label: 'Image Radius', unit: 'px' },
        { key: 'figurePaddingPx', label: 'Figure Padding', unit: 'px' },
        { key: 'figureBorderRadiusPx', label: 'Figure Radius', unit: 'px' },
        { key: 'figureBgColor', label: 'Figure Background', unit: '' },
        { key: 'figcaptionFontSizePx', label: 'Caption Font Size', unit: 'px' },
        { key: 'figcaptionColor', label: 'Caption Color', unit: '' },
        { key: 'contentAlign', label: 'Media Alignment', unit: '' }
      ]},
      'callout-box': { label: 'Callout Box', fields: [
        { key: 'calloutPaddingPx', label: 'Padding', unit: 'px' },
        { key: 'calloutBorderRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'calloutAccentBarPx', label: 'Accent Bar Width', unit: 'px' },
        { key: 'calloutPearlColor', label: 'Pearl Accent', unit: '' },
        { key: 'calloutClinicalColor', label: 'Clinical Accent', unit: '' },
        { key: 'calloutWarningColor', label: 'Warning Accent', unit: '' },
        { key: 'bodyFontSizePx', label: 'Body Size', unit: 'px' }
      ]},
      'callout-header': { label: 'Callout Header', fields: [
        { key: 'calloutHeaderFontSizePx', label: 'Header Font Size', unit: 'px' },
        { key: 'calloutHeaderWeight', label: 'Header Weight', unit: '' },
        { key: 'calloutHeaderTransform', label: 'Header Casing', unit: '' },
        { key: 'calloutPearlColor', label: 'Pearl Accent', unit: '' },
        { key: 'calloutClinicalColor', label: 'Clinical Accent', unit: '' },
        { key: 'calloutWarningColor', label: 'Warning Accent', unit: '' }
      ]},
      'table-title': { label: 'Table Title', fields: [
        { key: 'tableTitleFontSizePx', label: 'Title Size', unit: 'px' },
        { key: 'tableTitleColor', label: 'Title Color', unit: '' },
        { key: 'tableBorderColor', label: 'Table Border', unit: '' }
      ]},
      'table-header': { label: 'Table Header', fields: [
        { key: 'tableHeaderBgColor', label: 'Header Background', unit: '' },
        { key: 'tableHeaderTextColor', label: 'Header Text', unit: '' },
        { key: 'tableCellPaddingPx', label: 'Cell Padding', unit: 'px' },
        { key: 'tableBorderColor', label: 'Border Color', unit: '' }
      ]},
      'table-hideable': { label: 'Hideable Column', fields: [
        { key: 'tableHideableBgColor', label: 'Header Background', unit: '' },
        { key: 'tableHideableTextColor', label: 'Header Text', unit: '' },
        { key: 'tableMaskBlurPx', label: 'Mask Blur Radius', unit: 'px' }
      ]},
      'table-cells': { label: 'Table Cells', fields: [
        { key: 'tableCellPaddingPx', label: 'Cell Padding', unit: 'px' },
        { key: 'tableZebraStriping', label: 'Zebra Striping', unit: '' },
        { key: 'tableBorderColor', label: 'Border Color', unit: '' },
        { key: 'tableMaskBlurPx', label: 'Mask Blur Radius', unit: 'px' },
        { key: 'bodyFontSizePx', label: 'Text Size', unit: 'px' }
      ]},
      'table-caption': { label: 'Table Caption & Footnote', fields: [
        { key: 'tableCaptionFontSizePx', label: 'Caption Size', unit: 'px' },
        { key: 'tableCaptionColor', label: 'Caption Color', unit: '' }
      ]},
      'diagram-title': { label: 'Diagram Title', fields: [
        { key: 'diagramTitleFontSizePx', label: 'Title Size', unit: 'px' },
        { key: 'diagramTitleColor', label: 'Title Color', unit: '' }
      ]},
      'hotspot-pin': { label: 'Hotspot Pin', fields: [
        { key: 'hotspotPinSizePx', label: 'Pin Size', unit: 'px' },
        { key: 'hotspotColor', label: 'Hotspot Color', unit: '' },
        { key: 'hotspotBorderRadiusPx', label: 'Corner Radius', unit: 'px' }
      ]},
      'diagram-card': { label: 'Diagram Info Card', fields: [
        { key: 'diagramCardPaddingPx', label: 'Card Padding', unit: 'px' },
        { key: 'diagramCardBorderColor', label: 'Border Color', unit: '' },
        { key: 'diagramCardTitleColor', label: 'Title Color', unit: '' },
        { key: 'bodyFontSizePx', label: 'Note Size', unit: 'px' }
      ]},
      'reveal-title': { label: 'Reveal Title', fields: [
        { key: 'revealTitleFontSizePx', label: 'Title Size', unit: 'px' },
        { key: 'revealTitleColor', label: 'Title Color', unit: '' }
      ]},
      'reveal-steps': { label: 'Reveal Steps', fields: [
        { key: 'revealStepGapPx', label: 'Step Gap', unit: 'px' },
        { key: 'revealStepPaddingPx', label: 'Step Padding', unit: 'px' },
        { key: 'revealStepRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'revealNextAccentColor', label: 'Next Step Accent', unit: '' },
        { key: 'revealLockedOpacityPct', label: 'Locked Opacity', unit: '%' }
      ]},
      'reveal-unlock': { label: 'Reveal Button', fields: [
        { key: 'revealUnlockBtnColor', label: 'Button Color', unit: '' },
        { key: 'revealUnlockBtnRadiusPx', label: 'Corner Radius', unit: 'px' }
      ]},
      'link-inline': { label: 'Inline Reference Link', fields: [
        { key: 'linkTextColor', label: 'Link Color', unit: '' },
        { key: 'linkUnderlineStyle', label: 'Underline Style', unit: '' }
      ]},
      'link-card': { label: 'Link Popover Card', fields: [
        { key: 'linkCardMaxWidthPx', label: 'Max Width', unit: 'px' },
        { key: 'linkCardPaddingPx', label: 'Padding', unit: 'px' },
        { key: 'linkCardRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'linkCardBgColor', label: 'Background', unit: '' },
        { key: 'linkTitleFontSizePx', label: 'Title Size', unit: 'px' },
        { key: 'linkBadgeColor', label: 'Badge Color', unit: '' },
        { key: 'linkExcerptMaxHeightPx', label: 'Excerpt Max Height', unit: 'px' }
      ]},
      'mcq-option': { label: 'Choice Options', fields: [
        { key: 'optionColumns', label: 'Grid Columns', unit: 'cols' },
        { key: 'optionGapPx', label: 'Option Gap', unit: 'px' },
        { key: 'optionPaddingPx', label: 'Option Padding', unit: 'px' },
        { key: 'optionBorderRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'optionSelectedColor', label: 'Selected Accent', unit: '' },
        { key: 'bodyFontSizePx', label: 'Option Text Size', unit: 'px' }
      ]},
      'ar-box': { label: 'Assertion / Reason Box', fields: [
        { key: 'arStackGapPx', label: 'Stack Gap', unit: 'px' },
        { key: 'arBoxPaddingPx', label: 'Box Padding', unit: 'px' },
        { key: 'arBoxRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'arLabelColor', label: 'Label Color', unit: '' }
      ]},
      'flashcard-face': { label: 'Flashcard Face', fields: [
        { key: 'flashcardMinHeightPx', label: 'Min Height', unit: 'px' },
        { key: 'defaultTextPosition', label: 'Text vs Image', unit: '' },
        { key: 'flipDurationMs', label: 'Flip Duration', unit: 'ms' },
        { key: 'cardMaxWidthPx', label: 'Max Width', unit: 'px' },
        { key: 'cardPaddingPx', label: 'Inner Padding', unit: 'px' }
      ]},
      'rating-row': { label: 'Rating Buttons', fields: [
        { key: 'rateBtnGapPx', label: 'Button Gap', unit: 'px' },
        { key: 'rateBtnRadiusPx', label: 'Corner Radius', unit: 'px' }
      ]},
      'side-label': { label: 'Front / Back Label', fields: [
        { key: 'showSideLabel', label: 'Show Side Label', unit: '' },
        { key: 'sideLabelColor', label: 'Label Color', unit: '' }
      ]},
      'blank-input': { label: 'Blank Input Field', fields: [
        { key: 'blankInputMinWidthPx', label: 'Min Width', unit: 'px' },
        { key: 'blankInputMaxWidthPx', label: 'Max Width', unit: 'px' },
        { key: 'blankInputRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'blankInputBgColor', label: 'Background', unit: '' },
        { key: 'blankInputBorderColor', label: 'Border Color', unit: '' }
      ]},
      'error-chip': { label: 'Error Candidate Chip', fields: [
        { key: 'errorChipRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'errorChipPaddingX', label: 'Horizontal Padding', unit: 'px' },
        { key: 'errorChipBorderColor', label: 'Border Color', unit: '' },
        { key: 'errorChipSelectedColor', label: 'Selected Accent', unit: '' }
      ]},
      'diff-header': { label: 'Diff Table Header', fields: [
        { key: 'diffHeaderBgColor', label: 'Header Background', unit: '' },
        { key: 'diffHeaderTextColor', label: 'Header Text', unit: '' },
        { key: 'diffCellPaddingPx', label: 'Cell Padding', unit: 'px' }
      ]},
      'diff-cells': { label: 'Diff Table Cells', fields: [
        { key: 'diffCellPaddingPx', label: 'Cell Padding', unit: 'px' },
        { key: 'diffCellRadiusPx', label: 'Cell Button Radius', unit: 'px' },
        { key: 'tableZebraStriping', label: 'Zebra Striping', unit: '' },
        { key: 'bodyFontSizePx', label: 'Cell Text Size', unit: 'px' }
      ]},
      'diff-bank': { label: 'Diff Word Bank', fields: [
        { key: 'diffBankChipSizePx', label: 'Chip Font Size', unit: 'px' },
        { key: 'diffBankChipRadiusPx', label: 'Chip Radius', unit: 'px' },
        { key: 'diffBankGapPx', label: 'Chip Gap', unit: 'px' }
      ]},
      'mech-bank': { label: 'Available Steps Bank', fields: [
        { key: 'mechZonePaddingPx', label: 'Zone Padding', unit: 'px' },
        { key: 'mechChipFontSizePx', label: 'Chip Font Size', unit: 'px' },
        { key: 'mechChipRadiusPx', label: 'Chip Radius', unit: 'px' }
      ]},
      'mech-seq': { label: 'Sequence Slots', fields: [
        { key: 'mechSlotGapPx', label: 'Slot Gap', unit: 'px' },
        { key: 'mechZonePaddingPx', label: 'Zone Padding', unit: 'px' },
        { key: 'mechSlotPaddingPx', label: 'Slot Padding', unit: 'px' },
        { key: 'mechSlotRadiusPx', label: 'Slot Radius', unit: 'px' }
      ]},
      'mech-badge': { label: 'Step Number Badge', fields: [
        { key: 'mechBadgeBgColor', label: 'Badge Background', unit: '' },
        { key: 'mechBadgeTextColor', label: 'Badge Text', unit: '' }
      ]},
      'relabel-mask': { label: 'Occlusion Mask Box', fields: [
        { key: 'maskBoxRadiusPx', label: 'Mask Radius', unit: 'px' },
        { key: 'maskSolidColor', label: 'Solid Mask Color', unit: '' },
        { key: 'maskBadgeSizePx', label: 'Badge Size', unit: 'px' },
        { key: 'maskBlurStrengthPx', label: 'Blur Strength', unit: 'px' }
      ]},
      'relabel-bank': { label: 'Relabel Label Bank', fields: [
        { key: 'relabelChipRadiusPx', label: 'Chip Radius', unit: 'px' },
        { key: 'bodyFontSizePx', label: 'Label Text Size', unit: 'px' }
      ]},
      'classify-buckets': { label: 'Classification Buckets', fields: [
        { key: 'bucketColumns', label: 'Bucket Columns', unit: 'cols' },
        { key: 'bucketGapPx', label: 'Bucket Gap', unit: 'px' },
        { key: 'bucketMinHeightPx', label: 'Min Height', unit: 'px' },
        { key: 'bucketRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'bucketTitleColor', label: 'Title Color', unit: '' },
        { key: 'bucketBgColor', label: 'Bucket Background', unit: '' }
      ]},
      'classify-chip': { label: 'Classification Chip', fields: [
        { key: 'classifyChipRadiusPx', label: 'Chip Radius', unit: 'px' },
        { key: 'classifyChipBgColor', label: 'Chip Background', unit: '' }
      ]},
      'match-rows': { label: 'Matching Rows', fields: [
        { key: 'matchGapPx', label: 'Row Gap', unit: 'px' },
        { key: 'matchColumnRatio', label: 'Column Ratio', unit: '' },
        { key: 'matchCellRadiusPx', label: 'Cell Radius', unit: 'px' },
        { key: 'matchLeftBgColor', label: 'Left Cell Bg', unit: '' },
        { key: 'matchSlotBorderStyle', label: 'Slot Border Style', unit: '' }
      ]},
      'match-bank': { label: 'Match Option Bank', fields: [
        { key: 'matchChipRadiusPx', label: 'Chip Radius', unit: 'px' }
      ]},
      'numeric-input': { label: 'Numeric Input', fields: [
        { key: 'numericInputWidthPx', label: 'Input Width', unit: 'px' },
        { key: 'numericInputFontSizePx', label: 'Font Size', unit: 'px' },
        { key: 'numericInputRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'numericInputAlign', label: 'Text Align', unit: '' }
      ]},
      'numeric-unit': { label: 'Numeric Unit Badge', fields: [
        { key: 'numericUnitBgColor', label: 'Background', unit: '' },
        { key: 'numericUnitTextColor', label: 'Text Color', unit: '' }
      ]},
      'case-stem': { label: 'Case Vignette Stem', fields: [
        { key: 'caseLayoutMode', label: 'Layout Mode', unit: '' },
        { key: 'caseSplitGapPx', label: 'Split Gap', unit: 'px' },
        { key: 'caseStemMaxHeightPx', label: 'Max Height', unit: 'px' },
        { key: 'caseStemPaddingPx', label: 'Stem Padding', unit: 'px' },
        { key: 'caseStemRadiusPx', label: 'Corner Radius', unit: 'px' },
        { key: 'caseStemBgColor', label: 'Background', unit: '' },
        { key: 'caseBadgeColor', label: 'Badge Color', unit: '' }
      ]},
      'case-tabs': { label: 'Case Part Tabs', fields: [
        { key: 'caseTabRadiusPx', label: 'Tab Radius', unit: 'px' },
        { key: 'caseTabActiveColor', label: 'Active Tab Accent', unit: '' }
      ]},
      'action-bar': { label: 'Action Bar & Check Button', fields: [
        { key: 'actionBtnRadiusPx', label: 'Button Radius', unit: 'px' },
        { key: 'checkBtnBgColor', label: 'Check Button Color', unit: '' }
      ]},
      'explanation-box': { label: 'Explanation Box', fields: [
        { key: 'explanationFontSizePx', label: 'Font Size', unit: 'px' },
        { key: 'explanationAccentColor', label: 'Accent Color', unit: '' }
      ]}
    };

    const SAMPLE_DIAGRAM_SVG = 'data:image/svg+xml;utf8,' + encodeURIComponent(
      '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 640 260"><rect width="640" height="260" rx="18" fill="#fce8ef"/>' +
      '<rect x="34" y="65" width="160" height="130" rx="14" fill="#ffffff" stroke="#b8295b" stroke-width="3"/>' +
      '<text x="114" y="122" font-family="Segoe UI,sans-serif" font-size="18" font-weight="700" fill="#1f1722" text-anchor="middle">Domain</text>' +
      '<text x="114" y="148" font-family="Segoe UI,sans-serif" font-size="13" fill="#6c5b70" text-anchor="middle">LayoutBounds</text>' +
      '<path d="M194 130 H238" stroke="#b8295b" stroke-width="4"/><polygon points="234,122 250,130 234,138" fill="#b8295b"/>' +
      '<rect x="250" y="65" width="150" height="130" rx="14" fill="#b8295b"/>' +
      '<text x="325" y="122" font-family="Segoe UI,sans-serif" font-size="18" font-weight="700" fill="#ffffff" text-anchor="middle">mby CLI</text>' +
      '<text x="325" y="148" font-family="Segoe UI,sans-serif" font-size="13" fill="#fce8ef" text-anchor="middle">Layout Editor</text>' +
      '<path d="M400 130 H444" stroke="#b8295b" stroke-width="4"/><polygon points="440,122 456,130 440,138" fill="#b8295b"/>' +
      '<rect x="456" y="65" width="150" height="130" rx="14" fill="#ffffff" stroke="#b8295b" stroke-width="3"/>' +
      '<text x="531" y="122" font-family="Segoe UI,sans-serif" font-size="18" font-weight="700" fill="#1f1722" text-anchor="middle">WebApp</text>' +
      '<text x="531" y="148" font-family="Segoe UI,sans-serif" font-size="13" fill="#6c5b70" text-anchor="middle">Sliding HTML</text></svg>');

    let activeComponentId = COMPONENTS.some(c => c.id === INITIAL_COMPONENT) ? INITIAL_COMPONENT : 'text';
    let editorMode = 'edit';
    let imageScope = 'all', showPreviewExplanation = false;
    let previewMcqSelected = new Set([1]), previewMcqChecked = false, previewFcFlipped = false, previewFcRating = 'known';
    let previewArSelected = 1, previewSpotIdx = 0, previewSpotNoError = false, previewTableHidden = true;
    let previewMechOrder = ['Step 1: Stimulus binds receptor', 'Step 2: Second messenger cascade'], previewRelabelRevealed = new Set();
    let previewDiagramIdx = 0, previewRevealUnlocked = 1, previewClassifyBucket = 0, previewMatchSelected = 0, previewCasePart = 0;
    let triggerPreviewFlashcardFlip = () => {}, cancelPreviewFlashcardFlip = () => {}, previewRenderToken = 0;
    let testSlideTimer = null, isDirty = false, isBusy = false, zoomScale = 1;
    let activeZoneId = null, activeZoneEl = null, hoveredZoneEl = null, pickerFocusIdx = -1;
    let allProfileKeys = ['article', 'mcq', 'flashcard'];
    const specsByProfile = {};
    const valuesByProfile = {};
    const savedValuesByProfile = {};

    const $ = id => document.getElementById(id);
    const edStageEl = $('edStage'), previewStageEl = $('previewStage'), previewScrollEl = $('previewScroll');
    const specPickerBtn = $('specPickerBtn'), specPickerCat = $('specPickerCat'), specPickerLabel = $('specPickerLabel');
    const specPickerMenu = $('specPickerMenu'), specSearchInput = $('specSearchInput'), specPickerList = $('specPickerList');
    const stageBreadcrumbEl = $('stageBreadcrumb'), stageHintEl = $('stageHint'), imageScopeHostEl = $('imageScopeHost'), stageQuickActionsEl = $('stageQuickActions');
    const saveStatusEl = $('saveStatus'), dirtyBadgeEl = $('dirtyBadge'), globalSlideRange = $('globalSlideRange'), globalSlideNum = $('globalSlideNum'), globalSlideVal = $('globalSlideVal');
    const saveAllBtn = $('saveAllBtn'), resetCompBtn = $('resetCompBtn');
    const hoverTagEl = $('edHoverTag'), popEl = $('edPopover'), popTitleEl = $('edPopTitle'), popBodyEl = $('edPopBody'), popScopeEl = $('edPopScope'), popCloseBtn = $('edPopClose'), popResetBtn = $('edPopResetBtn');
    const zoomModal = $('editorZoomModal'), zoomImg = $('editorZoomImg'), zoomTitle = $('editorZoomTitle');

    function openEditorZoomLightbox(src, alt) {
      zoomImg.src = src; zoomImg.alt = alt || 'Preview diagram';
      zoomTitle.textContent = alt || 'Preview Zoom';
      zoomScale = 1; zoomImg.style.transform = 'scale(1)';
      zoomModal.classList.remove('hidden');
    }
    function closeEditorZoomLightbox() { zoomModal.classList.add('hidden'); }
    $('edZoomInBtn').addEventListener('click', () => { zoomScale = Math.min(4, zoomScale + 0.5); zoomImg.style.transform = 'scale(' + zoomScale + ')'; });
    $('edZoomOutBtn').addEventListener('click', () => { zoomScale = Math.max(1, zoomScale - 0.5); zoomImg.style.transform = 'scale(' + zoomScale + ')'; });
    $('edZoomResetBtn').addEventListener('click', () => { zoomScale = 1; zoomImg.style.transform = 'scale(1)'; });
    $('edZoomCloseBtn').addEventListener('click', closeEditorZoomLightbox);
    zoomModal.addEventListener('click', e => { if (e.target === zoomModal || e.target === $('editorZoomStage')) closeEditorZoomLightbox(); });

    if (TRANSPORT_MODE === 'http') {
      window.addEventListener('beforeunload', e => { if (isDirty) { e.preventDefault(); e.returnValue = ''; } });
    }

    function isGlobalProp(k) { return k === 'themeMode' || k === 'slideTransitionMs'; }
    function hasProfileChanges(p) {
      const keys = new Set([...Object.keys(valuesByProfile[p] || {}), ...Object.keys(savedValuesByProfile[p] || {})]);
      return Array.from(keys).some(k => !isGlobalProp(k) && String(valuesByProfile[p]?.[k] ?? '') !== String(savedValuesByProfile[p]?.[k] ?? ''));
    }
    function hasProfileNonDefault(p) {
      const specs = specsByProfile[p] || {};
      return Object.keys(specs).some(k => !isGlobalProp(k) && String(valuesByProfile[p]?.[k] ?? specs[k].defaultValue) !== String(specs[k].defaultValue));
    }
    function hasUnsavedChanges() {
      return allProfileKeys.some(p => {
        const keys = new Set([...Object.keys(valuesByProfile[p] || {}), ...Object.keys(savedValuesByProfile[p] || {})]);
        return Array.from(keys).some(k => String(valuesByProfile[p]?.[k] ?? '') !== String(savedValuesByProfile[p]?.[k] ?? ''));
      });
    }
    function syncDirtyState() {
      isDirty = hasUnsavedChanges();
      dirtyBadgeEl.classList.toggle('hidden', !isDirty);
      if (TRANSPORT_MODE === 'bridge') {
        try { window.parent.postMessage({ type: 'mby-layout-dirty', dirty: isDirty }, '*'); } catch {}
      }
    }
    const setStatus = (text, cls) => { saveStatusEl.textContent = text; saveStatusEl.className = 'ed-status' + (cls ? ' ' + cls : ''); };
    const setBusy = flag => { isBusy = flag; saveAllBtn.disabled = flag; resetCompBtn.disabled = flag; };
    const getActiveComponent = () => COMPONENTS.find(c => c.id === activeComponentId) || COMPONENTS[0];
    const resolveTargetProfiles = comp => comp.id === 'image' ? (imageScope === 'all' ? ['article', 'mcq', 'flashcard'] : [imageScope]) : [comp.profile];
    const getFieldValue = (comp, key) => valuesByProfile[resolveTargetProfiles(comp)[0]]?.[key];
    function setFieldValue(comp, key, val) {
      resolveTargetProfiles(comp).forEach(p => { if (specsByProfile[p]?.[key]) valuesByProfile[p][key] = val; });
      syncDirtyState();
    }
    function resolveDeckGlobalValue(prop, fallback) {
      let firstPresent = null;
      for (const target of ['mcq', 'article', 'flashcard']) {
        const v = valuesByProfile[target]?.[prop];
        if (v === undefined || v === null || String(v).trim() === '') continue;
        const s = String(v);
        if (firstPresent === null) firstPresent = s;
        if (s.toLowerCase() !== fallback.toLowerCase()) return s;
      }
      return firstPresent ?? fallback;
    }
    function syncGlobalControlsUi() {
      const theme = resolveDeckGlobalValue('themeMode', 'berry'), slideMs = resolveDeckGlobalValue('slideTransitionMs', '380');
      document.documentElement.setAttribute('data-theme', theme);
      document.querySelectorAll('#themeSeg button').forEach(b => b.classList.toggle('active', b.dataset.themeVal === theme));
      globalSlideRange.value = slideMs; globalSlideNum.value = slideMs; globalSlideVal.textContent = 'ms';
      document.documentElement.style.setProperty('--slide-ms', slideMs + 'ms');
    }
    function makeSegButtons(items, isActive, onClick) {
      const seg = mk('div', 'ed-seg-group');
      items.forEach(([val, label, styleObj]) => {
        const b = mk('button', 'ed-seg-btn' + (isActive(val) ? ' active' : ''), label);
        b.type = 'button';
        if (styleObj) Object.assign(b.style, styleObj);
        b.addEventListener('click', () => onClick(val, b, seg));
        seg.appendChild(b);
      });
      return seg;
    }

    // Spec Picker Dropdown
    function updateSpecPickerButton() {
      const comp = getActiveComponent();
      specPickerCat.textContent = comp.group === 'article' ? 'Article' : 'Quiz';
      specPickerLabel.textContent = comp.label;
    }
    function renderSpecPickerList() {
      const q = (specSearchInput.value || '').trim().toLowerCase();
      specPickerList.innerHTML = '';
      const groups = [
        { key: 'article', title: 'Article Blocks (7)' },
        { key: 'quiz', title: 'Quiz Questions (12)' }
      ];
      const renderedBtns = [];
      groups.forEach(grp => {
        const items = COMPONENTS.filter(c => c.group === grp.key && (!q || c.label.toLowerCase().includes(q) || c.id.toLowerCase().includes(q)));
        if (items.length === 0) return;
        specPickerList.appendChild(mk('div', 'ed-spec-group-lbl', grp.title));
        items.forEach(comp => {
          const isActive = comp.id === activeComponentId;
          const btn = mk('button', 'ed-spec-item' + (isActive ? ' active' : ''));
          btn.type = 'button';
          btn.setAttribute('role', 'option');
          btn.setAttribute('aria-selected', String(isActive));
          btn.dataset.compId = comp.id;
          btn.appendChild(mk('span', null, comp.label));
          if (hasProfileChanges(comp.profile) || hasProfileNonDefault(comp.profile)) {
            btn.appendChild(mk('span', 'ed-spec-dot'));
          }
          btn.addEventListener('click', () => {
            selectComponent(comp.id);
            closeSpecPicker();
          });
          specPickerList.appendChild(btn);
          renderedBtns.push(btn);
        });
      });
      if (renderedBtns.length === 0) {
        specPickerList.appendChild(mk('div', 'ed-spec-group-lbl', 'No matching specs'));
      }
      pickerFocusIdx = -1;
    }
    function openSpecPicker() {
      renderSpecPickerList();
      specPickerMenu.classList.remove('hidden');
      specPickerBtn.setAttribute('aria-expanded', 'true');
      specSearchInput.focus();
      specSearchInput.select();
    }
    function closeSpecPicker() {
      specPickerMenu.classList.add('hidden');
      specPickerBtn.setAttribute('aria-expanded', 'false');
    }
    specPickerBtn.addEventListener('click', e => {
      e.stopPropagation();
      if (specPickerMenu.classList.contains('hidden')) openSpecPicker(); else closeSpecPicker();
    });
    specSearchInput.addEventListener('input', renderSpecPickerList);
    specSearchInput.addEventListener('keydown', e => {
      const items = Array.from(specPickerList.querySelectorAll('.ed-spec-item'));
      if (e.key === 'ArrowDown' && items.length) {
        e.preventDefault();
        pickerFocusIdx = (pickerFocusIdx + 1) % items.length;
        items.forEach((el, i) => el.classList.toggle('focused', i === pickerFocusIdx));
        items[pickerFocusIdx].scrollIntoView({ block: 'nearest' });
      } else if (e.key === 'ArrowUp' && items.length) {
        e.preventDefault();
        pickerFocusIdx = (pickerFocusIdx - 1 + items.length) % items.length;
        items.forEach((el, i) => el.classList.toggle('focused', i === pickerFocusIdx));
        items[pickerFocusIdx].scrollIntoView({ block: 'nearest' });
      } else if (e.key === 'Enter' && items.length) {
        e.preventDefault();
        const target = items[Math.max(0, pickerFocusIdx)];
        if (target?.dataset.compId) { selectComponent(target.dataset.compId); closeSpecPicker(); }
      } else if (e.key === 'Escape') {
        e.preventDefault();
        closeSpecPicker();
      }
    });

    function selectComponent(id) {
      activeComponentId = id;
      closePopover();
      updateSpecPickerButton();
      renderPreview();
    }

    // Mode Toggle
    document.querySelectorAll('#modeSeg button').forEach(btn => btn.addEventListener('click', () => {
      editorMode = btn.dataset.mode || 'edit';
      document.querySelectorAll('#modeSeg button').forEach(b => b.classList.toggle('active', b.dataset.mode === editorMode));
      edStageEl.classList.toggle('ed-mode-edit', editorMode === 'edit');
      stageHintEl.textContent = editorMode === 'edit'
        ? 'Hover & click any element on the card to edit its style (Alt+Click to interact)'
        : 'Interact mode — click widgets normally to test behavior';
      if (editorMode !== 'edit') { clearHoverVisual(); closePopover(); }
    }));

    // Popover & Direct-Manipulation Hit-Testing
    function clearHoverVisual() {
      if (hoveredZoneEl) {
        hoveredZoneEl.classList.remove('ed-zone-hover', 'ed-frame-hover');
        hoveredZoneEl = null;
      }
      hoverTagEl.classList.add('hidden');
    }
    function closePopover() {
      popEl.classList.add('hidden');
      if (activeZoneEl) { activeZoneEl.classList.remove('ed-zone-selected'); activeZoneEl = null; }
      activeZoneId = null;
      updateBreadcrumb();
    }
    popCloseBtn.addEventListener('click', closePopover);

    function updateBreadcrumb() {
      const comp = getActiveComponent();
      const zoneDef = activeZoneId ? ZONE_DEFS[activeZoneId] : null;
      stageBreadcrumbEl.textContent = zoneDef ? (comp.label + ' › ' + zoneDef.label) : comp.label;
    }

    function resolveZoneFromPoint(target, clientX, clientY) {
      if (!target || !previewStageEl.contains(target)) return null;
      const cardEl = target.closest('.mby-card, .mby-flashcard-scene');
      if (!cardEl) return null;
      // Check outer 14px perimeter ring of card first for easy Card Frame selection
      const rect = cardEl.getBoundingClientRect();
      const nearEdge = (clientX - rect.left <= 14) || (rect.right - clientX <= 14) || (clientY - rect.top <= 14) || (rect.bottom - clientY <= 14);
      if (nearEdge) return { zoneId: 'card-frame', el: cardEl, isFrame: true };
      const zoned = target.closest('[data-edit-zone]');
      if (zoned && cardEl.contains(zoned)) {
        return { zoneId: zoned.dataset.editZone, el: zoned, isFrame: zoned.dataset.editZone === 'card-frame' };
      }
      return { zoneId: 'card-frame', el: cardEl, isFrame: true };
    }

    function getZoneFieldsForActiveComp(zoneId) {
      const def = ZONE_DEFS[zoneId];
      if (!def) return [];
      const comp = getActiveComponent();
      const primaryProfile = resolveTargetProfiles(comp)[0];
      const specs = specsByProfile[primaryProfile] || {};
      let fields = def.fields.filter(f => !!specs[f.key]);
      if (comp.id === 'image' && imageScope === 'all') {
        fields = fields.filter(f => f.key === 'imageMaxHeightPx');
      }
      return fields;
    }

    function positionPopover(anchorRect) {
      popEl.classList.remove('hidden');
      const pw = popEl.offsetWidth || 320;
      const ph = Math.min(popEl.offsetHeight || 360, window.innerHeight - 24);
      const margin = 12;
      let left = anchorRect.right + margin;
      if (left + pw > window.innerWidth - margin) left = anchorRect.left - pw - margin;
      if (left < margin) left = Math.max(margin, Math.min(anchorRect.left, window.innerWidth - pw - margin));
      let top = anchorRect.top;
      if (top + ph > window.innerHeight - margin) top = window.innerHeight - ph - margin;
      if (top < 64) top = 64;
      popEl.style.left = Math.round(left) + 'px';
      popEl.style.top = Math.round(top) + 'px';
    }

    function openZonePopover(zoneId, el) {
      const fields = getZoneFieldsForActiveComp(zoneId);
      if (fields.length === 0) return;
      if (activeZoneEl) activeZoneEl.classList.remove('ed-zone-selected');
      activeZoneId = zoneId;
      activeZoneEl = el;
      activeZoneEl.classList.add('ed-zone-selected');
      updateBreadcrumb();
      renderPopoverFields(zoneId, fields);
      positionPopover(el.getBoundingClientRect());
    }

    function renderPopoverFields(zoneId, fields) {
      const comp = getActiveComponent();
      const targets = resolveTargetProfiles(comp);
      const primaryProfile = targets[0];
      const def = ZONE_DEFS[zoneId] || { label: zoneId };
      popTitleEl.textContent = def.label;
      popScopeEl.textContent = comp.id === 'image' ? ('scope: ' + imageScope) : ('profile: ' + primaryProfile);
      popBodyEl.innerHTML = '';

      fields.forEach(field => {
        const spec = specsByProfile[primaryProfile]?.[field.key];
        if (!spec) return;
        const currentVal = String(getFieldValue(comp, field.key) ?? spec.defaultValue);
        const valReadout = mk('span', 'ed-pop-val', currentVal + (field.unit ? ' ' + field.unit : ''));
        const row = mk('div', 'ed-pop-field', null, [
          mk('div', 'ed-pop-field-top', null, [mk('span', 'ed-pop-label', field.label), valReadout])
        ]);

        const applyChange = newVal => {
          setFieldValue(comp, field.key, newVal);
          valReadout.textContent = newVal + (field.unit ? ' ' + field.unit : '');
          applyLivePreviewVars();
          if (field.key === 'defaultTextPosition' || field.key === 'flipDurationMs') rerenderPreviewPreservingZone();
        };

        if (spec.valueType === 'boolean') {
          const boolOpts = field.key === 'tableZebraStriping' ? [['true', 'On'], ['false', 'Off']] : [['true', 'Show'], ['false', 'Hide']];
          row.appendChild(makeSegButtons(boolOpts, v => currentVal === v, (v, b, seg) => {
            seg.querySelectorAll('button').forEach(x => x.classList.remove('active'));
            b.classList.add('active');
            applyChange(v);
          }));
        } else if (spec.valueType === 'color') {
          const colorRow = mk('div', 'ed-color-row');
          const hexInput = mk('input', 'ed-color-native');
          hexInput.type = 'color';
          hexInput.value = currentVal.startsWith('#') ? currentVal : '#b8295b';
          const themePill = mk('button', 'ed-theme-pill' + (currentVal === 'theme' ? ' active' : ''), 'Theme');
          themePill.type = 'button';
          const swatchBtns = [];
          const syncColorUi = val => {
            themePill.classList.toggle('active', val === 'theme');
            swatchBtns.forEach(sb => sb.classList.toggle('active', sb.dataset.hex === val));
            if (val.startsWith('#')) hexInput.value = val;
            applyChange(val);
          };
          themePill.addEventListener('click', () => syncColorUi('theme'));
          colorRow.appendChild(themePill);
          QUICK_SWATCHES.forEach(hex => {
            const sb = mk('button', 'ed-swatch' + (currentVal === hex ? ' active' : ''));
            sb.type = 'button';
            sb.dataset.hex = hex;
            sb.title = hex;
            sb.style.background = hex;
            sb.addEventListener('click', () => syncColorUi(hex));
            swatchBtns.push(sb);
            colorRow.appendChild(sb);
          });
          hexInput.addEventListener('input', () => syncColorUi(hexInput.value.toLowerCase()));
          colorRow.appendChild(hexInput);
          row.appendChild(colorRow);
        } else if (spec.valueType === 'enum') {
          const opts = (spec.allowedBounds || '').split('|').map(s => s.trim()).filter(Boolean).map(v => {
            const st = (field.key === 'promptFontFamily' || field.key === 'bodyFontFamily') && MBY_FONT_STACKS[v]
              ? { fontFamily: MBY_FONT_STACKS[v] } : null;
            return [v, v, st];
          });
          row.appendChild(makeSegButtons(opts, v => currentVal === v, (v, b, seg) => {
            seg.querySelectorAll('button').forEach(x => x.classList.remove('active'));
            b.classList.add('active');
            applyChange(v);
          }));
        } else {
          const [min, max] = (spec.allowedBounds || '0..100').split('..').map(Number);
          if (max - min <= 4) {
            const opts = Array.from({ length: max - min + 1 }, (_, i) => [String(min + i), String(min + i) + (field.unit ? ' ' + field.unit : '')]);
            row.appendChild(makeSegButtons(opts, v => currentVal === v, (v, b, seg) => {
              seg.querySelectorAll('button').forEach(x => x.classList.remove('active'));
              b.classList.add('active');
              applyChange(v);
            }));
          } else {
            const range = mk('input', 'ed-slider'), num = mk('input', 'ed-num-input');
            Object.assign(range, { type: 'range', min: String(min), max: String(max), value: currentVal });
            Object.assign(num, { type: 'number', min: String(min), max: String(max), value: currentVal });
            const onNum = raw => {
              const p = parseInt(raw, 10);
              if (Number.isNaN(p)) { num.value = range.value; return; }
              const norm = String(Math.max(min, Math.min(max, p)));
              range.value = norm; num.value = norm;
              applyChange(norm);
            };
            range.addEventListener('input', () => onNum(range.value));
            num.addEventListener('change', () => onNum(num.value));
            num.addEventListener('blur', () => { if (Number.isNaN(parseInt(num.value, 10))) num.value = range.value; });
            row.appendChild(mk('div', 'ed-slider-row', null, [range, num, mk('span', 'ed-unit', field.unit || '')]));
          }
        }
        popBodyEl.appendChild(row);
      });
    }

    popResetBtn.addEventListener('click', () => {
      if (!activeZoneId) return;
      const comp = getActiveComponent();
      const primaryProfile = resolveTargetProfiles(comp)[0];
      const fields = getZoneFieldsForActiveComp(activeZoneId);
      fields.forEach(f => {
        const def = specsByProfile[primaryProfile]?.[f.key]?.defaultValue;
        if (def !== undefined) setFieldValue(comp, f.key, def);
      });
      renderPopoverFields(activeZoneId, fields);
      if (fields.some(f => f.key === 'defaultTextPosition' || f.key === 'flipDurationMs')) rerenderPreviewPreservingZone();
      else applyLivePreviewVars();
      setStatus('Reset ' + (ZONE_DEFS[activeZoneId]?.label || 'element') + ' to defaults.', 'ok');
    });

    function rerenderPreviewPreservingZone() {
      const prevZoneId = activeZoneId;
      renderPreview();
      if (prevZoneId) {
        const reEl = previewStageEl.querySelector('[data-edit-zone="' + prevZoneId + '"]');
        if (reEl) { activeZoneEl = reEl; activeZoneEl.classList.add('ed-zone-selected'); }
      }
    }

    function applyLivePreviewVars() {
      const comp = getActiveComponent();
      const vals = valuesByProfile[resolveTargetProfiles(comp)[0]] || {};
      const cardEl = previewStageEl.querySelector('.mby-card, .mby-flashcard-scene');
      if (cardEl) applySlideLayoutVars(cardEl, vals);
      if (comp.id === 'link') applyLinkRootLayoutVars(vals);
    }

    previewStageEl.addEventListener('pointermove', e => {
      if (editorMode !== 'edit') return;
      const hit = resolveZoneFromPoint(e.target, e.clientX, e.clientY);
      if (!hit || getZoneFieldsForActiveComp(hit.zoneId).length === 0) { clearHoverVisual(); return; }
      if (hoveredZoneEl && hoveredZoneEl !== hit.el) {
        hoveredZoneEl.classList.remove('ed-zone-hover', 'ed-frame-hover');
      }
      hoveredZoneEl = hit.el;
      hoveredZoneEl.classList.add(hit.isFrame ? 'ed-frame-hover' : 'ed-zone-hover');
      const r = hit.el.getBoundingClientRect();
      hoverTagEl.textContent = ZONE_DEFS[hit.zoneId]?.label || hit.zoneId;
      hoverTagEl.classList.remove('hidden');
      hoverTagEl.style.left = Math.max(8, Math.min(r.left, window.innerWidth - 160)) + 'px';
      hoverTagEl.style.top = Math.max(58, r.top - 24) + 'px';
    });
    previewStageEl.addEventListener('pointerleave', clearHoverVisual);

    previewStageEl.addEventListener('click', e => {
      if (editorMode !== 'edit' || e.altKey) return;
      const hit = resolveZoneFromPoint(e.target, e.clientX, e.clientY);
      if (!hit) return;
      e.preventDefault();
      e.stopPropagation();
      openZonePopover(hit.zoneId, hit.el);
    }, true);

    document.addEventListener('click', e => {
      if (!specPickerMenu.classList.contains('hidden') && !specPickerMenu.contains(e.target) && !specPickerBtn.contains(e.target)) {
        closeSpecPicker();
      }
      if (!popEl.classList.contains('hidden') && !popEl.contains(e.target) && !previewStageEl.contains(e.target)) {
        closePopover();
      }
    });
    document.addEventListener('keydown', e => {
      if (e.key === 'Escape') {
        if (!zoomModal.classList.contains('hidden')) closeEditorZoomLightbox();
        else if (!popEl.classList.contains('hidden')) closePopover();
        else if (!specPickerMenu.classList.contains('hidden')) closeSpecPicker();
      }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); if (!isBusy) saveAllBtn.click(); }
    });

    const createDiagramNode = () => createZoomableImageNode(SAMPLE_DIAGRAM_SVG, openEditorZoomLightbox, null, 'Sample diagram');
    function tagZone(el, zoneId) { if (el) el.dataset.editZone = zoneId; return el; }

    function renderStageHeader(comp) {
      updateBreadcrumb();
      imageScopeHostEl.innerHTML = '';
      stageQuickActionsEl.innerHTML = '';
      if (comp.id === 'image') {
        imageScopeHostEl.appendChild(makeSegButtons(
          [['all', 'All'], ['article', 'Article'], ['mcq', 'MCQ'], ['flashcard', 'Flashcard']],
          v => imageScope === v,
          v => { imageScope = v; closePopover(); renderPreview(); }
        ));
      }
      if (comp.id === 'flashcard') {
        const flipBtn = mk('button', 'ed-mini-btn', previewFcFlipped ? 'Show Front ↻' : 'Flip to Back ↻');
        flipBtn.type = 'button'; flipBtn.addEventListener('click', () => triggerPreviewFlashcardFlip());
        stageQuickActionsEl.appendChild(flipBtn);
      } else if (comp.group === 'quiz') {
        const expBtn = mk('button', 'ed-mini-btn' + (showPreviewExplanation ? ' active' : ''), showPreviewExplanation ? 'Hide Explanation' : 'Show Explanation');
        expBtn.type = 'button';
        expBtn.addEventListener('click', () => { showPreviewExplanation = !showPreviewExplanation; renderPreview(); });
        stageQuickActionsEl.appendChild(expBtn);
      }
    }

    function appendGradedFooter(body, checkBtn, extraNodes) {
      const row = tagZone(mk('div', 'mby-action-row', null, [checkBtn, ...(extraNodes || [])]), 'action-bar');
      body.appendChild(row);
      if (showPreviewExplanation) {
        const exp = tagZone(mk('div', 'mby-explanation-box', null, [
          mk('div', 'mby-explanation-title', 'Explanation'),
          mk('div', null, 'Sample explanation box demonstrating explanationFontSizePx and explanationAccentColor.')
        ]), 'explanation-box');
        body.appendChild(exp);
      }
    }

    function renderPreview() {
      cancelPreviewFlashcardFlip();
      cancelPreviewFlashcardFlip = () => {};
      triggerPreviewFlashcardFlip = () => {};
      const myRenderToken = ++previewRenderToken;

      const comp = getActiveComponent(), vals = valuesByProfile[resolveTargetProfiles(comp)[0]] || {};
      renderStageHeader(comp);
      previewStageEl.innerHTML = '';

      if (comp.id === 'flashcard') {
        const scene = mk('div', 'mby-flashcard-scene'); applySlideLayoutVars(scene, vals);
        const flipMs = Math.max(50, parseInt(vals.flipDurationMs || '450', 10) || 450), textPos = vals.defaultTextPosition || 'belowImage';
        const inner = mk('div', 'mby-flashcard-inner');
        const buildFace = isBack => {
          const body = tagZone(mk('div', 'mby-flashcard-body'), 'flashcard-face');
          const txt = mk('div');
          const h3 = tagZone(mk('h3', null, isBack ? 'Portable .mbypkg v2.0 Export' : 'Front Prompt — Click Card to Flip'), 'heading');
          const p = tagZone(mk('p'), 'body-text');
          p.innerHTML = isBack
            ? 'Exports are content-only by default; pass <code>--include-layout</code> to bundle global profiles.'
            : 'Observe text vs. image placement (<code>' + textPos + '</code>), heading scaling, and flip duration (<code>' + flipMs + 'ms</code>).';
          txt.appendChild(h3); txt.appendChild(p);
          if (!isBack) {
            const img = tagZone(createDiagramNode(), 'media-figure');
            if (textPos === 'aboveImage') { body.appendChild(txt); body.appendChild(img); } else { body.appendChild(img); body.appendChild(txt); }
          } else {
            const rRow = tagZone(mk('div', 'mby-rating-row'), 'rating-row');
            const knownBtn = mk('button', 'mby-rate-btn' + (previewFcRating === 'known' ? ' active-known' : ''), 'Got It');
            knownBtn.type = 'button';
            knownBtn.addEventListener('click', e => { e.stopPropagation(); previewFcRating = 'known'; renderPreview(); });
            const reviewBtn = mk('button', 'mby-rate-btn' + (previewFcRating === 'review' ? ' active-review' : ''), 'Needs Review');
            reviewBtn.type = 'button';
            reviewBtn.addEventListener('click', e => { e.stopPropagation(); previewFcRating = 'review'; renderPreview(); });
            rRow.appendChild(knownBtn); rRow.appendChild(reviewBtn);
            body.appendChild(txt); body.appendChild(rRow);
          }
          return mk('div', 'mby-flashcard-face' + (isBack ? ' mby-flashcard-back' : ''), null, [
            tagZone(createUpperTab('FLASHCARD'), 'type-tab'),
            body,
            tagZone(mk('div', 'mby-flashcard-side-label', isBack ? 'Back' : 'Front'), 'side-label')
          ]);
        };
        const frontFace = buildFace(false), backFace = buildFace(true);
        frontFace.classList.toggle('is-active', !previewFcFlipped); backFace.classList.toggle('is-active', previewFcFlipped);
        inner.appendChild(frontFace); inner.appendChild(backFace); scene.appendChild(inner);
        const flipFn = attachFlashcardFlip(scene, inner, frontFace, backFace, flipMs, () => previewFcFlipped, v => { previewFcFlipped = v; }, null, () => {
          if (myRenderToken === previewRenderToken && activeComponentId === comp.id) renderStageHeader(comp);
        });
        triggerPreviewFlashcardFlip = flipFn;
        cancelPreviewFlashcardFlip = () => { if (flipFn && typeof flipFn.cancel === 'function') flipFn.cancel(); };
        scene.addEventListener('click', e => { if (!e.target.closest('button')) triggerPreviewFlashcardFlip(); });
        previewStageEl.appendChild(scene);
        return;
      }

      const card = mk('div', 'mby-card'); applySlideLayoutVars(card, vals);
      const body = mk('div', 'mby-card-body');

      if (comp.id === 'text') {
        const stack = mk('div', 'mby-article-blocks');
        const intro = mk('div');
        intro.appendChild(tagZone(mk('h2', null, 'Clean Architecture Overview'), 'heading'));
        const p1 = tagZone(mk('p'), 'body-text');
        p1.append('Inline code pills like ');
        p1.appendChild(tagZone(mk('code', null, 'mby build'), 'inline-code'));
        p1.append(' stay crisp while fenced blocks keep syntax alignment left-anchored across themes.');
        intro.appendChild(p1);
        const pre = tagZone(mk('pre', null, null, [mk('code', null, 'mby layout set text blockSpacingPx ' + (vals.blockSpacingPx || '20'))]), 'code-block');
        const bq = tagZone(mk('blockquote', null, null, [mk('p', null, 'Blockquotes highlight key takeaways and inherit custom accent bars and background fills.')]), 'blockquote');
        const fig = tagZone(mk('figure', 'mby-figure', null, [createDiagramNode(), mk('figcaption', 'mby-figcaption', 'Figure 1: Semantic figure & figcaption alignment follows contentAlign.')]), 'media-figure');
        const outro = tagZone(mk('p', null, 'Second article paragraph demonstrating vertical spacing between blocks and maximum readable card line width.'), 'body-text');
        stack.appendChild(intro); stack.appendChild(pre); stack.appendChild(bq); stack.appendChild(fig); stack.appendChild(outro);
        card.appendChild(tagZone(createUpperTab('ARTICLE · TEXT'), 'type-tab')); body.appendChild(stack);
      } else if (comp.id === 'diagram-explore') {
        card.appendChild(tagZone(createUpperTab('ARTICLE · DIAGRAM EXPLORE'), 'type-tab'));
        const wrap = mk('div', 'mby-diagram-wrap');
        wrap.appendChild(mk('div', 'mby-diagram-head', null, [tagZone(mk('div', 'mby-diagram-title', 'Interactive Architecture Diagram'), 'diagram-title')]));
        const stage = mk('div', 'mby-diagram-stage');
        const img = Object.assign(tagZone(mk('img', 'mby-diagram-img'), 'media-figure'), { src: SAMPLE_DIAGRAM_SVG, alt: 'Interactive diagram explore' });
        stage.appendChild(img);
        [
          { label: 'Domain Layer', left: '16%', top: '44%' },
          { label: 'mby CLI', left: '49%', top: '44%' },
          { label: 'WebApp', left: '81%', top: '44%' }
        ].forEach((hs, idx) => {
          const pin = tagZone(mk('button', 'mby-diagram-hotspot' + (previewDiagramIdx === idx ? ' active' : ''), String(idx + 1)), 'hotspot-pin');
          pin.type = 'button';
          Object.assign(pin.style, { left: hs.left, top: hs.top, width: 'var(--hotspot-pin-size, 26px)', height: 'var(--hotspot-pin-size, 26px)' });
          pin.addEventListener('click', () => { previewDiagramIdx = idx; renderPreview(); });
          stage.appendChild(pin);
        });
        wrap.appendChild(stage);
        const activeHs = ['Domain Layer — Pure C# invariants', 'mby CLI — Command-line orchestration', 'WebApp — 1:1 Layout preview'][previewDiagramIdx];
        wrap.appendChild(tagZone(mk('div', 'mby-diagram-card', null, [
          mk('div', 'mby-diagram-card-title', (previewDiagramIdx + 1) + ' / 3 • ' + activeHs),
          mk('div', 'mby-diagram-card-body', 'Click any hotspot pin or this info card to tune its styling.')
        ]), 'diagram-card'));
        body.appendChild(wrap);
      } else if (comp.id === 'reveal') {
        card.appendChild(tagZone(createUpperTab('ARTICLE · REVEAL'), 'type-tab'));
        const wrap = mk('div', 'mby-reveal-block');
        wrap.appendChild(mk('div', 'mby-reveal-header', null, [tagZone(mk('div', 'mby-reveal-title', 'Stepwise Mechanism Reveal'), 'reveal-title')]));
        const steps = tagZone(mk('div', 'mby-reveal-steps'), 'reveal-steps');
        ['1. Receptor Activation', '2. Second Messenger', '3. Physiological Response'].forEach((title, idx) => {
          const unlocked = idx < previewRevealUnlocked;
          const step = mk('div', 'mby-reveal-step ' + (unlocked ? 'is-unlocked' : (idx === previewRevealUnlocked ? 'is-next' : 'is-locked')));
          step.appendChild(mk('div', 'mby-reveal-step-head', title));
          if (unlocked) step.appendChild(mk('div', 'mby-reveal-step-body', 'Revealed step content demonstrating revealStepGapPx and step card padding.'));
          else if (idx === previewRevealUnlocked) {
            const btn = tagZone(mk('button', 'mby-reveal-unlock-btn', 'Reveal Step ' + (idx + 1)), 'reveal-unlock');
            btn.type = 'button';
            btn.addEventListener('click', () => { previewRevealUnlocked = Math.min(3, idx + 1); renderPreview(); });
            step.appendChild(btn);
          }
          steps.appendChild(step);
        });
        wrap.appendChild(steps);
        body.appendChild(wrap);
      } else if (comp.id === 'link') {
        applyLinkRootLayoutVars(vals);
        card.appendChild(tagZone(createUpperTab('ARTICLE · LINK'), 'type-tab'));
        const intro = tagZone(mk('p'), 'body-text');
        intro.append('Inline ');
        intro.appendChild(tagZone(Object.assign(mk('a', 'mby-native-link', 'Reference Link'), { href: '#preview' }), 'link-inline'));
        intro.append(' opens a floating popover card bounded by linkCardMaxWidthPx.');
        body.appendChild(intro);
        const pop = tagZone(mk('div', 'mby-link-popover', null, [
          mk('div', 'mby-link-popover-head', null, [mk('span', 'mby-link-popover-badge', 'Reference Card')]),
          mk('div', 'mby-link-popover-title', 'Clean Architecture Reference'),
          mk('div', 'mby-link-popover-body', null, [mk('p', null, 'Popover width, padding, radius, and badge color update live.')]),
          mk('div', 'mby-link-popover-excerpt', 'Excerpt preview demonstrating linkExcerptMaxHeightPx fading smoothly at the bottom edge.'),
          mk('div', 'mby-link-popover-footer', null, [mk('span', null, 'Click link to open target slide')])
        ]), 'link-card');
        Object.assign(pop.style, { position: 'static', marginTop: '12px' });
        body.appendChild(pop);
      } else if (comp.id === 'callout') {
        const stack = mk('div', 'mby-article-blocks');
        const makeCallout = (tone, title, text) => tagZone(mk('div', 'mby-callout mby-callout-' + tone, null, [
          tagZone(mk('div', 'mby-callout-header', title), 'callout-header'),
          mk('div', 'mby-callout-body', null, [mk('p', null, text)])
        ]), 'callout-box');
        stack.appendChild(makeCallout('pearl', 'High-Yield Pearl', 'Callouts inherit Article card width, padding, body text size, and block vertical spacing.'));
        stack.appendChild(makeCallout('clinical', 'Clinical Correlation', 'Use :::callout{tone="clinical"} for bedside pearls and diagnostic links.'));
        stack.appendChild(makeCallout('warning', 'Warning', 'Use :::callout{tone="warning"} to highlight contraindications or common pitfalls.'));
        card.appendChild(tagZone(createUpperTab('ARTICLE · CALLOUTS'), 'type-tab')); body.appendChild(stack);
      } else if (comp.id === 'table') {
        const stack = mk('div', 'mby-article-blocks');
        const wrap = mk('div', 'mby-native-table');
        wrap.appendChild(mk('div', 'mby-table-toolbar', null, [tagZone(mk('span', 'mby-table-title', 'Study Table (Click highlighted column to toggle recall mask)'), 'table-title')]));
        const scroll = mk('div', 'mby-table-scroll mby-sticky-col');
        const tbl = mk('table');
        const thead = tagZone(mk('thead'), 'table-header'), thr = mk('tr');
        thr.appendChild(mk('th', null, 'Drug Class'));
        thr.appendChild(mk('th', null, 'Target'));
        const hideTh = tagZone(mk('th', 'mby-th-hideable' + (previewTableHidden ? ' is-col-hidden' : ''), previewTableHidden ? 'Key Adverse Effect (Hidden)' : 'Key Adverse Effect (Visible)'), 'table-hideable');
        hideTh.addEventListener('click', () => { previewTableHidden = !previewTableHidden; renderPreview(); });
        thr.appendChild(hideTh); thead.appendChild(thr); tbl.appendChild(thead);
        const tbody = tagZone(mk('tbody'), 'table-cells');
        [['Loop Diuretic', 'NKCC2 (TAL)', 'Hypokalemia, ototoxicity'], ['Thiazide', 'NCC (DCT)', 'Hypercalcemia, hyponatremia']].forEach(([a, b, c]) => {
          const tr = mk('tr');
          tr.appendChild(mk('td', null, a));
          tr.appendChild(mk('td', null, b));
          const maskTd = mk('td', previewTableHidden ? 'mby-cell-masked' : 'mby-cell-masked peek');
          maskTd.appendChild(mk('span', 'mby-cell-inner', c));
          maskTd.addEventListener('click', () => maskTd.classList.toggle('peek'));
          tr.appendChild(maskTd); tbody.appendChild(tr);
        });
        tbl.appendChild(tbody); scroll.appendChild(tbl); wrap.appendChild(scroll);
        wrap.appendChild(tagZone(mk('div', 'mby-table-caption', 'Caption: Native study tables support sticky first column and active-recall masking.'), 'table-caption'));
        wrap.appendChild(tagZone(mk('div', 'mby-table-footnote', 'Footnote: Tables inherit the Article layout profile.'), 'table-caption'));
        stack.appendChild(wrap);
        card.appendChild(tagZone(createUpperTab('ARTICLE · TABLE'), 'type-tab')); body.appendChild(stack);
      } else if (comp.id === 'image') {
        card.appendChild(tagZone(createUpperTab(imageScope === 'all' ? 'IMAGE BLOCK (ALL PROFILES)' : ('IMAGE BLOCK (' + imageScope.toUpperCase() + ')')), 'type-tab'));
        body.appendChild(tagZone(mk('div', 'mby-prompt', 'Diagram & Media Scaling Preview'), 'heading'));
        body.appendChild(tagZone(mk('figure', 'mby-figure', null, [createDiagramNode(), mk('figcaption', 'mby-figcaption', 'Click diagram to tune image height, radius, figure padding, and caption styling.')]), 'media-figure'));
      } else if (comp.id === 'mcq') {
        card.appendChild(tagZone(createUpperTab('MCQ'), 'type-tab'));
        const prompt = tagZone(mk('div', 'mby-prompt'), 'heading');
        prompt.innerHTML = '<p>Which layer in Clean CLI defines abstract ports such as <code>IWebAppGenerator</code>?</p>';
        body.appendChild(prompt);
        const grid = tagZone(mk('div', 'mby-options-grid'), 'mcq-option');
        [
          { idx: 1, text: '<strong>Option 1:</strong> <code>Meloberry.Application</code>', correct: true, hasImg: false },
          { idx: 2, text: '<strong>Option 2:</strong> Image-backed choice', correct: false, hasImg: true },
          { idx: 3, text: '<strong>Option 3:</strong> <code>Meloberry.Infrastructure</code>', correct: false, hasImg: false },
          { idx: 4, text: '<strong>Option 4:</strong> <code>Meloberry.Cli</code>', correct: false, hasImg: false }
        ].forEach(opt => {
          const btn = mk('button', 'mby-option-btn'); btn.type = 'button';
          if (previewMcqSelected.has(opt.idx)) btn.classList.add('selected');
          if (previewMcqChecked) {
            if (opt.correct) btn.classList.add('correct');
            else if (previewMcqSelected.has(opt.idx)) btn.classList.add('wrong');
          }
          if (opt.hasImg) btn.appendChild(tagZone(mk('div', 'mby-option-media', null, [createDiagramNode()]), 'media-figure'));
          const t = mk('div', 'mby-option-text'); t.innerHTML = opt.text; btn.appendChild(t);
          btn.addEventListener('click', () => { previewMcqSelected.clear(); previewMcqSelected.add(opt.idx); previewMcqChecked = false; renderPreview(); });
          grid.appendChild(btn);
        });
        const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
        checkBtn.addEventListener('click', () => { previewMcqChecked = !previewMcqChecked; renderPreview(); });
        const fb = mk('span'); if (previewMcqChecked) renderMcqFeedback(fb, previewMcqSelected.has(1));
        body.appendChild(grid);
        appendGradedFooter(body, checkBtn, [fb]);
      } else if (comp.id === 'fill-blank') {
        card.appendChild(tagZone(createUpperTab('FILL IN THE BLANK'), 'type-tab'));
        const prompt = tagZone(mk('div', 'mby-blank-prompt'), 'heading');
        prompt.append('The ');
        const wrap1 = mk('span', 'mby-blank-wrap', null, [tagZone(Object.assign(mk('input', 'mby-blank-input correct'), { type: 'text', value: 'Application', readOnly: true }), 'blank-input')]);
        const wrap2 = mk('span', 'mby-blank-wrap', null, [tagZone(Object.assign(mk('input', 'mby-blank-input'), { type: 'text', placeholder: 'layer...' }), 'blank-input')]);
        prompt.appendChild(wrap1);
        prompt.append(' layer defines repository ports implemented by ');
        prompt.appendChild(wrap2);
        prompt.append('.');
        body.appendChild(prompt);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'assertion-reason') {
        card.appendChild(tagZone(createUpperTab('ASSERTION-REASON'), 'type-tab'));
        body.appendChild(tagZone(mk('div', 'mby-ar-stack', null, [
          mk('div', 'mby-ar-box', null, [mk('div', 'mby-ar-label', 'Assertion (A)'), mk('div', 'mby-ar-text', null, [mk('p', null, 'Global layout keys themeMode and slideTransitionMs synchronize across all profiles.')])]),
          mk('div', 'mby-ar-box', null, [mk('div', 'mby-ar-label', 'Reason (R)'), mk('div', 'mby-ar-text', null, [mk('p', null, 'Compiled study decks apply one unified theme and slide transition timing.')])])
        ]), 'ar-box'));
        const grid = tagZone(mk('div', 'mby-options-grid'), 'mcq-option');
        ['Both A and R are true, and R is the correct explanation of A', 'Both A and R are true, but R is not the correct explanation of A', 'A is true, but R is false', 'A is false, but R is true'].forEach((label, idx) => {
          const btn = mk('button', 'mby-option-btn' + (previewArSelected === idx + 1 ? ' selected' : ''), label);
          btn.type = 'button';
          btn.addEventListener('click', () => { previewArSelected = idx + 1; renderPreview(); });
          grid.appendChild(btn);
        });
        body.appendChild(grid);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'spot-error') {
        card.appendChild(tagZone(createUpperTab('SPOT THE ERROR'), 'type-tab'));
        const stmt = tagZone(mk('div', 'mby-spot-statement'), 'heading');
        ['Domain layer ', 'may reference SQLite', ' directly while ', 'Infrastructure implements ports', '.'].forEach((part, idx) => {
          if (idx === 1 || idx === 3) {
            const chipIdx = idx === 1 ? 0 : 1;
            const chip = tagZone(mk('button', 'mby-error-chip' + (previewSpotIdx === chipIdx && !previewSpotNoError ? ' selected' : ''), part), 'error-chip');
            chip.type = 'button';
            chip.addEventListener('click', () => { previewSpotIdx = chipIdx; previewSpotNoError = false; renderPreview(); });
            stmt.appendChild(mk('span', 'mby-error-chip-wrap', null, [chip]));
          } else {
            stmt.append(part);
          }
        });
        body.appendChild(stmt);
        const noErrBtn = mk('button', 'mby-no-error-btn' + (previewSpotNoError ? ' selected' : ''), 'No Error in Statement');
        noErrBtn.type = 'button';
        noErrBtn.addEventListener('click', () => { previewSpotNoError = !previewSpotNoError; renderPreview(); });
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'), [noErrBtn]);
      } else if (comp.id === 'diff') {
        card.appendChild(tagZone(createUpperTab('DIFFERENTIATION'), 'type-tab'));
        const wrap = mk('div', 'mby-diff-wrap');
        wrap.appendChild(tagZone(mk('div', 'mby-diff-title', 'Compare Clean CLI Layers'), 'heading'));
        const scroll = mk('div', 'mby-diff-scroll');
        const tbl = mk('table', 'mby-diff-table');
        const thead = tagZone(mk('thead'), 'diff-header');
        thead.innerHTML = '<tr><th>Layer</th><th>Allowed Dependencies</th><th>Examples</th></tr>';
        const tbody = tagZone(mk('tbody'), 'diff-cells');
        tbody.innerHTML = '<tr><td>Domain</td><td><button type="button" class="mby-diff-cell-btn selected">None (Pure C#)</button></td><td>LayoutBoundsCatalog</td></tr>' +
          '<tr><td>Application</td><td><button type="button" class="mby-diff-cell-btn">Domain only</button></td><td>SaveLayoutProfilesHandler</td></tr>';
        tbl.appendChild(thead); tbl.appendChild(tbody);
        scroll.appendChild(tbl); wrap.appendChild(scroll);
        wrap.appendChild(tagZone(mk('div', 'mby-diff-bank', null, [mk('button', 'mby-diff-bank-chip selected', 'None (Pure C#)'), mk('button', 'mby-diff-bank-chip', 'Infrastructure')]), 'diff-bank'));
        body.appendChild(wrap);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'mechanism') {
        card.appendChild(tagZone(createUpperTab('MECHANISM'), 'type-tab'));
        const layout = mk('div', 'mby-mech-layout');
        layout.appendChild(tagZone(mk('div', 'mby-mech-title', 'Order the Layout Save Pipeline'), 'heading'));
        layout.appendChild(mk('div', 'mby-mech-section-label', 'Available Steps'));
        layout.appendChild(tagZone(mk('div', 'mby-mech-bank', null, [
          mk('button', 'mby-mech-chip', 'Step 3: Persist to SQLite'),
          mk('button', 'mby-mech-chip', 'Distractor: Skip validation')
        ]), 'mech-bank'));
        layout.appendChild(mk('div', 'mby-mech-section-label', 'Your Sequence'));
        const seq = tagZone(mk('div', 'mby-mech-seq'), 'mech-seq');
        previewMechOrder.forEach((stepText, idx) => {
          const upBtn = mk('button', 'mby-mech-ctrl-btn', '↑'); upBtn.type = 'button'; upBtn.disabled = idx === 0;
          upBtn.addEventListener('click', () => { [previewMechOrder[idx - 1], previewMechOrder[idx]] = [previewMechOrder[idx], previewMechOrder[idx - 1]]; renderPreview(); });
          const dnBtn = mk('button', 'mby-mech-ctrl-btn', '↓'); dnBtn.type = 'button'; dnBtn.disabled = idx === previewMechOrder.length - 1;
          dnBtn.addEventListener('click', () => { [previewMechOrder[idx + 1], previewMechOrder[idx]] = [previewMechOrder[idx], previewMechOrder[idx + 1]]; renderPreview(); });
          seq.appendChild(mk('div', 'mby-mech-slot', null, [
            tagZone(mk('span', 'mby-mech-badge', String(idx + 1)), 'mech-badge'),
            mk('span', 'mby-mech-slot-text', stepText),
            mk('div', 'mby-mech-slot-actions', null, [upBtn, dnBtn])
          ]));
        });
        layout.appendChild(seq);
        body.appendChild(layout);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Sequence'));
      } else if (comp.id === 'relabel') {
        card.appendChild(tagZone(createUpperTab('RELABEL'), 'type-tab'));
        const layout = mk('div', 'mby-relabel-layout');
        layout.appendChild(tagZone(mk('div', 'mby-relabel-prompt', 'Click an occlusion box or label bank below to tune styles:'), 'heading'));
        const stageWrap = mk('div', 'mby-relabel-stage-wrap');
        const stage = mk('div', 'mby-relabel-stage');
        const img = Object.assign(tagZone(mk('img', 'mby-relabel-img'), 'media-figure'), { src: SAMPLE_DIAGRAM_SVG, alt: 'Relabel preview diagram' });
        stage.appendChild(img);
        [
          { idx: 1, label: 'Domain', left: '6%', top: '26%', width: '24%', height: '48%' },
          { idx: 2, label: 'WebApp', left: '72%', top: '26%', width: '22%', height: '48%' }
        ].forEach(b => {
          const rev = previewRelabelRevealed.has(b.idx);
          const box = tagZone(mk('button', 'mby-mask-box mby-mask-solid' + (rev ? ' revealed' : ''), null, [
            mk('span', 'mby-mask-badge', rev ? b.label : String(b.idx))
          ]), 'relabel-mask');
          box.type = 'button';
          Object.assign(box.style, { left: b.left, top: b.top, width: b.width, height: b.height });
          box.addEventListener('click', () => { if (previewRelabelRevealed.has(b.idx)) previewRelabelRevealed.delete(b.idx); else previewRelabelRevealed.add(b.idx); renderPreview(); });
          stage.appendChild(box);
        });
        stageWrap.appendChild(stage); layout.appendChild(stageWrap);
        layout.appendChild(tagZone(mk('div', 'mby-relabel-assignments', null, [
          mk('div', 'mby-relabel-assign-row active', null, [mk('span', 'mby-mech-badge', '1'), mk('span', null, 'Domain')]),
          mk('div', 'mby-relabel-assign-row', null, [mk('span', 'mby-mech-badge', '2'), mk('span', null, '(Click or drag a label below)')])
        ]), 'relabel-bank'));
        layout.appendChild(tagZone(mk('div', 'mby-relabel-bank', null, [
          mk('button', 'mby-relabel-bank-chip used', 'Domain'),
          mk('button', 'mby-relabel-bank-chip', 'WebApp'),
          mk('button', 'mby-relabel-bank-chip', 'CLI Host')
        ]), 'relabel-bank'));
        body.appendChild(layout);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'classify') {
        card.appendChild(tagZone(createUpperTab('CLASSIFICATION'), 'type-tab'));
        const wrap = mk('div', 'mby-classify-wrap');
        wrap.appendChild(tagZone(mk('div', 'mby-prompt', 'Classify Clean Architecture Layers'), 'heading'));
        const buckets = tagZone(mk('div', 'mby-classify-buckets'), 'classify-buckets');
        ['Pure Core', 'Adapters', 'Hosts'].forEach((bName, idx) => {
          const b = mk('div', 'mby-classify-bucket' + (previewClassifyBucket === idx ? ' target-ready' : ''), null, [
            mk('div', 'mby-classify-bucket-title', bName),
            mk('div', 'mby-classify-bucket-items', null, [tagZone(mk('span', 'mby-classify-chip', idx === 0 ? 'Domain' : (idx === 1 ? 'Infrastructure' : 'CLI / GUI')), 'classify-chip')])
          ]);
          b.addEventListener('click', () => { previewClassifyBucket = idx; renderPreview(); });
          buckets.appendChild(b);
        });
        wrap.appendChild(buckets);
        body.appendChild(wrap);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'match') {
        card.appendChild(tagZone(createUpperTab('MATCHING'), 'type-tab'));
        const wrap = mk('div', 'mby-match-wrap');
        wrap.appendChild(tagZone(mk('div', 'mby-prompt', 'Match Spec to Layout Property'), 'heading'));
        const rows = tagZone(mk('div', 'mby-match-rows'), 'match-rows');
        [['diagram-explore', 'hotspotPinSizePx'], ['classify', 'bucketColumns'], ['case', 'caseStemMaxHeightPx']].forEach(([l, r], idx) => {
          const slot = mk('button', 'mby-match-slot filled' + (previewMatchSelected === idx ? ' target-ready' : ''), r);
          slot.type = 'button';
          slot.addEventListener('click', () => { previewMatchSelected = idx; renderPreview(); });
          rows.appendChild(mk('div', 'mby-match-row', null, [mk('div', 'mby-match-left', l), slot]));
        });
        wrap.appendChild(rows);
        wrap.appendChild(tagZone(mk('div', 'mby-match-bank', null, [
          mk('button', 'mby-match-chip used', 'hotspotPinSizePx'),
          mk('button', 'mby-match-chip', 'bucketColumns'),
          mk('button', 'mby-match-chip', 'caseStemMaxHeightPx')
        ]), 'match-bank'));
        body.appendChild(wrap);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'numeric') {
        card.appendChild(tagZone(createUpperTab('NUMERIC'), 'type-tab'));
        body.appendChild(tagZone(mk('div', 'mby-prompt', 'How many content specs are supported by Meloberry Core?'), 'heading'));
        const row = mk('div', 'mby-numeric-row', null, [
          tagZone(Object.assign(mk('input', 'mby-numeric-input'), { type: 'number', value: '19', readOnly: true }), 'numeric-input'),
          tagZone(mk('span', 'mby-numeric-unit', 'specs'), 'numeric-unit')
        ]);
        body.appendChild(row);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Answer'));
      } else if (comp.id === 'case') {
        card.appendChild(tagZone(createUpperTab('CASE STUDY'), 'type-tab'));
        const caseLayout = mk('div', 'mby-case-layout has-split');
        const stem = tagZone(mk('div', 'mby-case-stem', null, [
          mk('div', 'mby-case-stem-head', null, [mk('span', 'mby-case-stem-badge', 'Case Stem'), mk('span', 'mby-step-counter', '2 parts')]),
          mk('p', null, 'A 45-year-old developer configures per-spec layouts in app_settings.db. The case vignette stem scrolls smoothly when exceeding caseStemMaxHeightPx.'),
          mk('p', null, 'Sub-questions beside or below inherit the case layout framing.')
        ]), 'case-stem');
        const mainCol = mk('div', 'mby-case-main');
        const tabs = tagZone(mk('div', 'mby-case-tabs'), 'case-tabs');
        ['Part 1 · MCQ', 'Part 2 · Numeric'].forEach((lbl, idx) => {
          const tb = mk('button', 'mby-case-tab' + (previewCasePart === idx ? ' active' : ''), lbl);
          tb.type = 'button';
          tb.addEventListener('click', () => { previewCasePart = idx; renderPreview(); });
          tabs.appendChild(tb);
        });
        mainCol.appendChild(tabs);
        mainCol.appendChild(mk('div', 'mby-case-subhost', null, [
          mk('div', 'mby-card', null, [mk('div', 'mby-prompt', previewCasePart === 0 ? 'Which layer owns LayoutBoundsCatalog?' : 'How many specs are supported?')])
        ]));
        caseLayout.appendChild(stem); caseLayout.appendChild(mainCol);
        body.appendChild(caseLayout);
        appendGradedFooter(body, mk('button', 'mby-check-btn', 'Check Part'));
      }

      card.appendChild(body);
      previewStageEl.appendChild(card);
    }

    document.querySelectorAll('#themeSeg button').forEach(btn => btn.addEventListener('click', () => {
      allProfileKeys.forEach(p => { if (valuesByProfile[p]) valuesByProfile[p].themeMode = btn.dataset.themeVal; });
      syncDirtyState(); syncGlobalControlsUi();
    }));
    function applyGlobalSlideInput(raw) {
      const p = parseInt(raw, 10);
      if (Number.isNaN(p)) { globalSlideNum.value = globalSlideRange.value; return; }
      const norm = String(Math.max(100, Math.min(1200, p)));
      allProfileKeys.forEach(prof => { if (valuesByProfile[prof]) valuesByProfile[prof].slideTransitionMs = norm; });
      syncDirtyState(); syncGlobalControlsUi();
    }
    globalSlideRange.addEventListener('input', () => applyGlobalSlideInput(globalSlideRange.value));
    globalSlideNum.addEventListener('change', () => applyGlobalSlideInput(globalSlideNum.value));
    globalSlideNum.addEventListener('blur', () => { if (Number.isNaN(parseInt(globalSlideNum.value, 10))) globalSlideNum.value = globalSlideRange.value; });
    $('testSlideBtn').addEventListener('click', () => {
      if (testSlideTimer !== null) { clearTimeout(testSlideTimer); testSlideTimer = null; }
      previewStageEl.classList.remove('is-sliding');
      void previewStageEl.offsetWidth;
      previewStageEl.classList.add('is-sliding');
      const slideMs = Math.max(100, parseInt(globalSlideRange.value, 10) || 380);
      testSlideTimer = setTimeout(() => { previewStageEl.classList.remove('is-sliding'); testSlideTimer = null; }, slideMs);
    });

    function buildChangedProfilesPayload() {
      const changed = {};
      const globalChanged = {};
      ['themeMode', 'slideTransitionMs'].forEach(gk => {
        const cur = resolveDeckGlobalValue(gk, gk === 'themeMode' ? 'berry' : '380');
        const sav = savedValuesByProfile.mcq?.[gk] ?? savedValuesByProfile.article?.[gk] ?? '';
        if (String(cur) !== String(sav)) globalChanged[gk] = String(cur);
      });
      allProfileKeys.forEach(p => {
        const diff = {};
        const curMap = valuesByProfile[p] || {};
        const savMap = savedValuesByProfile[p] || {};
        Object.keys(curMap).forEach(k => {
          if (isGlobalProp(k)) return;
          if (String(curMap[k] ?? '') !== String(savMap[k] ?? '')) diff[k] = String(curMap[k]);
        });
        if (Object.keys(diff).length > 0) changed[p] = diff;
      });
      if (Object.keys(globalChanged).length > 0) {
        const hostTarget = allProfileKeys.includes('mcq') ? 'mcq' : allProfileKeys[0];
        if (hostTarget) changed[hostTarget] = { ...(changed[hostTarget] || {}), ...globalChanged };
      }
      return changed;
    }

    async function saveAllLayouts() {
      if (isBusy) return { ok: false, error: 'Layout Editor is busy.' };
      const changedProfiles = buildChangedProfilesPayload();
      if (Object.keys(changedProfiles).length === 0) {
        setStatus('No unsaved changes.', 'ok');
        return { ok: true };
      }
      setBusy(true); setStatus('Saving...', '');
      try {
        const data = await layoutApi.saveAll(changedProfiles);
        if (data && data.saved) {
          allProfileKeys.forEach(p => { savedValuesByProfile[p] = { ...valuesByProfile[p] }; });
          syncDirtyState(); setStatus('All component layouts saved.', 'ok');
          return { ok: true };
        } else {
          const msg = (data?.errors && data.errors.join(', ')) || ('HTTP ' + (data?._httpStatus || 'error'));
          setStatus('Save error: ' + msg, 'err');
          return { ok: false, error: msg };
        }
      } catch (err) {
        const msg = err?.message || String(err);
        setStatus('Save failed: ' + msg, 'err');
        return { ok: false, error: msg };
      } finally {
        setBusy(false);
      }
    }
    saveAllBtn.addEventListener('click', () => { void saveAllLayouts(); });

    resetCompBtn.addEventListener('click', async () => {
      if (isBusy) return;
      const comp = getActiveComponent();
      const targets = resolveTargetProfiles(comp);
      setBusy(true); setStatus('Resetting component defaults...', '');
      try {
        const errs = [];
        for (const t of targets) {
          const keys = (comp.id === 'image' && imageScope === 'all')
            ? ['imageMaxHeightPx']
            : Object.keys(specsByProfile[t] || {}).filter(k => !isGlobalProp(k));
          if (keys.length === 0) continue;
          const data = await layoutApi.resetTarget(t, keys);
          if (!data || data._httpStatus || !data.reset) {
            errs.push((data?.errors && data.errors.join(', ')) || (t + ': HTTP ' + (data?._httpStatus || 'error')));
            continue;
          }
          keys.forEach(k => {
            const def = specsByProfile[t]?.[k]?.defaultValue;
            if (def !== undefined) {
              valuesByProfile[t][k] = def;
              savedValuesByProfile[t][k] = def;
            }
          });
        }
        closePopover();
        syncGlobalControlsUi(); renderPreview(); syncDirtyState();
        if (errs.length === 0) setStatus('Reset ' + comp.label + ' to defaults.', 'ok');
        else setStatus('Reset error: ' + errs.join('; '), 'err');
      } catch (err) {
        setStatus('Reset failed: ' + (err?.message || String(err)), 'err');
      } finally {
        setBusy(false);
      }
    });

    async function loadAllLayouts() {
      const data = await layoutApi.loadAll();
      allProfileKeys = Object.keys(data.profiles || {});
      allProfileKeys.forEach(k => {
        specsByProfile[k] = {}; valuesByProfile[k] = {}; savedValuesByProfile[k] = {};
        (data.profiles?.[k] || []).forEach(p => {
          specsByProfile[k][p.property] = p;
          valuesByProfile[k][p.property] = p.currentValue;
          savedValuesByProfile[k][p.property] = p.currentValue;
        });
      });
      updateSpecPickerButton();
      syncGlobalControlsUi(); syncDirtyState(); renderPreview();
    }
    loadAllLayouts().catch(err => setStatus('Failed to load layouts: ' + err.message, 'err'));
  </script>
</body>
</html>
""";
    }
}
