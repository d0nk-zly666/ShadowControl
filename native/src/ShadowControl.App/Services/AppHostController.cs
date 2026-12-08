using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ShadowControl.App.Config;
using ShadowControl.App.Forms;
using ShadowControl.App.Interop;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Services;

namespace ShadowControl.App.Services;

/// <summary>
/// Central runtime coordinator bridging HardwareControlService, persistent user config,
/// WebView2 telemetry snapshots, and tray/automation actions.
/// Enforces the Cold-Start Read-Only rule: initialization never writes to hardware.
/// </summary>
internal sealed class AppHostController : IDisposable
{
    private readonly object _stateLock = new();
    private readonly object _hwOpLock = new();
    private long _hwWriteVersion;
    private int _activeHardwareWrites;
    private int _bgRefreshBusy;
    private int _bgRefreshPending;
    private bool _disposed;

    private JsonElement? _flexiKeyState;
    private string? _pendingMux;
    private int _gpuCoreOffsetMhz;
    private int _gpuMemOffsetMhz;
    private bool _liveTurnOffNvFlag;

    public HardwareControlService Hardware { get; }
    public AppConfigStore ConfigStore { get; }
    public AppConfig Config { get; private set; }

    public string CurrentMode { get; private set; } = "entertainment";
    public string CurrentFanSub { get; private set; } = "auto";
    public string CurrentMux { get; private set; } = "discrete";
    public int CurrentRefreshHz { get; private set; } = 165;
    public bool CurrentAcOnline { get; private set; } = true;
    public int CurrentBatteryPercent { get; private set; } = 100;
    public byte CurrentBatStart { get; private set; } = 80;
    public byte CurrentBatStop { get; private set; } = 90;
    public int CurrentKbBrightness { get; private set; } = 4;
    public (byte R, byte G, byte B) CurrentKbColor { get; private set; } = (200, 0, 0);
    public int CurrentKbSleepSeconds { get; private set; } = 30;

    public long HardwareWriteVersion => Volatile.Read(ref _hwWriteVersion);
    public bool IsHardwareWriteInProgress => Volatile.Read(ref _activeHardwareWrites) > 0;

    public event Action<object>? TelemetryUpdated;
    public event Action<string>? ModeChanged;
    public event Action<string>? ThemeChanged;
    public event Action<OsdPayload>? OsdRequested;

    public AppHostController(HardwareControlService hardware, AppConfigStore configStore)
    {
        Hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        ConfigStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        Config = AppConfig.CreateDefault();
    }

    /// <summary>
    /// Cold-start initialization: strictly read-only! Reads config.json, HKCU Run status,
    /// and live hardware snapshot without issuing any EC/WMI/Display/Battery write commands.
    /// </summary>
    public object InitializeReadOnly(bool windowVisible)
    {
        bool firstLaunch = !File.Exists(ConfigStore.ConfigFilePath);
        AppConfig loaded = ConfigStore.LoadConfig();
        loaded.AutoStart = AutoStartManager.IsEnabled();

        if (firstLaunch)
        {
            TelemetryMapper.TrySeedCurvesFromStockXml(loaded);
        }

        lock (_stateLock)
        {
            Config = loaded;
            _flexiKeyState = ConfigStore.LoadFlexiKeyState();
        }

        return CaptureAndPublishTelemetry(windowVisible, publishEvent: false, reconcileColdStartOnly: true)
            ?? new { };
    }

    public bool ShouldSkipGpuWake(bool windowVisible)
    {
        lock (_stateLock)
        {
            bool isMsHybrid = string.Equals(CurrentMux, "mshybrid", StringComparison.OrdinalIgnoreCase);
            if (!isMsHybrid)
            {
                return false;
            }

            bool isQuiet = string.Equals(CurrentMode, "quiet", StringComparison.OrdinalIgnoreCase);
            bool onBattery = !CurrentAcOnline;
            bool ecoDisabled = Config.EcoDisableGpuInQuiet;
            return !windowVisible || isQuiet || onBattery || ecoDisabled;
        }
    }

    public bool IsSnapshotFresh(long versionAtStart)
        => Volatile.Read(ref _activeHardwareWrites) == 0 && Volatile.Read(ref _hwWriteVersion) == versionAtStart;

    public void RequestOsd(OsdPayload payload)
    {
        if (payload is not null)
        {
            OsdRequested?.Invoke(payload);
        }
    }

    private T ExecuteHardwareWrite<T>(Func<T> action)
    {
        Interlocked.Increment(ref _activeHardwareWrites);
        Interlocked.Increment(ref _hwWriteVersion);
        try
        {
            lock (_hwOpLock)
            {
                return action();
            }
        }
        finally
        {
            Interlocked.Increment(ref _hwWriteVersion);
            Interlocked.Decrement(ref _activeHardwareWrites);
        }
    }

    private void ExecuteHardwareWrite(Action action)
    {
        _ = ExecuteHardwareWrite(() =>
        {
            action();
            return true;
        });
    }

