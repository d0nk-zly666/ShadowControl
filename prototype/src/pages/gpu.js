(function () {
  'use strict';

  const DEFAULT_PROCS = [
    { id: '1001', pid: 1001, name: 'chrome.exe', vram: 312 },
    { id: '1002', pid: 1002, name: 'WallpaperEngine.exe', vram: 184 }
  ];

  const WAVE_LEN = 80;
  let activeRoot = null;
  let waveAcc = 0;
  let waveData = [];
  let lastMode = null;
  let ocTimer = null;

  function ensureState() {
    const S = SC.S;
    if (!S.mux) S.mux = 'discrete';
    if (!S.refresh) S.refresh = 165;
    if (!S.gpu) {
      S.gpu = {
        quietAuto60: true,
        preQuietRefresh: S.refresh,
        turnOffDgpuInQuiet: false,
        coreOffset: 0,
        memOffset: 0,
        wakeProcs: SC.isNative ? [] : DEFAULT_PROCS.map(p => Object.assign({}, p))
      };
    }
    return S;
  }

  function isDgpuSuspended(S) {
    if (SC.isNative && SC.liveMeta && SC.liveMeta.gpuOff) return true;
    return (
      S.mode === 'quiet' &&
      S.mux === 'mshybrid' &&
      S.gpu.turnOffDgpuInQuiet &&
      S.gpu.wakeProcs.length === 0
    );
  }

  function fmtOffset(val) {
    return val > 0 ? `+${val} MHz` : `${val} MHz`;
  }

  function syncWaveInit() {
    const base = (SC.A && typeof SC.A.gpuW === 'number') ? SC.A.gpuW : 7;
    if (waveData.length !== WAVE_LEN) {
      waveData = Array.from({ length: WAVE_LEN }, (_, i) => {
        const jitter = Math.sin(i * 0.35) * 0.45 + (Math.random() - 0.5) * 0.7;
        return Math.max(0, base + jitter);
      });
    }
  }

  function buildTopologySvg(S, suspended) {
    const isHybrid = S.mux === 'mshybrid';
    const dgpuActive = !suspended;

    const igpuStroke = isHybrid ? 'var(--accent)' : 'var(--line-strong)';
    const igpuDash = isHybrid ? '' : 'stroke-dasharray="4 4"';
    const igpuTxt = isHybrid ? 'var(--fg)' : 'var(--muted)';

    const dgpuStroke = dgpuActive ? 'var(--accent)' : 'var(--line)';
    const dgpuDash = dgpuActive ? '' : 'stroke-dasharray="4 4"';
    const dgpuOpacity = dgpuActive ? '1' : '0.38';
    const dgpuDot = dgpuActive ? 'var(--accent)' : 'var(--faint)';

    return `
      <svg class="gpu-topo-svg" viewBox="0 0 640 120" role="img" aria-label="GPU 输出链路示意">
        <!-- 核显节点 -->
        <rect x="8" y="10" width="164" height="38" rx="2" fill="var(--part)" stroke="${isHybrid ? 'var(--accent)' : 'var(--line-strong)'}" stroke-width="1" />
        <circle cx="24" cy="29" r="3" fill="${isHybrid ? 'var(--accent)' : 'var(--faint)'}" />
        <text x="36" y="33" fill="${igpuTxt}" class="gpu-svg-txt">核显 · i5-14450HX</text>

        <!-- 独显节点 -->
        <g opacity="${dgpuOpacity}">
          <rect x="8" y="72" width="164" height="38" rx="2" fill="var(--part)" stroke="${dgpuActive ? 'var(--accent)' : 'var(--line-strong)'}" stroke-width="1" />
          <circle cx="24" cy="91" r="3" fill="${dgpuDot}" />
          <text x="36" y="95" fill="var(--fg)" class="gpu-svg-txt">RTX 4070 · 105 W</text>
        </g>

        <!-- 连接线：核显/独显 -> MUX -->
        <path d="M172 29 H220 V54 H260" fill="none" stroke="${igpuStroke}" stroke-width="1.6" ${igpuDash} />
        <path d="M172 91 H220 V66 H260" fill="none" stroke="${dgpuStroke}" stroke-width="1.6" ${dgpuDash} />

        <!-- MUX 节点 -->
        <rect x="260" y="38" width="124" height="44" rx="2" fill="var(--well)" stroke="var(--line-strong)" stroke-width="1" />
        <text x="322" y="57" text-anchor="middle" fill="var(--muted)" class="gpu-svg-mono">MUX</text>
        <text x="322" y="73" text-anchor="middle" fill="var(--fg)" class="gpu-svg-txt">${isHybrid ? '混合输出' : '独显直连'}</text>

        <!-- 连接线：MUX -> 内屏 -->
        <line x1="384" y1="60" x2="462" y2="60" stroke="var(--accent)" stroke-width="1.6" />
        <circle cx="458" cy="60" r="3" fill="var(--accent)" />

        <!-- 内屏节点 -->
        <rect x="462" y="38" width="170" height="44" rx="2" fill="var(--part)" stroke="var(--accent)" stroke-width="1" />
        <text x="547" y="57" text-anchor="middle" fill="var(--muted)" class="gpu-svg-txt">内建面板</text>
        <text x="547" y="73" text-anchor="middle" fill="var(--accent)" class="gpu-svg-mono">${S.refresh} Hz</text>
      </svg>
    `;
  }

  function render() {
    if (!activeRoot || !activeRoot.isConnected) return;
    const S = ensureState();
    const g = S.gpu;
    const modeInfo = (SC.MODES && SC.MODES[S.mode]) || { name: '娱乐', cap: 70 };
    const capText = modeInfo.cap != null ? `/ ${modeInfo.cap}` : '/ —';
    const isHybrid = S.mux === 'mshybrid';
    const suspended = isDgpuSuspended(S);
    const linkText = suspended
      ? `核显输出 · ${S.refresh} Hz`
      : `${isHybrid ? '混合输出' : '独显直连'} · ${S.refresh} Hz`;

    const procsRowsHtml = g.wakeProcs.length > 0
      ? g.wakeProcs.map(p => `
          <div class="gpu-proc-row">
            <span class="gpu-proc-name mono">${SC.esc(p.name)}</span>
            <span class="gpu-proc-right">
              <span class="sc-muted mono">${p.vram} MB</span>
              ${SC.ui.button({ label: '结束', size: 'sm', attr: `data-kill-proc="${SC.esc(p.id)}"` })}
            </span>
          </div>
        `).join('')
      : `<div class="gpu-proc-empty">当前无程序占用独显</div>`;

    const procsSectionHtml = isHybrid
      ? `
          <div class="gpu-proc-head">
            <span class="sc-muted">占用独显的程序</span>
            <span class="gpu-proc-actions">
              ${g.wakeProcs.length > 0 ? SC.ui.button({ id: 'btnKillAllProcs', label: '清理', size: 'sm' }) : ''}
              ${SC.ui.button({ id: 'btnEmergencyGpu', label: '恢复独显', size: 'sm', variant: 'danger' })}
            </span>
          </div>
          <div class="gpu-proc-list">${procsRowsHtml}</div>
        `
      : (suspended
        ? `
          <div class="gpu-proc-head">
            <span class="sc-muted">独显状态异常</span>
            <span class="gpu-proc-actions">
              ${SC.ui.button({ id: 'btnEmergencyGpu', label: '恢复独显', size: 'sm', variant: 'danger' })}
            </span>
          </div>
        `
        : '');

    const isZeroOc = g.coreOffset === 0 && g.memOffset === 0;

    activeRoot.innerHTML = `
      <section class="gpu-hero">
        <div class="gpu-readout">
          <div class="sc-eyebrow">
            <span class="gpu-lbl"><i class="gpu-edot"></i>GPU</span>
            <span class="sc-meta mono">RTX 4070 Laptop</span>
          </div>
          ${SC.ui.big({
            value: suspended ? '0' : Math.round(SC.A.gpuW || 0),
            unit: 'W',
            cap: capText,
            id: 'gpuLiveW',
            capId: 'gpuCapText'
          })}
          ${SC.ui.rows([
            { key: '核心温度', value: suspended ? '—' : `${Math.round(SC.A.gpuT || 0)} °C`, id: 'gpuLiveT' },
            { key: '核心频率', value: suspended ? '已休眠' : `${Math.round(SC.A.gpuClk || 0)} MHz`, id: 'gpuLiveClk' },
            { key: '输出链路', value: linkText, id: 'gpuRouteMeta', mono: false }
          ])}
        </div>

        <div class="gpu-stage">
          ${buildTopologySvg(S, suspended)}
          <div class="gpu-wave-wrap">
            <div class="gpu-wave-head">
              <span>最近 20 秒功耗</span>
              <span class="mono">${modeInfo.cap != null ? `功耗墙 ${modeInfo.cap} W` : '安静档功耗墙 —'}</span>
            </div>
            <canvas id="gpuWaveCanvas"></canvas>
          </div>
        </div>
      </section>

      <section class="gpu-deck">
        <div class="gpu-deck-col">
          <div class="gpu-deck-head">
            <span class="sc-label">输出与独显节能</span>
            <span class="sc-meta">切换 MUX 需重启</span>
          </div>

          <div class="gpu-line-row">
            <span class="gpu-line-label">输出模式</span>
            ${SC.ui.segmented({
              className: 'gpu-seg-compact',
              attr: 'data-mux',
              value: S.mux,
              items: [
                { value: 'mshybrid', label: 'MSHybrid' },
                { value: 'discrete', label: '独显直连' }
              ]
            })}
          </div>

          <div class="gpu-line-row">
            <span class="gpu-line-label">面板刷新率</span>
            ${SC.ui.segmented({
              className: 'gpu-seg-compact',
              attr: 'data-refresh',
              value: String(S.refresh),
              items: [
                { value: '60', label: '60 Hz' },
                { value: '165', label: '165 Hz' }
              ]
            })}
          </div>

          <div class="gpu-line-row">
            <span class="gpu-line-label">安静自动 60 Hz</span>
            ${SC.ui.toggle({
              id: 'btnQuietAuto60',
              checked: g.quietAuto60,
              attr: 'aria-label="安静自动 60 Hz"'
            })}
          </div>

          <div class="gpu-line-row ${isHybrid ? '' : 'is-dim'}">
            <span class="gpu-line-label">安静关闭独显</span>
            <span class="gpu-switch-ctrl">
              ${isHybrid ? '' : '<span class="gpu-hint-inline">需 MSHybrid</span>'}
              ${SC.ui.toggle({
                id: 'btnTurnOffDgpu',
                checked: isHybrid && g.turnOffDgpuInQuiet,
                disabled: !isHybrid,
                attr: 'aria-label="安静关闭独显"'
              })}
            </span>
          </div>

          ${procsSectionHtml}
        </div>

        <div class="sc-deck-sep"></div>

        <div class="gpu-deck-col">
          <div class="gpu-deck-head">
            <span class="sc-label">频率微调</span>
            ${SC.ui.button({ id: 'btnResetOc', label: '复位', size: 'sm', disabled: isZeroOc })}
          </div>

          <div class="gpu-oc-sliders">
            <div class="gpu-slider-item">
              ${SC.ui.slider({
                id: 'rangeCoreOc',
                valueId: 'valCoreOc',
                min: -150,
                max: 150,
                step: 15,
                value: g.coreOffset,
                label: '核心频率偏移',
                valueText: fmtOffset(g.coreOffset)
              })}
              <div class="gpu-slider-scale mono"><span>-150</span><span>0</span><span>+150 MHz</span></div>
            </div>

            <div class="gpu-slider-item">
              ${SC.ui.slider({
                id: 'rangeMemOc',
                valueId: 'valMemOc',
                min: -200,
                max: 300,
                step: 25,
                value: g.memOffset,
                label: '显存频率偏移',
                valueText: fmtOffset(g.memOffset)
              })}
              <div class="gpu-slider-scale mono"><span>-200</span><span>0</span><span>+300 MHz</span></div>
            </div>
          </div>
        </div>
      </section>
    `;

    SC.ui.syncSliders(activeRoot);
  }

  function drawWave() {
    if (!activeRoot || !activeRoot.isConnected) return;
    const canvas = activeRoot.querySelector('#gpuWaveCanvas');
    if (!canvas) return;
    const S = ensureState();
    const { ctx, w, h, d } = SC.fit(canvas);
    if (w <= 0 || h <= 0) return;

    ctx.setTransform(d, 0, 0, d, 0, 0);
    ctx.clearRect(0, 0, w, h);

    const rgb = SC.accentRGB();
    const fgRGB = SC.colorRGB('--fg');
    const mutedC = SC.color('--muted');

    const top = 12;
    const bot = h - 6;
    const gutter = 52;
    const pw = Math.max(40, w - gutter);
    const maxW = 115;
    const yW = v => bot - (SC.clamp(v, 0, maxW) / maxW) * (bot - top);

    ctx.strokeStyle = `rgba(${fgRGB},0.08)`;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(0, bot + 0.5);
    ctx.lineTo(pw, bot + 0.5);
    ctx.stroke();

    for (let i = 0; i <= 10; i++) {
      const tx = Math.round((i / 10) * pw) + 0.5;
      ctx.beginPath();
      ctx.moveTo(tx, bot - 4);
      ctx.lineTo(tx, bot);
      ctx.stroke();
    }

    ctx.font = '12px "Cascadia Mono", Consolas, monospace';
    const modeInfo = (SC.MODES && SC.MODES[S.mode]) || {};
    const cap = modeInfo.cap;
    if (cap != null) {
      const cy = Math.round(yW(cap)) + 0.5;
      ctx.save();
      ctx.setLineDash([3, 4]);
      ctx.strokeStyle = `rgba(${rgb},0.45)`;
      ctx.beginPath();
      ctx.moveTo(0, cy);
      ctx.lineTo(pw, cy);
      ctx.stroke();
      ctx.restore();

      ctx.fillStyle = `rgba(${rgb},0.85)`;
      ctx.textAlign = 'left';
      ctx.fillText(`${cap} W`, 4, cy - 4 < 12 ? cy + 13 : cy - 4);
    }

    if (waveData.length > 1) {
      ctx.beginPath();
      for (let i = 0; i < waveData.length; i++) {
        const x = (i / (waveData.length - 1)) * pw;
        const y = yW(waveData[i]);
        if (i === 0) ctx.moveTo(x, y);
        else ctx.lineTo(x, y);
      }
      ctx.strokeStyle = `rgb(${rgb})`;
      ctx.lineWidth = 1.8;
      ctx.stroke();

      ctx.lineTo(pw, bot);
      ctx.lineTo(0, bot);
      ctx.closePath();
      const grad = ctx.createLinearGradient(0, top, 0, bot);
      grad.addColorStop(0, `rgba(${rgb},0.25)`);
      grad.addColorStop(1, `rgba(${rgb},0)`);
      ctx.fillStyle = grad;
      ctx.fill();

      const curVal = Math.round(waveData[waveData.length - 1]);
      ctx.fillStyle = mutedC;
      ctx.textAlign = 'left';
      ctx.fillText(`${curVal} W`, pw + 10, SC.clamp(yW(curVal) + 4, 14, h - 4));
    }
  }

  function handleModeTransition() {
    const S = ensureState();
    if (SC.isNative) {
      lastMode = S.mode;
      return;
    }
    const g = S.gpu;
    if (lastMode === null) {
      lastMode = S.mode;
      return;
    }
    if (lastMode === S.mode) return;

    const prevMode = lastMode;
    lastMode = S.mode;

    if (g.quietAuto60) {
      if (S.mode === 'quiet' && S.refresh !== 60) {
        g.preQuietRefresh = S.refresh;
        S.refresh = 60;
        SC.emit('state');
        SC.toast('安静模式已切换为 60 Hz');
      } else if (prevMode === 'quiet' && S.mode !== 'quiet' && g.preQuietRefresh && S.refresh !== g.preQuietRefresh) {
        S.refresh = g.preQuietRefresh;
        SC.emit('state');
        SC.toast(`刷新率已恢复为 ${S.refresh} Hz`);
      }
    }

    if (prevMode === 'quiet' && S.mode !== 'quiet' && g.turnOffDgpuInQuiet && S.mux === 'mshybrid') {
      SC.toast('切出安静档：独显已自动恢复');
    }
  }

  function onClick(e) {
    if (!activeRoot || !activeRoot.isConnected) return;
    const S = ensureState();
    const g = S.gpu;

    const muxBtn = e.target.closest('[data-mux]');
    if (muxBtn) {
      const nextMux = muxBtn.dataset.mux;
      if (nextMux !== S.mux) {
        const prevMux = S.mux;
        S.mux = nextMux;
        if (nextMux !== 'mshybrid' && g.turnOffDgpuInQuiet) {
          g.turnOffDgpuInQuiet = false;
        }
        SC.emit('state');
        if (SC.isNative) {
          SC.nativeCall('gpu.setMux', { mux: nextMux }).then(res => {
            if (res && res.ok === false) {
              S.mux = prevMux;
              SC.emit('state');
            } else if (res && res.message) {
              SC.toast(res.message);
            }
          });
        } else {
          SC.toast(`已切换为 ${nextMux === 'mshybrid' ? 'MSHybrid' : '独显直连'}，重启后生效`);
        }
      }
      return;
    }

    const refBtn = e.target.closest('[data-refresh]');
    if (refBtn) {
      const nextHz = Number(refBtn.dataset.refresh);
      if (nextHz === 60 || nextHz === 165) {
        const prevHz = S.refresh;
        S.refresh = nextHz;
        if (S.mode !== 'quiet') g.preQuietRefresh = nextHz;
        SC.emit('state');
        if (SC.isNative) {
          SC.nativeCall('gpu.setRefresh', { hz: nextHz, quietAuto60Hz: g.quietAuto60 }).then(res => {
            if (res && res.ok === false) {
              S.refresh = prevHz;
              SC.emit('state');
            } else if (res && res.message) {
              SC.toast(res.message);
            }
          });
        } else {
          SC.toast(`刷新率已切换为 ${nextHz} Hz`);
        }
      }
      return;
    }

    if (e.target.closest('#btnQuietAuto60')) {
      g.quietAuto60 = !g.quietAuto60;
      if (!SC.isNative && g.quietAuto60 && S.mode === 'quiet' && S.refresh !== 60) {
        g.preQuietRefresh = S.refresh;
        S.refresh = 60;
        SC.emit('state');
      } else {
        render();
      }
      SC.nativeCall('gpu.setRefresh', { hz: S.refresh, quietAuto60Hz: g.quietAuto60 });
      return;
    }

    if (e.target.closest('#btnTurnOffDgpu')) {
      if (S.mux !== 'mshybrid') return;
      g.turnOffDgpuInQuiet = !g.turnOffDgpuInQuiet;
      SC.emit('state');
      if (SC.isNative) {
        SC.nativeCall('gpu.setEcoDisable', { disable: g.turnOffDgpuInQuiet }).then(res => {
          if (res && res.ok === false) {
            g.turnOffDgpuInQuiet = !g.turnOffDgpuInQuiet;
            SC.emit('state');
          } else if (res && res.message) {
            SC.toast(res.message);
          }
        });
      } else {
        SC.toast(`安静关闭独显已${g.turnOffDgpuInQuiet ? '开启' : '关闭'}`);
      }
      return;
    }

    const killBtn = e.target.closest('[data-kill-proc]');
    if (killBtn) {
      const id = killBtn.dataset.killProc;
      const target = g.wakeProcs.find(p => p.id === id);
      const pid = target && target.pid != null ? Number(target.pid) : Number(id);
      if (SC.isNative) {
        SC.nativeCall('gpu.killProc', { pid }).then(res => {
          if (res && res.ok) {
            g.wakeProcs = g.wakeProcs.filter(p => p.id !== id);
            render();
            SC.toast(res.message || (target ? `已结束 ${target.name}` : '已结束进程'));
          }
        });
      } else {
        g.wakeProcs = g.wakeProcs.filter(p => p.id !== id);
        render();
        if (target) SC.toast(`已结束 ${target.name}`);
      }
      return;
    }

    if (e.target.closest('#btnKillAllProcs')) {
      if (SC.isNative) {
        SC.nativeCall('gpu.killProc', { pid: 0 }).then(res => {
          if (res && res.ok) {
            g.wakeProcs = [];
            render();
            SC.toast(res.message || '已清理占用独显程序');
          }
        });
      } else {
        g.wakeProcs = [];
        render();
        SC.toast('已清理占用独显程序');
      }
      return;
    }

    if (e.target.closest('#btnEmergencyGpu')) {
      g.turnOffDgpuInQuiet = false;
      SC.emit('state');
      if (SC.isNative) {
        SC.nativeCall('gpu.recover', {}).then(res => {
          if (res && res.ok && res.message) SC.toast(res.message);
        });
      } else {
        SC.toast('独显已强制唤醒恢复');
      }
      return;
    }

    if (e.target.closest('#btnResetOc')) {
      g.coreOffset = 0;
      g.memOffset = 0;
      render();
      SC.nativeCall('gpu.setOffset', { coreMhz: 0, memMhz: 0 });
      SC.toast('频率偏移已复位');
    }
  }

  function onInput(e) {
    if (!activeRoot || !activeRoot.isConnected) return;
    const S = ensureState();
    const g = S.gpu;

    if (e.target.id === 'rangeCoreOc') {
      g.coreOffset = SC.clamp(Number(e.target.value), -150, 150);
      const valEl = activeRoot.querySelector('#valCoreOc');
      if (valEl) valEl.textContent = fmtOffset(g.coreOffset);
      syncResetBtn(g);
      clearTimeout(ocTimer);
      ocTimer = setTimeout(() => SC.nativeCall('gpu.setOffset', { coreMhz: g.coreOffset, memMhz: g.memOffset }), 120);
    } else if (e.target.id === 'rangeMemOc') {
      g.memOffset = SC.clamp(Number(e.target.value), -200, 300);
      const valEl = activeRoot.querySelector('#valMemOc');
      if (valEl) valEl.textContent = fmtOffset(g.memOffset);
      syncResetBtn(g);
      clearTimeout(ocTimer);
      ocTimer = setTimeout(() => SC.nativeCall('gpu.setOffset', { coreMhz: g.coreOffset, memMhz: g.memOffset }), 120);
    }
  }

  function syncResetBtn(g) {
    if (!activeRoot) return;
    const rst = activeRoot.querySelector('#btnResetOc');
    if (rst) rst.disabled = (g.coreOffset === 0 && g.memOffset === 0);
  }

  ensureState();
  lastMode = SC.S.mode;
  SC.on('mode', () => {
    handleModeTransition();
    render();
  });
  SC.on('state', () => render());
  SC.on('load', () => render());
  SC.on('theme', () => drawWave());

  SC.registerPage('gpu', {
    title: '显卡与续航',
    mount(root) {
      activeRoot = root;
      ensureState();
      lastMode = SC.S.mode;
      syncWaveInit();
      root.addEventListener('click', onClick);
      root.addEventListener('input', onInput);
      render();
      drawWave();
    },
    unmount() {
      if (activeRoot) {
        activeRoot.removeEventListener('click', onClick);
        activeRoot.removeEventListener('input', onInput);
      }
      activeRoot = null;
    },
    frame(dt) {
      if (!activeRoot || !activeRoot.isConnected) return;
      const S = ensureState();
      const suspended = isDgpuSuspended(S);
      const liveW = suspended ? 0 : Math.round(SC.A.gpuW || 0);
      const liveClk = suspended ? 0 : Math.round((SC.A.gpuClk || 0) + (SC.A.gpuW > 15 ? S.gpu.coreOffset : 0));

      const wEl = activeRoot.querySelector('#gpuLiveW');
      const tEl = activeRoot.querySelector('#gpuLiveT');
      const cEl = activeRoot.querySelector('#gpuLiveClk');

      if (wEl && wEl.textContent !== String(liveW)) wEl.textContent = String(liveW);
      if (tEl) tEl.textContent = suspended ? '—' : `${Math.round(SC.A.gpuT || 0)} °C`;
      if (cEl) cEl.textContent = suspended ? '已休眠' : `${Math.max(210, liveClk)} MHz`;

      waveAcc += dt;
      if (waveAcc >= 0.25) {
        waveAcc = 0;
        const jitter = suspended ? 0 : (S.load === 'gaming' ? 1.8 : 0.6);
        const sample = Math.max(0, liveW + (Math.random() - 0.5) * jitter);
        waveData.push(sample);
        if (waveData.length > WAVE_LEN) waveData.shift();
      }
      drawWave();
    }
  });
})();
