# ShadowControl 原生桌面端集成与桥接规范（BRIDGE_SPEC.md）

## 1. 架构总览与文件所有权（严禁越界修改）

我们将已通过验收的 `.NET 8 (x64)` 硬件层与 v4 终稿前端合并构建为原生桌面软件 **`ShadowControl.App.exe`**：
- **原生宿主**：`.NET 8` (`net8.0-windows`, `WinExe`, `x64`, `UseWindowsForms=true`) + `Microsoft.Web.WebView2`。
- **无边框单屏窗体**：`1120 × 700` 固定像素（按系统 DPI 缩放适配），深色底 `#0b0c0f` 防启动白屏，映射虚拟域名 `https://shadowcontrol.local/index.html` 加载打包后的单文件前端 `shadow_control.html`。
- **常驻与秒开**：单实例 Mutex；点击最小化/关闭（当配置为隐藏托盘时）仅调用 `Hide()`（`< 30 ms` 秒唤醒）；隐藏期间暂停高频遥测推送，且在 `MSHybrid` + 安静/电池态下停止轮询 NVML，避免偷醒 RTX 4070。
- **启动只读铁律**：`ShadowControl.App.exe` 启动时**仅读取**当前硬件与系统真实状态同步给 UI，**严禁在启动时盲目下发任何风扇、模式、MUX 或电池写指令**。

| 所有者 | 独占修改范围 |
| :--- | :--- |
| `ec-power-auditor` | `native/src/ShadowControl.Hardware/**`（新增 `Writers/`、`Services/HardwareControlService.cs` 及必要的 `Models/`、`Interop/`、`Readers/` 扩展；不改 `ShadowControl.App` 与 `prototype/`） |
| `shell` | `prototype/src/**`、`prototype/build.py`、`prototype/dist/shadow_control.html`（接入 WebView2 桥接、标题栏拖拽/窗口控制、以及 `gpu.js` 文案精修；不改 `native/`） |
| `app-host` | `native/src/ShadowControl.App/**`、`native/ShadowControl.sln`、`native/README.md`（桌面宿主、托盘图标与方正右键菜单、WebView2 RPC 路由、`%LocalAppData%\ShadowControl\config.json`、游戏进程与插拔电自动联动守护、`--self-test` 自检模式） |
| `runtime-config-auditor` | 只读审查与编译/DryRun/SelfTest 验收，不改源码 |

---

## 2. `ShadowControl.Hardware` 受控写入服务接口（由 `ec-power-auditor` 实现）

严格依据 `native/docs/WRITE_COMMANDS.md` 在 `ShadowControl.Hardware.Services` 命名空间下提供线程安全的 `HardwareControlService`：