    public object? CaptureAndPublishTelemetry(
        bool windowVisible,
        bool publishEvent = true,
        bool reconcileColdStartOnly = false,
        bool dropIfStale = false)
    {
        long versionAtStart = Volatile.Read(ref _hwWriteVersion);
        if (dropIfStale && Volatile.Read(ref _activeHardwareWrites) > 0)
        {
            return null;
        }

        bool skipGpu = ShouldSkipGpuWake(windowVisible);
        HardwareSnapshot snap = Hardware.ReadFullSnapshot(skipGpuWakeWhenEco: skipGpu);

        if (dropIfStale && !IsSnapshotFresh(versionAtStart))
        {
            return null;
        }

        // Re-check with actual live MUX/mode/AC from snapshot before touching NVML process enumeration
        string liveMode = TelemetryMapper.MapPowerMode(snap.AppSettings.PowerMode);
        string liveMux = TelemetryMapper.MapMuxMode(snap.Mux.CurrentMode);
        bool liveEcoSkip = liveMux == "mshybrid" &&
            (!windowVisible || liveMode == "quiet" || !snap.Battery.AcOnline || snap.AppSettings.TurnOffNvFlag != 0 || Config.EcoDisableGpuInQuiet);

        IReadOnlyList<GpuProcessInfo> gpuProcs = (liveMux == "mshybrid" && !liveEcoSkip && snap.Gpu.Available)
            ? Hardware.GetGpuRunningProcesses()
            : Array.Empty<GpuProcessInfo>();

        SystemAudioDisplayState audioDisp = Hardware.ReadAudioDisplayState();
        HashSet<string> runningExes = Win32Native.GetRunningProcessExeNames();
        bool fnKeyRunning = runningExes.Contains("FnKey.exe") || runningExes.Contains("FnKey");

        if (dropIfStale && !IsSnapshotFresh(versionAtStart))
        {
            return null;
        }

        string? prevMode;
        object payload;

        lock (_stateLock)
        {
            if (dropIfStale && !IsSnapshotFresh(versionAtStart))
            {
                return null;
            }

            prevMode = CurrentMode;
            CurrentMode = liveMode;
            CurrentMux = liveMux;
            _liveTurnOffNvFlag = snap.AppSettings.TurnOffNvFlag != 0;
            CurrentRefreshHz = snap.Display.CurrentFrequencyHz >= 120 ? 165 : 60;
            CurrentAcOnline = snap.Battery.AcOnline;
            CurrentBatteryPercent = snap.Battery.ChargePercent >= 0 ? snap.Battery.ChargePercent : 100;

            if (snap.FlexiCharger.StartPercent > 0)
            {
                CurrentBatStart = snap.FlexiCharger.StartPercent;
            }
            if (snap.FlexiCharger.StopPercent > 0)
            {
                CurrentBatStop = snap.FlexiCharger.StopPercent;
            }

            if (reconcileColdStartOnly && Config.Battery.OneTimeFull && snap.FlexiCharger.Status != 0 && snap.FlexiCharger.StopPercent is > 0 and < 100)
            {
                // Firmware already restored threshold across reboot; sync flag without writing hardware.
                Config.Battery.OneTimeFull = false;
            }

            bool liveIqst = snap.AppSettings.FanIqstEnabled != 0;
            CurrentFanSub = snap.AppSettings.FanMode switch
            {
                1 => "max",
                6 => "custom",
                0 when liveMode == "performance" && snap.AppSettings.FanTurboEnabled != 0 => "turbo",
                0 when liveMode == "entertainment" && liveIqst => "iqst",
                _ => "auto",
            };
            Config.FanSub[liveMode] = CurrentFanSub;

            KeyboardColorSlot slot0 = snap.AppSettings.KeyboardColorSlots.Count > 0
                ? snap.AppSettings.KeyboardColorSlots[0]
                : new KeyboardColorSlot(200, 0, 0, 1);
            CurrentKbColor = (slot0.R, slot0.G, slot0.B);
            CurrentKbBrightness = Math.Clamp((int)snap.AppSettings.KeyboardBrightness, 0, 4);
            CurrentKbSleepSeconds = snap.AppSettings.KeyboardSleepSeconds;
            if (CurrentKbSleepSeconds > 0)
            {
                Config.LastKeyboardSleepSeconds = CurrentKbSleepSeconds;
            }

            if (_pendingMux is not null && string.Equals(_pendingMux, liveMux, StringComparison.OrdinalIgnoreCase))
            {
                _pendingMux = null;
            }

            payload = TelemetryMapper.BuildTelemetryPayload(
                snap,
                audioDisp,
                gpuProcs,
                Config,
                _flexiKeyState,
                _pendingMux,
                _gpuCoreOffsetMhz,
                _gpuMemOffsetMhz,
                fnKeyRunning,
                liveEcoSkip);
        }

        if (!string.Equals(prevMode, liveMode, StringComparison.OrdinalIgnoreCase))
        {
            ModeChanged?.Invoke(liveMode);
        }

        if (publishEvent)
        {
            TelemetryUpdated?.Invoke(payload);
        }

        // Runtime-only (never on cold start): check OneTimeFull >= 99% completion
        if (!reconcileColdStartOnly)
        {
            TryCheckOneTimeFullCompletion(snap, windowVisible);
        }

        return payload;
    }

    public void TryCheckOneTimeFullCompletion(HardwareSnapshot? existingSnap = null, bool windowVisible = false)
    {
        bool shouldRestore;
        string restoreMode;
        byte restoreStart;
        byte restoreStop;

        lock (_stateLock)
        {
            if (!Config.Battery.OneTimeFull)
            {
                return;
            }

            int pct = existingSnap?.Battery.ChargePercent ?? CurrentBatteryPercent;
            bool ac = existingSnap?.Battery.AcOnline ?? CurrentAcOnline;
            shouldRestore = (pct >= 99) || !ac;
            restoreMode = Config.Battery.PreOneTimeMode;
            restoreStart = Config.Battery.PreOneTimeStart;
            restoreStop = Config.Battery.PreOneTimeStop;
        }

        if (!shouldRestore)
        {
            return;
        }

        ExecuteHardwareWrite(() =>
        {
            lock (_stateLock)
            {
                if (!Config.Battery.OneTimeFull)
                {
                    return;
                }
            }

            CommandResult res = Hardware.SetFlexiCharger(restoreMode, restoreStart, restoreStop);
            if (res.Ok)
            {
                lock (_stateLock)
                {
                    Config.Battery.OneTimeFull = false;
                    Config.Battery.Mode = restoreMode;
                    AppendAutoLogLocked("单次满充结束", $"恢复 {restoreStart}–{restoreStop}%");
                    SaveConfigIfNotDryRun();
                }
            }
        });

        ScheduleTelemetryRefresh(windowVisible);
    }

