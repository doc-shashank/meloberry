(function (MBY) {
  function buildRevealBlock(b, ctx) {
    const rev = b.reveal;
    const wrap = mk('div', 'mby-reveal-block');
    wrap.dataset.blockId = b.id;
    if (!rev) return wrap;

    const steps = rev.steps || [];
    let unlocked = rev.showFirst ? Math.min(1, steps.length) : 0;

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

    function renderSteps() {
      listEl.innerHTML = '';
      steps.forEach((st, idx) => {
        const isUnlocked = idx < unlocked;
        const isNext = idx === unlocked;
        const row = mk('div', 'mby-reveal-step ' + (isUnlocked ? 'is-unlocked' : (isNext ? 'is-next' : 'is-locked')));
        const sHead = mk('div', 'mby-reveal-step-head');
        const titleSpan = mk('span');
        titleSpan.innerHTML = st.headingHtml || `Step ${idx + 1}`;
        ctx.renderMathIn(titleSpan);
        sHead.appendChild(titleSpan);
        sHead.appendChild(mk('span', 'mby-step-counter', `${idx + 1}/${steps.length}`));
        row.appendChild(sHead);

        if (isUnlocked) {
          const sBody = mk('div', 'mby-reveal-step-body');
          sBody.innerHTML = st.bodyHtml || '';
          ctx.renderMathIn(sBody);
          row.appendChild(sBody);
        } else if (isNext) {
          const unlockBtn = mk('button', 'mby-reveal-unlock-btn', `Reveal Step ${idx + 1}`);
          unlockBtn.type = 'button';
          unlockBtn.addEventListener('click', () => { unlocked = Math.min(steps.length, unlocked + 1); renderSteps(); });
          row.appendChild(unlockBtn);
        }
        listEl.appendChild(row);
      });
      requestAnimationFrame(ctx.updateScrollDownHint);
    }

    revAllBtn.addEventListener('click', () => { unlocked = steps.length; renderSteps(); });
    resetBtn.addEventListener('click', () => { unlocked = rev.showFirst ? Math.min(1, steps.length) : 0; renderSteps(); });
    renderSteps();
    return wrap;
  }

  MBY.blocks['reveal'] = buildRevealBlock;
  MBY.blockSearch['reveal'] = (b, parts, ctx) => {
    if (!b.reveal) return;
    if (b.reveal.titleHtml) parts.push(ctx.htmlToPlainText(b.reveal.titleHtml));
    (b.reveal.steps || []).forEach(st => parts.push(ctx.htmlToPlainText(st.headingHtml) + ' ' + ctx.htmlToPlainText(st.bodyHtml)));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
