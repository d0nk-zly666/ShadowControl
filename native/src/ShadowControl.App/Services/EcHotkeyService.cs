using ShadowControl.App.Forms;
using ShadowControl.App.Interop;
using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Services;

namespace ShadowControl.App.Services;

internal enum HotkeyOperationMode
{
    Stopped,
    ExclusiveDirectTakeover,
    CoexistenceMirror,
}

/// <summary>
/// Dual-mode background EC hotkey &amp; desktop OSD sync service:
/// - Mode A (Exclusive Direct Takeover): when neither DCHUService/CCDCHUService nor FnKey is running,
///   listens to AcpiBridge IOCTL 0x00322404/0x00322408 via AcpiBridgeNotifyMonitor and dispatches verified
///   EcNotifyCodes with proper debounce and strict hardware-vs-software distinction.
/// - Mode B (Coexistence OSD Mirror): when vendor DCHUService/CCDCHUService or FnKey is running,
///   never contends for IOCTL 0x00322404; polls ReadAppSettingsQuick() every 350ms (zero GPU wake, &lt;0.3ms),
///   detects external PowerMode/FanMode/KB/Pref changes while ignoring our own HardwareWriteVersion,
///   syncs internal state/tray/WebView2, and pops desktop OSD.
/// Reconciles between Mode A and Mode B dynamically every 3 seconds without restart.
/// </summary>
internal sealed class EcHotkeyService : IDisposable
{
    private const int ModeCheckIntervalMs = 3000;
    private const int MirrorPollIntervalMs = 350;
    private const long PowerModeDebounceMs = 400;
    private const long PowerModeLoopbackGuardMs = 600;
    private const long FanBounceGuardMs = 150;
    private const long WindowToggleDebounceMs = 500;
    private const long KeyboardDebounceMs = 120;
    private const long PrefToggleDebounceMs = 300;

    private static readonly (byte R, byte G, byte B)[] KbPresetPalette =
    [
        (200, 0, 0),
        (242, 169, 59),
        (108, 196, 245),
        (79, 209, 165),
        (155, 107, 242),
        (0, 210, 255),
        (255, 255, 255),
    ];

    private readonly AppHostController _controller;
    private readonly Func<bool> _isWindowVisible;
    private readonly Action _onToggleMainWindow;
    private readonly Action _onShowMainWindow;
    private readonly Action<OsdPayload> _onShowOsd;
    private readonly Func<bool> _isVendorRunningProbe;
    private readonly Func<long> _clockMs;

    private readonly AcpiBridgeNotifyMonitor _monitor;
    private readonly object _modeLock = new();
    private readonly object _dispatchLock = new();

    private System.Threading.Timer? _modeCheckTimer;
    private System.Threading.Timer? _mirrorPollTimer;
    private int _modeCheckBusy;
    private int _mirrorPollBusy;
    private bool _started;
    private bool _disposed;

    // Mode B mirror tracking
    private AppSettingsSnapshot? _lastObservedSnap;
    private long _lastSeenWriteVersion = -1;

    // Mode A debounce & keyboard state
    private long _lastPowerCycleMs = -10_000;
    private long _lastOwnPowerWriteEndMs = -10_000;
    private long _lastFanNotifyMs = -10_000;
    private long _lastWindowToggleMs = -10_000;
    private long _lastKbActionMs = -10_000;
    private long _lastPrefToggleMs = -10_000;
    private int _lastNonZeroKbBrightness = 4;
    private int _kbPaletteIndex;

    public HotkeyOperationMode CurrentOperationMode { get; private set; } = HotkeyOperationMode.Stopped;
    public bool IsMonitorActive => _monitor.IsRunning;

    public EcHotkeyService(
        AppHostController controller,
        Func<bool> isWindowVisible,
        Action onToggleMainWindow,
        Action onShowMainWindow,
        Action<OsdPayload> onShowOsd,
        Func<bool>? isVendorRunningProbe = null,
        Func<long>? clockMs = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _isWindowVisible = isWindowVisible ?? throw new ArgumentNullException(nameof(isWindowVisible));
        _onToggleMainWindow = onToggleMainWindow ?? throw new ArgumentNullException(nameof(onToggleMainWindow));
        _onShowMainWindow = onShowMainWindow ?? throw new ArgumentNullException(nameof(onShowMainWindow));
        _onShowOsd = onShowOsd ?? throw new ArgumentNullException(nameof(onShowOsd));
        _isVendorRunningProbe = isVendorRunningProbe ?? IsVendorHotkeyServiceRunning;
        _clockMs = clockMs ?? (() => Environment.TickCount64);

        _lastNonZeroKbBrightness = Math.Clamp(_controller.CurrentKbBrightness > 0 ? _controller.CurrentKbBrightness : 4, 1, 4);

        _monitor = new AcpiBridgeNotifyMonitor();
        _monitor.NotifyReceived += OnMonitorNotifyReceived;
        _monitor.MonitorFaulted += OnMonitorFaulted;
    }