    /// <summary>
    /// Synchronizes cached state when an external OEM service (e.g. FnKey.exe in Coexistence Mode B)
    /// modifies AppSettings[0x101] PowerMode or AppSettings[0x405] FanMode outside our process.
    /// </summary>
    public (bool ModeChangedExternally, bool FanChangedExternally, string Mode, string FanSub) SyncExternalAppSettings(
        AppSettingsSnapshot appSnap,
        bool windowVisible)
    {
        ArgumentNullException.ThrowIfNull(appSnap);
        string extMode = TelemetryMapper.MapPowerMode(appSnap.PowerMode);
        bool extIqst = appSnap.FanIqstEnabled != 0;
        string extFan = appSnap.FanMode switch
        {
            1 => "max",
            6 => "custom",
            0 when extMode == "performance" && appSnap.FanTurboEnabled != 0 => "turbo",
            0 when extMode == "entertainment" && extIqst => "iqst",
            _ => "auto",
        };

        bool modeChanged;
        bool fanChanged;
        lock (_stateLock)
        {
            modeChanged = !string.Equals(CurrentMode, extMode, StringComparison.OrdinalIgnoreCase);
            fanChanged = !string.Equals(CurrentFanSub, extFan, StringComparison.OrdinalIgnoreCase);
            CurrentMode = extMode;
            CurrentFanSub = extFan;
            Config.FanSub[extMode] = extFan;
            if (appSnap.CurrentRefreshRateHz is >= 48 and <= 240)
            {
                CurrentRefreshHz = appSnap.CurrentRefreshRateHz >= 120 ? 165 : 60;
            }
            CurrentKbBrightness = Math.Clamp((int)appSnap.KeyboardBrightness, 0, 4);
            if (appSnap.KeyboardColorSlots.Count > 0)
            {
                KeyboardColorSlot s0 = appSnap.KeyboardColorSlots[0];
                CurrentKbColor = (s0.R, s0.G, s0.B);
            }
        }

        if (modeChanged)
        {
            ModeChanged?.Invoke(extMode);
        }

        if (modeChanged || fanChanged)
        {
            ScheduleTelemetryRefresh(windowVisible);
        }

        return (modeChanged, fanChanged, extMode, extFan);
    }

    /// <summary>
    /// Synchronizes AppSettings[0x405] mirror and cached fan strategy inside ExecuteHardwareWrite
    /// when EC hardware already switched fan speed (e.g. Fn+1 emitting 0x70/0x8F) without issuing
    /// any redundant DSM/EC fan duty write commands.
    /// </summary>
    public void SyncHardwareFanNotification(string fanSub, bool windowVisible)
    {
        string normSub = (fanSub ?? "auto").Trim().ToLowerInvariant();
        byte? mirrorByte = normSub switch
        {
            "auto" or "silent" => (byte)0,
            "max" => (byte)1,
            "maxq" => (byte)5,
            "custom" => (byte)6,
            _ => null,
        };

        ExecuteHardwareWrite(() =>
        {
            if (mirrorByte.HasValue)
            {
                _ = Hardware.SyncEcFanModeMirror(mirrorByte.Value);
            }

            lock (_stateLock)
            {
                CurrentFanSub = normSub;
                if (normSub is "auto" or "max" or "custom" or "turbo" or "iqst")
                {
                    Config.FanSub[CurrentMode] = SanitizeFanSubForMode(CurrentMode, normSub);
                }
            }
        });

        ScheduleTelemetryRefresh(windowVisible);
    }

    /// <summary>
    /// Synchronizes AppSettings[0x106] (camera) or AppSettings[0x10A] (touchpad) mirror inside
    /// ExecuteHardwareWrite when EC hardware toggles the device directly in Mode A (zero DSM/EC writes).
    /// </summary>
    public void SyncHardwareToggleNotification(string key, bool enabled, bool windowVisible)
    {
        ExecuteHardwareWrite(() =>
        {
            _ = Hardware.SyncEcToggleMirror(key, enabled);
        });

        ScheduleTelemetryRefresh(windowVisible);
    }

    /// <summary>
    /// Requests a coalesced non-blocking UI refresh when an EC hardware toggle (e.g. Camera Fn key) occurs.
    /// </summary>
    public void RequestLightTelemetryRefresh(bool windowVisible)
    {
        ScheduleTelemetryRefresh(windowVisible);
    }

    public CommandResult SetPowerModeAndSync(
        string mode,
        bool windowVisible,
        bool applyQuietRefreshLink = true,
        bool applyRememberedFan = true)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        string prevMode;
        int prevHz;
        bool quietAuto60;
        int preQuietHz;
        string currentMux;
        bool ecoDisableInQuiet;
        bool wasGpuDisabled;
        string rememberedFanSub;
        bool rememberedSilent;
        int rememberedOffset;
        byte[] rememberedCpu;
        byte[] rememberedGpu;

        lock (_stateLock)
        {
            prevMode = CurrentMode;
            prevHz = CurrentRefreshHz;
            quietAuto60 = Config.QuietAuto60Hz;
            preQuietHz = Config.PreQuietRefreshHz;
            currentMux = CurrentMux;
            ecoDisableInQuiet = Config.EcoDisableGpuInQuiet;
            wasGpuDisabled = _liveTurnOffNvFlag;

            string rawSub = Config.FanSub.GetValueOrDefault(normalized, "auto");
            rememberedFanSub = SanitizeFanSubForMode(normalized, rawSub);
            rememberedSilent = normalized == "performance"
                ? false
                : Config.Slow.GetValueOrDefault(normalized, true);
            rememberedOffset = Math.Clamp(Config.AutoOffset.GetValueOrDefault(normalized, 0), 0, 100);
            FanCurvePairConfig pair = Config.Curves.GetValueOrDefault(normalized) ?? new FanCurvePairConfig();
            rememberedCpu = pair.CpuBytes();
            rememberedGpu = pair.GpuBytes();
        }

        CommandResult modeRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.SetPowerMode(normalized);
            if (!res.Ok)
            {
                return res;
            }

