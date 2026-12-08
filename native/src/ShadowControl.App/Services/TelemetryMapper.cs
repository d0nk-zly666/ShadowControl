using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using ShadowControl.App.Config;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Services;

namespace ShadowControl.App.Services;

internal static class TelemetryMapper
{
    public const string DefaultStockFanXmlPath = @"C:\ComboKey\profile_Fan.xml";

    public static string MapPowerMode(byte rawPowerMode) => rawPowerMode switch
    {
        2 => "performance",
        3 => "entertainment",
        0 or 4 => "quiet",
        _ => "entertainment",
    };

    public static string MapMuxMode(byte rawMuxMode) => rawMuxMode switch
    {
        3 => "mshybrid",
        _ => "discrete",
    };

    public static string ModeDisplayName(string mode) => mode switch
    {
        "performance" => "性能",
        "quiet" => "安静",
        _ => "娱乐",
    };

    public static string FanDisplayName(string subMode) => subMode switch
    {
        "max" => "最大",
        "custom" => "自定义",
        "turbo" => "Turbo",
        "iqst" => "IQST",
        _ => "自动",
    };

    /// <summary>
    /// Seeds UI 10-point curves from C:\ComboKey\profile_Fan.xml on first launch (strictly read-only).
    /// </summary>
    public static void TrySeedCurvesFromStockXml(AppConfig config, string xmlPath = DefaultStockFanXmlPath)
    {
        try
        {
            if (!File.Exists(xmlPath))
            {
                return;
            }

            XDocument doc = XDocument.Load(xmlPath);
            foreach (XElement prof in doc.Descendants("Profile"))
            {
                string nameAttr = (prof.Attribute("Name")?.Value ?? string.Empty).Trim().ToLowerInvariant();
                string? modeId = prof.Attribute("PowerModeID")?.Value?.Trim();
                string? modeKey = nameAttr switch
                {
                    "quiet" => "quiet",
                    "performance" => "performance",
                    "entertainment" => "entertainment",
                    _ => modeId switch
                    {
                        "0" or "4" => "quiet",
                        "2" => "performance",
                        "3" => "entertainment",
                        _ => null,
                    }
                };

                if (modeKey is null)
                {
                    continue;
                }

                if (!config.Curves.TryGetValue(modeKey, out FanCurvePairConfig? pair))
                {
                    pair = new FanCurvePairConfig();
                    config.Curves[modeKey] = pair;
                }

                var cpu = (int[])pair.Cpu.Clone();
                var gpu = (int[])pair.Gpu.Clone();
                foreach (XElement item in prof.Elements("CustomFan"))
                {
                    string? mod = item.Attribute("FanModule")?.Value;
                    if (!int.TryParse(item.Attribute("index")?.Value, out int idx) || idx < 0 || idx >= 10)
                    {
                        continue;
                    }
                    if (!int.TryParse(item.Attribute("duty")?.Value, out int duty))
                    {
                        continue;
                    }

                    if (mod == "0")
                    {
                        cpu[idx] = duty;
                    }
                    else if (mod == "1")
                    {
                        gpu[idx] = duty;
                    }
                }

                pair.Cpu = FanCurvePairConfig.SanitizeCurve(cpu);
                pair.Gpu = FanCurvePairConfig.SanitizeCurve(gpu);
            }
        }
        catch
        {
            // Non-critical seed path; keep defaults on error.
        }
    }

    public static object BuildTelemetryPayload(
        HardwareSnapshot snap,
        SystemAudioDisplayState audioDisp,
        IReadOnlyList<GpuProcessInfo> gpuProcs,
        AppConfig config,
        JsonElement? flexiKeyState,
        string? pendingMux,
        int gpuCoreOffsetMhz,
        int gpuMemOffsetMhz,
        bool fnKeyRunning,
        bool gpuSkippedForEco)
    {
        string mode = MapPowerMode(snap.AppSettings.PowerMode);
        string mux = MapMuxMode(snap.Mux.CurrentMode);

        // Reconcile active mode's fan sub-strategy with live firmware AppSettings
        var fanSub = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["performance"] = config.FanSub.GetValueOrDefault("performance", "auto"),
            ["entertainment"] = config.FanSub.GetValueOrDefault("entertainment", "auto"),
            ["quiet"] = config.FanSub.GetValueOrDefault("quiet", "auto"),
        };

