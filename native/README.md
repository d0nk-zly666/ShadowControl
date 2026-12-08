# ShadowControl Native Desktop Client & Hardware Layer (`net8.0-windows` x64)

Native `.NET 8 (x64)` desktop control center (**`ShadowControl.App.exe`**) and hardware telemetry/control library (**`ShadowControl.Hardware`**) for Clevo ODM (`0x1558`) platforms (verified on Acer Shadow SH16-71, Clevo ID `0x0353`, `i5-14450HX + RTX 4070 Laptop`).

## Architecture & Project Structure

- `ShadowControl.sln` — Visual Studio / MSBuild solution (`Any CPU` & `x64` configurations)
- `src/ShadowControl.App/` — Native WinForms + `Microsoft.Web.WebView2` desktop host (`WinExe`, `net8.0-windows`, `PlatformTarget=x64`, `PerMonitorV2` High DPI)
  - `Program.cs` — Single-instance Mutex + NamedPipe foreground wakeup (`--minimized` tray start, `--self-test` zero-side-effect verification)
  - `Forms/MainForm.cs` — Frameless `1120 × 700` DPI-scaled dark host (`#0b0c0f` zero-white-flash background), virtual host `https://shadowcontrol.local/index.html`, `< 30 ms` tray restore, 1000 ms visible-only telemetry loop with stale-snapshot rejection
  - `Forms/OsdOverlayForm.cs` & `Services/OsdFactory.cs` — Frameless zero-focus click-through native desktop OSD rendered via Win32 `UpdateLayeredWindow` (32bpp premultiplied ARGB, `PerMonitorV2` DPI sharp vector icons, dark/light theme sync, 60 FPS fade/countdown/in-place refresh)
  - `Tray/TrayIconRenderer.cs` & `Tray/SquareDarkMenuRenderer.cs` — Dynamic GDI+ geometric `Z` tray icon & square `ToolStripProfessionalRenderer` quick menu synced to both active mode accent (Performance / Entertainment / Quiet) and Dark/Light theme (with hidden-window OSD feedback)
  - `Services/AppHostController.cs` — Cold-start read-only state coordinator, monotonic `_hwWriteVersion` race guard preventing 1s telemetry polls from overwriting fresh user clicks, mode-to-fan remembered strategy linkage (including 10-point custom curves), and eco dGPU wake-prevention (`skipGpuWakeWhenEco: true` when hidden or in MSHybrid Quiet/Battery)
  - `Services/EcHotkeyService.cs` — Dual-mode background EC hotkey & desktop OSD service with 3 s automatic switching:
    - **Mode A (Exclusive Direct Takeover)**: when neither `DCHUService`/`CCDCHUService` nor `FnKey` is running, listens to `AcpiBridgeNotifyMonitor` (`0x00322404/0x00322408`) and handles verified `EcNotifyCodes` (`Fn+3` `0x59` 400 ms debounced cycle, `Fn+1` `0x70`/`0x8F` EC-executed fan OSD + UI sync without redundant EC writes, `Fn+ESC` `0x95` window toggle, keyboard backlight/RGB hotkeys, and lock/camera/touchpad OSDs).
    - **Mode B (Coexistence OSD Mirror)**: while vendor `DCHUService`/`FnKey` runs, never contends for `0x00322404`; polls `ReadAppSettingsQuick()` every 350 ms (`< 0.3 ms`, zero dGPU wake), filters out own `HardwareWriteVersion` changes, syncs tray/WebView2, and pops desktop OSD on external hotkey changes.
  - `Services/RpcBridgeRouter.cs` — Full JSON RPC bridge implementing all commands in [docs/BRIDGE_SPEC.md](docs/BRIDGE_SPEC.md) (caption drag, native Open/Save dialogs for XML and `.exe` picker, hardware & system controls)
  - `Services/TelemetryMapper.cs` — Live hardware snapshot + audio/display/config mapper for the WebView2 UI
  - `Services/AutomationDaemon.cs` — 2.5 s lightweight Toolhelp32 game-process auto-switch watcher (`exitDelaySec` restore), `SystemEvents.PowerModeChanged` AC/battery automation, and `oneTimeFull` (`>= 99%` / unplug) threshold auto-restore
  - `Config/AppConfig.cs`, `Config/AppConfigStore.cs`, `Config/AutoStartManager.cs` — Persistence under `%LocalAppData%\ShadowControl\config.json` & `flexikey.json`, plus standard-user `HKCU\...\Run\ShadowControl` auto-start
  - `SelfTest/SelfTestRunner.cs` — `--self-test` verification harness (`DryRun = true`, in-process guardrail + race-guard + fan-link + offscreen OSD + dual-mode `EcHotkeyService` assertions, WebView2 `app.init` handshake, 7-page DOM hydration check, and 21-command RPC round-trip suite)