    public void Start()
    {
        lock (_modeLock)
        {
            if (_disposed || _started)
            {
                return;
            }
            _started = true;
        }

        _mirrorPollTimer = new System.Threading.Timer(
            _ => OnMirrorPollTick(),
            null,
            Timeout.Infinite,
            Timeout.Infinite);

        _modeCheckTimer = new System.Threading.Timer(
            _ => ReconcileOperationModeSafe(),
            null,
            dueTime: 0,
            period: ModeCheckIntervalMs);
    }

    public void Stop()
    {
        lock (_modeLock)
        {
            _started = false;
            CurrentOperationMode = HotkeyOperationMode.Stopped;
        }

        _modeCheckTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _modeCheckTimer?.Dispose();
        _modeCheckTimer = null;

        _mirrorPollTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        _mirrorPollTimer?.Dispose();
        _mirrorPollTimer = null;

        _monitor.Stop();
    }

    public static bool IsVendorHotkeyServiceRunning()
    {
        HashSet<string> running = Win32Native.GetRunningProcessExeNames();
        return running.Contains("DCHUService.exe")
            || running.Contains("DCHUService")
            || running.Contains("CCDCHUService.exe")
            || running.Contains("CCDCHUService")
            || running.Contains("FnKey.exe")
            || running.Contains("FnKey");
    }

    private void ReconcileOperationModeSafe()
    {
        if (_disposed || !_started || Interlocked.Exchange(ref _modeCheckBusy, 1) != 0)
        {
            return;
        }

        try
        {
            ReconcileOperationMode();
        }
        catch
        {
            // Keep background hotkey service resilient against transient OS/process queries.
        }
        finally
        {
            Interlocked.Exchange(ref _modeCheckBusy, 0);
        }
    }

    internal void ReconcileOperationMode()
    {
        bool vendorRunning = _isVendorRunningProbe();

        lock (_modeLock)
        {
            if (_disposed || !_started)
            {
                return;
            }

            if (vendorRunning)
            {
                // Mode B (Coexistence OSD Mirror): NEVER contend for IOCTL 0x00322404.
                if (_monitor.IsRunning)
                {
                    _monitor.Stop();
                }

                if (CurrentOperationMode != HotkeyOperationMode.CoexistenceMirror)
                {
                    BaselineMirrorSnapshotLocked();
                    CurrentOperationMode = HotkeyOperationMode.CoexistenceMirror;
                    _mirrorPollTimer?.Change(MirrorPollIntervalMs, MirrorPollIntervalMs);
                }
            }
            else
            {
                // Mode A (Exclusive Direct Takeover)
                if (CurrentOperationMode == HotkeyOperationMode.ExclusiveDirectTakeover && _monitor.IsRunning)
                {
                    return;
                }

                // Pause mirror timer while attempting exclusive takeover.
                _mirrorPollTimer?.Change(Timeout.Infinite, Timeout.Infinite);

                if (!_controller.Hardware.DryRun && _monitor.TryStart(out _))
                {
                    CurrentOperationMode = HotkeyOperationMode.ExclusiveDirectTakeover;
                }
                else
                {
                    // Fallback to Mode B silently if IOCTL slot is busy or in DryRun mode.
                    BaselineMirrorSnapshotLocked();
                    CurrentOperationMode = HotkeyOperationMode.CoexistenceMirror;
                    _mirrorPollTimer?.Change(MirrorPollIntervalMs, MirrorPollIntervalMs);
                }
            }
        }
    }

    private void BaselineMirrorSnapshotLocked()
    {
        try
        {
            _lastSeenWriteVersion = _controller.HardwareWriteVersion;
            _lastObservedSnap = _controller.Hardware.ReadAppSettingsQuick();
        }
        catch
        {
            _lastObservedSnap = null;
            _lastSeenWriteVersion = _controller.HardwareWriteVersion;
        }
    }

