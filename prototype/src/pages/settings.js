(function () {
  'use strict';

  function ensureState() {
    const S = SC.S;
    if (!S.settings) {
      S.settings = {
        autostart: true,
        closeAction: 'tray',
        language: 'zh-CN',
        confirmReset: false
      };
    }
    return S.settings;
  }

  function renderPage(root) {
    const cfg = ensureState();
    const theme = SC.S.theme === 'light' ? 'light' : 'dark';

    root.innerHTML = `
      <section class="ps-stage">
        <div class="ps-stage-left">
          <div class="ps-eyebrow">
            <span class="ps-eyebrow-lbl">
              <i class="sc-dot" style="background: var(--accent)"></i>
              <span>内存容量</span>
            </span>
            <span class="mono" style="color: var(--faint); letter-spacing: 0">SH16-71</span>
          </div>
          ${SC.ui.big({ value: 16, unit: 'GB' })}
          <div class="sc-rows">
            <div class="sc-row">
              <span class="sc-row-key">规格</span>
              <b class="sc-row-val mono">DDR5-5600</b>
            </div>
            <div class="sc-row">
              <span class="sc-row-key">通道</span>
              <b class="sc-row-val">单通道 · 插槽 A</b>
            </div>
          </div>
        </div>

        <div class="ps-stage-right">
          <div class="ps-dev-head">
            <div class="ps-dev-model">Shadow SH16-71</div>
            <div class="ps-dev-meta mono">双内存槽 · 1 / 2 已安装</div>
          </div>

          <svg class="ps-ram-svg" viewBox="0 0 680 120" role="img" aria-label="双内存槽图示：插槽 A 三星 16 GB DDR5-5600，插槽 B 空">
            <g transform="translate(1, 2)">
              <rect x="0" y="0" width="678" height="50" rx="2" fill="var(--part)" stroke="var(--line-strong)" stroke-width="1"></rect>
              <rect x="0" y="0" width="3" height="50" fill="var(--accent)"></rect>
              <text x="18" y="29" fill="var(--fg)" font-size="12" font-family="Cascadia Mono, Consolas, monospace">SLOT A</text>

              <rect x="92" y="8" width="404" height="34" rx="1" fill="var(--well)" stroke="var(--accent)" stroke-width="1"></rect>
              <rect x="110" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="155" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="200" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="245" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="302" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="347" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="392" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>
              <rect x="437" y="14" width="36" height="22" rx="1" fill="var(--part)" stroke="var(--line-strong)"></rect>

              <text x="518" y="23" fill="var(--fg)" font-size="12">三星 16 GB</text>
              <text x="518" y="39" fill="var(--muted)" font-size="12" font-family="Cascadia Mono, Consolas, monospace">DDR5-5600</text>
            </g>

            <g transform="translate(1, 66)">
              <rect x="0" y="0" width="678" height="50" rx="2" fill="none" stroke="var(--line-strong)" stroke-dasharray="4 3" stroke-width="1"></rect>
              <text x="18" y="29" fill="var(--muted)" font-size="12" font-family="Cascadia Mono, Consolas, monospace">SLOT B</text>

              <rect x="92" y="17" width="404" height="16" rx="1" fill="var(--part)" stroke="var(--line)" stroke-dasharray="3 3"></rect>
              <line x1="292" y1="17" x2="292" y2="33" stroke="var(--line-strong)" stroke-width="2"></line>

              <text x="518" y="29" fill="var(--muted)" font-size="12">空插槽</text>
            </g>
          </svg>
        </div>
      </section>

      <section class="ps-deck">
        <div>
          <div class="ps-deck-head">
            <span class="ps-deck-label">常规与重置</span>
            <span class="ps-deck-meta">简体中文</span>
          </div>

          <div class="ps-list">
            <div class="ps-item">
              <span class="ps-item-label">开机自启</span>
              ${SC.ui.toggle({
                checked: cfg.autostart,
                attr: 'data-act="toggle-autostart" aria-label="开机自启"'
              })}
            </div>
            <div class="ps-item">
              <span class="ps-item-label">关闭按钮</span>
              ${SC.ui.segmented({
                className: 'ps-seg',
                attr: 'data-close-pick',
                value: cfg.closeAction,
                items: [
                  { value: 'tray', label: '隐藏托盘' },
                  { value: 'exit', label: '退出' }
                ]
              })}
            </div>
            <div class="ps-item">
              <span class="ps-item-label">界面主题</span>
              ${SC.ui.segmented({
                className: 'ps-seg',
                attr: 'data-set-theme',
                value: theme,
                items: [
                  { value: 'dark', label: '暗' },
                  { value: 'light', label: '亮' }
                ]
              })}
            </div>
            <div class="ps-item">
              <span class="ps-item-label">原厂热键 (FnKey)</span>
              ${SC.ui.button({ label: '打开原厂面板', size: 'sm', attr: 'data-act="open-oem"' })}
            </div>
          </div>

          <div class="ps-reset-bar">
            <div class="ps-reset-btns">
              ${SC.ui.button({ label: '恢复默认风扇', attr: 'data-act="reset-ec-fan"' })}
              ${SC.ui.button({ label: '重置全部设置', attr: 'data-act="ask-reset-all"' })}
            </div>
            ${cfg.confirmReset ? `
              <div class="ps-confirm">
                <span>确认重置全部设置？</span>
                <div class="ps-confirm-acts">
                  ${SC.ui.button({ label: '确认', size: 'sm', variant: 'danger', attr: 'data-act="confirm-reset-all"' })}
                  ${SC.ui.button({ label: '取消', size: 'sm', attr: 'data-act="cancel-reset-all"' })}
                </div>
              </div>
            ` : ''}
          </div>
        </div>

        <div class="ps-deck-sep"></div>

        <div>
          <div class="ps-deck-head">
            <span class="ps-deck-label">设备信息</span>
            <span class="ps-deck-meta mono">0x0353</span>
          </div>
          <div class="ps-specs">
            ${SC.ui.rows([
              { key: '蓝天模具', value: 'V3xSNx · 0x0353' },
              { key: 'BIOS', value: 'INSYDE 1.07.06TACC1' },
              { key: 'EC', value: '1.07.07' },
              { key: '处理器', value: 'i5-14450HX' },
              { key: '显卡', value: 'RTX 4070 Laptop · 105 W' }
            ])}
          </div>
        </div>
      </section>
    `;
  }

  function resetAllDefaults() {
    const S = SC.S;
    const cfg = ensureState();
    const defCurve = SC.DEFAULT_CURVE.slice();

    S.fanSub = { performance: 'auto', entertainment: 'auto', quiet: 'auto' };
    S.slow = { entertainment: true, quiet: true };
    S.autoOffset = { performance: 0, entertainment: 0, quiet: 0 };
    S.curves = {
      performance: { cpu: defCurve.slice(), gpu: defCurve.slice() },
      entertainment: { cpu: defCurve.slice(), gpu: defCurve.slice() },
      quiet: { cpu: defCurve.slice(), gpu: defCurve.slice() }
    };
    S.refresh = 165;
    S.bat.mode = 'custom';
    S.bat.start = 80;
    S.bat.stop = 90;
    S.bat.plugged = true;
    S.bat.oneTimeFull = false;
    S.kb.color = [200, 0, 0];
    S.kb.brightness = 4;
    S.kb.sleep = 30;
    S.kb.bootOverride = true;
    S.prefs.winLock = false;
    S.prefs.winFnSwap = false;
    S.prefs.fnLock = true;
    S.prefs.touchpad = true;
    S.prefs.camera = true;
    S.prefs.airplane = false;

    if (S.auto) {
      S.auto.exitDelay = 15;
    }

    cfg.autostart = true;
    cfg.closeAction = 'tray';
    cfg.confirmReset = false;

    if (S.mode !== 'entertainment') SC.setMode('entertainment');
    SC.emit('state');
    SC.toast('已重置全部默认设置');
  }

  let activeRoot = null;
  let unsubs = [];

  function handleClick(e) {
    if (!activeRoot) return;
    const cfg = ensureState();
    const S = SC.S;

    const closeBtn = e.target.closest('[data-close-pick]');
    if (closeBtn && activeRoot.contains(closeBtn)) {
      cfg.closeAction = closeBtn.dataset.closePick === 'exit' ? 'exit' : 'tray';
      SC.nativeCall('app.saveSettings', { closeAction: cfg.closeAction });
      SC.toast(cfg.closeAction === 'tray' ? '关闭窗口：隐藏托盘' : '关闭窗口：退出');
      renderPage(activeRoot);
      return;
    }

    const themeBtn = e.target.closest('[data-set-theme]');
    if (themeBtn && activeRoot.contains(themeBtn)) {
      const target = themeBtn.dataset.setTheme === 'light' ? 'light' : 'dark';
      SC.setTheme(target);
      renderPage(activeRoot);
      return;
    }

    const el = e.target.closest('[data-act]');
    if (!el || !activeRoot.contains(el)) return;
    const act = el.dataset.act;

    if (act === 'toggle-autostart') {
      cfg.autostart = !cfg.autostart;
      SC.nativeCall('app.saveSettings', { autoStart: cfg.autostart });
      SC.toast(cfg.autostart ? '已开启开机自启' : '已关闭开机自启');
      renderPage(activeRoot);
      return;
    }

    if (act === 'open-oem') {
      SC.nativeCall('app.openStockCC', {});
      SC.toast('正在打开原厂控制面板');
      return;
    }

    if (act === 'reset-ec-fan') {
      S.fanSub.performance = 'auto';
      S.fanSub.entertainment = 'auto';
      S.fanSub.quiet = 'auto';
      SC.emit('state');
      SC.nativeCall('fan.resetDefault', { allModes: true });
      SC.toast('已恢复默认自动风扇');
      renderPage(activeRoot);
      return;
    }

    if (act === 'ask-reset-all') {
      cfg.confirmReset = !cfg.confirmReset;
      renderPage(activeRoot);
      return;
    }

    if (act === 'cancel-reset-all') {
      cfg.confirmReset = false;
      renderPage(activeRoot);
      return;
    }

    if (act === 'confirm-reset-all') {
      resetAllDefaults();
      SC.nativeCall('app.resetAll', {});
      renderPage(activeRoot);
    }
  }

  SC.registerPage('settings', {
    title: '设置',
    mount(root) {
      activeRoot = root;
      renderPage(root);
      root.addEventListener('click', handleClick);

      const sync = () => { if (activeRoot) renderPage(activeRoot); };
      unsubs = [
        SC.on('theme', sync),
        SC.on('state', sync)
      ];
    },
    unmount() {
      if (activeRoot) {
        activeRoot.removeEventListener('click', handleClick);
      }
      unsubs.forEach(fn => fn());
      unsubs = [];
      activeRoot = null;
    }
  });
})();
