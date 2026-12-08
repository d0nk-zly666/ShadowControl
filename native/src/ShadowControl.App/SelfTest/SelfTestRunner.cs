using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ShadowControl.App.Config;
using ShadowControl.App.Forms;
using ShadowControl.App.Interop;
using ShadowControl.App.Services;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Services;
using ShadowControl.Hardware.Writers;

namespace ShadowControl.App.SelfTest;

/// <summary>
/// Implements BRIDGE_SPEC.md Section 5 (--self-test) and full end-to-end JS &lt;-&gt; C# verification:
/// - Writes timestamped diagnostics to %TEMP%\shadowcontrol_selftest.log as well as stdout/stderr;
/// - Enforces a 25-second hard watchdog (Environment.Exit(2)) and clean Environment.Exit(0) on pass;
/// - Enables HardwareControlService.DryRun = true (strictly zero hardware/registry/config mutation);
/// - Verifies live read-only hardware snapshot and all safety guardrails in-process;
/// - Initializes offscreen MainForm + WebView2 (with headless Edge + real RpcBridgeRouter loopback fallback
///   ONLY on non-Default isolated CreateDesktop harnesses affected by WebView2Feedback #2005 / 0x80070578),
///   verifies app.init handshake, real hardware DOM hydration (no mock prototype data),
///   traverses all 7 pages + 3 kb sub-tabs, and runs 38 test cases across all 21 core RPC commands;
/// - Prints SELF_TEST_PASS and exits with code 0.
/// </summary>
internal static class SelfTestRunner
{
    public static readonly string LogFilePath = Path.Combine(Path.GetTempPath(), "shadowcontrol_selftest.log");
    private static readonly object LogLock = new();

