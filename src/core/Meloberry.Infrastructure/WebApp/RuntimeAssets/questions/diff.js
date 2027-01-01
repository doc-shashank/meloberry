(function (MBY) {
  function buildDiffCard(slide, ctx, onAnswered) {
    const m = ctx.metricById.get(slide.id), d = slide.specData;
    const tabLabel = 'DIFFERENTIATION • ' + (d.mode || 'diff').toUpperCase();
    const card = mk('div', 'mby-card', null, [createUpperTab(tabLabel)]);
    applySlideLayoutVars(card, resolveSlideLayout(slide, 'mcq', 'diff'));

    if (!ctx.gradedStateMap.has(slide.id)) {
      const initRearr = (d.rowsHtml || []).map((row, rIdx) => {
        const cols = row.slice(1).map((html, offset) => ({ colIdx: offset + 1, html, raw: d.rowsRaw?.[rIdx]?.[offset + 1] ?? '' }));
        const shuffled = d.mode === 'rearrange'
          ? MBY.helpers.shuffleArray(cols, d.shuffleBank !== false, x => x.raw)
          : cols;
        return [{ colIdx: 0, html: row[0], raw: d.rowsRaw?.[rIdx]?.[0] ?? '' }, ...shuffled];
      });
      ctx.gradedStateMap.set(slide.id, {
        values: {}, fixValues: {}, bankPickedChipIdx: null, chipBySlot: {},
        selectedCells: new Set(), pickedNoError: false,
        rearrRows: initRearr, swapSrc: null, touched: false,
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

    const specialsByCell = new Map();
    (d.specialCells || []).forEach(sc => {
      const key = `${sc.rowIndex}:${sc.colIndex}`;
      if (!specialsByCell.has(key)) specialsByCell.set(key, []);
      specialsByCell.get(key).push(sc);
    });
    const checkBtn = mk('button', 'mby-check-btn', 'Check'); checkBtn.type = 'button';
    const overrideBtn = mk('button', 'mby-override-btn hidden', 'Override'); overrideBtn.type = 'button';
    const feedback = mk('span', 'mby-feedback-inline');
    const explanationBox = MBY.helpers.createExplanationBox(d.explanationHtml, st.checked, ctx);

    const blankInputs = new Map();
    const expectedEls = new Map();
    const bankChips = [];
    const spotButtons = new Map();
    const fixInputs = new Map();
    const fixWraps = new Map();
    let noErrorBtn = null;
    const rearrButtons = new Map();
    const rowTrs = [];
    const correctionsCard = mk('div', 'mby-diff-corrections-card');
    const correctionsBox = mk('div', 'mby-diff-corrections mby-collapse hidden', null, [
      mk('div', 'mby-collapse-inner', null, [correctionsCard])
    ]);

    const blankSpecs = (d.specialCells || []).filter(sc => sc.isBlank && sc.answers?.length);
    const distractorRawList = Array.isArray(d.distractorsRaw) ? d.distractorsRaw : [];
    const distractorHtmlList = Array.isArray(d.distractorsHtml) ? d.distractorsHtml : [];
    const bankItems = [
      ...blankSpecs.map((sc, idx) => ({
        idx,
        label: sc.answers[0],
        answers: sc.answers,
        html: sc.primaryAnswerHtml || escapeHtml(sc.answers[0]),
        isDistractor: false
      })),
      ...distractorRawList.map((raw, dIdx) => ({
        idx: blankSpecs.length + dIdx,
        label: raw,
        answers: [raw],
        html: distractorHtmlList[dIdx] || escapeHtml(raw),
        isDistractor: true
      }))
    ];
    const itemMatchesNorm = (bankItem, rawVal) => {
      const normVal = MBY.helpers.normalizeRecallAnswer(rawVal, d.caseSensitive);
      if (!normVal) return false;
      return (bankItem?.answers || []).some(ans => MBY.helpers.normalizeRecallAnswer(ans, d.caseSensitive) === normVal);
    };

    if (d.mode === 'fill' && d.bank) {
      const shuffledBank = MBY.helpers.shuffleArray(bankItems, d.shuffleBank !== false, x => x.label);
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
      ctx.refreshBottomQuestionStrip?.();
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

    const tbody = mk('tbody');
    const setActiveRearrRow = (rowIndex) => {
      tbody.classList.toggle('is-rearr-active', rowIndex !== null && rowIndex !== undefined);
      rowTrs.forEach((tr, idx) => tr.classList.toggle('is-active-row', idx === rowIndex));
    };

    const swapRearrCells = (r, c1, c2) => {
      const rowArr = st.rearrRows[r];
      const b1 = rearrButtons.get(`${r}:${c1}`), b2 = rearrButtons.get(`${r}:${c2}`);
      const performSwap = () => {
        const tmp = rowArr[c1]; rowArr[c1] = rowArr[c2]; rowArr[c2] = tmp;
        if (b1 && b2) {
          const l1 = b1.querySelector('.mby-rearr-label'), l2 = b2.querySelector('.mby-rearr-label');
          if (l1 && l2) {
            const tmpHtml = l1.innerHTML;
            l1.innerHTML = l2.innerHTML;
            l2.innerHTML = tmpHtml;
          }
        }
      };
      const runTableAnim = fn => {
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, fn, { durationMs: 220 });
        else if (typeof animateLayoutHeights === 'function') animateLayoutHeights(scroll, fn, { durationMs: 220 });
        else fn();
      };
      if (b1 && b2 && !(typeof prefersReducedMotion === 'function' && prefersReducedMotion())) {
        const r1 = b1.getBoundingClientRect(), r2 = b2.getBoundingClientRect();
        runTableAnim(performSwap);
        const dx = r2.left - r1.left;
        b1.style.transition = 'none'; b2.style.transition = 'none';
        b1.style.transform = `translate3d(${dx}px, 0, 0)`;
        b2.style.transform = `translate3d(${-dx}px, 0, 0)`;
        requestAnimationFrame(() => {
          b1.style.transition = 'transform 220ms cubic-bezier(0.22, 1, 0.36, 1)';
          b2.style.transition = 'transform 220ms cubic-bezier(0.22, 1, 0.36, 1)';
          b1.style.transform = ''; b2.style.transform = '';
          setTimeout(() => { b1.style.transition = ''; b2.style.transition = ''; }, 240);
        });
      } else {
        runTableAnim(performSwap);
      }
      st.touched = true;
      st.swapSrc = null;
      rearrButtons.forEach(b => b.classList.remove('swap-selected'));
      setActiveRearrRow(null);
      ctx.refreshBottomQuestionStrip?.();
    };

    const renderTableBody = () => {
      tbody.innerHTML = '';
      rowTrs.length = 0;
      blankInputs.clear(); expectedEls.clear(); spotButtons.clear(); fixInputs.clear(); fixWraps.clear(); rearrButtons.clear();
      const rowCount = (d.rowsHtml || []).length;
      const fillPlaceholderAttr = d.placeholder ? ` placeholder="${escapeHtml(d.placeholder)}"` : '';
      for (let r = 0; r < rowCount; r++) {
        const tr = mk('tr');
        rowTrs.push(tr);
        const cols = d.mode === 'rearrange' ? st.rearrRows[r] : (d.rowsHtml[r] || []).map((html, c) => ({ colIdx: c, html }));
        for (let c = 0; c < cols.length; c++) {
          const td = mk('td');
          if (d.alignments?.[c]) td.style.textAlign = d.alignments[c];
          const cellSpecials = specialsByCell.get(`${r}:${c}`) || [];
          const blankCellSpecs = cellSpecials.filter(sc => sc.isBlank);

          if (d.mode === 'fill' && blankCellSpecs.length > 0) {
            let cellHtml = cols[c].html || '';
            blankCellSpecs.forEach(sc => {
              const sIdx = sc.slotIndex;
              cellHtml = cellHtml.replace(
                `MBYDIFFSLOT${sIdx}END`,
                `<span class="mby-blank-wrap"><input type="text" class="mby-blank-input" data-diff-slot="${sIdx}" autocomplete="off" spellcheck="false"${fillPlaceholderAttr} /><span class="mby-blank-expected mby-blank-expected-anim" data-diff-exp="${sIdx}"><span></span></span></span>`
              );
            });
            const host = mk('div'); host.innerHTML = cellHtml; ctx.renderMathIn(host);
            blankCellSpecs.forEach(sc => {
              const sIdx = sc.slotIndex;
              const inp = host.querySelector(`.mby-blank-input[data-diff-slot="${sIdx}"]`);
              const expEl = host.querySelector(`.mby-blank-expected[data-diff-exp="${sIdx}"]`);
              if (inp) {
                if (st.values[sIdx] !== undefined) inp.value = st.values[sIdx];
                inp.addEventListener('input', () => {
                  st.values[sIdx] = inp.value;
                  delete st.chipBySlot[sIdx];
                  refreshBankUsed();
                  ctx.refreshBottomQuestionStrip?.();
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
                      ctx.refreshBottomQuestionStrip?.();
                    }
                  });
                }
                inp.addEventListener('keydown', e => { if (e.key === 'Enter' && ctx.getGradingMode?.() !== 'deferred') { e.preventDefault(); checkBtn.click(); } });
                blankInputs.set(sIdx, inp);
              }
              if (expEl) expectedEls.set(sIdx, expEl);
            });
            td.appendChild(host);
          } else if (d.mode === 'spot-wrong' && c > 0) {
            const key = `${r}:${c}`;
            const cellWrap = mk('div', 'mby-diff-spot-wrap');
            const btn = mk('button', 'mby-diff-cell-btn' + (st.selectedCells.has(key) ? ' selected' : ''));
            btn.type = 'button';
            btn.innerHTML = cols[c].html; ctx.renderMathIn(btn);
            let fixInp = null;
            let fixWrap = null;
            if (d.requireFix) {
              fixInp = mk('input', 'mby-diff-fix-input');
              fixInp.type = 'text';
              fixInp.placeholder = 'Type correction...';
              fixInp.autocomplete = 'off';
              fixInp.spellcheck = false;
              if (st.fixValues[key] !== undefined) fixInp.value = st.fixValues[key];
              fixInp.addEventListener('input', () => { st.fixValues[key] = fixInp.value; ctx.refreshBottomQuestionStrip?.(); });
              fixInp.addEventListener('keydown', e => { if (e.key === 'Enter' && ctx.getGradingMode?.() !== 'deferred') { e.preventDefault(); checkBtn.click(); } });
              fixWrap = mk('div', 'mby-diff-fix-wrap mby-collapse' + (st.selectedCells.has(key) ? '' : ' hidden'), null, [
                mk('div', 'mby-collapse-inner', null, [fixInp])
              ]);
              fixInputs.set(key, fixInp);
              fixWraps.set(key, fixWrap);
            }
            btn.addEventListener('click', () => {
              const toggleCell = () => {
                st.pickedNoError = false;
                if (noErrorBtn) noErrorBtn.classList.remove('selected');
                if (st.selectedCells.has(key)) {
                  st.selectedCells.delete(key);
                  btn.classList.remove('selected');
                  if (fixWrap) fixWrap.classList.add('hidden');
                } else {
                  st.selectedCells.add(key);
                  btn.classList.add('selected');
                  if (fixWrap) { fixWrap.classList.remove('hidden'); fixInp?.focus(); }
                }
              };
              if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, toggleCell, { durationMs: 220 });
              else toggleCell();
              ctx.refreshBottomQuestionStrip?.();
            });
            spotButtons.set(key, btn);
            cellWrap.appendChild(btn);
            if (fixWrap) cellWrap.appendChild(fixWrap);
            td.appendChild(cellWrap);
          } else if (d.mode === 'rearrange' && c > 0) {
            const key = `${r}:${c}`;
            const isSrc = st.swapSrc && st.swapSrc.r === r && st.swapSrc.c === c;
            const btn = mk('button', 'mby-diff-cell-btn mby-draggable' + (isSrc ? ' swap-selected' : ''));
            btn.type = 'button';
            btn.draggable = true;
            btn.title = 'Swap horizontally within this row';
            const grip = mk('span', 'mby-rearr-grip', '↔');
            const lbl = mk('span', 'mby-rearr-label');
            lbl.innerHTML = cols[c].html; ctx.renderMathIn(lbl);
            btn.appendChild(grip);
            btn.appendChild(lbl);
            btn.addEventListener('dragstart', e => {
              if (e.dataTransfer) {
                e.dataTransfer.setData('application/x-mby-diff-rearr', JSON.stringify({ r, c }));
                e.dataTransfer.effectAllowed = 'move';
              }
              btn.classList.add('is-dragging');
              setActiveRearrRow(r);
            });
            btn.addEventListener('dragend', () => {
              btn.classList.remove('is-dragging');
              setActiveRearrRow(st.swapSrc ? st.swapSrc.r : null);
            });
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
                setActiveRearrRow(r);
              } else if (st.swapSrc.c === c) {
                st.swapSrc = null;
                btn.classList.remove('swap-selected');
                setActiveRearrRow(null);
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

    if (d.mode === 'spot-wrong' && d.allowNoError) {
      noErrorBtn = mk('button', 'mby-no-error-btn' + (st.pickedNoError ? ' selected' : ''), 'No Error');
      noErrorBtn.type = 'button';
      noErrorBtn.addEventListener('click', () => {
        const doNoErr = () => {
          st.pickedNoError = !st.pickedNoError;
          noErrorBtn.classList.toggle('selected', st.pickedNoError);
          if (st.pickedNoError) {
            st.selectedCells.clear();
            spotButtons.forEach(b => b.classList.remove('selected'));
            fixWraps.forEach(w => w.classList.add('hidden'));
          }
        };
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, doNoErr, { durationMs: 220 });
        else doNoErr();
        ctx.refreshBottomQuestionStrip?.();
      });
      wrap.appendChild(mk('div', 'mby-no-error-row', null, [noErrorBtn]));
    }
    wrap.appendChild(correctionsBox);

    const retryBtn = MBY.helpers.createRetryBtn(() => {
      st.values = {};
      st.fixValues = {};
      st.bankPickedChipIdx = null;
      st.chipBySlot = {};
      st.selectedCells.clear();
      st.pickedNoError = false;
      st.swapSrc = null;
      st.touched = false;
      const oldRearrRows = st.rearrRows;
      st.rearrRows = (d.rowsHtml || []).map((row, rIdx) => {
        const cols = row.slice(1).map((html, offset) => ({ colIdx: offset + 1, html, raw: d.rowsRaw?.[rIdx]?.[offset + 1] ?? '' }));
        const shuffled = d.mode === 'rearrange'
          ? MBY.helpers.shuffleArray(cols, d.shuffleBank !== false, x => x.raw)
          : cols;
        return [{ colIdx: 0, html: row[0], raw: d.rowsRaw?.[rIdx]?.[0] ?? '' }, ...shuffled];
      });
      st.checked = false;
      st.isCorrect = null;
      st.overridden = false;
      setActiveRearrRow(null);
      correctionsBox.classList.add('hidden');
      if (noErrorBtn) noErrorBtn.classList.remove('selected', 'correct', 'wrong');
      bankChips.forEach(c => c.classList.remove('selected', 'used'));
      overrideBtn.classList.add('hidden');
      feedback.textContent = '';
      if (explanationBox) explanationBox.classList.add('hidden');
      retryBtn.classList.add('hidden');
      if (d.mode === 'rearrange' && rearrButtons.size > 0) {
        const oldRectsByRowCol = new Map();
        rearrButtons.forEach((btn, key) => {
          const [rStr, cStr] = key.split(':');
          const oldCell = oldRearrRows?.[Number(rStr)]?.[Number(cStr)];
          if (oldCell) oldRectsByRowCol.set(`${rStr}:${oldCell.colIdx}`, btn.getBoundingClientRect());
        });
        const applyRearrRetry = () => {
          wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
          rearrButtons.forEach((btn, key) => {
            const [rStr, cStr] = key.split(':');
            const cell = st.rearrRows[Number(rStr)]?.[Number(cStr)];
            btn.classList.remove('correct', 'wrong', 'swap-selected');
            const lbl = btn.querySelector('.mby-rearr-label');
            if (cell && lbl) { lbl.innerHTML = cell.html; ctx.renderMathIn(lbl); }
          });
        };
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, applyRearrRetry, { durationMs: 220 });
        else if (typeof animateLayoutHeights === 'function') animateLayoutHeights(scroll, applyRearrRetry, { durationMs: 220 });
        else applyRearrRetry();
        if (typeof flipElementFromRect === 'function') {
          requestAnimationFrame(() => {
            rearrButtons.forEach((btn, key) => {
              const [rStr, cStr] = key.split(':');
              const cell = st.rearrRows[Number(rStr)]?.[Number(cStr)];
              const fromR = cell ? oldRectsByRowCol.get(`${rStr}:${cell.colIdx}`) : null;
              if (fromR) flipElementFromRect(btn, fromR, 240);
            });
          });
        }
      } else if (d.mode === 'fill') {
        const applyFillRetry = () => {
          wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
          blankInputs.forEach((inp, sIdx) => {
            inp.value = '';
            inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
            expectedEls.get(sIdx)?.classList.remove('is-open');
          });
          refreshBankUsed();
        };
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, applyFillRetry, { durationMs: 220 });
        else applyFillRetry();
      } else if (d.mode === 'spot-wrong') {
        const applySpotRetry = () => {
          wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
          spotButtons.forEach(btn => btn.classList.remove('selected', 'correct', 'wrong', 'missed-error'));
          fixInputs.forEach(inp => { inp.value = ''; inp.classList.remove('correct', 'fuzzy-ok', 'wrong'); });
          fixWraps.forEach(w => w.classList.add('hidden'));
        };
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, applySpotRetry, { durationMs: 220 });
        else applySpotRetry();
      } else {
        renderTableBody();
      }
      if (m) { m.isCorrect = null; m.subItemResults = null; }
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
      ctx.refreshBottomQuestionStrip?.();
      requestAnimationFrame(ctx.updateScrollDownHint);
    }, st.checked);

    const runGrade = (deferredAuto = false) => {
      if (deferredAuto && st.checked) return;
      if (deferredAuto) {
        if (d.mode === 'fill') {
          const anyFilled = blankSpecs.some(sc => ((blankInputs.get(sc.slotIndex)?.value ?? st.values[sc.slotIndex] ?? '')).trim().length > 0);
          if (!anyFilled) return;
        } else if (d.mode === 'spot-wrong') {
          if (!st.pickedNoError && st.selectedCells.size === 0) return;
        } else if (d.mode === 'rearrange') {
          if (!st.touched) return;
        }
      }
      let allOk = true, anyFuzzy = false;
      const subResults = [];
      correctionsBox.classList.add('hidden');
      setActiveRearrRow(null);

      if (d.mode === 'fill') {
        const applyFillGrade = () => {
          wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
          (d.specialCells || []).filter(sc => sc.isBlank).forEach(sc => {
            const sIdx = sc.slotIndex, inp = blankInputs.get(sIdx), expEl = expectedEls.get(sIdx);
            const inner = expEl?.firstElementChild;
            const val = inp ? inp.value : (st.values[sIdx] || '');
            st.values[sIdx] = val;
            const verdict = MBY.helpers.evaluateRecallMatch(val, sc.answers || [], d.fuzzy, d.caseSensitive);
            if (inp) inp.classList.remove('correct', 'fuzzy-ok', 'wrong');
            if (verdict === 'exact') { inp?.classList.add('correct'); expEl?.classList.remove('is-open'); }
            else if (verdict === 'fuzzy') { inp?.classList.add('fuzzy-ok'); anyFuzzy = true; if (inner) { inner.innerHTML = 'Accepted: ' + (sc.primaryAnswerHtml || ''); ctx.renderMathIn(inner); expEl.classList.add('is-open'); } }
            else { inp?.classList.add('wrong'); allOk = false; if (inner) { inner.innerHTML = 'Answer: ' + (sc.primaryAnswerHtml || ''); ctx.renderMathIn(inner); expEl.classList.add('is-open'); } }
            const rowLbl = ctx.htmlToPlainText(d.rowsHtml[sc.rowIndex]?.[0] || `Row ${sc.rowIndex + 1}`);
            const colLbl = ctx.htmlToPlainText(d.headersHtml[sc.colIndex] || `Col ${sc.colIndex + 1}`);
            subResults.push({ subItemId: `cell-${sc.rowIndex}-${sc.colIndex}-${sIdx}`, label: `${rowLbl} · ${colLbl}`, passed: verdict !== 'wrong', selectedValue: val });
          });
        };
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, applyFillGrade, { durationMs: 220 });
        else applyFillGrade();
        overrideBtn.classList.toggle('hidden', allOk);
        feedback.textContent = allOk ? (anyFuzzy ? 'Almost Correct!' : 'Correct!') : '';
      } else if (d.mode === 'spot-wrong') {
        wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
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
            const sc = (specialsByCell.get(key) || []).find(x => x.isError);
            const fixInp = fixInputs.get(key);
            btn.classList.remove('correct', 'wrong', 'missed-error');
            fixInp?.classList.remove('correct', 'fuzzy-ok', 'wrong');
            if (sc && sc.isError) {
              let cellPassed = picked;
              if (picked) {
                if (d.requireFix && sc.corrections?.length) {
                  const fixVal = fixInp ? fixInp.value : (st.fixValues[key] || '');
                  st.fixValues[key] = fixVal;
                  const fixVerdict = MBY.helpers.evaluateRecallMatch(fixVal, sc.corrections, d.fuzzy, d.caseSensitive);
                  if (fixVerdict === 'exact') { btn.classList.add('correct'); fixInp?.classList.add('correct'); }
                  else if (fixVerdict === 'fuzzy') { btn.classList.add('correct'); fixInp?.classList.add('fuzzy-ok'); anyFuzzy = true; }
                  else { btn.classList.add('wrong'); fixInp?.classList.add('wrong'); cellPassed = false; allOk = false; }
                } else {
                  btn.classList.add('correct');
                }
              } else {
                btn.classList.add('missed-error');
                cellPassed = false;
                allOk = false;
              }
              if (sc.primaryCorrectionHtml) fixItems.push(sc);
              const rowLbl = ctx.htmlToPlainText(d.rowsHtml[sc.rowIndex]?.[0] || `Row ${sc.rowIndex + 1}`);
              const colLbl = ctx.htmlToPlainText(d.headersHtml[sc.colIndex] || `Col ${sc.colIndex + 1}`);
              subResults.push({ subItemId: `err-${sc.rowIndex}-${sc.colIndex}`, label: `${rowLbl} · ${colLbl}`, passed: cellPassed, selectedValue: picked ? (d.requireFix ? (st.fixValues[key] || 'flagged') : 'flagged') : 'missed' });
            } else if (picked) {
              btn.classList.add('wrong');
              allOk = false;
              subResults.push({ subItemId: `fp-${key}`, label: `Cell ${key}`, passed: false, selectedValue: 'false-positive' });
            }
          });
        }
        if (fixItems.length > 0) {
          correctionsCard.innerHTML = '';
          correctionsCard.appendChild(mk('div', 'mby-diff-corrections-title', 'Corrections'));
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
          correctionsCard.appendChild(ul);
          correctionsBox.classList.remove('hidden');
        }
        overrideBtn.classList.toggle('hidden', allOk || !d.requireFix);
        feedback.textContent = allOk ? (anyFuzzy ? 'Almost Correct!' : 'Correct!') : '';
      } else if (d.mode === 'rearrange') {
        const applyRearrGrade = () => {
          wrap.querySelectorAll('.mby-diff-fix-badge').forEach(el => el.remove());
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
        };
        if (typeof animateTableLayout === 'function') animateTableLayout(tableEl, scroll, applyRearrGrade, { durationMs: 220 });
        else if (typeof animateLayoutHeights === 'function') animateLayoutHeights(scroll, applyRearrGrade, { durationMs: 220 });
        else applyRearrGrade();
        feedback.textContent = allOk ? 'Correct!' : '';
      }

      MBY.helpers.setFeedbackMessage(feedback, feedback.textContent, allOk);
      st.checked = true; st.isCorrect = allOk; st.overridden = false;
      if (m && subResults.length > 0) m.subItemResults = subResults;
      retryBtn.classList.remove('hidden');
      MBY.helpers.recordGradeAttempt(m, allOk);
      if (explanationBox) explanationBox.classList.remove('hidden');
      if (onAnswered) onAnswered();
      requestAnimationFrame(ctx.updateScrollDownHint);
    };
    checkBtn.addEventListener('click', () => runGrade(false));
    ctx.questionGraders?.set(slide.id, runGrade);

    overrideBtn.addEventListener('click', () => {
      st.isCorrect = true; st.overridden = true;
      blankInputs.forEach(inp => { inp.classList.remove('wrong'); inp.classList.add('correct'); });
      fixInputs.forEach(inp => { inp.classList.remove('wrong'); inp.classList.add('correct'); });
      if (m) {
        m.isCorrect = true;
        if (Array.isArray(m.subItemResults)) m.subItemResults = m.subItemResults.map(r => ({ ...r, passed: true }));
      }
      feedback.textContent = 'Marked correct (self-override).';
      feedback.style.color = 'var(--ok)';
      feedback.classList.remove('hidden');
      overrideBtn.classList.add('hidden');
      retryBtn.classList.remove('hidden');
      if (onAnswered) onAnswered();
      ctx.notifyProgressChanged?.();
    });

    MBY.helpers.mountCardTopActions(card, { checkBtn, retryBtn, overrideBtn }, ctx, slide.id);
    card.appendChild(mk('div', 'mby-card-body', null, [wrap, feedback, explanationBox]));
    return card;
  }

  MBY.registerQuestion('diff', {
    label: 'Differentiation',
    graded: true,
    render: buildDiffCard,
    search: (q, parts, ctx) => {
      const d = q.specData;
      if (!d) return;
      if (d.titleHtml) parts.push(ctx.htmlToPlainText(d.titleHtml));
      (d.headersHtml || []).forEach(h => parts.push(ctx.htmlToPlainText(h)));
      (d.rowsHtml || []).forEach(r => r.forEach(c => parts.push(ctx.htmlToPlainText(c).replace(/MBYDIFFSLOT\d+END/g, ' ___ '))));
      (d.specialCells || []).forEach(sc => { if (sc.answers) parts.push(sc.answers.join(' ')); if (sc.corrections) parts.push(sc.corrections.join(' ')); });
      if (d.explanationHtml) parts.push(ctx.htmlToPlainText(d.explanationHtml));
    },
    getFirstLine: (q, ctx) => (q.specData
      ? (ctx.htmlToPlainText(q.specData.titleHtml) || (q.specData.headersHtml || []).map(ctx.htmlToPlainText).join(' · '))
      : ''),
    hasPendingAnswer: (q, ctx) => {
      const st = ctx.gradedStateMap?.get(q.id);
      if (!st) return false;
      return !!(st.checked
        || Object.values(st.values || {}).some(v => String(v || '').trim().length > 0)
        || st.pickedNoError
        || st.selectedCells?.size > 0
        || st.touched);
    },
    summarizeAnswer: q => {
      const d = q.specData;
      if (!d) return { answer: '', explanationHtml: '' };
      const cells = (d.specialCells || []).map(sc => {
        const vals = sc.isBlank ? sc.answers : sc.corrections;
        return `Row ${sc.rowIndex + 1}, Col ${sc.colIndex + 1}: ${(vals || []).join(' / ')}`;
      });
      return { answer: cells.join('; ') || 'See completed table', explanationHtml: d.explanationHtml || '' };
    }
  });
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
