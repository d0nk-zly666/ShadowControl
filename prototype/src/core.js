/*
 * ============================================================================
 * ShadowControl v4 — 核心运行时、WebView2 原生桥接与页面接口 (window.SC)
 * 本文件在所有页面脚本之前加载。
 * ============================================================================
 *
 * 一、页面注册与生命周期
 * ----------------------------------------------------------------------------
 *   SC.registerPage(id, {
 *     title: string,               // 页面中文标题
 *     mount(root) { ... },         // 挂载到 <main id="view">
 *     unmount() { ... },           // 可选：切离页面时清理监听/定时器
 *     frame(dt) { ... }            // 可选：挂载期间每帧 rAF 调用，dt 单位为秒（已限幅 <= 0.05）
 *   })
 *   页面 id 约定：'home' | 'fan' | 'gpu' | 'battery' | 'kb' | 'auto' | 'settings'
 *   页面私有状态请存放在 SC.S.<pageId> 下，由页面在首次 mount 时按需初始化。
 *
 * 二、共享状态 SC.S（读写后请调用 SC.emit('state') 以刷新底部状态栏及遥测）
 * ----------------------------------------------------------------------------
 *   SC.S = {
 *     theme: 'dark' | 'light',
 *     mode:  'performance' | 'entertainment' | 'quiet',
 *     load:  'idle' | 'gaming',
 *     fanSub: { performance, entertainment, quiet },
 *     slow:       { entertainment: boolean, quiet: boolean },
 *     autoOffset: { performance: 0..100, entertainment: 0..100, quiet: 0..100 },
 *     curves: { performance, entertainment, quiet }, // 各含 { cpu: number[10], gpu: number[10] }
 *     mux:     'discrete' | 'mshybrid',
 *     refresh: 60 | 165,
 *     bat: { mode, start, stop, level, plugged, charging, oneTimeFull, rateW?, remWh?, maxWh? },
 *     kb:  { color: [r, g, b], brightness: 0..4, sleep: number, bootOverride: boolean },
 *     prefs: { winLock, winFnSwap, fnLock, touchpad, camera, airplane }
 *   }
 *
 * 三、实时遥测与常量
 * ----------------------------------------------------------------------------
 *   SC.A             // 每帧插值后的遥测：{ cpuT, gpuT, cpuW, gpuW, cpuF, gpuClk, cpuRpm, gpuRpm }
 *   SC.MODES         // { performance, entertainment, quiet }
 *   SC.ORDER         // ['performance', 'entertainment', 'quiet']
 *   SC.FAN_LABELS    // { auto: '自动', max: '最大', custom: '自定义', turbo: 'Turbo', iqst: 'IQST' }
 *   SC.TEMPS         // [35, 40, 45, 50, 60, 65, 70, 80, 90, 100]
 *   SC.DEFAULT_CURVE // [0, 30, 40, 45, 50, 60, 70, 80, 90, 100]
 *   SC.GENTLE_CURVE  // { cpu: [...], gpu: [...] }
 *   SC.CPU_MAX / SC.GPU_MAX
 *   SC.targets() / SC.history
 *
 * 四、方法与原生桥接
 * ----------------------------------------------------------------------------
 *   SC.isNative                  // true 表示运行在 WebView2 实机宿主内
 *   SC.nativeCall(cmd, payload)  // 向宿主发送 RPC 命令，返回 Promise<{ ok, message, data, code }>
 *   SC.setMode(m)                // 切换性能模式与强调色，触发 'mode'
 *   SC.setTheme('dark'|'light')  // 切换主题，触发 'theme'
 *   SC.setLoad('idle'|'gaming')  // 切换网页预览演示负载，触发 'load'
 *   SC.on / SC.off / SC.emit     // 事件：'mode' | 'state' | 'load' | 'theme'
 *   SC.color / SC.colorRGB / SC.accentRGB / SC.fit / SC.el / SC.clamp / SC.interp / SC.esc / SC.toast
 *   SC.ui                        // panel, segmented, toggle, switch, slider, syncSliders, button, rows, big, alert
 * ============================================================================
 */