    private static void Log(string msg, bool isError = false)
    {
        string stamped = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
        lock (LogLock)
        {
            try
            {
                File.AppendAllText(LogFilePath, stamped + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Ignore log file write errors.
            }
        }

        if (isError)
        {
            Console.Error.WriteLine(msg);
            Console.Error.Flush();
        }
        else
        {
            Console.WriteLine(msg);
            Console.Out.Flush();
        }
    }

    public static int Run()
    {
        try
        {
            File.WriteAllText(LogFilePath, string.Empty, Encoding.UTF8);
        }
        catch
        {
            // Ignore reset failure.
        }

        using var hardWatchdog = new System.Threading.Timer(_ =>
        {
            Log("SELF_TEST_FAIL: Hard 25s watchdog timeout reached; forcing exit.", isError: true);
            Environment.Exit(2);
        }, null, TimeSpan.FromSeconds(25), Timeout.InfiniteTimeSpan);

        Log("[SELF-TEST] Starting ShadowControl.App end-to-end verification (DryRun=true)...");

        string tempBaseDir = Path.Combine(
            Path.GetTempPath(),
            "ShadowControl-SelfTest-" + Environment.ProcessId);

        using var hardware = new HardwareControlService { DryRun = true };
        var configStore = new AppConfigStore(tempBaseDir);
        using var controller = new AppHostController(hardware, configStore);

        int exitCode = 1;
        try
        {
            // 1. Cold-start read-only init
            Log("[SELF-TEST] Step 1/4: Cold-start read-only initialization...");
            _ = controller.InitializeReadOnly(windowVisible: false);

            // 2. HardwareControlService DryRun safety guardrail assertions
            Log("[SELF-TEST] Step 2/4: Running HardwareControlService DryRun guardrail assertions...");
            HardwareSnapshot liveSnap = RunHardwareGuardrailAssertions(hardware, controller);

            // 3. End-to-end UI + JS <-> C# RPC verification
            Log("[SELF-TEST] Step 3/4: Launching offscreen MainForm + WebView2 E2E verification...");
            RunUiEndToEndVerification(controller, configStore, liveSnap);

            // 4. DryRun audit log verification
            IReadOnlyList<string> audit = hardware.GetAuditLog();
            Assert(audit.Count >= 25, $"Expected >= 25 DryRun audit log entries, got {audit.Count}.");
            Log($"[SELF-TEST] Step 4/4: DryRun AuditLog entries verified: {audit.Count} (zero live hardware mutations).");

            Log("SELF_TEST_PASS");
            exitCode = 0;
        }
        catch (Exception ex)
        {
            Log($"SELF_TEST_FAIL: {ex}", isError: true);
            exitCode = 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempBaseDir))
                {
                    Directory.Delete(tempBaseDir, recursive: true);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        Environment.Exit(exitCode);
        return exitCode;
    }

    private static HardwareSnapshot RunHardwareGuardrailAssertions(HardwareControlService svc, AppHostController controller)
    {
        Assert(svc.DryRun, "HardwareControlService.DryRun must be true during --self-test.");

        // 2.1 Live read-only hardware snapshot
        HardwareSnapshot snap = svc.ReadFullSnapshot(skipGpuWakeWhenEco: false);
        Assert(snap is not null, "ReadFullSnapshot returned null.");
        Assert(snap!.AppSettings.RawBlob.Length == 4096, $"Expected 4096-byte AppSettings blob, got {snap.AppSettings.RawBlob.Length}.");
        Assert(snap.Fans.Channels.Count >= 2, $"Expected at least 2 fan channels, got {snap.Fans.Channels.Count}.");
        Assert(snap.Display.SupportedFrequenciesHz.Count > 0, "Supported panel refresh frequencies cannot be empty.");

        int cpuTemp = snap.Fans.Channels[0].TemperatureC;
        int cpuRpm = snap.Fans.Channels[0].Rpm;
        int gpuRpm = snap.Fans.Channels[1].Rpm;
        Log(
            $"[SELF-TEST] Live Snapshot OK: ClevoID=0x{snap.AppSettings.ClevoId:X4}, Mode={snap.AppSettings.PowerModeName}, " +
            $"Mux={snap.Mux.CurrentModeName}, Hz={snap.Display.CurrentFrequencyHz}, " +
            $"CPU={cpuTemp}C/{cpuRpm}rpm, GPU={(snap.Gpu.Available ? $"{snap.Gpu.TemperatureC}C/{snap.Gpu.PowerDrawWatts:F1}W" : "N/A")}/{gpuRpm}rpm, " +
            $"Bat={snap.Battery.ChargePercent}% AC={snap.Battery.AcOnline} Flexi=[{snap.FlexiCharger.Status},{snap.FlexiCharger.StartPercent},{snap.FlexiCharger.StopPercent}]");

        // 2.2 Non-monotonic fan curve rejected
        byte[] validCurve = [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];
        byte[] nonMonotonic = [0, 50, 40, 45, 50, 60, 70, 80, 90, 100];
        Assert(!svc.ApplyCustomFanCurve("entertainment", nonMonotonic, validCurve).Ok, "Non-monotonic fan curve must be rejected.");

        // 2.3 90C < 90%, 100C != 100%, and all-zero rejected
        byte[] low90 = [0, 30, 40, 45, 50, 60, 70, 80, 85, 100];
        byte[] low100 = [0, 30, 40, 45, 50, 60, 70, 80, 90, 95];
        byte[] allZero = new byte[10];
        Assert(!svc.ApplyCustomFanCurve("entertainment", low90, validCurve).Ok, "Fan curve with 90°C < 90% must be rejected.");
        Assert(!svc.ApplyCustomFanCurve("entertainment", low100, validCurve).Ok, "Fan curve with 100°C != 100% must be rejected.");
        Assert(!svc.ApplyCustomFanCurve("entertainment", allZero, allZero).Ok, "All-zero fan curve must be rejected.");

        // 2.4 Disabling dGPU while MUX == Discrete (2) rejected
        if (snap.Mux.CurrentMode == 2)
        {
            Assert(!svc.SetGpuEcoDisabled(true).Ok, "Disabling dGPU under Discrete MUX must be rejected.");
        }

        // 2.5 FlexiCharger start >= stop and non-discrete threshold values rejected
        Assert(!svc.SetFlexiCharger("custom", 90, 80).Ok, "FlexiCharger start > stop (90 >= 80) must be rejected.");
        Assert(!svc.SetFlexiCharger("custom", 80, 80).Ok, "FlexiCharger start == stop (80 == 80) must be rejected.");
        Assert(!svc.SetFlexiCharger("custom", 55, 85).Ok, "FlexiCharger non-discrete values (55/85) must be rejected.");

        // 2.6 Out-of-range GPU clock offset rejected or clamped safely
        CommandResult rCoreOor = svc.SetGpuClockOffset(999, 0);
        Assert(!rCoreOor.Ok || rCoreOor.Message.Contains("150"), "Out-of-range Core clock offset (+999 MHz) must be rejected or clamped.");
        CommandResult rMemOor = svc.SetGpuClockOffset(0, 999);
        Assert(!rMemOor.Ok || rMemOor.Message.Contains("300"), "Out-of-range Memory clock offset (+999 MHz) must be rejected or clamped.");

        // 2.7 Unsupported PowerSaving mode, illegal fan submode combos, and protected PID rejected
        Assert(!svc.SetPowerMode("powersaving").Ok, "Unsupported powersaving mode must be rejected.");
        Assert(!svc.SetFanStrategy("entertainment", "turbo", false, 0).Ok, "Turbo fan in entertainment mode must be rejected.");
        Assert(!svc.SetFanStrategy("performance", "iqst", false, 0).Ok, "IQST fan in performance mode must be rejected.");
        Assert(!svc.KillGpuProcess(4).Ok, "Killing protected System PID 4 must be rejected.");

        // 2.8 Valid DryRun write smoke checks + regression guards
        Assert(svc.SetPowerMode("entertainment").Ok, "DryRun SetPowerMode('entertainment') must pass.");
        Assert(svc.SetPowerMode("quiet").Ok, "DryRun SetPowerMode('quiet') must pass.");
        Assert(svc.ApplyCustomFanCurve("entertainment", validCurve, validCurve).Ok, "DryRun ApplyCustomFanCurve(valid) must pass.");

        // 2.9 Regression: performance + auto with silentOpt=null (tray/automation path) must pass
        CommandResult rPerfAutoNullSilent = controller.SetFanStrategyAndSync("performance", "auto", silentOpt: null, autoOffsetOpt: null, windowVisible: false);
        Assert(rPerfAutoNullSilent.Ok, $"Regression failed: performance + auto (silentOpt=null) rejected: {rPerfAutoNullSilent.Message}");

        // 2.10 Regression: fan.resetDefault supports optional target mode without touching active EC fan
        CommandResult rResetTargetMode = controller.ResetFanToAutoAndSync(allModes: false, mode: "quiet", windowVisible: false);
        Assert(rResetTargetMode.Ok, $"Regression failed: ResetFanToAutoAndSync(allModes=false, mode='quiet') failed: {rResetTargetMode.Message}");

        // 2.11 Regression: WriteCommandPolicy blocks cmd 121 sub 0x19 CPU OC bit (0x80) and PowerSaving (1)
        AssertThrows<InvalidOperationException>(
            () => WriteCommandPolicy.EnsureAllowedDsmWrite(121, [0x82, 0x00, 0x00, 0x19]),
            "WriteCommandPolicy must block cmd 121 sub 0x19 with CPU OC bit 0x80 (0x82).");
        AssertThrows<InvalidOperationException>(
            () => WriteCommandPolicy.EnsureAllowedDsmWrite(121, [0x01, 0x00, 0x00, 0x19]),
            "WriteCommandPolicy must block cmd 121 sub 0x19 PowerSaving (1).");

        // 2.12 Regression: _hwWriteVersion stale telemetry guard increments across writes and invalidates stale snapshots
        long verBefore = controller.HardwareWriteVersion;
        Assert(controller.IsSnapshotFresh(verBefore), "Snapshot version before write must initially be fresh.");
        Assert(controller.SetFanStrategyAndSync("entertainment", "max", false, 0, windowVisible: false).Ok,
            "DryRun SetFanStrategyAndSync('entertainment','max') must pass.");
        long verAfter = controller.HardwareWriteVersion;
        Assert(verAfter > verBefore, $"HardwareWriteVersion must increment across writes ({verBefore} -> {verAfter}).");
        Assert(!controller.IsSnapshotFresh(verBefore), "Stale version captured before write must be rejected by IsSnapshotFresh.");
        Assert(controller.IsSnapshotFresh(verAfter), "Fresh version captured after write must be accepted.");

        // 2.13 Regression: SetPowerModeAndSync automatically links target mode's remembered fan strategy & custom curve
        controller.Config.FanSub["performance"] = "custom";
        int auditBeforeModeLink = svc.GetAuditLog().Count;
        Assert(controller.SetPowerModeAndSync("performance", windowVisible: false).Ok,
            "DryRun SetPowerModeAndSync('performance') with remembered custom fan must pass.");
        var linkedLogs = svc.GetAuditLog().Skip(auditBeforeModeLink).ToArray();
        Assert(linkedLogs.Any(l => l.Contains("SetPowerMode(performance)", StringComparison.OrdinalIgnoreCase)),
            "SetPowerModeAndSync must emit SetPowerMode(performance).");
        Assert(linkedLogs.Any(l => l.Contains("SetFanStrategy", StringComparison.OrdinalIgnoreCase) && l.Contains("custom", StringComparison.OrdinalIgnoreCase)),
            "SetPowerModeAndSync must link remembered custom fan strategy for target mode.");
        Assert(linkedLogs.Any(l => l.Contains("ApplyCustomFanCurve", StringComparison.OrdinalIgnoreCase)),
            "SetPowerModeAndSync must apply remembered 10-point custom curve when target fan subMode is custom.");
        controller.Config.FanSub["performance"] = "auto";

        // 2.14 Offscreen OsdOverlayForm construction & dark/light 150% DPI bitmap rendering (never displayed on screen)
        RunOsdOffscreenAssertions();

        // 2.15 Dual-mode EcHotkeyService (Mode A direct Q-Event routing + Mode B ReadAppSettingsQuick mirror)
        RunEcHotkeyAssertions(controller, svc, snap);

        Log("[SELF-TEST] HardwareControlService DryRun guardrail, race, fan-link, OSD & EcHotkey assertions OK (34/34).");
        return snap;
    }

    private static void RunOsdOffscreenAssertions()
    {
        using var osd = new OsdOverlayForm();
        OsdPayload[] samples =
        [
            OsdFactory.ForPowerMode("performance", 165, "custom", "FN+3"),
            OsdFactory.ForFanStrategy("entertainment", "max", "FN+1"),
            OsdFactory.ForKeyboardBacklight(3, (200, 0, 0), "entertainment", "FN+BKSP"),
            OsdFactory.ForLockKey("caps", true, "entertainment"),
        ];

        foreach (string theme in new[] { "dark", "light" })
        {
            foreach (OsdPayload p in samples)
            {
                using Bitmap bmp = OsdOverlayForm.RenderOsdBitmap(p, theme, dpiScale: 1.5f, countdownProgress: 0.72f);
                Assert(bmp.Width > 400 && bmp.Height > 120, $"Unexpected OSD bitmap size {bmp.Width}x{bmp.Height}.");
                Assert(bmp.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppPArgb,
                    "OSD bitmap must use 32bpp premultiplied ARGB for UpdateLayeredWindow.");
                Color corner = bmp.GetPixel(0, 0);
                Color center = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
                Assert(corner.A == 0, $"Outer OSD margin pixel must be transparent (got A={corner.A}).");
                Assert(center.A > 200, $"Center OSD card pixel must be opaque (got A={center.A}).");
            }
        }
    }

    private static void RunEcHotkeyAssertions(
        AppHostController controller,
        HardwareControlService hw,
        HardwareSnapshot liveSnap)
    {
        // Live ReadAppSettingsQuick() parity check (zero GPU wake, ~0.3ms)
        AppSettingsSnapshot quick = hw.ReadAppSettingsQuick();
        Assert(quick.ClevoId == liveSnap.AppSettings.ClevoId && quick.PowerMode == liveSnap.AppSettings.PowerMode,
            $"ReadAppSettingsQuick parity mismatch (ClevoId=0x{quick.ClevoId:X4}, PowerMode={quick.PowerMode}).");

        var osds = new List<OsdPayload>();
        int toggleWindowCount = 0;
        int showWindowCount = 0;
        long fakeClockMs = 10_000;

        using var svc = new EcHotkeyService(
            controller,
            isWindowVisible: () => false,
            onToggleMainWindow: () => toggleWindowCount++,
            onShowMainWindow: () => showWindowCount++,
            onShowOsd: payload => osds.Add(payload),
            isVendorRunningProbe: () => true,
            clockMs: () => fakeClockMs);

        // Mode B coexistence guard: when vendor service is running, NEVER contend for IOCTL 0x00322404
        svc.Start();
        svc.ReconcileOperationMode();
        Assert(svc.CurrentOperationMode == HotkeyOperationMode.CoexistenceMirror && !svc.IsMonitorActive,
            "Mode B must stay in CoexistenceMirror and never activate AcpiBridgeNotifyMonitor while vendor service runs.");
        svc.Stop();

        // Mode A: Fn+3 (0x59) cycles performance -> entertainment -> quiet -> performance with debounce
        Assert(controller.SetPowerModeAndSync("performance", windowVisible: false).Ok, "Seed performance mode for hotkey test.");
        osds.Clear();

        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.PowerModeCycle), "Fn+3 (0x59) #1 must dispatch.");
        Assert(controller.CurrentMode == "entertainment", $"Expected entertainment after Fn+3 #1, got {controller.CurrentMode}.");
        Assert(osds.Count == 1 && osds[^1].Title == "娱乐模式", "Fn+3 #1 must emit entertainment OSD.");

