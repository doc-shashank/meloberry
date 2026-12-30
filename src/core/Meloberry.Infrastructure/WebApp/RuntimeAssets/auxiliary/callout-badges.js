(function (MBY) {
  const SVG_NS = 'http://www.w3.org/2000/svg';
  const BADGE_RADIUS = 11;
  const MIN_BADGE_DIST = 28;
  const INK_GRID_W = 120;
  const INK_GRID_H = 90;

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

  function segmentIntersectsRect(x1, y1, x2, y2, rc) {
    const minX = rc.x, maxX = rc.x + rc.w, minY = rc.y, maxY = rc.y + rc.h;
    if (Math.max(x1, x2) < minX || Math.min(x1, x2) > maxX ||
        Math.max(y1, y2) < minY || Math.min(y1, y2) > maxY) {
      return false;
    }
    const dx = x2 - x1, dy = y2 - y1;
    let t0 = 0, t1 = 1;
    const p = [-dx, dx, -dy, dy];
    const q = [x1 - minX, maxX - x1, y1 - minY, maxY - y1];
    for (let i = 0; i < 4; i++) {
      if (Math.abs(p[i]) < 1e-6) {
        if (q[i] < 0) return false;
      } else {
        const t = q[i] / p[i];
        if (p[i] < 0) {
          if (t > t1) return false;
          if (t > t0) t0 = t;
        } else {
          if (t < t0) return false;
          if (t < t1) t1 = t;
        }
      }
    }
    return t0 <= t1;
  }

  function buildInkGrid(imgEl) {
    if (!imgEl || !imgEl.complete || imgEl.naturalWidth < 4 || imgEl.naturalHeight < 4) return null;
    try {
      const c = document.createElement('canvas');
      c.width = INK_GRID_W;
      c.height = INK_GRID_H;
      const g = c.getContext('2d', { willReadFrequently: true });
      if (!g) return null;
      g.fillStyle = '#ffffff';
      g.fillRect(0, 0, INK_GRID_W, INK_GRID_H);
      g.drawImage(imgEl, 0, 0, INK_GRID_W, INK_GRID_H);
      const data = g.getImageData(0, 0, INK_GRID_W, INK_GRID_H).data;
      const lum = new Float32Array(INK_GRID_W * INK_GRID_H);
      for (let i = 0, p = 0; i < lum.length; i++, p += 4) {
        lum[i] = 0.299 * data[p] + 0.587 * data[p + 1] + 0.114 * data[p + 2];
      }
      const ink = new Float32Array(INK_GRID_W * INK_GRID_H);
      for (let y = 0; y < INK_GRID_H; y++) {
        for (let x = 0; x < INK_GRID_W; x++) {
          const idx = y * INK_GRID_W + x;
          const L = lum[idx];
          const gx = x > 0 ? Math.abs(L - lum[idx - 1]) : 0;
          const gy = y > 0 ? Math.abs(L - lum[idx - INK_GRID_W]) : 0;
          const edge = gx + gy;
          let v = 0;
          if (L < 145) v = Math.max(v, (145 - L) / 145);
          if (edge > 34) v = Math.max(v, Math.min(1, (edge - 34) / 70));
          ink[idx] = v;
        }
      }
      return ink;
    } catch {
      return null;
    }
  }

  function sampleInkCircle(ink, cx, cy, r, padX, padY, frameW, frameH) {
    if (!ink || frameW < 4 || frameH < 4) return 0;
    if (cx + r <= padX || cx - r >= padX + frameW || cy + r <= padY || cy - r >= padY + frameH) return 0;
    const x0 = clamp(Math.floor(((cx - r - padX) / frameW) * INK_GRID_W), 0, INK_GRID_W - 1);
    const x1 = clamp(Math.ceil(((cx + r - padX) / frameW) * INK_GRID_W), 0, INK_GRID_W - 1);
    const y0 = clamp(Math.floor(((cy - r - padY) / frameH) * INK_GRID_H), 0, INK_GRID_H - 1);
    const y1 = clamp(Math.ceil(((cy + r - padY) / frameH) * INK_GRID_H), 0, INK_GRID_H - 1);
    let sum = 0, maxV = 0, count = 0;
    for (let y = y0; y <= y1; y++) {
      for (let x = x0; x <= x1; x++) {
        const v = ink[y * INK_GRID_W + x];
        sum += v;
        if (v > maxV) maxV = v;
        count++;
      }
    }
    return count > 0 ? (sum / count) * 0.7 + maxV * 0.3 : 0;
  }

  function sampleInkSegment(ink, x1, y1, x2, y2, padX, padY, frameW, frameH) {
    if (!ink || frameW < 4 || frameH < 4) return 0;
    const dist = Math.hypot(x2 - x1, y2 - y1);
    if (dist < 6) return 0;
    const steps = Math.max(2, Math.min(40, Math.ceil(dist / 6)));
    let acc = 0;
    for (let s = 1; s < steps; s++) {
      const t = s / steps;
      const px = x1 + (x2 - x1) * t;
      const py = y1 + (y2 - y1) * t;
      if (px < padX || px > padX + frameW || py < padY || py > padY + frameH) continue;
      const gx = clamp(Math.floor(((px - padX) / frameW) * INK_GRID_W), 0, INK_GRID_W - 1);
      const gy = clamp(Math.floor(((py - padY) / frameH) * INK_GRID_H), 0, INK_GRID_H - 1);
      acc += ink[gy * INK_GRID_W + gx];
    }
    return acc / steps;
  }

  function pickAnchorForRect(cx, cy, rc) {
    const x1 = rc.x, y1 = rc.y, x2 = rc.x + rc.w, y2 = rc.y + rc.h;
    const qx = clamp(cx, x1, x2);
    const qy = clamp(cy, y1, y2);
    if (cx >= x1 && cx <= x2 && cy >= y1 && cy <= y2) {
      const dL = cx - x1, dR = x2 - cx, dT = cy - y1, dB = y2 - cy;
      const m = Math.min(dL, dR, dT, dB);
      if (m === dL) return { x: x1, y: cy, side: 'left' };
      if (m === dR) return { x: x2, y: cy, side: 'right' };
      if (m === dT) return { x: cx, y: y1, side: 'top' };
      return { x: cx, y: y2, side: 'bottom' };
    }
    let side = 'left';
    if (cx < x1) side = 'left';
    else if (cx > x2) side = 'right';
    else if (cy < y1) side = 'top';
    else side = 'bottom';
    return { x: qx, y: qy, side };
  }

  function scorePolyline(pts, avoidPxRects, foreignSlotRects, ink, padX, padY, frameW, frameH) {
    let cost = 0;
    for (let i = 0; i < pts.length - 1; i++) {
      const a = pts[i], b = pts[i + 1];
      const segLen = Math.hypot(b.x - a.x, b.y - a.y);
      if (segLen < 1) continue;
      // Shorten the very last segment by 3px so touching the target rect edge does not false-trigger
      const trimEnd = (i === pts.length - 2 && segLen > 5) ? (segLen - 3) / segLen : 1;
      const ex = a.x + (b.x - a.x) * trimEnd;
      const ey = a.y + (b.y - a.y) * trimEnd;

      cost += segLen * 0.35;
      for (const rc of avoidPxRects) {
        if (segmentIntersectsRect(a.x, a.y, ex, ey, rc)) cost += 4200;
      }
      for (const rc of foreignSlotRects) {
        if (segmentIntersectsRect(a.x, a.y, ex, ey, rc)) cost += 1800;
      }
      cost += sampleInkSegment(ink, a.x, a.y, ex, ey, padX, padY, frameW, frameH) * 950;
    }
    if (pts.length > 2) cost += 6;
    return cost;
  }

  function routeLeaderToRect(cx, cy, rc, avoidPxRects, foreignSlotRects, ink, padX, padY, frameW, frameH) {
    const anchor = pickAnchorForRect(cx, cy, rc);
    const ax = anchor.x, ay = anchor.y;
    const candidates = [
      [{ x: cx, y: cy }, { x: ax, y: ay }],
      [{ x: cx, y: cy }, { x: ax, y: cy }, { x: ax, y: ay }],
      [{ x: cx, y: cy }, { x: cx, y: ay }, { x: ax, y: ay }]
    ];

    // Add outer-gutter channel routes so leaders travel through clean margin whitespace before entering
    const leftCh = Math.max(4, padX - 10);
    const rightCh = padX + frameW + 10;
    const topCh = Math.max(4, padY - 10);
    const botCh = padY + frameH + 10;

    if (cx <= padX) {
      candidates.push([{ x: cx, y: cy }, { x: leftCh, y: cy }, { x: leftCh, y: ay }, { x: ax, y: ay }]);
      candidates.push([{ x: cx, y: cy }, { x: cx, y: rc.y + rc.h * 0.5 }, { x: rc.x, y: rc.y + rc.h * 0.5 }]);
    } else if (cx >= padX + frameW) {
      candidates.push([{ x: cx, y: cy }, { x: rightCh, y: cy }, { x: rightCh, y: ay }, { x: ax, y: ay }]);
      candidates.push([{ x: cx, y: cy }, { x: cx, y: rc.y + rc.h * 0.5 }, { x: rc.x + rc.w, y: rc.y + rc.h * 0.5 }]);
    } else if (cy <= padY) {
      candidates.push([{ x: cx, y: cy }, { x: cx, y: topCh }, { x: ax, y: topCh }, { x: ax, y: ay }]);
    } else if (cy >= padY + frameH) {
      candidates.push([{ x: cx, y: cy }, { x: cx, y: botCh }, { x: ax, y: botCh }, { x: ax, y: ay }]);
    }

    // Also test entering left/right/top/bottom midpoints via angled dogleg
    const midY = rc.y + rc.h * 0.5;
    const midX = rc.x + rc.w * 0.5;
    if (cx < rc.x) {
      candidates.push([{ x: cx, y: cy }, { x: Math.min(cx + 14, rc.x - 6), y: midY }, { x: rc.x, y: midY }]);
    } else if (cx > rc.x + rc.w) {
      candidates.push([{ x: cx, y: cy }, { x: Math.max(cx - 14, rc.x + rc.w + 6), y: midY }, { x: rc.x + rc.w, y: midY }]);
    }
    if (cy < rc.y) {
      candidates.push([{ x: cx, y: cy }, { x: midX, y: Math.min(cy + 14, rc.y - 6) }, { x: midX, y: rc.y }]);
    } else if (cy > rc.y + rc.h) {
      candidates.push([{ x: cx, y: cy }, { x: midX, y: Math.max(cy - 14, rc.y + rc.h + 6) }, { x: midX, y: rc.y + rc.h }]);
    }

    let bestPts = candidates[0];
    let bestCost = Infinity;
    for (const pts of candidates) {
      const c = scorePolyline(pts, avoidPxRects, foreignSlotRects, ink, padX, padY, frameW, frameH);
      if (c < bestCost) {
        bestCost = c;
        bestPts = pts;
      }
    }
    return { pts: bestPts, cost: bestCost };
  }

  function buildRoundedSvgPath(rawPts) {
    if (!rawPts || rawPts.length < 2) return '';
    // Deduplicate consecutive identical points
    const pts = [rawPts[0]];
    for (let i = 1; i < rawPts.length; i++) {
      const prev = pts[pts.length - 1];
      if (Math.hypot(rawPts[i].x - prev.x, rawPts[i].y - prev.y) > 1.5) {
        pts.push(rawPts[i]);
      }
    }
    if (pts.length < 2) return '';

    // Clip first segment start at BADGE_RADIUS from badge center
    const d0x = pts[1].x - pts[0].x;
    const d0y = pts[1].y - pts[0].y;
    const d0 = Math.hypot(d0x, d0y);
    if (d0 <= BADGE_RADIUS + 1) return '';
    const startPt = {
      x: pts[0].x + (d0x / d0) * BADGE_RADIUS,
      y: pts[0].y + (d0y / d0) * BADGE_RADIUS
    };
    const pathPts = [startPt, ...pts.slice(1)];

    let d = `M ${pathPts[0].x.toFixed(1)} ${pathPts[0].y.toFixed(1)}`;
    for (let i = 1; i < pathPts.length - 1; i++) {
      const prev = pathPts[i - 1], cur = pathPts[i], next = pathPts[i + 1];
      const len1 = Math.hypot(cur.x - prev.x, cur.y - prev.y);
      const len2 = Math.hypot(next.x - cur.x, next.y - cur.y);
      const r = Math.min(7, len1 * 0.4, len2 * 0.4);
      if (r < 1.5) {
        d += ` L ${cur.x.toFixed(1)} ${cur.y.toFixed(1)}`;
      } else {
        const p1x = cur.x - ((cur.x - prev.x) / len1) * r;
        const p1y = cur.y - ((cur.y - prev.y) / len1) * r;
        const p2x = cur.x + ((next.x - cur.x) / len2) * r;
        const p2y = cur.y + ((next.y - cur.y) / len2) * r;
        d += ` L ${p1x.toFixed(1)} ${p1y.toFixed(1)} Q ${cur.x.toFixed(1)} ${cur.y.toFixed(1)} ${p2x.toFixed(1)} ${p2y.toFixed(1)}`;
      }
    }
    const last = pathPts[pathPts.length - 1];
    d += ` L ${last.x.toFixed(1)} ${last.y.toFixed(1)}`;
    return d;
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

  function createCalloutOverlay(stageEl, frameEl, imgEl, items, options) {
    const svg = document.createElementNS(SVG_NS, 'svg');
    svg.setAttribute('class', 'mby-callout-leaders');
    svg.setAttribute('aria-hidden', 'true');
    stageEl.appendChild(svg);

    const rawAvoidRects = Array.isArray(options?.avoidRects)
      ? options.avoidRects.filter(r => Array.isArray(r) && r.length === 4)
      : [];

    const leaderGroupMap = new Map();
    const stateMap = new Map();
    let cachedInk = null;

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

      if (!cachedInk && imgEl.complete && imgEl.naturalWidth > 0) {
        cachedInk = buildInkGrid(imgEl);
      }

      const padX = frameEl.offsetLeft;
      const padY = frameEl.offsetTop;
      const stageW = stageEl.clientWidth || (frameW + padX * 2);
      const stageH = stageEl.clientHeight || (frameH + padY * 2);

      svg.setAttribute('viewBox', `0 0 ${stageW} ${stageH}`);
      while (svg.firstChild) svg.removeChild(svg.firstChild);
      leaderGroupMap.clear();

      const allSlotPxRects = [];
      const itemPx = items.map(it => {
        const pxRects = it.rects.map(r => {
          const rc = {
            x: padX + r[0] * frameW,
            y: padY + r[1] * frameH,
            w: r[2] * frameW,
            h: r[3] * frameH
          };
          allSlotPxRects.push({ id: it.id, rc });
          return rc;
        });
        return { it, pxRects };
      });

      const avoidPxRects = rawAvoidRects.map(r => ({
        x: padX + r[0] * frameW - 3,
        y: padY + r[1] * frameH - 3,
        w: r[2] * frameW + 6,
        h: r[3] * frameH + 6
      }));

      const minX = BADGE_RADIUS + 2;
      const maxX = Math.max(minX, stageW - BADGE_RADIUS - 2);
      const minY = BADGE_RADIUS + 2;
      const maxY = Math.max(minY, stageH - BADGE_RADIUS - 2);

      const leftGutterX = clamp(padX * 0.5, minX, maxX);
      const rightGutterX = clamp(padX + frameW + (stageW - padX - frameW) * 0.5, minX, maxX);
      const topGutterY = clamp(padY * 0.5, minY, maxY);
      const botGutterY = clamp(padY + frameH + (stageH - padY - frameH) * 0.5, minY, maxY);

      const placed = itemPx.map(({ it, pxRects }) => {
        if (pxRects.length === 0) return { it, pxRects, cx: minX, cy: minY, foreignRects: [] };

        const foreignRects = allSlotPxRects.filter(e => e.id !== it.id).map(e => e.rc);
        let bx1 = Infinity, by1 = Infinity, bx2 = -Infinity, by2 = -Infinity;
        let gx = 0, gy = 0;
        for (const rc of pxRects) {
          bx1 = Math.min(bx1, rc.x);
          by1 = Math.min(by1, rc.y);
          bx2 = Math.max(bx2, rc.x + rc.w);
          by2 = Math.max(by2, rc.y + rc.h);
          gx += rc.x + rc.w * 0.5;
          gy += rc.y + rc.h * 0.5;
        }
        gx /= pxRects.length;
        gy /= pxRects.length;
        const primary = pxRects.reduce((best, r) => (r.y < best.y ? r : best), pxRects[0]);
        const pmx = primary.x + primary.w * 0.5;
        const pmy = primary.y + primary.h * 0.5;

        const candidates = [
          // Outer article whitespace / margin candidates (preferred)
          { x: leftGutterX, y: clamp(gy, padY + 6, padY + frameH - 6) },
          { x: leftGutterX, y: clamp(by1 + 10, padY + 6, padY + frameH - 6) },
          { x: rightGutterX, y: clamp(gy, padY + 6, padY + frameH - 6) },
          { x: rightGutterX, y: clamp(by1 + 10, padY + 6, padY + frameH - 6) },
          { x: clamp(gx, padX + 8, padX + frameW - 8), y: topGutterY },
          { x: clamp(bx1 - 16, minX, maxX), y: topGutterY },
          { x: clamp(bx2 + 16, minX, maxX), y: topGutterY },
          { x: clamp(gx, padX + 8, padX + frameW - 8), y: botGutterY },
          { x: clamp(bx1 - 16, minX, maxX), y: botGutterY },
          { x: clamp(bx2 + 16, minX, maxX), y: botGutterY },
          // Clean near-box interior whitespace candidates (for deeply centered boxes)
          { x: pmx, y: primary.y - 22 },
          { x: pmx, y: primary.y + primary.h + 22 },
          { x: primary.x - 22, y: pmy },
          { x: primary.x + primary.w + 22, y: pmy },
          { x: primary.x - 20, y: primary.y - 18 },
          { x: primary.x + primary.w + 20, y: primary.y - 18 },
          { x: primary.x - 20, y: primary.y + primary.h + 18 },
          { x: primary.x + primary.w + 20, y: primary.y + primary.h + 18 }
        ];

        let best = candidates[0];
        let bestScore = Infinity;

        for (const rawC of candidates) {
          const cx = clamp(rawC.x, minX, maxX);
          const cy = clamp(rawC.y, minY, maxY);
          let score = 0;

          for (const rc of avoidPxRects) {
            if (circleIntersectsRect(cx, cy, BADGE_RADIUS + 3, rc)) score += 15000;
          }
          for (const entry of allSlotPxRects) {
            if (circleIntersectsRect(cx, cy, BADGE_RADIUS + 3, entry.rc)) score += 12000;
          }
          score += sampleInkCircle(cachedInk, cx, cy, BADGE_RADIUS + 3, padX, padY, frameW, frameH) * 5200;

          const inOuterGutter = (cx <= padX - 2 || cx >= padX + frameW + 2 || cy <= padY - 2 || cy >= padY + frameH + 2);
          if (inOuterGutter) score -= 140;

          // Include leader routing cost to all rects of this slot
          for (const rc of pxRects) {
            const routed = routeLeaderToRect(cx, cy, rc, avoidPxRects, foreignRects, cachedInk, padX, padY, frameW, frameH);
            score += routed.cost;
          }

          if (score < bestScore) {
            bestScore = score;
            best = { x: cx, y: cy };
          }
        }

        return { it, pxRects, foreignRects, cx: best.x, cy: best.y };
      });

      // Pairwise badge repulsion keeping gutter badges neatly aligned in their margin lane
      for (let iter = 0; iter < 10; iter++) {
        for (let i = 0; i < placed.length; i++) {
          for (let j = i + 1; j < placed.length; j++) {
            const a = placed[i], b = placed[j];
            const dx = b.cx - a.cx;
            const dy = b.cy - a.cy;
            const dist = Math.hypot(dx, dy);
            if (dist < MIN_BADGE_DIST) {
              const push = (MIN_BADGE_DIST - dist) * 0.54;
              const bothVertGutter =
                (a.cx <= padX && b.cx <= padX) ||
                (a.cx >= padX + frameW && b.cx >= padX + frameW);
              const bothHorizGutter =
                (a.cy <= padY && b.cy <= padY) ||
                (a.cy >= padY + frameH && b.cy >= padY + frameH);
              let ux, uy;
              if (bothVertGutter) {
                ux = 0;
                uy = dy >= 0 ? 1 : -1;
              } else if (bothHorizGutter) {
                ux = dx >= 0 ? 1 : -1;
                uy = 0;
              } else {
                ux = dist > 0.001 ? dx / dist : 1;
                uy = dist > 0.001 ? dy / dist : 0;
              }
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
          const routed = routeLeaderToRect(p.cx, p.cy, rc, avoidPxRects, p.foreignRects, cachedInk, padX, padY, frameW, frameH);
          const dStr = buildRoundedSvgPath(routed.pts);
          if (dStr) {
            const pathEl = document.createElementNS(SVG_NS, 'path');
            pathEl.setAttribute('class', 'mby-callout-line');
            pathEl.setAttribute('d', dStr);
            g.appendChild(pathEl);

            const endPt = routed.pts[routed.pts.length - 1];
            const dot = document.createElementNS(SVG_NS, 'circle');
            dot.setAttribute('class', 'mby-callout-dot');
            dot.setAttribute('cx', endPt.x.toFixed(1));
            dot.setAttribute('cy', endPt.y.toFixed(1));
            dot.setAttribute('r', '2.5');
            g.appendChild(dot);
          }
        }
        svg.appendChild(g);
        leaderGroupMap.set(p.it.id, g);
        applyClasses(p.it.id);
      }
    }

    imgEl.addEventListener('load', () => {
      cachedInk = buildInkGrid(imgEl);
      requestAnimationFrame(layout);
    });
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
