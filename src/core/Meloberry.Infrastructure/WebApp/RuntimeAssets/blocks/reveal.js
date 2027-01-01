(function (MBY) {
  const revealStateMap = new Map();

  function buildRevealBlock(b, ctx) {
    const rev = b.specData;
    const wrap = mk('div', 'mby-reveal-block');
    wrap.dataset.blockId = b.id;
    if (!rev) return wrap;

    const steps = rev.steps || [];
    const savedUnlocked = revealStateMap.get(b.id);
    let unlocked = typeof savedUnlocked === 'number'
      ? Math.max(0, Math.min(steps.length, savedUnlocked))
      : (rev.showFirst ? Math.min(1, steps.length) : 0);

    const header = mk('div', 'mby-reveal-header');
    const titleEl = mk('div', 'mby-reveal-title');
    if (rev.titleHtml) { titleEl.innerHTML = rev.titleHtml; ctx.renderMathIn(titleEl); }
    else titleEl.textContent = 'Step-by-Step Reveal';
    header.appendChild(titleEl);

    const actions = mk('div', 'mby-reveal-actions');
    const revAllBtn = mk('button', 'mby-retry-btn is-compact', 'Reveal All'); revAllBtn.type = 'button';
    const resetBtn = mk('button', 'mby-retry-btn is-compact', 'Reset'); resetBtn.type = 'button';
    actions.appendChild(revAllBtn); actions.appendChild(resetBtn);
    header.appendChild(actions);
    wrap.appendChild(header);

    const listEl = mk('div', 'mby-reveal-steps');
    wrap.appendChild(listEl);

    const stepNodes = steps.map((st, idx) => {
      const row = mk('div', 'mby-reveal-step');
      const sHead = mk('div', 'mby-reveal-step-head');
      const titleSpan = mk('span');
      titleSpan.innerHTML = st.headingHtml || `Step ${idx + 1}`;
      ctx.renderMathIn(titleSpan);
      sHead.appendChild(titleSpan);
      sHead.appendChild(mk('span', 'mby-step-counter', `${idx + 1}/${steps.length}`));
      row.appendChild(sHead);

      const unlockBtn = mk('button', 'mby-reveal-unlock-btn-idle', `Reveal Step ${idx + 1}`);
      unlockBtn.type = 'button';
      unlockBtn.addEventListener('click', () => {
        unlocked = Math.min(steps.length, Math.max(unlocked + 1, idx + 1));
        syncSteps(true);
      });
      const unlockWrap = mk('div', 'mby-reveal-unlock-wrap', null, [
        mk('div', 'mby-reveal-unlock-inner', null, [unlockBtn])
      ]);
      row.appendChild(unlockWrap);

      const sBody = mk('div', 'mby-reveal-step-body');
      sBody.innerHTML = st.bodyHtml || '';
      ctx.renderMathIn(sBody);
      const bodyWrap = mk('div', 'mby-reveal-step-body-wrap', null, [
        mk('div', 'mby-reveal-step-body-inner', null, [sBody])
      ]);
      row.appendChild(bodyWrap);

      listEl.appendChild(row);
      return { row, unlockBtn, bodyWrap };
    });

    function syncSteps(shouldPersist) {
      if (shouldPersist) {
        revealStateMap.set(b.id, unlocked);
        ctx.notifyProgressChanged?.();
      }
      stepNodes.forEach(({ row, unlockBtn, bodyWrap }, idx) => {
        const isUnlocked = idx < unlocked;
        const isNext = idx === unlocked;
        row.classList.toggle('is-unlocked', isUnlocked);
        row.classList.toggle('is-next', isNext);
        row.classList.toggle('is-locked', !isUnlocked && !isNext);
        unlockBtn.className = isNext ? 'mby-reveal-unlock-btn' : 'mby-reveal-unlock-btn-idle';
        unlockBtn.disabled = !isNext;
        unlockBtn.tabIndex = isNext ? 0 : -1;
        bodyWrap.classList.toggle('mby-print-reveal-body', !isUnlocked);
      });
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    revAllBtn.addEventListener('click', () => { unlocked = steps.length; syncSteps(true); });
    resetBtn.addEventListener('click', () => { unlocked = rev.showFirst ? Math.min(1, steps.length) : 0; syncSteps(true); });
    syncSteps(false);
    return wrap;
  }

  MBY.registerBlock('reveal', {
    label: 'Reveal',
    badge: 'REVEAL',
    render: buildRevealBlock,
    getTitle: b => b.title || b.specData?.title || '',
    search: (b, parts, ctx) => {
      const rev = b.specData;
      if (!rev) return;
      if (rev.titleHtml) parts.push(ctx.htmlToPlainText(rev.titleHtml));
      (rev.steps || []).forEach(st => parts.push(ctx.htmlToPlainText(st.headingHtml) + ' ' + ctx.htmlToPlainText(st.bodyHtml)));
    },
    scanHtml: (b, scan) => {
      const rev = b.specData;
      if (!rev) return;
      (rev.steps || []).forEach(st => { scan(st.headingHtml); scan(st.bodyHtml); });
    },
    progressKey: 'revealedStepsByBlockId',
    serializeProgress: () => {
      const out = {};
      revealStateMap.forEach((count, blockId) => { out[blockId] = count; });
      return out;
    },
    restoreProgress: saved => {
      if (!saved || typeof saved !== 'object') return;
      Object.entries(saved).forEach(([blockId, count]) => {
        if (typeof count === 'number' && count >= 0) revealStateMap.set(blockId, count);
      });
    },
    resetState: () => { revealStateMap.clear(); }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
