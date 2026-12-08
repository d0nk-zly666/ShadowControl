using System.Text.Json;
using System.Text.Json.Serialization;
using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Readers;

namespace ShadowControl.Probe;

internal static class Program
{
    public static int Main(string[] args)
    {
        bool crossCheck = args.Contains("--crosscheck", StringComparer.OrdinalIgnoreCase);
        bool jsonOutput = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        int watchSeconds = ParseWatchSeconds(args);

        try
        {
            using var acpiClient = new AcpiBridgeClient();
            var directService = new DchuReadService(acpiClient);
            HardwareSnapshot direct = directService.CaptureFullSnapshot(
                includeCpuPdh: true,
                includeGpuNvml: true,
                includeOsBattery: true);

            if (jsonOutput)
            {
                var jsonOptions = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
                };
                Console.WriteLine(JsonSerializer.Serialize(direct, jsonOptions));
                return 0;
            }

            PrintSnapshot(direct, acpiClient.DevicePath);

            if (crossCheck)
            {
                RunCrossCheck(direct, acpiClient);
            }

            if (watchSeconds > 0)
            {
                WatchEventsOnce(acpiClient, watchSeconds);
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[FATAL] Probe failed: {0}", ex);
            return 1;
        }
    }

    private static int ParseWatchSeconds(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--watch-events", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out int sec) && sec > 0)
                {
                    return sec;
                }
                return 2;
            }
        }
        return 0;
    }

    private static void PrintSnapshot(HardwareSnapshot s, string devicePath)
    {
        Console.WriteLine("=== ShadowControl.Probe (Read-Only Hardware Layer) ===");
        Console.WriteLine("Timestamp       : {0:yyyy-MM-dd HH:mm:ss zzz}", s.Timestamp);
        Console.WriteLine("Transport       : {0}", s.TransportName);
        Console.WriteLine("Device Path     : {0}", devicePath);
        Console.WriteLine();

        var a = s.AppSettings;
        Console.WriteLine("[AppSettings (IOCTL 0x0032240C ReadOnly)]");
        Console.WriteLine("  ClevoID/AppVer: 0x{0:X4} / {1} (UIStyle={2})", a.ClevoId, a.AppVersion, a.UiStyle);
        Console.WriteLine("  PowerMode[101]: {0}", a.PowerModeName);
        Console.WriteLine("  Fan[405..409] : Mode={0} ManualDuty={1}% Turbo={2} Silent(0x409)={3} AutoOffset(0x450)={4}",
            a.FanMode, a.FanManualDutyPercent, a.FanTurboEnabled, a.FanSilentEnabled, a.FanAutoOffset);
        Console.WriteLine("  PerModeFan    : Modes=[{0}] Duties=[{1}]",
            string.Join(",", a.PerModeFanModes), string.Join(",", a.PerModeFanManualDuties));
        Console.WriteLine("  Prefs         : Camera(106)={0} TouchPad(10A)={1} TurnOffNV(105)={2} FnLock(124)={3} WinKey(125)={4} Swap(126)={5}",
            a.CameraEnabled, a.TouchPadEnabled, a.TurnOffNvFlag, a.FnLockRaw, a.WinKeyFlag, a.WinFnSwapRaw);
        Console.WriteLine("  Refresh       : LowSupp(11B)={0} LowAuto(11C)={1} AppHz(135)={2}",
            a.LowRefreshSupported, a.LowRefreshAutoEnabled, a.CurrentRefreshRateHz);
        Console.WriteLine("  Keyboard      : Type(204)={0} Mode(220)={1} Bright(223)={2} Sleep(227)={3}s",
            a.KeyboardType, a.KeyboardMode, a.KeyboardBrightness, a.KeyboardSleepSeconds);
        for (int i = 0; i < a.KeyboardColorSlots.Count; i++)
        {
            var c = a.KeyboardColorSlots[i];
            Console.WriteLine("    Slot[{0} @0x{1:X3}]: RGB=({2},{3},{4}) Raw=[{5:X2} {6:X2} {7:X2} {8:X2}]",
                i, 0x250 + i * 4, c.R, c.G, c.B, c.Raw0, c.G, c.B, c.R);
        }
        Console.WriteLine();

        Console.WriteLine("[Fans (WMI 12 + WMI 4 Sub-0x28/0x2A)]");
        foreach (FanChannelReading f in s.Fans.Channels)
        {
            Console.WriteLine("  {0,-12}: RPM={1,5} (raw=0x{2:X4}) Duty={3,3}% (byte=0x{4:X2}) Temp={5,2}C MinRPM={6} MaxRPM={7} MaxTurbo={8}",
                f.Name, f.Rpm, f.RawTachWord, f.DutyPercent, f.DutyByte, f.TemperatureC, f.MinRpm, f.MaxRpm, f.MaxTurboRpm);
            if (f.FirmwareCurve.Count > 0 && f.MaxRpm > 0)
            {
                Console.WriteLine("    Curve TempC : {0}", string.Join(", ", f.FirmwareCurve.Select(p => string.Format("{0,3}", p.TempC))));
                Console.WriteLine("    Curve Duty% : {0}", string.Join(", ", f.FirmwareCurve.Select(p => string.Format("{0,3}", p.DutyPercent))));
            }
        }
        Console.WriteLine();

        var c0 = s.Capabilities;
        Console.WriteLine("[Capabilities (WMI 4 Sub-0x08 & WMI 16/70/82/96/122)]");
        Console.WriteLine("  WMI Words     : 16=0x{0:X8} 70=0x{1:X8} 82=0x{2:X8} 96=0x{3:X8} 122=0x{4:X8}",
            c0.Wmi16, c0.Wmi70, c0.Wmi82, c0.Wmi96, c0.Wmi122);
        Console.WriteLine("  Sub-8[15..25] : {0}", BitConverter.ToString(c0.RawSub8.Skip(15).Take(11).ToArray()));
        Console.WriteLine("  Flags         : Perf={0} Ent={1} PowerSaving={2} Quiet={3} QuietPlus={4} TurboFan={5} SlowFan={6} CustomFan={7} Mux={8} Gc6={9} CpuOc={10} GpuOc={11} PD={12} KbBreath={13}",
            c0.SupportPerformanceMode, c0.SupportEntertainmentMode, c0.SupportPowerSavingMode,
            c0.SupportQuietMode, c0.SupportQuietPlusMode,
            c0.SupportTurboFan, c0.SupportSlowFan, c0.SupportCustomFan,
            c0.SupportGpuSwitch, c0.SupportGc6, c0.SupportCpuOc, c0.SupportGpuOc,
            c0.SupportPdPowerLevel, c0.SupportKb15ColorBreath);
        Console.WriteLine();

        Console.WriteLine("[GPU MUX & Display (WMI 4 Sub-0x15 & Sub-0x0C + User32)]");
        Console.WriteLine("  MUX           : {0}, SupportMask=0x{1:X2} (MSHybrid={2}, Discrete={3}, DDS={4}, iGPU={5}) Raw=[{6:X2} {7:X2}]",
            s.Mux.CurrentModeName, s.Mux.SupportMask,
            s.Mux.SupportsMsHybrid, s.Mux.SupportsDiscrete, s.Mux.SupportsDynamicDisplaySwitch, s.Mux.SupportsIgpuOnly,
            s.Mux.RawSub21.ElementAtOrDefault(0), s.Mux.RawSub21.ElementAtOrDefault(1));
        Console.WriteLine("  Display       : HWID={0} Active={1}x{2}@{3}Hz Supported=[{4}]Hz",
            string.IsNullOrEmpty(s.Display.PanelHwid) ? "(unknown)" : s.Display.PanelHwid,
            s.Display.CurrentWidth, s.Display.CurrentHeight, s.Display.CurrentFrequencyHz,
            string.Join(",", s.Display.SupportedFrequenciesHz));
        Console.WriteLine();

        Console.WriteLine("[FlexiCharger & OS Battery (WMI 4 Sub-0x1E + PowrProf)]");
        Console.WriteLine("  FlexiCharger  : [{0}, {1}, {2}] (AppSettings 12E={3}, AutoEnable 132={4})",
            s.FlexiCharger.Status, s.FlexiCharger.StartPercent, s.FlexiCharger.StopPercent,
            a.FlexiChargerAppSetting, a.FlexiChargerAutoEnable);
        Console.WriteLine("    StartOpts   : [{0}]", string.Join(", ", s.FlexiCharger.SupportedStartThresholds));
        Console.WriteLine("    StopOpts    : [{0}]", string.Join(", ", s.FlexiCharger.SupportedStopThresholds));
        Console.WriteLine("  OS Battery    : Level={0}% AC={1} Charging={2} Discharging={3} Rate={4}mW Rem={5}/{6}mWh",
            s.Battery.ChargePercent, s.Battery.AcOnline, s.Battery.Charging, s.Battery.Discharging,
            s.Battery.RateMw, s.Battery.RemainingCapacityMwh, s.Battery.MaxCapacityMwh);
        Console.WriteLine();

        Console.WriteLine("[GPU Telemetry (NVML)]");
        if (s.Gpu.Available)
        {
            Console.WriteLine("  GPU           : {0}", s.Gpu.Name);
            Console.WriteLine("  Temp / Util   : {0} C | GPU {1}% | Mem {2}%", s.Gpu.TemperatureC, s.Gpu.UtilizationGpuPercent, s.Gpu.UtilizationMemoryPercent);
            Console.WriteLine("  Clocks        : Core {0} MHz (Max {1} MHz) | Mem {2} MHz", s.Gpu.GraphicsClockMhz, s.Gpu.MaxGraphicsClockMhz, s.Gpu.MemoryClockMhz);
            Console.WriteLine("  Power         : Draw={0:F2} W | Enforced={1} W | Default={2} W | Range=[{3}..{4}] W",
                s.Gpu.PowerDrawWatts,
                FmtDouble(s.Gpu.EnforcedPowerLimitWatts, "F2"),
                FmtDouble(s.Gpu.DefaultPowerLimitWatts, "F2"),
                FmtDouble(s.Gpu.MinPowerLimitWatts, "F2"),
                FmtDouble(s.Gpu.MaxPowerLimitWatts, "F2"));
        }
        else
        {
            Console.WriteLine("  NVML Unavail  : {0}", s.Gpu.Error);
        }
        Console.WriteLine();

        Console.WriteLine("[CPU Telemetry (PDH)]");
        if (s.Cpu.Available)
        {
            Console.WriteLine("  CPU           : Util={0}% | ProcTime={1}% | Base={2} MHz | Perf={3}% | EstClock={4} MHz",
                FmtDouble(s.Cpu.UtilizationPercent, "F1"),
                FmtDouble(s.Cpu.ProcessorTimePercent, "F1"),
                FmtDouble(s.Cpu.BaseClockMhz, "F0"),
                FmtDouble(s.Cpu.PerformancePercent, "F1"),
                FmtDouble(s.Cpu.EstimatedClockMhz, "F0"));
        }
        else
        {
            Console.WriteLine("  PDH Unavail   : {0}", s.Cpu.Error);
        }
        Console.WriteLine();
        Console.WriteLine("[Raw KeyLocks Sub-24] : {0}", BitConverter.ToString(s.RawKeyLocksSub24.Take(8).ToArray()));
        Console.WriteLine("[Raw GPU Caps Sub-9]  : {0}", BitConverter.ToString(s.RawGpuModeCapsSub9.Take(12).ToArray()));
    }

    private static void RunCrossCheck(HardwareSnapshot direct, AcpiBridgeClient acpiClient)
    {
        Console.WriteLine();
        Console.WriteLine("=== CrossCheck vs AppInstall\\InsydeDCHU.dll ===");
        using var dchu = new InsydeDchuNative();
        var dchuService = new DchuReadService(dchu);
        HardwareSnapshot reference = dchuService.CaptureFullSnapshot(
            includeCpuPdh: false,
            includeGpuNvml: false,
            includeOsBattery: false);

        int mismatches = 0;
        void Check(string item, bool ok, string detail)
        {
            Console.WriteLine("  [{0}] {1,-30}: {2}", ok ? "MATCH" : "DIFF ", item, detail);
            if (!ok) mismatches++;
        }

        bool appEq = direct.AppSettings.RawBlob.AsSpan().SequenceEqual(reference.AppSettings.RawBlob);
        Check("AppSettings (4096B)", appEq,
            string.Format("Mode={0}/{1}, 0x409={2}/{3}, 0x204={4}/{5}",
                direct.AppSettings.PowerMode, reference.AppSettings.PowerMode,
                direct.AppSettings.FanSilentEnabled, reference.AppSettings.FanSilentEnabled,
                direct.AppSettings.KeyboardType, reference.AppSettings.KeyboardType));

        Check("WMI 16/70/82/96/122",
            direct.Capabilities.Wmi16 == reference.Capabilities.Wmi16 &&
            direct.Capabilities.Wmi70 == reference.Capabilities.Wmi70 &&
            direct.Capabilities.Wmi82 == reference.Capabilities.Wmi82 &&
            direct.Capabilities.Wmi96 == reference.Capabilities.Wmi96 &&
            direct.Capabilities.Wmi122 == reference.Capabilities.Wmi122,
            string.Format("direct=({0:X},{1:X},{2:X},{3:X},{4:X}) dchu=({5:X},{6:X},{7:X},{8:X},{9:X})",
                direct.Capabilities.Wmi16, direct.Capabilities.Wmi70, direct.Capabilities.Wmi82, direct.Capabilities.Wmi96, direct.Capabilities.Wmi122,
                reference.Capabilities.Wmi16, reference.Capabilities.Wmi70, reference.Capabilities.Wmi82, reference.Capabilities.Wmi96, reference.Capabilities.Wmi122));

        Check("WMI 4 Sub-8 [15..25]",
            direct.Capabilities.RawSub8.AsSpan(15, 11).SequenceEqual(reference.Capabilities.RawSub8.AsSpan(15, 11)),
            BitConverter.ToString(reference.Capabilities.RawSub8.Skip(15).Take(11).ToArray()));

        Check("WMI 4 Sub-21 (MUX)",
            direct.Mux.CurrentMode == reference.Mux.CurrentMode && direct.Mux.SupportMask == reference.Mux.SupportMask,
            string.Format("direct=[{0},{1}] dchu=[{2},{3}]",
                direct.Mux.CurrentMode, direct.Mux.SupportMask,
                reference.Mux.CurrentMode, reference.Mux.SupportMask));

        Check("WMI 4 Sub-30 (FlexiCharger)",
            direct.FlexiCharger.Status == reference.FlexiCharger.Status &&
            direct.FlexiCharger.StartPercent == reference.FlexiCharger.StartPercent &&
            direct.FlexiCharger.StopPercent == reference.FlexiCharger.StopPercent,
            string.Format("direct=[{0},{1},{2}] dchu=[{3},{4},{5}]",
                direct.FlexiCharger.Status, direct.FlexiCharger.StartPercent, direct.FlexiCharger.StopPercent,
                reference.FlexiCharger.Status, reference.FlexiCharger.StartPercent, reference.FlexiCharger.StopPercent));

        Check("WMI 4 Sub-12 (Display HWID)",
            direct.Display.PanelHwid == reference.Display.PanelHwid,
            string.Format("direct={0} dchu={1}", direct.Display.PanelHwid, reference.Display.PanelHwid));

        Check("WMI 4 Sub-40 (Fan MaxRPM)",
            direct.Fans.Channels[0].MaxRpm == reference.Fans.Channels[0].MaxRpm &&
            direct.Fans.Channels[1].MaxRpm == reference.Fans.Channels[1].MaxRpm,
            string.Format("direct=({0},{1}) dchu=({2},{3})",
                direct.Fans.Channels[0].MaxRpm, direct.Fans.Channels[1].MaxRpm,
                reference.Fans.Channels[0].MaxRpm, reference.Fans.Channels[1].MaxRpm));

        byte[] w12Direct = acpiClient.QueryDsmBuffer(12);
        byte[] w12Dchu = dchu.QueryDsmBuffer(12);
        int cpuTempD = w12Direct[18];
        int cpuTempI = w12Dchu[18];
        int gpuTempD = w12Direct[21];
        int gpuTempI = w12Dchu[21];
        int cpuRpmD = DchuReadService.RawTachToRpm((w12Direct[2] << 8) | w12Direct[3]);
        int cpuRpmI = DchuReadService.RawTachToRpm((w12Dchu[2] << 8) | w12Dchu[3]);
        int gpuRpmD = DchuReadService.RawTachToRpm((w12Direct[4] << 8) | w12Direct[5]);
        int gpuRpmI = DchuReadService.RawTachToRpm((w12Dchu[4] << 8) | w12Dchu[5]);

        Check("WMI 12 Live Fan Sensors",
            Math.Abs(cpuTempD - cpuTempI) <= 1 && Math.Abs(gpuTempD - gpuTempI) <= 1 &&
            (cpuRpmD == 0) == (cpuRpmI == 0) && (gpuRpmD == 0) == (gpuRpmI == 0),
            string.Format("CPU={0}/{1}C ({2}/{3} RPM), GPU={4}/{5}C ({6}/{7} RPM)",
                cpuTempD, cpuTempI, cpuRpmD, cpuRpmI,
                gpuTempD, gpuTempI, gpuRpmD, gpuRpmI));

        Console.WriteLine("CrossCheck Summary: {0} mismatch(es).", mismatches);
    }

    private static void WatchEventsOnce(AcpiBridgeClient client, int timeoutSeconds)
    {
        Console.WriteLine();
        Console.WriteLine("[Event Watch (IOCTL 0x00322404 + 0x00322408, timeout={0}s)]", timeoutSeconds);
        bool signaled = client.TryWaitForEcNotify(timeoutSeconds * 1000, out uint val);
        Console.WriteLine(signaled
            ? string.Format("  Notify received: 0x{0:X8} ({0})", val)
            : "  No ACPI Notify within timeout (wait path verified cleanly).");
    }

    private static string FmtDouble(double? value, string format)
    {
        return value.HasValue ? value.Value.ToString(format) : "N/A";
    }
}