```csharp
namespace ShadowControl.Hardware.Services;

public sealed record CommandResult(bool Ok, string Message, string? Code = null);
public sealed record GpuProcessInfo(uint Pid, string Name, double VramMb);
public sealed record SystemAudioDisplayState(int BrightnessPercent, int VolumePercent, bool Muted, int BlueLightLevel, bool CapsLock, bool NumLock, bool ScrollLock);

public sealed class HardwareControlService : IDisposable
{
    // DryRun = true 时执行全部前置门控与参数合法性校验、构造完整字节载荷并记录审计日志，但不向驱动/注册表/设备发送真实写操作（供自动化测试与验收使用）
    public bool DryRun { get; set; }

    public HardwareSnapshot ReadFullSnapshot(bool skipGpuWakeWhenEco = false);
    public IReadOnlyList<GpuProcessInfo> GetGpuRunningProcesses();
    public SystemAudioDisplayState ReadAudioDisplayState();

    // 1. 电源模式：mode 仅允许 "performance"(2) | "entertainment"(3) | "quiet"(QuietPlus 4 -> fw 0)
    //    严禁下发 PowerSaving(1)，严禁叠加 CPU OC 0x80 位或写 AppSettings[0x120]
    public CommandResult SetPowerMode(string mode);

    // 2. 风扇策略与 10 点曲线：
    //    subMode: "auto" | "max" | "custom" | "turbo"(仅 performance) | "iqst"(仅 entertainment)
    //    曲线校验：长度必须为 10，单调不减（duty[i] >= duty[i-1]），且 index 8 (90°C) >= 90、index 9 (100°C) == 100，严禁全 0；
    //    仅写 CPU(Sub-0x28)/GPU(Sub-0x29)，严禁写 Fan3/Fan4(Sub-0x2B)；同步更新 C:\ComboKey\profile_Fan.xml（DryRun 时不写盘）
    public CommandResult SetFanStrategy(string powerMode, string subMode, bool silent, int autoOffset);
    public CommandResult ApplyCustomFanCurve(string powerMode, byte[] cpuDuties10, byte[] gpuDuties10);
    public CommandResult ResetFanToAuto(bool allModes);
    public string ExportFanProfileXml(IDictionary<string, (byte[] Cpu, byte[] Gpu)> curves);
    public IDictionary<string, (byte[] Cpu, byte[] Gpu)> ImportFanProfileXml(string xmlContent);

    // 3. 电池 FlexiCharger（前置必须校验 Sub-0x1E 支持列表非空；start < stop 且在离散候选集内）
    //    mode: "max"(100%) | "recommended"(70-80%) | "custom"
    public CommandResult SetFlexiCharger(string mode, byte startPercent, byte stopPercent);

    // 4. GPU / 显示：
    //    SetMuxMode: target "mshybrid" | "discrete"（前置校验 Mux.Supports*；只写固件位提示用户手动重启，绝不自动重启系统）
    //    SetPanelRefreshRate: 60 | 165（校验 Display.SupportedFrequenciesHz）
    //    KillGpuProcess: 拒绝系统关键进程（dwm/csrss/winlogon/explorer/lsass/svchost/System/ShadowControl.App 等）
    //    SetGpuEcoDisabled / RecoverDiscreteGpu: 前置必须校验当前生效 Mux == MSHybrid 且独显无活动外接屏；需要管理员权限时若当前非管理员则返回清晰提示（Ok=false, Code="ADMIN_REQUIRED"）
    //    SetGpuClockOffset: 严格限幅 Core [-150, +150] MHz、Memory [-200, +300] MHz；Reset 归零
    public CommandResult SetMuxMode(string target);
    public CommandResult SetPanelRefreshRate(int hz);
    public CommandResult KillGpuProcess(uint pid);
    public CommandResult SetGpuEcoDisabled(bool disable);
    public CommandResult RecoverDiscreteGpu();
    public CommandResult SetGpuClockOffset(int coreMhz, int memMhz);

    // 5. 键盘单区背光（WMI 103 亮度 0/47/95/143/191，7-bit G-R-B 打包，休眠秒数，Sub-0x3F 开机闪烁）
    public CommandResult SetKeyboardBacklight(byte r, byte g, byte b, int brightness0To4, int sleepSeconds, bool sleepEnabled, bool bootOverride);

    // 6. 系统偏好与音视滑块（WinLock/WinFnSwap/FnLock 走 WMI 4 Sub-0x18/0x19；Touchpad 走 Win+Ctrl+F24 + AppSettings[0x10A]，不调 SetDCHU_Data；Camera 走 cmd 34；Airplane 走 cmd 121 sub 0x1A；亮度/音量/Gamma 蓝光 0..10 走标准 WinAPI）
    public CommandResult SetPreference(string key, bool enabled);
    public CommandResult SetBlueLightLevel(int level0To10);
    public CommandResult SetScreenBrightness(int percent0To100);
    public CommandResult SetSystemVolume(int percent0To100, bool? mute = null);
}
```

### 安全红线（一票否决）
- 严禁出现 `0xB2`（`Write_ECRAM`）、`107/115/117`（`SetH2RAM`）、`DCHUService` / `PowerBiosServerLog` 事件日志写调用。
- 所有写方法必须先校验硬件能力位与参数边界，不合法立即返回 `CommandResult(false, ...)`。

---

## 3. WebView2 <-> 前端 JSON 消息协议（`shell` 与 `app-host` 严格对齐）

