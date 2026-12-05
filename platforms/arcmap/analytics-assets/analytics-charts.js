(function (global) {
  'use strict';
  const PALETTE = [
    '#2563eb', '#10b981', '#f59e0b', '#ef4444', '#8b5cf6',
    '#06b6d4', '#ec4899', '#84cc16', '#f97316', '#6366f1',
    '#14b8a6', '#eab308'
  ];

  function el(tag, attrs = {}, text = null) {
    const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [k, v] of Object.entries(attrs)) {
      if (v !== undefined && v !== null) node.setAttribute(k, String(v));
    }
    if (text !== null) node.textContent = text;
    return node;
  }

  function fmt(v) {
    if (v === null || v === undefined || Number.isNaN(v)) return '';
    if (typeof v !== 'number') return String(v);
    if (Math.abs(v) >= 10000) return v.toLocaleString('en-US', { maximumFractionDigits: 1 });
    if (Math.abs(v) >= 10) return Number(v.toFixed(2)).toString();
    return Number(v.toFixed(4)).toString();
  }

  function trunc(s, n = 14) {
    s = String(s ?? '');
    return s.length > n ? s.slice(0, n - 1) + '…' : s;
  }

  function ticks(minVal, maxVal, count = 5) {
    if (minVal === maxVal) return [minVal, minVal + 1];
    const span = maxVal - minVal;
    const raw = span / Math.max(1, count);
    const mag = Math.pow(10, Math.floor(Math.log10(raw)));
    const norm = raw / mag;
    const step = (norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10) * mag;
    const start = Math.floor(minVal / step) * step;
    const end = Math.ceil(maxVal / step) * step;
    const out = [];
    for (let v = start; v <= end + step * 0.25; v += step) out.push(Number(v.toFixed(8)));
    return out;
  }

  function bindInteractive(node, html, onClick, hoverGroup) {
    node.style.cursor = onClick ? 'pointer' : 'default';
    node.addEventListener('mousemove', e => {
      if (hoverGroup) hoverGroup(true);
      global.AnalyticsTip.show(e.clientX, e.clientY, html);
    });
    node.addEventListener('mouseleave', () => {
      if (hoverGroup) hoverGroup(false);
      global.AnalyticsTip.hide();
    });
    if (onClick) node.addEventListener('click', onClick);
  }

  function drawAxes(svg, x0, y0, w, h, xTicks, yTicks, xLabel, yLabel) {
    // Grid & Y labels
    const yMin = yTicks[0], yMax = yTicks[yTicks.length - 1];
    const ySpan = (yMax - yMin) || 1;
    for (const t of yTicks) {
      const py = y0 + h - ((t - yMin) / ySpan) * h;
      svg.appendChild(el('line', { x1: x0, y1: py, x2: x0 + w, y2: py, stroke: '#e2e8f0', 'stroke-dasharray': t === 0 ? '' : '3,3' }));
      svg.appendChild(el('text', { x: x0 - 8, y: py + 4, 'text-anchor': 'end', fill: '#64748b', 'font-size': 11 }, fmt(t)));
    }
    svg.appendChild(el('line', { x1: x0, y1: y0, x2: x0, y2: y0 + h, stroke: '#94a3b8' }));
    svg.appendChild(el('line', { x1: x0, y1: y0 + h, x2: x0 + w, y2: y0 + h, stroke: '#94a3b8' }));
    if (xLabel) svg.appendChild(el('text', { x: x0 + w / 2, y: y0 + h + 40, 'text-anchor': 'middle', fill: '#475569', 'font-size': 12 }, xLabel));
    if (yLabel) svg.appendChild(el('text', { x: 16, y: y0 + h / 2, transform: `rotate(-90 16 ${y0 + h / 2})`, 'text-anchor': 'middle', fill: '#475569', 'font-size': 12 }, yLabel));
    return { yMin, ySpan };
  }

  function renderSankey(svg, chart, W, H, onLocate) {
    const padX = 150, padY = 34, usableW = Math.max(120, W - padX * 2), usableH = Math.max(140, H - padY * 2);
    const leftNodes = chart.nodes.filter(n => n.id.startsWith('A:'));
    const rightNodes = chart.nodes.filter(n => n.id.startsWith('B:'));
    const valMapL = {}, valMapR = {};
    leftNodes.forEach(n => valMapL[n.id] = 0);
    rightNodes.forEach(n => valMapR[n.id] = 0);
    chart.links.forEach(l => {
      valMapL[l.source] = (valMapL[l.source] || 0) + l.value;
      valMapR[l.target] = (valMapR[l.target] || 0) + l.value;
    });
    const activeL = leftNodes.filter(n => valMapL[n.id] > 0);
    const activeR = rightNodes.filter(n => valMapR[n.id] > 0);
    const colorMap = {};
    let ci = 0;
    chart.nodes.forEach(n => {
      if (!colorMap[n.group]) colorMap[n.group] = PALETTE[ci++ % PALETTE.length];
    });

    function layoutColumn(nodes, valMap, x) {
      const gap = Math.min(14, Math.max(4, usableH * 0.15 / Math.max(1, nodes.length)));
      const total = nodes.reduce((s, n) => s + valMap[n.id], 0) || 1;
      const scaleH = Math.max(40, usableH - gap * Math.max(0, nodes.length - 1));
      let curY = padY;
      const pos = {};
      nodes.forEach(n => {
        const nh = Math.max(6, (valMap[n.id] / total) * scaleH);
        pos[n.id] = { x, y: curY, h: nh, outCursor: curY, inCursor: curY, val: valMap[n.id], node: n };
        curY += nh + gap;
      });
      return pos;
    }

    const posL = layoutColumn(activeL, valMapL, padX);
    const posR = layoutColumn(activeR, valMapR, padX + usableW - 18);
    const totalL = activeL.reduce((s, n) => s + valMapL[n.id], 0) || 1;
    const totalR = activeR.reduce((s, n) => s + valMapR[n.id], 0) || 1;

    // Ribbons
    chart.links.forEach(link => {
      const s = posL[link.source], t = posR[link.target];
      if (!s || !t || link.value <= 0) return;
      const sh = Math.max(1.5, (link.value / s.val) * s.h);
      const th = Math.max(1.5, (link.value / t.val) * t.h);
      const sy0 = s.outCursor, sy1 = sy0 + sh;
      const ty0 = t.inCursor, ty1 = ty0 + th;
      s.outCursor = sy1; t.inCursor = ty1;
      const x1 = s.x + 18, x2 = t.x, mx = (x1 + x2) / 2;
      const d = `M ${x1} ${sy0} C ${mx} ${sy0}, ${mx} ${ty0}, ${x2} ${ty0} L ${x2} ${ty1} C ${mx} ${ty1}, ${mx} ${sy1}, ${x1} ${sy1} Z`;
      const col = colorMap[s.node.group] || '#3b82f6';
      const path = el('path', { d, fill: col, 'fill-opacity': 0.36, stroke: col, 'stroke-opacity': 0.25, 'stroke-width': 0.6 });
      bindInteractive(
        path,
        `<b>${link.fromLabel} → ${link.toLabel}</b><br/>数量/面积：${fmt(link.value)} ${chart.unit || ''}<br/>占总面积：${link.percent}% · 占转出类：${link.fromPercent}%` + (link.where ? '<br/><small>点击在 ArcMap 地图中定位</small>' : ''),
        link.where ? () => onLocate({ where: link.where, label: `${link.fromLabel}→${link.toLabel}` }) : null,
        over => path.setAttribute('fill-opacity', over ? '0.78' : '0.36')
      );
      svg.appendChild(path);
    });

    // Nodes
    const drawCol = (pos, isLeft) => {
      Object.values(pos).forEach(p => {
        const col = colorMap[p.node.group] || '#2563eb';
        const rect = el('rect', { x: p.x, y: p.y, width: 18, height: p.h, rx: 3, fill: col });
        bindInteractive(rect, `<b>${p.node.name}</b><br/>总计：${fmt(p.val)} ${chart.unit || ''}`, null);
        svg.appendChild(rect);
        svg.appendChild(el('text', {
          x: isLeft ? p.x - 8 : p.x + 26,
          y: p.y + p.h / 2 + 4,
          'text-anchor': isLeft ? 'end' : 'start',
          fill: '#1e293b',
          'font-size': 12,
          'font-weight': '600'
        }, `${p.node.name} (${fmt(p.val)})`));
      });
    };
    drawCol(posL, true);
    drawCol(posR, false);
  }

  function renderChord(svg, chart, W, H, onLocate) {
    const cx = W / 2, cy = H / 2, R = Math.max(60, Math.min(W, H) * 0.36);
    const names = chart.nodes.map(n => n.name);
    const totals = {};
    names.forEach(n => totals[n] = 0);
    chart.links.forEach(l => {
      totals[l.source] = (totals[l.source] || 0) + l.value;
      if (l.source !== l.target) totals[l.target] = (totals[l.target] || 0) + l.value;
    });
    const active = names.filter(n => totals[n] > 0);
    const grand = active.reduce((s, n) => s + totals[n], 0) || 1;
    const gap = Math.min(0.08, 0.45 / Math.max(1, active.length));
    const usable = Math.PI * 2 - gap * active.length;

    let ang = -Math.PI / 2;
    const arcs = {};
    active.forEach((n, idx) => {
      const span = Math.max(0.04, (totals[n] / grand) * usable);
      arcs[n] = { start: ang, end: ang + span, cursor: ang, color: PALETTE[idx % PALETTE.length], total: totals[n] };
      ang += span + gap;
    });

    const polar = (r, a) => [cx + r * Math.cos(a), cy + r * Math.sin(a)];
    // Chords first
    chart.links.forEach(l => {
      const a = arcs[l.source], b = arcs[l.target];
      if (!a || !b || l.value <= 0) return;
      const sa = (l.value / a.total) * (a.end - a.start);
      const sb = (l.value / b.total) * (b.end - b.start);
      const a0 = a.cursor, a1 = a0 + sa; a.cursor = a1;
      let b0, b1;
      if (l.source === l.target) { b0 = a0; b1 = a1; }
      else { b0 = b.cursor; b1 = b0 + sb; b.cursor = b1; }
      const rIn = R - 16;
      const [x1, y1] = polar(rIn, a0), [x2, y2] = polar(rIn, a1);
      const [x3, y3] = polar(rIn, b0), [x4, y4] = polar(rIn, b1);
      const largeA = (a1 - a0) > Math.PI ? 1 : 0;
      const largeB = (b1 - b0) > Math.PI ? 1 : 0;
      const d = `M ${x1} ${y1} A ${rIn} ${rIn} 0 ${largeA} 1 ${x2} ${y2} Q ${cx} ${cy} ${x3} ${y3} A ${rIn} ${rIn} 0 ${largeB} 1 ${x4} ${y4} Q ${cx} ${cy} ${x1} ${y1} Z`;
      const path = el('path', { d, fill: a.color, 'fill-opacity': 0.35, stroke: a.color, 'stroke-opacity': 0.2 });
      bindInteractive(
        path,
        `<b>${l.source} → ${l.target}</b><br/>数值：${fmt(l.value)} ${chart.unit || ''}` + (l.where ? '<br/><small>点击在 ArcMap 中定位</small>' : ''),
        l.where ? () => onLocate({ where: l.where, label: `${l.source}→${l.target}` }) : null,
        over => path.setAttribute('fill-opacity', over ? '0.8' : '0.35')
      );
      svg.appendChild(path);
    });

    // Outer Arcs
    active.forEach(n => {
      const a = arcs[n];
      const rOut = R, rIn = R - 14;
      const [ox1, oy1] = polar(rOut, a.start), [ox2, oy2] = polar(rOut, a.end);
      const [ix2, iy2] = polar(rIn, a.end), [ix1, iy1] = polar(rIn, a.start);
      const large = (a.end - a.start) > Math.PI ? 1 : 0;
      const d = `M ${ox1} ${oy1} A ${rOut} ${rOut} 0 ${large} 1 ${ox2} ${oy2} L ${ix2} ${iy2} A ${rIn} ${rIn} 0 ${large} 0 ${ix1} ${iy1} Z`;
      const arc = el('path', { d, fill: a.color });
      bindInteractive(arc, `<b>${n}</b><br/>总流转规模：${fmt(a.total)} ${chart.unit || ''}`, null);
      svg.appendChild(arc);

      const mid = (a.start + a.end) / 2;
      const [lx, ly] = polar(R + 14, mid);
      const rightSide = Math.cos(mid) >= 0;
      svg.appendChild(el('text', {
        x: lx, y: ly + 4, 'text-anchor': rightSide ? 'start' : 'end',
        fill: '#1e293b', 'font-size': 12, 'font-weight': '600'
      }, trunc(n, 14)));
    });
  }

  function renderHeatmap(svg, chart, W, H) {
    const xL = chart.xLabels || [], yL = chart.yLabels || [], mat = chart.matrix || [];
    const padL = 110, padT = 36, padR = 24, padB = 72;
    const cw = Math.max(18, (W - padL - padR) / Math.max(1, xL.length));
    const ch = Math.max(18, (H - padT - padB) / Math.max(1, yL.length));
    let flat = [];
    mat.forEach(row => row.forEach(v => { if (typeof v === 'number') flat.push(v); }));
    const minV = Math.min(...flat, 0), maxV = Math.max(...flat, 1e-9);
    const diverging = minV < 0;

    function cellColor(v) {
      if (diverging) {
        const n = Math.max(-1, Math.min(1, v));
        if (n >= 0) return `rgba(220, 38, 38, ${(0.08 + 0.78 * n).toFixed(2)})`;
        return `rgba(37, 99, 235, ${(0.08 + 0.78 * (-n)).toFixed(2)})`;
      }
      const t = (v - minV) / ((maxV - minV) || 1);
      return `rgba(37, 99, 235, ${(0.06 + 0.84 * t).toFixed(2)})`;
    }

    yL.forEach((yl, r) => {
      svg.appendChild(el('text', { x: padL - 8, y: padT + r * ch + ch / 2 + 4, 'text-anchor': 'end', fill: '#334155', 'font-size': 11 }, trunc(yl, 14)));
      xL.forEach((xl, c) => {
        const v = mat[r]?.[c] ?? 0;
        const rect = el('rect', { x: padL + c * cw, y: padT + r * ch, width: cw - 1, height: ch - 1, rx: 3, fill: cellColor(v), stroke: '#fff' });
        bindInteractive(rect, `<b>${yl} → ${xl}</b><br/>数值：${fmt(v)} ${chart.unit || ''}`, null);
        svg.appendChild(rect);
        if (cw >= 32 && ch >= 20) {
          const darkText = (!diverging && ((v - minV) / ((maxV - minV) || 1)) > 0.62) || (diverging && Math.abs(v) > 0.65);
          svg.appendChild(el('text', {
            x: padL + c * cw + cw / 2, y: padT + r * ch + ch / 2 + 4,
            'text-anchor': 'middle', fill: darkText ? '#ffffff' : '#0f172a', 'font-size': 11
          }, fmt(v)));
        }
      });
    });
    xL.forEach((xl, c) => {
      const tx = padL + c * cw + cw / 2, ty = padT + yL.length * ch + 14;
      svg.appendChild(el('text', { x: tx, y: ty, transform: xL.length > 5 ? `rotate(-28 ${tx} ${ty})` : '', 'text-anchor': xL.length > 5 ? 'end' : 'middle', fill: '#334155', 'font-size': 11 }, trunc(xl, 12)));
    });
  }

  function renderHistogram(svg, chart, W, H) {
    const padL = 62, padR = 54, padT = 28, padB = 64;
    const w = Math.max(120, W - padL - padR), h = Math.max(120, H - padT - padB);
    const counts = chart.counts || [], cdf = chart.cdf || [], cats = chart.categories || [];
    const maxC = Math.max(...counts, 1);
    const yt = ticks(0, maxC, 5);
    const { ySpan } = drawAxes(svg, padL, padT, w, h, null, yt, '区间', '像元频数');

    const bw = w / Math.max(1, counts.length);
    counts.forEach((c, i) => {
      const bh = (c / ySpan) * h;
      const bx = padL + i * bw + 1, by = padT + h - bh;
      const rect = el('rect', { x: bx, y: by, width: Math.max(2, bw - 2), height: bh, rx: 2, fill: '#3b82f6', 'fill-opacity': 0.8 });
      bindInteractive(rect, `<b>区间 ${cats[i]}</b><br/>像元数：${c}<br/>累积比例：${cdf[i]}%`, null);
      svg.appendChild(rect);
      if (i % Math.max(1, Math.ceil(cats.length / 8)) === 0) {
        svg.appendChild(el('text', { x: bx + bw / 2, y: padT + h + 16, 'text-anchor': 'middle', fill: '#64748b', 'font-size': 10 }, trunc(cats[i], 10)));
      }
    });
    // CDF curve on right 0..100% axis
    if (cdf.length === counts.length && counts.length > 1) {
      let d = '';
      cdf.forEach((p, i) => {
        const px = padL + (i + 0.5) * bw, py = padT + h - (p / 100.0) * h;
        d += (i === 0 ? `M ${px} ${py}` : ` L ${px} ${py}`);
      });
      svg.appendChild(el('path', { d, fill: 'none', stroke: '#ef4444', 'stroke-width': 2 }));
      [0, 50, 100].forEach(p => {
        const py = padT + h - (p / 100.0) * h;
        svg.appendChild(el('text', { x: padL + w + 8, y: py + 4, fill: '#ef4444', 'font-size': 11 }, `${p}%`));
      });
    }
  }

  function renderBar(svg, chart, W, H, onLocate) {
    const cats = chart.categories || [], series = chart.series || [];
    const horizontal = Boolean(chart.horizontal);
    const allVals = series.flatMap(s => s.values || []).concat([0]);
    const minV = Math.min(...allVals), maxV = Math.max(...allVals, 1e-6);
    if (horizontal) {
      const padL = 120, padR = 30, padT = 24, padB = 42;
      const w = Math.max(120, W - padL - padR), h = Math.max(120, H - padT - padB);
      const xt = ticks(minV, maxV, 5), xMin = xt[0], xSpan = (xt[xt.length - 1] - xMin) || 1;
      xt.forEach(t => {
        const px = padL + ((t - xMin) / xSpan) * w;
        svg.appendChild(el('line', { x1: px, y1: padT, x2: px, y2: padT + h, stroke: '#e2e8f0', 'stroke-dasharray': '3,3' }));
        svg.appendChild(el('text', { x: px, y: padT + h + 16, 'text-anchor': 'middle', fill: '#64748b', 'font-size': 11 }, fmt(t)));
      });
      const stepY = h / Math.max(1, cats.length);
      const zeroX = padL + ((0 - xMin) / xSpan) * w;
      svg.appendChild(el('line', { x1: zeroX, y1: padT, x2: zeroX, y2: padT + h, stroke: '#94a3b8' }));
      cats.forEach((cat, i) => {
        svg.appendChild(el('text', { x: padL - 8, y: padT + i * stepY + stepY / 2 + 4, 'text-anchor': 'end', fill: '#334155', 'font-size': 11 }, trunc(cat, 14)));
        const barH = Math.max(4, (stepY - 4) / Math.max(1, series.length));
        series.forEach((s, si) => {
          const val = s.values[i] ?? 0;
          const xVal = padL + ((val - xMin) / xSpan) * w;
          const bx = Math.min(zeroX, xVal), bw = Math.max(2, Math.abs(xVal - zeroX));
          const by = padT + i * stepY + 2 + si * barH;
          const rect = el('rect', { x: bx, y: by, width: bw, height: Math.max(3, barH - 1), rx: 2, fill: PALETTE[si % PALETTE.length] });
          const where = s.whereList?.[i];
          const oids = s.oidsList?.[i];
          const canLoc = Boolean(where || (oids && oids.length));
          if (oids && oids.length) rect.setAttribute('data-oids', oids.join(','));
          bindInteractive(rect, `<b>${cat}</b><br/>${s.name}：${fmt(val)}` + (canLoc ? '<br/><small>点击在 ArcMap 中高亮定位</small>' : ''), canLoc ? () => onLocate({ ...(oids && oids.length ? { objectIds: oids } : {}), ...(where ? { where } : {}), label: cat }) : null);
          svg.appendChild(rect);
        });
      });
      return;
    }

    const padL = 62, padR = 24, padT = 30, padB = 64;
    const w = Math.max(120, W - padL - padR), h = Math.max(120, H - padT - padB);
    const yt = ticks(minV, maxV, 5);
    const { yMin, ySpan } = drawAxes(svg, padL, padT, w, h, null, yt, '', chart.unit || '');
    const zeroY = padT + h - ((0 - yMin) / ySpan) * h;
    const grpW = w / Math.max(1, cats.length);
    const barW = Math.max(3, (grpW * 0.76) / Math.max(1, series.length));
    cats.forEach((cat, i) => {
      series.forEach((s, si) => {
        const val = s.values[i] ?? 0;
        const vy = padT + h - ((val - yMin) / ySpan) * h;
        const bx = padL + i * grpW + grpW * 0.12 + si * barW;
        const by = Math.min(zeroY, vy), bh = Math.max(1.5, Math.abs(zeroY - vy));
        const col = minV < 0 && series.length === 1 ? (val >= 0 ? '#10b981' : '#ef4444') : PALETTE[si % PALETTE.length];
        const rect = el('rect', { x: bx, y: by, width: barW - 1, height: bh, rx: 2, fill: col });
        const where = s.whereList?.[i];
        const oids = s.oidsList?.[i];
        const canLoc = Boolean(where || (oids && oids.length));
        if (oids && oids.length) rect.setAttribute('data-oids', oids.join(','));
        bindInteractive(rect, `<b>${cat}</b><br/>${s.name}：${fmt(val)}` + (canLoc ? '<br/><small>点击在 ArcMap 中高亮定位</small>' : ''), canLoc ? () => onLocate({ ...(oids && oids.length ? { objectIds: oids } : {}), ...(where ? { where } : {}), label: cat }) : null);
        svg.appendChild(rect);
      });
      if (i % Math.max(1, Math.ceil(cats.length / 10)) === 0) {
        const tx = padL + (i + 0.5) * grpW, ty = padT + h + 16;
        svg.appendChild(el('text', { x: tx, y: ty, transform: cats.length > 6 ? `rotate(-24 ${tx} ${ty})` : '', 'text-anchor': cats.length > 6 ? 'end' : 'middle', fill: '#475569', 'font-size': 11 }, trunc(cat, 12)));
      }
    });
  }

  function renderBoxplot(svg, chart, W, H, onLocate) {
    const items = chart.items || [];
    const padL = 62, padR = 24, padT = 28, padB = 56;
    const w = Math.max(120, W - padL - padR), h = Math.max(120, H - padT - padB);
    const allV = items.flatMap(it => [it.min, it.max]);
    const yt = ticks(Math.min(...allV, 0), Math.max(...allV, 1), 5);
    const { yMin, ySpan } = drawAxes(svg, padL, padT, w, h, null, yt, '', '');
    const mapY = v => padT + h - ((v - yMin) / ySpan) * h;
    const step = w / Math.max(1, items.length);
    const bw = Math.min(36, Math.max(10, step * 0.45));
    items.forEach((it, i) => {
      const cx = padL + (i + 0.5) * step;
      const yMinP = mapY(it.min), yQ1 = mapY(it.q1), yMed = mapY(it.median), yQ3 = mapY(it.q3), yMaxP = mapY(it.max);
      svg.appendChild(el('line', { x1: cx, y1: yMaxP, x2: cx, y2: yMinP, stroke: '#475569', 'stroke-width': 1.4 }));
      svg.appendChild(el('line', { x1: cx - bw * 0.35, y1: yMaxP, x2: cx + bw * 0.35, y2: yMaxP, stroke: '#475569' }));
      svg.appendChild(el('line', { x1: cx - bw * 0.35, y1: yMinP, x2: cx + bw * 0.35, y2: yMinP, stroke: '#475569' }));
      const box = el('rect', { x: cx - bw / 2, y: yQ3, width: bw, height: Math.max(2, yQ1 - yQ3), rx: 3, fill: '#3b82f6', 'fill-opacity': 0.3, stroke: '#2563eb', 'stroke-width': 1.5 });
      const canLoc = Boolean(it.where || (it.oids && it.oids.length));
      bindInteractive(box, `<b>${it.name}</b><br/>Max: ${fmt(it.max)} · Q3: ${fmt(it.q3)}<br/>中位数: ${fmt(it.median)}<br/>Q1: ${fmt(it.q1)} · Min: ${fmt(it.min)}` + (canLoc ? '<br/><small>点击定位区域</small>' : ''), canLoc ? () => onLocate({ ...(it.oids && it.oids.length ? { objectIds: it.oids } : {}), ...(it.where ? { where: it.where } : {}), label: it.name }) : null);
      svg.appendChild(box);
      svg.appendChild(el('line', { x1: cx - bw / 2, y1: yMed, x2: cx + bw / 2, y2: yMed, stroke: '#1d4ed8', 'stroke-width': 2.2 }));
      svg.appendChild(el('text', { x: cx, y: padT + h + 18, 'text-anchor': 'middle', fill: '#334155', 'font-size': 11 }, trunc(it.name, 10)));
    });
  }

  function renderRadar(svg, chart, W, H) {
    const axes = chart.axes || [], series = chart.series || [];
    const cx = W * 0.44, cy = H * 0.52, R = Math.max(60, Math.min(W, H) * 0.34);
    const n = axes.length;
    [0.25, 0.5, 0.75, 1.0].forEach(lvl => {
      const pts = axes.map((_, i) => {
        const a = -Math.PI / 2 + (2 * Math.PI * i) / n;
        return `${cx + R * lvl * Math.cos(a)},${cy + R * lvl * Math.sin(a)}`;
      }).join(' ');
      svg.appendChild(el('polygon', { points: pts, fill: 'none', stroke: '#e2e8f0' }));
    });
    axes.forEach((ax, i) => {
      const a = -Math.PI / 2 + (2 * Math.PI * i) / n;
      const x = cx + R * Math.cos(a), y = cy + R * Math.sin(a);
      svg.appendChild(el('line', { x1: cx, y1: cy, x2: x, y2: y, stroke: '#cbd5e1' }));
      const lx = cx + (R + 18) * Math.cos(a), ly = cy + (R + 18) * Math.sin(a);
      svg.appendChild(el('text', { x: lx, y: ly + 4, 'text-anchor': Math.cos(a) > 0.2 ? 'start' : Math.cos(a) < -0.2 ? 'end' : 'middle', fill: '#334155', 'font-size': 11 }, ax));
    });
    series.forEach((s, si) => {
      const col = PALETTE[si % PALETTE.length];
      const pts = (s.values || []).map((v, i) => {
        const a = -Math.PI / 2 + (2 * Math.PI * i) / n;
        const r = R * Math.max(0, Math.min(1, v));
        return `${cx + r * Math.cos(a)},${cy + r * Math.sin(a)}`;
      }).join(' ');
      const poly = el('polygon', { points: pts, fill: col, 'fill-opacity': 0.16, stroke: col, 'stroke-width': 2 });
      bindInteractive(poly, `<b>${s.name}</b><br/>` + axes.map((a, idx) => `${a}: ${fmt(s.values[idx])}`).join('<br/>'), null);
      svg.appendChild(poly);
      // Legend on right
      const ly = 36 + si * 22, lx = W * 0.78;
      svg.appendChild(el('rect', { x: lx, y: ly - 9, width: 12, height: 12, rx: 2, fill: col }));
      svg.appendChild(el('text', { x: lx + 18, y: ly + 1, fill: '#1e293b', 'font-size': 12 }, trunc(s.name, 14)));
    });
  }

  function renderScatter(svg, chart, W, H, onLocate) {
    const pts = chart.points || [];
    const padL = 62, padR = 30, padT = 28, padB = 54;
    const w = Math.max(120, W - padL - padR), h = Math.max(120, H - padT - padB);
    const xs = pts.map(p => p.x), ys = pts.map(p => p.y);
    const xt = ticks(Math.min(...xs, 0), Math.max(...xs, 1), 5);
    const yt = ticks(Math.min(...ys, 0), Math.max(...ys, 1), 5);
    const { yMin, ySpan } = drawAxes(svg, padL, padT, w, h, xt, yt, chart.xLabel, chart.yLabel);
    const xMin = xt[0], xSpan = (xt[xt.length - 1] - xMin) || 1;
    const mapX = v => padL + ((v - xMin) / xSpan) * w;
    const mapY = v => padT + h - ((v - yMin) / ySpan) * h;

    xt.forEach(t => svg.appendChild(el('text', { x: mapX(t), y: padT + h + 16, 'text-anchor': 'middle', fill: '#64748b', 'font-size': 11 }, fmt(t))));

    if (chart.quadrantMode) {
      const ox = mapX(0), oy = mapY(0);
      svg.appendChild(el('line', { x1: ox, y1: padT, x2: ox, y2: padT + h, stroke: '#64748b', 'stroke-dasharray': '4,4' }));
      svg.appendChild(el('line', { x1: padL, y1: oy, x2: padL + w, y2: oy, stroke: '#64748b', 'stroke-dasharray': '4,4' }));
      svg.appendChild(el('text', { x: padL + w - 8, y: padT + 16, 'text-anchor': 'end', fill: '#dc2626', 'font-size': 11, 'font-weight': '600' }, 'HH 高-高集聚'));
      svg.appendChild(el('text', { x: padL + 8, y: padT + 16, 'text-anchor': 'start', fill: '#0d9488', 'font-size': 11, 'font-weight': '600' }, 'LH 低-高异常'));
      svg.appendChild(el('text', { x: padL + 8, y: padT + h - 8, 'text-anchor': 'start', fill: '#2563eb', 'font-size': 11, 'font-weight': '600' }, 'LL 低-低集聚'));
      svg.appendChild(el('text', { x: padL + w - 8, y: padT + h - 8, 'text-anchor': 'end', fill: '#ea580c', 'font-size': 11, 'font-weight': '600' }, 'HL 高-低异常'));
    }

    if (chart.line) {
      const x1 = xMin, x2 = xt[xt.length - 1];
      const y1 = chart.line.slope * x1 + chart.line.intercept;
      const y2 = chart.line.slope * x2 + chart.line.intercept;
      svg.appendChild(el('line', { x1: mapX(x1), y1: mapY(y1), x2: mapX(x2), y2: mapY(y2), stroke: '#ef4444', 'stroke-width': 2 }));
    }

    const qColor = p => {
      if (!chart.quadrantMode) return '#2563eb';
      if (!p.sig) return '#94a3b8';
      return p.quad === 'HH' ? '#dc2626' : p.quad === 'LL' ? '#2563eb' : p.quad === 'HL' ? '#ea580c' : '#0d9488';
    };

    pts.forEach(p => {
      const c = el('circle', { cx: mapX(p.x), cy: mapY(p.y), r: chart.quadrantMode && p.sig ? 4.5 : 3.5, fill: qColor(p), 'fill-opacity': 0.78, 'data-oid': p.oid != null ? p.oid : undefined });
      bindInteractive(
        c,
        `<b>${p.label || '点'}</b><br/>X: ${fmt(p.x)} · Y: ${fmt(p.y)}` + (p.quad ? `<br/>象限：${p.quad}${p.sig ? ' (显著 p<0.05)' : ' (不显著)'}` : '') + (p.oid != null ? '<br/><small>点击在 ArcMap 地图中定位</small>' : ''),
        p.oid != null ? () => onLocate({ objectIds: [p.oid], label: p.label }) : null
      );
      svg.appendChild(c);
    });
  }

  function renderDonut(svg, chart, W, H, onLocate) {
    const items = chart.items || [];
    const total = items.reduce((s, it) => s + it.value, 0) || 1;
    const cx = W * 0.38, cy = H * 0.52, rOut = Math.max(55, Math.min(W, H) * 0.36), rIn = rOut * 0.55;
    let ang = -Math.PI / 2;
    items.forEach((it, idx) => {
      const span = (it.value / total) * Math.PI * 2;
      const a0 = ang, a1 = ang + span; ang = a1;
      const col = PALETTE[idx % PALETTE.length];
      const ox1 = cx + rOut * Math.cos(a0), oy1 = cy + rOut * Math.sin(a0);
      const ox2 = cx + rOut * Math.cos(a1), oy2 = cy + rOut * Math.sin(a1);
      const ix2 = cx + rIn * Math.cos(a1), iy2 = cy + rIn * Math.sin(a1);
      const ix1 = cx + rIn * Math.cos(a0), iy1 = cy + rIn * Math.sin(a0);
      const large = span > Math.PI ? 1 : 0;
      const d = `M ${ox1} ${oy1} A ${rOut} ${rOut} 0 ${large} 1 ${ox2} ${oy2} L ${ix2} ${iy2} A ${rIn} ${rIn} 0 ${large} 0 ${ix1} ${iy1} Z`;
      const slice = el('path', { d, fill: col, stroke: '#fff', 'stroke-width': 1.5 });
      const canLoc = Boolean(it.where || (it.oids && it.oids.length));
      if (it.oids && it.oids.length) slice.setAttribute('data-oids', it.oids.join(','));
      bindInteractive(slice, `<b>${it.name}</b><br/>数值：${fmt(it.value)} (${it.percent}%)` + (canLoc ? '<br/><small>点击高亮定位</small>' : ''), canLoc ? () => onLocate({ ...(it.oids && it.oids.length ? { objectIds: it.oids } : {}), ...(it.where ? { where: it.where } : {}), label: it.name }) : null);
      svg.appendChild(slice);

      const ly = 32 + idx * 22, lx = W * 0.7;
      if (ly < H - 14) {
        svg.appendChild(el('rect', { x: lx, y: ly - 9, width: 12, height: 12, rx: 3, fill: col }));
        svg.appendChild(el('text', { x: lx + 18, y: ly + 1, fill: '#1e293b', 'font-size': 12 }, `${trunc(it.name, 10)} (${it.percent}%)`));
      }
    });
    svg.appendChild(el('text', { x: cx, y: cy + 5, 'text-anchor': 'middle', fill: '#0f172a', 'font-size': 15, 'font-weight': '700' }, fmt(total)));
  }

  function renderTreemap(svg, chart, W, H, onLocate) {
    const items = [...(chart.items || [])].sort((a, b) => b.value - a.value);
    const pad = 16;
    function sliceLayout(list, x, y, w, h, idxOffset) {
      if (!list.length) return;
      if (list.length === 1) {
        const it = list[0];
        const col = PALETTE[idxOffset % PALETTE.length];
        const r = el('rect', { x: x + 1, y: y + 1, width: Math.max(2, w - 2), height: Math.max(2, h - 2), rx: 4, fill: col, 'fill-opacity': 0.86 });
        const canLoc = Boolean(it.where || (it.oids && it.oids.length));
        if (it.oids && it.oids.length) r.setAttribute('data-oids', it.oids.join(','));
        bindInteractive(r, `<b>${it.name}</b><br/>${fmt(it.value)} (${it.percent}%)` + (canLoc ? '<br/><small>点击高亮定位</small>' : ''), canLoc ? () => onLocate({ ...(it.oids && it.oids.length ? { objectIds: it.oids } : {}), ...(it.where ? { where: it.where } : {}), label: it.name }) : null);
        svg.appendChild(r);
        if (w > 54 && h > 28) {
          svg.appendChild(el('text', { x: x + 8, y: y + 20, fill: '#fff', 'font-size': 12, 'font-weight': '600' }, trunc(it.name, Math.floor(w / 10))));
          if (h > 42) svg.appendChild(el('text', { x: x + 8, y: y + 36, fill: '#f8fafc', 'font-size': 11 }, `${it.percent}%`));
        }
        return;
      }
      const sum = list.reduce((s, i) => s + i.value, 0) || 1;
      let acc = 0, split = 1;
      for (let i = 0; i < list.length - 1; i++) {
        acc += list[i].value;
        split = i + 1;
        if (acc >= sum * 0.45) break;
      }
      const left = list.slice(0, split), right = list.slice(split);
      const ratio = left.reduce((s, i) => s + i.value, 0) / sum;
      if (w >= h) {
        sliceLayout(left, x, y, w * ratio, h, idxOffset);
        sliceLayout(right, x + w * ratio, y, w * (1 - ratio), h, idxOffset + split);
      } else {
        sliceLayout(left, x, y, w, h * ratio, idxOffset);
        sliceLayout(right, x, y + h * ratio, w, h * (1 - ratio), idxOffset + split);
      }
    }
    sliceLayout(items, pad, pad, Math.max(100, W - pad * 2), Math.max(100, H - pad * 2), 0);
  }

  function renderLine(svg, chart, W, H) {
    const padL = 62, padR = 28, padT = 30, padB = 54;
    const w = Math.max(120, W - padL - padR), h = Math.max(120, H - padT - padB);
    const series = chart.series || [];
    const cats = chart.categories || (chart.xValues || []).map(fmt);
    const nPts = cats.length || (series[0]?.values?.length || 1);
    let allY = series.flatMap(s => s.values || []);
    if (chart.referenceLines) allY = allY.concat(chart.referenceLines);
    if (chart.envelope) allY = allY.concat(chart.envelope.low || [], chart.envelope.high || []);
    if (chart.lorenzMode) allY = allY.concat([0, 100]);
    const yt = ticks(Math.min(...allY), Math.max(...allY), 5);
    const { yMin, ySpan } = drawAxes(svg, padL, padT, w, h, null, yt, chart.xLabel, chart.yLabel);
    const mapX = i => chart.xValues ? padL + ((chart.xValues[i] - chart.xValues[0]) / Math.max(1e-9, chart.xValues[chart.xValues.length - 1] - chart.xValues[0])) * w : padL + (i / Math.max(1, nPts - 1)) * w;
    const mapY = v => padT + h - ((v - yMin) / ySpan) * h;

    if (chart.envelope) {
      const hi = chart.envelope.high, lo = chart.envelope.low;
      const topPts = hi.map((v, i) => `${mapX(i)},${mapY(v)}`);
      const botPts = lo.map((v, i) => `${mapX(i)},${mapY(v)}`).reverse();
      svg.appendChild(el('polygon', { points: topPts.concat(botPts).join(' '), fill: '#94a3b8', 'fill-opacity': 0.28 }));
    }
    if (chart.lorenzMode) {
      svg.appendChild(el('line', { x1: padL, y1: mapY(0), x2: padL + w, y2: mapY(100), stroke: '#94a3b8', 'stroke-dasharray': '5,5', 'stroke-width': 1.5 }));
    }
    (chart.referenceLines || []).forEach(rv => {
      svg.appendChild(el('line', { x1: padL, y1: mapY(rv), x2: padL + w, y2: mapY(rv), stroke: '#ef4444', 'stroke-dasharray': '4,4' }));
    });

    series.forEach((s, si) => {
      const col = PALETTE[si % PALETTE.length];
      let d = '';
      (s.values || []).forEach((v, i) => { d += (i === 0 ? `M ${mapX(i)} ${mapY(v)}` : ` L ${mapX(i)} ${mapY(v)}`); });
      if (chart.area && s.values?.length > 1) {
        const areaD = d + ` L ${mapX(s.values.length - 1)} ${padT + h} L ${mapX(0)} ${padT + h} Z`;
        svg.appendChild(el('path', { d: areaD, fill: col, 'fill-opacity': 0.18 }));
      }
      svg.appendChild(el('path', { d, fill: 'none', stroke: col, 'stroke-width': 2.2 }));
      (s.values || []).forEach((v, i) => {
        if (s.values.length > 60 && i % 3 !== 0) return;
        const pt = el('circle', { cx: mapX(i), cy: mapY(v), r: 3.5, fill: col });
        bindInteractive(pt, `<b>${s.name}</b><br/>${cats[i] ?? i}: ${fmt(v)}`, null);
        svg.appendChild(pt);
      });
    });

    for (let i = 0; i < cats.length; i += Math.max(1, Math.ceil(cats.length / 8))) {
      svg.appendChild(el('text', { x: mapX(i), y: padT + h + 16, 'text-anchor': 'middle', fill: '#64748b', 'font-size': 11 }, trunc(cats[i], 10)));
    }
  }

  function renderRose(svg, chart, W, H) {
    const cats = chart.categories || [], vals = chart.values || [];
    const cx = W / 2, cy = H / 2, R = Math.max(60, Math.min(W, H) * 0.36);
    const maxV = Math.max(...vals, 1);
    [0.25, 0.5, 0.75, 1.0].forEach(r => svg.appendChild(el('circle', { cx, cy, r: R * r, fill: 'none', stroke: '#e2e8f0' })));
    const step = (Math.PI * 2) / Math.max(1, cats.length);
    vals.forEach((v, i) => {
      const aMid = -Math.PI / 2 + i * step;
      const a0 = aMid - step * 0.42, a1 = aMid + step * 0.42;
      const rr = (v / maxV) * R;
      const x1 = cx + rr * Math.cos(a0), y1 = cy + rr * Math.sin(a0);
      const x2 = cx + rr * Math.cos(a1), y2 = cy + rr * Math.sin(a1);
      const wedge = el('path', { d: `M ${cx} ${cy} L ${x1} ${y1} A ${rr} ${rr} 0 0 1 ${x2} ${y2} Z`, fill: PALETTE[i % 4], 'fill-opacity': 0.72, stroke: '#fff' });
      bindInteractive(wedge, `<b>${cats[i]}</b><br/>频数：${v}`, null);
      svg.appendChild(wedge);
      if (i % 2 === 0) {
        const lx = cx + (R + 16) * Math.cos(aMid), ly = cy + (R + 16) * Math.sin(aMid);
        svg.appendChild(el('text', { x: lx, y: ly + 4, 'text-anchor': 'middle', fill: '#334155', 'font-size': 11 }, cats[i]));
      }
    });
  }

  const RENDERERS = {
    sankey: renderSankey, chord: renderChord, heatmap: renderHeatmap,
    histogram: renderHistogram, bar: renderBar, boxplot: renderBoxplot,
    radar: renderRadar, scatter: renderScatter, donut: renderDonut,
    treemap: renderTreemap, line: renderLine, rose: renderRose,
  };

  global.GisCharts = {
    register(type, renderer) { RENDERERS[type] = renderer; },
    render(container, chart, onLocate) {
      container.innerHTML = '';
      const W = chart._style?.widthMm ? chart._style.widthMm * 96 / 25.4 : Math.max(320, container.clientWidth || 720);
      const H = chart._style?.heightMm ? chart._style.heightMm * 96 / 25.4 : Math.max(280, container.clientHeight || 400);
      const svg = el('svg', { xmlns: 'http://www.w3.org/2000/svg', width: W, height: H, viewBox: `0 0 ${W} ${H}`, style: 'background:#ffffff;display:block;width:100%;height:100%;' });
      const fn = RENDERERS[chart.type];
      if (fn) fn(svg, chart, W, H, onLocate || (() => {}));
      else svg.appendChild(el('text', { x: W / 2, y: H / 2, 'text-anchor': 'middle', fill: '#64748b' }, '暂不支持图表类型: ' + chart.type));
      container.appendChild(svg);
      return svg;
    }
  };
})(window);
