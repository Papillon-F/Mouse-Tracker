(() => {
  const PALETTES = {
    inferno: [
      [0.00, [0, 0, 4]],
      [0.20, [59, 15, 112]],
      [0.45, [182, 54, 121]],
      [0.70, [241, 96, 93]],
      [0.88, [254, 189, 86]],
      [1.00, [252, 255, 164]],
    ],
    thermal: [
      [0.00, [8, 29, 88]],
      [0.25, [29, 145, 192]],
      [0.50, [65, 182, 196]],
      [0.72, [254, 178, 76]],
      [0.88, [240, 59, 32]],
      [1.00, [255, 255, 224]],
    ],
    viridis: [
      [0.00, [68, 1, 84]],
      [0.28, [59, 82, 139]],
      [0.55, [33, 145, 140]],
      [0.80, [94, 201, 98]],
      [1.00, [253, 231, 37]],
    ],
    cyber: [
      [0.00, [15, 23, 42]],
      [0.28, [14, 116, 144]],
      [0.55, [56, 189, 248]],
      [0.80, [236, 72, 153]],
      [1.00, [255, 241, 242]],
    ],
  };

  const TYPING_COLOR = "#facc15";
  const BUTTON_COLORS = {
    left: "#38bdf8",
    right: "#f472b6",
    middle: "#a78bfa",
    x1: "#818cf8",
    x2: "#34d399",
  };

  const state = {
    mode: "drags_clicks",
    range: "24h",
    button: "all",
    palette: "inferno",
    radius: 32,
    intensity: 0.55,
    heatmapOpacity: 0.85,
    showHeatmap: true,
    showDrags: true,
    showClicks: true,
    showTypingClicks: true,
    showMoves: false,
    showWheels: true,
    showMonitors: true,
    live: true,
    paused: false,
    playbackProgress: 1.0,
    playing: false,
    playSpeed: 500,
    backdropImg: null,
    backdropOpacity: 0.35,

    monitors: [],
    bounds: { x: 0, y: 0, width: 1920, height: 1080 },
    clicks: [],
    drags: [],
    moves: [],
    wheels: [],
    summary: null,

    // View transform (screen world -> canvas CSS pixels)
    view: { scale: 1, offsetX: 0, offsetY: 0, initialized: false },
    panning: false,
    panStart: { x: 0, y: 0, ox: 0, oy: 0 },
    hoveredItem: null,
    lastMouseCss: null,
  };

  const els = {
    canvas: document.getElementById("mainCanvas"),
    stage: document.getElementById("canvasStage"),
    emptyState: document.getElementById("emptyState"),
    hoverTip: document.getElementById("hoverTip"),
    statClicks: document.getElementById("statClicks"),
    statTypingClicks: document.getElementById("statTypingClicks"),
    statDrags: document.getElementById("statDrags"),
    statWheels: document.getElementById("statWheels"),
    statDragDist: document.getElementById("statDragDist"),
    statMonitors: document.getElementById("statMonitors"),
    btnStatus: document.getElementById("btnStatus"),
    statusText: document.getElementById("statusText"),
    btnLive: document.getElementById("btnLive"),
    btnBackdrop: document.getElementById("btnBackdrop"),
    btnExport: document.getElementById("btnExport"),
    btnClear: document.getElementById("btnClear"),
    btnStopTracer: document.getElementById("btnStopTracer"),
    btnFit: document.getElementById("btnFit"),
    zoomLabel: document.getElementById("zoomLabel"),
    paletteSelect: document.getElementById("paletteSelect"),
    palettePreview: document.getElementById("palettePreview"),
    radiusSlider: document.getElementById("radiusSlider"),
    radiusVal: document.getElementById("radiusVal"),
    intensitySlider: document.getElementById("intensitySlider"),
    intensityVal: document.getElementById("intensityVal"),
    opacitySlider: document.getElementById("opacitySlider"),
    opacityVal: document.getElementById("opacityVal"),
    chkHeatmap: document.getElementById("chkHeatmap"),
    chkDrags: document.getElementById("chkDrags"),
    chkClicks: document.getElementById("chkClicks"),
    chkTypingClicks: document.getElementById("chkTypingClicks"),
    chkMoves: document.getElementById("chkMoves"),
    chkWheels: document.getElementById("chkWheels"),
    chkMonitors: document.getElementById("chkMonitors"),
    backdropOpacitySlider: document.getElementById("backdropOpacitySlider"),
    backdropOpacityVal: document.getElementById("backdropOpacityVal"),
    btnPlay: document.getElementById("btnPlay"),
    btnPlayReset: document.getElementById("btnPlayReset"),
    speedSelect: document.getElementById("speedSelect"),
    timelineSlider: document.getElementById("timelineSlider"),
    timelineCurrent: document.getElementById("timelineCurrent"),
    bdLeft: document.getElementById("bdLeft"),
    bdRight: document.getElementById("bdRight"),
    bdMiddle: document.getElementById("bdMiddle"),
  };

  const ctx = els.canvas.getContext("2d");

  // Offscreen heatmap canvases
  const heatAccumCanvas = document.createElement("canvas");
  const heatColorCanvas = document.createElement("canvas");
  const heatAccumCtx = heatAccumCanvas.getContext("2d", { willReadFrequently: true });
  const heatColorCtx = heatColorCanvas.getContext("2d");
  let currentLut = buildPaletteLut(state.palette);
  let brushCache = { radius: 0, intensity: 0, canvas: null };
  let heatDirty = true;

  function buildPaletteLut(name) {
    const stops = PALETTES[name] || PALETTES.inferno;
    const lut = new Uint8ClampedArray(256 * 4);
    for (let i = 0; i < 256; i++) {
      const t = i / 255;
      let s0 = stops[0];
      let s1 = stops[stops.length - 1];
      for (let j = 0; j < stops.length - 1; j++) {
        if (t >= stops[j][0] && t <= stops[j + 1][0]) {
          s0 = stops[j];
          s1 = stops[j + 1];
          break;
        }
      }
      const span = Math.max(0.0001, s1[0] - s0[0]);
      const k = (t - s0[0]) / span;
      const idx = i * 4;
      lut[idx] = Math.round(s0[1][0] + (s1[1][0] - s0[1][0]) * k);
      lut[idx + 1] = Math.round(s0[1][1] + (s1[1][1] - s0[1][1]) * k);
      lut[idx + 2] = Math.round(s0[1][2] + (s1[1][2] - s0[1][2]) * k);
      lut[idx + 3] = i === 0 ? 0 : Math.min(255, Math.round(Math.pow(t, 0.72) * 255));
    }
    return lut;
  }

  function updatePalettePreview() {
    const stops = PALETTES[state.palette] || PALETTES.inferno;
    const cssStops = stops.map(([p, [r, g, b]]) => `rgb(${r},${g},${b}) ${Math.round(p * 100)}%`);
    els.palettePreview.style.background = `linear-gradient(90deg, ${cssStops.join(", ")})`;
  }

  function getBrushCanvas(radiusPx, intensity) {
    if (brushCache.canvas && brushCache.radius === radiusPx && brushCache.intensity === intensity) {
      return brushCache.canvas;
    }
    const c = document.createElement("canvas");
    const size = Math.max(4, Math.ceil(radiusPx * 2));
    c.width = size;
    c.height = size;
    const bctx = c.getContext("2d");
    const half = size / 2;
    const grad = bctx.createRadialGradient(half, half, 0, half, half, half);
    const alpha = Math.min(1, Math.max(0.03, intensity * 0.45));
    grad.addColorStop(0.0, `rgba(0,0,0,${alpha})`);
    grad.addColorStop(0.45, `rgba(0,0,0,${alpha * 0.55})`);
    grad.addColorStop(1.0, "rgba(0,0,0,0)");
    bctx.fillStyle = grad;
    bctx.fillRect(0, 0, size, size);
    brushCache = { radius: radiusPx, intensity, canvas: c };
    return c;
  }

  function fitViewToBounds() {
    const rect = els.stage.getBoundingClientRect();
    const w = Math.max(100, rect.width);
    const h = Math.max(100, rect.height);
    const pad = 36;
    const bw = Math.max(1, state.bounds.width);
    const bh = Math.max(1, state.bounds.height);
    const scale = Math.min((w - pad * 2) / bw, (h - pad * 2) / bh);
    state.view.scale = scale;
    state.view.offsetX = (w - bw * scale) / 2 - state.bounds.x * scale;
    state.view.offsetY = (h - bh * scale) / 2 - state.bounds.y * scale;
    state.view.initialized = true;
    updateZoomLabel();
  }

  function updateZoomLabel() {
    els.zoomLabel.textContent = `${Math.round(state.view.scale * 100)}%`;
  }

  function worldToCanvas(wx, wy) {
    return [wx * state.view.scale + state.view.offsetX, wy * state.view.scale + state.view.offsetY];
  }

  function canvasToWorld(cx, cy) {
    return [(cx - state.view.offsetX) / state.view.scale, (cy - state.view.offsetY) / state.view.scale];
  }

  function getFilteredTimeSlice() {
    const clicks = state.clicks;
    const drags = state.drags;
    const moves = state.moves;
    const wheels = state.wheels;
    if (state.playbackProgress >= 0.999) {
      return { clicks, drags, moves, wheels };
    }
    let minTs = Infinity;
    let maxTs = -Infinity;
    for (const c of clicks) {
      if (c.ts < minTs) minTs = c.ts;
      if (c.ts > maxTs) maxTs = c.ts;
    }
    for (const d of drags) {
      if (d.tsStart < minTs) minTs = d.tsStart;
      if (d.tsEnd > maxTs) maxTs = d.tsEnd;
    }
    for (const m of moves) {
      if (m[2] < minTs) minTs = m[2];
      if (m[2] > maxTs) maxTs = m[2];
    }
    for (const w of wheels) {
      if (w.ts < minTs) minTs = w.ts;
      if (w.ts > maxTs) maxTs = w.ts;
    }
    if (!Number.isFinite(minTs) || maxTs <= minTs) {
      return { clicks, drags, moves };
    }
    const cutoff = minTs + (maxTs - minTs) * state.playbackProgress;
    return {
      clicks: clicks.filter((c) => c.ts <= cutoff),
      drags: drags.filter((d) => d.tsStart <= cutoff),
      moves: moves.filter((m) => m[2] <= cutoff),
      wheels: wheels.filter((w) => w.ts <= cutoff),
    };
  }

  function rebuildHeatmapTexture(slice) {
    const bw = Math.max(1, state.bounds.width);
    const bh = Math.max(1, state.bounds.height);
    // Render heatmap grid up to 1600px wide for crispness + fast LUT pass
    const heatScale = Math.min(1.0, 1600 / Math.max(bw, bh));
    const hw = Math.max(64, Math.round(bw * heatScale));
    const hh = Math.max(64, Math.round(bh * heatScale));

    if (heatAccumCanvas.width !== hw || heatAccumCanvas.height !== hh) {
      heatAccumCanvas.width = hw;
      heatAccumCanvas.height = hh;
      heatColorCanvas.width = hw;
      heatColorCanvas.height = hh;
    }

    heatAccumCtx.clearRect(0, 0, hw, hh);
    const brushR = Math.max(4, state.radius * heatScale);
    const brush = getBrushCanvas(brushR, state.intensity);
    const ox = -state.bounds.x;
    const oy = -state.bounds.y;

    const stamp = (wx, wy, weight = 1.0) => {
      const hx = (wx + ox) * heatScale - brushR;
      const hy = (wy + oy) * heatScale - brushR;
      heatAccumCtx.globalAlpha = Math.min(1.0, weight);
      heatAccumCtx.drawImage(brush, hx, hy);
    };

    const incNormalClicks = (state.mode === "drags_clicks" || state.mode === "clicks" || state.mode === "all") && state.showClicks;
    const incTypingClicks = state.mode === "typing_clicks" || ((state.mode === "drags_clicks" || state.mode === "clicks" || state.mode === "all") && state.showTypingClicks);
    const includeDrags = (state.mode === "drags_clicks" || state.mode === "drags" || state.mode === "all") && state.showDrags;
    const includeWheels = (state.mode === "drags_clicks" || state.mode === "all") && state.showWheels;
    const includeMoves = state.mode === "all";

    if (includeMoves) {
      for (let i = 0; i < slice.moves.length; i++) {
        stamp(slice.moves[i][0], slice.moves[i][1], 0.35);
      }
    }

    if (includeWheels) {
      for (const w of slice.wheels) stamp(w.x, w.y, 0.65);
    }

    if (includeDrags) {
      for (const d of slice.drags) {
        const pts = d.path || [[d.startX, d.startY], [d.endX, d.endY]];
        // Sample along drag path at ~10px intervals so long drags glow evenly
        let prev = pts[0];
        stamp(prev[0], prev[1], 0.95);
        for (let i = 1; i < pts.length; i++) {
          const cur = pts[i];
          const seg = Math.hypot(cur[0] - prev[0], cur[1] - prev[1]);
          const steps = Math.max(1, Math.floor(seg / 12));
          for (let s = 1; s <= steps; s++) {
            const t = s / steps;
            stamp(prev[0] + (cur[0] - prev[0]) * t, prev[1] + (cur[1] - prev[1]) * t, 0.55);
          }
          prev = cur;
        }
        stamp(d.endX, d.endY, 0.95);
      }
    }

    if (incNormalClicks || incTypingClicks) {
      for (const c of slice.clicks) {
        if (c.isTyping && !incTypingClicks) continue;
        if (!c.isTyping && !incNormalClicks) continue;
        stamp(c.x, c.y, 1.0);
      }
    }

    heatAccumCtx.globalAlpha = 1.0;

    // Colorize alpha channel via palette LUT
    const srcImg = heatAccumCtx.getImageData(0, 0, hw, hh);
    const outImg = heatColorCtx.createImageData(hw, hh);
    const src = srcImg.data;
    const dst = outImg.data;
    for (let i = 0; i < src.length; i += 4) {
      const a = src[i + 3];
      if (a === 0) continue;
      const li = a * 4;
      dst[i] = currentLut[li];
      dst[i + 1] = currentLut[li + 1];
      dst[i + 2] = currentLut[li + 2];
      dst[i + 3] = currentLut[li + 3];
    }
    heatColorCtx.putImageData(outImg, 0, 0);
    heatDirty = false;
  }

  function render() {
    const dpr = window.devicePixelRatio || 1;
    const rect = els.stage.getBoundingClientRect();
    const cw = Math.max(1, Math.floor(rect.width));
    const ch = Math.max(1, Math.floor(rect.height));

    if (els.canvas.width !== Math.floor(cw * dpr) || els.canvas.height !== Math.floor(ch * dpr)) {
      els.canvas.width = Math.floor(cw * dpr);
      els.canvas.height = Math.floor(ch * dpr);
    }

    if (!state.view.initialized) {
      fitViewToBounds();
    }

    const slice = getFilteredTimeSlice();
    if (heatDirty && state.showHeatmap) {
      rebuildHeatmapTexture(slice);
    }

    ctx.save();
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, cw, ch);

    // Subtle background grid
    drawBackgroundGrid(cw, ch);

    // Monitor frames & optional desktop backdrop
    if (state.showMonitors) {
      for (const m of state.monitors) {
        const [x, y] = worldToCanvas(m.x, m.y);
        const w = m.width * state.view.scale;
        const h = m.height * state.view.scale;
        ctx.fillStyle = "rgba(18, 25, 38, 0.72)";
        ctx.fillRect(x, y, w, h);
      }
    }

    if (state.backdropImg && state.backdropOpacity > 0) {
      const [bx, by] = worldToCanvas(state.bounds.x, state.bounds.y);
      const bw = state.bounds.width * state.view.scale;
      const bh = state.bounds.height * state.view.scale;
      ctx.save();
      ctx.globalAlpha = state.backdropOpacity;
      ctx.drawImage(state.backdropImg, bx, by, bw, bh);
      ctx.restore();
    }

    // Heatmap overlay
    if (state.showHeatmap && heatColorCanvas.width > 0) {
      const [hx, hy] = worldToCanvas(state.bounds.x, state.bounds.y);
      const hw = state.bounds.width * state.view.scale;
      const hh = state.bounds.height * state.view.scale;
      ctx.save();
      ctx.globalAlpha = state.heatmapOpacity;
      ctx.drawImage(heatColorCanvas, hx, hy, hw, hh);
      ctx.restore();
    }

    // Wheel events
    if (state.showWheels && (state.mode === "drags_clicks" || state.mode === "all")) {
      for (const w of slice.wheels) drawWheelMarker(w);
    }

    // Background mouse move paths
    if (state.showMoves && slice.moves.length > 1) {
      ctx.save();
      ctx.strokeStyle = "rgba(148, 163, 184, 0.25)";
      ctx.lineWidth = 1.25;
      ctx.beginPath();
      for (let i = 0; i < slice.moves.length; i++) {
        const [mx, my, mts] = slice.moves[i];
        const [cx, cy] = worldToCanvas(mx, my);
        if (i === 0 || mts - slice.moves[i - 1][2] > 1500) {
          ctx.moveTo(cx, cy);
        } else {
          ctx.lineTo(cx, cy);
        }
      }
      ctx.stroke();
      ctx.restore();
    }

    // Drag vector trails & arrows
    if (state.showDrags && state.mode !== "clicks" && state.mode !== "typing_clicks") {
      for (const d of slice.drags) {
        const isHovered = state.hoveredItem && state.hoveredItem.type === "drag" && state.hoveredItem.item.id === d.id;
        drawDragTrail(d, isHovered);
      }
    }

    // Click markers (Normal clicks and exclusive yellow Click + Typing)
    if (state.mode !== "drags") {
      const drawNormal = state.showClicks && state.mode !== "typing_clicks";
      const drawTyping = state.showTypingClicks || state.mode === "typing_clicks";
      for (const c of slice.clicks) {
        if (c.isTyping && !drawTyping) continue;
        if (!c.isTyping && !drawNormal) continue;
        const isHovered = state.hoveredItem && state.hoveredItem.type === "click" && state.hoveredItem.item.id === c.id;
        drawClickMarker(c, isHovered);
      }
    }

    // Monitor borders & labels on top so boundaries remain clear
    if (state.showMonitors) {
      for (const m of state.monitors) {
        const [x, y] = worldToCanvas(m.x, m.y);
        const w = m.width * state.view.scale;
        const h = m.height * state.view.scale;
        ctx.strokeStyle = m.primary ? "rgba(56, 189, 248, 0.45)" : "rgba(148, 163, 184, 0.28)";
        ctx.lineWidth = 1.2;
        ctx.strokeRect(x, y, w, h);

        ctx.fillStyle = "rgba(226, 232, 240, 0.65)";
        ctx.font = "11px Segoe UI, sans-serif";
        ctx.fillText(`${m.name} · ${m.width}×${m.height}`, x + 8, y + 17);
      }
    }

    ctx.restore();

    const hasAny = slice.clicks.length > 0 || slice.drags.length > 0 || slice.wheels.length > 0 || (state.showMoves && slice.moves.length > 0);
    els.emptyState.classList.toggle("hidden", hasAny);
  }

  function drawBackgroundGrid(cw, ch) {
    const step = Math.max(24, 160 * state.view.scale);
    const startX = ((state.view.offsetX % step) + step) % step;
    const startY = ((state.view.offsetY % step) + step) % step;
    ctx.strokeStyle = "rgba(255, 255, 255, 0.035)";
    ctx.lineWidth = 1;
    ctx.beginPath();
    for (let x = startX; x < cw; x += step) {
      ctx.moveTo(x, 0);
      ctx.lineTo(x, ch);
    }
    for (let y = startY; y < ch; y += step) {
      ctx.moveTo(0, y);
      ctx.lineTo(cw, y);
    }
    ctx.stroke();
  }

  function drawDragTrail(d, isHovered) {
    const color = BUTTON_COLORS[d.button] || BUTTON_COLORS.left;
    const pts = d.path && d.path.length >= 2 ? d.path : [[d.startX, d.startY], [d.endX, d.endY]];

    ctx.save();
    ctx.strokeStyle = color;
    ctx.globalAlpha = isHovered ? 1.0 : 0.68;
    ctx.lineWidth = isHovered ? 3.2 : 1.7;
    ctx.lineCap = "round";
    ctx.lineJoin = "round";

    ctx.beginPath();
    const [sx, sy] = worldToCanvas(pts[0][0], pts[0][1]);
    ctx.moveTo(sx, sy);
    for (let i = 1; i < pts.length; i++) {
      const [px, py] = worldToCanvas(pts[i][0], pts[i][1]);
      ctx.lineTo(px, py);
    }
    ctx.stroke();

    // Start anchor dot
    ctx.fillStyle = "#ffffff";
    ctx.beginPath();
    ctx.arc(sx, sy, isHovered ? 4 : 2.5, 0, Math.PI * 2);
    ctx.fill();

    // End arrowhead
    const [ex, ey] = worldToCanvas(d.endX, d.endY);
    const prev = pts[Math.max(0, pts.length - 2)];
    const [px, py] = worldToCanvas(prev[0], prev[1]);
    const angle = Math.atan2(ey - py, ex - px);
    const headLen = isHovered ? 10 : 7;

    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.moveTo(ex, ey);
    ctx.lineTo(ex - headLen * Math.cos(angle - Math.PI / 6), ey - headLen * Math.sin(angle - Math.PI / 6));
    ctx.lineTo(ex - headLen * Math.cos(angle + Math.PI / 6), ey - headLen * Math.sin(angle + Math.PI / 6));
    ctx.closePath();
    ctx.fill();
    ctx.restore();
  }

  function drawWheelMarker(w) {
    const [cx, cy] = worldToCanvas(w.x, w.y);
    const color = w.delta >= 0 ? "#fbbf24" : "#2dd4bf";
    const dir = w.delta >= 0 ? -1 : 1;
    ctx.save();
    ctx.strokeStyle = color;
    ctx.fillStyle = color;
    ctx.lineWidth = 1.4;
    ctx.beginPath();
    ctx.arc(cx, cy, 5, 0, Math.PI * 2);
    ctx.stroke();
    ctx.beginPath();
    ctx.moveTo(cx, cy + dir * 7);
    ctx.lineTo(cx - 3, cy + dir * 2);
    ctx.lineTo(cx + 3, cy + dir * 2);
    ctx.closePath();
    ctx.fill();
    ctx.restore();
  }

  function drawClickMarker(c, isHovered) {
    const color = c.isTyping ? TYPING_COLOR : (BUTTON_COLORS[c.button] || BUTTON_COLORS.left);
    const [cx, cy] = worldToCanvas(c.x, c.y);
    ctx.save();
    ctx.strokeStyle = color;
    ctx.lineWidth = isHovered ? 2.5 : (c.isTyping ? 1.8 : 1.3);
    ctx.globalAlpha = isHovered ? 1.0 : (c.isTyping ? 0.9 : 0.65);
    ctx.beginPath();
    ctx.arc(cx, cy, isHovered ? 7.2 : (c.isTyping ? 4.8 : 3.6), 0, Math.PI * 2);
    ctx.stroke();

    ctx.fillStyle = isHovered ? "#ffffff" : color;
    ctx.beginPath();
    ctx.arc(cx, cy, isHovered ? 2.8 : (c.isTyping ? 2.0 : 1.3), 0, Math.PI * 2);
    ctx.fill();
    ctx.restore();
  }

  function updateSummaryUI() {
    const s = state.summary;
    if (!s) return;
    const normalCnt = s.normalClickCount !== undefined ? s.normalClickCount : s.clickCount;
    const typingCnt = s.typingClickCount !== undefined ? s.typingClickCount : 0;
    els.statClicks.textContent = normalCnt.toLocaleString();
    if (els.statTypingClicks) els.statTypingClicks.textContent = typingCnt.toLocaleString();
    els.statDrags.textContent = s.dragCount.toLocaleString();
    if (els.statWheels) els.statWheels.textContent = (s.wheelCount || 0).toLocaleString();
    const dist = s.totalDragPx >= 10000
      ? `${(s.totalDragPx / 1000).toFixed(1)}k px`
      : `${Math.round(s.totalDragPx).toLocaleString()} px`;
    els.statDragDist.textContent = dist;
    els.statMonitors.textContent = String(state.monitors.length || 1);

    els.bdLeft.textContent = (s.buttonCounts?.left || 0).toLocaleString();
    els.bdRight.textContent = (s.buttonCounts?.right || 0).toLocaleString();
    els.bdMiddle.textContent = (s.buttonCounts?.middle || 0).toLocaleString();
  }

  function updateStatusUI(paused) {
    state.paused = paused;
    els.btnStatus.classList.toggle("active", !paused);
    els.statusText.textContent = paused ? "Tracing Paused" : "Tracing Active";
  }

  async function fetchData() {
    const includeMoves = state.mode === "all" || state.showMoves ? "1" : "0";
    const url = `/api/data?range=${encodeURIComponent(state.range)}&button=${encodeURIComponent(state.button)}&include_moves=${includeMoves}`;
    try {
      const [dataRes, statusRes] = await Promise.all([fetch(url), fetch("/api/status")]);
      if (dataRes.ok) {
        const data = await dataRes.json();
        state.clicks = data.clicks || [];
        state.drags = data.drags || [];
        state.moves = data.moves || [];
        state.wheels = data.wheels || [];
        state.summary = data.summary || null;
        if (data.monitors && data.monitors.length) {
          state.monitors = data.monitors;
        }
        if (data.bounds) {
          state.bounds = data.bounds;
        }
        heatDirty = true;
        updateSummaryUI();
        render();
      }
      if (statusRes.ok) {
        const st = await statusRes.json();
        updateStatusUI(Boolean(st.paused));
      }
    } catch (err) {
      console.error("Failed to fetch trace data", err);
    }
  }

  function findHoveredItem(cssX, cssY) {
    const slice = getFilteredTimeSlice();
    const threshold = 10;
    let best = null;
    let bestDist = threshold;

    if (state.mode !== "drags") {
      const hitNormal = state.showClicks && state.mode !== "typing_clicks";
      const hitTyping = state.showTypingClicks || state.mode === "typing_clicks";
      for (let i = slice.clicks.length - 1; i >= 0; i--) {
        const c = slice.clicks[i];
        if (c.isTyping && !hitTyping) continue;
        if (!c.isTyping && !hitNormal) continue;
        const [cx, cy] = worldToCanvas(c.x, c.y);
        const d = Math.hypot(cssX - cx, cssY - cy);
        if (d < bestDist) {
          bestDist = d;
          best = { type: "click", item: c };
        }
      }
    }

    if (state.showDrags && state.mode !== "clicks" && state.mode !== "typing_clicks") {
      for (let i = slice.drags.length - 1; i >= 0; i--) {
        const dg = slice.drags[i];
        const pts = dg.path && dg.path.length ? dg.path : [[dg.startX, dg.startY], [dg.endX, dg.endY]];
        for (let j = 0; j < pts.length; j++) {
          const [px, py] = worldToCanvas(pts[j][0], pts[j][1]);
          const d = Math.hypot(cssX - px, cssY - py);
          if (d < bestDist) {
            bestDist = d;
            best = { type: "drag", item: dg };
          }
        }
      }
    }
    return best;
  }

  function updateHoverTip(cssX, cssY) {
    const hit = findHoveredItem(cssX, cssY);
    const prevId = state.hoveredItem ? `${state.hoveredItem.type}:${state.hoveredItem.item.id}` : null;
    const nextId = hit ? `${hit.type}:${hit.item.id}` : null;
    state.hoveredItem = hit;

    if (!hit) {
      els.hoverTip.classList.add("hidden");
    } else {
      const it = hit.item;
      const when = new Date(hit.type === "click" ? it.ts : it.tsStart).toLocaleTimeString();
      if (hit.type === "click") {
        if (it.isTyping) {
          els.hoverTip.innerHTML =
            `<strong style="color:#facc15">${it.button.toUpperCase()} CLICK + TYPING</strong> · ${when}<br>` +
            `Pos: (${it.x}, ${it.y}) · Typed after: ${it.firstKeyDelayMs || 0} ms · Keys: ${it.keyCount || 1}`;
        } else {
          els.hoverTip.innerHTML =
            `<strong>${it.button.toUpperCase()} CLICK</strong> · ${when}<br>` +
            `Pos: (${it.x}, ${it.y}) · Hold: ${it.duration} ms`;
        }
      } else {
        const dur = Math.max(0, it.tsEnd - it.tsStart);
        els.hoverTip.innerHTML =
          `<strong>${it.button.toUpperCase()} DRAG</strong> · ${when}<br>` +
          `From (${it.startX}, ${it.startY}) → (${it.endX}, ${it.endY})<br>` +
          `Path: ${it.pathLength} px · Direct: ${it.distance} px · ${dur} ms`;
      }
      els.hoverTip.style.left = `${Math.min(els.stage.clientWidth - 230, cssX + 14)}px`;
      els.hoverTip.style.top = `${Math.max(8, cssY - 12)}px`;
      els.hoverTip.classList.remove("hidden");
    }

    if (prevId !== nextId) {
      render();
    }
  }

  // Wire controls
  document.querySelectorAll("#modeGroup button").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll("#modeGroup button").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      state.mode = btn.dataset.mode;
      if (state.mode === "all") {
        state.showMoves = true;
        els.chkMoves.checked = true;
      }
      heatDirty = true;
      fetchData();
    });
  });

  document.querySelectorAll("#rangeGroup button").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll("#rangeGroup button").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      state.range = btn.dataset.range;
      fetchData();
    });
  });

  document.querySelectorAll("#buttonGroup button").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll("#buttonGroup button").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      state.button = btn.dataset.btn;
      fetchData();
    });
  });

  els.paletteSelect.addEventListener("change", () => {
    state.palette = els.paletteSelect.value;
    currentLut = buildPaletteLut(state.palette);
    updatePalettePreview();
    heatDirty = true;
    render();
  });

  els.radiusSlider.addEventListener("input", () => {
    state.radius = Number(els.radiusSlider.value);
    els.radiusVal.textContent = `${state.radius}px`;
    heatDirty = true;
    render();
  });

  els.intensitySlider.addEventListener("input", () => {
    state.intensity = Number(els.intensitySlider.value) / 100;
    els.intensityVal.textContent = state.intensity.toFixed(2);
    heatDirty = true;
    render();
  });

  els.opacitySlider.addEventListener("input", () => {
    state.heatmapOpacity = Number(els.opacitySlider.value) / 100;
    els.opacityVal.textContent = `${els.opacitySlider.value}%`;
    render();
  });

  els.chkHeatmap.addEventListener("change", () => { state.showHeatmap = els.chkHeatmap.checked; heatDirty = true; render(); });
  els.chkDrags.addEventListener("change", () => { state.showDrags = els.chkDrags.checked; heatDirty = true; render(); });
  els.chkClicks.addEventListener("change", () => { state.showClicks = els.chkClicks.checked; heatDirty = true; render(); });
  els.chkTypingClicks.addEventListener("change", () => { state.showTypingClicks = els.chkTypingClicks.checked; heatDirty = true; render(); });
  els.chkMoves.addEventListener("change", () => { state.showMoves = els.chkMoves.checked; fetchData(); });
  els.chkWheels.addEventListener("change", () => { state.showWheels = els.chkWheels.checked; heatDirty = true; render(); });
  els.chkMonitors.addEventListener("change", () => { state.showMonitors = els.chkMonitors.checked; render(); });

  els.backdropOpacitySlider.addEventListener("input", () => {
    state.backdropOpacity = Number(els.backdropOpacitySlider.value) / 100;
    els.backdropOpacityVal.textContent = `${els.backdropOpacitySlider.value}%`;
    render();
  });

  els.btnStatus.addEventListener("click", async () => {
    const res = await fetch("/api/toggle-pause", { method: "POST" });
    if (res.ok) {
      const data = await res.json();
      updateStatusUI(Boolean(data.paused));
    }
  });

  els.btnLive.addEventListener("click", () => {
    state.live = !state.live;
    els.btnLive.classList.toggle("active", state.live);
    els.btnLive.textContent = state.live ? "Live: On" : "Live: Off";
  });

  els.btnBackdrop.addEventListener("click", () => {
    const img = new Image();
    img.onload = () => {
      state.backdropImg = img;
      render();
    };
    img.src = `/api/backdrop.png?t=${Date.now()}`;
  });

  els.btnExport.addEventListener("click", () => {
    window.location.href = "/api/export";
  });

  els.btnClear.addEventListener("click", async () => {
    if (!confirm("Clear all recorded mouse clicks, drags, and movement history?")) return;
    await fetch("/api/clear", { method: "POST" });
    fetchData();
  });

  els.btnStopTracer.addEventListener("click", async () => {
    if (!confirm("Stop the background tracer and reset the entire recorded dataset?")) return;
    state.live = false;
    state.playing = false;
    els.btnLive.classList.remove("active");
    els.btnLive.textContent = "Live: Off";
    els.btnStopTracer.disabled = true;
    els.btnStatus.disabled = true;
    try {
      await fetch("/api/shutdown", { method: "POST" });
    } catch (_) {
      // Server may close immediately after acknowledging
    }
    state.clicks = [];
    state.drags = [];
    state.moves = [];
    state.summary = { clickCount: 0, dragCount: 0, moveCount: 0, totalDragPx: 0, avgDragPx: 0, buttonCounts: { left: 0, right: 0, middle: 0 } };
    heatDirty = true;
    updateSummaryUI();
    els.btnStatus.classList.remove("active");
    els.statusText.textContent = "Tracer Closed · Reset";
    els.emptyState.querySelector("h3").textContent = "Background tracer closed & dataset reset";
    els.emptyState.querySelector("p").textContent = "All recorded data has been cleared. Reopen Open Visualizer.bat anytime to start a fresh session.";
    render();
  });

  els.btnFit.addEventListener("click", () => {
    fitViewToBounds();
    render();
  });

  // Playback controls
  els.speedSelect.addEventListener("change", () => {
    state.playSpeed = Number(els.speedSelect.value);
  });

  els.timelineSlider.addEventListener("input", () => {
    state.playing = false;
    els.btnPlay.textContent = "Play";
    state.playbackProgress = Number(els.timelineSlider.value) / 1000;
    els.timelineCurrent.textContent = `Showing ${Math.round(state.playbackProgress * 100)}%`;
    heatDirty = true;
    render();
  });

  els.btnPlayReset.addEventListener("click", () => {
    state.playing = false;
    els.btnPlay.textContent = "Play";
    state.playbackProgress = 1.0;
    els.timelineSlider.value = "1000";
    els.timelineCurrent.textContent = "Showing 100%";
    heatDirty = true;
    render();
  });

  els.btnPlay.addEventListener("click", () => {
    state.playing = !state.playing;
    if (state.playing && state.playbackProgress >= 0.999) {
      state.playbackProgress = 0.0;
    }
    els.btnPlay.textContent = state.playing ? "Pause" : "Play";
  });

  function getSessionSpanMs() {
    let minTs = Infinity;
    let maxTs = -Infinity;
    for (const c of state.clicks) {
      if (c.ts < minTs) minTs = c.ts;
      if (c.ts > maxTs) maxTs = c.ts;
    }
    for (const d of state.drags) {
      if (d.tsStart < minTs) minTs = d.tsStart;
      if (d.tsEnd > maxTs) maxTs = d.tsEnd;
    }
    for (const m of state.moves) {
      if (m[2] < minTs) minTs = m[2];
      if (m[2] > maxTs) maxTs = m[2];
    }
    for (const w of state.wheels) {
      if (w.ts < minTs) minTs = w.ts;
      if (w.ts > maxTs) maxTs = w.ts;
    }
    return Number.isFinite(minTs) && maxTs > minTs ? maxTs - minTs : 0;
  }

  let lastFrameTs = performance.now();
  function animLoop(now) {
    const dt = (now - lastFrameTs) / 1000;
    lastFrameTs = now;
    if (state.playing) {
      const effectiveSpanMs = Math.max(getSessionSpanMs(), 3000000);
      state.playbackProgress += (dt * 1000 * state.playSpeed) / effectiveSpanMs;
      if (state.playbackProgress >= 1.0) {
        state.playbackProgress = 1.0;
        state.playing = false;
        els.btnPlay.textContent = "Play";
      }
      els.timelineSlider.value = String(Math.round(state.playbackProgress * 1000));
      els.timelineCurrent.textContent = `Showing ${Math.round(state.playbackProgress * 100)}%`;
      heatDirty = true;
      render();
    }
    requestAnimationFrame(animLoop);
  }
  requestAnimationFrame(animLoop);

  // Canvas zoom & pan
  els.stage.addEventListener("wheel", (e) => {
    e.preventDefault();
    const rect = els.stage.getBoundingClientRect();
    const cx = e.clientX - rect.left;
    const cy = e.clientY - rect.top;
    const [wx, wy] = canvasToWorld(cx, cy);
    const factor = e.deltaY < 0 ? 1.14 : 1 / 1.14;
    const nextScale = Math.min(8.0, Math.max(0.08, state.view.scale * factor));
    state.view.scale = nextScale;
    state.view.offsetX = cx - wx * nextScale;
    state.view.offsetY = cy - wy * nextScale;
    updateZoomLabel();
    render();
  }, { passive: false });

  els.stage.addEventListener("mousedown", (e) => {
    state.panning = true;
    state.panStart = { x: e.clientX, y: e.clientY, ox: state.view.offsetX, oy: state.view.offsetY };
    els.stage.classList.add("panning");
  });

  window.addEventListener("mousemove", (e) => {
    const rect = els.stage.getBoundingClientRect();
    const cx = e.clientX - rect.left;
    const cy = e.clientY - rect.top;
    if (state.panning) {
      state.view.offsetX = state.panStart.ox + (e.clientX - state.panStart.x);
      state.view.offsetY = state.panStart.oy + (e.clientY - state.panStart.y);
      render();
    } else if (cx >= 0 && cy >= 0 && cx <= rect.width && cy <= rect.height) {
      updateHoverTip(cx, cy);
    }
  });

  window.addEventListener("mouseup", () => {
    state.panning = false;
    els.stage.classList.remove("panning");
  });

  els.stage.addEventListener("mouseleave", () => {
    els.hoverTip.classList.add("hidden");
  });

  window.addEventListener("resize", () => render());

  // Init
  updatePalettePreview();
  fetchData();
  setInterval(() => {
    if (state.live && !state.playing) {
      fetchData();
    }
  }, 2000);
})();
