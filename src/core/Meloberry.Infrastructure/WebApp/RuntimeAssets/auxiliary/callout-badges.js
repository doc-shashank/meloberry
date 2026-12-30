(function (MBY) {
  const SVG_NS = 'http://www.w3.org/2000/svg';
  const BADGE_RADIUS = 11;
  const BADGE_OFFSET = 18;
  const MIN_BADGE_DIST = 26;

  function clamp(v, lo, hi) {
    return Math.max(lo, Math.min(hi, v));
  }

  function circleIntersectsRect(cx, cy, r, rc) {
    const qx = clamp(cx, rc.x, rc.x + rc.w);
    const qy = clamp(cy, rc.y, rc.y + rc.h);
    const dx = cx - qx;
    const dy = cy - qy;
    return (dx * dx + dy * dy) < (r * r);
  }

  function closestRectAnchor(cx, cy, rc) {
    const x1 = rc.x, y1 = rc.y, x2 = rc.x + rc.w, y2 = rc.y + rc.h;
    const qx = clamp(cx, x1, x2);
    const qy = clamp(cy, y1, y2);
    if (cx >= x1 && cx <= x2 && cy >= y1 && cy <= y2) {
      const dL = cx - x1, dR = x2 - cx, dT = cy - y1, dB = y2 - cy;
      const m = Math.min(dL, dR, dT, dB);
      if (m === dL) return { x: x1, y: cy };
      if (m === dR) return { x: x2, y: cy };
      if (m === dT) return { x: cx, y: y1 };
      return { x: cx, y: y2 };
    }
    return { x: qx, y: qy };
  }

  function effectiveRectsOf(item) {
    if (Array.isArray(item.rects) && item.rects.length > 0) {
      return item.rects.filter(r => Array.isArray(r) && r.length === 4);
    }
    if (typeof item.x === 'number' && typeof item.y === 'number' && typeof item.w === 'number' && typeof item.h === 'number') {
      return [[item.x, item.y, item.w, item.h]];
    }
    return [];
  }

  function createCalloutOverlay(stageEl, frameEl, imgEl, items) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('class', 'mby-callout-leaders');
    svg.setAttribute('aria-hidden', 'true');
    stageEl.appendChild(svg);

    const leaderGroupMap = new Map();
    const stateMap = new Map();

    function applyClasses(id) {
      const st = stateMap.get(id) || {};
      const item = items.find(it => it.id === id);
      const grp = leaderGroupMap.get(id);
      const targets = [];
      if (item?.badgeEl) targets.push(item.badgeEl);
      if (grp) targets.push(grp);
      if (Array.isArray(item?.rectEls)) targets.push(...item.rectEls);
      for (const el of targets) {
        el.classList.toggle('active', !!st.active);
        el.classList.toggle('hover', !!st.hover);
        el.classList.toggle('revealed', !!st.revealed);
        el.classList.toggle('correct', !!st.correct);
        el.classList.toggle('wrong', !!st.wrong);
      }
    }

    function layout() {
      const frameW = imgEl.clientWidth;
      const frameH = imgEl.clientHeight;
      if (frameW < 8 || frameH < 8) return;

      const padX = frameEl.offsetLeft;
      const padY = frameEl.offsetTop;
      const stageW = stageEl.clientWidth || (frameW + padX * 2);
      const stageH = stageEl.clientHeight || (frameH + padY * 2);

      svg.setAttribute('viewBox', `0 0 ${stageW} ${stageH}`);
      while (svg.firstChild) svg.removeChild(svg.firstChild);
      leaderGroupMap.clear();

      const allPxRects = [];
      const itemPx = items.map(it => {
        const pxRects = it.rects.map(r => {
          const rc = {
            x: padX + r[0] * frameW,
            y: padY + r[1] * frameH,
            w: r[2] * frameW,
            h: r[3] * frameH
          };
          allPxRects.push(rc);
          return rc;
        });
        return { it, pxRects };
      });

      const minX = BADGE_RADIUS + 2;
      const maxX = Math.max(minX, stageW - BADGE_RADIUS - 2);
      const minY = BADGE_RADIUS + 2;
      const maxY = Math.max(minY, stageH - BADGE_RADIUS - 2);

      const placed = itemPx.map(({ it, pxRects }) => {
        if (pxRects.length === 0) return { it, pxRects, cx: minX, cy: minY };
        let primary = pxRects[0];
        let gx = 0, gy = 0;
        for (const rc of pxRects) {
          if (rc.y < primary.y) primary = rc;
          gx += rc.x + rc.w * 0.5;
          gy += rc.y + rc.h * 0.5;
        }
        gx /= pxRects.length;
        gy /= pxRects.length;

        const mx = primary.x + primary.w * 0.5;
        const my = primary.y + primary.h * 0.5;
        const candidates = [
          { x: mx, y: primary.y - BADGE_OFFSET },
          { x: primary.x - BADGE_OFFSET, y: my },
          { x: primary.x + primary.w + BADGE_OFFSET, y: my },
          { x: mx, y: primary.y + primary.h + BADGE_OFFSET },
          { x: primary.x - BADGE_OFFSET * 0.85, y: primary.y - BADGE_OFFSET * 0.85 },
          { x: primary.x + primary.w + BADGE_OFFSET * 0.85, y: primary.y - BADGE_OFFSET * 0.85 },
          { x: primary.x - BADGE_OFFSET * 0.85, y: primary.y + primary.h + BADGE_OFFSET * 0.85 },
          { x: primary.x + primary.w + BADGE_OFFSET * 0.85, y: primary.y + primary.h + BADGE_OFFSET * 0.85 }
        ];
        if (pxRects.length > 1) {
          candidates.push({ x: gx, y: primary.y - BADGE_OFFSET });
        }

        let best = candidates[0];
        let bestScore = Infinity;
        for (const c of candidates) {
          let score = Math.hypot(c.x - gx, c.y - gy) * 0.25;
          if (c.x < minX || c.x > maxX || c.y < minY || c.y > maxY) score += 200;
          for (const rc of allPxRects) {
            if (circleIntersectsRect(c.x, c.y, BADGE_RADIUS + 2, rc)) score += 1000;
          }
          const inGutter = (c.x < padX || c.x > padX + frameW || c.y < padY || c.y > padY + frameH);
          if (inGutter) score -= 12;
          if (score < bestScore) {
            bestScore = score;
            best = c;
          }
        }
        return {
          it,
          pxRects,
          cx: clamp(best.x, minX, maxX),
          cy: clamp(best.y, minY, maxY)
        };
      });

      for (let iter = 0; iter < 8; iter++) {
        for (let i = 0; i < placed.length; i++) {
          for (let j = i + 1; j < placed.length; j++) {
            const a = placed[i], b = placed[j];
            const dx = b.cx - a.cx;
            const dy = b.cy - a.cy;
            const dist = Math.hypot(dx, dy);
            if (dist < MIN_BADGE_DIST) {
              const push = (MIN_BADGE_DIST - dist) * 0.52;
              const ux = dist > 0.001 ? dx / dist : 1;
              const uy = dist > 0.001 ? dy / dist : 0;
              a.cx = clamp(a.cx - ux * push, minX, maxX);
              a.cy = clamp(a.cy - uy * push, minY, maxY);
              b.cx = clamp(b.cx + ux * push, minX, maxX);
              b.cy = clamp(b.cy + uy * push, minY, maxY);
            }
          }
        }
      }

      for (const p of placed) {
        if (p.it.badgeEl) {
          p.it.badgeEl.style.left = p.cx.toFixed(1) + 'px';
          p.it.badgeEl.style.top = p.cy.toFixed(1) + 'px';
        }
        const g = document.createElementNS(SVG_NS, 'g');
        g.setAttribute('class', 'mby-callout-leader-group');
        for (const rc of p.pxRects) {
          const anchor = closestRectAnchor(p.cx, p.cy, rc);
          const dx = anchor.x - p.cx;
          const dy = anchor.y - p.cy;
          const dist = Math.hypot(dx, dy);
          if (dist > BADGE_RADIUS + 1) {
            const sx = p.cx + (dx / dist) * BADGE_RADIUS;
            const sy = p.cy + (dy / dist) * BADGE_RADIUS;
            const line = document.createElementNS(SVG_NS, 'line');
            line.setAttribute('class', 'mby-callout-line');
            line.setAttribute('x1', sx.toFixed(1));
            line.setAttribute('y1', sy.toFixed(1));
            line.setAttribute('x2', anchor.x.toFixed(1));
            line.setAttribute('y2', anchor.y.toFixed(1));
            g.appendChild(line);

            const dot = document.createElementNS(SVG_NS, 'circle');
            dot.setAttribute('class', 'mby-callout-dot');
            dot.setAttribute('cx', anchor.x.toFixed(1));
            dot.setAttribute('cy', anchor.y.toFixed(1));
            dot.setAttribute('r', '2.5');
            g.appendChild(dot);
          }
        }
        svg.appendChild(g);
        leaderGroupMap.set(p.it.id, g);
        applyClasses(p.it.id);
      }
    }

    imgEl.addEventListener('load', () => requestAnimationFrame(layout));
    if (typeof ResizeObserver !== 'undefined') {
      const ro = new ResizeObserver(() => layout());
      ro.observe(frameEl);
    }
    requestAnimationFrame(layout);

    return {
      layout,
      setSlotState(id, patch) {
        const cur = stateMap.get(id) || {};
        stateMap.set(id, Object.assign(cur, patch));
        applyClasses(id);
      },
      clearAllStates(keys) {
        for (const it of items) {
          const cur = stateMap.get(it.id) || {};
          for (const k of keys) cur[k] = false;
          stateMap.set(it.id, cur);
          applyClasses(it.id);
        }
      }
    };
  }

  MBY.helpers.effectiveRectsOf = effectiveRectsOf;
  MBY.helpers.createCalloutOverlay = createCalloutOverlay;
})(window.MBY = window.MBY || { blocks: {}, questions: {}, helpers: {}, search: {}, blockSearch: {}, gradedKinds: {}, kindLabels: {} });