            // Link target mode's remembered fan strategy & custom curve so previous mode's fan state never lingers
            if (applyRememberedFan)
            {
                CommandResult fanRes = Hardware.SetFanStrategy(normalized, rememberedFanSub, rememberedSilent, rememberedOffset);
                if (fanRes.Ok && rememberedFanSub == "custom")
                {
                    _ = Hardware.ApplyCustomFanCurve(normalized, rememberedCpu, rememberedGpu);
                }
            }

            if (applyQuietRefreshLink && quietAuto60)
            {
                if (normalized == "quiet" && prevMode != "quiet" && prevHz != 60)
                {
                    lock (_stateLock)
                    {
                        Config.PreQuietRefreshHz = prevHz;
                        SaveConfigIfNotDryRun();
                    }
                    if (Hardware.SetPanelRefreshRate(60).Ok)
                    {
                        lock (_stateLock) { CurrentRefreshHz = 60; }
                    }
                }
                else if (prevMode == "quiet" && normalized != "quiet" && preQuietHz == 165)
                {
                    if (Hardware.SetPanelRefreshRate(165).Ok)
                    {
                        lock (_stateLock) { CurrentRefreshHz = 165; }
                    }
                }
            }

            if (string.Equals(currentMux, "mshybrid", StringComparison.OrdinalIgnoreCase))
            {
                if (normalized == "quiet" && prevMode != "quiet" && ecoDisableInQuiet)
                {
                    CommandResult ecoRes = Hardware.SetGpuEcoDisabled(true);
                    if (ecoRes.Ok)
                    {
                        lock (_stateLock)
                        {
                            _liveTurnOffNvFlag = true;
                        }
                    }
                }
                else if (prevMode == "quiet" && normalized != "quiet" && (ecoDisableInQuiet || wasGpuDisabled))
                {
                    CommandResult recRes = Hardware.SetGpuEcoDisabled(false);
                    if (recRes.Ok)
                    {
                        lock (_stateLock)
                        {
                            _liveTurnOffNvFlag = false;
                        }
                    }
                }
            }

            lock (_stateLock)
            {
                CurrentMode = normalized;
                if (applyRememberedFan)
                {
                    CurrentFanSub = rememberedFanSub;
                }
            }

