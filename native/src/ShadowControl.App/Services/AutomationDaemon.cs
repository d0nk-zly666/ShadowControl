using Microsoft.Win32;
using ShadowControl.App.Config;
using ShadowControl.App.Interop;

namespace ShadowControl.App.Services;

/// <summary>
/// Background daemon managing:
/// 1. 2.5s lightweight process scan for game/app auto-switching + exitDelaySec restore;
/// 2. SystemEvents.PowerModeChanged AC/Battery plug-unplug linkage + OneTimeFull unplug restore;
/// 3. Low-frequency (15s) tray battery check with skipGpuWakeWhenEco: true so RTX 4070 never wakes in MSHybrid eco.
/// </summary>
internal sealed class AutomationDaemon : IDisposable
{
    private readonly AppHostController _controller;
    private readonly Func<bool> _isWindowVisible;
    private readonly System.Threading.Timer _processTimer;
    private readonly System.Threading.Timer _trayHealthTimer;
    private readonly object _gate = new();

    private int _procTickBusy;
    private int _healthTickBusy;
    private bool _disposed;
    private bool _started;

    // Active game rule tracking
    private string? _activeRuleId;
    private string? _activeRuleExe;
    private string? _preRuleMode;
    private string? _preRuleFanSub;
    private DateTimeOffset? _exitRestoreDeadline;

    // AC / Battery transition tracking
    private bool _lastAcOnline;
    private string? _preBatteryMode;
    private int? _preBatteryKbBrightness;
    private bool _kbTurnedOffByBattery;

    public AutomationDaemon(AppHostController controller, Func<bool> isWindowVisible)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _isWindowVisible = isWindowVisible ?? throw new ArgumentNullException(nameof(isWindowVisible));

