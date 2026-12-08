(function () {
  'use strict';

  const FAN_LABELS = {
    auto: '自动',
    max: '最大',
    custom: '自定义',
    turbo: 'Turbo',
    iqst: 'IQST'
  };

  function ensureState() {
    const S = SC.S;
    if (!S.auto) {
      S.auto = {
        enabled: true,
        exitDelay: 15,
        addOpen: false,
        draft: { proc: '', label: '', mode: 'performance', fan: 'custom' },
        rules: [
          { id: 'r1', proc: 'b1-Win64-Shipping.exe', label: '黑神话：悟空', mode: 'performance', fan: 'custom', enabled: true },
          { id: 'r2', proc: 'Cyberpunk2077.exe', label: '赛博朋克 2077', mode: 'performance', fan: 'custom', enabled: true },
          { id: 'r3', proc: 'blender.exe', label: 'Blender 3D', mode: 'performance', fan: 'auto', enabled: true },
          { id: 'r4', proc: 'Code.exe', label: 'VS Code', mode: 'quiet', fan: 'auto', enabled: false }
        ],
        power: {
          onBattery: { quietMode: true, refresh60: true, kbOff: true },
          onAC: { restoreRefresh165: true, restoreMode: true }
        },
        logs: [
          { time: '20:42', proc: 'b1-Win64-Shipping.exe', act: '→ 性能 · 自定义' },
          { time: '21:01', proc: 'b1-Win64-Shipping.exe', act: '15s 恢复娱乐' },
          { time: '19:18', proc: '直流电池供电', act: '安静 · 60 Hz' }
        ]
      };
    }
    return S.auto;
  }

  function modeFans(mode) {
    return (SC.MODES[mode] && SC.MODES[mode].fans) || ['auto', 'max', 'custom'];
  }

  function pushAutoConfig(A) {
    return SC.nativeCall('auto.saveConfig', {
      enabled: !!A.enabled,
      exitDelaySec: Number(A.exitDelay || 0),
      rules: A.rules.map(r => ({
        id: r.id,
        name: r.label,
        exe: r.proc,
        mode: r.mode,
        fan: r.fan,
        enabled: !!r.enabled
      })),
      onBattery: {
        quiet: !!A.power.onBattery.quietMode,
        hz60: !!A.power.onBattery.refresh60,
        kbOff: !!A.power.onBattery.kbOff
      },
      onAc: {
        hz165: !!A.power.onAC.restoreRefresh165,
        restore: !!A.power.onAC.restoreMode
      }
    });
  }

  function checkBoxHtml(on) {
    return `<span class="pa-checkbox ${on ? 'on' : ''}" aria-hidden="true"><svg viewBox="0 0 14 14"><polyline points="2.5 7.5 5.5 10.5 11.5 3.5"></polyline></svg></span>`;
  }

  function renderPage(root) {
    const S = SC.S;
    const A = ensureState();
    const modes = SC.MODES;
    const curMode = S.mode || 'entertainment';
    const curFan = S.fanSub[curMode] || 'auto';
    const curModeObj = modes[curMode];
    const enabledCount = A.rules.filter(r => r.enabled).length;
    const isPlugged = S.bat.plugged !== false;

    const draftFans = modeFans(A.draft.mode);
    if (!draftFans.includes(A.draft.fan)) A.draft.fan = draftFans[0];

    const addFormHtml = A.addOpen ? `
      <div class="pa-add-form" id="paAddForm">
        <input type="text" class="sc-input mono" id="paDraftProc" placeholder="进程名 game.exe" value="${SC.esc(A.draft.proc)}" aria-label="进程名">
        <input type="text" class="sc-input" id="paDraftLabel" placeholder="名称" value="${SC.esc(A.draft.label)}" aria-label="显示名称">
        <select class="sc-select" id="paDraftMode" aria-label="目标模式">
          ${SC.ORDER.map(m => `<option value="${m}" ${A.draft.mode === m ? 'selected' : ''}>${SC.esc(modes[m].name)}</option>`).join('')}
        </select>
        <select class="sc-select" id="paDraftFan" aria-label="风扇档位">
          ${draftFans.map(f => `<option value="${f}" ${A.draft.fan === f ? 'selected' : ''}>${SC.esc(FAN_LABELS[f] || f)}</option>`).join('')}
        </select>
        <div class="pa-add-acts">
          ${SC.isNative ? SC.ui.button({ label: '浏览', size: 'sm', attr: 'data-act="pick-exe"' }) : ''}
          ${SC.ui.button({ label: '添加', size: 'sm', variant: 'accent', attr: 'data-act="confirm-add"' })}
          ${SC.ui.button({ label: '取消', size: 'sm', attr: 'data-act="cancel-add"' })}
        </div>
      </div>
    ` : '';

    const rulesHtml = A.rules.length ? A.rules.map(r => {
      const fans = modeFans(r.mode);
      const fanVal = fans.includes(r.fan) ? r.fan : fans[0];
      return `
        <div class="pa-rule ${!r.enabled ? 'is-disabled' : ''}" data-rule-id="${SC.esc(r.id)}">
          <div class="pa-rule-title">
            <span class="pa-rule-name">${SC.esc(r.label)}</span>
            <span class="pa-rule-proc mono" title="${SC.esc(r.proc)}">${SC.esc(r.proc)}</span>
          </div>
          <select class="sc-select" data-act="rule-mode" data-id="${SC.esc(r.id)}" aria-label="目标模式">
            ${SC.ORDER.map(m => `<option value="${m}" ${r.mode === m ? 'selected' : ''}>${SC.esc(modes[m].name)}</option>`).join('')}
          </select>
          <select class="sc-select" data-act="rule-fan" data-id="${SC.esc(r.id)}" aria-label="风扇策略">
            ${fans.map(f => `<option value="${f}" ${fanVal === f ? 'selected' : ''}>${SC.esc(FAN_LABELS[f] || f)}</option>`).join('')}
          </select>
          ${SC.ui.toggle({
            checked: r.enabled,
            attr: `data-act="toggle-rule" data-id="${SC.esc(r.id)}" aria-label="启用规则 ${SC.esc(r.label)}"`
          })}
          <button type="button" class="pa-del-btn" data-act="del-rule" data-id="${SC.esc(r.id)}" title="删除" aria-label="删除">×</button>
        </div>
      `;
    }).join('') : '<div class="pa-empty">暂无规则</div>';

    const logsHtml = A.logs.slice(0, 3).map(item => `
      <div class="pa-log-row">
        <span class="pa-log-time mono">${SC.esc(item.time)}</span>
        <span class="pa-log-proc mono">${SC.esc(item.proc)}</span>
        <span class="pa-log-act mono">${SC.esc(item.act)}</span>
      </div>
    `).join('');

    root.innerHTML = `
      <section class="pa-stage">
        <div class="pa-stage-left">
          <div class="pa-eyebrow">
            <span class="pa-eyebrow-lbl">
              <i class="sc-dot" style="background: ${A.enabled ? 'var(--accent)' : 'var(--faint)'}"></i>
              <span>自动场景</span>
            </span>
            <span class="pa-eyebrow-act">
              ${SC.ui.toggle({
                checked: A.enabled,
                attr: 'data-act="toggle-engine" aria-label="自动切换总开关"'
              })}
            </span>
          </div>
          ${SC.ui.big({ value: enabledCount, cap: `/ ${A.rules.length}` })}
          <div class="sc-rows">
            <div class="sc-row">
              <span class="sc-row-key">退出延迟</span>
              <div class="pa-stepper">
                <button type="button" data-act="delay-step" data-delta="-5" aria-label="减少延迟">−</button>
                <input type="text" class="mono" id="paExitDelayInput" value="${A.exitDelay}" aria-label="退出延迟秒数">
                <button type="button" data-act="delay-step" data-delta="5" aria-label="增加延迟">+</button>
              </div>
            </div>
            <div class="sc-row">
              <span class="sc-row-key">供电</span>
              <b class="sc-row-val mono">${isPlugged ? '交流电源' : '内置电池'} · ${S.refresh} Hz</b>
            </div>
          </div>
        </div>

        <div class="pa-stage-right">
          <div class="pa-eyebrow">
            <span>调度链路与最近记录</span>
            <span class="mono" style="color: var(--faint); letter-spacing: 0">${A.enabled ? '监听中' : '已暂停'}</span>
          </div>

          <svg class="pa-flow-svg" viewBox="0 0 680 62" aria-hidden="true">
            <rect x="1" y="11" width="166" height="40" rx="2" fill="var(--part)" stroke="var(--line-strong)" />
            <text x="84" y="36" text-anchor="middle" fill="var(--fg)" font-size="12">进程 / 电源变化</text>

            <line x1="167" y1="31" x2="256" y2="31" stroke="${A.enabled ? 'var(--accent)' : 'var(--line-strong)'}" stroke-width="1.4" stroke-dasharray="${A.enabled ? 'none' : '4 3'}" />
            <rect x="256" y="11" width="166" height="40" rx="2" fill="var(--well)" stroke="${A.enabled ? 'var(--accent)' : 'var(--line-strong)'}" />
            <text x="339" y="36" text-anchor="middle" fill="${A.enabled ? 'var(--accent)' : 'var(--muted)'}" font-size="12">自动策略匹配</text>

            <line x1="422" y1="31" x2="511" y2="31" stroke="${A.enabled ? 'var(--accent)' : 'var(--line-strong)'}" stroke-width="1.4" stroke-dasharray="${A.enabled ? 'none' : '4 3'}" />
            <rect x="511" y="11" width="168" height="40" rx="2" fill="var(--part)" stroke="var(--line-strong)" />
            <text x="595" y="36" text-anchor="middle" fill="var(--fg)" font-size="12">${SC.esc(curModeObj.name)} · ${SC.esc(FAN_LABELS[curFan] || curFan)}</text>
          </svg>

          <div class="pa-logs">
            ${logsHtml}
          </div>
        </div>
      </section>

      <section class="pa-deck">
        <div>
          <div class="pa-deck-head">
            <span class="pa-deck-label">应用自动切换</span>
            ${SC.ui.button({
              label: A.addOpen ? '收起' : '+ 添加',
              size: 'sm',
              variant: A.addOpen ? '' : 'accent',
              attr: 'data-act="toggle-add"'
            })}
          </div>
          ${addFormHtml}
          <div class="pa-rules">${rulesHtml}</div>
        </div>

        <div class="pa-deck-sep"></div>

        <div>
          <div class="pa-deck-head">
            <span class="pa-deck-label">电源联动</span>
            <span class="pa-deck-meta mono">${isPlugged ? '交流供电' : '电池供电'}</span>
          </div>
          <div class="pa-pwr-cols">
            <div class="pa-pwr-col">
              <div class="pa-pwr-sub">拔电时</div>
              <div class="pa-check-row" data-act="toggle-pwr-opt" data-group="onBattery" data-key="quietMode">
                <span class="pa-check-title">切至安静</span>
                ${checkBoxHtml(A.power.onBattery.quietMode)}
              </div>
              <div class="pa-check-row" data-act="toggle-pwr-opt" data-group="onBattery" data-key="refresh60">
                <span class="pa-check-title">降为 60 Hz</span>
                ${checkBoxHtml(A.power.onBattery.refresh60)}
              </div>
              <div class="pa-check-row" data-act="toggle-pwr-opt" data-group="onBattery" data-key="kbOff">
                <span class="pa-check-title">关闭背光</span>
                ${checkBoxHtml(A.power.onBattery.kbOff)}
              </div>
            </div>
            <div class="pa-pwr-col">
              <div class="pa-pwr-sub">插电时</div>
              <div class="pa-check-row" data-act="toggle-pwr-opt" data-group="onAC" data-key="restoreRefresh165">
                <span class="pa-check-title">恢复 165 Hz</span>
                ${checkBoxHtml(A.power.onAC.restoreRefresh165)}
              </div>
              <div class="pa-check-row" data-act="toggle-pwr-opt" data-group="onAC" data-key="restoreMode">
                <span class="pa-check-title">恢复原模式</span>
                ${checkBoxHtml(A.power.onAC.restoreMode)}
              </div>
            </div>
          </div>
        </div>
      </section>
    `;
  }

  let activeRoot = null;
  let unsubs = [];

  function handleClick(e) {
    if (!activeRoot) return;
    const el = e.target.closest('[data-act]');
    if (!el || !activeRoot.contains(el)) return;
    const act = el.dataset.act;
    const A = ensureState();

    if (act === 'toggle-engine') {
      A.enabled = !A.enabled;
      pushAutoConfig(A);
      SC.toast(A.enabled ? '已开启应用自动切换' : '已暂停应用自动切换');
      renderPage(activeRoot);
      return;
    }

    if (act === 'delay-step') {
      const delta = Number(el.dataset.delta || 0);
      A.exitDelay = SC.clamp(A.exitDelay + delta, 0, 120);
      pushAutoConfig(A);
      renderPage(activeRoot);
      return;
    }

    if (act === 'pick-exe') {
      SC.nativeCall('auto.pickExe', {}).then(res => {
        if (res && res.ok && res.data && res.data.exe) {
          A.draft.proc = String(res.data.exe);
          A.draft.label = String(res.data.name || res.data.exe.replace(/\.exe$/i, ''));
          if (activeRoot) renderPage(activeRoot);
        }
      });
      return;
    }

    if (act === 'toggle-add') {
      A.addOpen = !A.addOpen;
      renderPage(activeRoot);
      return;
    }

    if (act === 'cancel-add') {
      A.addOpen = false;
      renderPage(activeRoot);
      return;
    }

    if (act === 'confirm-add') {
      const procEl = activeRoot.querySelector('#paDraftProc');
      const lblEl = activeRoot.querySelector('#paDraftLabel');
      const modeEl = activeRoot.querySelector('#paDraftMode');
      const fanEl = activeRoot.querySelector('#paDraftFan');
      const proc = (procEl ? procEl.value : '').trim();
      if (!proc) {
        SC.toast('请输入进程名');
        if (procEl) procEl.focus();
        return;
      }
      const label = (lblEl ? lblEl.value : '').trim() || proc.replace(/\.exe$/i, '');
      const mode = modeEl ? modeEl.value : 'performance';
      const fan = fanEl ? fanEl.value : 'custom';
      A.rules.unshift({
        id: 'r' + Date.now(),
        proc,
        label,
        mode,
        fan,
        enabled: true
      });
      A.draft = { proc: '', label: '', mode: 'performance', fan: 'custom' };
      A.addOpen = false;
      pushAutoConfig(A);
      SC.toast(`已添加规则：${label}`);
      renderPage(activeRoot);
      return;
    }

    if (act === 'toggle-rule') {
      const r = A.rules.find(x => x.id === el.dataset.id);
      if (r) {
        r.enabled = !r.enabled;
        pushAutoConfig(A);
        renderPage(activeRoot);
      }
      return;
    }

    if (act === 'del-rule') {
      const idx = A.rules.findIndex(x => x.id === el.dataset.id);
      if (idx >= 0) {
        const removed = A.rules.splice(idx, 1)[0];
        pushAutoConfig(A);
        SC.toast(`已删除：${removed.label}`);
        renderPage(activeRoot);
      }
      return;
    }

    if (act === 'toggle-pwr-opt') {
      const group = el.dataset.group;
      const key = el.dataset.key;
      if (A.power[group] && key in A.power[group]) {
        A.power[group][key] = !A.power[group][key];
        pushAutoConfig(A);
        renderPage(activeRoot);
      }
    }
  }

  function handleChange(e) {
    if (!activeRoot || !activeRoot.contains(e.target)) return;
    const A = ensureState();
    const t = e.target;

    if (t.id === 'paExitDelayInput') {
      const val = parseInt(t.value, 10);
      A.exitDelay = isNaN(val) ? 15 : SC.clamp(val, 0, 120);
      pushAutoConfig(A);
      renderPage(activeRoot);
      return;
    }

    if (t.id === 'paDraftMode') {
      A.draft.mode = t.value;
      const fans = modeFans(A.draft.mode);
      if (!fans.includes(A.draft.fan)) A.draft.fan = fans[0];
      renderPage(activeRoot);
      return;
    }
    if (t.id === 'paDraftFan') {
      A.draft.fan = t.value;
      return;
    }

    const act = t.dataset.act;
    if (act === 'rule-mode') {
      const r = A.rules.find(x => x.id === t.dataset.id);
      if (r) {
        r.mode = t.value;
        const fans = modeFans(r.mode);
        if (!fans.includes(r.fan)) r.fan = fans[0];
        pushAutoConfig(A);
        renderPage(activeRoot);
      }
      return;
    }
    if (act === 'rule-fan') {
      const r = A.rules.find(x => x.id === t.dataset.id);
      if (r) {
        r.fan = t.value;
        pushAutoConfig(A);
        renderPage(activeRoot);
      }
    }
  }

  function handleInput(e) {
    if (!activeRoot || !activeRoot.contains(e.target)) return;
    const A = ensureState();
    const t = e.target;
    if (t.id === 'paDraftProc') A.draft.proc = t.value;
    else if (t.id === 'paDraftLabel') A.draft.label = t.value;
  }

  SC.registerPage('auto', {
    title: '自动场景',
    mount(root) {
      activeRoot = root;
      renderPage(root);
      root.addEventListener('click', handleClick);
      root.addEventListener('change', handleChange);
      root.addEventListener('input', handleInput);

      const sync = () => { if (activeRoot) renderPage(activeRoot); };
      unsubs = [
        SC.on('mode', sync),
        SC.on('state', sync),
        SC.on('theme', sync)
      ];
    },
    unmount() {
      if (activeRoot) {
        activeRoot.removeEventListener('click', handleClick);
        activeRoot.removeEventListener('change', handleChange);
        activeRoot.removeEventListener('input', handleInput);
      }
      unsubs.forEach(fn => fn());
      unsubs = [];
      activeRoot = null;
    }
  });
})();