        bool liveIqst = snap.AppSettings.FanIqstEnabled != 0;
        string liveActiveFanSub = snap.AppSettings.FanMode switch
        {
            1 => "max",
            6 => "custom",
            0 when mode == "performance" && snap.AppSettings.FanTurboEnabled != 0 => "turbo",
            0 when mode == "entertainment" && liveIqst => "iqst",
            _ => "auto",
        };
        fanSub[mode] = liveActiveFanSub;

        bool liveSilent = snap.AppSettings.FanSilentEnabled != 0 || snap.AppSettings.FanMode == 8;
        var slow = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["entertainment"] = mode == "entertainment" ? liveSilent : config.Slow.GetValueOrDefault("entertainment", true),
            ["quiet"] = mode == "quiet" ? liveSilent : config.Slow.GetValueOrDefault("quiet", true),
        };

        var autoOffset = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["performance"] = config.AutoOffset.GetValueOrDefault("performance", 0),
            ["entertainment"] = config.AutoOffset.GetValueOrDefault("entertainment", 0),
            ["quiet"] = config.AutoOffset.GetValueOrDefault("quiet", 0),
        };
        if (snap.AppSettings.FanAutoOffset <= 100 && liveActiveFanSub == "auto")
        {
            autoOffset[mode] = snap.AppSettings.FanAutoOffset;
        }

        FanChannelReading? cpuFan = snap.Fans.Channels.Count > 0 ? snap.Fans.Channels[0] : null;
        FanChannelReading? gpuFan = snap.Fans.Channels.Count > 1 ? snap.Fans.Channels[1] : null;

        int cpuTemp = cpuFan?.TemperatureC ?? 0;
        double cpuGhz = Math.Round((snap.Cpu.EstimatedClockMhz ?? snap.Cpu.BaseClockMhz ?? 0.0) / 1000.0, 2);
        int cpuUtil = (int)Math.Round(Math.Clamp(snap.Cpu.UtilizationPercent ?? snap.Cpu.ProcessorTimePercent ?? 0.0, 0.0, 100.0));
        int cpuW = EstimatePackagePowerFromTelemetry(cpuUtil, cpuGhz, mode);
        int cpuRpm = cpuFan?.Rpm ?? 0;
        int cpuDuty = cpuFan?.DutyPercent ?? 0;

        bool gpuOff = snap.AppSettings.TurnOffNvFlag != 0 || (gpuSkippedForEco && !snap.Gpu.Available);
        int gpuTemp = snap.Gpu.Available ? snap.Gpu.TemperatureC : (gpuFan?.TemperatureC ?? 0);
        int gpuClk = snap.Gpu.Available ? snap.Gpu.GraphicsClockMhz : 0;
        int gpuW = snap.Gpu.Available ? (int)Math.Round(snap.Gpu.PowerDrawWatts) : 0;
        int defaultModeCap = mode == "performance" ? 105 : (mode == "entertainment" ? 70 : 45);
        int gpuCap = snap.Gpu.Available && (snap.Gpu.EnforcedPowerLimitWatts ?? snap.Gpu.PowerLimitWatts) is double lim && lim > 0
            ? (int)Math.Round(lim)
            : defaultModeCap;
        int gpuUtil = snap.Gpu.Available ? snap.Gpu.UtilizationGpuPercent : 0;
        int gpuRpm = gpuFan?.Rpm ?? 0;
        int gpuDuty = gpuFan?.DutyPercent ?? 0;

        int refreshHz = snap.Display.CurrentFrequencyHz >= 120 ? 165 : 60;
        if (snap.Display.CurrentFrequencyHz > 0 && snap.Display.CurrentFrequencyHz is not (60 or 165))
        {
            refreshHz = snap.Display.CurrentFrequencyHz;
        }

        // FlexiCharger & Battery
        byte batStart = snap.FlexiCharger.StartPercent > 0 ? snap.FlexiCharger.StartPercent : config.Battery.SavedStart;
        byte batStop = snap.FlexiCharger.StopPercent > 0 ? snap.FlexiCharger.StopPercent : config.Battery.SavedStop;
        string batMode;
        if (snap.FlexiCharger.Status == 0 || (batStart >= 95 && batStop >= 100))
        {
            batMode = config.Battery.OneTimeFull ? config.Battery.PreOneTimeMode : "max";
        }
        else if (batStart == 70 && batStop == 80)
        {
            batMode = "recommended";
        }
        else
        {
            batMode = "custom";
        }

        int batLevel = snap.Battery.ChargePercent >= 0 ? snap.Battery.ChargePercent : 0;

        // Keyboard single-zone backlight
        KeyboardColorSlot slot0 = snap.AppSettings.KeyboardColorSlots.Count > 0
            ? snap.AppSettings.KeyboardColorSlots[0]
            : new KeyboardColorSlot(200, 0, 0, 1);
        int kbBrightness = Math.Clamp((int)snap.AppSettings.KeyboardBrightness, 0, 4);
        int kbSleep = snap.AppSettings.KeyboardSleepSeconds;
        bool kbSleepEnabled = kbSleep > 0;

        // Key locks & Preferences aligned with HardwareControlService.SetPreference polarity:
        // Sub-0x18 / App[0x124..0x126]: FnLock 1=on/2=off, WinKey 1=unlocked/2 or 0=locked, WinFnSwap 1=swapped/2=normal
        byte rawFnLock = snap.RawKeyLocksSub24.Length > 0 && snap.RawKeyLocksSub24[0] != 0 ? snap.RawKeyLocksSub24[0] : snap.AppSettings.FnLockRaw;
        byte rawWinKey = snap.RawKeyLocksSub24.Length > 1 && snap.RawKeyLocksSub24[1] != 0 ? snap.RawKeyLocksSub24[1] : snap.AppSettings.WinKeyFlag;
        byte rawWinFnSwap = snap.RawKeyLocksSub24.Length > 2 && snap.RawKeyLocksSub24[2] != 0 ? snap.RawKeyLocksSub24[2] : snap.AppSettings.WinFnSwapRaw;

        bool fnLock = rawFnLock == 1;
        bool winLock = rawWinKey == 2 || rawWinKey == 0;
        bool winFnSwap = rawWinFnSwap == 1;
        bool touchpad = snap.AppSettings.TouchPadEnabled != 0;
        bool camera = snap.AppSettings.CameraEnabled != 0;
        bool airplane = ReadOsAirplaneMode();

        return new
        {
            mode,
            fanSub = new
            {
                performance = fanSub["performance"],
                entertainment = fanSub["entertainment"],
                quiet = fanSub["quiet"],
            },
            slow = new
            {
                entertainment = slow["entertainment"],
                quiet = slow["quiet"],
            },
            autoOffset = new
            {
                performance = autoOffset["performance"],
                entertainment = autoOffset["entertainment"],
                quiet = autoOffset["quiet"],
            },
            curves = new
            {
                performance = new
                {
                    cpu = config.Curves["performance"].Cpu,
                    gpu = config.Curves["performance"].Gpu,
                },
                entertainment = new
                {
                    cpu = config.Curves["entertainment"].Cpu,
                    gpu = config.Curves["entertainment"].Gpu,
                },
                quiet = new
                {
                    cpu = config.Curves["quiet"].Cpu,
                    gpu = config.Curves["quiet"].Gpu,
                },
            },
            fanPresets = config.FanPresets,
            telemetry = new
            {
                cpuT = cpuTemp,
                cpuF = cpuGhz,
                cpuW,
                cpuUtil,
                cpuRpm,
                cpuDuty,
                gpuT = gpuTemp,
                gpuClk,
                gpuW,
                gpuCap,
                gpuUtil,
                gpuRpm,
                gpuDuty,
                gpuOff,
            },
            mux,
            pendingMux,
            refresh = refreshHz,
            quietAuto60Hz = config.QuietAuto60Hz,
            ecoDisableGpu = snap.AppSettings.TurnOffNvFlag != 0 || config.EcoDisableGpuInQuiet,
            gpuProcs = gpuProcs.Select(p => new
            {
                pid = p.Pid,
                name = p.Name,
                vramMb = Math.Round(p.VramMb, 0),
            }).ToArray(),
            gpuOc = new
            {
                coreMhz = gpuCoreOffsetMhz,
                memMhz = gpuMemOffsetMhz,
            },
            bat = new
            {
                mode = batMode,
                start = (int)(config.Battery.OneTimeFull ? config.Battery.PreOneTimeStart : batStart),
                stop = (int)(config.Battery.OneTimeFull ? config.Battery.PreOneTimeStop : batStop),
                level = batLevel,
                plugged = snap.Battery.AcOnline,
                charging = snap.Battery.Charging,
                rateW = Math.Round(Math.Abs(snap.Battery.RateMw) / 1000.0, 1),
                remWh = Math.Round(snap.Battery.RemainingCapacityMwh / 1000.0, 1),
                maxWh = Math.Round(snap.Battery.MaxCapacityMwh / 1000.0, 1),
                oneTimeFull = config.Battery.OneTimeFull,
            },
            kb = new
            {
                color = new int[] { slot0.R, slot0.G, slot0.B },
                brightness = kbBrightness,
                sleep = kbSleep > 0 ? kbSleep : config.LastKeyboardSleepSeconds,
                sleepEnabled = kbSleepEnabled,
                bootOverride = config.BootOverride,
            },
            prefs = new
            {
                winLock,
                winFnSwap,
                fnLock,
                touchpad,
                camera,
                airplane,
            },
            displayAudio = new
            {
                blueLight = audioDisp.BlueLightLevel,
                brightness = audioDisp.BrightnessPercent,
                volume = audioDisp.VolumePercent,
                muted = audioDisp.Muted,
                caps = audioDisp.CapsLock,
                num = audioDisp.NumLock,
                scr = audioDisp.ScrollLock,
            },
            flexikeyState = flexiKeyState,
            auto = new
            {
                enabled = config.Auto.Enabled,
                exitDelaySec = config.Auto.ExitDelaySec,
                rules = config.Auto.Rules,
                logs = config.Auto.Logs,
                onBattery = config.Auto.OnBattery,
                onAc = config.Auto.OnAc,
            },
            settings = new
            {
                autoStart = config.AutoStart,
                closeAction = config.CloseAction,
                theme = config.Theme,
                fnKeyRunning,
            },
        };
    }

    private static int EstimatePackagePowerFromTelemetry(int utilPercent, double clockGhz, string mode)
    {
        // Standard user-mode PDH does not expose Ring-0 Intel RAPL MSRs directly; derive smooth TDP-bounded package estimate from live PDH utilization & frequency.
        double idleW = mode == "quiet" ? 8.0 : 12.0;
        double maxW = mode == "performance" ? 75.0 : (mode == "entertainment" ? 55.0 : 35.0);
        double freqFactor = Math.Clamp(clockGhz / 4.2, 0.35, 1.15);
        double loadRatio = Math.Pow(Math.Clamp(utilPercent / 100.0, 0.0, 1.0), 0.85);
        return (int)Math.Round(Math.Clamp(idleW + (maxW - idleW) * loadRatio * freqFactor, 5.0, 115.0));
    }

    internal static bool ReadOsAirplaneMode()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState",
                writable: false);
            if (key?.GetValue(string.Empty) is int state)
            {
                return state != 0;
            }
        }
        catch
        {
            // Ignore if unavailable.
        }
        return false;
    }
}
