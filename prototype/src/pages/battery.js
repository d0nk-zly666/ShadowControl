(function () {
  'use strict';

  const START_OPTS = [40, 50, 60, 70, 80, 95];
  const STOP_OPTS = [60, 70, 80, 90, 100];

  let activeRoot = null;

  function ensureState() {
    const S = SC.S;
    if (!S.bat) {
      S.bat = {
        mode: 'custom',
        start: 80,
        stop: 90,
        level: 89,
        plugged: true,
        charging: false,
        oneTimeFull: false
      };
    }
    if (!S.battery) {
      S.battery = {
        savedCustom: {
          start: START_OPTS.includes(S.bat.start) ? S.bat.start : 80,
          stop: STOP_OPTS.includes(S.bat.stop) ? S.bat.stop : 90
        }
      };
    }
    return S;
  }

  function recomputeCharging(bat) {
    if (!bat.plugged) {
      bat.charging = false;
      return;
    }
    if (bat.oneTimeFull || bat.mode === 'max') {
      bat.charging = bat.level < 100;
      return;
    }
    if (bat.level >= bat.stop) {
      bat.charging = false;
    } else if (bat.level <= bat.start) {
      bat.charging = true;
    } else {
      bat.charging = false;
    }
  }

  function buildScaleSvg(bat) {
    const X0 = 24;
    const W = 588;
    const BAR_Y = 48;
    const BAR_H = 34;
    const px = pct => X0 + (SC.clamp(pct, 0, 100) / 100) * W;

    const startX = px(bat.start);
    const stopX = px(bat.stop);
    const levelX = px(bat.level);

    let ticks = '';
    for (let p = 0; p <= 100; p += 5) {
      const tx = px(p).toFixed(1);
      const major = p % 10 === 0;
      const y2 = major ? 94 : 89;
      ticks += `<line x1="${tx}" y1="84" x2="${tx}" y2="${y2}" stroke="var(${major ? '--line-strong' : '--line'})" stroke-width="1" />`;
      if (p % 20 === 0) {
        const anchor = p === 0 ? 'start' : p === 100 ? 'end' : 'middle';
        ticks += `<text x="${tx}" y="112" text-anchor="${anchor}" fill="var(--faint)" class="bat-svg-txt">${p}%</text>`;
      }
    }

    let cellDivs = '';
    for (let p = 10; p < 100; p += 10) {
      const cx = px(p).toFixed(1);
      cellDivs += `<line x1="${cx}" y1="${BAR_Y + 2}" x2="${cx}" y2="${BAR_Y + BAR_H - 2}" stroke="var(--part)" stroke-width="1.5" stroke-opacity="0.72" />`;
    }

    const stopAnchor = bat.stop >= 85 ? 'end' : bat.stop <= 15 ? 'start' : 'middle';
    const stopTxtX = bat.stop >= 85 ? stopX + 2 : bat.stop <= 15 ? stopX - 2 : stopX;
    const topLabel = bat.oneTimeFull && bat.stop < 100
      ? '临时 100%'
      : `▼ 停充 ${bat.stop}%`;
    const topLabelX = (bat.oneTimeFull && bat.stop < 100) ? px(100) : stopTxtX;
    const topAnchor = (bat.oneTimeFull && bat.stop < 100) ? 'end' : stopAnchor;

    const startAnchor = bat.start >= 85 ? 'end' : bat.start <= 15 ? 'start' : 'middle';
    const startTxtX = bat.start >= 85 ? startX + 2 : bat.start <= 15 ? startX - 2 : startX;

    const oneTimeRect = (bat.oneTimeFull && bat.stop < 100)
      ? `<rect x="${stopX.toFixed(1)}" y="${BAR_Y + 1}" width="${(px(100) - stopX).toFixed(1)}" height="${BAR_H - 2}" fill="var(--accent)" fill-opacity="0.08" stroke="var(--accent)" stroke-width="1" stroke-dasharray="4 3" />`
      : '';

    return `
      <svg class="bat-gauge-svg" viewBox="0 0 640 152" role="img" aria-label="电池电量刻度尺">
        <text x="${topLabelX.toFixed(1)}" y="24" text-anchor="${topAnchor}" fill="var(--accent)" class="bat-svg-txt">${topLabel}</text>
        <line x1="${stopX.toFixed(1)}" y1="28" x2="${stopX.toFixed(1)}" y2="${BAR_Y}" stroke="var(--accent)" stroke-width="1.5" />

        <rect x="${X0}" y="${BAR_Y}" width="${W}" height="${BAR_H}" rx="2" fill="none" stroke="var(--line-strong)" stroke-width="1" />
        <rect x="${X0 + W}" y="${BAR_Y + 10}" width="5" height="14" rx="1" fill="var(--line-strong)" />

        <rect x="${startX.toFixed(1)}" y="${BAR_Y + 1}" width="${Math.max(2, stopX - startX).toFixed(1)}" height="${BAR_H - 2}" fill="var(--accent)" fill-opacity="0.16" />
        ${oneTimeRect}

        <rect x="${X0 + 1}" y="${BAR_Y + 3}" width="${Math.max(0, levelX - X0 - 1).toFixed(1)}" height="${BAR_H - 6}" rx="1" fill="var(--accent)" fill-opacity="0.88" />
        ${cellDivs}

        <line x1="${startX.toFixed(1)}" y1="${BAR_Y}" x2="${startX.toFixed(1)}" y2="${BAR_Y + BAR_H + 6}" stroke="var(--fg)" stroke-width="1.5" stroke-dasharray="3 2" />
        <line x1="${stopX.toFixed(1)}" y1="${BAR_Y}" x2="${stopX.toFixed(1)}" y2="${BAR_Y + BAR_H}" stroke="var(--accent)" stroke-width="1.5" />

        <line x1="${levelX.toFixed(1)}" y1="${BAR_Y - 5}" x2="${levelX.toFixed(1)}" y2="${BAR_Y + BAR_H + 5}" stroke="var(--fg)" stroke-width="2" />
        <rect x="${(levelX - 3).toFixed(1)}" y="${BAR_Y - 7}" width="6" height="4" fill="var(--fg)" />

        ${ticks}

        <text x="${startTxtX.toFixed(1)}" y="136" text-anchor="${startAnchor}" fill="var(--fg)" class="bat-svg-txt">▲ 起充 ${bat.start}%</text>
      </svg>
    `;
  }

  function render() {
    if (!activeRoot || !activeRoot.isConnected) return;
    const S = ensureState();
    const bat = S.bat;
    if (!SC.isNative) {
      recomputeCharging(bat);
    }

    const rateAbs = Math.abs(Number(bat.rateW || 0));
    const rateSuffix = rateAbs > 0.05 ? ` · ${rateAbs.toFixed(1)} W` : '';
    const statusTag = !bat.plugged
      ? `放电中${rateSuffix}`
      : bat.charging
        ? `充电中${rateSuffix}`
        : '已停充 · 0 W';
    const powerSource = bat.plugged ? '交流电源' : '电池供电';
    const whText = (bat.remWh != null && bat.maxWh != null)
      ? `${Number(bat.remWh).toFixed(1)} / ${Number(bat.maxWh).toFixed(1)} Wh`
      : '38.9 / 43.7 Wh';

    const startButtonsHtml = START_OPTS.map(val => {
      const disabled = val >= bat.stop;
      const active = bat.start === val;
      return `
        <button
          class="bat-step mono ${active ? 'on' : ''}"
          data-bat-start="${val}"
          type="button"
          ${disabled ? 'disabled' : ''}
        >${val}%</button>
      `;
    }).join('');

    const stopButtonsHtml = STOP_OPTS.map(val => {
      const disabled = val <= bat.start;
      const active = bat.stop === val;
      return `
        <button
          class="bat-step mono ${active ? 'on' : ''}"
          data-bat-stop="${val}"
          type="button"
          ${disabled ? 'disabled' : ''}
        >${val}%</button>
      `;
    }).join('');

    activeRoot.innerHTML = `
      <section class="bat-hero">
        <div class="bat-readout">
          <div class="sc-eyebrow">
            <span class="bat-lbl"><i class="bat-edot"></i>电池状态</span>
            <span class="sc-meta mono">${bat.start}% – ${bat.stop}%</span>
          </div>
          <div class="bat-big-row">
            ${SC.ui.big({ value: bat.level, unit: '%' })}
            <span class="bat-state-txt mono">${statusTag}</span>
          </div>
          ${SC.ui.rows([
            { key: '当前电量', value: whText },
            { key: '供电', value: powerSource, mono: false }
          ])}
        </div>

        <div class="bat-ruler-wrap">
          ${buildScaleSvg(bat)}
        </div>
      </section>

      <section class="bat-deck">
        <div class="bat-deck-col">
          <div class="bat-deck-head">
            <span class="sc-label">充电策略</span>
            <span class="sc-meta mono">${bat.start}% – ${bat.stop}%</span>
          </div>

          ${SC.ui.segmented({
            full: true,
            className: 'bat-mode-seg',
            attr: 'data-bat-mode',
            value: bat.mode,
            items: [
              { value: 'max', label: '最大 100%' },
              { value: 'recommended', label: '推荐 70–80%' },
              { value: 'custom', label: '自定义' }
            ]
          })}

          <div class="bat-thresh-block">
            <div class="bat-thresh-head">
              <span>起充阈值</span>
              <b class="mono">${bat.start}%</b>
            </div>
            <div class="bat-steps-6" role="group" aria-label="起充阈值">
              ${startButtonsHtml}
            </div>
          </div>

          <div class="bat-thresh-block">
            <div class="bat-thresh-head">
              <span>停充阈值</span>
              <b class="mono">${bat.stop}%</b>
            </div>
            <div class="bat-steps-5" role="group" aria-label="停充阈值">
              ${stopButtonsHtml}
            </div>
          </div>
        </div>

        <div class="sc-deck-sep"></div>

        <div class="bat-deck-col">
          <div class="bat-deck-head">
            <span class="sc-label">单次满充</span>
            <span class="sc-meta">${bat.oneTimeFull ? '目标 100%' : '临时旁路'}</span>
          </div>

          <div class="bat-once-body">
            <div class="bat-once-row">
              <span class="bat-once-title">临时充满一次 100%</span>
              ${SC.ui.toggle({
                id: 'btnOneTimeFull',
                checked: bat.oneTimeFull,
                attr: 'aria-label="临时充满一次 100%"'
              })}
            </div>
            <p class="bat-once-note">充满或拔电后自动恢复原区间</p>
          </div>
        </div>
      </section>
    `;
  }

  function onClick(e) {
    if (!activeRoot || !activeRoot.isConnected) return;
    const S = ensureState();
    const bat = S.bat;
    const saved = S.battery.savedCustom;

    const modeBtn = e.target.closest('[data-bat-mode]');
    if (modeBtn) {
      const m = modeBtn.dataset.batMode;
      if (m === 'max') {
        bat.mode = 'max';
        bat.start = 95;
        bat.stop = 100;
      } else if (m === 'recommended') {
        bat.mode = 'recommended';
        bat.start = 70;
        bat.stop = 80;
      } else if (m === 'custom') {
        bat.mode = 'custom';
        bat.start = saved.start;
        bat.stop = saved.stop;
        if (bat.start >= bat.stop) {
          bat.start = 80;
          bat.stop = 90;
        }
      }
      recomputeCharging(bat);
      SC.emit('state');
      SC.nativeCall('battery.setPolicy', { mode: bat.mode, start: bat.start, stop: bat.stop });
      SC.toast(m === 'max' ? '已设为最大电量 100%' : m === 'recommended' ? '已设为推荐 70–80%' : `已恢复自定义 ${bat.start}–${bat.stop}%`);
      return;
    }

    const startBtn = e.target.closest('[data-bat-start]');
    if (startBtn) {
      const val = Number(startBtn.dataset.batStart);
      if (START_OPTS.includes(val) && val < bat.stop) {
        bat.mode = 'custom';
        bat.start = val;
        saved.start = val;
        saved.stop = bat.stop;
        recomputeCharging(bat);
        SC.emit('state');
        SC.nativeCall('battery.setPolicy', { mode: bat.mode, start: bat.start, stop: bat.stop });
        SC.toast(`起充阈值已设为 ${val}%`);
      }
      return;
    }

    const stopBtn = e.target.closest('[data-bat-stop]');
    if (stopBtn) {
      const val = Number(stopBtn.dataset.batStop);
      if (STOP_OPTS.includes(val) && val > bat.start) {
        bat.mode = 'custom';
        bat.stop = val;
        saved.start = bat.start;
        saved.stop = val;
        recomputeCharging(bat);
        SC.emit('state');
        SC.nativeCall('battery.setPolicy', { mode: bat.mode, start: bat.start, stop: bat.stop });
        SC.toast(`停充阈值已设为 ${val}%`);
      }
      return;
    }

    if (e.target.closest('#btnOneTimeFull')) {
      bat.oneTimeFull = !bat.oneTimeFull;
      recomputeCharging(bat);
      SC.emit('state');
      SC.nativeCall('battery.setOneTimeFull', { enabled: bat.oneTimeFull });
      SC.toast(bat.oneTimeFull ? '已开启临时充满一次 100%' : '已恢复阈值充电保护');
    }
  }

  ensureState();
  SC.on('state', () => render());
  SC.on('mode', () => render());
  SC.on('theme', () => render());

  SC.registerPage('battery', {
    title: '电池保护',
    mount(root) {
      activeRoot = root;
      ensureState();
      root.addEventListener('click', onClick);
      render();
    },
    unmount() {
      if (activeRoot) {
        activeRoot.removeEventListener('click', onClick);
      }
      activeRoot = null;
    }
  });
})();
