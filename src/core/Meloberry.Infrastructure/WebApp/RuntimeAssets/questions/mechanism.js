(function (MBY) {
  function buildMechanismCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), mech = slide.specData;
    const card = mk('div', 'mby-card', null, [createUpperTab('MECHANISM ARRANGEMENT')]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'mechanism'));

    if (!ctx.gradedStateMap.has(slide.id)) {
      const shuffled = MBY.helpers.shuffleArray(mech.steps || [], mech.shuffleBank !== false, s => String(s.stepId));
      ctx.gradedStateMap.set(slide.id, { bankIds: shuffled.map(s => s.stepId), placedIds: [], checked: false, isCorrect: null });
    }
    const st = ctx.gradedStateMap.get(slide.id);
    const stepById = new Map((mech.steps || []).map(s => [s.stepId, s]));
    const targetCount = (mech.steps || []).filter(s => !s.isDistractor).length;

    const layout = mk('div', 'mby-mech-layout');
    if (mech.titleHtml) {
      const titleEl = mk('div', 'mby-mech-title');
      titleEl.innerHTML = mech.titleHtml; ctx.renderMathIn(titleEl);
      layout.appendChild(titleEl);
    }
    if (mech.imagePath) {
      layout.appendChild(ctx.makeZoomImg(mech.imagePath, ctx.htmlToPlainText(mech.titleHtml) || 'Mechanism diagram'));
    }

    const bankEl = mk('div', 'mby-mech-bank');
    const seqEl = mk('div', 'mby-mech-seq');
    const canonicalCard = mk('div', 'mby-mech-canonical-card');
    const canonicalBox = mk('div', 'mby-mech-canonical mby-collapse hidden', null, [mk('div', 'mby-collapse-inner', null, [canonicalCard])]);
    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const feedback = mk('span', 'mby-feedback-inline');
    const explanationBox = MBY.helpers.createExplanationBox(mech.explanationHtml, st.checked, ctx);
    const _mechFlipTimers = new WeakMap();

    const animateSeqUpdate = (mutateFn, durationMs = 220) => {
      const reduced = typeof prefersReducedMotion === 'function' && prefersReducedMotion();
      const firstRects = new Map();
      if (!reduced) {
        bankEl.querySelectorAll('.mby-mech-chip[data-step-id]').forEach(el => {
          firstRects.set(el.dataset.stepId, el.getBoundingClientRect());
        });
        seqEl.querySelectorAll('.mby-mech-slot[data-step-id]').forEach(el => {
          firstRects.set(el.dataset.stepId, el.getBoundingClientRect());
        });
      }
      const doAll = () => {
        mutateFn();
        if (st.checked) {
          st.checked = false;
          st.isCorrect = null;
          slotEntryMap.forEach(({ slot }) => slot.classList.remove('correct', 'wrong', 'distractor-wrong'));
          canonicalBox.classList.add('hidden');
          if (explanationBox) explanationBox.classList.add('hidden');
          retryBtn.classList.add('hidden');
          feedback.textContent = '';
        }
        renderZones();
      };
      if (!reduced && typeof animateLayoutHeights === 'function') {
        animateLayoutHeights([bankEl, seqEl], doAll, { durationMs, clip: false });
      } else {
        doAll();
      }
      ctx.refreshBottomQuestionStrip?.();
      requestAnimationFrame(() => {
        if (!reduced) {
          const targets = [
            ...bankEl.querySelectorAll('.mby-mech-chip[data-step-id]'),
            ...seqEl.querySelectorAll('.mby-mech-slot[data-step-id]')
          ];
          targets.forEach(el => {
            const first = firstRects.get(el.dataset.stepId);
            if (!first) return;
            const last = el.getBoundingClientRect();
            const dx = first.left - last.left;
            const dy = first.top - last.top;
            if (Math.abs(dx) < 1 && Math.abs(dy) < 1) return;
            const prevTimer = _mechFlipTimers.get(el);
            if (prevTimer) clearTimeout(prevTimer);
            el.style.transition = 'none';
            el.style.transform = `translate3d(${dx}px, ${dy}px, 0)`;
            el.classList.add('is-moving');
            el.getBoundingClientRect();
            el.style.transition = `transform ${durationMs}ms cubic-bezier(0.22, 1, 0.36, 1)`;
            el.style.transform = 'translate3d(0, 0, 0)';
            const t = setTimeout(() => {
              el.style.transition = '';
              el.style.transform = '';
              el.classList.remove('is-moving');
              _mechFlipTimers.delete(el);
            }, durationMs + 30);
            _mechFlipTimers.set(el, t);
          });
        }
        ctx.updateScrollDownHint();
      });
    };

    MBY.helpers.bindDropTarget(bankEl, 'application/x-mby-mech-step', e => {
      try {
        const payload = JSON.parse(e.dataTransfer?.getData('application/x-mby-mech-step') || 'null');
        if (payload && payload.source === 'seq' && st.placedIds.includes(payload.sid)) {
          animateSeqUpdate(() => {
            st.placedIds = st.placedIds.filter(x => x !== payload.sid);
            if (!st.bankIds.includes(payload.sid)) st.bankIds.push(payload.sid);
          });
        }
      } catch {}
    }, true);

    seqEl.addEventListener('dragover', e => {
      if (e.dataTransfer?.types.includes('application/x-mby-mech-step')) {
        e.preventDefault();
        seqEl.classList.add('mby-drop-over');
      }
    });
    seqEl.addEventListener('dragleave', e => { if (!seqEl.contains(e.relatedTarget)) seqEl.classList.remove('mby-drop-over'); });
    seqEl.addEventListener('drop', e => {
      if (e.target.closest('.mby-mech-slot')) return;
      e.preventDefault();
      seqEl.classList.remove('mby-drop-over');
      try {
        const payload = JSON.parse(e.dataTransfer?.getData('application/x-mby-mech-step') || 'null');
        if (!payload) return;
        animateSeqUpdate(() => {
          if (payload.source === 'bank') {
            st.bankIds = st.bankIds.filter(x => x !== payload.sid);
            if (!st.placedIds.includes(payload.sid)) st.placedIds.push(payload.sid);
          } else if (payload.source === 'seq') {
            st.placedIds = st.placedIds.filter(x => x !== payload.sid);
            st.placedIds.push(payload.sid);
          }
        });
      } catch {}
    });

    const bankEmptyEl = mk('div', 'mby-mech-empty', 'All steps placed in sequence.');
    const seqEmptyEl = mk('div', 'mby-mech-empty', 'Click or drag steps above in causal order (exclude distractors).');
    const bankChipMap = new Map();
    const slotEntryMap = new Map();

    (mech.steps || []).forEach(s => {
      const sid = s.stepId;
      const chip = mk('button', 'mby-mech-chip mby-draggable'); chip.type = 'button';
      chip.draggable = true;
      chip.dataset.stepId = String(sid);
      chip.innerHTML = s.html; ctx.renderMathIn(chip);
      chip.addEventListener('dragstart', e => {
        if (e.dataTransfer) {
          e.dataTransfer.setData('application/x-mby-mech-step', JSON.stringify({ source: 'bank', sid }));
          e.dataTransfer.effectAllowed = 'move';
        }
        chip.classList.add('is-dragging');
      });
      chip.addEventListener('dragend', () => chip.classList.remove('is-dragging'));
      chip.addEventListener('click', () => {
        animateSeqUpdate(() => {
          st.bankIds = st.bankIds.filter(x => x !== sid);
          st.placedIds.push(sid);
        });
      });
      bankChipMap.set(sid, chip);

      const slot = mk('div', 'mby-mech-slot mby-draggable');
      slot.draggable = true;
      slot.dataset.stepId = String(sid);
      slot.addEventListener('dragstart', e => {
        if (e.dataTransfer) {
          e.dataTransfer.setData('application/x-mby-mech-step', JSON.stringify({ source: 'seq', sid }));
          e.dataTransfer.effectAllowed = 'move';
        }
        slot.classList.add('is-dragging');
      });
      slot.addEventListener('dragend', () => slot.classList.remove('is-dragging'));
      slot.addEventListener('dragover', e => {
        if (e.dataTransfer?.types.includes('application/x-mby-mech-step')) {
          e.preventDefault();
          e.stopPropagation();
          slot.classList.add('mby-drop-over');
        }
      });
      slot.addEventListener('dragleave', () => slot.classList.remove('mby-drop-over'));
      slot.addEventListener('drop', e => {
        e.preventDefault();
        e.stopPropagation();
        slot.classList.remove('mby-drop-over');
        seqEl.classList.remove('mby-drop-over');
        try {
          const payload = JSON.parse(e.dataTransfer?.getData('application/x-mby-mech-step') || 'null');
          if (!payload || payload.sid === sid) return;
          const rect = slot.getBoundingClientRect();
          const insertAfter = e.clientY > rect.top + (rect.height / 2);
          animateSeqUpdate(() => {
            st.bankIds = st.bankIds.filter(x => x !== payload.sid);
            st.placedIds = st.placedIds.filter(x => x !== payload.sid);
            const targetIdx = st.placedIds.indexOf(sid);
            const destIdx = targetIdx < 0 ? st.placedIds.length : (insertAfter ? targetIdx + 1 : targetIdx);
            st.placedIds.splice(destIdx, 0, payload.sid);
          });
        } catch {}
      });
      const badge = mk('span', 'mby-mech-badge', '1');
      const txt = mk('div', 'mby-mech-slot-text'); txt.innerHTML = s.html; ctx.renderMathIn(txt);
      const upBtn = mk('button', 'mby-mech-ctrl-btn', '↑'); upBtn.type = 'button'; upBtn.title = 'Move step up';
      upBtn.addEventListener('click', () => {
        const idx = st.placedIds.indexOf(sid);
        if (idx <= 0) return;
        animateSeqUpdate(() => {
          const tmp = st.placedIds[idx - 1]; st.placedIds[idx - 1] = st.placedIds[idx]; st.placedIds[idx] = tmp;
        });
      });
      const dnBtn = mk('button', 'mby-mech-ctrl-btn', '↓'); dnBtn.type = 'button'; dnBtn.title = 'Move step down';
      dnBtn.addEventListener('click', () => {
        const idx = st.placedIds.indexOf(sid);
        if (idx < 0 || idx >= st.placedIds.length - 1) return;
        animateSeqUpdate(() => {
          const tmp = st.placedIds[idx + 1]; st.placedIds[idx + 1] = st.placedIds[idx]; st.placedIds[idx] = tmp;
        });
      });
      const rmBtn = mk('button', 'mby-mech-ctrl-btn', '✕'); rmBtn.type = 'button'; rmBtn.title = 'Return step to bank';
      rmBtn.addEventListener('click', () => {
        animateSeqUpdate(() => {
          st.placedIds = st.placedIds.filter(x => x !== sid);
          st.bankIds.push(sid);
        });
      });
      slot.appendChild(badge); slot.appendChild(txt);
      slot.appendChild(mk('div', 'mby-mech-slot-actions', null, [upBtn, dnBtn, rmBtn]));
      slotEntryMap.set(sid, { slot, badge, upBtn, dnBtn });
    });

    const renderZones = () => {
      if (st.bankIds.length === 0) {
        bankEl.replaceChildren(bankEmptyEl);
      } else {
        bankEl.replaceChildren(...st.bankIds.map(sid => bankChipMap.get(sid)).filter(Boolean));
      }

      if (st.placedIds.length === 0) {
        seqEl.replaceChildren(seqEmptyEl);
      } else {
        const nodes = [];
        st.placedIds.forEach((sid, idx) => {
          const entry = slotEntryMap.get(sid); if (!entry) return;
          entry.badge.textContent = String(idx + 1);
          entry.upBtn.disabled = idx === 0;
          entry.dnBtn.disabled = idx === st.placedIds.length - 1;
          nodes.push(entry.slot);
        });
        seqEl.replaceChildren(...nodes);
      }
    };

    renderZones();
    layout.appendChild(mk('div', 'mby-mech-section-label', 'Available Steps'));
    layout.appendChild(bankEl);
    layout.appendChild(mk('div', 'mby-mech-section-label', mech.showTargetCount ? `Your Sequence (${targetCount} steps expected)` : 'Your Sequence'));
    layout.appendChild(seqEl);
    layout.appendChild(canonicalBox);

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      animateSeqUpdate(() => {
        const reshuffled = MBY.helpers.shuffleArray(mech.steps || [], mech.shuffleBank !== false, s => String(s.stepId));
        st.bankIds = reshuffled.map(s => s.stepId);
        st.placedIds = [];
        st.checked = false;
        st.isCorrect = null;
        canonicalBox.classList.add('hidden');
        slotEntryMap.forEach(({ slot }) => slot.classList.remove('correct', 'wrong', 'distractor-wrong'));
        feedback.textContent = '';
        if (explanationBox) explanationBox.classList.add('hidden');
        retryBtn.classList.add('hidden');
      }, 240);
      if (m) { m.isCorrect = null; m.subItemResults = null; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
    }, st.checked);

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && (st.checked || st.placedIds.length === 0)) return;
      const canonicalSteps = (mech.steps || []).filter(s => !s.isDistractor).slice().sort((a, b) => a.orderGroup - b.orderGroup);
      const expectedGroups = canonicalSteps.map(s => s.orderGroup);
      const placedSteps = st.placedIds.map(id => stepById.get(id)).filter(Boolean);
      const slotEls = Array.from(seqEl.querySelectorAll('.mby-mech-slot'));
      let allOk = placedSteps.length === expectedGroups.length;
      const subResults = [];

      placedSteps.forEach((s, idx) => {
        const slot = slotEls[idx];
        slot?.classList.remove('correct', 'wrong', 'distractor-wrong');
        let stepOk = false;
        if (s.isDistractor) {
          slot?.classList.add('distractor-wrong');
          allOk = false;
        } else if (idx < expectedGroups.length && s.orderGroup === expectedGroups[idx]) {
          slot?.classList.add('correct');
          stepOk = true;
        } else {
          slot?.classList.add('wrong');
          allOk = false;
        }
        subResults.push({ subItemId: `step-${idx + 1}`, label: `Step ${idx + 1}`, passed: stepOk, selectedValue: ctx.htmlToPlainText(s.html) });
      });
      for (let idx = placedSteps.length; idx < expectedGroups.length; idx++) {
        subResults.push({ subItemId: `step-${idx + 1}`, label: `Step ${idx + 1}`, passed: false, selectedValue: '(missing)' });
      }

      if (!allOk) {
        canonicalCard.innerHTML = '<strong>Correct Order:</strong>';
        const ol = mk('ol');
        canonicalSteps.forEach(cs => { const li = mk('li'); li.innerHTML = cs.html; ctx.renderMathIn(li); ol.appendChild(li); });
        canonicalCard.appendChild(ol);
        canonicalBox.classList.remove('hidden');
      } else {
        canonicalBox.classList.add('hidden');
      }

      st.checked = true; st.isCorrect = allOk;
      if (m) m.subItemResults = subResults;
      MBY.helpers.recordGradeAttempt(m, allOk);
      MBY.helpers.setFeedbackMessage(feedback, allOk ? 'Sequence correct!' : '', allOk);
      retryBtn.classList.remove('hidden');
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    };
    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);

    MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn }, ctx, slide.id);
    card.appendChild(mk('div', 'mby-card-body', null, [layout, feedback, explanationBox]));
    return card;
  }

  MBY.registerQuestion('mechanism', {
    label: 'Mechanism',
    graded: true,
    render: buildMechanismCard,
    search: (q, parts, ctx) => {
      const mech = q.specData;
      if (!mech) return;
      if (mech.titleHtml) parts.push(ctx.htmlToPlainText(mech.titleHtml));
      (mech.steps || []).forEach(s => parts.push(ctx.htmlToPlainText(s.html)));
      if (mech.explanationHtml) parts.push(ctx.htmlToPlainText(mech.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData
      ? (ctx.htmlToPlainText(q.specData.titleHtml) || ctx.htmlToPlainText(q.specData.steps?.[0]?.html))
      : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      return !!(st && (st.checked || (Array.isArray(st.placedIds) && st.placedIds.length > 0)));
    },
    summarizeAnswer: (q, ctx) => {
      const mech = q.specData;
      if (!mech) return { answer: '', explanationHtml: '' };
      const ordered = (mech.steps || []).filter(s => !s.isDistractor).sort((a, b) => a.orderGroup - b.orderGroup).map((s, i) => `${i + 1}. ${ctx.htmlToPlainText(s.html)}`);
      return { answer: ordered.join(' → '), explanationHtml: mech.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