- `src/ShadowControl.Hardware/` — Direct P/Invoke + BCL hardware telemetry, `AcpiBridgeNotifyMonitor` Q-Event listener, `ReadAppSettingsQuick()` fast reader, and capability-gated write layer (`HardwareControlService`, `AcpiBridgeClient`, `AcpiBridgeWriteTransport`, NVML/NVAPI/PDH/WASAPI/WMI/Display/CfgMgr32 adapters)
- `src/ShadowControl.Probe/` — Read-only diagnostic CLI (`--crosscheck`, `--json`, `--watch-events`)
- `docs/BRIDGE_SPEC.md` & `docs/WRITE_COMMANDS.md` — Bridge protocol & static hardware command specifications

## Safety Guarantees

1. **Cold-Start Read-Only**: Launching `ShadowControl.App.exe` only reads real hardware/OS state and user config; it never blindly writes fan, power mode, MUX, or battery settings on startup.
2. **Hardcoded Red-Line Blocks**: Zero arbitrary EC RAM writes, zero BIOS/SPI flash commands, zero stock service log injection, and zero Fan3/Fan4 table writes.
3. **Eco dGPU Wake Prevention**: Telemetry stops completely while hidden in the system tray; low-frequency checks and MSHybrid Quiet/Battery states pass `skipGpuWakeWhenEco: true` to avoid waking the discrete RTX 4070.
4. **Capability & Boundary Guardrails**: Monotonic 10-point fan curves with `90°C >= 90%` and `100°C == 100%` lock; discrete MUX blocks dGPU disable; FlexiCharger validates discrete start/stop sets (`start < stop`); GPU clock offsets clamped/validated (`Core [-150,+150]`, `Mem [-200,+300]`); protected system processes cannot be terminated.

## Build, Self-Test & Publish

Run from the `native/` directory:

```powershell
# Build entire solution (automatically packages ..\prototype\dist\shadow_control.html -> ui\index.html)
dotnet build ShadowControl.sln -c Release

# Zero-side-effect end-to-end self-test (DryRun = true, WebView2 handshake + 7 pages + 21 RPC commands + guardrails)
.\src\ShadowControl.App\bin\Release\net8.0-windows\ShadowControl.App.exe --self-test | Out-Host

# Publish standalone desktop folder (framework-dependent win-x64)
dotnet publish src\ShadowControl.App\ShadowControl.App.csproj -c Release -r win-x64 --self-contained false

# Launch normally or minimized to system tray
.\src\ShadowControl.App\bin\Release\net8.0-windows\ShadowControl.App.exe
.\src\ShadowControl.App\bin\Release\net8.0-windows\ShadowControl.App.exe --minimized

# Read-only hardware layer diagnostic cross-check
dotnet run --project src\ShadowControl.Probe\ShadowControl.Probe.csproj -c Release --no-build -- --crosscheck
```

## Runtime Data Locations

- User config: `%LocalAppData%\ShadowControl\config.json`
- FlexiKey macro state: `%LocalAppData%\ShadowControl\flexikey.json`
- WebView2 profile cache: `%LocalAppData%\ShadowControl\WebView2\`
- Auto-start registry key: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ShadowControl`
