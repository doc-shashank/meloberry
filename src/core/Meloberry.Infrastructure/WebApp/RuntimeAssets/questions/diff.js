(function (MBY) {
  function buildDiffCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), d = slide.differentiation;
    const tabLabel = 'DIFFERENTIATION • ' + (d.mode || 'diff').toUpperCase();
    const card = mk('div', 'mby-card', null, [createUpperTab(tabLabel)]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'diff'));

    if (!ctx.gradedStateMap.has(slide.id)) {
      const initRearr = (d.rowsHtml || []).map((row, rIdx) => {
        const cols = row.slice(1).map((html, offset) => ({ colIdx: offset + 1, html, raw: d.rowsRaw?.[rIdx]?.[offset + 1] ?? '' }));
        const shuffled = d.mode === 'rearrange' ? MBY.helpers.deterministicShuffle(cols, `${slide.id}:r${rIdx}`, x => x.raw) : cols;
        return [ { colIdx: 0, html: row[0], raw: d.rowsRaw?.[rIdx]?.[0] ?? '' }, ...shuffled ];
      });
      ctx.gradedStateMap.set(slide.id, {
        values: {}, bankPickedChipIdx: null, chipBySlot: {},
        selectedCells: new Set(), pickedNoError: false,
        rearrRows: initRearr, swapSrc: null,
        checked: false, isCorrect: null, overridden: false
      });
    }
    const st = ctx.gradedStateMap.get(slide.id);

    const wrap = mk('div', 'mby-diff-wrap');
    if (d.titleHtml) {
      const titleEl = mk('div', 'mby-diff-title');
      titleEl.innerHTML = d.titleHtml; ctx.renderMathIn(titleEl);
      wrap.appendChild(titleEl);
    }

    const specialByCell = new Map((d.specialCells || []).map(sc => [`${sc.rowIndex}:${sc.colIndex}`, sc]));
    const checkBtn = mk('button', 'mby-check-btn', 'Check Answer'); checkBtn.type = 'button';
    const overrideBtn = mk('button', 'mby-override-btn hidden', 'Override: Mark Correct'); overrideBtn.type = 'button';
    const feedback = mk('span');
    const explanationBox = MBY.helpers.createExplanationBox(d.explanationHtml, st.checked, ctx);

    const blankInputs = new Map();
    const expectedEls = new Map();
    const bankChips = [];
    const spotButtons = new Map();
    let noErrorBtn = null;
    const rearrButtons = new Map();
    const correctionsBox = mk('div', 'mby-diff-corrections hidden');

    const blankSpecs = (d.specialCells || []).filter(sc => sc.isBlank && sc.answers?.length);
    const bankItems = blankSpecs.map((sc, idx) => ({
      idx,
      label: sc.answers[0],
      answers: sc.answers,
      html: sc.primaryAnswerHtml || escapeHtml(sc.answers[0])
    }));
    const itemMatchesNorm = (bankItem, rawVal) => {
      const normVal = MBY.helpers.normalizeRecallAnswer(rawVal, d.caseSensitive);
      if (!normVal) return false;
      return (bankItem?.answers || []).some(ans => MBY.helpers.normalizeRecallAnswer(ans, d.caseSensitive) === normVal);
    };

    if (d.mode === 'fill' && d.bank) {
      const shuffledBank = MBY.helpers.deterministicShuffle(bankItems, `${slide.id}:bank`, x => x.label);
      const bankRow = mk('div', 'mby-diff-bank');
      shuffledBank.forEach(item => {
        const chip = mk('button', 'mby-diff-bank-chip mby-draggable'); chip.type = 'button';
        chip.draggable = true;
        chip.innerHTML = item.html; ctx.renderMathIn(chip);
        chip.dataset.chipIdx = String(item.idx);
        chip.addEventListener('click', () => {
          st.bankPickedChipIdx = (st.bankPickedChipIdx === item.idx) ? null : item.idx;
          bankChips.forEach(c => c.classList.toggle('selected', Number(c.dataset.chipIdx) === st.bankPickedChipIdx));
        });
        chip.addEventListener('dragstart', e => {
          if (e.dataTransfer) {
            e.dataTransfer.setData('application/x-mby-diff-bank', String(item.idx));
            e.dataTransfer.setData('text/plain', item.label);
            e.dataTransfer.effectAllowed = 'copyMove';
          }
          chip.classList.add('is-dragging');
        });
        chip.addEventListener('dragend', () => chip.classList.remove('is-dragging'));
        bankChips.push(chip);
        bankRow.appendChild(chip);
      });
      wrap.appendChild(bankRow);
    }

    const refreshBankUsed = () => {
      if (!(d.mode === 'fill' && d.bank)) return;
      const usedChips = new Set();
      const claimedSlots = new Set();
      blankSpecs.forEach(sc => {
        const sIdx = sc.slotIndex;
        const cid = st.chipBySlot[sIdx];
        if (cid === undefined || cid === null || usedChips.has(cid)) return;
        const item = bankItems[cid];
        if (item && itemMatchesNorm(item, st.values[sIdx] || '')) {
          usedChips.add(cid);
          claimedSlots.add(sIdx);
        } else {
          delete st.chipBySlot[sIdx];
        }
      });
      blankSpecs.forEach(sc => {
        const sIdx = sc.slotIndex;
        if (claimedSlots.has(sIdx)) return;
        const val = st.values[sIdx] || '';
        if (!val.trim()) return;
        const matchItem = bankItems.find(it => !usedChips.has(it.idx) && itemMatchesNorm(it, val));
        if (matchItem) {
          usedChips.add(matchItem.idx);
          st.chipBySlot[sIdx] = matchItem.idx;
          claimedSlots.add(sIdx);
        }
      });
      bankChips.forEach(c => c.classList.toggle('used', usedChips.has(Number(c.dataset.chipIdx))));
    };

    const applyBankChipToSlot = (chipIdx, sIdx, inp) => {
      const bankItem = bankItems[chipIdx];
      if (!bankItem || !inp) return;
      for (const [k, v] of Object.entries(st.chipBySlot)) {
        if (v === chipIdx) delete st.chipBySlot[k];
      }
      inp.value = bankItem.label;
      st.values[sIdx] = inp.value;
      st.chipBySlot[sIdx] = chipIdx;
      st.bankPickedChipIdx = null;
      bankChips.forEach(ch => ch.classList.remove('selected'));
      refreshBankUsed();
    };

    const scroll = mk('div', 'mby-diff-scroll');
    const tableEl = mk('table', 'mby-diff-table');
    const thead = mk('thead');
    const headTr = mk('tr');
    (d.headersHtml || []).forEach((hHtml, idx) => {
      const th = mk('th');
      if (d.alignments?.[idx]) th.style.textAlign = d.alignments[idx];
      th.innerHTML = hHtml; ctx.renderMathIn(th);
      headTr.appendChild(th);
    });
    thead.appendChild(headTr);
    tableEl.appendChild(thead);

    const swapRearrCells = (r, c1, c2) => {
      const rowArr = st.rearrRows[r];
      const tmp = rowArr[c1]; rowArr[c1] = rowArr[c2]; rowArr[c2] = tmp;
      const b1 = rearrButtons.get(`${r}:${c1}`), b2 = rearrButtons.get(`${r}:${c2}`);
      if (b1 && b2) {
        const tmpHtml = b1.innerHTML;
        b1.innerHTML = b2.innerHTML;
        b2.innerHTML = tmpHtml;
      }
      st.swapSrc = null;
      rearrButtons.forEach(b => b.classList.remove('swap-selected'));
    };

    const tbody = mk('tbody');
    const renderTableBody = () => {
      tbody.innerHTML = '';
      blankInputs.clear(); expectedEls.clear(); spotButtons.clear(); rearrButtons.clear();
      const rowCount = (d.rowsHtml || []).length;
      const fillPlaceholderAttr = d.placeholder ? ` placeholder="${escapeHtml(d.placeholder)}"` : '';
      for (let r = 0; r < rowCount; r++) {
        const tr = mk('tr');
        const cols = d.mode === 'rearrange' ? st.rearrRows[r] : (d.rowsHtml[r] || []).map((html, c) => ({ colIdx: c, html }));
        for (let c = 0; c < cols.length; c++) {
          const td = mk('td');
          if (d.alignments?.[c]) td.style.textAlign = d.alignments[c];
          const spec = specialByCell.get(`${r}:${c}`);

          if (d.mode === 'fill' && spec && spec.isBlank) {
            const sIdx = spec.slotIndex;
            const cellHtml = (cols[c].html || '').replace(`MBYDIFFSLOT${sIdx}END`, `<span class="mby-blank-wrap"><input type="text" class="mby-blank-input" data-diff-slot="${sIdx}" autocomplete="off" spellcheck="false"${fillPlaceholderAttr} /><span class="mby-blank-expected hidden" data-diff-exp="${sIdx}"></span></span>`);
            const host = mk('div'); host.innerHTML = cellHtml; ctx.renderMathIn(host);
            const inp = host.querySelector('.mby-blank-input');
            const expEl = host.querySelector('.mby-blank-expected');
            if (inp) {
              if (st.values[sIdx] !== undefined) inp.value = st.values[sIdx];
              inp.addEventListener('input', () => {
                st.values[sIdx] = inp.value;
                delete st.chipBySlot[sIdx];
                refreshBankUsed();
              });
              inp.addEventListener('click', () => {
                if (d.bank && st.bankPickedChipIdx !== null) {
                  applyBankChipToSlot(st.bankPickedChipIdx, sIdx, inp);
                }
              });
              if (d.bank) {
                MBY.helpers.bindDropTarget(inp, ['application/x-mby-diff-bank', 'text/plain'], e => {
                  const rawChipId = e.dataTransfer?.getData('application/x-mby-diff-bank');
                  if (rawChipId !== undefined && rawChipId !== '') {
                    const chipIdx = Number(rawChipId);
                    if (!Number.isNaN(chipIdx)) { applyBankChipToSlot(chipIdx, sIdx, inp); return; }
                  }
                  const droppedText = e.dataTransfer?.getData('text/plain');
                  if (droppedText) {
                    inp.value = droppedText;
                    st.values[sIdx] = inp.value;
                    delete st.chipBySlot[sIdx];
                    refreshBankUsed();
                  }
                });
              }
              inp.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); checkBtn.click(); } });
              blankInputs.set(sIdx, inp);
            }
            if (expEl) expectedEls.set(sIdx, expEl);
            td.appendChild(host);
          } else if (d.mode === 'spot-wrong' && c > 0) {
            const key = `${r}:${c}`;
            const btn = mk('button', 'mby-diff-cell-btn' + (st.selectedCells.has(key) ? ' selected' : ''));
            btn.type = 'button';
            btn.innerHTML = cols[c].html; ctx.renderMathIn(btn);
            btn.addEventListener('click', () => {
              st.pickedNoError = false;
              if (noErrorBtn) noErrorBtn.classList.remove('selected');
              if (st.selectedCells.has(key)) { st.selectedCells.delete(key); btn.classList.remove('selected'); }
              else { st.selectedCells.add(key); btn.classList.add('selected'); }
            });
            spotButtons.set(key, btn);
            td.appendChild(btn);
          } else if (d.mode === 'rearrange' && c > 0) {
            const key = `${r}:${c}`;
            const isSrc = st.swapSrc && st.swapSrc.r === r && st.swapSrc.c === c;
            const btn = mk('button', 'mby-diff-cell-btn mby-draggable' + (isSrc ? ' swap-selected' : ''));
            btn.type = 'button';
            btn.draggable = true;
            btn.innerHTML = cols[c].html; ctx.renderMathIn(btn);
            btn.addEventListener('dragstart', e => {
              if (e.dataTransfer) {
                e.dataTransfer.setData('application/x-mby-diff-rearr', JSON.stringify({ r, c }));
                e.dataTransfer.effectAllowed = 'move';
              }
              btn.classList.add('is-dragging');
            });
            btn.addEventListener('dragend', () => btn.classList.remove('is-dragging'));
            MBY.helpers.bindDropTarget(btn, 'application/x-mby-diff-rearr', e => {
              try {
                const src = JSON.parse(e.dataTransfer?.getData('application/x-mby-diff-rearr') || 'null');
                if (src && src.r === r && src.c !== c) swapRearrCells(r, src.c, c);
              } catch {}
            });
            btn.addEventListener('click', () => {
              if (!st.swapSrc || st.swapSrc.r !== r) {
                st.swapSrc = { r, c };
                rearrButtons.forEach((b, k) => b.classList.toggle('swap-selected', k === key));
              } else if (st.swapSrc.c === c) {
                st.swapSrc = null;
                btn.classList.remove('swap-selected');
              } else {
                swapRearrCells(r, st.swapSrc.c, c);
              }
            });
            rearrButtons.set(key, btn);
            td.appendChild(btn);
          } else {
            const cellDiv = mk('div'); cellDiv.innerHTML = cols[c].html; ctx.renderMathIn(cellDiv);
            td.appendChild(cellDiv);
          }
          tr.appendChild(td);
        }
        tbody.appendChild(tr);
      }
      refreshBankUsed();
    };

    renderTableBody();
    tableEl.appendChild(tbody);
    scroll.appendChild(tableEl);
    wrap.appendChild(scroll);
    wrap.appendChild(correctionsBox);

    if (d.mode === 'spot-wrong' && d.allowNoError) {
      noErrorBtn = mk('button', 'mby-no-error-btn' + (st.pickedNoError ? ' selected' : ''), 'No error in this table');
      noErrorBtn.type = 'button';
      noErrorBtn.addEventListener('click', () => {
        st.pickedNoError = !st.pickedNoError;
        noErrorBtn.classList.toggle('selected', st.pickedNoError);
        if (st.pickedNoError) {
          st.selectedCells.clear();
          spotButtons.forEach(b => b.classList.remove('selected'));
        }
      });
    }

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.values = {};
      st.bankPickedChipIdx = null;
      st.chipBySlot = {};
      st.selectedCells.clear();
      st.pickedNoError = false;
      st.swapSrc = null;
      st.rearrRows = (d.rowsHtml || []).map((row, rIdx) => {
        const cols = row.slice(1).map((html, offset) => ({ colIdx: offset + 1, html, raw: d.rowsRaw?.[rIdx]?.[offset + 1] ?? '' }));
        const shuffled = d.mode === 'rearrange' ? MBY.helpers.deterministicShuffle(cols, `${slide.id}:r${rIdx}`, x => x.raw) : cols;
        return [{ colIdx: 0, html: row[0], raw: d.rowsRaw?.[rIdx]?.[0] ?? '' }, ...shuffled];
      });
      st.checked = false;
      st.isCorrect = null;
      st.overridden = false;
      wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
      correctionsBox.innerHTML = '';
      correctionsBox.classList.add('hidden');
      if (noErrorBtn) noErrorBtn.classList.remove('selected', 'correct', 'wrong');
      bankChips.forEach(c => c.classList.remove('selected', 'used'));
      overrideBtn.classList.add('hidden');
      feedback.textContent = '';
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (d.mode === 'rearrange' && rearrButtons.size > 0) {
        rearrButtons.forEach((btn, key) => {
          const [rStr, cStr] = key.split(':');
          const cell = st.rearrRows[Number(rStr)]?.[Number(cStr)];
          btn.classList.remove('correct', 'wrong', 'swap-selected');
          if (cell) { btn.innerHTML = cell.html; ctx.renderMathIn(btn); }
        });
      } else {
        renderTableBody();
      }
      if (m) m.isCorrect = null;
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    checkBtn.addEventListener('click', () => {
      let allOk = true, anyFuzzy = false;
      const subResults = [];
      wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
      correctionsBox.innerHTML = '';
      correctionsBox.classList.add('hidden');

      if (d.mode === 'fill') {
        (d.specialCells || []).filter(sc => sc.isBlank).forEach(sc => {
          const sIdx = sc.slotIndex, inp = blankInputs.get(sIdx), expEl = expectedEls.get(sIdx);
          const val = inp ? inp.value : (st.values[sIdx] || '');
          st.values[sIdx] = val;
          const verdict = MBY.helpers.evaluateRecallMatch(val, sc.answers || [], d.fuzzy, d.caseSensitive);
          if (inp) inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
          if (verdict === 'exact') { inp?.classList.add('correct'); expEl?.classList.add('hidden'); }
          else if (verdict === 'fuzzy') { inp?.classList.add('fuzzy-ok'); anyFuzzy = true; if (expEl) { expEl.innerHTML = 'Accepted: ' + (sc.primaryAnswerHtml || ''); ctx.renderMathIn(expEl); expEl.classList.remove('hidden'); } }
          else { inp?.classList.add('wrong'); allOk = false; if (expEl) { expEl.innerHTML = 'Answer: ' + (sc.primaryAnswerHtml || ''); ctx.renderMathIn(expEl); expEl.classList.remove('hidden'); } }
          const rowLbl = ctx.htmlToPlainText(d.rowsHtml[sc.rowIndex]?.[0] || `Row ${sc.rowIndex + 1}`);
          const colLbl = ctx.htmlToPlainText(d.headersHtml[sc.colIndex] || `Col ${sc.colIndex + 1}`);
          subResults.push({ subItemId: `cell-${sc.rowIndex}-${sc.colIndex}`, label: `${rowLbl} · ${colLbl}`, passed: verdict !== 'wrong', selectedValue: val });
        });
        overrideBtn.classList.toggle('hidden', allOk);
        feedback.textContent = allOk ? (anyFuzzy ? 'Almost Correct!' : 'Correct!') : 'Review highlighted cells.';
      } else if (d.mode === 'spot-wrong') {
        const errorCells = (d.specialCells || []).filter(sc => sc.isError);
        const fixItems = [];
        if (errorCells.length === 0) {
          allOk = st.pickedNoError && st.selectedCells.size === 0;
          subResults.push({ subItemId: 'no-error', label: 'No Error Check', passed: allOk, selectedValue: st.pickedNoError ? 'no-error' : '' });
          if (noErrorBtn) { noErrorBtn.classList.remove('correct', 'wrong'); noErrorBtn.classList.add('correct'); }
          spotButtons.forEach((btn, key) => {
            btn.classList.remove('correct', 'wrong', 'missed-error');
            if (st.selectedCells.has(key)) btn.classList.add('wrong');
          });
        } else {
          if (st.pickedNoError) { allOk = false; noErrorBtn?.classList.add('wrong'); }
          else noErrorBtn?.classList.remove('wrong', 'correct');
          spotButtons.forEach((btn, key) => {
            const picked = st.selectedCells.has(key);
            const sc = specialByCell.get(key);
            btn.classList.remove('correct', 'wrong', 'missed-error');
            if (sc && sc.isError) {
              if (picked) btn.classList.add('correct');
              else { btn.classList.add('missed-error'); allOk = false; }
              if (sc.primaryCorrectionHtml) fixItems.push(sc);
              const rowLbl = ctx.htmlToPlainText(d.rowsHtml[sc.rowIndex]?.[0] || `Row ${sc.rowIndex + 1}`);
              const colLbl = ctx.htmlToPlainText(d.headersHtml[sc.colIndex] || `Col ${sc.colIndex + 1}`);
              subResults.push({ subItemId: `err-${sc.rowIndex}-${sc.colIndex}`, label: `${rowLbl} · ${colLbl}`, passed: picked, selectedValue: picked ? 'flagged' : 'missed' });
            } else if (picked) {
              btn.classList.add('wrong');
              allOk = false;
              subResults.push({ subItemId: `fp-${key}`, label: `Cell ${key}`, passed: false, selectedValue: 'false-positive' });
            }
          });
        }
        if (fixItems.length > 0) {
          correctionsBox.appendChild(mk('div', 'mby-diff-corrections-title', 'Corrections'));
          const ul = mk('ul', 'mby-diff-correction-list');
          fixItems.forEach(sc => {
            const li = mk('li', 'mby-diff-correction-item');
            const rowLabel = ctx.htmlToPlainText(d.rowsHtml[sc.rowIndex]?.[0] || `Row ${sc.rowIndex + 1}`);
            const colLabel = ctx.htmlToPlainText(d.headersHtml[sc.colIndex] || `Col ${sc.colIndex + 1}`);
            li.appendChild(mk('span', 'mby-diff-correction-loc', `${rowLabel} • ${colLabel}:`));
            const wrongSpan = mk('span', 'mby-diff-wrong-strike');
            wrongSpan.innerHTML = d.rowsHtml[sc.rowIndex]?.[sc.colIndex] || '';
            ctx.renderMathIn(wrongSpan);
            const rightSpan = mk('span', 'mby-diff-right-text');
            rightSpan.innerHTML = '→ ' + sc.primaryCorrectionHtml;
            ctx.renderMathIn(rightSpan);
            li.appendChild(wrongSpan);
            li.appendChild(rightSpan);
            ul.appendChild(li);
          });
          correctionsBox.appendChild(ul);
          correctionsBox.classList.remove('hidden');
        }
        feedback.textContent = allOk ? 'Correct!' : 'Review highlighted cells.';
      } else if (d.mode === 'rearrange') {
        for (let r = 0; r < (d.rowsRaw || []).length; r++) {
          for (let c = 1; c < (d.rowsRaw[r] || []).length; c++) {
            const key = `${r}:${c}`, btn = rearrButtons.get(key);
            const currentVal = st.rearrRows[r]?.[c]?.raw ?? '';
            const expectedVal = d.rowsRaw[r][c] ?? '';
            const cellOk = currentVal === expectedVal;
            btn?.classList.remove('correct', 'wrong', 'swap-selected');
            btn?.classList.add(cellOk ? 'correct' : 'wrong');
            if (!cellOk) {
              allOk = false;
              const badge = mk('div', 'mby-diff-fix-badge');
              badge.innerHTML = '→ ' + (d.rowsHtml[r]?.[c] || escapeHtml(expectedVal)); ctx.renderMathIn(badge);
              btn?.insertAdjacentElement('afterend', badge);
            }
            const rowLbl = ctx.htmlToPlainText(d.rowsHtml[r]?.[0] || `Row ${r + 1}`);
            const colLbl = ctx.htmlToPlainText(d.headersHtml[c] || `Col ${c + 1}`);
            subResults.push({ subItemId: `cell-${r}-${c}`, label: `${rowLbl} · ${colLbl}`, passed: cellOk, selectedValue: currentVal });
          }
        }
        feedback.textContent = allOk ? 'Correct!' : 'Review swapped cells.';
      }

      MBY.helpers.setFeedbackMessage(feedback, feedback.textContent, allOk);
      st.checked = true; st.isCorrect = allOk; st.overridden = false;
      if (m && subResults.length > 0) m.subItemResults = subResults;
      retryBtn.classList.remove('hidden');
      MBY.helpers.recordGradeAttempt(m, allOk);
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    });

    overrideBtn.addEventListener('click', () => {
      st.isCorrect = true; st.overridden = true;
      blankInputs.forEach(inp => { inp.classList.remove('wrong'); inp.classList.add('correct'); });
      if (m) m.isCorrect = true;
      feedback.textContent = 'Marked correct (self-override).';
      feedback.style.color = 'var(--ok)';
      overrideBtn.classList.add('hidden');
      retryBtn.classList.remove('hidden');
      if (onAnswered) onAnswered();
    });

    const actionRowItems = noErrorBtn ? [noErrorBtn, checkBtn, overrideBtn, retryBtn, feedback] : [checkBtn, overrideBtn, retryBtn, feedback];
    card.appendChild(mk('div', 'mby-card-body', null, [wrap, mk('div', 'mby-action-row', null, actionRowItems), explanationBox]));
    return card;
  }

  MBY.gradedKinds['diff'] = true;
  MBY.kindLabels['diff'] = 'Differentiation';
  MBY.questions['diff'] = buildDiffCard;
  MBY.search['diff'] = (q, parts, ctx) => {
    if (!q.differentiation) return;
    if (q.differentiation.titleHtml) parts.push(ctx.htmlToPlainText(q.differentiation.titleHtml));
    (q.differentiation.headersHtml || []).forEach(h => parts.push(ctx.htmlToPlainText(h)));
    (q.differentiation.rowsHtml || []).forEach(r => r.forEach(c => parts.push(ctx.htmlToPlainText(c).replace(/MBYDIFFSLOT\d+END/g, ' ___ '))));
    (q.differentiation.specialCells || []).forEach(sc => { if (sc.answers) parts.push(sc.answers.join(' ')); if (sc.corrections) parts.push(sc.corrections.join(' ')); });
    if (q.differentiation.explanationHtml) parts.push(ctx.htmlToPlainText(q.differentiation.explanationHtml));
  };
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