### 3.1 前端检测与发消息（`window.chrome.webview.postMessage`）
当 `!!(window.chrome && window.chrome.webview)` 为真时，前端进入 **Native 实机模式**：
- 自动隐藏顶部的 `.preview-bar`（`演示负载 [待机 | 游戏中]`）。
- 前端通过 `window.chrome.webview.postMessage(JSON.stringify(req))` 发送请求：
```json
{ "id": "req_12", "cmd": "power.setMode", "payload": { "mode": "performance" } }
```

### 3.2 宿主推送与响应（`CoreWebView2.PostWebMessageAsJson`）
前端通过 `window.chrome.webview.addEventListener('message', e => ...)`（注意兼容 `typeof e.data === 'string' ? JSON.parse(e.data) : e.data`）接收三类消息：

1. **请求响应**：
```json
{ "type": "resp", "id": "req_12", "ok": true, "message": "已切换至性能模式 (105 W)", "data": {} }
```
2. **初始与周期遥测推送**（窗口可见时每 `1000 ms` 推送一次，以及刚连接/恢复显示时立即推送一次）：
```json
{
  "type": "telemetry",
  "data": {
    "mode": "entertainment",
    "fanSub": { "performance": "auto", "entertainment": "auto", "quiet": "auto" },
    "slow": { "entertainment": true, "quiet": true },
    "autoOffset": { "performance": 0, "entertainment": 0, "quiet": 0 },
    "curves": {
      "performance": { "cpu": [0,30,40,45,50,60,70,80,90,100], "gpu": [0,30,40,45,50,60,70,80,90,100] },
      "entertainment": { "cpu": [0,30,40,45,50,60,70,80,90,100], "gpu": [0,30,40,45,50,60,70,80,90,100] },
      "quiet": { "cpu": [0,30,40,45,50,60,70,80,90,100], "gpu": [0,30,40,45,50,60,70,80,90,100] }
    },
    "telemetry": {
      "cpuT": 67, "cpuF": 2.46, "cpuW": 20, "cpuUtil": 11, "cpuRpm": 2841, "cpuDuty": 52,
      "gpuT": 53, "gpuClk": 210, "gpuW": 7, "gpuCap": 70, "gpuUtil": 4, "gpuRpm": 2032, "gpuDuty": 38,
      "gpuOff": false
    },
    "mux": "discrete",
    "pendingMux": null,
    "refresh": 165,
    "quietAuto60Hz": true,
    "ecoDisableGpu": false,
    "gpuProcs": [{ "pid": 17764, "name": "msedge.exe", "vramMb": 142 }],
    "gpuOc": { "coreMhz": 0, "memMhz": 0 },
    "bat": {
      "mode": "custom", "start": 80, "stop": 90,
      "level": 89, "plugged": true, "charging": false,
      "rateW": 0.0, "remWh": 38.9, "maxWh": 43.7,
      "oneTimeFull": false
    },
    "kb": { "color": [200, 0, 0], "brightness": 4, "sleep": 30, "sleepEnabled": true, "bootOverride": true },
    "prefs": { "winLock": false, "winFnSwap": false, "fnLock": true, "touchpad": true, "camera": true, "airplane": false },
    "displayAudio": { "blueLight": 0, "brightness": 75, "volume": 48, "muted": false, "caps": false, "num": true, "scr": false },
    "auto": {
      "enabled": true,
      "exitDelaySec": 15,
      "rules": [{ "id": "r1", "name": "黑神话：悟空", "exe": "b1-Win64-Shipping.exe", "mode": "performance", "fan": "custom", "enabled": true }],
      "logs": [{ "time": "20:42", "event": "b1-Win64-Shipping.exe", "result": "→ 性能 · 自定义" }],
      "onBattery": { "quiet": true, "hz60": true, "kbOff": true },
      "onAc": { "hz165": true, "restore": true }
    },
    "settings": {
      "autoStart": false,
      "closeAction": "tray",
      "theme": "dark",
      "fnKeyRunning": true
    }
  }
}
```