        // Inside 400ms debounce window: must be suppressed
        fakeClockMs += 200;
        Assert(!svc.HandleEcNotifyCode(EcNotifyCodes.PowerModeCycle), "Fn+3 within 400ms debounce must be suppressed.");
        Assert(controller.CurrentMode == "entertainment", "Suppressed Fn+3 must not change mode.");

        // Past debounce + loopback guard: entertainment -> quiet -> performance
        fakeClockMs += 700;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.PowerModeCycle), "Fn+3 #2 must dispatch.");
        Assert(controller.CurrentMode == "quiet", $"Expected quiet after Fn+3 #2, got {controller.CurrentMode}.");
        Assert(osds[^1].Title == "安静模式", "Fn+3 #2 must emit quiet OSD.");

        fakeClockMs += 700;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.PowerModeCycle), "Fn+3 #3 must dispatch.");
        Assert(controller.CurrentMode == "performance", $"Expected performance after Fn+3 #3, got {controller.CurrentMode}.");
        Assert(osds[^1].Title == "性能模式", "Fn+3 #3 must emit performance OSD.");

        // Mode A: Fn+1 (0x8F FanModeMax / 0x70 FanModeAuto) — EC hardware already switched;
        // sync ONLY AppSettings[0x405] mirror inside ExecuteHardwareWrite with ZERO DSM/EC write commands!
        int auditBeforeFanNotify = hw.GetAuditLog().Count;
        long verBeforeFanNotify = controller.HardwareWriteVersion;
        fakeClockMs += 300;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.FanModeMax), "Fn+1 Max (0x8F) must sync & emit OSD.");
        Assert(controller.CurrentFanSub == "max" && osds[^1].Title.Contains("最大", StringComparison.Ordinal),
            "Fn+1 Max (0x8F) must sync max fan sub & emit Max Fan OSD.");
        Assert(controller.HardwareWriteVersion > verBeforeFanNotify,
            "Fn+1 Max (0x8F) must run mirror sync inside ExecuteHardwareWrite to prevent 1s poll race.");
        var fanMaxLogs = hw.GetAuditLog().Skip(auditBeforeFanNotify).ToArray();
        Assert(fanMaxLogs.Count(l => l.Contains("SyncEcFanModeMirror", StringComparison.OrdinalIgnoreCase) && l.Contains("0x405]=1", StringComparison.OrdinalIgnoreCase)) == 1,
            "Fn+1 Max (0x8F) must write pure AppSettings[0x405]=1 mirror.");
        Assert(!fanMaxLogs.Any(l => l.Contains("DSM", StringComparison.OrdinalIgnoreCase) || l.Contains("SetFanStrategy", StringComparison.OrdinalIgnoreCase) || l.Contains("SetFanDuty", StringComparison.OrdinalIgnoreCase)),
            "Fn+1 Max (0x8F) must NOT emit any DSM/EC fan write commands.");

        int auditBeforeFanAuto = hw.GetAuditLog().Count;
        fakeClockMs += 300;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.FanModeAuto), "Fn+1 Auto (0x70) must sync & emit OSD.");
        Assert(controller.CurrentFanSub == "auto" && osds[^1].Title.Contains("自动", StringComparison.Ordinal),
            "Fn+1 Auto (0x70) must sync auto fan sub & emit Auto Fan OSD.");
        var fanAutoLogs = hw.GetAuditLog().Skip(auditBeforeFanAuto).ToArray();
        Assert(fanAutoLogs.Count(l => l.Contains("SyncEcFanModeMirror", StringComparison.OrdinalIgnoreCase) && l.Contains("0x405]=0", StringComparison.OrdinalIgnoreCase)) == 1,
            "Fn+1 Auto (0x70) must write pure AppSettings[0x405]=0 mirror.");
        Assert(!fanAutoLogs.Any(l => l.Contains("DSM", StringComparison.OrdinalIgnoreCase) || l.Contains("SetFanStrategy", StringComparison.OrdinalIgnoreCase) || l.Contains("SetFanDuty", StringComparison.OrdinalIgnoreCase)),
            "Fn+1 Auto (0x70) must NOT emit any DSM/EC fan write commands.");

        // Mode A: Fn+ESC (0x95) toggles window with debounce
        fakeClockMs += 600;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.OpenControlCenter), "Fn+ESC (0x95) must invoke window toggle.");
        Assert(toggleWindowCount == 1, "Fn+ESC must increment toggleWindowCount once.");
        fakeClockMs += 150;
        Assert(!svc.HandleEcNotifyCode(EcNotifyCodes.OpenControlCenter), "Fn+ESC inside debounce must be ignored.");
        Assert(toggleWindowCount == 1, "Debounced Fn+ESC must not double-toggle.");

        // Mode A: Keyboard backlight hotkeys (software-dispatched + 4-segment OSD)
        int startBri = controller.CurrentKbBrightness;
        fakeClockMs += 300;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.KeyboardBacklightDown), "KB Down (0x20) must dispatch.");
        Assert(controller.CurrentKbBrightness == Math.Max(0, startBri - 1) && osds[^1].StepCount == 4,
            "KB Down must decrement brightness and emit 4-step OSD.");

        fakeClockMs += 300;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.KeyboardBacklightToggle), "KB Toggle (0x3F) must dispatch.");
        fakeClockMs += 300;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.KeyboardBacklightColorCycle), "KB RGB Cycle (0x39) must dispatch.");

        // Mode A: Pure OSD-only lock key (zero writes) + hardware-toggled TouchPad/Camera (pure AppSettings mirror, zero DSM writes)
        int auditBeforeCapsOnly = hw.GetAuditLog().Count;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.CapsLockOnOsd), "CapsLock ON (0xCA) must emit OSD.");
        Assert(hw.GetAuditLog().Count == auditBeforeCapsOnly, "CapsLock OSD-only event must issue zero writes.");

        int auditBeforeToggleMirror = hw.GetAuditLog().Count;
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.TouchPadOff), "TouchPad OFF (0xFC) must sync mirror & emit OSD.");
        Assert(svc.HandleEcNotifyCode(EcNotifyCodes.CameraOn), "Camera ON (0xF7) must sync mirror & emit OSD.");
        var toggleMirrorLogs = hw.GetAuditLog().Skip(auditBeforeToggleMirror).ToArray();
        Assert(toggleMirrorLogs.Any(l => l.Contains("SyncEcToggleMirror", StringComparison.OrdinalIgnoreCase) && l.Contains("touchpad", StringComparison.OrdinalIgnoreCase)),
            "TouchPad OFF (0xFC) must sync pure AppSettings[0x10A] mirror.");
        Assert(toggleMirrorLogs.Any(l => l.Contains("SyncEcToggleMirror", StringComparison.OrdinalIgnoreCase) && l.Contains("camera", StringComparison.OrdinalIgnoreCase)),
            "Camera ON (0xF7) must sync pure AppSettings[0x106] mirror.");
        Assert(!toggleMirrorLogs.Any(l => l.Contains("DSM", StringComparison.OrdinalIgnoreCase) || l.Contains("SetPreference", StringComparison.OrdinalIgnoreCase)),
            "TouchPad/Camera EC hardware events must NOT emit DSM/EC write commands.");

        // Mode B: External AppSettings diffing & own-write suppression
        osds.Clear();
        var baseSnap = new AppSettingsSnapshot
        {
            PowerMode = 3,
            FanMode = 0,
            KeyboardBrightness = 3,
            KeyboardColorSlots = [new KeyboardColorSlot(200, 0, 0, 1)],
            FnLockRaw = 2,
            WinKeyFlag = 1,
            CameraEnabled = 1,
            TouchPadEnabled = 1,
        };
        // Cold baseline must NEVER pop OSD
        Assert(!svc.ProcessExternalAppSettingsSample(baseSnap), "Mode B cold baseline must never pop OSD.");
        Assert(osds.Count == 0, "Zero OSDs expected after Mode B cold baseline.");

        // Simulate our own write bumping HardwareWriteVersion -> must re-baseline silently without OSD
        Assert(controller.SetPowerModeAndSync("quiet", windowVisible: false).Ok, "Internal write bumps HardwareWriteVersion.");
        var quietSnap = new AppSettingsSnapshot
        {
            PowerMode = 0,
            FanMode = 0,
            KeyboardBrightness = 3,
            KeyboardColorSlots = [new KeyboardColorSlot(200, 0, 0, 1)],
            FnLockRaw = 2,
            WinKeyFlag = 1,
            CameraEnabled = 1,
            TouchPadEnabled = 1,
        };
        Assert(!svc.ProcessExternalAppSettingsSample(quietSnap),
            "Mode B must silently re-baseline changes caused by ShadowControl's own HardwareWriteVersion.");
        Assert(osds.Count == 0, "Zero OSDs expected for own internal writes in Mode B.");

        // External vendor PowerMode + RefreshRate change (HardwareWriteVersion unchanged) -> MUST sync & pop OSD with updated Hz
        var extPerfSnap = new AppSettingsSnapshot
        {
            PowerMode = 2,
            FanMode = 0,
            CurrentRefreshRateHz = 60,
            KeyboardBrightness = 3,
            KeyboardColorSlots = [new KeyboardColorSlot(200, 0, 0, 1)],
            FnLockRaw = 2,
            WinKeyFlag = 1,
            CameraEnabled = 1,
            TouchPadEnabled = 1,
        };
        Assert(svc.ProcessExternalAppSettingsSample(extPerfSnap), "Mode B must detect external PowerMode change.");
        Assert(controller.CurrentMode == "performance" && controller.CurrentRefreshHz == 60 &&
               osds.Count == 1 && osds[^1].Title == "性能模式" && osds[^1].Badge.Contains("60 Hz", StringComparison.Ordinal),
            "Mode B external PowerMode change must sync mode + CurrentRefreshRateHz & emit Performance 60 Hz OSD.");

        // External vendor FanMode change (Max) -> MUST sync & pop Fan OSD
        var extFanMaxSnap = new AppSettingsSnapshot
        {
            PowerMode = 2,
            FanMode = 1,
            KeyboardBrightness = 3,
            KeyboardColorSlots = [new KeyboardColorSlot(200, 0, 0, 1)],
            FnLockRaw = 2,
            WinKeyFlag = 1,
            CameraEnabled = 1,
            TouchPadEnabled = 1,
        };
        Assert(svc.ProcessExternalAppSettingsSample(extFanMaxSnap), "Mode B must detect external FanMode change.");
        Assert(controller.CurrentFanSub == "max" && osds.Count == 2 && osds[^1].Title.Contains("最大", StringComparison.Ordinal),
            "Mode B external FanMode change must sync controller & emit Max Fan OSD.");

        // Re-sync controller state back to live snapshot before Step 3 UI hydration
        _ = controller.CaptureAndPublishTelemetry(windowVisible: false, publishEvent: false, reconcileColdStartOnly: true);
    }

    private static void RunUiEndToEndVerification(
        AppHostController controller,
        AppConfigStore configStore,
        HardwareSnapshot liveSnap)
    {
        string selfTestProfileDir = Path.Combine(configStore.AppDataDirectory, "WebView2-SelfTest");
        using var form = new MainForm(
            controller,
            startMinimized: false,
            selfTestMode: true,
            webViewUserDataFolderOverride: selfTestProfileDir);

        Exception? fatalError = null;
        bool appInitDone = false;
        bool verifyStarted = false;

        form.WebViewInitialized += () => Log("[SELF-TEST] Native WebView2 initialized and navigated to https://shadowcontrol.local/index.html.");

        form.WebViewInitFailed += ex =>
        {
            fatalError = ex;
            form.BeginInvoke(() => form.Close());
        };

        form.Router.AppInitCompleted += () =>
        {
            appInitDone = true;
            if (verifyStarted)
            {
                return;
            }
            verifyStarted = true;
            Log("[SELF-TEST] Frontend app.init handshake received via native WebView2.");

            _ = form.InvokeOnUiThreadAsync(async () =>
            {
                try
                {
                    await VerifyInsideNativeWebViewAsync(form, liveSnap);
                }
                catch (Exception ex)
                {
                    fatalError = ex;
                }
                finally
                {
                    form.Close();
                }
            });
        };

        using var timeoutTimer = new System.Windows.Forms.Timer { Interval = 18000 };
        timeoutTimer.Tick += (_, _) =>
        {
            timeoutTimer.Stop();
            fatalError ??= new TimeoutException(appInitDone
                ? "Timed out waiting for native WebView2 E2E DOM & RPC verification."
                : "Timed out waiting for frontend app.init handshake.");
            form.Close();
        };
        timeoutTimer.Start();

        Application.Run(form);
        timeoutTimer.Stop();

        if (fatalError is COMException comEx && comEx.HResult == unchecked((int)0x80070578))
        {
            string desktopName = Win32Native.GetCurrentDesktopName();
            if (!string.IsNullOrWhiteSpace(desktopName) && !desktopName.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                Log($"[SELF-TEST] Detected isolated non-Default desktop '{desktopName}' hitting WebView2Feedback #2005 (0x80070578); running real headless Edge + in-process RpcBridgeRouter E2E verification...");
                RunHeadlessEdgeLoopbackVerification(controller, configStore, liveSnap);
                return;
            }
        }

        if (fatalError is not null)
        {
            ExceptionDispatchInfo.Capture(fatalError).Throw();
        }

        Assert(appInitDone, "Frontend app.init handshake did not complete.");
    }

    private static async Task VerifyInsideNativeWebViewAsync(MainForm form, HardwareSnapshot liveSnap)
    {
        var core = form.CoreWebView ?? throw new InvalidOperationException("CoreWebView2 is null after app.init.");
        string script = BuildSharedEndToEndJs(liveSnap, postReportUrl: null);
        _ = await core.ExecuteScriptAsync(script);

        string? resultJson = null;
        for (int attempt = 0; attempt < 260; attempt++)
        {
            await Task.Delay(50);
            string poll = await core.ExecuteScriptAsync("window.__scE2eResult");
            if (!string.IsNullOrWhiteSpace(poll) && poll != "null")
            {
                resultJson = poll;
                break;
            }
        }

        Assert(!string.IsNullOrWhiteSpace(resultJson), "Timed out waiting for native WebView2 E2E script result.");
        AssertEndToEndJsonResult(resultJson!, liveSnap, transportLabel: "native WebView2");
    }

    /// <summary>
    /// Isolated-desktop fallback (only triggered on custom CreateDesktop harnesses where WebView2 throws 0x80070578):
    /// serves the exact packaged ui\index.html to real Microsoft Edge (--headless=new) wired directly to our real
    /// RpcBridgeRouter + AppHostController + HardwareControlService (DryRun=true).
    /// </summary>
    private static void RunHeadlessEdgeLoopbackVerification(
        AppHostController controller,
        AppConfigStore configStore,
        HardwareSnapshot liveSnap)
    {
        string uiPath = Path.Combine(AppContext.BaseDirectory, "ui", "index.html");
        Assert(File.Exists(uiPath), $"Packaged UI file not found: {uiPath}");

        string? edgePath = new[]
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        }.FirstOrDefault(File.Exists);
        Assert(!string.IsNullOrWhiteSpace(edgePath), "Microsoft Edge executable not found for isolated-desktop self-test.");

        int port = GetFreeLoopbackPort();
        string baseUrl = $"http://127.0.0.1:{port}/";
        string rawHtml = File.ReadAllText(uiPath, Encoding.UTF8);

        var hostAdapter = new LoopbackHostWindowActions();
        var router = new RpcBridgeRouter(controller, hostAdapter);
        bool appInitReceived = false;
        router.AppInitCompleted += () => appInitReceived = true;

        void OnTelemetryUpdated(object payload)
        {
            hostAdapter.PostJsonMessage(new { type = "telemetry", data = payload });
        }
        controller.TelemetryUpdated += OnTelemetryUpdated;

        string e2eRunner = BuildSharedEndToEndJs(liveSnap, postReportUrl: "/__selftest_report");
        string shimScript = BuildLoopbackWebViewShim(e2eRunner);

        int headCloseIdx = rawHtml.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        Assert(headCloseIdx > 0, "Invalid ui\\index.html: missing </head> tag.");
        string servedHtml = rawHtml.Insert(headCloseIdx, shimScript);

        var reportTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl);
        listener.Start();

        using var serverCts = new CancellationTokenSource();
        Task serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        string path = ctx.Request.Url?.AbsolutePath ?? "/";
                        if (path == "/" || path == "/index.html")
                        {
                            Log("[SELF-TEST] Loopback HTTP: served ui\\index.html to headless Edge.");
                            byte[] bytes = Encoding.UTF8.GetBytes(servedHtml);
                            ctx.Response.ContentType = "text/html; charset=utf-8";
                            ctx.Response.ContentLength64 = bytes.Length;
                            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
                            ctx.Response.Close();
                            return;
                        }

                        if (path == "/__webview_msg" && ctx.Request.HttpMethod == "POST")
                        {
                            using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                            string rawBody = await sr.ReadToEndAsync().ConfigureAwait(false);

                            // Mirror CoreWebView2.WebMessageReceivedEventArgs.WebMessageAsJson envelope
                            string webMessageAsJson = JsonSerializer.Serialize(rawBody);
                            await router.HandleRawMessageAsync(webMessageAsJson).ConfigureAwait(false);

                            List<string> outgoing = hostAdapter.DrainPendingMessages();
                            string respJson = "[" + string.Join(",", outgoing) + "]";
                            byte[] bytes = Encoding.UTF8.GetBytes(respJson);
                            ctx.Response.ContentType = "application/json; charset=utf-8";
                            ctx.Response.ContentLength64 = bytes.Length;
                            await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
                            ctx.Response.Close();
                            return;
                        }

                        if (path == "/__selftest_report" && ctx.Request.HttpMethod == "POST")
                        {
                            using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                            string reportBody = await sr.ReadToEndAsync().ConfigureAwait(false);
                            Log("[SELF-TEST] Loopback HTTP: received /__selftest_report from headless Edge.");
                            reportTcs.TrySetResult(reportBody);

                            byte[] okBytes = Encoding.UTF8.GetBytes("{\"ok\":true}");
                            ctx.Response.ContentType = "application/json; charset=utf-8";
                            ctx.Response.ContentLength64 = okBytes.Length;
                            await ctx.Response.OutputStream.WriteAsync(okBytes).ConfigureAwait(false);
                            ctx.Response.Close();
                            return;
                        }

                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                    }
                    catch
                    {
                        try { ctx.Response.Close(); } catch { }
                    }
                });
            }
        });

        string edgeProfileDir = Path.Combine(configStore.AppDataDirectory, "EdgeHeadless-SelfTest");
        Directory.CreateDirectory(edgeProfileDir);

        Process? edgeProc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = edgePath!,
                Arguments = $"--headless=new --disable-gpu --no-first-run --no-default-browser-check --disable-extensions --remote-debugging-port=0 --window-size=1120,700 --user-data-dir=\"{edgeProfileDir}\" \"{baseUrl}index.html\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            edgeProc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch headless Microsoft Edge.");

            bool completed = reportTcs.Task.Wait(TimeSpan.FromSeconds(18));
            Assert(completed, "Timed out waiting for headless Edge E2E test report.");
            Assert(appInitReceived, "Frontend app.init handshake did not reach RpcBridgeRouter.");

            AssertEndToEndJsonResult(reportTcs.Task.Result, liveSnap, transportLabel: "headless Edge + RpcBridgeRouter loopback");
        }
        finally
        {
            controller.TelemetryUpdated -= OnTelemetryUpdated;
            serverCts.Cancel();
            try { listener.Stop(); } catch { }
            if (edgeProc is not null)
            {
                try
                {
                    if (!edgeProc.HasExited)
                    {
                        edgeProc.Kill(entireProcessTree: true);
                        edgeProc.WaitForExit(3000);
                    }
                }
                catch
                {
                    // Ignore process cleanup error.
                }
                edgeProc.Dispose();
            }
            _ = serverTask;
        }
    }

    private static string BuildLoopbackWebViewShim(string e2eScript)
    {
        return $$"""
        <script>
        (function() {
            window.__scSelfTestErrors = [];
            window.addEventListener('error', function(ev) {
                window.__scSelfTestErrors.push('onerror: ' + (ev && ev.message ? ev.message : String(ev)));
            });
            window.addEventListener('unhandledrejection', function(ev) {
                window.__scSelfTestErrors.push('rejection: ' + (ev && ev.reason ? String(ev.reason) : 'unknown'));
            });
            const _origErr = console.error;
            console.error = function() {
                try { window.__scSelfTestErrors.push('console.error: ' + Array.from(arguments).map(String).join(' ')); } catch (_) {}
                if (_origErr) return _origErr.apply(console, arguments);
            };

            const listeners = [];
            window.chrome = window.chrome || {};
            window.chrome.webview = {
                addEventListener: function(type, fn) {
                    if (type === 'message' && typeof fn === 'function') listeners.push(fn);
                },
                removeEventListener: function(type, fn) {
                    const idx = listeners.indexOf(fn);
                    if (idx >= 0) listeners.splice(idx, 1);
                },
                postMessage: function(msg) {
                    const body = typeof msg === 'string' ? msg : JSON.stringify(msg);
                    fetch('/__webview_msg', {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json' },
                        body: body
                    }).then(r => r.json()).then(arr => {
                        if (!Array.isArray(arr)) return;
                        for (const item of arr) {
                            for (const fn of listeners.slice()) {
                                try { fn({ data: item }); } catch (e) { window.__scSelfTestErrors.push('listener: ' + e); }
                            }
                        }
                    }).catch(err => {
                        window.__scSelfTestErrors.push('bridge fetch: ' + err);
                    });
                }
            };

            window.addEventListener('load', function() {
                setTimeout(function() {
                    {{e2eScript}}
                }, 450);
            });
        })();
        </script>
        """;
    }

    private static string BuildSharedEndToEndJs(HardwareSnapshot liveSnap, string? postReportUrl)
    {
        string expectedMux = TelemetryMapper.MapMuxMode(liveSnap.Mux.CurrentMode);
        bool isDiscrete = expectedMux == "discrete";
        string finishBlock = string.IsNullOrWhiteSpace(postReportUrl)
            ? "window.__scE2eResult = finalReport;"
            : $$"""
                window.__scE2eResult = finalReport;
                fetch('{{postReportUrl}}', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify(finalReport)
                });
              """;

        return $$"""
            window.__scE2eResult = null;
            (async function() {
                const sleep = (ms) => new Promise(r => setTimeout(r, ms));
                const failures = [];
                const passed = [];
                try {
                    // Wait up to 5s for applyNativeTelemetry(app.init) to finish hydrating real hardware state.
                    // Initial mock S does not populate S.settings / S.auto; they appear only after applyNativeTelemetry runs.
                    let hydratedFromNative = false;
                    for (let i = 0; i < 50; i++) {
                        if (window.SC && window.SC.S && window.SC.S.settings && window.SC.S.auto &&
                            document.getElementById('view') && document.getElementById('view').children.length > 0) {
                            hydratedFromNative = true;
                            break;
                        }
                        await sleep(100);
                    }
                    await sleep(150);

                    const app = document.getElementById('app');
                    const view = document.getElementById('view');
                    const previewBar = document.querySelector('.preview-bar');
                    const previewHidden = !previewBar || getComputedStyle(previewBar).display === 'none';
                    const procs = (window.SC && window.SC.S && window.SC.S.gpu && Array.isArray(window.SC.S.gpu.wakeProcs))
                        ? window.SC.S.gpu.wakeProcs : [];
                    const hasMockProc = procs.some(p =>
                        (p.name === 'WallpaperEngine.exe' && Number(p.vram) === 184) ||
                        (p.name === 'chrome.exe' && Number(p.vram) === 312));

                    const hydration = {
                        isNative: !!(window.SC && window.SC.isNative),
                        hydratedFromNative: hydratedFromNative,
                        hasApp: !!app,
                        viewChildren: view ? view.children.length : 0,
                        previewHidden: previewHidden,
                        mode: window.SC && window.SC.S ? window.SC.S.mode : null,
                        mux: window.SC && window.SC.S ? window.SC.S.mux : null,
                        refresh: window.SC && window.SC.S ? window.SC.S.refresh : null,
                        batLevel: window.SC && window.SC.S && window.SC.S.bat ? window.SC.S.bat.level : null,
                        hasMockProc: hasMockProc
                    };

                    // Traverse all 7 pages + 3 kb sub-tabs
                    let gpuDiscreteProcRows = -1;
                    let gpuHasOldLabel = false;
                    const routes = [
                        'home', 'fan', 'gpu', 'battery',
                        'kb?tab=backlight', 'kb?tab=prefs', 'kb?tab=flexikey',
                        'auto', 'settings', 'home'
                    ];
                    for (const route of routes) {
                        window.location.hash = '#' + route;
                        await sleep(75);
                        if (route === 'gpu') {
                            gpuDiscreteProcRows = document.querySelectorAll('.gpu-proc-row').length;
                            gpuHasOldLabel = (document.getElementById('view')?.textContent || '').includes('唤醒独显进程');
                        }
                    }

                    // Full 21-command (38 test cases) JS <-> C# RPC round-trip under DryRun = true
                    const call = (cmd, payload) => window.SC.nativeCall(cmd, payload || {}, { silent: true, timeoutMs: 8000 });
                    const check = async (label, cmd, payload, validator) => {
                        try {
                            const res = await call(cmd, payload);
                            if (!res || typeof res.ok !== 'boolean') {
                                failures.push(label + ': invalid response envelope');
                                return;
                            }
                            if (res.message && res.message.includes('不支持的命令')) {
                                failures.push(label + ': UNKNOWN_CMD -> ' + res.message);
                                return;
                            }
                            const err = validator(res);
                            if (err) failures.push(label + ': ' + err + ' (resp=' + JSON.stringify(res) + ')');
                            else passed.push(label);
                        } catch (e) {
                            failures.push(label + ': exception ' + (e && e.message ? e.message : String(e)));
                        }
                    };

                    const validCurve = [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];
                    const badCurve = [0, 60, 40, 45, 50, 60, 70, 80, 90, 100];

                    await check('app.init', 'app.init', {}, r => (!r.ok || !r.data || !r.data.telemetry) ? 'missing telemetry' : null);
                    await check('power.setMode(perf)', 'power.setMode', { mode: 'performance' }, r => !r.ok ? 'expected ok' : null);
                    await check('power.setMode(quiet)', 'power.setMode', { mode: 'quiet' }, r => !r.ok ? 'expected ok' : null);
                    await check('power.setMode(ent)', 'power.setMode', { mode: 'entertainment' }, r => !r.ok ? 'expected ok' : null);
                    await check('fan.setStrategy(auto)', 'fan.setStrategy', { mode: 'entertainment', subMode: 'auto', silent: true, autoOffset: 10 }, r => !r.ok ? 'expected ok' : null);
                    await check('fan.setStrategy(perf-auto)', 'fan.setStrategy', { mode: 'performance', subMode: 'auto' }, r => !r.ok ? 'expected ok' : null);
                    await check('fan.setStrategy(max)', 'fan.setStrategy', { mode: 'entertainment', subMode: 'max', silent: false, autoOffset: 0 }, r => !r.ok ? 'expected ok' : null);
                    await check('fan.applyCurve(valid)', 'fan.applyCurve', { mode: 'entertainment', cpu: validCurve, gpu: validCurve }, r => !r.ok ? 'expected ok' : null);
                    await check('fan.applyCurve(nonMono-reject)', 'fan.applyCurve', { mode: 'entertainment', cpu: badCurve, gpu: validCurve }, r => r.ok ? 'expected reject' : null);
                    await check('fan.savePresets', 'fan.savePresets', { presets: [{ id: 'st1', name: 'SelfTest', user: true, cpu: validCurve, gpu: validCurve }] }, r => !r.ok ? 'expected ok' : null);
                    await check('fan.resetDefault(mode)', 'fan.resetDefault', { allModes: false, mode: 'performance' }, r => !r.ok ? 'expected ok' : null);
                    await check('gpu.setMux(mshybrid)', 'gpu.setMux', { mux: 'mshybrid' }, r => !r.ok ? 'expected ok' : null);
                    await check('gpu.setMux(discrete)', 'gpu.setMux', { mux: 'discrete' }, r => !r.ok ? 'expected ok' : null);
                    await check('gpu.setRefresh(165)', 'gpu.setRefresh', { hz: 165, quietAuto60Hz: true }, r => !r.ok ? 'expected ok' : null);
                    await check('gpu.setRefresh(60)', 'gpu.setRefresh', { hz: 60 }, r => !r.ok ? 'expected ok' : null);
                    await check('gpu.setEcoDisable(guard)', 'gpu.setEcoDisable', { disable: true }, r => ({{(isDiscrete ? "true" : "false")}} && r.ok) ? 'expected reject under discrete' : null);
                    await check('gpu.recover', 'gpu.recover', {}, r => (typeof r.ok !== 'boolean') ? 'bad resp' : null);
                    await check('gpu.killProc(pid4-reject)', 'gpu.killProc', { pid: 4 }, r => r.ok ? 'expected reject for PID 4' : null);
                    await check('gpu.killProc(batch0)', 'gpu.killProc', { pid: 0 }, r => !r.ok ? 'expected ok in DryRun' : null);
                    await check('gpu.setOffset(0/0)', 'gpu.setOffset', { coreMhz: 0, memMhz: 0 }, r => (typeof r.ok !== 'boolean') ? 'bad resp' : null);
                    await check('gpu.setOffset(999-reject)', 'gpu.setOffset', { coreMhz: 999, memMhz: 999 }, r => r.ok ? 'expected reject' : null);
                    await check('battery.setPolicy(80/90)', 'battery.setPolicy', { mode: 'custom', start: 80, stop: 90 }, r => !r.ok ? 'expected ok' : null);
                    await check('battery.setPolicy(90/80-reject)', 'battery.setPolicy', { mode: 'custom', start: 90, stop: 80 }, r => r.ok ? 'expected reject' : null);
                    await check('battery.setOneTimeFull(on)', 'battery.setOneTimeFull', { enabled: true }, r => !r.ok ? 'expected ok' : null);
                    await check('battery.setOneTimeFull(off)', 'battery.setOneTimeFull', { enabled: false }, r => !r.ok ? 'expected ok' : null);
                    await check('kb.setBacklight', 'kb.setBacklight', { color: [200, 0, 0], brightness: 4, sleep: 30, sleepEnabled: true, bootOverride: true }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.set(winLock)', 'prefs.set', { key: 'winLock', enabled: false }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.set(winFnSwap)', 'prefs.set', { key: 'winFnSwap', enabled: false }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.set(fnLock)', 'prefs.set', { key: 'fnLock', enabled: true }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.set(touchpad)', 'prefs.set', { key: 'touchpad', enabled: true }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.set(camera)', 'prefs.set', { key: 'camera', enabled: true }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.set(airplane)', 'prefs.set', { key: 'airplane', enabled: false }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.setSlider(blueLight)', 'prefs.setSlider', { key: 'blueLight', value: 2 }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.setSlider(brightness)', 'prefs.setSlider', { key: 'brightness', value: 50 }, r => !r.ok ? 'expected ok' : null);
                    await check('prefs.setSlider(volume)', 'prefs.setSlider', { key: 'volume', value: 40, muted: false }, r => !r.ok ? 'expected ok' : null);
                    await check('flexikey.saveState', 'flexikey.saveState', { state: { activeProfileId: 'p1', profiles: [] } }, r => !r.ok ? 'expected ok' : null);
                    await check('auto.saveConfig', 'auto.saveConfig', { enabled: true, exitDelaySec: 15, rules: [], onBattery: { quiet: true, hz60: true, kbOff: true }, onAc: { hz165: true, restore: true } }, r => !r.ok ? 'expected ok' : null);
                    await check('app.saveSettings', 'app.saveSettings', { autoStart: false, closeAction: 'tray', theme: 'dark' }, r => !r.ok ? 'expected ok' : null);
                    await check('app.resetAll', 'app.resetAll', {}, r => !r.ok ? 'expected ok' : null);

                    const finalReport = {
                        hydration,
                        routesVisited: routes.length,
                        gpuDiscreteProcRows,
                        gpuHasOldLabel,
                        passedCount: passed.length,
                        failures,
                        jsErrors: Array.isArray(window.__scSelfTestErrors) ? window.__scSelfTestErrors : []
                    };
                    {{finishBlock}}
                } catch (fatal) {
                    const finalReport = {
                        fatal: String(fatal),
                        passedCount: passed.length,
                        failures: failures.concat(['fatal: ' + String(fatal)]),
                        jsErrors: Array.isArray(window.__scSelfTestErrors) ? window.__scSelfTestErrors : []
                    };
                    {{finishBlock}}
                }
            })();
            """;
    }

    private static void AssertEndToEndJsonResult(string json, HardwareSnapshot liveSnap, string transportLabel)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("fatal", out JsonElement fatalEl))
        {
            throw new InvalidOperationException($"JS E2E harness fatal error ({transportLabel}): {fatalEl.GetString()}");
        }

        string expectedMux = TelemetryMapper.MapMuxMode(liveSnap.Mux.CurrentMode);
        int expectedBatLevel = liveSnap.Battery.ChargePercent >= 0 ? liveSnap.Battery.ChargePercent : 0;
        int expectedHz = liveSnap.Display.CurrentFrequencyHz >= 120 ? 165 : 60;

        JsonElement hr = root.GetProperty("hydration");
        Assert(hr.GetProperty("isNative").GetBoolean(), "window.SC.isNative must be true.");
        Assert(hr.GetProperty("hydratedFromNative").GetBoolean(), "applyNativeTelemetry(app.init) did not complete before hydration snapshot.");
        Assert(hr.GetProperty("hasApp").GetBoolean(), "#app element missing in DOM.");
        Assert(hr.GetProperty("viewChildren").GetInt32() > 0, "#view rendered zero children.");
        Assert(hr.GetProperty("previewHidden").GetBoolean(), ".preview-bar must be hidden in Native mode.");
        Assert(!hr.GetProperty("hasMockProc").GetBoolean(), "Prototype mock GPU processes must not remain after live hydration.");
        Assert(hr.GetProperty("mux").GetString() == expectedMux,
            $"Hydrated MUX '{hr.GetProperty("mux").GetString()}' != live '{expectedMux}'.");
        Assert(hr.GetProperty("refresh").GetInt32() == expectedHz,
            $"Hydrated refresh {hr.GetProperty("refresh").GetInt32()} != live {expectedHz}.");
        int hydratedBat = hr.GetProperty("batLevel").GetInt32();
        Assert(Math.Abs(hydratedBat - expectedBatLevel) <= 1,
            $"Hydrated battery level {hydratedBat} != live {expectedBatLevel} (+/-1% drift tolerance).");

        if (expectedMux == "discrete")
        {
            Assert(root.GetProperty("gpuDiscreteProcRows").GetInt32() == 0,
                "GPU process rows should be collapsed/hidden when MUX == discrete.");
            Assert(!root.GetProperty("gpuHasOldLabel").GetBoolean(),
                "Legacy label '唤醒独显进程' should be replaced with '占用独显的程序'.");
        }

        int passedCount = root.GetProperty("passedCount").GetInt32();
        JsonElement failures = root.GetProperty("failures");
        JsonElement jsErrors = root.GetProperty("jsErrors");

        Assert(failures.GetArrayLength() == 0, $"RPC round-trip failures ({transportLabel}): {failures.GetRawText()}");
        Assert(jsErrors.GetArrayLength() == 0, $"JS console/runtime errors ({transportLabel}): {jsErrors.GetRawText()}");
        Assert(passedCount >= 39, $"Expected >= 39 RPC test cases, got {passedCount}.");

        Log($"[SELF-TEST] Real hardware DOM hydration OK via {transportLabel} (mux={expectedMux}, hz={expectedHz}, bat={expectedBatLevel}%, previewBarHidden=true, mockProcs=0).");
        Log($"[SELF-TEST] 7-page + 3 kb sub-tab traversal & 21-command ({passedCount} cases) JS <-> C# RPC round-trips OK (0 errors).");
    }

    private static int GetFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertThrows<TException>(Action action, string message) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException(message);
    }

    private sealed class LoopbackHostWindowActions : IHostWindowActions
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private readonly object _queueLock = new();
        private readonly List<string> _pending = [];

        public bool IsWindowVisible => true;
        public void BeginWindowDrag() { }
        public void MinimizeToTray() { }
        public void CloseOrHideWindow() { }
        public Task<T> InvokeOnUiThreadAsync<T>(Func<T> action) => Task.FromResult(action());

        public void PostJsonMessage(object message)
        {
            string json = JsonSerializer.Serialize(message, JsonOptions);
            lock (_queueLock)
            {
                _pending.Add(json);
            }
        }

        public List<string> DrainPendingMessages()
        {
            lock (_queueLock)
            {
                var copy = new List<string>(_pending);
                _pending.Clear();
                return copy;
            }
        }
    }
}
