/*
 * ShadowControl v4 — 键盘与偏好页（id: 'kb'）
 * 开放画布 + 1px 通栏横竖细线网格，严格适配 1120×700 单屏零滚动。
 */
(function () {
  'use strict';

  const MAX_PROFILES = 12;
  const BLOCKED_KEYS = new Set(['LWin', 'P']);
  const SLEEP_OPTIONS = [15, 30, 60, 300];

  const PRESET_COLORS = [
    { name: '烈焰红', rgb: [200, 0, 0] },
    { name: '琥珀橙', rgb: [255, 127, 0] },
    { name: '珊瑚橘', rgb: [255, 127, 90] },
    { name: '明黄',   rgb: [255, 255, 0] },
    { name: '柠绿',   rgb: [170, 255, 0] },
    { name: '草绿',   rgb: [127, 255, 0] },
    { name: '纯绿',   rgb: [0, 255, 0] },
    { name: '翠绿',   rgb: [0, 255, 127] },
    { name: '青碧',   rgb: [0, 255, 200] },
    { name: '天蓝',   rgb: [0, 127, 200] },
    { name: '深蓝',   rgb: [0, 0, 200] },
    { name: '紫罗兰', rgb: [127, 0, 200] },
    { name: '品红',   rgb: [255, 0, 200] },
    { name: '玫红',   rgb: [255, 0, 127] },
    { name: '冰白',   rgb: [200, 200, 200] }
  ];

  const FN_MAIN = [
    { id: 'Esc', label: 'Esc' },
    { id: 'F1', label: 'F1' }, { id: 'F2', label: 'F2' }, { id: 'F3', label: 'F3' }, { id: 'F4', label: 'F4' },
    { id: 'F5', label: 'F5' }, { id: 'F6', label: 'F6' }, { id: 'F7', label: 'F7' }, { id: 'F8', label: 'F8' },
    { id: 'F9', label: 'F9' }, { id: 'F10', label: 'F10' }, { id: 'F11', label: 'F11' }, { id: 'F12', label: 'F12' },
    { id: 'PrtSc', label: 'PrtSc' }, { id: 'Pause', label: 'Pause' }, { id: 'Del', label: 'Del' }
  ];
  const FN_NUM = [
    { id: 'Home', label: 'Home' },
    { id: 'PgUp', label: 'PgUp' },
    { id: 'PgDn', label: 'PgDn' },
    { id: 'End', label: 'End' }
  ];

  const GRID_KEYS = [
    { id: 'Backquote', label: '`', row: 2, c1: 1, c2: 5 },
    { id: '1', label: '1', row: 2, c1: 5, c2: 9 },
    { id: '2', label: '2', row: 2, c1: 9, c2: 13 },
    { id: '3', label: '3', row: 2, c1: 13, c2: 17 },
    { id: '4', label: '4', row: 2, c1: 17, c2: 21 },
    { id: '5', label: '5', row: 2, c1: 21, c2: 25 },
    { id: '6', label: '6', row: 2, c1: 25, c2: 29 },
    { id: '7', label: '7', row: 2, c1: 29, c2: 33 },
    { id: '8', label: '8', row: 2, c1: 33, c2: 37 },
    { id: '9', label: '9', row: 2, c1: 37, c2: 41 },
    { id: '0', label: '0', row: 2, c1: 41, c2: 45 },
    { id: 'Minus', label: '-', row: 2, c1: 45, c2: 49 },
    { id: 'Equal', label: '=', row: 2, c1: 49, c2: 53 },
    { id: 'Back', label: 'Back', row: 2, c1: 53, c2: 61 },
    { id: 'NumLock', label: 'Num', row: 2, c1: 63, c2: 67 },
    { id: 'NDiv', label: '/', row: 2, c1: 67, c2: 71 },
    { id: 'NMul', label: '*', row: 2, c1: 71, c2: 75 },
    { id: 'NSub', label: '-', row: 2, c1: 75, c2: 79 },

    { id: 'Tab', label: 'Tab', row: 3, c1: 1, c2: 7 },
    { id: 'Q', label: 'Q', row: 3, c1: 7, c2: 11 },
    { id: 'W', label: 'W', row: 3, c1: 11, c2: 15 },
    { id: 'E', label: 'E', row: 3, c1: 15, c2: 19 },
    { id: 'R', label: 'R', row: 3, c1: 19, c2: 23 },
    { id: 'T', label: 'T', row: 3, c1: 23, c2: 27 },
    { id: 'Y', label: 'Y', row: 3, c1: 27, c2: 31 },
    { id: 'U', label: 'U', row: 3, c1: 31, c2: 35 },
    { id: 'I', label: 'I', row: 3, c1: 35, c2: 39 },
    { id: 'O', label: 'O', row: 3, c1: 39, c2: 43 },
    { id: 'P', label: 'P', row: 3, c1: 43, c2: 47 },
    { id: 'LBracket', label: '[', row: 3, c1: 47, c2: 51 },
    { id: 'RBracket', label: ']', row: 3, c1: 51, c2: 55 },
    { id: 'Backslash', label: '\\', row: 3, c1: 55, c2: 61 },
    { id: 'N7', label: '7', row: 3, c1: 63, c2: 67 },
    { id: 'N8', label: '8', row: 3, c1: 67, c2: 71 },
    { id: 'N9', label: '9', row: 3, c1: 71, c2: 75 },
    { id: 'NAdd', label: '+', row: 3, r2: 5, c1: 75, c2: 79, tall: true },

    { id: 'Caps', label: 'Caps', row: 4, c1: 1, c2: 8 },
    { id: 'A', label: 'A', row: 4, c1: 8, c2: 12 },
    { id: 'S', label: 'S', row: 4, c1: 12, c2: 16 },
    { id: 'D', label: 'D', row: 4, c1: 16, c2: 20 },
    { id: 'F', label: 'F', row: 4, c1: 20, c2: 24 },
    { id: 'G', label: 'G', row: 4, c1: 24, c2: 28 },
    { id: 'H', label: 'H', row: 4, c1: 28, c2: 32 },
    { id: 'J', label: 'J', row: 4, c1: 32, c2: 36 },
    { id: 'K', label: 'K', row: 4, c1: 36, c2: 40 },
    { id: 'L', label: 'L', row: 4, c1: 40, c2: 44 },
    { id: 'Semicolon', label: ';', row: 4, c1: 44, c2: 48 },
    { id: 'Quote', label: "'", row: 4, c1: 48, c2: 52 },
    { id: 'Enter', label: 'Enter', row: 4, c1: 52, c2: 61 },
    { id: 'N4', label: '4', row: 4, c1: 63, c2: 67 },
    { id: 'N5', label: '5', row: 4, c1: 67, c2: 71 },
    { id: 'N6', label: '6', row: 4, c1: 71, c2: 75 },

    { id: 'LShift', label: 'Shift', row: 5, c1: 1, c2: 8 },
    { id: 'Z', label: 'Z', row: 5, c1: 8, c2: 12 },
    { id: 'X', label: 'X', row: 5, c1: 12, c2: 16 },
    { id: 'C', label: 'C', row: 5, c1: 16, c2: 20 },
    { id: 'V', label: 'V', row: 5, c1: 20, c2: 24 },
    { id: 'B', label: 'B', row: 5, c1: 24, c2: 28 },
    { id: 'N', label: 'N', row: 5, c1: 28, c2: 32 },
    { id: 'M', label: 'M', row: 5, c1: 32, c2: 36 },
    { id: 'Comma', label: ',', row: 5, c1: 36, c2: 40 },
    { id: 'Period', label: '.', row: 5, c1: 40, c2: 44 },
    { id: 'Slash', label: '/', row: 5, c1: 44, c2: 48 },
    { id: 'RShift', label: 'Shift', row: 5, c1: 48, c2: 53 },
    { id: 'Up', label: '↑', row: 5, c1: 53, c2: 57 },
    { id: 'N1', label: '1', row: 5, c1: 63, c2: 67 },
    { id: 'N2', label: '2', row: 5, c1: 67, c2: 71 },
    { id: 'N3', label: '3', row: 5, c1: 71, c2: 75 },
    { id: 'NEnter', label: 'Ent', row: 5, r2: 7, c1: 75, c2: 79, tall: true },

    { id: 'LCtrl', label: 'Ctrl', row: 6, c1: 1, c2: 6 },
    { id: 'Fn', label: 'Fn', row: 6, c1: 6, c2: 10 },
    { id: 'LWin', label: 'Win', row: 6, c1: 10, c2: 14 },
    { id: 'LAlt', label: 'Alt', row: 6, c1: 14, c2: 19 },
    { id: 'Space', label: 'Space', row: 6, c1: 19, c2: 41 },
    { id: 'RAlt', label: 'Alt', row: 6, c1: 41, c2: 45 },
    { id: 'RCtrl', label: 'Ctrl', row: 6, c1: 45, c2: 49 },
    { id: 'Left', label: '←', row: 6, c1: 49, c2: 53 },
    { id: 'Down', label: '↓', row: 6, c1: 53, c2: 57 },
    { id: 'Right', label: '→', row: 6, c1: 57, c2: 61 },
    { id: 'N0', label: '0', row: 6, c1: 63, c2: 71 },
    { id: 'NDot', label: '.', row: 6, c1: 71, c2: 75 }
  ];

  const ALL_KEYS = [...FN_MAIN, ...FN_NUM, ...GRID_KEYS];
  const KEY_LABEL = Object.fromEntries(ALL_KEYS.map((k) => [k.id, k.label]));

  const MOUSE_BUTTONS = [
    { id: 'Left', name: '左键' },
    { id: 'Right', name: '右键' },
    { id: 'Mid', name: '中键' },
    { id: 'Backward', name: '后退' },
    { id: 'Forward', name: '前进' }
  ];

  const QUICK_STEP_KEYS = ['Ctrl', 'Shift', 'Alt', 'Tab', 'Enter', 'Space', 'Esc', 'C', 'V', 'F5'];

  const CODE_TO_KEY_ID = {
    Escape: 'Esc', Backquote: 'Backquote', Minus: 'Minus', Equal: 'Equal', Backspace: 'Back',
    Tab: 'Tab', BracketLeft: 'LBracket', BracketRight: 'RBracket', Backslash: 'Backslash',
    CapsLock: 'Caps', Semicolon: 'Semicolon', Quote: 'Quote', Enter: 'Enter',
    ShiftLeft: 'LShift', ShiftRight: 'RShift', Comma: 'Comma', Period: 'Period', Slash: 'Slash',
    ControlLeft: 'LCtrl', ControlRight: 'RCtrl', MetaLeft: 'LWin', MetaRight: 'LWin',
    AltLeft: 'LAlt', AltRight: 'RAlt', Space: 'Space',
    ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right',
    PrintScreen: 'PrtSc', Pause: 'Pause', Delete: 'Del', Home: 'Home', End: 'End',
    PageUp: 'PgUp', PageDown: 'PgDn', NumLock: 'NumLock',
    NumpadDivide: 'NDiv', NumpadMultiply: 'NMul', NumpadSubtract: 'NSub',
    NumpadAdd: 'NAdd', NumpadEnter: 'NEnter', NumpadDecimal: 'NDot',
    Numpad0: 'N0', Numpad1: 'N1', Numpad2: 'N2', Numpad3: 'N3', Numpad4: 'N4',
    Numpad5: 'N5', Numpad6: 'N6', Numpad7: 'N7', Numpad8: 'N8', Numpad9: 'N9'
  };

  function to7Bit(v) {
    return SC.clamp(Math.floor(Number(v) / 2), 0, 127);
  }

  function from7Bit(v) {
    const n = SC.clamp(Math.round(Number(v)), 0, 127);
    return n >= 127 ? 255 : n * 2;
  }

  function sameColor(a, b) {
    return a[0] === b[0] && a[1] === b[1] && a[2] === b[2];
  }

  function formatDuration(sec) {
    const s = Math.max(0, Math.floor(sec));
    const hh = String(Math.floor(s / 3600)).padStart(2, '0');
    const mm = String(Math.floor((s % 3600) / 60)).padStart(2, '0');
    const ss = String(s % 60).padStart(2, '0');
    return `${hh}:${mm}:${ss}`;
  }

  function cloneBinding(b) {
    if (!b) return null;
    if (b.type === 'key') {
      return {
        type: 'key',
        useDelay: !!b.useDelay,
        steps: (b.steps || []).map((st) => ({ ...st }))
      };
    }
    if (b.type === 'text') return { type: 'text', text: String(b.text || '') };
    return { type: 'disable' };
  }

  function describeBinding(b) {
    if (!b) return '未绑定';
    if (b.type === 'disable') return '已禁用';
    if (b.type === 'text') {
      const t = (b.text || '').replace(/\s+/g, ' ').trim();
      return t.length > 20 ? t.slice(0, 20) + '…' : t;
    }
    return (b.steps || []).map((s) => s.key).join(' + ') || '空组合';
  }

  function bindingTag(b) {
    if (!b) return '未绑';
    if (b.type === 'disable') return '禁用';
    if (b.type === 'text') return '文本';
    return '组合';
  }

  function ensureState() {
    if (SC.S.kbPage) {
      absorbPendingNative(SC.S.kbPage);
      return SC.S.kbPage;
    }
    SC.S.kbPage = {
      tab: 'backlight',
      lastHash: '',
      lastSleep: SC.S.kb.sleep > 0 ? SC.S.kb.sleep : 30,
      locks: { caps: false, num: true, scr: false },
      blueLight: 0,
      screenBrightness: 80,
      volume: 65,
      muted: false,
      fk: {
        sub: 'kbd',
        kbdEnabled: true,
        mouseEnabled: true,
        activeProfileId: 'p1',
        nextProfileNum: 4,
        profiles: [
          {
            id: 'p1',
            name: '默认方案',
            keys: {
              F1: {
                type: 'key',
                useDelay: true,
                steps: [
                  { key: 'Ctrl', action: 'down', delay: 0 },
                  { key: 'Shift', action: 'down', delay: 15 },
                  { key: 'Esc', action: 'down', delay: 20 }
                ]
              },
              Caps: { type: 'disable' }
            },
            mouse: {
              Backward: {
                type: 'key',
                useDelay: false,
                steps: [
                  { key: 'Alt', action: 'down', delay: 0 },
                  { key: '←', action: 'down', delay: 0 }
                ]
              }
            }
          },
          {
            id: 'p2',
            name: 'FPS 竞技',
            keys: {
              F2: { type: 'text', text: 'ggwp' },
              F3: {
                type: 'key',
                useDelay: true,
                steps: [
                  { key: 'Ctrl', action: 'down', delay: 0 },
                  { key: 'R', action: 'down', delay: 25 }
                ]
              }
            },
            mouse: {
              Forward: {
                type: 'key',
                useDelay: false,
                steps: [{ key: 'R', action: 'down', delay: 0 }]
              }
            }
          },
          {
            id: 'p3',
            name: '开发快捷',
            keys: {
              F4: { type: 'text', text: 'git status' },
              Pause: { type: 'disable' }
            },
            mouse: {}
          }
        ],
        selectedKey: 'F1',
        selectedMouse: 'Backward',
        editorType: 'key',
        draftSteps: [
          { key: 'Ctrl', action: 'down', delay: 0 },
          { key: 'Shift', action: 'down', delay: 15 },
          { key: 'Esc', action: 'down', delay: 20 }
        ],
        draftUseDelay: true,
        draftText: '',
        recording: false,
        modal: null, // null | 'rename' | 'export' | 'import'
        xmlText: '',
        stats: {
          running: true,
          elapsed: 746,
          selectedStatKey: 'W',
          counts: {
            W: 312, A: 245, S: 218, D: 264, Space: 186, Back: 118,
            LShift: 142, LCtrl: 108, Enter: 94, E: 89, R: 76, F: 64,
            C: 52, Tab: 47, Esc: 38, '1': 41, '2': 35, F1: 24
          }
        }
      }
    };
    absorbPendingNative(SC.S.kbPage);
    return SC.S.kbPage;
  }

  function absorbPendingNative(st) {
    if (SC.S._pendingDisplayAudio) {
      const da = SC.S._pendingDisplayAudio;
      delete SC.S._pendingDisplayAudio;
      if (da.blueLight !== undefined) st.blueLight = Number(da.blueLight);
      if (da.brightness !== undefined) st.screenBrightness = Number(da.brightness);
      if (da.volume !== undefined) st.volume = Number(da.volume);
      if (da.muted !== undefined) st.muted = !!da.muted;
      if (st.locks) {
        if (da.caps !== undefined) st.locks.caps = !!da.caps;
        if (da.num !== undefined) st.locks.num = !!da.num;
        if (da.scr !== undefined) st.locks.scr = !!da.scr;
      }
    }
    if (SC.S._pendingFlexiKeyState) {
      const fk = SC.S._pendingFlexiKeyState;
      delete SC.S._pendingFlexiKeyState;
      if (fk.kbdEnabled !== undefined) st.fk.kbdEnabled = !!fk.kbdEnabled;
      if (fk.mouseEnabled !== undefined) st.fk.mouseEnabled = !!fk.mouseEnabled;
      if (Array.isArray(fk.profiles) && fk.profiles.length > 0) st.fk.profiles = fk.profiles;
      if (fk.activeProfileId) st.fk.activeProfileId = fk.activeProfileId;
      if (fk.nextProfileNum) st.fk.nextProfileNum = fk.nextProfileNum;
      syncDraftFromTarget(st);
    }
  }

  let rgbTimer = null;
  let sliderTimers = Object.create(null);

  function pushBacklight(st) {
    const kb = SC.S.kb;
    const sleepOn = kb.sleep > 0;
    return SC.nativeCall('kb.setBacklight', {
      color: (kb.color || [200, 0, 0]).slice(0, 3),
      brightness: Number(kb.brightness),
      sleep: sleepOn ? Number(kb.sleep) : Number(st.lastSleep || 30),
      sleepEnabled: sleepOn,
      bootOverride: !!kb.bootOverride
    });
  }

  function pushFlexiKey(st) {
    return SC.nativeCall('flexikey.saveState', {
      state: {
        kbdEnabled: !!st.fk.kbdEnabled,
        mouseEnabled: !!st.fk.mouseEnabled,
        activeProfileId: st.fk.activeProfileId,
        nextProfileNum: st.fk.nextProfileNum,
        profiles: st.fk.profiles
      }
    });
  }

  function pushMediaSliderDebounced(key, payload) {
    clearTimeout(sliderTimers[key]);
    sliderTimers[key] = setTimeout(() => {
      SC.nativeCall('prefs.setSlider', payload);
    }, 65);
  }

  function getActiveProfile(st) {
    const list = st.fk.profiles;
    let p = list.find((item) => item.id === st.fk.activeProfileId);
    if (!p && list.length > 0) {
      p = list[0];
      st.fk.activeProfileId = p.id;
    }
    return p;
  }

  function syncDraftFromTarget(st) {
    const prof = getActiveProfile(st);
    const isMouse = st.fk.sub === 'mouse';
    const targetId = isMouse ? st.fk.selectedMouse : st.fk.selectedKey;
    const map = isMouse ? prof.mouse : prof.keys;
    const b = map[targetId];
    st.fk.recording = false;
    if (!b) {
      st.fk.editorType = 'key';
      st.fk.draftUseDelay = true;
      st.fk.draftSteps = [];
      st.fk.draftText = '';
    } else if (b.type === 'key') {
      st.fk.editorType = 'key';
      st.fk.draftUseDelay = !!b.useDelay;
      st.fk.draftSteps = (b.steps || []).map((s) => ({ ...s }));
      st.fk.draftText = '';
    } else if (b.type === 'text') {
      st.fk.editorType = 'text';
      st.fk.draftText = b.text || '';
      st.fk.draftSteps = [];
      st.fk.draftUseDelay = true;
    } else {
      st.fk.editorType = 'disable';
      st.fk.draftSteps = [];
      st.fk.draftText = '';
      st.fk.draftUseDelay = true;
    }
  }

  function parseUrlParams(st) {
    const rawHash = (window.location.hash || '').replace(/^#/, '');
    if (st.lastHash === rawHash + window.location.search) return;
    st.lastHash = rawHash + window.location.search;
    const qIdx = rawHash.indexOf('?');
    const hashParams = qIdx >= 0 ? new URLSearchParams(rawHash.slice(qIdx + 1)) : null;
    const searchParams = new URLSearchParams(window.location.search);
    const tab = (hashParams && hashParams.get('tab')) || searchParams.get('tab');
    const sub = (hashParams && hashParams.get('sub')) || searchParams.get('sub');
    if (tab === 'backlight' || tab === 'prefs' || tab === 'flexikey') {
      st.tab = tab;
    }
    if (sub === 'kbd' || sub === 'mouse' || sub === 'stats') {
      st.fk.sub = sub;
      syncDraftFromTarget(st);
    }
  }

  function buildKeyboardHtml(opts) {
    const {
      mode,
      selectedKey,
      bindings,
      heatCounts,
      heatMax,
      winLock,
      winFnSwap
    } = opts;

    const renderCap = (k, extraSlotCls) => {
      let label = k.label;
      if (winFnSwap) {
        if (k.id === 'Fn') label = 'Win';
        else if (k.id === 'LWin') label = 'Fn';
      }

      const cls = ['kb-cap'];
      let attr = '';
      let style = '';
      let subHtml = '';
      let title = k.label;

      if (mode === 'backlight') {
        if (k.id === 'LWin' && winLock) {
          cls.push('is-locked-win');
          title = 'Win 键已锁';
        }
      } else if (mode === 'flexi') {
        cls.push('kb-cap--interactive');
        const blocked = BLOCKED_KEYS.has(k.id);
        const bound = !!(bindings && bindings[k.id]);
        if (blocked) {
          cls.push('is-blocked');
          title = `${k.label} 不可绑定`;
        } else {
          if (selectedKey === k.id) cls.push('is-selected');
          if (bound) {
            cls.push('is-bound');
            title = `${k.label} · ${describeBinding(bindings[k.id])}`;
          }
        }
        attr = ` data-kb-key="${SC.esc(k.id)}"`;
      } else if (mode === 'heat') {
        cls.push('kb-cap--heat');
        const cnt = (heatCounts && heatCounts[k.id]) || 0;
        const ratio = heatMax > 0 ? SC.clamp(cnt / heatMax, 0, 1) : 0;
        style = ` style="--heat:${ratio.toFixed(3)}"`;
        if (ratio >= 0.55) attr += ' data-hot="1"';
        if (selectedKey === k.id) cls.push('is-selected');
        attr += ` data-heat-key="${SC.esc(k.id)}"`;
        const cntText = cnt >= 1000 ? `${(cnt / 1000).toFixed(1)}k` : String(cnt);
        subHtml = `<span class="kb-cap-count mono">${cntText}</span>`;
      }

      const tag = mode === 'backlight' ? 'div' : 'button';
      const typeAttr = tag === 'button' ? ' type="button"' : '';
      const slotGridStyle = k.c1
        ? ` style="grid-column:${k.c1}/${k.c2};grid-row:${k.row}${k.r2 ? '/' + k.r2 : ''};"`
        : '';
      const slotCls = ['kb-slot', extraSlotCls || '', k.tall ? 'kb-slot--tall' : ''].filter(Boolean).join(' ');
      return `<div class="${slotCls}"${slotGridStyle}>` +
        `<${tag}${typeAttr} class="${cls.join(' ')}"${attr}${style} title="${SC.esc(title)}">` +
        `<span class="kb-cap-label">${SC.esc(label)}</span>${subHtml}` +
        `</${tag}></div>`;
    };

    const fnMainHtml = FN_MAIN.map((k) => renderCap(k, 'kb-slot--fn')).join('');
    const fnNumHtml = FN_NUM.map((k) => renderCap(k, 'kb-slot--fn')).join('');
    const gridHtml = GRID_KEYS.map((k) => renderCap(k, '')).join('');

    return `<div class="kb-grid">` +
      `<div class="kb-fn-group" style="grid-column:1/61;grid-row:1">${fnMainHtml}</div>` +
      `<div class="kb-fn-num" style="grid-column:63/79;grid-row:1">${fnNumHtml}</div>` +
      gridHtml +
      `</div>`;
  }

  function renderBacklight(st) {
    const kb = SC.S.kb;
    const [r, g, b] = kb.color || [200, 0, 0];
    const r7 = to7Bit(r), g7 = to7Bit(g), b7 = to7Bit(b);
    const bri = SC.clamp(Math.round(kb.brightness), 0, 4);
    const lvl = (bri / 4).toFixed(2);

    const presetsHtml = PRESET_COLORS.map((p, idx) => {
      const on = sameColor(p.rgb, [r, g, b]);
      return `<button type="button" class="kb-preset-btn${on ? ' on' : ''}" data-kb-preset="${idx}" ` +
        `style="background:rgb(${p.rgb[0]},${p.rgb[1]},${p.rgb[2]})" title="${SC.esc(p.name)}" aria-label="${SC.esc(p.name)}"></button>`;
    }).join('');

    const briItems = [
      { value: '0', label: '关' },
      { value: '1', label: '1' },
      { value: '2', label: '2' },
      { value: '3', label: '3' },
      { value: '4', label: '4' }
    ];

    const sleepOn = kb.sleep > 0;
    const sleepItems = SLEEP_OPTIONS.map((sec) => ({
      value: String(sec),
      label: `${sec}s`,
      disabled: !sleepOn
    }));

    return `
      <section>
        <div class="kb-stage-head">
          <span class="sc-label">16 寸键盘背光</span>
          <span class="sc-meta">单区静态背光 · 无呼吸与分区</span>
        </div>
        <div class="kb-tray" id="kb-preview-deck" style="--kb-r:${r};--kb-g:${g};--kb-b:${b};--kb-lvl:${lvl}">
          ${buildKeyboardHtml({
            mode: 'backlight',
            winLock: SC.S.prefs.winLock,
            winFnSwap: SC.S.prefs.winFnSwap
          })}
        </div>
      </section>
      <section class="kb-deck">
        <div>
          <div class="kb-col-head">
            <span class="sc-label">色彩</span>
            ${SC.ui.button({ label: '默认红', size: 'sm', attr: 'data-kb-reset-color="1"' })}
          </div>
          <div class="kb-presets-grid">${presetsHtml}</div>
          <div class="kb-rgb-sliders">
            ${SC.ui.slider({ id: 'kb-sl-r', min: 0, max: 127, step: 1, value: r7, label: 'R', valueId: 'kb-val-r', valueText: String(r7), attr: 'data-rgb-ch="0"' })}
            ${SC.ui.slider({ id: 'kb-sl-g', min: 0, max: 127, step: 1, value: g7, label: 'G', valueId: 'kb-val-g', valueText: String(g7), attr: 'data-rgb-ch="1"' })}
            ${SC.ui.slider({ id: 'kb-sl-b', min: 0, max: 127, step: 1, value: b7, label: 'B', valueId: 'kb-val-b', valueText: String(b7), attr: 'data-rgb-ch="2"' })}
          </div>
        </div>
        <div class="kb-deck-sep"></div>
        <div>
          <div class="kb-col-head">
            <span class="sc-label">亮度与休眠</span>
            <span class="sc-meta mono">${bri === 0 ? '已关闭' : `亮度 ${bri} 级`}</span>
          </div>
          <div class="kb-bright-block">
            ${SC.ui.segmented({ full: true, items: briItems, value: String(bri), attr: 'data-kb-bri' })}
          </div>
          <div class="kb-line-row">
            <span style="font-size:13px;">无操作休眠</span>
            <div class="kb-sleep-inline">
              ${SC.ui.segmented({
                items: sleepItems,
                value: String(sleepOn ? kb.sleep : st.lastSleep),
                attr: 'data-kb-sleep-sec'
              })}
              ${SC.ui.toggle({ checked: sleepOn, attr: 'data-kb-sleep-tgl="1"' })}
            </div>
          </div>
          <div class="kb-line-row">
            <span style="font-size:13px;">跳过开机闪烁</span>
            ${SC.ui.toggle({ checked: !!kb.bootOverride, attr: 'data-kb-boot="1"' })}
          </div>
        </div>
      </section>
    `;
  }

  function renderPrefs(st) {
    const p = SC.S.prefs;
    const enabledCount = [p.winLock, p.winFnSwap, p.fnLock, p.touchpad, p.camera, p.airplane].filter(Boolean).length;

    const lockItems = [
      { key: 'caps', label: 'CAPS' },
      { key: 'num', label: 'NUM' },
      { key: 'scr', label: 'SCR' }
    ];
    const locksHtml = `<div class="kb-locks-row">` + lockItems.map((it) => {
      const on = !!st.locks[it.key];
      return `<button type="button" class="kb-lock-btn${on ? ' on' : ''}" data-lock-key="${it.key}">` +
        `<i class="sc-dot" style="background:${on ? 'var(--accent)' : 'var(--faint)'}"></i>` +
        `<span class="mono">${it.label}</span>` +
        `<span class="mono">${on ? 'ON' : 'OFF'}</span>` +
        `</button>`;
    }).join('') + `</div>`;

    const switchesHtml = `<div class="sc-rows kb-prefs-rows">` +
      SC.ui.toggle({ label: 'Win 键锁', checked: !!p.winLock, attr: 'data-pref-key="winLock"' }) +
      SC.ui.toggle({ label: 'Win-Fn 交换', checked: !!p.winFnSwap, attr: 'data-pref-key="winFnSwap"' }) +
      SC.ui.toggle({ label: 'Fn 键锁', checked: !!p.fnLock, attr: 'data-pref-key="fnLock"' }) +
      SC.ui.toggle({ label: '触控板', checked: !!p.touchpad, attr: 'data-pref-key="touchpad"' }) +
      SC.ui.toggle({ label: '摄像头供电', checked: !!p.camera, attr: 'data-pref-key="camera"' }) +
      SC.ui.toggle({ label: '飞行模式', checked: !!p.airplane, attr: 'data-pref-key="airplane"' }) +
      `</div>`;

    const bl = st.blueLight;
    const mediaHtml = `
      <div>
        <div class="kb-media-item">
          ${SC.ui.slider({
            id: 'kb-sl-bluelight',
            min: 0,
            max: 10,
            step: 1,
            value: bl,
            label: '蓝光滤镜',
            valueId: 'kb-val-bluelight',
            valueText: bl === 0 ? '关' : `${bl} / 10`
          })}
        </div>
        <div class="kb-media-item">
          ${SC.ui.slider({
            id: 'kb-sl-screen',
            min: 0,
            max: 100,
            step: 1,
            value: st.screenBrightness,
            label: '屏幕亮度',
            valueId: 'kb-val-screen',
            valueText: `${st.screenBrightness}%`
          })}
        </div>
        <div class="kb-media-item">
          <div class="kb-vol-head">
            <span class="sc-muted">系统音量</span>
            <div style="display:flex;align-items:center;gap:10px;">
              <span class="mono" id="kb-val-vol">${st.muted ? '已静音' : `${st.volume}%`}</span>
              ${SC.ui.button({
                label: st.muted ? '取消静音' : '静音',
                size: 'sm',
                variant: st.muted ? 'danger' : '',
                active: st.muted,
                attr: 'data-kb-mute="1"'
              })}
            </div>
          </div>
          ${SC.ui.slider({
            id: 'kb-sl-vol',
            min: 0,
            max: 100,
            step: 1,
            value: st.volume
          })}
        </div>
      </div>
    `;

    return `
      <section class="kb-prefs-hero">
        <div>
          <div class="sc-label" style="margin-bottom:6px;">硬件偏好</div>
          ${SC.ui.big({ value: enabledCount, cap: '/ 6 项开启' })}
        </div>
        ${locksHtml}
      </section>
      <section class="kb-deck kb-deck--even">
        <div>
          <div class="kb-col-head">
            <span class="sc-label">按键与外设</span>
            <span class="sc-meta">即时生效</span>
          </div>
          ${switchesHtml}
        </div>
        <div class="kb-deck-sep"></div>
        <div>
          <div class="kb-col-head">
            <span class="sc-label">显示与音量</span>
          </div>
          ${mediaHtml}
        </div>
      </section>
    `;
  }

  function renderMacroEditor(st, prof, isMouse) {
    const fk = st.fk;
    const targetId = isMouse ? fk.selectedMouse : fk.selectedKey;
    const map = isMouse ? prof.mouse : prof.keys;
    const existing = map[targetId];
    const targetLabel = isMouse
      ? (MOUSE_BUTTONS.find((m) => m.id === targetId)?.name || targetId)
      : (KEY_LABEL[targetId] || targetId);

    const typeSeg = SC.ui.segmented({
      full: true,
      className: 'kb-action-seg',
      items: [
        { value: 'key', label: 'Express Key' },
        { value: 'text', label: 'Express Text' },
        { value: 'disable', label: '禁用按键' }
      ],
      value: fk.editorType,
      attr: 'data-fk-type'
    });

    let actionArea = '';
    if (fk.editorType === 'key') {
      const stepsHtml = fk.draftSteps.length
        ? fk.draftSteps.map((s, idx) => `
          <span class="kb-step-tag mono">
            <b>${SC.esc(s.key)}</b>
            ${fk.draftUseDelay
              ? `<input type="number" class="sc-input kb-delay-input mono" min="0" max="5000" step="5" value="${Number(s.delay || 0)}" data-step-delay="${idx}"><span>ms</span>`
              : ''}
            <button type="button" class="sc-muted" data-step-del="${idx}" title="移除">×</button>
          </span>
        `).join('')
        : `<span class="sc-muted">暂无步骤，请录制或点选右侧按键</span>`;

      actionArea = `
        <div class="kb-fk-group" style="justify-content:space-between;">
          <div class="kb-fk-group">
            ${SC.ui.button({
              label: fk.recording ? '停止录制' : '录制组合键',
              size: 'sm',
              variant: fk.recording ? 'primary' : 'accent',
              attr: 'data-fk-record="1"'
            })}
            ${SC.ui.button({ label: '清空', size: 'sm', attr: 'data-fk-clear-steps="1"', disabled: fk.draftSteps.length === 0 })}
            <span class="kb-fk-tgl">
              <span>延迟</span>
              ${SC.ui.toggle({ checked: !!fk.draftUseDelay, attr: 'data-fk-delay-tgl="1"' })}
            </span>
          </div>
          <div class="kb-fk-group">
            ${QUICK_STEP_KEYS.map((k) => SC.ui.button({ label: k, size: 'sm', attr: `data-fk-add-step="${SC.esc(k)}"` })).join('')}
          </div>
        </div>
        <div class="kb-step-inline">${stepsHtml}</div>
      `;
    } else if (fk.editorType === 'text') {
      actionArea = `
        <textarea class="kb-textarea mono" id="kb-fk-text" maxlength="255" placeholder="输入快捷输出文本（最多 255 字符）">${SC.esc(fk.draftText)}</textarea>
      `;
    } else {
      actionArea = `
        <div class="sc-muted" style="padding:12px 0;">按下 <b>${SC.esc(targetLabel)}</b> 时自动屏蔽</div>
      `;
    }

    const entries = Object.entries(map);
    const listHtml = entries.length
      ? `<div class="kb-bind-scroll">` + entries.map(([id, b]) => {
          const name = isMouse ? (MOUSE_BUTTONS.find((m) => m.id === id)?.name || id) : (KEY_LABEL[id] || id);
          return `<div class="kb-bind-row">` +
            `<button type="button" class="kb-bind-link" data-fk-jump="${SC.esc(id)}">` +
              `<b class="mono">${SC.esc(name)}</b>` +
              `<span class="sc-badge sc-badge--accent">${bindingTag(b)}</span>` +
              `<span class="kb-bind-desc">${SC.esc(describeBinding(b))}</span>` +
            `</button>` +
            SC.ui.button({ label: '×', size: 'sm', variant: 'danger', attr: `data-fk-remove="${SC.esc(id)}"` }) +
          `</div>`;
        }).join('') + `</div>`
      : `<div class="sc-muted">当前方案暂无绑定</div>`;

    return `
      <section class="kb-deck kb-deck--fk">
        <div class="kb-editor-stack">
          <div class="kb-col-head" style="margin-bottom:0;">
            <span class="sc-label">动作绑定 · ${SC.esc(targetLabel)}</span>
            <span class="sc-meta">${SC.esc(describeBinding(existing))}</span>
          </div>
          ${typeSeg}
          ${actionArea}
          <div class="kb-fk-group" style="justify-content:flex-end;">
            ${SC.ui.button({ label: '清除', size: 'sm', variant: 'danger', disabled: !existing, attr: 'data-fk-unbind="1"' })}
            ${SC.ui.button({ label: '保存', size: 'sm', variant: 'primary', attr: 'data-fk-save="1"' })}
          </div>
        </div>
        <div class="kb-deck-sep"></div>
        <div>
          <div class="kb-col-head" style="margin-bottom:6px;">
            <span class="sc-label">已绑定（${entries.length}）</span>
            <span class="sc-meta">${SC.esc(prof.name)}</span>
          </div>
          ${listHtml}
        </div>
      </section>
    `;
  }

  function buildXmlForProfile(st, prof) {
    const kNodes = Object.entries(prof.keys).map(([id, b]) => {
      if (b.type === 'disable') return `    <Key code="${SC.esc(id)}" action="Disable" />`;
      if (b.type === 'text') return `    <Key code="${SC.esc(id)}" action="ExpressText">${SC.esc(b.text || '')}</Key>`;
      const steps = (b.steps || []).map((s) => `      <Step key="${SC.esc(s.key)}" state="${SC.esc(s.action || 'down')}" delayMs="${Number(s.delay || 0)}" />`).join('\n');
      return `    <Key code="${SC.esc(id)}" action="ExpressKey" delayEnabled="${b.useDelay ? 'true' : 'false'}">\n${steps}\n    </Key>`;
    }).join('\n');

    const mNodes = Object.entries(prof.mouse).map(([id, b]) => {
      if (b.type === 'disable') return `    <MouseButton id="${SC.esc(id)}" action="Disable" />`;
      if (b.type === 'text') return `    <MouseButton id="${SC.esc(id)}" action="ExpressText">${SC.esc(b.text || '')}</MouseButton>`;
      const steps = (b.steps || []).map((s) => `      <Step key="${SC.esc(s.key)}" state="${SC.esc(s.action || 'down')}" delayMs="${Number(s.delay || 0)}" />`).join('\n');
      return `    <MouseButton id="${SC.esc(id)}" action="ExpressKey" delayEnabled="${b.useDelay ? 'true' : 'false'}">\n${steps}\n    </MouseButton>`;
    }).join('\n');

    return `<?xml version="1.0" encoding="UTF-8"?>\n` +
      `<FlexiKeyConfig kbdEnabled="${st.fk.kbdEnabled}" mouseEnabled="${st.fk.mouseEnabled}">\n` +
      `  <Profile id="${SC.esc(prof.id)}" name="${SC.esc(prof.name)}">\n` +
      `    <KeyboardMacros>\n${kNodes}\n    </KeyboardMacros>\n` +
      `    <MouseMacros>\n${mNodes}\n    </MouseMacros>\n` +
      `  </Profile>\n` +
      `</FlexiKeyConfig>`;
  }

  function renderModal(st, prof) {
    const mode = st.fk.modal;
    if (!mode) return '';
    let inner = '';
    if (mode === 'rename') {
      inner = `
        <div class="kb-col-head" style="margin-bottom:0;">
          <span class="sc-label">重命名方案</span>
          ${SC.ui.button({ label: '关闭', size: 'sm', attr: 'data-modal-close="1"' })}
        </div>
        <input type="text" class="sc-input" id="kb-rename-input" maxlength="20" value="${SC.esc(prof.name)}">
        <div class="kb-fk-group" style="justify-content:flex-end;">
          ${SC.ui.button({ label: '取消', size: 'sm', attr: 'data-modal-close="1"' })}
          ${SC.ui.button({ label: '确认', size: 'sm', variant: 'primary', attr: 'data-fk-rename-ok="1"' })}
        </div>
      `;
    } else if (mode === 'export') {
      const xml = buildXmlForProfile(st, prof);
      inner = `
        <div class="kb-col-head" style="margin-bottom:0;">
          <span class="sc-label">导出配置</span>
          <span class="sc-meta mono">profile.xml</span>
        </div>
        <pre class="kb-xml-pre mono">${SC.esc(xml)}</pre>
        <div class="kb-fk-group" style="justify-content:flex-end;">
          ${SC.ui.button({ label: '复制', size: 'sm', attr: 'data-xml-copy="1"' })}
          ${SC.ui.button({ label: '下载 XML', size: 'sm', variant: 'primary', attr: 'data-xml-download="1"' })}
          ${SC.ui.button({ label: '关闭', size: 'sm', attr: 'data-modal-close="1"' })}
        </div>
      `;
    } else {
      inner = `
        <div class="kb-col-head" style="margin-bottom:0;">
          <span class="sc-label">导入配置</span>
          <span class="sc-meta mono">profile.xml</span>
        </div>
        <textarea class="kb-textarea mono" style="height:140px;" id="kb-xml-input" placeholder="粘贴 XML 配置内容...">${SC.esc(st.fk.xmlText)}</textarea>
        <div class="kb-fk-group" style="justify-content:space-between;">
          <div>
            <input type="file" id="kb-xml-file" class="kb-hidden-file" accept=".xml,text/xml">
            ${SC.ui.button({ label: '选择 XML 文件', size: 'sm', attr: 'data-xml-pick="1"' })}
          </div>
          <div class="kb-fk-group">
            ${SC.ui.button({ label: '取消', size: 'sm', attr: 'data-modal-close="1"' })}
            ${SC.ui.button({ label: '应用导入', size: 'sm', variant: 'primary', attr: 'data-xml-apply="1"' })}
          </div>
        </div>
      `;
    }
    return `<div class="kb-modal-mask"><div class="kb-modal">${inner}</div></div>`;
  }

  function renderFlexiKey(st) {
    const fk = st.fk;
    const prof = getActiveProfile(st);
    const atLimit = fk.profiles.length >= MAX_PROFILES;

    const profOpts = fk.profiles.map((p) => {
      const sel = p.id === prof.id ? ' selected' : '';
      return `<option value="${SC.esc(p.id)}"${sel}>${SC.esc(p.name)}</option>`;
    }).join('');

    const topBar = `
      <div class="kb-fk-toolbar">
        <div class="kb-fk-group">
          <select class="sc-select kb-prof-select" id="kb-prof-select" aria-label="选择配置方案">${profOpts}</select>
          <span class="sc-meta mono">${fk.profiles.length}/${MAX_PROFILES}</span>
          ${SC.ui.button({ label: '+ 新建', size: 'sm', disabled: atLimit, attr: 'data-fk-new-prof="1"' })}
          ${SC.ui.button({ label: '改名', size: 'sm', attr: 'data-fk-rename="1"' })}
          ${SC.ui.button({ label: '删除', size: 'sm', variant: 'danger', disabled: fk.profiles.length <= 1, attr: 'data-fk-del-prof="1"' })}
        </div>
        ${SC.ui.segmented({
          className: 'kb-fk-subseg',
          items: [
            { value: 'kbd', label: '键盘' },
            { value: 'mouse', label: '鼠标' },
            { value: 'stats', label: '统计' }
          ],
          value: fk.sub,
          attr: 'data-fk-sub'
        })}
        <div class="kb-fk-group">
          <span class="sc-meta mono">Fn+Backspace</span>
          <span class="kb-fk-sep"></span>
          <span class="kb-fk-tgl"><span>键</span>${SC.ui.toggle({ checked: !!fk.kbdEnabled, attr: 'data-fk-kbd-tgl="1"' })}</span>
          <span class="kb-fk-tgl"><span>鼠</span>${SC.ui.toggle({ checked: !!fk.mouseEnabled, attr: 'data-fk-mouse-tgl="1"' })}</span>
          <span class="kb-fk-sep"></span>
          ${SC.ui.button({ label: '导入', size: 'sm', attr: 'data-fk-xml="import"' })}
          ${SC.ui.button({ label: '导出', size: 'sm', attr: 'data-fk-xml="export"' })}
        </div>
      </div>
    `;

    const modalHtml = renderModal(st, prof);

    if (fk.sub === 'kbd') {
      const kbTray = `
        <div class="kb-tray kb-tray--neutral">
          ${buildKeyboardHtml({
            mode: 'flexi',
            selectedKey: fk.selectedKey,
            bindings: prof.keys,
            winFnSwap: SC.S.prefs.winFnSwap
          })}
        </div>
      `;
      return `${topBar}${kbTray}${renderMacroEditor(st, prof, false)}${modalHtml}`;
    }

    if (fk.sub === 'mouse') {
      const zoneCls = (id) => [
        'kb-mouse-zone',
        fk.selectedMouse === id ? 'is-selected' : '',
        prof.mouse[id] ? 'is-bound' : ''
      ].filter(Boolean).join(' ');

      const mouseSvg = `
        <svg class="kb-mouse-svg" viewBox="0 0 200 220" aria-label="5 键鼠标示意图">
          <rect x="34" y="10" width="132" height="200" rx="2" fill="var(--part)" stroke="var(--line-strong)" stroke-width="1.5"/>
          <path class="${zoneCls('Left')}" data-mouse-btn="Left" d="M38 14 H98 V28 H82 V88 H98 V100 H38 Z"/>
          <path class="${zoneCls('Right')}" data-mouse-btn="Right" d="M102 14 H162 V100 H102 V88 H118 V28 H102 Z"/>
          <rect class="${zoneCls('Mid')}" data-mouse-btn="Mid" x="84" y="30" width="32" height="56" rx="2"/>
          <rect class="${zoneCls('Forward')}" data-mouse-btn="Forward" x="20" y="106" width="18" height="40" rx="2"/>
          <rect class="${zoneCls('Backward')}" data-mouse-btn="Backward" x="20" y="152" width="18" height="40" rx="2"/>
          <line x1="38" y1="126" x2="46" y2="126" stroke="var(--line-strong)" stroke-width="1.2"/>
          <line x1="38" y1="172" x2="46" y2="172" stroke="var(--line-strong)" stroke-width="1.2"/>
          <text class="kb-mouse-label" x="60" y="58">左键</text>
          <text class="kb-mouse-label" x="140" y="58">右键</text>
          <text class="kb-mouse-label" x="100" y="58">中键</text>
          <text class="kb-mouse-label" x="66" y="126">前进</text>
          <text class="kb-mouse-label" x="66" y="172">后退</text>
        </svg>
      `;

      const listHtml = `<div>` + MOUSE_BUTTONS.map((m) => {
        const on = fk.selectedMouse === m.id;
        const b = prof.mouse[m.id];
        return `<button type="button" class="kb-mouse-row${on ? ' on' : ''}" data-mouse-btn="${m.id}">` +
          `<span>${m.name}</span>` +
          `<span class="mono">${b ? `${bindingTag(b)} · ${SC.esc(describeBinding(b))}` : '未绑'}</span>` +
        `</button>`;
      }).join('') + `</div>`;

      return `${topBar}<section class="kb-mouse-stage">${mouseSvg}${listHtml}</section>${renderMacroEditor(st, prof, true)}${modalHtml}`;
    }

    const stats = fk.stats;
    const entries = Object.entries(stats.counts).filter(([, v]) => v > 0);
    const total = entries.reduce((acc, [, v]) => acc + v, 0);
    const maxVal = entries.reduce((m, [, v]) => Math.max(m, v), 1);
    const selKey = stats.selectedStatKey || 'W';
    const selCnt = stats.counts[selKey] || 0;
    const top5 = entries.sort((a, b) => b[1] - a[1]).slice(0, 5);

    const rankStrip = top5.length
      ? `<div class="kb-rank-strip">` + top5.map(([k, v], i) => {
          const pct = Math.round((v / maxVal) * 100);
          return `<div class="kb-rank-item">` +
            `<div class="kb-rank-top mono"><span>#${i + 1} ${SC.esc(KEY_LABEL[k] || k)}</span><span>${v}</span></div>` +
            `<div class="kb-rank-bar"><div class="kb-rank-fill" style="width:${pct}%"></div></div>` +
          `</div>`;
        }).join('') + `</div>`
      : '';

    return `
      ${topBar}
      <div class="kb-stats-head">
        <div class="kb-stats-nums">
          <div>
            <div class="sc-label">计时</div>
            <div class="sc-big mono kb-stats-big" id="kb-stat-timer">${formatDuration(stats.elapsed)}</div>
          </div>
          <div>
            <div class="sc-label">总次数</div>
            <div class="sc-big mono kb-stats-big" id="kb-stat-total">${total}</div>
          </div>
          <div>
            <div class="sc-label">选中键</div>
            <div class="sc-big mono kb-stats-big">${SC.esc(KEY_LABEL[selKey] || selKey)}<span class="unit">${selCnt}</span></div>
          </div>
        </div>
        <div class="kb-fk-group">
          ${SC.ui.button({ label: stats.running ? '暂停' : '开始', size: 'sm', variant: stats.running ? '' : 'primary', attr: 'data-stat-toggle="1"' })}
          ${SC.ui.button({ label: '清零', size: 'sm', variant: 'danger', attr: 'data-stat-reset="1"' })}
        </div>
      </div>
      <div class="kb-tray kb-tray--neutral">
        ${buildKeyboardHtml({
          mode: 'heat',
          selectedKey: selKey,
          heatCounts: stats.counts,
          heatMax: maxVal
        })}
      </div>
      ${rankStrip}
      ${modalHtml}
    `;
  }

  let rootEl = null;
  let unsubState = null;
  let onKeyDown = null;
  let statAcc = 0;

  function render() {
    if (!rootEl) return;
    const st = ensureState();
    parseUrlParams(st);

    const topSeg = SC.ui.segmented({
      full: true,
      items: [
        { value: 'backlight', label: '背光' },
        { value: 'prefs', label: '系统偏好' },
        { value: 'flexikey', label: 'FlexiKey' }
      ],
      value: st.tab,
      attr: 'data-kb-tab'
    });

    let bodyHtml = '';
    if (st.tab === 'backlight') bodyHtml = renderBacklight(st);
    else if (st.tab === 'prefs') bodyHtml = renderPrefs(st);
    else bodyHtml = renderFlexiKey(st);

    rootEl.innerHTML = `<div class="kb-stack">${topSeg}${bodyHtml}</div>`;
    SC.ui.syncSliders(rootEl);

    if (st.fk.modal === 'rename') {
      const inp = rootEl.querySelector('#kb-rename-input');
      if (inp) {
        inp.focus();
        inp.select();
      }
    }
  }

  function updateBacklightLiveDOM() {
    if (!rootEl) return;
    const kb = SC.S.kb;
    const [r, g, b] = kb.color;
    const r7 = to7Bit(r), g7 = to7Bit(g), b7 = to7Bit(b);
    const bri = SC.clamp(Math.round(kb.brightness), 0, 4);
    const lvl = (bri / 4).toFixed(2);

    const deck = rootEl.querySelector('#kb-preview-deck');
    if (deck) {
      deck.style.setProperty('--kb-r', r);
      deck.style.setProperty('--kb-g', g);
      deck.style.setProperty('--kb-b', b);
      deck.style.setProperty('--kb-lvl', lvl);
    }

    const ch7s = [r7, g7, b7];
    ['r', 'g', 'b'].forEach((c, i) => {
      const lbl = rootEl.querySelector(`#kb-val-${c}`);
      if (lbl) lbl.textContent = String(ch7s[i]);
    });

    rootEl.querySelectorAll('[data-kb-preset]').forEach((btn) => {
      const p = PRESET_COLORS[Number(btn.dataset.kbPreset)];
      btn.classList.toggle('on', !!p && sameColor(p.rgb, [r, g, b]));
    });
  }

  function applyImportedXml(st, xmlStr) {
    const parser = new DOMParser();
    const doc = parser.parseFromString(xmlStr, 'text/xml');
    if (doc.querySelector('parsererror')) {
      SC.toast('XML 解析失败');
      return;
    }
    const profEl = doc.querySelector('Profile');
    if (!profEl) {
      SC.toast('未找到配置节点');
      return;
    }
    const prof = getActiveProfile(st);
    const nextName = (profEl.getAttribute('name') || '').trim();
    if (nextName) prof.name = nextName.slice(0, 20);

    let skippedBlocked = 0;
    const newKeys = {};
    profEl.querySelectorAll('KeyboardMacros > Key').forEach((node) => {
      const code = node.getAttribute('code');
      if (!code || !KEY_LABEL[code]) return;
      if (BLOCKED_KEYS.has(code)) {
        skippedBlocked++;
        return;
      }
      const act = node.getAttribute('action');
      if (act === 'Disable') {
        newKeys[code] = { type: 'disable' };
      } else if (act === 'ExpressText') {
        newKeys[code] = { type: 'text', text: (node.textContent || '').slice(0, 255) };
      } else if (act === 'ExpressKey') {
        const steps = Array.from(node.querySelectorAll('Step')).map((s) => ({
          key: s.getAttribute('key') || 'Ctrl',
          action: s.getAttribute('state') === 'up' ? 'up' : 'down',
          delay: SC.clamp(Number(s.getAttribute('delayMs') || 0), 0, 5000)
        }));
        newKeys[code] = {
          type: 'key',
          useDelay: node.getAttribute('delayEnabled') !== 'false',
          steps
        };
      }
    });

    const newMouse = {};
    profEl.querySelectorAll('MouseMacros > MouseButton').forEach((node) => {
      const id = node.getAttribute('id');
      if (!MOUSE_BUTTONS.some((m) => m.id === id)) return;
      const act = node.getAttribute('action');
      if (act === 'Disable') {
        newMouse[id] = { type: 'disable' };
      } else if (act === 'ExpressText') {
        newMouse[id] = { type: 'text', text: (node.textContent || '').slice(0, 255) };
      } else if (act === 'ExpressKey') {
        const steps = Array.from(node.querySelectorAll('Step')).map((s) => ({
          key: s.getAttribute('key') || 'Ctrl',
          action: s.getAttribute('state') === 'up' ? 'up' : 'down',
          delay: SC.clamp(Number(s.getAttribute('delayMs') || 0), 0, 5000)
        }));
        newMouse[id] = {
          type: 'key',
          useDelay: node.getAttribute('delayEnabled') !== 'false',
          steps
        };
      }
    });

    prof.keys = newKeys;
    prof.mouse = newMouse;
    st.fk.modal = null;
    syncDraftFromTarget(st);
    pushFlexiKey(st);
    SC.toast(skippedBlocked > 0 ? `已导入方案（跳过 ${skippedBlocked} 个受限键）` : `已导入方案「${prof.name}」`);
    render();
  }

  function bindEvents(root) {
    const st = ensureState();

    root.addEventListener('click', (e) => {
      const t = e.target;

      const tabBtn = t.closest('[data-kb-tab]');
      if (tabBtn) {
        st.tab = tabBtn.dataset.kbTab;
        st.fk.recording = false;
        st.fk.modal = null;
        render();
        return;
      }

      const presetBtn = t.closest('[data-kb-preset]');
      if (presetBtn) {
        const p = PRESET_COLORS[Number(presetBtn.dataset.kbPreset)];
        if (p) {
          SC.S.kb.color = p.rgb.slice();
          SC.emit('state');
          render();
          pushBacklight(st);
        }
        return;
      }
      if (t.closest('[data-kb-reset-color]')) {
        SC.S.kb.color = [200, 0, 0];
        SC.emit('state');
        render();
        pushBacklight(st);
        return;
      }
      const briBtn = t.closest('[data-kb-bri]');
      if (briBtn) {
        SC.S.kb.brightness = Number(briBtn.dataset.kbBri);
        SC.emit('state');
        render();
        pushBacklight(st);
        return;
      }
      if (t.closest('[data-kb-sleep-tgl]')) {
        if (SC.S.kb.sleep > 0) {
          st.lastSleep = SC.S.kb.sleep;
          SC.S.kb.sleep = 0;
        } else {
          SC.S.kb.sleep = st.lastSleep || 30;
        }
        SC.emit('state');
        render();
        pushBacklight(st);
        return;
      }
      const sleepSecBtn = t.closest('[data-kb-sleep-sec]');
      if (sleepSecBtn && !sleepSecBtn.disabled) {
        const sec = Number(sleepSecBtn.dataset.kbSleepSec);
        st.lastSleep = sec;
        SC.S.kb.sleep = sec;
        SC.emit('state');
        render();
        pushBacklight(st);
        return;
      }
      if (t.closest('[data-kb-boot]')) {
        SC.S.kb.bootOverride = !SC.S.kb.bootOverride;
        SC.emit('state');
        render();
        pushBacklight(st);
        return;
      }

      const prefBtn = t.closest('[data-pref-key]');
      if (prefBtn) {
        const key = prefBtn.dataset.prefKey;
        SC.S.prefs[key] = !SC.S.prefs[key];
        SC.emit('state');
        render();
        SC.nativeCall('prefs.set', { key, enabled: !!SC.S.prefs[key] });
        return;
      }
      const lockBtn = t.closest('[data-lock-key]');
      if (lockBtn) {
        const k = lockBtn.dataset.lockKey;
        st.locks[k] = !st.locks[k];
        render();
        return;
      }
      if (t.closest('[data-kb-mute]')) {
        st.muted = !st.muted;
        render();
        SC.nativeCall('prefs.setSlider', { key: 'volume', value: st.volume, muted: st.muted });
        return;
      }

      if (t.closest('[data-fk-kbd-tgl]')) {
        st.fk.kbdEnabled = !st.fk.kbdEnabled;
        pushFlexiKey(st);
        SC.toast(st.fk.kbdEnabled ? '已启用键盘宏' : '已暂停键盘宏');
        render();
        return;
      }
      if (t.closest('[data-fk-mouse-tgl]')) {
        st.fk.mouseEnabled = !st.fk.mouseEnabled;
        pushFlexiKey(st);
        SC.toast(st.fk.mouseEnabled ? '已启用鼠标宏' : '已暂停鼠标宏');
        render();
        return;
      }
      if (t.closest('[data-fk-new-prof]')) {
        if (st.fk.profiles.length >= MAX_PROFILES) {
          SC.toast('已达 12 套方案上限');
          return;
        }
        const n = st.fk.nextProfileNum++;
        const newId = `p${Date.now().toString(36).slice(-4)}${n}`;
        st.fk.profiles.push({ id: newId, name: `方案 ${n}`, keys: {}, mouse: {} });
        st.fk.activeProfileId = newId;
        syncDraftFromTarget(st);
        pushFlexiKey(st);
        render();
        return;
      }
      if (t.closest('[data-fk-rename]')) {
        st.fk.modal = 'rename';
        render();
        return;
      }
      if (t.closest('[data-fk-rename-ok]')) {
        const inp = root.querySelector('#kb-rename-input');
        const prof = getActiveProfile(st);
        const val = (inp ? inp.value : '').trim();
        if (val) prof.name = val.slice(0, 20);
        st.fk.modal = null;
        pushFlexiKey(st);
        render();
        return;
      }
      if (t.closest('[data-fk-del-prof]')) {
        if (st.fk.profiles.length <= 1) return;
        const idx = st.fk.profiles.findIndex((p) => p.id === st.fk.activeProfileId);
        if (idx >= 0) st.fk.profiles.splice(idx, 1);
        st.fk.activeProfileId = st.fk.profiles[Math.max(0, idx - 1)].id;
        syncDraftFromTarget(st);
        pushFlexiKey(st);
        SC.toast('已删除方案');
        render();
        return;
      }

      const subBtn = t.closest('[data-fk-sub]');
      if (subBtn) {
        st.fk.sub = subBtn.dataset.fkSub;
        syncDraftFromTarget(st);
        render();
        return;
      }

      const kbKeyBtn = t.closest('[data-kb-key]');
      if (kbKeyBtn) {
        const keyId = kbKeyBtn.dataset.kbKey;
        if (BLOCKED_KEYS.has(keyId)) {
          SC.toast('该键不可绑定');
          return;
        }
        st.fk.selectedKey = keyId;
        syncDraftFromTarget(st);
        render();
        return;
      }

      const mouseBtn = t.closest('[data-mouse-btn]');
      if (mouseBtn) {
        st.fk.selectedMouse = mouseBtn.dataset.mouseBtn;
        syncDraftFromTarget(st);
        render();
        return;
      }

      const typeBtn = t.closest('[data-fk-type]');
      if (typeBtn) {
        st.fk.editorType = typeBtn.dataset.fkType;
        st.fk.recording = false;
        render();
        return;
      }
      if (t.closest('[data-fk-record]')) {
        st.fk.recording = !st.fk.recording;
        render();
        return;
      }
      if (t.closest('[data-fk-clear-steps]')) {
        st.fk.draftSteps = [];
        render();
        return;
      }
      if (t.closest('[data-fk-delay-tgl]')) {
        st.fk.draftUseDelay = !st.fk.draftUseDelay;
        render();
        return;
      }
      const addStepBtn = t.closest('[data-fk-add-step]');
      if (addStepBtn) {
        if (st.fk.draftSteps.length >= 16) {
          SC.toast('最多 16 步');
          return;
        }
        st.fk.draftSteps.push({
          key: addStepBtn.dataset.fkAddStep,
          action: 'down',
          delay: st.fk.draftSteps.length ? 20 : 0
        });
        render();
        return;
      }
      const delStepBtn = t.closest('[data-step-del]');
      if (delStepBtn) {
        st.fk.draftSteps.splice(Number(delStepBtn.dataset.stepDel), 1);
        render();
        return;
      }
      if (t.closest('[data-fk-save]')) {
        const prof = getActiveProfile(st);
        const isMouse = st.fk.sub === 'mouse';
        const targetId = isMouse ? st.fk.selectedMouse : st.fk.selectedKey;
        const map = isMouse ? prof.mouse : prof.keys;
        if (!isMouse && BLOCKED_KEYS.has(targetId)) {
          SC.toast('该键不可绑定');
          return;
        }
        if (st.fk.editorType === 'key') {
          if (st.fk.draftSteps.length === 0) {
            SC.toast('请先添加按键步骤');
            return;
          }
          map[targetId] = cloneBinding({
            type: 'key',
            useDelay: st.fk.draftUseDelay,
            steps: st.fk.draftSteps
          });
        } else if (st.fk.editorType === 'text') {
          const txt = (root.querySelector('#kb-fk-text')?.value || st.fk.draftText || '').trim();
          if (!txt) {
            SC.toast('请输入文本内容');
            return;
          }
          st.fk.draftText = txt;
          map[targetId] = { type: 'text', text: txt.slice(0, 255) };
        } else {
          map[targetId] = { type: 'disable' };
        }
        st.fk.recording = false;
        pushFlexiKey(st);
        SC.toast('已保存绑定');
        render();
        return;
      }
      if (t.closest('[data-fk-unbind]')) {
        const prof = getActiveProfile(st);
        const isMouse = st.fk.sub === 'mouse';
        const targetId = isMouse ? st.fk.selectedMouse : st.fk.selectedKey;
        const map = isMouse ? prof.mouse : prof.keys;
        delete map[targetId];
        syncDraftFromTarget(st);
        pushFlexiKey(st);
        SC.toast('已清除绑定');
        render();
        return;
      }
      const jumpBtn = t.closest('[data-fk-jump]');
      if (jumpBtn) {
        if (st.fk.sub === 'mouse') st.fk.selectedMouse = jumpBtn.dataset.fkJump;
        else st.fk.selectedKey = jumpBtn.dataset.fkJump;
        syncDraftFromTarget(st);
        render();
        return;
      }
      const remBtn = t.closest('[data-fk-remove]');
      if (remBtn) {
        const prof = getActiveProfile(st);
        const map = st.fk.sub === 'mouse' ? prof.mouse : prof.keys;
        delete map[remBtn.dataset.fkRemove];
        syncDraftFromTarget(st);
        pushFlexiKey(st);
        render();
        return;
      }

      const xmlBtn = t.closest('[data-fk-xml]');
      if (xmlBtn) {
        const mode = xmlBtn.dataset.fkXml;
        if (SC.isNative) {
          const prof = getActiveProfile(st);
          if (mode === 'export') {
            SC.nativeCall('flexikey.exportXml', {
              xml: buildXmlForProfile(st, prof),
              profileName: prof.name
            }).then((res) => {
              if (res && res.ok && res.message) SC.toast(res.message);
            });
          } else {
            SC.nativeCall('flexikey.importXml', {}).then((res) => {
              if (res && res.ok && res.data && res.data.xml) {
                applyImportedXml(st, res.data.xml);
              }
            });
          }
        } else {
          st.fk.modal = mode;
          render();
        }
        return;
      }
      if (t.closest('[data-modal-close]')) {
        st.fk.modal = null;
        render();
        return;
      }
      if (t.closest('[data-xml-copy]')) {
        const xml = buildXmlForProfile(st, getActiveProfile(st));
        if (navigator.clipboard && navigator.clipboard.writeText) {
          navigator.clipboard.writeText(xml).catch(() => {});
        }
        SC.toast('已复制 XML');
        return;
      }
      if (t.closest('[data-xml-download]')) {
        const xml = buildXmlForProfile(st, getActiveProfile(st));
        const blob = new Blob([xml], { type: 'application/xml;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = 'profile.xml';
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 500);
        SC.toast('已导出 profile.xml');
        return;
      }
      if (t.closest('[data-xml-pick]')) {
        root.querySelector('#kb-xml-file')?.click();
        return;
      }
      if (t.closest('[data-xml-apply]')) {
        const xmlStr = root.querySelector('#kb-xml-input')?.value || st.fk.xmlText;
        applyImportedXml(st, xmlStr);
        return;
      }

      const heatKeyBtn = t.closest('[data-heat-key]');
      if (heatKeyBtn) {
        st.fk.stats.selectedStatKey = heatKeyBtn.dataset.heatKey;
        render();
        return;
      }
      if (t.closest('[data-stat-toggle]')) {
        st.fk.stats.running = !st.fk.stats.running;
        render();
        return;
      }
      if (t.closest('[data-stat-reset]')) {
        st.fk.stats.counts = {};
        st.fk.stats.elapsed = 0;
        render();
      }
    });

    root.addEventListener('input', (e) => {
      const t = e.target;
      if (t.dataset.rgbCh !== undefined) {
        const ch = Number(t.dataset.rgbCh);
        SC.S.kb.color[ch] = from7Bit(t.value);
        SC.emit('state');
        updateBacklightLiveDOM();
        clearTimeout(rgbTimer);
        rgbTimer = setTimeout(() => pushBacklight(st), 80);
        return;
      }
      if (t.id === 'kb-sl-bluelight') {
        st.blueLight = Number(t.value);
        const lbl = root.querySelector('#kb-val-bluelight');
        if (lbl) lbl.textContent = st.blueLight === 0 ? '关' : `${st.blueLight} / 10`;
        pushMediaSliderDebounced('blueLight', { key: 'blueLight', value: st.blueLight });
        return;
      }
      if (t.id === 'kb-sl-screen') {
        st.screenBrightness = Number(t.value);
        const lbl = root.querySelector('#kb-val-screen');
        if (lbl) lbl.textContent = `${st.screenBrightness}%`;
        pushMediaSliderDebounced('brightness', { key: 'brightness', value: st.screenBrightness });
        return;
      }
      if (t.id === 'kb-sl-vol') {
        st.volume = Number(t.value);
        const lbl = root.querySelector('#kb-val-vol');
        if (lbl) lbl.textContent = st.muted ? '已静音' : `${st.volume}%`;
        pushMediaSliderDebounced('volume', { key: 'volume', value: st.volume, muted: st.muted });
        return;
      }
      if (t.id === 'kb-fk-text') {
        st.fk.draftText = t.value;
        return;
      }
      if (t.id === 'kb-xml-input') {
        st.fk.xmlText = t.value;
        return;
      }
      if (t.dataset.stepDelay !== undefined) {
        const idx = Number(t.dataset.stepDelay);
        if (st.fk.draftSteps[idx]) {
          st.fk.draftSteps[idx].delay = SC.clamp(Number(t.value || 0), 0, 5000);
        }
      }
    });

    root.addEventListener('change', (e) => {
      const t = e.target;
      if (t.id === 'kb-prof-select') {
        st.fk.activeProfileId = t.value;
        syncDraftFromTarget(st);
        pushFlexiKey(st);
        render();
        return;
      }
      if (t.id === 'kb-xml-file' && t.files && t.files[0]) {
        const reader = new FileReader();
        reader.onload = () => {
          st.fk.xmlText = String(reader.result || '');
          render();
        };
        reader.readAsText(t.files[0]);
      }
    });
  }

  SC.registerPage('kb', {
    title: '键盘与偏好',

    mount(root) {
      rootEl = root;
      const st = ensureState();
      bindEvents(root);
      render();

      unsubState = SC.on('state', () => {
        if (st.tab === 'backlight') updateBacklightLiveDOM();
        else if (st.tab === 'prefs') render();
      });

      onKeyDown = (e) => {
        if (!rootEl) return;
        const activeTag = document.activeElement ? document.activeElement.tagName : '';
        const activeId = document.activeElement ? document.activeElement.id : '';
        const isTyping = activeTag === 'INPUT' || activeTag === 'TEXTAREA' || activeTag === 'SELECT';

        if (activeId === 'kb-rename-input') {
          if (e.key === 'Enter') {
            e.preventDefault();
            rootEl.querySelector('[data-fk-rename-ok]')?.click();
            return;
          }
          if (e.key === 'Escape') {
            e.preventDefault();
            st.fk.modal = null;
            render();
            return;
          }
        }

        if (st.tab === 'prefs' && typeof e.getModifierState === 'function') {
          const nextCaps = e.getModifierState('CapsLock');
          const nextNum = e.getModifierState('NumLock');
          const nextScr = e.getModifierState('ScrollLock');
          if (nextCaps !== st.locks.caps || nextNum !== st.locks.num || nextScr !== st.locks.scr) {
            st.locks.caps = nextCaps;
            st.locks.num = nextNum;
            st.locks.scr = nextScr;
            render();
          }
        }

        if (st.tab === 'flexikey' && st.fk.sub === 'kbd' && st.fk.recording && !isTyping) {
          e.preventDefault();
          if (e.repeat) return;
          const mapped = CODE_TO_KEY_ID[e.code] || (e.key && e.key.length === 1 ? e.key.toUpperCase() : e.key);
          if (mapped && st.fk.draftSteps.length < 16) {
            st.fk.draftSteps.push({
              key: KEY_LABEL[mapped] || mapped,
              action: 'down',
              delay: st.fk.draftSteps.length ? 20 : 0
            });
            render();
          }
          return;
        }

        if (st.tab === 'flexikey' && st.fk.sub === 'stats' && st.fk.stats.running && !isTyping) {
          const mapped = CODE_TO_KEY_ID[e.code] || (e.key && e.key.length === 1 ? e.key.toUpperCase() : null);
          if (mapped && KEY_LABEL[mapped]) {
            st.fk.stats.counts[mapped] = (st.fk.stats.counts[mapped] || 0) + 1;
            st.fk.stats.selectedStatKey = mapped;
            render();
          }
        }
      };
      document.addEventListener('keydown', onKeyDown);
    },

    unmount() {
      const st = ensureState();
      st.fk.recording = false;
      st.fk.modal = null;
      if (unsubState) {
        unsubState();
        unsubState = null;
      }
      if (onKeyDown) {
        document.removeEventListener('keydown', onKeyDown);
        onKeyDown = null;
      }
      rootEl = null;
    },

    frame(dt) {
      if (!rootEl) return;
      const st = ensureState();
      if (st.tab === 'flexikey' && st.fk.sub === 'stats' && st.fk.stats.running) {
        statAcc += dt;
        if (statAcc >= 1) {
          const whole = Math.floor(statAcc);
          statAcc -= whole;
          st.fk.stats.elapsed += whole;
          const el = rootEl.querySelector('#kb-stat-timer');
          if (el) el.textContent = formatDuration(st.fk.stats.elapsed);
        }
      }
    }
  });
})();