            return new CommandResult(true, $"已切换至{TelemetryMapper.ModeDisplayName(normalized)}模式");
        });

        if (!modeRes.Ok)
        {
            return modeRes;
        }

        ModeChanged?.Invoke(normalized);
        ScheduleTelemetryRefresh(windowVisible);
        return modeRes;
    }

    private static string SanitizeFanSubForMode(string mode, string? subMode)
    {
        string norm = (subMode ?? "auto").Trim().ToLowerInvariant();
        return norm switch
        {
            "auto" or "max" or "custom" => norm,
            "turbo" when mode == "performance" => "turbo",
            "iqst" when mode == "entertainment" => "iqst",
            _ => "auto",
        };
    }

    public CommandResult SetFanStrategyAndSync(string? mode, string subMode, bool? silentOpt, int? autoOffsetOpt, bool windowVisible)
    {
        string targetMode;
        bool silent;
        int autoOffset;
        byte[] customCpu;
        byte[] customGpu;

        lock (_stateLock)
        {
            targetMode = string.IsNullOrWhiteSpace(mode) ? CurrentMode : mode.Trim().ToLowerInvariant();
            silent = targetMode == "performance"
                ? false
                : (silentOpt ?? Config.Slow.GetValueOrDefault(targetMode, true));
            autoOffset = Math.Clamp(autoOffsetOpt ?? Config.AutoOffset.GetValueOrDefault(targetMode, 0), 0, 100);
            FanCurvePairConfig pair = Config.Curves.GetValueOrDefault(targetMode) ?? new FanCurvePairConfig();
            customCpu = pair.CpuBytes();
            customGpu = pair.GpuBytes();
        }

        string normSub = (subMode ?? "auto").Trim().ToLowerInvariant();

        CommandResult writeRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.SetFanStrategy(targetMode, normSub, silent, autoOffset);
            if (!res.Ok)
            {
                return res;
            }

            if (normSub == "custom")
            {
                CommandResult curveRes = Hardware.ApplyCustomFanCurve(targetMode, customCpu, customGpu);
                if (!curveRes.Ok)
                {
                    return curveRes;
                }
            }

            lock (_stateLock)
            {
                Config.FanSub[targetMode] = normSub;
                if (targetMode != "performance")
                {
                    Config.Slow[targetMode] = silent;
                }
                Config.AutoOffset[targetMode] = autoOffset;
                if (string.Equals(targetMode, CurrentMode, StringComparison.OrdinalIgnoreCase))
                {
                    CurrentFanSub = normSub;
                }
                SaveConfigIfNotDryRun();
            }

            return new CommandResult(true, $"风扇已设为{TelemetryMapper.FanDisplayName(normSub)}");
        });

        if (!writeRes.Ok)
        {
            return writeRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return writeRes;
    }

    public CommandResult ApplyCustomCurveAndSync(string? mode, byte[] cpuDuties10, byte[] gpuDuties10, bool windowVisible)
    {
        string targetMode;
        lock (_stateLock)
        {
            targetMode = string.IsNullOrWhiteSpace(mode) ? CurrentMode : mode.Trim().ToLowerInvariant();
        }

        CommandResult writeRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.ApplyCustomFanCurve(targetMode, cpuDuties10, gpuDuties10);
            if (!res.Ok)
            {
                return res;
            }

            lock (_stateLock)
            {
                Config.Curves[targetMode] = new FanCurvePairConfig
                {
                    Cpu = FanCurvePairConfig.FromBytes(cpuDuties10),
                    Gpu = FanCurvePairConfig.FromBytes(gpuDuties10),
                };
                Config.FanSub[targetMode] = "custom";
                if (string.Equals(targetMode, CurrentMode, StringComparison.OrdinalIgnoreCase))
                {
                    CurrentFanSub = "custom";
                }
                SaveConfigIfNotDryRun();
            }

            return new CommandResult(true, "已应用 10 点自定义风扇曲线");
        });

        if (!writeRes.Ok)
        {
            return writeRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return writeRes;
    }

    public CommandResult ResetFanToAutoAndSync(bool allModes, string? mode, bool windowVisible)
    {
        string? normalizedMode = string.IsNullOrWhiteSpace(mode) ? null : mode.Trim().ToLowerInvariant();
        if (normalizedMode is not null && normalizedMode is not ("performance" or "entertainment" or "quiet"))
        {
            return new CommandResult(false, $"无效的电源模式：{mode}", "INVALID_MODE");
        }

        string effectiveMode;
        bool isCurrentActiveMode;
        lock (_stateLock)
        {
            effectiveMode = normalizedMode ?? CurrentMode;
            isCurrentActiveMode = string.Equals(effectiveMode, CurrentMode, StringComparison.OrdinalIgnoreCase);
        }

        CommandResult writeRes = ExecuteHardwareWrite(() =>
        {
            if (allModes || isCurrentActiveMode)
            {
                CommandResult res = Hardware.ResetFanToAuto(allModes);
                if (!res.Ok)
                {
                    return res;
                }
            }

            lock (_stateLock)
            {
                string[] targets = allModes
                    ? ["performance", "entertainment", "quiet"]
                    : [effectiveMode];

                foreach (string m in targets)
                {
                    Config.FanSub[m] = "auto";
                    Config.AutoOffset[m] = 0;
                    Config.Curves[m] = new FanCurvePairConfig();
                    if (m != "performance")
                    {
                        Config.Slow[m] = true;
                    }
                }
                if (allModes || isCurrentActiveMode)
                {
                    CurrentFanSub = "auto";
                }
                SaveConfigIfNotDryRun();
            }

            return new CommandResult(
                true,
                allModes
                    ? "已恢复全部模式默认自动风扇"
                    : $"已恢复{TelemetryMapper.ModeDisplayName(effectiveMode)}模式默认自动风扇");
        });

        if (!writeRes.Ok)
        {
            return writeRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return writeRes;
    }

    public CommandResult SetRefreshRateAndSync(int? hz, bool? quietAuto60Hz, bool windowVisible)
    {
        if (quietAuto60Hz.HasValue)
        {
            lock (_stateLock)
            {
                Config.QuietAuto60Hz = quietAuto60Hz.Value;
                SaveConfigIfNotDryRun();
            }
        }

        int? targetHz = hz;
        if (!targetHz.HasValue && quietAuto60Hz == true)
        {
            lock (_stateLock)
            {
                if (CurrentMode == "quiet" && CurrentRefreshHz != 60)
                {
                    Config.PreQuietRefreshHz = CurrentRefreshHz;
                    SaveConfigIfNotDryRun();
                    targetHz = 60;
                }
            }
        }

        if (targetHz.HasValue)
        {
            CommandResult hzRes = ExecuteHardwareWrite(() =>
            {
                CommandResult res = Hardware.SetPanelRefreshRate(targetHz.Value);
                if (!res.Ok)
                {
                    return res;
                }

                lock (_stateLock)
                {
                    CurrentRefreshHz = targetHz.Value;
                    if (CurrentMode != "quiet")
                    {
                        Config.PreQuietRefreshHz = targetHz.Value;
                        SaveConfigIfNotDryRun();
                    }
                }
                return res;
            });

            if (!hzRes.Ok)
            {
                return hzRes;
            }
        }

        ScheduleTelemetryRefresh(windowVisible);

        return targetHz.HasValue
            ? new CommandResult(true, $"面板刷新率已切换为 {targetHz.Value} Hz")
            : new CommandResult(true, quietAuto60Hz == true ? "已开启安静自动 60 Hz" : "已关闭安静自动 60 Hz");
    }

    public CommandResult SetMuxAndSync(string targetMux, bool windowVisible)
    {
        string norm = (targetMux ?? string.Empty).Trim().ToLowerInvariant();
        CommandResult muxRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.SetMuxMode(norm);
            if (!res.Ok)
            {
                return res;
            }

            lock (_stateLock)
            {
                _pendingMux = string.Equals(norm, CurrentMux, StringComparison.OrdinalIgnoreCase) ? null : norm;
            }
            return res;
        });
        if (!muxRes.Ok)
        {
            return muxRes;
        }

        ScheduleTelemetryRefresh(windowVisible);

        string label = norm == "mshybrid" ? "MSHybrid 混合输出" : "独显直连";
        return new CommandResult(true, $"已写入 {label}，手动重启系统后生效");
    }

    public CommandResult SetGpuEcoDisableAndSync(bool disable, bool windowVisible)
    {
        string activeMode;
        string activeMux;
        bool currentlyDisabled;

        lock (_stateLock)
        {
            activeMode = CurrentMode;
            activeMux = CurrentMux;
            currentlyDisabled = _liveTurnOffNvFlag;
        }

        CommandResult ecoRes = ExecuteHardwareWrite(() =>
        {
            if (disable)
            {
                // Always enforce MSHybrid guardrail immediately; under Discrete MUX reject via HardwareControlService.
                if (!string.Equals(activeMux, "mshybrid", StringComparison.OrdinalIgnoreCase))
                {
                    return Hardware.SetGpuEcoDisabled(true);
                }

                // Under MSHybrid: only disable dGPU immediately when already in Quiet mode;
                // otherwise save preference so it triggers automatically upon entering Quiet mode.
                if (string.Equals(activeMode, "quiet", StringComparison.OrdinalIgnoreCase))
                {
                    CommandResult res = Hardware.SetGpuEcoDisabled(true);
                    if (!res.Ok)
                    {
                        return res;
                    }

                    lock (_stateLock)
                    {
                        _liveTurnOffNvFlag = true;
                        Config.EcoDisableGpuInQuiet = true;
                        SaveConfigIfNotDryRun();
                    }
                }
                else
                {
                    lock (_stateLock)
                    {
                        Config.EcoDisableGpuInQuiet = true;
                        SaveConfigIfNotDryRun();
                    }
                }
            }
            else
            {
                if (currentlyDisabled)
                {
                    CommandResult res = Hardware.SetGpuEcoDisabled(false);
                    if (!res.Ok)
                    {
                        return res;
                    }
                }

                lock (_stateLock)
                {
                    _liveTurnOffNvFlag = false;
                    Config.EcoDisableGpuInQuiet = false;
                    SaveConfigIfNotDryRun();
                }
            }

            if (!disable)
            {
                return new CommandResult(true, currentlyDisabled ? "已关闭安静禁用独显并重新启用独显" : "已关闭安静禁用独显");
            }
            return string.Equals(activeMode, "quiet", StringComparison.OrdinalIgnoreCase)
                ? new CommandResult(true, "已禁用独显以降低安静模式功耗")
                : new CommandResult(true, "已开启安静关闭独显（切入安静模式时自动生效）");
        });

        if (!ecoRes.Ok)
        {
            return ecoRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return ecoRes;
    }

    public CommandResult RecoverGpuAndSync(bool windowVisible)
    {
        CommandResult recRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.RecoverDiscreteGpu();
            if (!res.Ok)
            {
                return res;
            }

            lock (_stateLock)
            {
                _liveTurnOffNvFlag = false;
                Config.EcoDisableGpuInQuiet = false;
                SaveConfigIfNotDryRun();
            }
            return new CommandResult(true, "独显已唤醒恢复");
        });

        if (!recRes.Ok)
        {
            return recRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return recRes;
    }

    public CommandResult KillGpuProcessAndSync(uint pid, bool windowVisible)
    {
        CommandResult result = ExecuteHardwareWrite(() => Hardware.KillGpuProcess(pid));
        ScheduleTelemetryRefresh(windowVisible);
        return result;
    }

    public CommandResult SetGpuOffsetAndSync(int coreMhz, int memMhz, bool windowVisible)
    {
        CommandResult ocRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.SetGpuClockOffset(coreMhz, memMhz);
            if (!res.Ok)
            {
                return res;
            }

            lock (_stateLock)
            {
                _gpuCoreOffsetMhz = Math.Clamp(coreMhz, -150, 150);
                _gpuMemOffsetMhz = Math.Clamp(memMhz, -200, 300);
            }
            return res;
        });
        if (!ocRes.Ok)
        {
            return ocRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return coreMhz == 0 && memMhz == 0
            ? new CommandResult(true, "GPU 频率偏移已归零")
            : new CommandResult(true, $"已应用 GPU 频偏 (Core {coreMhz:+#;-#;0} / Mem {memMhz:+#;-#;0} MHz)");
    }

    public CommandResult SetBatteryPolicyAndSync(string mode, byte start, byte stop, bool windowVisible)
    {
        string norm = (mode ?? "custom").Trim().ToLowerInvariant();
        if (norm == "max")
        {
            start = start == 0 ? (byte)95 : start;
            stop = 100;
        }
        else if (norm == "recommended")
        {
            start = 70;
            stop = 80;
        }

        CommandResult batRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.SetFlexiCharger(norm, start, stop);
            if (!res.Ok)
            {
                return res;
            }

            lock (_stateLock)
            {
                Config.Battery.Mode = norm;
                Config.Battery.OneTimeFull = false;
                CurrentBatStart = start;
                CurrentBatStop = stop;
                if (norm == "custom")
                {
                    Config.Battery.SavedStart = start;
                    Config.Battery.SavedStop = stop;
                }
                SaveConfigIfNotDryRun();
            }
            return res;
        });
        if (!batRes.Ok)
        {
            return batRes;
        }

        ScheduleTelemetryRefresh(windowVisible);

        return norm switch
        {
            "max" => new CommandResult(true, "已设为最大电量 100%"),
            "recommended" => new CommandResult(true, "已设为推荐保护区间 70–80%"),
            _ => new CommandResult(true, $"已设定充电区间 {start}–{stop}%"),
        };
    }

    public CommandResult SetOneTimeFullAndSync(bool enabled, bool windowVisible)
    {
        CommandResult fullRes = ExecuteHardwareWrite(() =>
        {
            if (enabled)
            {
                lock (_stateLock)
                {
                    if (!Config.Battery.OneTimeFull)
                    {
                        Config.Battery.PreOneTimeMode = Config.Battery.Mode;
                        Config.Battery.PreOneTimeStart = CurrentBatStart is > 0 and < 100 ? CurrentBatStart : Config.Battery.SavedStart;
                        Config.Battery.PreOneTimeStop = CurrentBatStop > Config.Battery.PreOneTimeStart ? CurrentBatStop : Config.Battery.SavedStop;
                    }
                }

                CommandResult res = Hardware.SetFlexiCharger("max", 95, 100);
                if (!res.Ok)
                {
                    return res;
                }

                lock (_stateLock)
                {
                    Config.Battery.OneTimeFull = true;
                    SaveConfigIfNotDryRun();
                }

                return new CommandResult(true, "已开启临时充满一次 100%");
            }
            else
            {
                string restoreMode;
                byte restoreStart;
                byte restoreStop;
                lock (_stateLock)
                {
                    restoreMode = Config.Battery.PreOneTimeMode;
                    restoreStart = Config.Battery.PreOneTimeStart;
                    restoreStop = Config.Battery.PreOneTimeStop;
                }

                CommandResult res = Hardware.SetFlexiCharger(restoreMode, restoreStart, restoreStop);
                if (!res.Ok)
                {
                    return res;
                }

                lock (_stateLock)
                {
                    Config.Battery.OneTimeFull = false;
                    Config.Battery.Mode = restoreMode;
                    CurrentBatStart = restoreStart;
                    CurrentBatStop = restoreStop;
                    SaveConfigIfNotDryRun();
                }

                return new CommandResult(true, $"已恢复 {restoreStart}–{restoreStop}% 充电阈值保护");
            }
        });

        if (!fullRes.Ok)
        {
            return fullRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return fullRes;
    }

    public CommandResult SetKeyboardBacklightAndSync(
        byte r,
        byte g,
        byte b,
        int brightness,
        int sleepSeconds,
        bool sleepEnabled,
        bool bootOverride,
        bool windowVisible)
    {
        int clampedBri = Math.Clamp(brightness, 0, 4);
        int effectiveSleep = sleepEnabled ? Math.Max(0, sleepSeconds) : 0;

        CommandResult kbRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = Hardware.SetKeyboardBacklight(r, g, b, clampedBri, effectiveSleep, sleepEnabled, bootOverride);
            if (!res.Ok)
            {
                return res;
            }

            lock (_stateLock)
            {
                CurrentKbColor = (r, g, b);
                CurrentKbBrightness = clampedBri;
                CurrentKbSleepSeconds = effectiveSleep;
                Config.BootOverride = bootOverride;
                if (sleepSeconds > 0)
                {
                    Config.LastKeyboardSleepSeconds = sleepSeconds;
                }
                SaveConfigIfNotDryRun();
            }
            return new CommandResult(true, "键盘背光已更新");
        });

        if (!kbRes.Ok)
        {
            return kbRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return kbRes;
    }

    public CommandResult SetPreferenceAndSync(string key, bool enabled, bool windowVisible)
    {
        CommandResult prefRes = ExecuteHardwareWrite(() => Hardware.SetPreference(key, enabled));
        if (!prefRes.Ok)
        {
            return prefRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return new CommandResult(true, "硬件偏好已更新");
    }

    public CommandResult SetSliderAndSync(string key, int value, bool? muted, bool windowVisible)
    {
        CommandResult sliderRes = ExecuteHardwareWrite(() =>
        {
            CommandResult res = (key ?? string.Empty).Trim() switch
            {
                "blueLight" => Hardware.SetBlueLightLevel(Math.Clamp(value, 0, 10)),
                "brightness" => Hardware.SetScreenBrightness(Math.Clamp(value, 0, 100)),
                "volume" => Hardware.SetSystemVolume(Math.Clamp(value, 0, 100), muted),
                _ => new CommandResult(false, $"未知滑块项：{key}", "INVALID_SLIDER_KEY"),
            };

            if (!res.Ok)
            {
                return res;
            }

            if (key == "blueLight")
            {
                lock (_stateLock)
                {
                    Config.BlueLightLevel = Math.Clamp(value, 0, 10);
                    SaveConfigIfNotDryRun();
                }
            }
            return res;
        });

        if (!sliderRes.Ok)
        {
            return sliderRes;
        }

        ScheduleTelemetryRefresh(windowVisible);
        return sliderRes;
    }

    public CommandResult SaveAppSettings(bool? autoStart, string? closeAction, string? theme, bool windowVisible)
    {
        string? newTheme = null;

        if (autoStart.HasValue)
        {
            if (!Hardware.DryRun)
            {
                (bool ok, string msg) = AutoStartManager.SetEnabled(autoStart.Value);
                if (!ok)
                {
                    return new CommandResult(false, msg, "AUTOSTART_FAILED");
                }
            }

            lock (_stateLock)
            {
                Config.AutoStart = autoStart.Value;
            }
        }

        lock (_stateLock)
        {
            if (!string.IsNullOrWhiteSpace(closeAction))
            {
                Config.CloseAction = closeAction.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase) ? "exit" : "tray";
            }

            if (!string.IsNullOrWhiteSpace(theme))
            {
                Config.Theme = theme.Trim().Equals("light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
                newTheme = Config.Theme;
            }

            SaveConfigIfNotDryRun();
        }

        if (newTheme is not null)
        {
            ThemeChanged?.Invoke(newTheme);
        }

        ScheduleTelemetryRefresh(windowVisible);
        return new CommandResult(true, "应用设置已保存");
    }

    public CommandResult ResetAllSettings(bool windowVisible)
    {
        ExecuteHardwareWrite(() =>
        {
            _ = Hardware.ResetFanToAuto(allModes: true);
            _ = Hardware.SetBlueLightLevel(0);
            if (_gpuCoreOffsetMhz != 0 || _gpuMemOffsetMhz != 0)
            {
                _ = Hardware.SetGpuClockOffset(0, 0);
            }

            lock (_stateLock)
            {
                bool currentAutoStart = Config.AutoStart;
                Config = AppConfig.CreateDefault();
                Config.AutoStart = currentAutoStart;
                _gpuCoreOffsetMhz = 0;
                _gpuMemOffsetMhz = 0;
                _flexiKeyState = null;

                if (!Hardware.DryRun)
                {
                    ConfigStore.ResetFlexiKeyState();
                    ConfigStore.SaveConfig(Config);
                }
            }
        });

        ThemeChanged?.Invoke("dark");
        ScheduleTelemetryRefresh(windowVisible);
        return new CommandResult(true, "已恢复默认设置并将风扇切回 EC 自动");
    }

    public CommandResult OpenStockControlCenter()
    {
        if (Hardware.DryRun)
        {
            return new CommandResult(true, "[DryRun] 已模拟拉起原厂控制中心");
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = @"shell:appsFolder\CLEVOCO.FnhotkeysandOSD_6h6z29zh29qx0!App",
                UseShellExecute = true,
            });
            return new CommandResult(true, "正在打开原厂控制中心");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, $"无法拉起原厂控制中心：{ex.Message}", "LAUNCH_FAILED");
        }
    }

    public void SaveFanPresets(List<FanPresetConfig> presets, bool windowVisible)
    {
        lock (_stateLock)
        {
            Config.FanPresets = presets;
            SaveConfigIfNotDryRun();
        }

        ScheduleTelemetryRefresh(windowVisible);
    }

    public string ExportCurrentFanCurvesXml()
    {
        Dictionary<string, (byte[] Cpu, byte[] Gpu)> dict;
        lock (_stateLock)
        {
            dict = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>(StringComparer.OrdinalIgnoreCase)
            {
                ["quiet"] = (Config.Curves["quiet"].CpuBytes(), Config.Curves["quiet"].GpuBytes()),
                ["performance"] = (Config.Curves["performance"].CpuBytes(), Config.Curves["performance"].GpuBytes()),
                ["entertainment"] = (Config.Curves["entertainment"].CpuBytes(), Config.Curves["entertainment"].GpuBytes()),
            };
        }

        return Hardware.ExportFanProfileXml(dict);
    }

    public (CommandResult Result, int Count) ImportFanCurvesXmlAndApply(string xmlContent, bool windowVisible)
    {
        IDictionary<string, (byte[] Cpu, byte[] Gpu)> parsed;
        try
        {
            parsed = Hardware.ImportFanProfileXml(xmlContent);
        }
        catch (Exception ex)
        {
            return (new CommandResult(false, $"XML 解析失败：{ex.Message}", "INVALID_XML"), 0);
        }

        if (parsed is null || parsed.Count == 0)
        {
            return (new CommandResult(false, "XML 中未找到有效的风扇配置曲线", "EMPTY_XML"), 0);
        }

        string activeMode;
        lock (_stateLock)
        {
            activeMode = CurrentMode;
            foreach ((string modeKey, (byte[] cpu, byte[] gpu)) in parsed)
            {
                string normKey = modeKey.Trim().ToLowerInvariant();
                if (normKey is "quiet" or "performance" or "entertainment")
                {
                    Config.Curves[normKey] = new FanCurvePairConfig
                    {
                        Cpu = FanCurvePairConfig.FromBytes(cpu),
                        Gpu = FanCurvePairConfig.FromBytes(gpu),
                    };
                }
            }
            SaveConfigIfNotDryRun();
        }

        byte[] activeCpu;
        byte[] activeGpu;
        lock (_stateLock)
        {
            FanCurvePairConfig activePair = Config.Curves[activeMode];
            activeCpu = activePair.CpuBytes();
            activeGpu = activePair.GpuBytes();
        }

        CommandResult applyRes = ApplyCustomCurveAndSync(activeMode, activeCpu, activeGpu, windowVisible);
        if (!applyRes.Ok)
        {
            return (applyRes, 0);
        }

        return (new CommandResult(true, $"已导入并应用 {parsed.Count} 组风扇曲线"), parsed.Count);
    }

    public void SaveFlexiKeyState(JsonElement state)
    {
        JsonElement cloned = state.Clone();
        lock (_stateLock)
        {
            _flexiKeyState = cloned;
            if (!Hardware.DryRun)
            {
                ConfigStore.SaveFlexiKeyState(cloned);
            }
        }
    }

    public string BuildFallbackFlexiKeyXml()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<FlexiKeyConfig kbdEnabled=\"true\" mouseEnabled=\"true\">");
        sb.AppendLine("  <Profile id=\"p1\" name=\"默认方案\">");
        sb.AppendLine("    <KeyboardMacros />");
        sb.AppendLine("    <MouseMacros />");
        sb.AppendLine("  </Profile>");
        sb.Append("</FlexiKeyConfig>");
        return sb.ToString();
    }

    public void UpdateAutoConfig(
        bool? enabled,
        int? exitDelaySec,
        List<AutoRuleConfig>? rules,
        AutoOnBatteryConfig? onBattery,
        AutoOnAcConfig? onAc,
        bool windowVisible)
    {
        lock (_stateLock)
        {
            if (enabled.HasValue)
            {
                Config.Auto.Enabled = enabled.Value;
            }
            if (exitDelaySec.HasValue)
            {
                Config.Auto.ExitDelaySec = Math.Clamp(exitDelaySec.Value, 0, 120);
            }
            if (rules is not null)
            {
                Config.Auto.Rules = rules;
            }
            if (onBattery is not null)
            {
                Config.Auto.OnBattery = onBattery;
            }
            if (onAc is not null)
            {
                Config.Auto.OnAc = onAc;
            }

            Config.Auto.Normalize();
            SaveConfigIfNotDryRun();
        }

        ScheduleTelemetryRefresh(windowVisible);
    }

    private void ScheduleTelemetryRefresh(bool windowVisible)
    {
        if (!windowVisible || Hardware.DryRun || _disposed)
        {
            return;
        }

        Interlocked.Exchange(ref _bgRefreshPending, 1);
        if (Interlocked.Exchange(ref _bgRefreshBusy, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                while (!_disposed && Interlocked.Exchange(ref _bgRefreshPending, 0) != 0)
                {
                    _ = CaptureAndPublishTelemetry(windowVisible: true, publishEvent: true, dropIfStale: true);
                }
            }
            catch
            {
                // Ignore transient telemetry read errors during background refresh.
            }
            finally
            {
                Interlocked.Exchange(ref _bgRefreshBusy, 0);
            }

            if (!_disposed && Volatile.Read(ref _bgRefreshPending) != 0)
            {
                ScheduleTelemetryRefresh(windowVisible);
            }
        });
    }

    public void AppendAutoLog(string eventName, string resultText)
    {
        lock (_stateLock)
        {
            AppendAutoLogLocked(eventName, resultText);
            SaveConfigIfNotDryRun();
        }
    }

    private void AppendAutoLogLocked(string eventName, string resultText)
    {
        Config.Auto.Logs.Insert(0, new AutoLogEntry
        {
            Time = DateTime.Now.ToString("HH:mm"),
            Event = eventName,
            Result = resultText,
        });
        if (Config.Auto.Logs.Count > 25)
        {
            Config.Auto.Logs.RemoveRange(25, Config.Auto.Logs.Count - 25);
        }
    }

    private void SaveConfigIfNotDryRun()
    {
        if (!Hardware.DryRun)
        {
            ConfigStore.SaveConfig(Config);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            Hardware.Dispose();
        }
    }
}