(function () {
  'use strict';

  const NS = 'http://www.w3.org/2000/svg';
  const ROUTES = ['home', 'fan', 'gpu', 'battery', 'kb', 'auto', 'settings'];
  const ORDER = ['performance', 'entertainment', 'quiet'];
  const FAN_LABELS = { auto: '自动', max: '最大', custom: '自定义', turbo: 'Turbo', iqst: 'IQST' };
  const CPU_MAX = 5450;
  const GPU_MAX = 5330;
  const TEMPS = [35, 40, 45, 50, 60, 65, 70, 80, 90, 100];
  const DEFAULT_CURVE = [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];
  const GENTLE_CURVE = {
    cpu: [0, 22, 28, 34, 42, 46, 58, 76, 92, 100],
    gpu: [0, 20, 26, 32, 38, 44, 56, 74, 90, 100]
  };

  const isNative = !!(window.chrome && window.chrome.webview);
  if (isNative) {
    document.documentElement.classList.add('native-mode');
  }

  function parseLocation() {
    const searchParams = new URLSearchParams(window.location.search);
    const rawHash = (window.location.hash || '#home').replace(/^#/, '');
    const qIdx = rawHash.indexOf('?');
    const rawRoute = (qIdx >= 0 ? rawHash.slice(0, qIdx) : rawHash) || 'home';
    const route = ROUTES.includes(rawRoute) ? rawRoute : 'home';
    const hashParams = qIdx >= 0 ? new URLSearchParams(rawHash.slice(qIdx + 1)) : null;
    const getParam = (k) => (hashParams && hashParams.get(k)) || searchParams.get(k);
    return {
      route,
      theme: getParam('theme'),
      load: getParam('load'),
      mode: getParam('mode')
    };
  }

  const initParams = parseLocation();

  const S = {
    theme: initParams.theme === 'light' ? 'light' : 'dark',
    mode: ORDER.includes(initParams.mode) ? initParams.mode : 'entertainment',
    load: initParams.load === 'gaming' ? 'gaming' : 'idle',
    fanSub: {
      performance: 'auto',
      entertainment: 'auto',
      quiet: 'auto'
    },
    slow: {
      entertainment: true,
      quiet: true
    },
    autoOffset: {
      performance: 0,
      entertainment: 0,
      quiet: 0
    },
    curves: {
      performance: { cpu: DEFAULT_CURVE.slice(), gpu: DEFAULT_CURVE.slice() },
      entertainment: { cpu: DEFAULT_CURVE.slice(), gpu: DEFAULT_CURVE.slice() },
      quiet: { cpu: DEFAULT_CURVE.slice(), gpu: DEFAULT_CURVE.slice() }
    },
    mux: 'discrete',
    pendingMux: null,
    refresh: 165,
    bat: {
      mode: 'custom',
      start: 80,
      stop: 90,
      level: 89,
      plugged: true,
      charging: false,
      rateW: 0.0,
      remWh: 38.9,
      maxWh: 43.7,
      oneTimeFull: false
    },
    kb: {
      color: [200, 0, 0],
      brightness: 4,
      sleep: 30,
      bootOverride: true
    },
    prefs: {
      winLock: false,
      winFnSwap: false,
      fnLock: true,
      touchpad: true,
      camera: true,
      airplane: false
    }
  };

  const liveMeta = {
    cpuUtil: 0,
    gpuUtil: 0,
    cpuDuty: 0,
    gpuDuty: 0,
    gpuCap: 70,
    gpuOff: false,
    fnKeyRunning: true
  };

  function makeMode(name, darkHex, lightHex, cap, chip, hint, fans) {
    const obj = { name, accentDark: darkHex, accentLight: lightHex, cap, chip, hint, fans };
    Object.defineProperty(obj, 'accent', {
      enumerable: true,
      get() {
        return S.theme === 'light' ? lightHex : darkHex;
      }
    });
    return obj;
  }

  const MODES = {
    performance: makeMode('性能', '#f2a93b', '#c77a10', 105, '性能 · 105 W', 'GPU 105 W', ['auto', 'max', 'custom', 'turbo']),
    entertainment: makeMode('娱乐', '#6cc4f5', '#1b86c6', 70, '娱乐 · 70 W', 'GPU 70 W', ['auto', 'max', 'custom', 'iqst']),
    quiet: makeMode('安静', '#4fd1a5', '#129a72', null, '安静 · 低噪', '低噪 · 60 Hz', ['auto', 'max', 'custom'])
  };

  const clamp = (v, a = 0, b = 1) => Math.max(a, Math.min(b, v));

  function interp(t, arr) {
    if (!Array.isArray(arr) || arr.length === 0) return 50;
    if (t <= TEMPS[0]) return arr[0];
    if (t >= TEMPS[TEMPS.length - 1]) return arr[arr.length - 1];
    for (let i = 0; i < TEMPS.length - 1; i++) {
      if (t >= TEMPS[i] && t <= TEMPS[i + 1]) {
        const f = (t - TEMPS[i]) / (TEMPS[i + 1] - TEMPS[i]);
        return arr[i] + f * (arr[i + 1] - arr[i]);
      }
    }
    return 50;
  }

  let hasNativeTelemetry = false;
  let nativeTargets = null;

  function targets() {
    if (isNative && hasNativeTelemetry && nativeTargets) {
      return { ...nativeTargets };
    }

    const g = S.load === 'gaming';
    const m = S.mode;
    const f = S.fanSub[m] || 'auto';
    const base = {
      performance: g
        ? { cpuT: 82, gpuT: 72, cpuW: 55, gpuW: 101, cpuF: 4.25, gpuClk: 2340 }
        : { cpuT: 67, gpuT: 54, cpuW: 28, gpuW: 12, cpuF: 3.60, gpuClk: 210 },
      entertainment: g
        ? { cpuT: 76, gpuT: 67, cpuW: 42, gpuW: 69, cpuF: 3.85, gpuClk: 1890 }
        : { cpuT: 67, gpuT: 53, cpuW: 20, gpuW: 7, cpuF: 2.46, gpuClk: 210 },
      quiet: g
        ? { cpuT: 64, gpuT: 60, cpuW: 26, gpuW: 45, cpuF: 2.90, gpuClk: 1410 }
        : { cpuT: 52, gpuT: 45, cpuW: 11, gpuW: 4, cpuF: 1.92, gpuClk: 210 }
    }[m];

    let rpm;
    if (f === 'max') {
      rpm = [CPU_MAX, GPU_MAX];
    } else if (f === 'custom') {
      const curve = (S.curves && S.curves[m]) || { cpu: DEFAULT_CURVE, gpu: DEFAULT_CURVE };
      rpm = [
        clamp(interp(base.cpuT, curve.cpu), 0, 100) / 100 * CPU_MAX,
        clamp(interp(base.gpuT, curve.gpu), 0, 100) / 100 * GPU_MAX
      ];
    } else if (f === 'turbo') {
      rpm = g ? [5250, 5100] : [4600, 3900];
    } else if (f === 'iqst') {
      rpm = g ? [3500, 3150] : [2480, 1920];
    } else {
      if (m === 'performance') {
        rpm = g ? [4900, 4350] : [4120, 2330];
      } else if (m === 'entertainment') {
        rpm = S.slow.entertainment
          ? (g ? [3700, 3300] : [2841, 2032])
          : (g ? [4100, 3700] : [3380, 2350]);
      } else {
        rpm = S.slow.quiet
          ? (g ? [2700, 2300] : [1820, 1540])
          : (g ? [3000, 2600] : [2200, 1800]);
      }
      const off = clamp((S.autoOffset && S.autoOffset[m]) || 0, 0, 100) / 100;
      if (off > 0) {
        rpm = [
          rpm[0] + (CPU_MAX - rpm[0]) * off,
          rpm[1] + (GPU_MAX - rpm[1]) * off
        ];
      }
    }

    return {
      cpuT: base.cpuT,
      gpuT: base.gpuT,
      cpuW: base.cpuW,
      gpuW: base.gpuW,
      cpuF: base.cpuF,
      gpuClk: base.gpuClk,
      cpuRpm: rpm[0],
      gpuRpm: rpm[1]
    };
  }

  const A = { ...targets() };
  const N_WAVE = 120;
  const history = {
    gpuW: Array.from({ length: N_WAVE }, () => Math.max(0, A.gpuW + (Math.random() - 0.5) * 1.2)),
    cpuT: Array.from({ length: N_WAVE }, () => A.cpuT + (Math.random() - 0.5) * 0.6)
  };
  const A_KEYS = ['cpuT', 'gpuT', 'cpuW', 'gpuW', 'cpuF', 'gpuClk', 'cpuRpm', 'gpuRpm'];

  /* ===== 事件总线 ===== */
  const listeners = Object.create(null);
  function on(evt, fn) {
    if (typeof fn !== 'function') return () => {};
    if (!listeners[evt]) listeners[evt] = [];
    listeners[evt].push(fn);
    return () => off(evt, fn);
  }
  function off(evt, fn) {
    const arr = listeners[evt];
    if (!arr) return;
    const idx = arr.indexOf(fn);
    if (idx >= 0) arr.splice(idx, 1);
  }
  function emit(evt, payload) {
    if (evt === 'state' || evt === 'mode' || evt === 'load' || evt === 'theme') {
      syncShellUI();
    }
    const arr = listeners[evt];
    if (!arr || arr.length === 0) return;
    const snapshot = arr.slice();
    for (let i = 0; i < snapshot.length; i++) {
      try {
        snapshot[i](payload);
      } catch (err) {
        console.error('[SC] event listener error for', evt, err);
      }
    }
  }

  /* ===== WebView2 原生双向桥接 ===== */
  let reqSeq = 0;
  const pendingCalls = new Map();
  let lastHostSig = '';
  let pointerActiveInView = false;

  const DIALOG_CMDS = new Set([
    'fan.importXml',
    'fan.exportXml',
    'flexikey.importXml',
    'flexikey.exportXml',
    'auto.pickExe'
  ]);

  function nativeCall(cmd, payload, opts = {}) {
    if (!isNative) {
      return Promise.resolve({ ok: true, dryBrowser: true, data: {} });
    }
    const id = 'req_' + (++reqSeq);
    const timeoutMs = opts.timeoutMs != null
      ? opts.timeoutMs
      : (DIALOG_CMDS.has(cmd) ? 180000 : 15000);

    return new Promise((resolve) => {
      let timer = null;
      if (timeoutMs > 0) {
        timer = setTimeout(() => {
          if (pendingCalls.has(id)) {
            pendingCalls.delete(id);
            const res = { ok: false, id, cmd, message: '请求超时', code: 'TIMEOUT', data: {} };
            if (!opts.silent) toast(res.message);
            resolve(res);
          }
        }, timeoutMs);
      }
      pendingCalls.set(id, { resolve, timer, cmd, silent: !!opts.silent });
      try {
        window.chrome.webview.postMessage(JSON.stringify({
          id,
          cmd,
          payload: payload || {}
        }));
      } catch (err) {
        if (timer) clearTimeout(timer);
        pendingCalls.delete(id);
        const res = { ok: false, id, cmd, message: err && err.message ? err.message : '通信异常', data: {} };
        if (!opts.silent) toast(res.message);
        resolve(res);
      }
    });
  }

  function isUserEditingView() {
    if (pointerActiveInView) return true;
    if (S.fan && S.fan.dragIndex >= 0) return true;
    if (S.fan && S.fan.xmlModal) return true;
    if (S.kbPage && S.kbPage.fk && (S.kbPage.fk.recording || S.kbPage.fk.modal)) return true;
    if (S.auto && S.auto.addOpen) return true;
    const ae = document.activeElement;
    if (!ae) return false;
    const view = document.getElementById('view');
    if (!view || !view.contains(ae)) return false;
    if (ae.tagName === 'TEXTAREA' || ae.tagName === 'SELECT') return true;
    if (ae.tagName === 'INPUT') return true;
    return false;
  }

  function applyNativeTelemetry(data) {
    if (!data || typeof data !== 'object') return;

    const firstPacket = !hasNativeTelemetry;
    if (data.telemetry && typeof data.telemetry === 'object') {
      const t = data.telemetry;
      hasNativeTelemetry = true;
      nativeTargets = {
        cpuT: Number(t.cpuT != null ? t.cpuT : A.cpuT),
        gpuT: Number(t.gpuT != null ? t.gpuT : A.gpuT),
        cpuW: Number(t.cpuW != null ? t.cpuW : A.cpuW),
        gpuW: Number(t.gpuW != null ? t.gpuW : A.gpuW),
        cpuF: Number(t.cpuF != null ? t.cpuF : A.cpuF),
        gpuClk: Number(t.gpuClk != null ? t.gpuClk : A.gpuClk),
        cpuRpm: Number(t.cpuRpm != null ? t.cpuRpm : A.cpuRpm),
        gpuRpm: Number(t.gpuRpm != null ? t.gpuRpm : A.gpuRpm)
      };
      liveMeta.cpuUtil = Number(t.cpuUtil || 0);
      liveMeta.gpuUtil = Number(t.gpuUtil || 0);
      liveMeta.cpuDuty = Number(t.cpuDuty || 0);
      liveMeta.gpuDuty = Number(t.gpuDuty || 0);
      liveMeta.gpuCap = t.gpuCap != null ? t.gpuCap : null;
      liveMeta.gpuOff = !!t.gpuOff;
      if (firstPacket) {
        Object.assign(A, nativeTargets);
      }
    }

    const editing = isUserEditingView();
    const sigObj = { ...data, telemetry: undefined };
    const nextSig = JSON.stringify(sigObj);
    const configChanged = nextSig !== lastHostSig;
    if (!configChanged) return;
    if (editing && !firstPacket) return;
    lastHostSig = nextSig;

    const prevMode = S.mode;
    const prevTheme = S.theme;

    if (data.mode && ORDER.includes(data.mode)) {
      S.mode = data.mode;
    }
    if (data.fanSub && typeof data.fanSub === 'object') {
      Object.assign(S.fanSub, data.fanSub);
    }
    if (data.slow && typeof data.slow === 'object') {
      Object.assign(S.slow, data.slow);
    }
    if (data.autoOffset && typeof data.autoOffset === 'object') {
      Object.assign(S.autoOffset, data.autoOffset);
    }
    if (data.curves && typeof data.curves === 'object') {
      for (const mk of ORDER) {
        if (data.curves[mk]) {
          if (Array.isArray(data.curves[mk].cpu) && data.curves[mk].cpu.length === 10) {
            S.curves[mk].cpu = data.curves[mk].cpu.map(Number);
          }
          if (Array.isArray(data.curves[mk].gpu) && data.curves[mk].gpu.length === 10) {
            S.curves[mk].gpu = data.curves[mk].gpu.map(Number);
          }
        }
      }
    }

    if (data.mux === 'mshybrid' || data.mux === 'discrete') {
      S.mux = data.mux;
    }
    S.pendingMux = data.pendingMux || null;
    if (data.refresh === 60 || data.refresh === 165) {
      S.refresh = data.refresh;
    }

    if (S.gpu || data.quietAuto60Hz !== undefined || data.ecoDisableGpu !== undefined || data.gpuProcs || data.gpuOc) {
      if (!S.gpu) {
        S.gpu = {
          quietAuto60: true,
          preQuietRefresh: S.refresh,
          turnOffDgpuInQuiet: false,
          coreOffset: 0,
          memOffset: 0,
          wakeProcs: []
        };
      }
      if (data.quietAuto60Hz !== undefined) S.gpu.quietAuto60 = !!data.quietAuto60Hz;
      if (data.ecoDisableGpu !== undefined) S.gpu.turnOffDgpuInQuiet = !!data.ecoDisableGpu;
      if (Array.isArray(data.gpuProcs)) {
        S.gpu.wakeProcs = data.gpuProcs.map((p) => ({
          id: String(p.pid),
          pid: Number(p.pid),
          name: String(p.name || 'unknown'),
          vram: Math.round(Number(p.vramMb || p.vram || 0))
        }));
      }
      if (data.gpuOc && typeof data.gpuOc === 'object') {
        if (data.gpuOc.coreMhz !== undefined) S.gpu.coreOffset = Number(data.gpuOc.coreMhz);
        if (data.gpuOc.memMhz !== undefined) S.gpu.memOffset = Number(data.gpuOc.memMhz);
      }
    }

    if (data.bat && typeof data.bat === 'object') {
      Object.assign(S.bat, data.bat);
    }

    if (data.kb && typeof data.kb === 'object') {
      if (Array.isArray(data.kb.color) && data.kb.color.length >= 3) {
        S.kb.color = data.kb.color.slice(0, 3).map(Number);
      }
      if (data.kb.brightness !== undefined) S.kb.brightness = Number(data.kb.brightness);
      if (data.kb.bootOverride !== undefined) S.kb.bootOverride = !!data.kb.bootOverride;
      if (data.kb.sleepEnabled === false) {
        if (S.kbPage && data.kb.sleep > 0) S.kbPage.lastSleep = Number(data.kb.sleep);
        S.kb.sleep = 0;
      } else if (data.kb.sleep !== undefined) {
        S.kb.sleep = Number(data.kb.sleep);
        if (S.kbPage && S.kb.sleep > 0) S.kbPage.lastSleep = S.kb.sleep;
      }
    }

    if (data.prefs && typeof data.prefs === 'object') {
      Object.assign(S.prefs, data.prefs);
    }

    if (data.displayAudio && typeof data.displayAudio === 'object' && S.kbPage) {
      const da = data.displayAudio;
      if (da.blueLight !== undefined) S.kbPage.blueLight = Number(da.blueLight);
      if (da.brightness !== undefined) S.kbPage.screenBrightness = Number(da.brightness);
      if (da.volume !== undefined) S.kbPage.volume = Number(da.volume);
      if (da.muted !== undefined) S.kbPage.muted = !!da.muted;
      if (S.kbPage.locks) {
        if (da.caps !== undefined) S.kbPage.locks.caps = !!da.caps;
        if (da.num !== undefined) S.kbPage.locks.num = !!da.num;
        if (da.scr !== undefined) S.kbPage.locks.scr = !!da.scr;
      }
    } else if (data.displayAudio && typeof data.displayAudio === 'object') {
      S._pendingDisplayAudio = data.displayAudio;
    }

    if (data.auto && typeof data.auto === 'object') {
      const ha = data.auto;
      if (!S.auto) {
        S.auto = {
          enabled: true,
          exitDelay: 15,
          addOpen: false,
          draft: { proc: '', label: '', mode: 'performance', fan: 'custom' },
          rules: [],
          power: {
            onBattery: { quietMode: true, refresh60: true, kbOff: true },
            onAC: { restoreRefresh165: true, restoreMode: true }
          },
          logs: []
        };
      }
      if (ha.enabled !== undefined) S.auto.enabled = !!ha.enabled;
      if (ha.exitDelaySec !== undefined) S.auto.exitDelay = Number(ha.exitDelaySec);
      if (Array.isArray(ha.rules)) {
        S.auto.rules = ha.rules.map((r) => ({
          id: String(r.id || ('r' + Math.random())),
          proc: String(r.exe || r.proc || ''),
          label: String(r.name || r.label || r.exe || ''),
          mode: ORDER.includes(r.mode) ? r.mode : 'performance',
          fan: String(r.fan || 'custom'),
          enabled: r.enabled !== false
        }));
      }
      if (Array.isArray(ha.logs)) {
        S.auto.logs = ha.logs.map((l) => ({
          time: String(l.time || ''),
          proc: String(l.event || l.proc || ''),
          act: String(l.result || l.act || '')
        }));
      }
      if (ha.onBattery) {
        S.auto.power.onBattery.quietMode = !!ha.onBattery.quiet;
        S.auto.power.onBattery.refresh60 = !!ha.onBattery.hz60;
        S.auto.power.onBattery.kbOff = !!ha.onBattery.kbOff;
      }
      if (ha.onAc) {
        S.auto.power.onAC.restoreRefresh165 = !!ha.onAc.hz165;
        S.auto.power.onAC.restoreMode = !!ha.onAc.restore;
      }
    }

    if (data.settings && typeof data.settings === 'object') {
      const hs = data.settings;
      if (!S.settings) {
        S.settings = { autostart: false, closeAction: 'tray', language: 'zh-CN', confirmReset: false };
      }
      if (hs.autoStart !== undefined) S.settings.autostart = !!hs.autoStart;
      if (hs.closeAction === 'exit' || hs.closeAction === 'tray') S.settings.closeAction = hs.closeAction;
      if (hs.fnKeyRunning !== undefined) liveMeta.fnKeyRunning = !!hs.fnKeyRunning;
      if (hs.theme === 'dark' || hs.theme === 'light') {
        if (hs.theme !== S.theme) {
          setTheme(hs.theme, true);
        }
      }
    }

    const fanPresets = Array.isArray(data.fanPresets)
      ? data.fanPresets
      : (data.fan && Array.isArray(data.fan.presets) ? data.fan.presets : null);
    if (fanPresets) {
      if (!S.fan) {
        S.fan = { target: 'cpu', selectedIndex: 4, hoverIndex: -1, dragIndex: -1, myPresets: [], xmlModal: null };
      }
      S.fan.myPresets = fanPresets.map((p) => ({
        id: String(p.id),
        name: String(p.name),
        user: true,
        cpu: Array.isArray(p.cpu) ? p.cpu.slice(0, 10) : DEFAULT_CURVE.slice(),
        gpu: Array.isArray(p.gpu) ? p.gpu.slice(0, 10) : DEFAULT_CURVE.slice()
      }));
    }

    const fkState = data.flexikeyState || data.flexikey;
    if (fkState && typeof fkState === 'object') {
      if (S.kbPage && S.kbPage.fk) {
        if (fkState.kbdEnabled !== undefined) S.kbPage.fk.kbdEnabled = !!fkState.kbdEnabled;
        if (fkState.mouseEnabled !== undefined) S.kbPage.fk.mouseEnabled = !!fkState.mouseEnabled;
        if (Array.isArray(fkState.profiles) && fkState.profiles.length > 0) S.kbPage.fk.profiles = fkState.profiles;
        if (fkState.activeProfileId) S.kbPage.fk.activeProfileId = fkState.activeProfileId;
        if (fkState.nextProfileNum) S.kbPage.fk.nextProfileNum = fkState.nextProfileNum;
      } else {
        S._pendingFlexiKeyState = fkState;
      }
    }

    syncShellUI();
    if (S.mode !== prevMode) emit('mode', S.mode);
    if (S.theme !== prevTheme) emit('theme', S.theme);
    emit('state', S);
  }

  if (isNative && window.chrome.webview.addEventListener) {
    window.chrome.webview.addEventListener('message', (e) => {
      let msg;
      try {
        msg = typeof e.data === 'string' ? JSON.parse(e.data) : e.data;
      } catch (err) {
        console.error('[SC] invalid host message:', err);
        return;
      }
      if (!msg || typeof msg !== 'object') return;

      if (msg.type === 'resp' && msg.id) {
        const entry = pendingCalls.get(msg.id);
        if (entry) {
          if (entry.timer) clearTimeout(entry.timer);
          pendingCalls.delete(msg.id);
          if (msg.ok === false && !entry.silent) {
            toast(msg.message || '操作未生效');
          }
          entry.resolve(msg);
        } else if (msg.ok === false) {
          toast(msg.message || '操作未生效');
        }
        return;
      }

      if (msg.type === 'telemetry' && msg.data) {
        applyNativeTelemetry(msg.data);
      }
    });
  }

  /* ===== 颜色与绘图辅助 ===== */
  let colorProbe = null;
  function getAppEl() {
    return document.getElementById('app') || document.body;
  }

  function resolveCssColor(raw) {
    if (!raw) return '#eceef2';
    const val = raw.trim();
    if (/^(#|rgb\(|rgba\()/i.test(val) && !val.includes('var(') && !val.includes('color-mix(')) {
      return val;
    }
    if (!colorProbe) {
      colorProbe = document.createElement('span');
      colorProbe.style.cssText = 'position:absolute;width:0;height:0;overflow:hidden;pointer-events:none;visibility:hidden;';
      (getAppEl() || document.documentElement).appendChild(colorProbe);
    }
    colorProbe.style.color = '';
    colorProbe.style.color = val;
    const computed = getComputedStyle(colorProbe).color;
    return computed || val;
  }

  function parseToRGBTriplet(str, fallbackHex) {
    const s = (str || '').trim();
    if (s.startsWith('#')) {
      const hex = s.slice(1);
      const full = hex.length === 3 ? hex.split('').map(c => c + c).join('') : hex.slice(0, 6);
      const n = parseInt(full, 16);
      if (!Number.isNaN(n)) return `${(n >> 16) & 255},${(n >> 8) & 255},${n & 255}`;
    }
    const srgb = s.match(/^color\(\s*srgb\s+([0-9.]+)\s+([0-9.]+)\s+([0-9.]+)/i);
    if (srgb) {
      return `${Math.round(clamp(parseFloat(srgb[1])) * 255)},${Math.round(clamp(parseFloat(srgb[2])) * 255)},${Math.round(clamp(parseFloat(srgb[3])) * 255)}`;
    }
    const rgbm = s.match(/^rgba?\(([^)]+)\)/i);
    if (rgbm) {
      const parts = rgbm[1].split(/[\s,/]+/).filter(Boolean).map(Number);
      if (parts.length >= 3 && parts.slice(0, 3).every(n => !Number.isNaN(n))) {
        return `${Math.round(parts[0])},${Math.round(parts[1])},${Math.round(parts[2])}`;
      }
    }
    const fb = (fallbackHex || '#6cc4f5').replace('#', '');
    const fn = parseInt(fb.length === 3 ? fb.split('').map(c => c + c).join('') : fb, 16);
    return `${(fn >> 16) & 255},${(fn >> 8) & 255},${fn & 255}`;
  }

  function color(varName) {
    const prop = varName.startsWith('--') ? varName : `--${varName}`;
    if (prop === '--accent') {
      return MODES[S.mode].accent;
    }
    const app = getAppEl();
    const val = getComputedStyle(app).getPropertyValue(prop).trim();
    if (!val) return MODES[S.mode].accent;
    return resolveCssColor(val);
  }

  function colorRGB(varName) {
    const c = color(varName);
    return parseToRGBTriplet(resolveCssColor(c), '#818897');
  }

  function accentRGB() {
    const app = getAppEl();
    const raw = getComputedStyle(app).getPropertyValue('--accent').trim();
    const resolved = raw ? resolveCssColor(raw) : MODES[S.mode].accent;
    return parseToRGBTriplet(resolved, MODES[S.mode].accent);
  }

  function fit(canvas) {
    const d = Math.min(2, window.devicePixelRatio || 1);
    const w = canvas.clientWidth || canvas.width || 300;
    const h = canvas.clientHeight || canvas.height || 150;
    const rw = Math.round(w * d);
    const rh = Math.round(h * d);
    if (canvas.width !== rw || canvas.height !== rh) {
      canvas.width = rw;
      canvas.height = rh;
    }
    return { ctx: canvas.getContext('2d'), w, h, d };
  }

  function el(tag, attrs, parent) {
    const e = document.createElementNS(NS, tag);
    if (attrs) {
      for (const k in attrs) {
        if (attrs[k] !== undefined && attrs[k] !== null) {
          e.setAttribute(k, attrs[k]);
        }
      }
    }
    if (parent) parent.appendChild(e);
    return e;
  }

  function esc(str) {
    return String(str == null ? '' : str)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  let toastTimer = null;
  function toast(text, ms = 2200) {
    const t = document.getElementById('sc-toast');
    if (!t) return;
    t.textContent = text;
    t.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove('show'), ms);
  }

  /* ===== 共享 UI 组件生成器 SC.ui ===== */
  function sliderPct(val, min, max) {
    const span = max - min;
    if (span <= 0) return 0;
    return clamp((Number(val) - Number(min)) / span, 0, 1) * 100;
  }

  const ui = {
    panel(opts = {}) {
      const idAttr = opts.id ? ` id="${esc(opts.id)}"` : '';
      const cls = ['sc-panel', opts.active ? 'active' : '', opts.className || ''].filter(Boolean).join(' ');
      const extra = opts.attrs ? ` ${opts.attrs}` : '';
      const hasHead = opts.title || opts.meta;
      return `<section${idAttr} class="${cls}"${extra}>` +
        (hasHead
          ? `<div class="sc-panel-head"><span class="sc-label">${esc(opts.title || '')}</span>` +
            (opts.meta ? `<span class="sc-meta mono">${esc(opts.meta)}</span>` : '') +
            `</div>`
          : '') +
        `<div class="sc-panel-body">${opts.body || ''}</div>` +
        `</section>`;
    },

    segmented(opts = {}) {
      const idAttr = opts.id ? ` id="${esc(opts.id)}"` : '';
      const attrName = opts.attr || 'data-seg';
      const cls = ['sc-seg', opts.full ? 'sc-seg--full' : '', opts.className || ''].filter(Boolean).join(' ');
      const items = opts.items || [];
      const btns = items.map((it) => {
        const active = String(it.value) === String(opts.value);
        const dis = it.disabled ? ' disabled' : '';
        const titleAttr = it.title ? ` title="${esc(it.title)}"` : '';
        const hint = it.hint != null ? `<span class="sc-seg-hint mono">${esc(it.hint)}</span>` : '';
        return `<button type="button" class="sc-seg-item${active ? ' on' : ''}" ${attrName}="${esc(it.value)}" role="tab" aria-selected="${active ? 'true' : 'false'}"${dis}${titleAttr}>` +
          `<span>${esc(it.label)}</span>${hint}</button>`;
      }).join('');
      return `<div${idAttr} class="${cls}" role="tablist">${btns}</div>`;
    },

    toggle(opts = {}) {
      const idAttr = opts.id ? ` id="${esc(opts.id)}"` : '';
      const on = !!opts.checked;
      const dis = opts.disabled ? ' disabled' : '';
      const extra = opts.attr ? ` ${opts.attr}` : '';
      const btnCls = ['sc-switch', on ? 'on' : '', !opts.label ? (opts.className || '') : ''].filter(Boolean).join(' ');
      const aria = opts.label ? ` aria-label="${esc(opts.label)}"` : '';
      const btn = `<button type="button"${idAttr} class="${btnCls}" role="switch" aria-checked="${on ? 'true' : 'false'}"${aria}${dis}${extra}><i></i></button>`;
      if (!opts.label) return btn;
      const rowCls = ['sc-switch-row', opts.className || ''].filter(Boolean).join(' ');
      return `<div class="${rowCls}">` +
        `<div class="sc-switch-info">` +
          `<div class="sc-switch-title">${esc(opts.label)}</div>` +
          (opts.desc ? `<div class="sc-switch-desc">${esc(opts.desc)}</div>` : '') +
        `</div>${btn}</div>`;
    },

    slider(opts = {}) {
      const min = opts.min != null ? Number(opts.min) : 0;
      const max = opts.max != null ? Number(opts.max) : 100;
      const step = opts.step != null ? Number(opts.step) : 1;
      const val = opts.value != null ? Number(opts.value) : min;
      const pct = sliderPct(val, min, max).toFixed(2);
      const idAttr = opts.id ? ` id="${esc(opts.id)}"` : '';
      const dis = opts.disabled ? ' disabled' : '';
      const extra = opts.attr ? ` ${opts.attr}` : '';
      const cls = ['sc-slider-wrap', opts.className || ''].filter(Boolean).join(' ');
      const valueDisplay = opts.valueText != null ? opts.valueText : `${val}${opts.unit || ''}`;
      const valIdAttr = opts.valueId ? ` id="${esc(opts.valueId)}"` : '';
      const head = (opts.label != null || opts.valueText != null || opts.unit != null)
        ? `<div class="sc-slider-head"><span class="sc-muted">${esc(opts.label || '')}</span>` +
          `<span${valIdAttr} class="mono">${esc(valueDisplay)}</span></div>`
        : '';
      return `<div class="${cls}">${head}` +
        `<input type="range"${idAttr} class="sc-slider" min="${min}" max="${max}" step="${step}" value="${val}" style="--pct:${pct}%"${dis}${extra}>` +
        `</div>`;
    },

    syncSliders(container) {
      const root = container || document;
      root.querySelectorAll('input.sc-slider').forEach((inp) => {
        const pct = sliderPct(inp.value, inp.min || 0, inp.max === '' ? 100 : inp.max);
        inp.style.setProperty('--pct', pct.toFixed(2) + '%');
      });
    },

    button(opts = {}) {
      const idAttr = opts.id ? ` id="${esc(opts.id)}"` : '';
      const dis = opts.disabled ? ' disabled' : '';
      const extra = opts.attr ? ` ${opts.attr}` : '';
      const vCls = opts.variant ? `sc-btn--${opts.variant}` : '';
      const sCls = opts.size ? `sc-btn--${opts.size}` : '';
      const cls = ['sc-btn', vCls, sCls, opts.active ? 'on' : '', opts.className || ''].filter(Boolean).join(' ');
      return `<button type="button"${idAttr} class="${cls}"${dis}${extra}>${esc(opts.label || '')}</button>`;
    },

    rows(items = []) {
      return `<div class="sc-rows">` +
        items.map((it) => {
          const valId = it.id ? ` id="${esc(it.id)}"` : '';
          const monoCls = it.mono === false ? '' : ' mono';
          return `<div class="sc-row"><span class="sc-row-key">${esc(it.key)}</span>` +
            `<b${valId} class="sc-row-val${monoCls}">${esc(it.value)}</b></div>`;
        }).join('') +
        `</div>`;
    },

    big(opts = {}) {
      const idAttr = opts.id ? ` id="${esc(opts.id)}"` : '';
      const unitId = opts.unitId ? ` id="${esc(opts.unitId)}"` : '';
      const capId = opts.capId ? ` id="${esc(opts.capId)}"` : '';
      const style = opts.right ? ' style="justify-content:flex-end"' : '';
      return `<div class="sc-big"${style}>` +
        `<span${idAttr}>${esc(opts.value != null ? opts.value : '—')}</span>` +
        (opts.unit ? `<span${unitId} class="unit">${esc(opts.unit)}</span>` : '') +
        (opts.cap != null ? `<span${capId} class="cap mono">${esc(opts.cap)}</span>` : '') +
        `</div>`;
    },

    alert(opts = {}) {
      const tone = opts.tone === 'danger' ? 'sc-alert--danger' : '';
      const cls = ['sc-alert', tone, opts.className || ''].filter(Boolean).join(' ');
      return `<div class="${cls}">${esc(opts.text || '')}</div>`;
    }
  };
  ui.switch = ui.toggle;

  /* ===== 状态切换与 Shell 同步 ===== */
  function setMode(m, fromHost = false) {
    if (!MODES[m]) return;
    if (S.mode === m) return;
    S.mode = m;
    emit('mode', m);
    if (!fromHost && isNative) {
      nativeCall('power.setMode', { mode: m });
    }
  }

  function setTheme(t, fromHost = false) {
    const next = t === 'light' ? 'light' : 'dark';
    S.theme = next;
    document.documentElement.dataset.theme = next;
    const app = document.getElementById('app');
    if (app) app.dataset.theme = next;
    emit('theme', next);
    if (!fromHost && isNative) {
      nativeCall('app.saveSettings', { theme: next });
    }
  }

  function setLoad(l) {
    const next = l === 'gaming' ? 'gaming' : 'idle';
    if (S.load === next) return;
    S.load = next;
    emit('load', next);
  }

  function syncShellUI() {
    const app = document.getElementById('app');
    if (!app) return;

    document.documentElement.dataset.theme = S.theme;
    app.dataset.theme = S.theme;
    app.dataset.mode = S.mode;

    const md = MODES[S.mode];
    const chipText = document.getElementById('sc-mode-chip');
    if (chipText && chipText.textContent !== md.chip) {
      chipText.textContent = md.chip;
    }

    document.querySelectorAll('[data-theme-pick]').forEach((btn) => {
      const on = btn.dataset.themePick === S.theme;
      btn.classList.toggle('on', on);
      btn.setAttribute('aria-selected', on ? 'true' : 'false');
    });

    document.querySelectorAll('[data-load-pick]').forEach((btn) => {
      const on = btn.dataset.loadPick === S.load;
      btn.classList.toggle('on', on);
      btn.setAttribute('aria-selected', on ? 'true' : 'false');
    });

    const stBatDot = document.getElementById('st-bat-dot');
    const stBatText = document.getElementById('st-bat-text');
    if (stBatDot) stBatDot.style.background = 'var(--accent)';
    if (stBatText && S.bat) {
      let batState;
      if (S.bat.oneTimeFull) {
        batState = '临时充满 100%';
      } else if (!S.bat.plugged) {
        batState = '电池供电';
      } else if (S.bat.charging) {
        batState = `${S.bat.start}–${S.bat.stop}% 充电中`;
      } else if (S.bat.mode === 'max') {
        batState = '最大电量 100%';
      } else {
        batState = `${S.bat.start}–${S.bat.stop}% 已停充`;
      }
      stBatText.textContent = `电池 ${S.bat.level}% · ${batState}`;
    }

    const stGpu = document.getElementById('st-gpu');
    if (stGpu) {
      stGpu.textContent = `GPU ${S.mux === 'mshybrid' ? 'MSHybrid' : '独显直连'}`;
    }

    const stHz = document.getElementById('st-hz');
    if (stHz) {
      stHz.textContent = `面板 ${S.refresh} Hz`;
    }

    const stKbDot = document.getElementById('st-kb-dot');
    const stKbText = document.getElementById('st-kb-text');
    if (S.kb) {
      const [r, g, b] = S.kb.color || [200, 0, 0];
      if (stKbDot) {
        stKbDot.style.background = S.kb.brightness > 0 ? `rgb(${r},${g},${b})` : 'var(--faint)';
      }
      if (stKbText) {
        stKbText.textContent = S.kb.brightness > 0
          ? `背光 ${kbColorName(r, g, b)} · ${S.kb.brightness} 级`
          : '背光 · 已关闭';
      }
    }
  }

  function kbColorName(r, g, b) {
    if (r >= 170 && g <= 45 && b <= 45) return '烈焰红';
    if (r >= 170 && g >= 60 && g <= 145 && b <= 45) return '琥珀橙';
    if (r >= 170 && g >= 165 && b <= 55) return '明黄';
    if (r <= 60 && g >= 160 && b <= 70) return '翡翠绿';
    if (r <= 60 && g >= 150 && b >= 150) return '冰晶青';
    if (r <= 60 && g <= 110 && b >= 160) return '深海蓝';
    if (r >= 120 && g <= 70 && b >= 150) return '霓虹紫';
    if (r >= 170 && g <= 80 && b >= 120) return '洋红';
    if (r >= 170 && g >= 170 && b >= 170) return '纯净白';
    const max = Math.max(r, g, b), min = Math.min(r, g, b);
    if (max - min < 28) return '中性白';
    if (r >= g && r >= b) return g > b + 35 ? '暖橙' : (b > g + 35 ? '玫红' : '绯红');
    if (g >= r && g >= b) return b > r + 25 ? '青绿' : '翠绿';
    return r > g + 25 ? '靛紫' : '天蓝';
  }

  /* ===== 页面注册与哈希路由 ===== */
  const pages = Object.create(null);
  let activeId = null;
  let activePage = null;

  function renderMissing(view, id) {
    view.innerHTML = ui.panel({
      title: `页面模块 · #${id}`,
      meta: '待加载',
      body: `<div class="sc-muted">当前模块 <span class="mono">#${esc(id)}</span> 尚未注册。</div>`
    });
  }

  function mountRoute(id) {
    const view = document.getElementById('view');
    if (!view) return;
    const nextId = ROUTES.includes(id) ? id : 'home';

    if (activePage && typeof activePage.unmount === 'function') {
      try {
        activePage.unmount();
      } catch (err) {
        console.error('[SC] unmount error on', activeId, err);
      }
    }

    activeId = nextId;
    activePage = pages[nextId] || null;

    document.querySelectorAll('#rail [data-nav]').forEach((btn) => {
      btn.classList.toggle('on', btn.dataset.nav === nextId);
    });

    view.innerHTML = '';
    view.className = `main page-${nextId}`;
    void view.offsetWidth;
    view.classList.add('page-enter');

    if (activePage && typeof activePage.mount === 'function') {
      try {
        activePage.mount(view);
        ui.syncSliders(view);
      } catch (err) {
        console.error('[SC] mount error on', nextId, err);
        view.innerHTML = ui.alert({ tone: 'danger', text: `页面 #${nextId} 渲染出错：${err.message}` });
      }
    } else {
      renderMissing(view, nextId);
    }

    const pageTitle = (activePage && activePage.title) ? `${activePage.title} · ` : '';
    document.title = `${pageTitle}ZLY666 · ShadowControl SH16-71`;
  }

  function registerPage(id, mod) {
    if (!id || !mod || typeof mod.mount !== 'function') return;
    pages[id] = mod;
    if (booted && activeId === id && !activePage) {
      mountRoute(id);
    }
  }

  /* ===== 主循环 ===== */
  let rafLast = 0;
  let waveAcc = 0;
  function tick(now) {
    if (!rafLast) rafLast = now;
    const dt = Math.min(0.05, Math.max(0.001, (now - rafLast) / 1000));
    rafLast = now;

    const T = targets();
    const k = 1 - Math.exp(-dt * 3.8);
    for (let i = 0; i < A_KEYS.length; i++) {
      const key = A_KEYS[i];
      A[key] += (T[key] - A[key]) * k;
    }

    waveAcc += dt;
    if (waveAcc >= 0.25) {
      waveAcc = 0;
      if (isNative && hasNativeTelemetry) {
        history.gpuW.push(Math.max(0, A.gpuW));
        history.gpuW.shift();
        history.cpuT.push(A.cpuT);
        history.cpuT.shift();
      } else {
        const jitter = S.load === 'gaming' ? 2.4 : 0.8;
        history.gpuW.push(Math.max(0, A.gpuW + (Math.random() - 0.5) * jitter));
        history.gpuW.shift();
        history.cpuT.push(A.cpuT + (Math.random() - 0.5) * 0.7);
        history.cpuT.shift();
      }
    }

    if (activePage && typeof activePage.frame === 'function') {
      try {
        activePage.frame(dt);
      } catch (err) {
        console.error('[SC] frame error on', activeId, err);
      }
    }

    requestAnimationFrame(tick);
  }

  /* ===== 初始化 ===== */
  let booted = false;
  function boot() {
    if (booted) return;
    booted = true;

    syncShellUI();

    const viewEl = document.getElementById('view');
    if (viewEl) {
      viewEl.addEventListener('pointerdown', () => { pointerActiveInView = true; });
      window.addEventListener('pointerup', () => { pointerActiveInView = false; });
      window.addEventListener('pointercancel', () => { pointerActiveInView = false; });
    }

    const titlebar = document.querySelector('.titlebar');
    if (titlebar) {
      titlebar.addEventListener('mousedown', (e) => {
        if (!isNative || e.button !== 0) return;
        if (e.target.closest('button, input, select, a, .sc-seg, .winbtns, .mode-chip')) return;
        nativeCall('window.drag', {}, { silent: true });
      });
    }

    document.addEventListener('input', (e) => {
      const target = e.target;
      if (target && target.classList && target.classList.contains('sc-slider')) {
        const pct = sliderPct(target.value, target.min || 0, target.max === '' ? 100 : target.max);
        target.style.setProperty('--pct', pct.toFixed(2) + '%');
      }
    });

    document.addEventListener('click', (e) => {
      const navBtn = e.target.closest('[data-nav]');
      if (navBtn) {
        const dest = navBtn.dataset.nav;
        if (ROUTES.includes(dest)) {
          if (parseLocation().route === dest) {
            mountRoute(dest);
          } else {
            window.location.hash = '#' + dest;
          }
        }
        return;
      }

      const themeBtn = e.target.closest('[data-theme-pick]');
      if (themeBtn) {
        setTheme(themeBtn.dataset.themePick);
        return;
      }

      const loadBtn = e.target.closest('[data-load-pick]');
      if (loadBtn) {
        setLoad(loadBtn.dataset.loadPick);
        return;
      }

      const winBtn = e.target.closest('[data-win-act]');
      if (winBtn) {
        const act = winBtn.dataset.winAct;
        if (isNative) {
          nativeCall(act === 'min' ? 'window.minimize' : 'window.close', {}, { silent: true });
        } else {
          toast('已隐藏至系统托盘');
        }
      }
    });

    window.addEventListener('hashchange', () => {
      const parsed = parseLocation();
      if (parsed.theme && (parsed.theme === 'dark' || parsed.theme === 'light') && parsed.theme !== S.theme) {
        setTheme(parsed.theme, true);
      }
      if (parsed.load && (parsed.load === 'idle' || parsed.load === 'gaming') && parsed.load !== S.load) {
        setLoad(parsed.load);
      }
      if (parsed.mode && ORDER.includes(parsed.mode) && parsed.mode !== S.mode) {
        setMode(parsed.mode, true);
      }
      mountRoute(parsed.route);
    });

    mountRoute(parseLocation().route);
    requestAnimationFrame(tick);

    if (isNative) {
      nativeCall('app.init', {}, { silent: true }).then((resp) => {
        if (resp && resp.data && (resp.data.telemetry || resp.data.mode)) {
          applyNativeTelemetry(resp.data);
        }
      });
    }
  }

  window.SC = {
    registerPage,
    S,
    A,
    MODES,
    ORDER,
    FAN_LABELS,
    CPU_MAX,
    GPU_MAX,
    TEMPS,
    DEFAULT_CURVE,
    GENTLE_CURVE,
    history,
    targets,
    liveMeta,
    isNative,
    nativeCall,
    setMode,
    setTheme,
    setLoad,
    on,
    off,
    emit,
    accentRGB,
    color,
    colorRGB,
    fit,
    el,
    clamp,
    interp,
    esc,
    toast,
    ui
  };

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot);
  } else {
    boot();
  }
})();