    private void OnMonitorFaulted(string error)
    {
        if (_disposed || !_started)
        {
            return;
        }

        lock (_modeLock)
        {
            if (_disposed || !_started)
            {
                return;
            }

            BaselineMirrorSnapshotLocked();
            CurrentOperationMode = HotkeyOperationMode.CoexistenceMirror;
            _mirrorPollTimer?.Change(MirrorPollIntervalMs, MirrorPollIntervalMs);
        }
    }

    private void OnMonitorNotifyReceived(uint code)
    {
        if (_disposed)
        {
            return;
        }

        // Dispatch off the monitor wait thread so AcpiBridgeNotifyMonitor never blocks.
        _ = Task.Run(() =>
        {
            try
            {
                HandleEcNotifyCode(code);
            }
            catch
            {
                // Isolate single hotkey failure from listener lifecycle.
            }
        });
    }

    /// <summary>
    /// Handles a verified EC Q-Event code (Mode A direct takeover).
    /// Also invoked directly in --self-test (DryRun=true) to verify routing &amp; debounce deterministically.
    /// Returns true if an action or OSD was dispatched.
    /// </summary>
    internal bool HandleEcNotifyCode(uint code)
    {
        lock (_dispatchLock)
        {
            long now = _clockMs();

            switch (code)
            {
                // --- Software-dispatched: Fn+3 Power Mode Cycle (0x59) ---
                case EcNotifyCodes.PowerModeCycle:
                {
                    if (_controller.IsHardwareWriteInProgress)
                    {
                        return false;
                    }
                    if (now - _lastPowerCycleMs < PowerModeDebounceMs ||
                        now - _lastOwnPowerWriteEndMs < PowerModeLoopbackGuardMs)
                    {
                        return false;
                    }

                    _lastPowerCycleMs = now;
                    string nextMode = _controller.CurrentMode switch
                    {
                        "performance" => "entertainment",
                        "entertainment" => "quiet",
                        _ => "performance",
                    };

                    CommandResult res = _controller.SetPowerModeAndSync(nextMode, _isWindowVisible());
                    _lastOwnPowerWriteEndMs = _clockMs();
                    if (res.Ok)
                    {
                        _onShowOsd(OsdFactory.ForPowerMode(
                            nextMode,
                            _controller.CurrentRefreshHz,
                            _controller.CurrentFanSub,
                            "FN+3"));
                        return true;
                    }
                    return false;
                }

                // --- EC hardware-executed: Fn+1 Fan Max / Auto (0x8F / 0x70) ---
                // Per FnKey.exe IL verification: EC already switched fan speed; sync UI & show OSD without re-issuing EC writes.
                case EcNotifyCodes.FanModeMax:
                case EcNotifyCodes.FanModeAuto:
                {
                    if (now - _lastFanNotifyMs < FanBounceGuardMs)
                    {
                        return false;
                    }
                    _lastFanNotifyMs = now;

                    string fanSub = code == EcNotifyCodes.FanModeMax ? "max" : "auto";
                    _controller.SyncHardwareFanNotification(fanSub, _isWindowVisible());
                    _onShowOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, fanSub, "FN+1"));
                    return true;
                }

                // --- OSD-only / mirror-sync fan notifications ---
                case EcNotifyCodes.FanModeCustom:
                {
                    _controller.SyncHardwareFanNotification("custom", _isWindowVisible());
                    _onShowOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "custom", "EC"));
                    return true;
                }

                case EcNotifyCodes.FanModeTurbo:
                {
                    _onShowOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "turbo", "EC"));
                    return true;
                }

                case EcNotifyCodes.FanModeMaxQ:
                {
                    _controller.SyncHardwareFanNotification("maxq", _isWindowVisible());
                    _onShowOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "maxq", "EC"));
                    return true;
                }

                case EcNotifyCodes.FanAntiDustRunning:
                {
                    _onShowOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "antidust", "EC"));
                    return true;
                }

                case EcNotifyCodes.SilentModeOnOsd:
                case EcNotifyCodes.SilentModeOffOsd:
                {
                    string sub = code == EcNotifyCodes.SilentModeOnOsd ? "silent" : "auto";
                    _onShowOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, sub, "EC"));
                    return true;
                }

                // --- Software-dispatched: Fn+ESC Control Center Toggle (0x95) & KB UI (0x83) ---
                case EcNotifyCodes.OpenControlCenter:
                {
                    if (now - _lastWindowToggleMs < WindowToggleDebounceMs)
                    {
                        return false;
                    }
                    _lastWindowToggleMs = now;
                    _onToggleMainWindow();
                    return true;
                }

                case EcNotifyCodes.OpenKeyboardBacklightUi:
                {
                    if (now - _lastWindowToggleMs < WindowToggleDebounceMs)
                    {
                        return false;
                    }
                    _lastWindowToggleMs = now;
                    _onShowMainWindow();
                    return true;
                }

                // --- Software-dispatched: Keyboard Backlight Hotkeys ---
                case EcNotifyCodes.KeyboardBacklightDown:
                case EcNotifyCodes.KeyboardBacklightDownAlt:
                    return HandleKeyboardBrightnessStep(delta: -1, now, "FN+KB-");

                case EcNotifyCodes.KeyboardBacklightUp:
                case EcNotifyCodes.KeyboardBacklightUpAlt:
                    return HandleKeyboardBrightnessStep(delta: +1, now, "FN+KB+");

                case EcNotifyCodes.KeyboardBacklightCycle:
                    return HandleKeyboardBrightnessCycle(now);

                case EcNotifyCodes.KeyboardBacklightToggle:
                case EcNotifyCodes.KeyboardBacklightToggleOn:
                case EcNotifyCodes.KeyboardBacklightToggleOff:
                    return HandleKeyboardBacklightToggle(now);

                case EcNotifyCodes.KeyboardBacklightColorCycle:
                    return HandleKeyboardColorCycle(now);

                // --- Software-dispatched: Fn Lock & Airplane Mode Toggles ---
                case EcNotifyCodes.FnLockToggle:
                {
                    if (now - _lastPrefToggleMs < PrefToggleDebounceMs)
                    {
                        return false;
                    }
                    _lastPrefToggleMs = now;

                    AppSettingsSnapshot app = _controller.Hardware.ReadAppSettingsQuick();
                    bool nextFnLock = app.FnLockRaw != 1;
                    CommandResult res = _controller.SetPreferenceAndSync("fnLock", nextFnLock, _isWindowVisible());
                    if (res.Ok)
                    {
                        _onShowOsd(OsdFactory.ForPreference("fnLock", nextFnLock, _controller.CurrentMode));
                        return true;
                    }
                    return false;
                }

                case EcNotifyCodes.AirplaneModeToggle:
                {
                    if (now - _lastPrefToggleMs < PrefToggleDebounceMs)
                    {
                        return false;
                    }
                    _lastPrefToggleMs = now;

                    bool nextAirplane = !TelemetryMapper.ReadOsAirplaneMode();
                    CommandResult res = _controller.SetPreferenceAndSync("airplane", nextAirplane, _isWindowVisible());
                    if (res.Ok)
                    {
                        _onShowOsd(OsdFactory.ForPreference("airplane", nextAirplane, _controller.CurrentMode));
                        return true;
                    }
                    return false;
                }

                // --- Hardware-toggled: sync pure AppSettings mirror (zero DSM/EC writes) + OSD ---
                case EcNotifyCodes.TouchPadOn:
                case EcNotifyCodes.TouchPadOff:
                {
                    bool on = code == EcNotifyCodes.TouchPadOn;
                    _controller.SyncHardwareToggleNotification("touchpad", on, _isWindowVisible());
                    _onShowOsd(OsdFactory.ForPreference("touchpad", on, _controller.CurrentMode));
                    return true;
                }

                case EcNotifyCodes.CameraOn:
                case EcNotifyCodes.CameraOff:
                case EcNotifyCodes.CameraMicOn:
                {
                    bool on = code is EcNotifyCodes.CameraOn or EcNotifyCodes.CameraMicOn;
                    _controller.SyncHardwareToggleNotification("camera", on, _isWindowVisible());
                    _onShowOsd(OsdFactory.ForPreference("camera", on, _controller.CurrentMode));
                    return true;
                }

                case EcNotifyCodes.CameraMicOffOsd:
                {
                    _controller.RequestLightTelemetryRefresh(_isWindowVisible());
                    _onShowOsd(OsdFactory.ForPreference("camera", false, _controller.CurrentMode));
                    return true;
                }

                case EcNotifyCodes.CapsLockOnOsd:
                case EcNotifyCodes.CapsLockOffOsd:
                    _onShowOsd(OsdFactory.ForLockKey("caps", code == EcNotifyCodes.CapsLockOnOsd, _controller.CurrentMode));
                    return true;

                case EcNotifyCodes.NumLockOnOsd:
                case EcNotifyCodes.NumLockOffOsd:
                    _onShowOsd(OsdFactory.ForLockKey("num", code == EcNotifyCodes.NumLockOnOsd, _controller.CurrentMode));
                    return true;

                case EcNotifyCodes.ScrollLockOnOsd:
                case EcNotifyCodes.ScrollLockOffOsd:
                    _onShowOsd(OsdFactory.ForLockKey("scroll", code == EcNotifyCodes.ScrollLockOnOsd, _controller.CurrentMode));
                    return true;

                default:
                    return false;
            }
        }
    }

    private bool HandleKeyboardBrightnessStep(int delta, long now, string hint)
    {
        if (now - _lastKbActionMs < KeyboardDebounceMs)
        {
            return false;
        }
        _lastKbActionMs = now;

        int nextBri = Math.Clamp(_controller.CurrentKbBrightness + delta, 0, 4);
        return ApplyKeyboardAndShowOsd(_controller.CurrentKbColor, nextBri, hint);
    }

    private bool HandleKeyboardBrightnessCycle(long now)
    {
        if (now - _lastKbActionMs < KeyboardDebounceMs)
        {
            return false;
        }
        _lastKbActionMs = now;

        int nextBri = (_controller.CurrentKbBrightness + 1) % 5;
        return ApplyKeyboardAndShowOsd(_controller.CurrentKbColor, nextBri, "FN+KB");
    }

    private bool HandleKeyboardBacklightToggle(long now)
    {
        if (now - _lastKbActionMs < KeyboardDebounceMs)
        {
            return false;
        }
        _lastKbActionMs = now;

        int current = _controller.CurrentKbBrightness;
        int nextBri;
        if (current > 0)
        {
            _lastNonZeroKbBrightness = current;
            nextBri = 0;
        }
        else
        {
            nextBri = Math.Clamp(_lastNonZeroKbBrightness, 1, 4);
        }

        return ApplyKeyboardAndShowOsd(_controller.CurrentKbColor, nextBri, "FN+KB");
    }

    private bool HandleKeyboardColorCycle(long now)
    {
        if (now - _lastKbActionMs < KeyboardDebounceMs)
        {
            return false;
        }
        _lastKbActionMs = now;

        _kbPaletteIndex = (_kbPaletteIndex + 1) % KbPresetPalette.Length;
        (byte r, byte g, byte b) nextRgb = KbPresetPalette[_kbPaletteIndex];
        int bri = Math.Max(1, _controller.CurrentKbBrightness);
        return ApplyKeyboardAndShowOsd(nextRgb, bri, "FN+RGB");
    }

    private bool ApplyKeyboardAndShowOsd((byte R, byte G, byte B) rgb, int brightness, string hint)
    {
        if (brightness > 0)
        {
            _lastNonZeroKbBrightness = brightness;
        }

        int sleepSec = _controller.CurrentKbSleepSeconds > 0
            ? _controller.CurrentKbSleepSeconds
            : _controller.Config.LastKeyboardSleepSeconds;
        bool sleepEnabled = _controller.CurrentKbSleepSeconds > 0;

        CommandResult res = _controller.SetKeyboardBacklightAndSync(
            rgb.R,
            rgb.G,
            rgb.B,
            brightness,
            sleepSec,
            sleepEnabled,
            _controller.Config.BootOverride,
            _isWindowVisible());

        if (res.Ok)
        {
            _onShowOsd(OsdFactory.ForKeyboardBacklight(brightness, rgb, _controller.CurrentMode, hint));
            return true;
        }
        return false;
    }

    // ===== Mode B (Coexistence OSD Mirror) =====

    private void OnMirrorPollTick()
    {
        if (_disposed || !_started || CurrentOperationMode != HotkeyOperationMode.CoexistenceMirror)
        {
            return;
        }
        if (_controller.IsHardwareWriteInProgress || Interlocked.Exchange(ref _mirrorPollBusy, 1) != 0)
        {
            return;
        }

        try
        {
            long verBefore = _controller.HardwareWriteVersion;
            AppSettingsSnapshot snap = _controller.Hardware.ReadAppSettingsQuick();
            long verAfter = _controller.HardwareWriteVersion;

            if (verBefore != verAfter || _controller.IsHardwareWriteInProgress)
            {
                // Internal write raced with read; wait for next clean tick.
                return;
            }

            ProcessExternalAppSettingsSample(snap, verAfter);
        }
        catch
        {
            // Ignore transient read glitches on 350ms mirror poll.
        }
        finally
        {
            Interlocked.Exchange(ref _mirrorPollBusy, 0);
        }
    }

    /// <summary>
    /// Compares a fast AppSettings snapshot against the last observed baseline and pops desktop OSD
    /// ONLY when an external OEM service (e.g. DCHUService/FnKey) changed hardware state.
    /// Changes initiated by ShadowControl's own HardwareWriteVersion are re-baselined silently.
    /// </summary>
    internal bool ProcessExternalAppSettingsSample(AppSettingsSnapshot snap, long? currentWriteVersionOverride = null)
    {
        ArgumentNullException.ThrowIfNull(snap);

        lock (_dispatchLock)
        {
            long writeVer = currentWriteVersionOverride ?? _controller.HardwareWriteVersion;

            // Cold baseline or our own internal write: silently re-baseline without popping duplicate OSD.
            if (_lastObservedSnap is null || writeVer != _lastSeenWriteVersion)
            {
                _lastObservedSnap = snap;
                _lastSeenWriteVersion = writeVer;
                return false;
            }

            AppSettingsSnapshot prev = _lastObservedSnap;
            _lastObservedSnap = snap;

            bool powerChanged = snap.PowerMode != prev.PowerMode;
            bool fanChanged = snap.FanMode != prev.FanMode
                || snap.FanTurboEnabled != prev.FanTurboEnabled
                || snap.FanIqstEnabled != prev.FanIqstEnabled;

            if (powerChanged)
            {
                var sync = _controller.SyncExternalAppSettings(snap, _isWindowVisible());
                _onShowOsd(OsdFactory.ForPowerMode(
                    sync.Mode,
                    _controller.CurrentRefreshHz,
                    sync.FanSub,
                    "SYNC"));
                return true;
            }

            if (fanChanged)
            {
                var sync = _controller.SyncExternalAppSettings(snap, _isWindowVisible());
                _onShowOsd(OsdFactory.ForFanStrategy(sync.Mode, sync.FanSub, "SYNC"));
                return true;
            }

            (byte r0, byte g0, byte b0) prevRgb = prev.KeyboardColorSlots.Count > 0
                ? (prev.KeyboardColorSlots[0].R, prev.KeyboardColorSlots[0].G, prev.KeyboardColorSlots[0].B)
                : _controller.CurrentKbColor;
            (byte r1, byte g1, byte b1) currRgb = snap.KeyboardColorSlots.Count > 0
                ? (snap.KeyboardColorSlots[0].R, snap.KeyboardColorSlots[0].G, snap.KeyboardColorSlots[0].B)
                : _controller.CurrentKbColor;

            bool kbChanged = snap.KeyboardBrightness != prev.KeyboardBrightness || prevRgb != currRgb;
            if (kbChanged)
            {
                _ = _controller.SyncExternalAppSettings(snap, _isWindowVisible());
                _onShowOsd(OsdFactory.ForKeyboardBacklight(
                    snap.KeyboardBrightness,
                    currRgb,
                    _controller.CurrentMode,
                    "SYNC"));
                return true;
            }

            if (snap.FnLockRaw != prev.FnLockRaw && snap.FnLockRaw is 1 or 2)
            {
                _controller.RequestLightTelemetryRefresh(_isWindowVisible());
                _onShowOsd(OsdFactory.ForPreference("fnLock", snap.FnLockRaw == 1, _controller.CurrentMode));
                return true;
            }

            if (snap.WinKeyFlag != prev.WinKeyFlag)
            {
                _controller.RequestLightTelemetryRefresh(_isWindowVisible());
                _onShowOsd(OsdFactory.ForPreference("winLock", snap.WinKeyFlag != 1, _controller.CurrentMode));
                return true;
            }

            if (snap.CameraEnabled != prev.CameraEnabled)
            {
                _controller.RequestLightTelemetryRefresh(_isWindowVisible());
                _onShowOsd(OsdFactory.ForPreference("camera", snap.CameraEnabled != 0, _controller.CurrentMode));
                return true;
            }

            if (snap.TouchPadEnabled != prev.TouchPadEnabled)
            {
                _controller.RequestLightTelemetryRefresh(_isWindowVisible());
                _onShowOsd(OsdFactory.ForPreference("touchpad", snap.TouchPadEnabled != 0, _controller.CurrentMode));
                return true;
            }

            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _monitor.NotifyReceived -= OnMonitorNotifyReceived;
        _monitor.MonitorFaulted -= OnMonitorFaulted;
        _monitor.Dispose();
    }
}
