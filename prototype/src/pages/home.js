/*
 * ShadowControl v4 — 首页（无框开放画布与实时遥测）
 */
(function () {
  'use strict';

  const N_T = 48;
  let rotAngleC = 0;
  let rotAngleG = 0;

  function newPart(side, init) {
    const [a, b] = side ? [346, 458] : [62, 174];
    return {
      side,
      x: a + Math.random() * (b - a),
      y: init ? Math.random() * 46 : 44 + Math.random() * 4,
      v: 0.6 + Math.random() * 0.8
    };
  }
  const parts = Array.from({ length: 48 }, (_, i) => newPart(i % 2, true));

  function arraysEqual(a, b) {
    if (!a || !b || a.length !== b.length) return false;
    for (let i = 0; i < a.length; i++) {
      if (a[i] !== b[i]) return false;
    }
    return true;
  }

  function modeNoteText(mode) {
    if (mode === 'performance') return '性能优先 · GPU 功耗墙 105 W';
    if (mode === 'entertainment') return '均衡释放 · GPU 功耗墙 70 W';
    return '低噪节能 · 适合轻载办公';
  }

  function fanCaptionText() {
    const S = SC.S;
    const m = S.mode;
    const f = S.fanSub[m] || 'auto';
    if (f === 'max') return `双风扇满转 · ${SC.CPU_MAX} / ${SC.GPU_MAX} rpm`;
    if (f === 'turbo') return 'Turbo · 抬高满载转速上限';
    if (f === 'iqst') return 'IQST · 中负载平滑升速';
    if (f === 'custom') {
      const curve = (S.curves && S.curves[m]) || { cpu: SC.DEFAULT_CURVE, gpu: SC.DEFAULT_CURVE };
      if (arraysEqual(curve.cpu, SC.GENTLE_CURVE.cpu) && arraysEqual(curve.gpu, SC.GENTLE_CURVE.gpu)) {
        return '自定义曲线 · 温和性能表';
      }
      if (arraysEqual(curve.cpu, SC.DEFAULT_CURVE) && arraysEqual(curve.gpu, SC.DEFAULT_CURVE)) {
        return '自定义曲线 · 沿用原厂默认';
      }
      const cDuty = Math.round(SC.interp(SC.A.cpuT, curve.cpu));
      const gDuty = Math.round(SC.interp(SC.A.gpuT, curve.gpu));
      return `自定义曲线 · CPU ${cDuty}% / GPU ${gDuty}%`;
    }
    const off = (S.autoOffset && S.autoOffset[m]) || 0;
    const offStr = off > 0 ? ` · 增量 +${off}%` : '';
    if (m === 'performance') return `原厂温控 · 67°C 约 4100 rpm${offStr}`;
    if (S.slow[m]) {
      return (m === 'entertainment' ? '原厂温控 + 寂静 · 约 2840 rpm' : '原厂温控 + 寂静 · 低噪优先') + offStr;
    }
    return `原厂温控${offStr}`;
  }

  function machineSvgMarkup() {
    const batPct = SC.clamp(SC.S.bat ? SC.S.bat.level : 89, 0, 100);
    const batFillW = Math.round(154 * (batPct / 100));
    return `
      <svg viewBox="0 0 520 330" id="home-machine-svg" aria-label="Shadow SH16-71 散热俯视图">
        <defs>
          <linearGradient id="homeChassisG" x1="0" y1="0" x2="0" y2="1">
            <stop offset="0" style="stop-color: var(--surface)" />
            <stop offset="1" style="stop-color: color-mix(in srgb, var(--well) 50%, var(--part))" />
          </linearGradient>
          <linearGradient id="homePipeG" x1="0" y1="0" x2="1" y2="1">
            <stop offset="0" style="stop-color: color-mix(in srgb, var(--muted) 72%, var(--part))" />
            <stop offset="0.5" style="stop-color: color-mix(in srgb, var(--faint) 72%, var(--part))" />
            <stop offset="1" style="stop-color: color-mix(in srgb, var(--faint) 42%, var(--part))" />
          </linearGradient>
          <linearGradient id="homeBladeG" x1="0" y1="1" x2="0" y2="0">
            <stop offset="0" style="stop-color: var(--faint); stop-opacity: 0.92" />
            <stop offset="1" style="stop-color: var(--accent); stop-opacity: 0.88" />
          </linearGradient>
          <radialGradient id="homeBlurG">
            <stop offset="0.25" style="stop-color: var(--accent); stop-opacity: 0" />
            <stop offset="0.82" style="stop-color: var(--accent); stop-opacity: 0.30" />
            <stop offset="1" style="stop-color: var(--accent); stop-opacity: 0" />
          </radialGradient>
          <filter id="homeSoft" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="3" /></filter>
          <filter id="homeSofter" x="-50%" y="-50%" width="200%" height="200%"><feGaussianBlur stdDeviation="7" /></filter>
        </defs>

        <!-- 机身轮廓 -->
        <rect x="16" y="44" width="488" height="272" rx="8" fill="url(#homeChassisG)" style="stroke: var(--line-strong)" />
        <rect x="22" y="50" width="476" height="260" rx="5" fill="none" style="stroke: var(--line)" />

        <!-- 侧面接口 -->
        <rect x="13" y="122" width="4" height="14" rx="1" style="fill: var(--line-strong)" />
        <rect x="13" y="150" width="4" height="9" rx="1" style="fill: var(--line-strong)" />
        <rect x="503" y="112" width="4" height="14" rx="1" style="fill: var(--line-strong)" />
        <rect x="503" y="140" width="4" height="9" rx="1" style="fill: var(--line-strong)" />
        <rect x="503" y="164" width="4" height="9" rx="1" style="fill: var(--line-strong)" />

        <!-- 后出风口鳍片 -->
        <rect id="home-finGlowCpu" x="60" y="40" width="116" height="24" rx="2" style="fill: var(--accent)" filter="url(#homeSofter)" opacity="0" />
        <rect id="home-finGlowGpu" x="344" y="40" width="116" height="24" rx="2" style="fill: var(--accent)" filter="url(#homeSofter)" opacity="0" />
        <g id="home-finsCpu"></g>
        <g id="home-finsGpu"></g>

        <!-- 热管 -->
        <g fill="none" stroke="url(#homePipeG)" stroke-width="6.5" stroke-linecap="round">
          <path d="M232 205 C230 160, 192 122, 168 60" />
          <path d="M220 205 C204 168, 160 120, 146 60" />
          <path d="M205 220 C160 214, 104 196, 90 60" />
          <path d="M249 222 C260 233, 270 233, 281 222" />
          <path d="M298 205 C300 160, 338 122, 352 60" />
          <path d="M310 205 C326 168, 360 120, 374 60" />
          <path d="M327 220 C372 214, 416 196, 430 60" />
        </g>
        <g fill="none" style="stroke: var(--line)" stroke-width="1">
          <path d="M232 205 C230 160, 192 122, 168 60" />
          <path d="M220 205 C204 168, 160 120, 146 60" />
          <path d="M205 220 C160 214, 104 196, 90 60" />
          <path d="M298 205 C300 160, 338 122, 352 60" />
          <path d="M310 205 C326 168, 360 120, 374 60" />
          <path d="M327 220 C372 214, 416 196, 430 60" />
        </g>
        <g id="home-pipeGlowCpu" fill="none" style="stroke: var(--accent)" stroke-width="6" stroke-linecap="round" filter="url(#homeSoft)" opacity="0">
          <path d="M232 205 C230 160, 192 122, 168 60" />
          <path d="M220 205 C204 168, 160 120, 146 60" />
          <path d="M205 220 C160 214, 104 196, 90 60" />
        </g>
        <g id="home-pipeGlowGpu" fill="none" style="stroke: var(--accent)" stroke-width="6" stroke-linecap="round" filter="url(#homeSoft)" opacity="0">
          <path d="M298 205 C300 160, 338 122, 352 60" />
          <path d="M310 205 C326 168, 360 120, 374 60" />
          <path d="M327 220 C372 214, 416 196, 430 60" />
        </g>

        <!-- CPU / GPU 核心 -->
        <circle id="home-dieGlowCpu" cx="226" cy="222" r="30" style="fill: var(--accent)" filter="url(#homeSofter)" opacity="0" />
        <circle id="home-dieGlowGpu" cx="304" cy="222" r="30" style="fill: var(--accent)" filter="url(#homeSofter)" opacity="0" />
        <rect x="203" y="203" width="46" height="38" rx="2" style="fill: var(--part); stroke: var(--line-strong)" />
        <rect x="215" y="213" width="22" height="18" rx="1.5" style="fill: var(--surface); stroke: var(--line)" />
        <text x="226" y="259" text-anchor="middle" class="svg-label">CPU</text>

        <rect x="269" y="206" width="10" height="7" rx="1" style="fill: var(--well); stroke: var(--line)" />
        <rect x="269" y="229" width="10" height="7" rx="1" style="fill: var(--well); stroke: var(--line)" />
        <rect x="329" y="206" width="10" height="7" rx="1" style="fill: var(--well); stroke: var(--line)" />
        <rect x="329" y="229" width="10" height="7" rx="1" style="fill: var(--well); stroke: var(--line)" />
        <rect x="281" y="203" width="46" height="38" rx="2" style="fill: var(--part); stroke: var(--line-strong)" />
        <rect x="293" y="213" width="22" height="18" rx="1.5" style="fill: var(--surface); stroke: var(--line)" />
        <text x="304" y="259" text-anchor="middle" class="svg-label">RTX 4070</text>

        <!-- CPU 风扇 -->
        <g transform="translate(118,130)">
          <circle r="58" style="fill: var(--well); stroke: var(--line-strong)" />
          <circle r="53" fill="none" style="stroke: var(--line)" />
          <g id="home-ticksCpu"></g>
          <circle id="home-blurCpu" r="50" fill="url(#homeBlurG)" opacity="0" />
          <g id="home-rotCpu"></g>
          <circle r="13" style="fill: var(--part); stroke: var(--line-strong)" />
          <circle r="3.5" style="fill: var(--accent)" />
          <text id="home-dutyCpu" y="74" text-anchor="middle" class="svg-label mono">52%</text>
        </g>

        <!-- GPU 风扇 -->
        <g transform="translate(402,130)">
          <circle r="58" style="fill: var(--well); stroke: var(--line-strong)" />
          <circle r="53" fill="none" style="stroke: var(--line)" />
          <g id="home-ticksGpu"></g>
          <circle id="home-blurGpu" r="50" fill="url(#homeBlurG)" opacity="0" />
          <g id="home-rotGpu"></g>
          <circle r="13" style="fill: var(--part); stroke: var(--line-strong)" />
          <circle r="3.5" style="fill: var(--accent)" />
          <text id="home-dutyGpu" y="74" text-anchor="middle" class="svg-label mono">38%</text>
        </g>

        <!-- NVMe SSD -->
        <g>
          <title>NVMe SSD</title>
          <rect x="44" y="266" width="96" height="22" rx="2" style="fill: var(--part); stroke: var(--line)" />
          <rect x="54" y="271" width="26" height="12" rx="1" style="fill: var(--well); stroke: var(--line)" />
          <rect x="86" y="271" width="18" height="12" rx="1" style="fill: var(--well); stroke: var(--line)" />
          <rect x="110" y="271" width="18" height="12" rx="1" style="fill: var(--well); stroke: var(--line)" />
        </g>

        <!-- 电池 -->
        <g>
          <rect x="180" y="272" width="160" height="30" rx="2" style="fill: var(--well); stroke: var(--line-strong)" />
          <rect id="home-batFill" x="183" y="275" width="${batFillW}" height="24" rx="1" style="fill: var(--accent)" opacity="0.18" />
          <line x1="220" y1="275" x2="220" y2="299" style="stroke: var(--line)" />
          <line x1="260" y1="275" x2="260" y2="299" style="stroke: var(--line)" />
          <line x1="300" y1="275" x2="300" y2="299" style="stroke: var(--line)" />
          <text id="home-batPct" x="260" y="292" text-anchor="middle" class="svg-label mono">${batPct}%</text>
        </g>

        <!-- 内存插槽：插槽 A 三星 DDR5-5600 16GB + 插槽 B 空 -->
        <g>
          <title>DDR5-5600 16GB · 三星 · 插槽 A</title>
          <rect x="372" y="262" width="104" height="12" rx="1.5" style="fill: var(--part); stroke: var(--line-strong)" />
          <rect x="380" y="265" width="12" height="6" rx="1" style="fill: var(--line-strong)" />
          <rect x="398" y="265" width="12" height="6" rx="1" style="fill: var(--line-strong)" />
          <rect x="416" y="265" width="12" height="6" rx="1" style="fill: var(--line-strong)" />
          <rect x="434" y="265" width="12" height="6" rx="1" style="fill: var(--line-strong)" />
        </g>
        <g>
          <title>插槽 B · 空</title>
          <rect x="372" y="282" width="104" height="12" rx="1.5" fill="none" style="stroke: var(--line-strong)" stroke-dasharray="3 3" />
        </g>
      </svg>
    `;
  }

  function traceCurve(ctx, arr, yf, pw) {
    ctx.beginPath();
    for (let i = 0; i < arr.length; i++) {
      const x = (i / (arr.length - 1)) * pw;
      const y = yf(arr[i]);
      if (i === 0) {
        ctx.moveTo(x, y);
        continue;
      }
      const px = ((i - 1) / (arr.length - 1)) * pw;
      const py = yf(arr[i - 1]);
      ctx.quadraticCurveTo(px, py, (px + x) / 2, (py + y) / 2);
    }
    ctx.lineTo(pw, yf(arr[arr.length - 1]));
  }

  let dom = null;
  let ticksCpu = [];
  let ticksGpu = [];
  let prevC = -1;
  let prevG = -1;
  let unsubs = [];

  function setText(el, val) {
    if (el && el.textContent !== String(val)) el.textContent = val;
  }

  function renderControls() {
    if (!dom) return;
    const S = SC.S;
    const md = SC.MODES[S.mode];

    setText(dom.vGpuCap, md.cap ? `/ ${md.cap}` : '/ —');
    if (dom.vGpuCap) {
      dom.vGpuCap.title = md.cap ? 'GPU 功耗墙（实测）' : '安静档功耗墙未标定';
    }
    setText(dom.fanFor, `· ${md.name}`);
    setText(dom.modeNote, modeNoteText(S.mode));

    dom.root.querySelectorAll('#home-modes [data-home-mode]').forEach((b) => {
      const on = b.dataset.homeMode === S.mode;
      b.classList.toggle('on', on);
      b.setAttribute('aria-selected', on ? 'true' : 'false');
    });

    const f = S.fanSub[S.mode] || 'auto';
    dom.chips.innerHTML = md.fans.map((id) =>
      SC.ui.button({
        label: SC.FAN_LABELS[id],
        size: 'sm',
        active: f === id,
        attr: `data-home-fan="${id}"`
      })
    ).join('');

    setText(dom.fanCaption, fanCaptionText());

    const showSlow = S.mode !== 'performance' && f === 'auto';
    dom.slowBox.style.display = showSlow ? 'block' : 'none';
    if (dom.slowBtn) {
      const slowOn = !!S.slow[S.mode];
      dom.slowBtn.classList.toggle('on', slowOn);
      dom.slowBtn.setAttribute('aria-checked', slowOn ? 'true' : 'false');
    }

    if (S.bat && dom.batPct && dom.batFill) {
      const pct = SC.clamp(S.bat.level, 0, 100);
      setText(dom.batPct, `${pct}%`);
      dom.batFill.setAttribute('width', String(Math.round(154 * (pct / 100))));
    }
  }

  function drawAir(dt, rgb, rc, rg) {
    if (!dom || !dom.airC) return;
    const { ctx, w, d } = SC.fit(dom.airC);
    const s = w / 520;
    ctx.setTransform(d * s, 0, 0, d * s, 0, 0);
    ctx.clearRect(0, 0, 520, 330);
    ctx.lineCap = 'round';
    ctx.lineWidth = 1.3;
    for (let i = 0; i < parts.length; i++) {
      const p = parts[i];
      const r = p.side ? rg : rc;
      p.y -= dt * (14 + r * 95) * p.v;
      if (p.y < -8) Object.assign(p, newPart(p.side, false));
      if (r < 0.03) continue;
      const a = SC.clamp(p.y / 44) * (0.16 + r * 0.56);
      const len = 3 + r * 9;
      ctx.strokeStyle = `rgba(${rgb},${a.toFixed(3)})`;
      ctx.beginPath();
      ctx.moveTo(p.x, p.y);
      ctx.lineTo(p.x, p.y + len);
      ctx.stroke();
    }
  }

  function drawWave(rgb) {
    if (!dom || !dom.waveC) return;
    const { ctx, w, h, d } = SC.fit(dom.waveC);
    ctx.setTransform(d, 0, 0, d, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const wGpu = SC.history.gpuW;
    const wCpu = SC.history.cpuT;
    const nW = wGpu.length;
    const top = 14;
    const bot = h - 6;
    const gutter = 72;
    const pw = w - gutter;
    const yW = (v) => bot - (v / 115) * (bot - top);
    const yT = (v) => bot - ((v - 30) / 70) * (bot - top);

    const fgRGB = SC.colorRGB('--fg');

    ctx.strokeStyle = `rgba(${fgRGB},0.08)`;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(0, bot + 0.5);
    ctx.lineTo(pw, bot + 0.5);
    ctx.stroke();

    for (let i = 0; i <= 12; i++) {
      const x = Math.round((i / 12) * pw) + 0.5;
      ctx.beginPath();
      ctx.moveTo(x, bot - 4);
      ctx.lineTo(x, bot);
      ctx.stroke();
    }

    const cap = SC.MODES[SC.S.mode].cap;
    ctx.font = '12px "Cascadia Mono", "JetBrains Mono", Consolas, monospace';
    if (cap) {
      const y = Math.round(yW(cap)) + 0.5;
      ctx.save();
      ctx.setLineDash([3, 4]);
      ctx.strokeStyle = `rgba(${rgb},0.45)`;
      ctx.beginPath();
      ctx.moveTo(0, y);
      ctx.lineTo(pw, y);
      ctx.stroke();
      ctx.restore();
      ctx.fillStyle = `rgba(${rgb},0.85)`;
      ctx.textAlign = 'left';
      ctx.fillText(`${cap} W`, 4, y - 4 < 12 ? y + 14 : y - 4);
    }

    traceCurve(ctx, wGpu, yW, pw);
    ctx.strokeStyle = `rgb(${rgb})`;
    ctx.lineWidth = 1.8;
    ctx.stroke();
    ctx.lineTo(pw, bot);
    ctx.lineTo(0, bot);
    ctx.closePath();
    const grad = ctx.createLinearGradient(0, top, 0, bot);
    grad.addColorStop(0, `rgba(${rgb},0.26)`);
    grad.addColorStop(1, `rgba(${rgb},0)`);
    ctx.fillStyle = grad;
    ctx.fill();

    traceCurve(ctx, wCpu, yT, pw);
    ctx.strokeStyle = `rgba(${fgRGB},0.48)`;
    ctx.lineWidth = 1.2;
    ctx.stroke();

    let yg = yW(wGpu[nW - 1]) + 4;
    let yc = yT(wCpu[nW - 1]) + 4;
    if (Math.abs(yg - yc) < 14) {
      if (yg <= yc) yc = yg + 14;
      else yg = yc + 14;
    }
    ctx.textAlign = 'left';
    ctx.fillStyle = `rgb(${rgb})`;
    ctx.fillText(`${Math.round(wGpu[nW - 1])} W`, pw + 10, SC.clamp(yg, 12, h - 2));
    ctx.fillStyle = `rgba(${fgRGB},0.65)`;
    ctx.fillText(`${Math.round(wCpu[nW - 1])}°C`, pw + 10, SC.clamp(yc, 12, h - 2));
  }

  function frame(dt) {
    if (!dom) return;
    const A = SC.A;
    const rc = A.cpuRpm / SC.CPU_MAX;
    const rg = A.gpuRpm / SC.GPU_MAX;

    rotAngleC = (rotAngleC + rc * 900 * dt) % 360;
    rotAngleG = (rotAngleG + rg * 900 * dt) % 360;
    dom.rotCpu.setAttribute('transform', `rotate(${rotAngleC.toFixed(2)})`);
    dom.rotGpu.setAttribute('transform', `rotate(${rotAngleG.toFixed(2)})`);
    dom.blurCpu.setAttribute('opacity', (rc * 0.55).toFixed(3));
    dom.blurGpu.setAttribute('opacity', (rg * 0.55).toFixed(3));

    const onC = Math.round(rc * N_T);
    const onG = Math.round(rg * N_T);
    if (onC !== prevC) {
      ticksCpu.forEach((t, i) => t.classList.toggle('on', i < onC));
      prevC = onC;
    }
    if (onG !== prevG) {
      ticksGpu.forEach((t, i) => t.classList.toggle('on', i < onG));
      prevG = onG;
    }

    setText(dom.dutyCpu, Math.round(rc * 100) + '%');
    setText(dom.dutyGpu, Math.round(rg * 100) + '%');

    const hc = SC.clamp((A.cpuT - 45) / 40);
    const hg = SC.clamp((A.gpuT - 40) / 38);
    dom.pipeGlowCpu.setAttribute('opacity', (0.1 + hc * 0.6).toFixed(3));
    dom.pipeGlowGpu.setAttribute('opacity', (0.1 + hg * 0.6).toFixed(3));
    dom.dieGlowCpu.setAttribute('opacity', (hc * 0.4).toFixed(3));
    dom.dieGlowGpu.setAttribute('opacity', (hg * 0.4).toFixed(3));
    dom.finGlowCpu.setAttribute('opacity', (hc * rc * 0.5).toFixed(3));
    dom.finGlowGpu.setAttribute('opacity', (hg * rg * 0.5).toFixed(3));
    dom.glow.style.opacity = (0.3 + 0.7 * SC.clamp((A.gpuW + A.cpuW) / 150)).toFixed(3);

    setText(dom.vCpuT, Math.round(A.cpuT));
    setText(dom.vCpuF, A.cpuF.toFixed(2) + ' GHz');
    setText(dom.vCpuW, Math.round(A.cpuW) + ' W');
    setText(dom.vCpuRpm, Math.round(A.cpuRpm) + ' rpm');

    setText(dom.vGpuW, Math.round(A.gpuW));
    setText(dom.vGpuT, Math.round(A.gpuT) + ' °C');
    setText(dom.vGpuClk, Math.round(A.gpuClk) + ' MHz');
    setText(dom.vGpuRpm, Math.round(A.gpuRpm) + ' rpm');

    const rgb = SC.accentRGB();
    drawAir(dt, rgb, rc, rg);
    drawWave(rgb);
  }

  function buildSvgDetails() {
    const finsCpu = document.getElementById('home-finsCpu');
    const finsGpu = document.getElementById('home-finsGpu');
    for (let x = 62; x <= 174; x += 4) SC.el('line', { x1: x, y1: 47, x2: x, y2: 61, class: 'fin' }, finsCpu);
    for (let x = 346; x <= 458; x += 4) SC.el('line', { x1: x, y1: 47, x2: x, y2: 61, class: 'fin' }, finsGpu);

    const buildTicks = (id) => {
      const g = document.getElementById(id);
      const arr = [];
      for (let i = 0; i < N_T; i++) {
        const a = -135 + i * (270 / (N_T - 1));
        arr.push(SC.el('line', { x1: 0, y1: -63, x2: 0, y2: -68, transform: `rotate(${a.toFixed(2)})`, class: 'tk' }, g));
      }
      return arr;
    };
    ticksCpu = buildTicks('home-ticksCpu');
    ticksGpu = buildTicks('home-ticksGpu');
    prevC = -1;
    prevG = -1;

    const buildRotor = (id) => {
      const g = document.getElementById(id);
      for (let i = 0; i < 13; i++) {
        SC.el('path', {
          d: 'M0,-12 C8,-22 14,-38 7,-49 C3,-52 -2,-50 -4,-42 C-7,-31 -5,-20 0,-12 Z',
          transform: `rotate(${((i * 360) / 13).toFixed(2)})`,
          fill: 'url(#homeBladeG)'
        }, g);
      }
    };
    buildRotor('home-rotCpu');
    buildRotor('home-rotGpu');
  }

  function mount(root) {
    root.innerHTML = `
      <section class="hero">
        <div class="readout">
          <div class="eyebrow">
            <span class="lbl"><i class="edot"></i>CPU</span>
            <span class="model mono">i5-14450HX</span>
          </div>
          ${SC.ui.big({ value: Math.round(SC.A.cpuT), unit: '°C', id: 'home-vCpuT' })}
          ${SC.ui.rows([
            { key: '频率', value: SC.A.cpuF.toFixed(2) + ' GHz', id: 'home-vCpuF' },
            { key: '封装功耗', value: Math.round(SC.A.cpuW) + ' W', id: 'home-vCpuW' },
            { key: '风扇', value: Math.round(SC.A.cpuRpm) + ' rpm', id: 'home-vCpuRpm' }
          ])}
        </div>

        <div class="machine-wrap">
          <div class="glow" id="home-glow"></div>
          <div class="machine">
            ${machineSvgMarkup()}
            <canvas id="home-air-canvas"></canvas>
          </div>
        </div>

        <div class="readout right">
          <div class="eyebrow">
            <span class="model mono">RTX 4070 Laptop</span>
            <span class="lbl">GPU<i class="edot"></i></span>
          </div>
          ${SC.ui.big({ value: Math.round(SC.A.gpuW), unit: 'W', cap: '/ 70', id: 'home-vGpuW', capId: 'home-vGpuCap', right: true })}
          ${SC.ui.rows([
            { key: '温度', value: Math.round(SC.A.gpuT) + ' °C', id: 'home-vGpuT' },
            { key: '核心频率', value: Math.round(SC.A.gpuClk) + ' MHz', id: 'home-vGpuClk' },
            { key: '风扇', value: Math.round(SC.A.gpuRpm) + ' rpm', id: 'home-vGpuRpm' }
          ])}
        </div>
      </section>

      <section class="wave">
        <div class="wave-head">
          <span>最近 30 秒</span>
          <span class="legend">
            <span><i style="background: var(--accent)"></i>GPU 功耗</span>
            <span><i style="background: color-mix(in srgb, var(--fg) 52%, transparent)"></i>CPU 温度</span>
          </span>
        </div>
        <canvas id="home-wave-canvas"></canvas>
      </section>

      <section class="deck">
        <div>
          <div class="deck-head">
            <span class="sc-label">性能模式</span>
            <span class="sc-meta mono">Fn + 3</span>
          </div>
          ${SC.ui.segmented({
            id: 'home-modes',
            full: true,
            className: 'mode-seg',
            attr: 'data-home-mode',
            value: SC.S.mode,
            items: SC.ORDER.map((m) => ({
              value: m,
              label: SC.MODES[m].name,
              hint: SC.MODES[m].hint
            }))
          })}
          <div class="mode-note" id="home-modeNote"></div>
        </div>
        <div class="deck-sep"></div>
        <div>
          <div class="deck-head">
            <span class="sc-label">风扇策略</span>
            <span class="sc-meta mono" id="home-fanFor">· 娱乐</span>
          </div>
          <div class="chips" id="home-chips"></div>
          <div class="fan-caption" id="home-fanCaption"></div>
          <div class="slow-box" id="home-slowBox">
            ${SC.ui.toggle({ id: 'home-slowTgl', checked: !!SC.S.slow[SC.S.mode], label: '寂静模式' })}
          </div>
        </div>
      </section>
    `;

    buildSvgDetails();

    const q = (id) => document.getElementById(id);
    dom = {
      root,
      glow: q('home-glow'),
      airC: q('home-air-canvas'),
      waveC: q('home-wave-canvas'),
      rotCpu: q('home-rotCpu'),
      rotGpu: q('home-rotGpu'),
      blurCpu: q('home-blurCpu'),
      blurGpu: q('home-blurGpu'),
      dutyCpu: q('home-dutyCpu'),
      dutyGpu: q('home-dutyGpu'),
      pipeGlowCpu: q('home-pipeGlowCpu'),
      pipeGlowGpu: q('home-pipeGlowGpu'),
      dieGlowCpu: q('home-dieGlowCpu'),
      dieGlowGpu: q('home-dieGlowGpu'),
      finGlowCpu: q('home-finGlowCpu'),
      finGlowGpu: q('home-finGlowGpu'),
      vCpuT: q('home-vCpuT'),
      vCpuF: q('home-vCpuF'),
      vCpuW: q('home-vCpuW'),
      vCpuRpm: q('home-vCpuRpm'),
      vGpuW: q('home-vGpuW'),
      vGpuCap: q('home-vGpuCap'),
      vGpuT: q('home-vGpuT'),
      vGpuClk: q('home-vGpuClk'),
      vGpuRpm: q('home-vGpuRpm'),
      modeNote: q('home-modeNote'),
      fanFor: q('home-fanFor'),
      chips: q('home-chips'),
      fanCaption: q('home-fanCaption'),
      slowBox: q('home-slowBox'),
      slowBtn: q('home-slowTgl'),
      batFill: q('home-batFill'),
      batPct: q('home-batPct')
    };

    const onClick = (e) => {
      const mb = e.target.closest('[data-home-mode]');
      if (mb) {
        SC.setMode(mb.dataset.homeMode);
        return;
      }
      const fb = e.target.closest('[data-home-fan]');
      if (fb) {
        const m = SC.S.mode;
        SC.S.fanSub[m] = fb.dataset.homeFan;
        SC.emit('state');
        renderControls();
        SC.nativeCall('fan.setStrategy', {
          mode: m,
          subMode: SC.S.fanSub[m],
          silent: !!SC.S.slow[m],
          autoOffset: Number((SC.S.autoOffset && SC.S.autoOffset[m]) || 0)
        });
        return;
      }
      if (e.target.closest('#home-slowTgl')) {
        const m = SC.S.mode;
        SC.S.slow[m] = !SC.S.slow[m];
        SC.emit('state');
        renderControls();
        SC.nativeCall('fan.setStrategy', {
          mode: m,
          subMode: SC.S.fanSub[m] || 'auto',
          silent: !!SC.S.slow[m],
          autoOffset: Number((SC.S.autoOffset && SC.S.autoOffset[m]) || 0)
        });
      }
    };
    root.addEventListener('click', onClick);

    const redrawTheme = () => {
      drawWave(SC.accentRGB());
    };

    unsubs = [
      () => root.removeEventListener('click', onClick),
      SC.on('mode', renderControls),
      SC.on('state', renderControls),
      SC.on('load', renderControls),
      SC.on('theme', redrawTheme)
    ];

    renderControls();
    frame(0.016);
  }

  function unmount() {
    for (let i = 0; i < unsubs.length; i++) unsubs[i]();
    unsubs = [];
    dom = null;
    ticksCpu = [];
    ticksGpu = [];
  }

  SC.registerPage('home', {
    title: '首页概览',
    mount,
    unmount,
    frame
  });
})();