### 3.3 标准命令清单（`cmd` 名，前后端完全一致）
- **窗口与外壳**：
  - `app.init` → 宿主立即返回完整快照并推送一次 `telemetry`
  - `window.drag` → 宿主调用 Win32 `ReleaseCapture()` + `SendMessage(WM_NCLBUTTONDOWN, HTCAPTION)` 实现丝滑原生窗口拖拽
  - `window.minimize` → 隐藏至托盘（或最小化）
  - `window.close` → 按 `closeAction` 隐藏至托盘或退出
  - `app.openStockCC` → 拉起原厂控制中心（`explorer.exe shell:appsFolder\CLEVOCO.FnhotkeysandOSD_6h6z29zh29qx0!App`）
  - `app.saveSettings` → `{ autoStart?, closeAction?, theme? }`
  - `app.resetAll` → 恢复默认配置并将风扇切回 EC 自动
- **电源与风扇**：
  - `power.setMode` → `{ mode: "performance"|"entertainment"|"quiet" }`
  - `fan.setStrategy` → `{ mode, subMode, silent, autoOffset }`
  - `fan.applyCurve` → `{ mode, cpu: number[10], gpu: number[10] }`
  - `fan.savePresets` → `{ presets: [...] }`（持久化到用户 `config.json`）
  - `fan.importXml` / `fan.exportXml` → 调用原生 OpenFileDialog / SaveFileDialog 读写 `profile_Fan.xml`
  - `fan.resetDefault` → `{ allModes: boolean }`
- **显卡与显示**：
  - `gpu.setMux` → `{ mux: "mshybrid"|"discrete" }`
  - `gpu.setRefresh` → `{ hz: 60|165, quietAuto60Hz?: boolean }`
  - `gpu.setEcoDisable` → `{ disable: boolean }`
  - `gpu.recover` → `{}`
  - `gpu.killProc` → `{ pid: number }`（`pid: 0` 表示一键清理全部非系统占卡进程）
  - `gpu.setOffset` → `{ coreMhz: number, memMhz: number }`
- **电池**：
  - `battery.setPolicy` → `{ mode: "max"|"recommended"|"custom", start: number, stop: number }`
  - `battery.setOneTimeFull` → `{ enabled: boolean }`
- **键盘、偏好与 FlexiKey**：
  - `kb.setBacklight` → `{ color: [r,g,b], brightness, sleep, sleepEnabled, bootOverride }`
  - `prefs.set` → `{ key: "winLock"|"winFnSwap"|"fnLock"|"touchpad"|"camera"|"airplane", enabled: boolean }`
  - `prefs.setSlider` → `{ key: "blueLight"|"brightness"|"volume", value: number, muted?: boolean }`
  - `flexikey.saveState` → `{ state }`（持久化用户宏配置到 `%LocalAppData%\ShadowControl\flexikey.json`）
  - `flexikey.importXml` / `flexikey.exportXml` → 原生文件对话框读写 XML
- **自动场景**：
  - `auto.saveConfig` → `{ enabled, exitDelaySec, rules, onBattery, onAc }`
  - `auto.pickExe` → 打开原生 OpenFileDialog 选择 `.exe` 返回 `{ name, exe }`

---

## 4. `gpu.js` 体验细节同步修正（由 `shell` 一并完成）
根据用户刚才的确认：
- 将显卡页中的 `唤醒独显进程` 更名为更直白的 **`占用独显的程序`**。
- 当 `mux === 'discrete'`（独显直连）时，整个 Windows 桌面均运行在独显上，因此**自动收起隐藏下方的占卡进程行**（仅在切为 `mshybrid` 时展开显示占卡进程列表与清理按钮；`恢复独显` 按钮可保留在异常或 MSHybrid 下按需可见，确保一屏依然清爽整洁）。

---

## 5. 自检模式（供 `runtime-config-auditor` 无副作用验收）
`ShadowControl.App.exe` 必须支持命令行参数 `--self-test`：
- 开启 `HardwareControlService.DryRun = true`（确保测试过程中**零硬件状态篡改**）；
- 无头/隐藏初始化主窗体与 WebView2，等待前端页面完成 `app.init` 握手并验证 DOM 渲染无 JS 错误；
- 在进程内对 `HardwareControlService` 跑一轮安全护栏断言（验证非单调曲线被拒、90°C<90% 被拒、独显直连下关独显被拒、起充>=停充被拒、超范围频偏被钳位/拒绝、实时只读快照读取成功）；
- 打印 `SELF_TEST_PASS` 并以退出码 `0` 自动退出。