        _processTimer = new System.Threading.Timer(OnProcessTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        _trayHealthTimer = new System.Threading.Timer(OnTrayHealthTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        _started = true;
        _lastAcOnline = _controller.CurrentAcOnline;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

        // Delay first process scan by 2.5s so cold-start path remains 100% zero-write.
        _processTimer.Change(TimeSpan.FromMilliseconds(2500), TimeSpan.FromMilliseconds(2500));
        _trayHealthTimer.Change(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private void OnProcessTimerTick(object? state)
    {
        if (_disposed || Interlocked.Exchange(ref _procTickBusy, 1) != 0)
        {
            return;
        }

        try
        {
            EvaluateProcessRules();
        }
        catch
        {
            // Keep background watcher resilient against transient OS errors.
        }
        finally
        {
            Interlocked.Exchange(ref _procTickBusy, 0);
        }
    }

    private void EvaluateProcessRules()
    {
        bool autoEnabled = _controller.Config.Auto.Enabled;
        int exitDelaySec = _controller.Config.Auto.ExitDelaySec;
        List<AutoRuleConfig> rulesSnapshot = _controller.Config.Auto.Rules.ToList();

        lock (_gate)
        {
            if (!autoEnabled)
            {
                _activeRuleId = null;
                _activeRuleExe = null;
                _exitRestoreDeadline = null;
                return;
            }

            bool anyEnabledRules = rulesSnapshot.Any(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Exe));
            if (!anyEnabledRules && _activeRuleId is null)
            {
                return;
            }

            HashSet<string> runningExes = Win32Native.GetRunningProcessExeNames();
            AutoRuleConfig? matched = null;
            foreach (AutoRuleConfig rule in rulesSnapshot)
            {
                if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Exe))
                {
                    continue;
                }

                string fileName = Path.GetFileName(rule.Exe.Trim());
                string withExt = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? fileName
                    : fileName + ".exe";

                if (runningExes.Contains(fileName) || runningExes.Contains(withExt))
                {
                    matched = rule;
                    break;
                }
            }

            bool visible = _isWindowVisible();

            if (matched is not null)
            {
                _exitRestoreDeadline = null;
                if (!string.Equals(_activeRuleId, matched.Id, StringComparison.Ordinal))
                {
                    if (_activeRuleId is null)
                    {
                        _preRuleMode = _controller.CurrentMode;
                        _preRuleFanSub = _controller.CurrentFanSub;
                    }

                    _activeRuleId = matched.Id;
                    _activeRuleExe = Path.GetFileName(matched.Exe.Trim());

                    var modeRes = _controller.SetPowerModeAndSync(matched.Mode, windowVisible: false, applyRememberedFan: false);
                    var fanRes = _controller.SetFanStrategyAndSync(matched.Mode, matched.Fan, silentOpt: null, autoOffsetOpt: null, windowVisible: false);

                    if (modeRes.Ok || fanRes.Ok)
                    {
                        string summary = $"→ {TelemetryMapper.ModeDisplayName(matched.Mode)} · {TelemetryMapper.FanDisplayName(matched.Fan)}";
                        _controller.AppendAutoLog(_activeRuleExe, summary);
                        if (visible)
                        {
                            _ = _controller.CaptureAndPublishTelemetry(windowVisible: true, publishEvent: true);
                        }
                    }
                }
                return;
            }

            // Active rule process exited -> wait exitDelaySec before restoring pre-rule mode
            if (_activeRuleId is not null)
            {
                if (_exitRestoreDeadline is null)
                {
                    _exitRestoreDeadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0, exitDelaySec));
                }

                if (DateTimeOffset.UtcNow >= _exitRestoreDeadline.Value)
                {
                    string restoreMode = _preRuleMode ?? "entertainment";
                    string restoreFan = _preRuleFanSub ?? "auto";
                    string exitedExe = _activeRuleExe ?? "应用退出";

                    _activeRuleId = null;
                    _activeRuleExe = null;
                    _preRuleMode = null;
                    _preRuleFanSub = null;
                    _exitRestoreDeadline = null;

                    _ = _controller.SetPowerModeAndSync(restoreMode, windowVisible: false, applyRememberedFan: false);
                    _ = _controller.SetFanStrategyAndSync(restoreMode, restoreFan, silentOpt: null, autoOffsetOpt: null, windowVisible: false);
                    _controller.AppendAutoLog(exitedExe, $"{exitDelaySec}s 恢复{TelemetryMapper.ModeDisplayName(restoreMode)}");

                    if (visible)
                    {
                        _ = _controller.CaptureAndPublishTelemetry(windowVisible: true, publishEvent: true);
                    }
                }
            }
        }
    }

    private void OnTrayHealthTick(object? state)
    {
        if (_disposed || Interlocked.Exchange(ref _healthTickBusy, 1) != 0)
        {
            return;
        }

        try
        {
            // When window is visible, MainForm's 1000ms loop already handles live snapshots.
            // When hidden in tray, perform low-frequency check with windowVisible=false (enforcing skipGpuWakeWhenEco: true).
            if (!_isWindowVisible())
            {
                _ = _controller.CaptureAndPublishTelemetry(windowVisible: false, publishEvent: false, dropIfStale: true);
            }
        }
        catch
        {
            // Ignore transient driver query glitches in background.
        }
        finally
        {
            Interlocked.Exchange(ref _healthTickBusy, 0);
        }
    }

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (_disposed || e.Mode != PowerModes.StatusChange)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                HandlePowerLineStatusChange();
            }
            catch
            {
                // Prevent background task fault from crashing app.
            }
        });
    }

    private void HandlePowerLineStatusChange()
    {
        bool acNow = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;

        lock (_gate)
        {
            if (acNow == _lastAcOnline)
            {
                return;
            }
            _lastAcOnline = acNow;
        }

        bool visible = _isWindowVisible();

        if (!acNow)
        {
            // Unplugged -> DC battery
            if (_controller.Config.Battery.OneTimeFull)
            {
                _ = _controller.SetOneTimeFullAndSync(enabled: false, windowVisible: false);
            }

            if (_controller.Config.Auto.Enabled)
            {
                AutoOnBatteryConfig batOpts = _controller.Config.Auto.OnBattery;
                var actions = new List<string>();

                _preBatteryMode = _controller.CurrentMode;
                if (batOpts.Quiet && _controller.CurrentMode != "quiet")
                {
                    if (_controller.SetPowerModeAndSync("quiet", windowVisible: false, applyQuietRefreshLink: false).Ok)
                    {
                        actions.Add("安静");
                    }
                }

                if (batOpts.Hz60 && _controller.CurrentRefreshHz != 60)
                {
                    if (_controller.SetRefreshRateAndSync(60, quietAuto60Hz: null, windowVisible: false).Ok)
                    {
                        actions.Add("60 Hz");
                    }
                }

                if (batOpts.KbOff && _controller.CurrentKbBrightness > 0)
                {
                    _preBatteryKbBrightness = _controller.CurrentKbBrightness;
                    (byte r, byte g, byte b) = _controller.CurrentKbColor;
                    int sleep = _controller.CurrentKbSleepSeconds;
                    if (_controller.SetKeyboardBacklightAndSync(r, g, b, 0, sleep, sleep > 0, _controller.Config.BootOverride, windowVisible: false).Ok)
                    {
                        _kbTurnedOffByBattery = true;
                        actions.Add("关背光");
                    }
                }

                if (actions.Count > 0)
                {
                    _controller.AppendAutoLog("直流电池供电", string.Join(" · ", actions));
                }
            }
        }
        else
        {
            // Plugged in -> AC online
            if (_controller.Config.Auto.Enabled)
            {
                AutoOnAcConfig acOpts = _controller.Config.Auto.OnAc;
                var actions = new List<string>();

                if (acOpts.Restore && !string.IsNullOrWhiteSpace(_preBatteryMode) && _preBatteryMode != _controller.CurrentMode)
                {
                    if (_controller.SetPowerModeAndSync(_preBatteryMode, windowVisible: false, applyQuietRefreshLink: false).Ok)
                    {
                        actions.Add($"恢复{TelemetryMapper.ModeDisplayName(_preBatteryMode)}");
                    }
                }

                if (acOpts.Hz165 && _controller.CurrentRefreshHz != 165)
                {
                    if (_controller.SetRefreshRateAndSync(165, quietAuto60Hz: null, windowVisible: false).Ok)
                    {
                        actions.Add("165 Hz");
                    }
                }

                if (acOpts.Restore && _kbTurnedOffByBattery && _preBatteryKbBrightness is > 0)
                {
                    (byte r, byte g, byte b) = _controller.CurrentKbColor;
                    int sleep = _controller.CurrentKbSleepSeconds;
                    if (_controller.SetKeyboardBacklightAndSync(r, g, b, _preBatteryKbBrightness.Value, sleep, sleep > 0, _controller.Config.BootOverride, windowVisible: false).Ok)
                    {
                        actions.Add("恢复背光");
                    }
                    _kbTurnedOffByBattery = false;
                }

                if (actions.Count > 0)
                {
                    _controller.AppendAutoLog("接入交流电源", string.Join(" · ", actions));
                }
            }
        }

        _ = _controller.CaptureAndPublishTelemetry(windowVisible: visible, publishEvent: visible);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_started)
            {
                SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
            }
            _processTimer.Dispose();
            _trayHealthTimer.Dispose();
        }
    }
}
