(() => {
  'use strict';

  const BUILTIN_PRESETS = [
    {
      id: 'factory',
      name: '原厂默认',
      cpu: SC.DEFAULT_CURVE.slice(),
      gpu: SC.DEFAULT_CURVE.slice()
    },
    {
      id: 'gentle',
      name: '温和性能',
      cpu: SC.GENTLE_CURVE.cpu.slice(),
      gpu: SC.GENTLE_CURVE.gpu.slice()
    },
    {
      id: 'sample_silent',
      name: '静音办公',
      cpu: [0, 18, 22, 26, 32, 38, 46, 64, 90, 100],
      gpu: [0, 15, 20, 24, 30, 36, 44, 62, 90, 100]
    },
    {
      id: 'sample_cool',
      name: '满载强冷',
      cpu: [20, 35, 45, 55, 65, 74, 82, 88, 94, 100],
      gpu: [20, 32, 42, 52, 62, 72, 80, 86, 92, 100]
    }
  ];

  const MODE_CARDS = [
    { value: 'performance', label: '性能', hint: '105 W' },
    { value: 'entertainment', label: '娱乐', hint: '70 W' },
    { value: 'quiet', label: '安静', hint: '低噪' }
  ];

  const XML_PROFILE_META = {
    quiet:         { index: 0, powerId: 0, fanId: 0 },
    performance:   { index: 2, powerId: 2, fanId: 2 },
    entertainment: { index: 3, powerId: 3, fanId: 3 }
  };

  let rootEl = null;
  let canvasEl = null;
  let unsubs = [];
  let lastLockToastAt = 0;
  let selfEmitting = false;
  let offsetTimer = null;
  let curveTimer = null;
  let switchedCustomDuringDrag = false;

  function pushFanStrategy(m) {
    return SC.nativeCall('fan.setStrategy', {
      mode: m,
      subMode: SC.S.fanSub[m] || 'auto',
      silent: !!SC.S.slow[m],
      autoOffset: Number((SC.S.autoOffset && SC.S.autoOffset[m]) || 0)
    });
  }

  function pushFanCurve(m) {
    const c = SC.S.curves[m];
    return SC.nativeCall('fan.applyCurve', {
      mode: m,
      cpu: c.cpu.slice(),
      gpu: c.gpu.slice()
    });
  }

  function pushFanPresets() {
    return SC.nativeCall('fan.savePresets', {
      presets: (SC.S.fan && SC.S.fan.myPresets) || []
    });
  }

  function emitState() {
    selfEmitting = true;
    try {
      SC.emit('state');
    } finally {
      selfEmitting = false;
    }
  }

  function ensurePrivateState() {
    if (!SC.S.fan) {
      SC.S.fan = {
        target: 'cpu',
        selectedIndex: 4,
        hoverIndex: -1,
        dragIndex: -1,
        myPresets: [],
        xmlModal: null
      };
    } else if (typeof SC.S.fan.selectedIndex !== 'number') {
      SC.S.fan.selectedIndex = 4;
    }
  }

  function sanitizeCurve(arr) {
    const out = SC.TEMPS.map((_, i) => {
      const v = Number(arr && arr[i]);
      return Number.isFinite(v) ? SC.clamp(Math.round(v), 0, 100) : SC.DEFAULT_CURVE[i];
    });
    out[8] = SC.clamp(out[8], 90, 100);
    out[9] = 100;
    for (let i = 1; i <= 7; i++) {
      if (out[i] < out[i - 1]) out[i] = out[i - 1];
    }
    for (let i = 7; i >= 0; i--) {
      if (out[i] > out[i + 1]) out[i] = out[i + 1];
    }
    return out;
  }

  function setCurvePoint(arr, idx, rawVal) {
    if (idx >= 8) return false;
    const v = SC.clamp(Math.round(rawVal), 0, arr[8]);
    arr[idx] = v;
    for (let j = idx - 1; j >= 0; j--) {
      if (arr[j] > arr[j + 1]) arr[j] = arr[j + 1];
    }
    for (let j = idx + 1; j <= 7; j++) {
      if (arr[j] < arr[j - 1]) arr[j] = arr[j - 1];
    }
    return true;
  }

  function sameArray(a, b) {
    if (!a || !b || a.length !== b.length) return false;
    for (let i = 0; i < a.length; i++) {
      if (Number(a[i]) !== Number(b[i])) return false;
    }
    return true;
  }

  function warnSafetyLock() {
    const now = performance.now();
    if (now - lastLockToastAt > 1400) {
      lastLockToastAt = now;
      SC.toast('90°C 与 100°C 已锁定');
    }
  }

  function getActiveCurve() {
    return SC.S.curves[SC.S.mode][SC.S.fan.target];
  }

  function getGhostCurve() {
    const other = SC.S.fan.target === 'cpu' ? 'gpu' : 'cpu';
    return SC.S.curves[SC.S.mode][other];
  }

  function setText(el, val) {
    if (el && el.textContent !== String(val)) el.textContent = val;
  }

  function subStatusText(fanSub) {
    if (fanSub === 'max') return '双风扇满转';
    if (fanSub === 'turbo') return '满载转速上限抬升';
    if (fanSub === 'iqst') return '中载平缓升速';
    if (fanSub === 'custom') return '已启用当前自定义曲线';
    return '原厂温控';
  }

  // ===== XML 导入/导出（兼容 profile_Fan.xml） =====
  function buildProfileFanXml() {
    const lines = [
      '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>',
      '<root>'
    ];
    for (const modeKey of ['quiet', 'performance', 'entertainment']) {
      const meta = XML_PROFILE_META[modeKey];
      const curves = SC.S.curves[modeKey];
      lines.push(`  <Profile ProfileIndex="${meta.index}" Name="${modeKey}" PowerModeID="${meta.powerId}" FanID="${meta.fanId}">`);
      for (let i = 0; i < SC.TEMPS.length; i++) {
        lines.push(`    <CustomFan FanModule="0" index="${i}" duty="${curves.cpu[i]}" temp="${SC.TEMPS[i]}" />`);
      }
      for (let i = 0; i < SC.TEMPS.length; i++) {
        lines.push(`    <CustomFan FanModule="1" index="${i}" duty="${curves.gpu[i]}" temp="${SC.TEMPS[i]}" />`);
      }
      lines.push('  </Profile>');
    }
    lines.push('</root>');
    return lines.join('\n');
  }

  function parseAndApplyProfileXml(xmlText) {
    const parser = new DOMParser();
    const doc = parser.parseFromString(xmlText, 'application/xml');
    if (doc.querySelector('parsererror')) {
      SC.toast('XML 解析失败');
      return false;
    }
    const profiles = Array.from(doc.querySelectorAll('Profile'));
    if (!profiles.length) {
      SC.toast('未找到有效配置节点');
      return false;
    }
    let applied = 0;
    for (const p of profiles) {
      const nameAttr = (p.getAttribute('Name') || '').toLowerCase();
      const modeId = p.getAttribute('PowerModeID');
      let modeKey = null;
      if (nameAttr === 'quiet' || modeId === '0') modeKey = 'quiet';
      else if (nameAttr === 'performance' || modeId === '2') modeKey = 'performance';
      else if (nameAttr === 'entertainment' || modeId === '3') modeKey = 'entertainment';
      if (!modeKey) continue;

      const nextCpu = SC.S.curves[modeKey].cpu.slice();
      const nextGpu = SC.S.curves[modeKey].gpu.slice();
      for (const item of p.querySelectorAll('CustomFan')) {
        const mod = item.getAttribute('FanModule');
        const idx = parseInt(item.getAttribute('index'), 10);
        const duty = parseInt(item.getAttribute('duty'), 10);
        if (!Number.isInteger(idx) || idx < 0 || idx > 9 || !Number.isFinite(duty)) continue;
        if (mod === '0') nextCpu[idx] = duty;
        else if (mod === '1') nextGpu[idx] = duty;
      }
      SC.S.curves[modeKey].cpu = sanitizeCurve(nextCpu);
      SC.S.curves[modeKey].gpu = sanitizeCurve(nextGpu);
      applied++;
    }
    if (!applied) {
      SC.toast('未包含有效曲线');
      return false;
    }
    SC.S.fanSub[SC.S.mode] = 'custom';
    emitState();
    renderAll();
    SC.toast(`已导入 ${applied} 组曲线`);
    return true;
  }

  function downloadXmlFile(text) {
    const blob = new Blob([text], { type: 'application/xml;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = 'profile_Fan.xml';
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  // ===== Canvas 曲线绘制（无套盒，通透呼吸感） =====
  function getPlotGeom(w, h) {
    const padL = 42;
    const padR = 22;
    const padT = 30;
    const padB = 26;
    const pw = Math.max(160, w - padL - padR);
    const ph = Math.max(96, h - padT - padB);
    const t0 = SC.TEMPS[0];
    const tSpan = SC.TEMPS[SC.TEMPS.length - 1] - t0;
    const xOfTemp = t => padL + ((t - t0) / tSpan) * pw;
    const yOfDuty = d => padT + (1 - d / 100) * ph;
    const dutyOfY = y => SC.clamp((1 - (y - padT) / ph) * 100, 0, 100);
    return { padL, padR, padT, padB, pw, ph, xOfTemp, yOfDuty, dutyOfY };
  }

  function drawCurveCanvas() {
    if (!canvasEl || !rootEl) return;
    const { ctx, w, h, d } = SC.fit(canvasEl);
    if (w < 40 || h < 40) return;

    ctx.setTransform(d, 0, 0, d, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const g = getPlotGeom(w, h);
    const rgb = SC.accentRGB();
    const fgRGB = SC.colorRGB('--fg');
    const fg = SC.color('--fg');
    const muted = SC.color('--muted');
    const part = SC.color('--part');
    const red = '#ef4444';

    const activeCurve = getActiveCurve();
    const ghostCurve = getGhostCurve();
    const isCpu = SC.S.fan.target === 'cpu';
    const maxRpm = isCpu ? SC.CPU_MAX : SC.GPU_MAX;

    // 1. 90-100°C 安全锁定区
    const x90 = g.xOfTemp(90);
    const x100 = g.xOfTemp(100);
    ctx.fillStyle = 'rgba(239, 68, 68, 0.05)';
    ctx.fillRect(x90, g.padT, x100 - x90, g.ph);

    // 2. 极细网线（最小字号 12px）
    ctx.lineWidth = 1;
    ctx.font = '12px "Cascadia Mono", Consolas, monospace';

    for (let duty = 0; duty <= 100; duty += 20) {
      const y = Math.round(g.yOfDuty(duty)) + 0.5;
      ctx.strokeStyle = `rgba(${fgRGB}, ${duty === 0 ? 0.14 : 0.06})`;
      ctx.beginPath();
      ctx.moveTo(g.padL, y);
      ctx.lineTo(g.padL + g.pw, y);
      ctx.stroke();

      ctx.fillStyle = muted;
      ctx.textAlign = 'right';
      ctx.textBaseline = 'middle';
      ctx.fillText(`${duty}%`, g.padL - 8, y);
    }

    for (let i = 0; i < SC.TEMPS.length; i++) {
      const t = SC.TEMPS[i];
      const x = Math.round(g.xOfTemp(t)) + 0.5;
      if (t === 90) {
        ctx.save();
        ctx.setLineDash([4, 3]);
        ctx.strokeStyle = 'rgba(239, 68, 68, 0.45)';
        ctx.beginPath();
        ctx.moveTo(x, g.padT);
        ctx.lineTo(x, g.padT + g.ph);
        ctx.stroke();
        ctx.restore();
      } else {
        ctx.strokeStyle = `rgba(${fgRGB}, 0.045)`;
        ctx.beginPath();
        ctx.moveTo(x, g.padT);
        ctx.lineTo(x, g.padT + g.ph);
        ctx.stroke();
      }

      ctx.fillStyle = t >= 90 ? red : muted;
      ctx.textAlign = i === 0 ? 'left' : (i === 9 ? 'right' : 'center');
      ctx.textBaseline = 'top';
      ctx.fillText(t === 100 ? '100°C' : `${t}°`, x, g.padT + g.ph + 7);
    }

    ctx.fillStyle = red;
    ctx.textAlign = 'center';
    ctx.textBaseline = 'bottom';
    ctx.fillText('安全锁定', (x90 + x100) / 2, g.padT + g.ph - 8);

    // 3. 另一风扇参考虚线
    ctx.save();
    ctx.setLineDash([4, 4]);
    ctx.strokeStyle = `rgba(${fgRGB}, 0.24)`;
    ctx.lineWidth = 1.3;
    ctx.beginPath();
    for (let i = 0; i < SC.TEMPS.length; i++) {
      const x = g.xOfTemp(SC.TEMPS[i]);
      const y = g.yOfDuty(ghostCurve[i]);
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.stroke();
    ctx.restore();

    // 4. 曲线下面积渐变
    const grad = ctx.createLinearGradient(0, g.padT, 0, g.padT + g.ph);
    grad.addColorStop(0, `rgba(${rgb}, 0.22)`);
    grad.addColorStop(1, `rgba(${rgb}, 0)`);

    ctx.beginPath();
    ctx.moveTo(g.xOfTemp(SC.TEMPS[0]), g.yOfDuty(0));
    for (let i = 0; i < SC.TEMPS.length; i++) {
      ctx.lineTo(g.xOfTemp(SC.TEMPS[i]), g.yOfDuty(activeCurve[i]));
    }
    ctx.lineTo(g.xOfTemp(SC.TEMPS[9]), g.yOfDuty(0));
    ctx.closePath();
    ctx.fillStyle = grad;
    ctx.fill();

    // 5. 主曲线折线
    ctx.lineWidth = 2;
    ctx.beginPath();
    for (let i = 0; i <= 8; i++) {
      const x = g.xOfTemp(SC.TEMPS[i]);
      const y = g.yOfDuty(activeCurve[i]);
      if (i === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.strokeStyle = `rgb(${rgb})`;
    ctx.stroke();

    ctx.beginPath();
    ctx.moveTo(g.xOfTemp(SC.TEMPS[8]), g.yOfDuty(activeCurve[8]));
    ctx.lineTo(g.xOfTemp(SC.TEMPS[9]), g.yOfDuty(activeCurve[9]));
    ctx.strokeStyle = red;
    ctx.stroke();

    // 6. 实时温度标记
    const liveTemp = SC.clamp(isCpu ? SC.A.cpuT : SC.A.gpuT, SC.TEMPS[0], SC.TEMPS[9]);
    const liveRpm = isCpu ? SC.A.cpuRpm : SC.A.gpuRpm;
    const liveCurveDuty = SC.interp(liveTemp, activeCurve);
    const liveX = g.xOfTemp(liveTemp);
    const liveY = g.yOfDuty(liveCurveDuty);

    ctx.save();
    ctx.setLineDash([2, 3]);
    ctx.strokeStyle = `rgba(${rgb}, 0.72)`;
    ctx.lineWidth = 1.4;
    ctx.beginPath();
    ctx.moveTo(liveX, g.padT - 4);
    ctx.lineTo(liveX, g.padT + g.ph);
    ctx.stroke();
    ctx.restore();

    ctx.fillStyle = part;
    ctx.strokeStyle = `rgb(${rgb})`;
    ctx.lineWidth = 2;
    ctx.fillRect(liveX - 4.5, liveY - 4.5, 9, 9);
    ctx.strokeRect(liveX - 4.5, liveY - 4.5, 9, 9);

    const liveLabel = `${Math.round(liveTemp)}°C · ${Math.round(liveCurveDuty)}%`;
    ctx.font = '12px "Cascadia Mono", Consolas, monospace';
    const lw = ctx.measureText(liveLabel).width + 12;
    const lxBox = SC.clamp(liveX - lw / 2, g.padL + 2, g.padL + g.pw - lw - 2);
    ctx.fillStyle = part;
    ctx.strokeStyle = `rgb(${rgb})`;
    ctx.lineWidth = 1;
    ctx.fillRect(lxBox, 3, lw, 22);
    ctx.strokeRect(lxBox, 3, lw, 22);
    ctx.fillStyle = fg;
    ctx.textAlign = 'left';
    ctx.textBaseline = 'middle';
    ctx.fillText(liveLabel, lxBox + 6, 14);

    // 7. 10 个节点方点与数值标签
    const hoverIdx = SC.S.fan.hoverIndex;
    const dragIdx = SC.S.fan.dragIndex;
    const selIdx = SC.S.fan.selectedIndex;
    const activeBubbleIdx = dragIdx >= 0 ? dragIdx : (hoverIdx >= 0 ? hoverIdx : -1);

    for (let i = 0; i < SC.TEMPS.length; i++) {
      const x = g.xOfTemp(SC.TEMPS[i]);
      const y = g.yOfDuty(activeCurve[i]);
      const locked = i >= 8;
      const focused = i === hoverIdx || i === dragIdx;
      const selected = i === selIdx;
      const size = focused ? 10 : 8;
      const half = size / 2;

      ctx.fillStyle = focused ? (locked ? red : `rgb(${rgb})`) : part;
      ctx.strokeStyle = locked ? red : `rgb(${rgb})`;
      ctx.lineWidth = focused || selected ? 2 : 1.6;
      ctx.fillRect(x - half, y - half, size, size);
      ctx.strokeRect(x - half, y - half, size, size);

      if (selected || focused) {
        ctx.strokeStyle = locked ? 'rgba(239, 68, 68, 0.55)' : `rgba(${rgb}, 0.55)`;
        ctx.lineWidth = 1;
        ctx.strokeRect(x - half - 3, y - half - 3, size + 6, size + 6);
      }

      if (i === activeBubbleIdx) continue;

      const label = `${activeCurve[i]}%`;
      ctx.font = '12px "Cascadia Mono", Consolas, monospace';
      ctx.fillStyle = locked ? red : (selected ? fg : muted);
      ctx.textAlign = i === 0 ? 'left' : (i === 9 ? 'right' : 'center');

      const steepStart = i === 0 && activeCurve[0] <= 12 && activeCurve[1] - activeCurve[0] >= 12;
      const placeBelow = activeCurve[i] >= 88;
      ctx.textBaseline = steepStart ? 'bottom' : (placeBelow ? 'top' : 'bottom');
      const tx = steepStart ? x + 12 : (i === 0 ? x + 4 : (i === 9 ? x - 4 : x));
      const ty = steepStart ? y - 2 : (placeBelow ? y + 10 : y - 10);
      ctx.fillText(label, tx, ty);
    }

    // 8. 悬停 / 拖动节点时浮动气泡显示百分比与转速
    if (activeBubbleIdx >= 0) {
      const idx = activeBubbleIdx;
      const x = g.xOfTemp(SC.TEMPS[idx]);
      const y = g.yOfDuty(activeCurve[idx]);
      const duty = activeCurve[idx];
      const rpm = Math.round((duty / 100) * maxRpm);
      const locked = idx >= 8;
      const text = locked
        ? `${SC.TEMPS[idx]}°C · ${duty}% · 锁定`
        : `${SC.TEMPS[idx]}°C · ${duty}% · ${rpm} rpm`;
      ctx.font = '12px "Cascadia Mono", Consolas, monospace';
      const bw = ctx.measureText(text).width + 14;
      const bh = 24;
      const bx = SC.clamp(x - bw / 2, g.padL + 4, g.padL + g.pw - bw - 4);
      const by = y > g.padT + 44 ? y - bh - 12 : y + 12;

      ctx.fillStyle = part;
      ctx.strokeStyle = locked ? red : `rgb(${rgb})`;
      ctx.lineWidth = 1.2;
      ctx.fillRect(bx, by, bw, bh);
      ctx.strokeRect(bx, by, bw, bh);

      ctx.fillStyle = locked ? red : fg;
      ctx.textAlign = 'left';
      ctx.textBaseline = 'middle';
      ctx.fillText(text, bx + 7, by + bh / 2);
    }

    // 9. 更新左侧大号读数
    const realPct = Math.round((liveRpm / maxRpm) * 100);
    setText(rootEl.querySelector('#fan-big-rpm'), Math.round(liveRpm));
    setText(rootEl.querySelector('#fan-r-temp'), `${Math.round(liveTemp)} °C`);
    setText(rootEl.querySelector('#fan-r-duty'), `${realPct} %`);
    setText(rootEl.querySelector('#fan-r-max'), `${maxRpm} rpm`);
  }

  // ===== 指针交互与步进微调 =====
  function hitTestNode(clientX, clientY) {
    if (!canvasEl) return -1;
    const rect = canvasEl.getBoundingClientRect();
    const x = clientX - rect.left;
    const y = clientY - rect.top;
    const g = getPlotGeom(rect.width, rect.height);
    const activeCurve = getActiveCurve();

    let bestIdx = -1;
    let bestDist = Infinity;
    for (let i = 0; i < SC.TEMPS.length; i++) {
      const nx = g.xOfTemp(SC.TEMPS[i]);
      const ny = g.yOfDuty(activeCurve[i]);
      const dx = Math.abs(x - nx);
      const dy = Math.abs(y - ny);
      const dist = Math.hypot(dx, dy);
      if (dx <= 22 && dy <= 28 && dist < bestDist) {
        bestDist = dist;
        bestIdx = i;
      }
    }
    return bestIdx;
  }

  function applyPointerDrag(clientY) {
    if (!canvasEl) return;
    const idx = SC.S.fan.dragIndex;
    if (idx < 0) return;
    if (idx >= 8) {
      warnSafetyLock();
      return;
    }
    const rect = canvasEl.getBoundingClientRect();
    const g = getPlotGeom(rect.width, rect.height);
    const duty = g.dutyOfY(clientY - rect.top);
    setCurvePoint(getActiveCurve(), idx, duty);

    if (SC.S.fanSub[SC.S.mode] !== 'custom') {
      SC.S.fanSub[SC.S.mode] = 'custom';
      switchedCustomDuringDrag = true;
      renderDeck();
    } else {
      renderPresets();
    }
    renderStageMeta();
    renderNodeStepper();
    drawCurveCanvas();
    emitState();
  }

  function stepSelectedNode(delta) {
    const idx = SC.S.fan.selectedIndex;
    if (idx < 0 || idx > 9) return;
    if (idx >= 8) {
      warnSafetyLock();
      return;
    }
    const m = SC.S.mode;
    const curve = getActiveCurve();
    setCurvePoint(curve, idx, curve[idx] + delta);
    const switched = SC.S.fanSub[m] !== 'custom';
    if (switched) {
      SC.S.fanSub[m] = 'custom';
      renderDeck();
    } else {
      renderPresets();
    }
    renderStageMeta();
    renderNodeStepper();
    drawCurveCanvas();
    emitState();

    clearTimeout(curveTimer);
    curveTimer = setTimeout(() => {
      pushFanCurve(m);
      if (switched) pushFanStrategy(m);
    }, 120);
  }

  function bindCanvasEvents() {
    if (!canvasEl) return;

    canvasEl.addEventListener('pointerdown', e => {
      const idx = hitTestNode(e.clientX, e.clientY);
      if (idx < 0) return;
      SC.S.fan.selectedIndex = idx;
      SC.S.fan.hoverIndex = idx;
      renderNodeStepper();
      if (idx >= 8) {
        drawCurveCanvas();
        warnSafetyLock();
        return;
      }
      SC.S.fan.dragIndex = idx;
      canvasEl.setPointerCapture(e.pointerId);
      applyPointerDrag(e.clientY);
    });

    canvasEl.addEventListener('pointermove', e => {
      if (SC.S.fan.dragIndex >= 0) {
        applyPointerDrag(e.clientY);
        return;
      }
      const idx = hitTestNode(e.clientX, e.clientY);
      if (idx !== SC.S.fan.hoverIndex) {
        SC.S.fan.hoverIndex = idx;
        canvasEl.style.cursor = idx >= 8 ? 'not-allowed' : (idx >= 0 ? 'ns-resize' : 'crosshair');
        drawCurveCanvas();
      }
    });

    const stopDrag = e => {
      if (SC.S.fan.dragIndex >= 0) {
        SC.S.fan.dragIndex = -1;
        if (canvasEl.hasPointerCapture && canvasEl.hasPointerCapture(e.pointerId)) {
          canvasEl.releasePointerCapture(e.pointerId);
        }
        renderPresets();
        drawCurveCanvas();
        const m = SC.S.mode;
        pushFanCurve(m);
        if (switchedCustomDuringDrag) {
          switchedCustomDuringDrag = false;
          pushFanStrategy(m);
        }
      }
    };
    canvasEl.addEventListener('pointerup', stopDrag);
    canvasEl.addEventListener('pointercancel', stopDrag);
    canvasEl.addEventListener('pointerleave', () => {
      if (SC.S.fan.dragIndex < 0 && SC.S.fan.hoverIndex !== -1) {
        SC.S.fan.hoverIndex = -1;
        drawCurveCanvas();
      }
    });

    canvasEl.addEventListener('keydown', e => {
      if (e.key === 'ArrowUp' || e.key === 'ArrowRight') {
        e.preventDefault();
        stepSelectedNode(e.shiftKey ? 5 : 1);
      } else if (e.key === 'ArrowDown' || e.key === 'ArrowLeft') {
        e.preventDefault();
        stepSelectedNode(e.shiftKey ? -5 : -1);
      }
    });
  }

  // ===== 局部与全量渲染 =====
  function renderStageMeta() {
    if (!rootEl) return;
    const m = SC.S.mode;
    const f = SC.S.fanSub[m] || 'auto';
    const md = SC.MODES[m];
    setText(rootEl.querySelector('#fan-curve-meta'), f === 'custom'
      ? `${md.name} · 自定义生效`
      : `${md.name} · ${SC.FAN_LABELS[f]}`);
  }

  function renderTargetSwitch() {
    if (!rootEl) return;
    const holder = rootEl.querySelector('#fan-target-holder');
    if (holder) {
      holder.innerHTML = SC.ui.segmented({
        id: 'fanTargetSeg',
        full: true,
        className: 'fan-target-seg',
        attr: 'data-fan-target',
        value: SC.S.fan.target,
        items: [
          { value: 'cpu', label: 'CPU 风扇' },
          { value: 'gpu', label: 'GPU 风扇' }
        ]
      });
    }
  }

  function renderNodeStepper() {
    if (!rootEl) return;
    const el = rootEl.querySelector('#fan-node-step');
    if (!el) return;
    const idx = SC.clamp(SC.S.fan.selectedIndex, 0, 9);
    const t = SC.TEMPS[idx];
    const duty = getActiveCurve()[idx];
    const maxRpm = SC.S.fan.target === 'cpu' ? SC.CPU_MAX : SC.GPU_MAX;
    const rpm = Math.round((duty / 100) * maxRpm);
    const locked = idx >= 8;

    el.innerHTML = `
      <span class="mono">${t}°C</span>
      ${SC.ui.button({ id: 'fanNodeDec', label: '−', size: 'sm', disabled: locked })}
      <span class="fan-node-duty mono">${duty}%</span>
      ${SC.ui.button({ id: 'fanNodeInc', label: '+', size: 'sm', disabled: locked })}
      <span class="mono ${locked ? 'sc-danger' : ''}">${rpm} rpm${locked ? ' · 锁定' : ''}</span>
    `;
  }

  function renderDeck() {
    if (!rootEl) return;
    const S = SC.S;
    const m = S.mode;
    const f = S.fanSub[m] || 'auto';
    const md = SC.MODES[m];

    const modeHolder = rootEl.querySelector('#fan-mode-holder');
    if (modeHolder) {
      modeHolder.innerHTML = SC.ui.segmented({
        id: 'fanModeSeg',
        full: true,
        className: 'fan-mode-seg',
        attr: 'data-fan-mode',
        value: m,
        items: MODE_CARDS
      });
    }

    setText(rootEl.querySelector('#fan-deck-meta'), `${md.name} · ${SC.FAN_LABELS[f]}`);

    const chipsEl = rootEl.querySelector('#fan-sub-chips');
    if (chipsEl) {
      chipsEl.innerHTML = md.fans.map(id =>
        SC.ui.button({
          label: SC.FAN_LABELS[id],
          size: 'sm',
          active: f === id,
          attr: `data-fan-sub="${id}"`
        })
      ).join('');
    }

    const autoArea = rootEl.querySelector('#fan-auto-area');
    if (autoArea) {
      if (f === 'auto') {
        const hasSlow = m !== 'performance';
        const offset = Number(S.autoOffset[m] || 0);
        autoArea.innerHTML = `<div class="fan-auto-lines">
          ${hasSlow ? SC.ui.toggle({ id: 'fanSlowSwitch', checked: !!S.slow[m], label: '寂静模式' }) : ''}
          <div class="fan-offset-row">
            <span class="sc-muted">自动增量</span>
            <input type="range" class="sc-slider" id="fanOffsetSlider" min="0" max="100" step="1" value="${offset}">
            <span class="fan-offset-val mono" id="fanOffsetVal">+${offset}%</span>
          </div>
        </div>`;
        SC.ui.syncSliders(autoArea);
      } else {
        autoArea.innerHTML = `<div class="fan-sub-note">${SC.esc(subStatusText(f))}</div>`;
      }
    }

    renderPresets();
  }

  function renderPresets() {
    if (!rootEl) return;
    const grid = rootEl.querySelector('#fan-preset-grid');
    if (!grid) return;
    const cur = SC.S.curves[SC.S.mode];
    const all = [...BUILTIN_PRESETS, ...SC.S.fan.myPresets];

    grid.innerHTML = all.map(p => {
      const on = sameArray(cur.cpu, p.cpu) && sameArray(cur.gpu, p.gpu);
      const del = p.user
        ? `<button type="button" class="fan-preset-del" data-del-preset="${SC.esc(p.id)}" title="删除">✕</button>`
        : '';
      return `<button type="button" class="fan-preset-tile ${on ? 'on' : ''}" data-apply-preset="${SC.esc(p.id)}">
        <span>${SC.esc(p.name)}</span>${del}
      </button>`;
    }).join('');
  }

  function renderXmlModal() {
    if (!rootEl) return;
    const holder = rootEl.querySelector('#fanModalHolder');
    if (!holder) return;
    const modal = SC.S.fan.xmlModal;
    if (!modal) {
      holder.innerHTML = '';
      return;
    }
    const isExport = modal.mode === 'export';
    holder.innerHTML = `<div class="fan-modal-backdrop" id="fanModalBackdrop">
      <div class="fan-modal">
        <div class="fan-modal-head">
          <span class="sc-label">${isExport ? '导出配置' : '导入配置'}</span>
          <span class="sc-meta mono">profile_Fan.xml</span>
        </div>
        <textarea class="fan-xml-area" id="fanXmlTextarea" ${isExport ? 'readonly' : ''}>${SC.esc(modal.text)}</textarea>
        <div class="fan-modal-foot">
          ${isExport
            ? `${SC.ui.button({ id: 'fanXmlCopy', label: '复制' })}${SC.ui.button({ id: 'fanXmlDownload', label: '下载 XML', variant: 'accent' })}`
            : `${SC.ui.button({ id: 'fanXmlPickFile', label: '选择本地文件' })}${SC.ui.button({ id: 'fanXmlApply', label: '应用曲线', variant: 'accent' })}`}
          ${SC.ui.button({ id: 'fanXmlClose', label: '关闭' })}
        </div>
      </div>
    </div>`;
  }

  function renderAll() {
    renderStageMeta();
    renderTargetSwitch();
    renderNodeStepper();
    renderDeck();
    renderXmlModal();
    drawCurveCanvas();
  }

  // ===== 事件委托 =====
  function bindRootEvents() {
    if (!rootEl) return;

    rootEl.addEventListener('click', e => {
      const delBtn = e.target.closest('[data-del-preset]');
      if (delBtn) {
        e.stopPropagation();
        const id = delBtn.dataset.delPreset;
        SC.S.fan.myPresets = SC.S.fan.myPresets.filter(p => p.id !== id);
        renderPresets();
        pushFanPresets();
        SC.toast('已删除预设');
        return;
      }

      const modeBtn = e.target.closest('[data-fan-mode]');
      if (modeBtn) {
        const m = modeBtn.dataset.fanMode;
        if (m !== SC.S.mode) SC.setMode(m);
        return;
      }

      const subBtn = e.target.closest('[data-fan-sub]');
      if (subBtn) {
        const m = SC.S.mode;
        SC.S.fanSub[m] = subBtn.dataset.fanSub;
        emitState();
        renderStageMeta();
        renderDeck();
        pushFanStrategy(m);
        return;
      }

      if (e.target.closest('#fanSlowSwitch')) {
        const m = SC.S.mode;
        if (m !== 'performance') {
          SC.S.slow[m] = !SC.S.slow[m];
          emitState();
          renderDeck();
          pushFanStrategy(m);
        }
        return;
      }

      const tgtBtn = e.target.closest('[data-fan-target]');
      if (tgtBtn) {
        SC.S.fan.target = tgtBtn.dataset.fanTarget;
        SC.S.fan.hoverIndex = -1;
        renderTargetSwitch();
        renderNodeStepper();
        drawCurveCanvas();
        return;
      }

      if (e.target.closest('#fanNodeDec')) {
        stepSelectedNode(e.shiftKey ? -5 : -1);
        return;
      }
      if (e.target.closest('#fanNodeInc')) {
        stepSelectedNode(e.shiftKey ? 5 : 1);
        return;
      }

      const presetBtn = e.target.closest('[data-apply-preset]');
      if (presetBtn) {
        const id = presetBtn.dataset.applyPreset;
        const all = [...BUILTIN_PRESETS, ...SC.S.fan.myPresets];
        const found = all.find(p => p.id === id);
        if (found) {
          const m = SC.S.mode;
          SC.S.curves[m].cpu = sanitizeCurve(found.cpu);
          SC.S.curves[m].gpu = sanitizeCurve(found.gpu);
          SC.S.fanSub[m] = 'custom';
          emitState();
          renderAll();
          pushFanCurve(m);
          pushFanStrategy(m);
          SC.toast(`已应用「${found.name}」`);
        }
        return;
      }

      if (e.target.closest('#fanSavePresetBtn')) {
        const inp = rootEl.querySelector('#fanPresetNameInput');
        const raw = inp ? inp.value.trim() : '';
        const name = raw || `预设 ${SC.S.fan.myPresets.length + 1}`;
        const cur = SC.S.curves[SC.S.mode];
        SC.S.fan.myPresets.push({
          id: 'user_' + Date.now(),
          name,
          user: true,
          cpu: cur.cpu.slice(),
          gpu: cur.gpu.slice()
        });
        if (inp) inp.value = '';
        renderPresets();
        pushFanPresets();
        SC.toast(`已保存「${name}」`);
        return;
      }

      if (e.target.closest('#fanExportXmlBtn')) {
        if (SC.isNative) {
          SC.nativeCall('fan.exportXml', { curves: SC.S.curves, xml: buildProfileFanXml() }).then(res => {
            if (res && res.ok && res.message) SC.toast(res.message);
          });
        } else {
          SC.S.fan.xmlModal = { mode: 'export', text: buildProfileFanXml() };
          renderXmlModal();
        }
        return;
      }

      if (e.target.closest('#fanImportXmlBtn')) {
        if (SC.isNative) {
          SC.nativeCall('fan.importXml', {}).then(res => {
            if (!res || !res.ok || !res.data) return;
            if (res.data.curves) {
              for (const mk of SC.ORDER) {
                if (res.data.curves[mk]) {
                  if (Array.isArray(res.data.curves[mk].cpu)) SC.S.curves[mk].cpu = sanitizeCurve(res.data.curves[mk].cpu);
                  if (Array.isArray(res.data.curves[mk].gpu)) SC.S.curves[mk].gpu = sanitizeCurve(res.data.curves[mk].gpu);
                }
              }
              SC.S.fanSub[SC.S.mode] = 'custom';
              emitState();
              renderAll();
              if (res.message) SC.toast(res.message);
            } else if (res.data.xml) {
              parseAndApplyProfileXml(res.data.xml);
            }
          });
        } else {
          SC.S.fan.xmlModal = { mode: 'import', text: buildProfileFanXml() };
          renderXmlModal();
        }
        return;
      }

      if (e.target.closest('#fanResetBtn')) {
        const m = SC.S.mode;
        SC.S.curves[m].cpu = SC.DEFAULT_CURVE.slice();
        SC.S.curves[m].gpu = SC.DEFAULT_CURVE.slice();
        SC.S.fanSub[m] = 'auto';
        SC.S.autoOffset[m] = 0;
        if (m !== 'performance') SC.S.slow[m] = true;
        emitState();
        renderAll();
        SC.nativeCall('fan.resetDefault', { allModes: false, mode: m });
        SC.toast(`已恢复${SC.MODES[m].name}默认`);
        return;
      }

      if (e.target.closest('#fanXmlClose') || e.target.id === 'fanModalBackdrop') {
        SC.S.fan.xmlModal = null;
        renderXmlModal();
        return;
      }
      if (e.target.closest('#fanXmlDownload')) {
        const ta = rootEl.querySelector('#fanXmlTextarea');
        if (ta) downloadXmlFile(ta.value);
        SC.toast('已导出 profile_Fan.xml');
        return;
      }
      if (e.target.closest('#fanXmlCopy')) {
        const ta = rootEl.querySelector('#fanXmlTextarea');
        if (ta && navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(ta.value).then(() => SC.toast('已复制 XML'));
        }
        return;
      }
      if (e.target.closest('#fanXmlPickFile')) {
        const fileInp = rootEl.querySelector('#fanXmlFileInput');
        if (fileInp) fileInp.click();
        return;
      }
      if (e.target.closest('#fanXmlApply')) {
        const ta = rootEl.querySelector('#fanXmlTextarea');
        if (ta && parseAndApplyProfileXml(ta.value)) {
          SC.S.fan.xmlModal = null;
          renderXmlModal();
        }
      }
    });

    rootEl.addEventListener('input', e => {
      if (e.target.id === 'fanOffsetSlider') {
        const m = SC.S.mode;
        const val = SC.clamp(Math.round(Number(e.target.value)), 0, 100);
        SC.S.autoOffset[m] = val;
        setText(rootEl.querySelector('#fanOffsetVal'), `+${val}%`);
        emitState();
        clearTimeout(offsetTimer);
        offsetTimer = setTimeout(() => pushFanStrategy(m), 90);
      }
    });

    rootEl.addEventListener('keydown', e => {
      if (e.key === 'Enter' && e.target.id === 'fanPresetNameInput') {
        e.preventDefault();
        const btn = rootEl.querySelector('#fanSavePresetBtn');
        if (btn) btn.click();
      }
    });

    rootEl.addEventListener('change', e => {
      if (e.target.id === 'fanXmlFileInput') {
        const file = e.target.files && e.target.files[0];
        if (!file) return;
        const reader = new FileReader();
        reader.onload = () => {
          const text = String(reader.result || '');
          const ta = rootEl.querySelector('#fanXmlTextarea');
          if (ta) ta.value = text;
          if (parseAndApplyProfileXml(text)) {
            SC.S.fan.xmlModal = null;
            renderXmlModal();
          }
        };
        reader.readAsText(file, 'utf-8');
        e.target.value = '';
      }
    });
  }

  function mount(root) {
    ensurePrivateState();

    rootEl = document.createElement('div');
    rootEl.className = 'fan-shell';
    rootEl.innerHTML = `
      <section class="fan-stage">
        <div class="fan-readout">
          <div id="fan-target-holder"></div>
          <div class="fan-big-wrap">
            ${SC.ui.big({ value: Math.round(SC.A.cpuRpm), unit: 'rpm', id: 'fan-big-rpm' })}
          </div>
          ${SC.ui.rows([
            { key: '核心温度', value: Math.round(SC.A.cpuT) + ' °C', id: 'fan-r-temp' },
            { key: '当前占空比', value: Math.round((SC.A.cpuRpm / SC.CPU_MAX) * 100) + ' %', id: 'fan-r-duty' },
            { key: '转速上限', value: SC.CPU_MAX + ' rpm', id: 'fan-r-max' }
          ])}
        </div>

        <div class="fan-curve-stage">
          <div class="fan-curve-head">
            <span class="sc-label">10 点温控曲线</span>
            <span class="sc-meta mono" id="fan-curve-meta"></span>
          </div>
          <canvas class="fan-canvas" id="fanCurveCanvas" tabindex="0"></canvas>
          <div class="fan-curve-bar">
            <div class="fan-node-step" id="fan-node-step"></div>
            <div class="fan-legend">
              <span class="fan-legend-item"><i class="fan-swatch-line"></i>当前曲线</span>
              <span class="fan-legend-item"><i class="fan-swatch-ghost"></i>参考曲线</span>
              <span class="fan-legend-item"><i class="fan-swatch-red"></i>高温锁定</span>
            </div>
          </div>
        </div>
      </section>

      <section class="fan-deck">
        <div class="fan-deck-col">
          <div class="fan-deck-head">
            <span class="sc-label">模式与策略</span>
            <span class="sc-meta mono" id="fan-deck-meta"></span>
          </div>
          <div id="fan-mode-holder"></div>
          <div class="fan-sub-chips" id="fan-sub-chips"></div>
          <div id="fan-auto-area"></div>
        </div>

        <div class="fan-deck-sep"></div>

        <div class="fan-deck-col">
          <div class="fan-deck-head">
            <span class="sc-label">曲线预设</span>
            <span class="sc-meta mono">CPU / GPU 同步</span>
          </div>
          <div class="fan-preset-grid" id="fan-preset-grid"></div>
          <div class="fan-preset-foot">
            <div class="fan-save-row">
              <input type="text" class="sc-input fan-name-input" id="fanPresetNameInput" maxlength="16" placeholder="预设名称">
              ${SC.ui.button({ id: 'fanSavePresetBtn', label: '另存预设', size: 'sm', variant: 'accent' })}
            </div>
            <div class="fan-tool-row">
              ${SC.ui.button({ id: 'fanImportXmlBtn', label: '导入 XML', size: 'sm' })}
              ${SC.ui.button({ id: 'fanExportXmlBtn', label: '导出 XML', size: 'sm' })}
              ${SC.ui.button({ id: 'fanResetBtn', label: '恢复默认', size: 'sm', variant: 'danger' })}
            </div>
          </div>
        </div>
      </section>

      <input type="file" id="fanXmlFileInput" accept=".xml,text/xml" hidden>
      <div id="fanModalHolder"></div>
    `;

    root.innerHTML = '';
    root.appendChild(rootEl);
    canvasEl = rootEl.querySelector('#fanCurveCanvas');

    bindRootEvents();
    bindCanvasEvents();
    renderAll();

    unsubs = [
      SC.on('mode', () => renderAll()),
      SC.on('theme', () => drawCurveCanvas()),
      SC.on('state', () => {
        if (selfEmitting) return;
        renderAll();
      })
    ];
  }

  function unmount() {
    clearTimeout(offsetTimer);
    clearTimeout(curveTimer);
    while (unsubs.length) {
      const fn = unsubs.pop();
      if (typeof fn === 'function') fn();
    }
    if (SC.S && SC.S.fan) {
      SC.S.fan.dragIndex = -1;
      SC.S.fan.hoverIndex = -1;
    }
    canvasEl = null;
    rootEl = null;
  }

  function frame() {
    if (!rootEl || !canvasEl) return;
    drawCurveCanvas();
  }

  SC.registerPage('fan', {
    title: '风扇曲线',
    mount,
    unmount,
    frame
  });
})();
