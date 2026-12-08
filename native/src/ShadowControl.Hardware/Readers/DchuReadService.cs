using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;

namespace ShadowControl.Hardware.Readers;

/// <summary>
/// Strictly read-only hardware/firmware reader over any IAcpiDchuTransport
/// (direct AcpiBridge.sys IOCTL or AppInstall InsydeDCHU.dll cross-check).
/// </summary>
public sealed class DchuReadService
{
    private const double TachTickSeconds = 5.565217391304348e-05;

    private readonly IAcpiDchuTransport _transport;
    private readonly GpuTelemetryReader _gpuReader = new();
    private readonly CpuTelemetryReader _cpuReader = new();
    private readonly BatteryAndDisplayReader _batDisplayReader = new();

    public DchuReadService(IAcpiDchuTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public AppSettingsSnapshot ReadAppSettingsOnly()
        => ParseAppSettings(_transport.ReadAppSettingsAll());

    public HardwareSnapshot CaptureFullSnapshot(bool includeCpuPdh = true, bool includeGpuNvml = true, bool includeOsBattery = true)
    {
        byte[] appBlob = _transport.ReadAppSettingsAll();
        AppSettingsSnapshot app = ParseAppSettings(appBlob);

        byte[] wmi12 = _transport.QueryDsmBuffer(12);
        byte[] wmi13 = _transport.QueryDsmBuffer(13);
        byte[] fan12Table = _transport.QueryWmi4SubCommand(0x28, 256);
        byte[] fan34Table = _transport.QueryWmi4SubCommand(0x2A, 256);
        FanTelemetrySnapshot fans = ParseFans(wmi12, wmi13, fan12Table, fan34Table);

        byte[] sub8 = _transport.QueryWmi4SubCommand(0x08, 256);
        int wmi16 = _transport.QueryDsmInteger(16);
        int wmi70 = _transport.QueryDsmInteger(70);
        int wmi82 = _transport.QueryDsmInteger(82);
        int wmi96 = _transport.QueryDsmInteger(96);
        int wmi122 = _transport.QueryDsmInteger(122);
        CapabilitySnapshot caps = ParseCapabilities(sub8, wmi16, wmi70, wmi82, wmi96, wmi122);

        byte[] sub21 = _transport.QueryWmi4SubCommand(0x15, 256);
        MuxStateSnapshot mux = ParseMux(sub21);

        byte[] sub30 = _transport.QueryWmi4SubCommand(0x1E, 48);
        FlexiChargerSnapshot flexi = ParseFlexiCharger(sub30);

        byte[] sub12 = _transport.QueryWmi4SubCommand(0x0C, 256);
        DisplayRefreshSnapshot disp = ParseDisplay(sub12);

        byte[] sub24 = _transport.QueryWmi4SubCommand(0x18, 256);
        byte[] sub9 = _transport.QueryWmi4SubCommand(0x09, 256);
        byte[] wmi17 = _transport.QueryDsmBuffer(17);
        byte[] wmi18 = _transport.QueryDsmBuffer(18);

        return new HardwareSnapshot
        {
            Timestamp = DateTimeOffset.Now,
            TransportName = _transport.TransportName,
            AppSettings = app,
            Fans = fans,
            Capabilities = caps,
            Mux = mux,
            FlexiCharger = flexi,
            Display = disp,
            RawKeyLocksSub24 = sub24,
            RawGpuModeCapsSub9 = sub9,
            RawWmi17 = wmi17,
            RawWmi18 = wmi18,
            Gpu = includeGpuNvml ? _gpuReader.Read() : new GpuTelemetrySnapshot { Available = false, Error = "Skipped" },
            Cpu = includeCpuPdh ? _cpuReader.Read() : new CpuTelemetrySnapshot { Available = false, Error = "Skipped" },
            Battery = includeOsBattery ? _batDisplayReader.ReadBattery() : new BatteryStatusSnapshot(),
        };
    }

    public HardwareSnapshot CaptureFullSnapshotWithEcoGuard(bool skipGpuWakeWhenEco)
    {
        byte[] appBlob = _transport.ReadAppSettingsAll();
        AppSettingsSnapshot app = ParseAppSettings(appBlob);

        byte[] wmi12 = _transport.QueryDsmBuffer(12);
        byte[] wmi13 = _transport.QueryDsmBuffer(13);
        byte[] fan12Table = _transport.QueryWmi4SubCommand(0x28, 256);
        byte[] fan34Table = _transport.QueryWmi4SubCommand(0x2A, 256);
        FanTelemetrySnapshot fans = ParseFans(wmi12, wmi13, fan12Table, fan34Table);

        byte[] sub8 = _transport.QueryWmi4SubCommand(0x08, 256);
        int wmi16 = _transport.QueryDsmInteger(16);
        int wmi70 = _transport.QueryDsmInteger(70);
        int wmi82 = _transport.QueryDsmInteger(82);
        int wmi96 = _transport.QueryDsmInteger(96);
        int wmi122 = _transport.QueryDsmInteger(122);
        CapabilitySnapshot caps = ParseCapabilities(sub8, wmi16, wmi70, wmi82, wmi96, wmi122);

        byte[] sub21 = _transport.QueryWmi4SubCommand(0x15, 256);
        MuxStateSnapshot mux = ParseMux(sub21);

        byte[] sub30 = _transport.QueryWmi4SubCommand(0x1E, 48);
        FlexiChargerSnapshot flexi = ParseFlexiCharger(sub30);

        byte[] sub12 = _transport.QueryWmi4SubCommand(0x0C, 256);
        DisplayRefreshSnapshot disp = ParseDisplay(sub12);

        byte[] sub24 = _transport.QueryWmi4SubCommand(0x18, 256);
        byte[] sub9 = _transport.QueryWmi4SubCommand(0x09, 256);
        byte[] wmi17 = _transport.QueryDsmBuffer(17);
        byte[] wmi18 = _transport.QueryDsmBuffer(18);

        CpuTelemetrySnapshot cpu = _cpuReader.Read();
        BatteryStatusSnapshot bat = _batDisplayReader.ReadBattery();

        bool shouldSkipGpu = skipGpuWakeWhenEco &&
            (app.TurnOffNvFlag != 0 || (mux.CurrentMode == 3 && (app.PowerMode is 0 or 4 || !bat.AcOnline)));

        GpuTelemetrySnapshot gpu = shouldSkipGpu
            ? new GpuTelemetrySnapshot { Available = false, Error = "Skipped in Eco/MSHybrid mode to prevent dGPU wake" }
            : _gpuReader.Read();

        return new HardwareSnapshot
        {
            Timestamp = DateTimeOffset.Now,
            TransportName = _transport.TransportName,
            AppSettings = app,
            Fans = fans,
            Capabilities = caps,
            Mux = mux,
            FlexiCharger = flexi,
            Display = disp,
            RawKeyLocksSub24 = sub24,
            RawGpuModeCapsSub9 = sub9,
            RawWmi17 = wmi17,
            RawWmi18 = wmi18,
            Gpu = gpu,
            Cpu = cpu,
            Battery = bat,
        };
    }

    public GpuTelemetrySnapshot ReadGpuOnly() => _gpuReader.Read();

    public IReadOnlyList<Services.GpuProcessInfo> ReadGpuProcesses() => _gpuReader.ReadRunningProcesses();

    public static int RawTachToRpm(int raw)
    {
        // CC40.exe T173::M2734 (RVA 0x628AC): raw == 0 ? 0 : Math.Round((60.0 / (5.565217391304348e-05 * raw)) * 2.0)
        return raw <= 0 ? 0 : (int)Math.Round((60.0 / (TachTickSeconds * raw)) * 2.0);
    }

    private FanTelemetrySnapshot ParseFans(byte[] w12, byte[] w13, byte[] fan12Table, byte[] fan34Table)
    {
        var specs = new[]
        {
            (Name: "CPU (Fan1)", TachHi: 2,  TachLo: 3,  DutyIdx: 16, TempIdx: 18, Table: fan12Table, BaseOff: 0),
            (Name: "GPU (Fan2)", TachHi: 4,  TachLo: 5,  DutyIdx: 19, TempIdx: 21, Table: fan12Table, BaseOff: 128),
            (Name: "Fan3",       TachHi: 6,  TachLo: 7,  DutyIdx: 22, TempIdx: 24, Table: fan34Table, BaseOff: 0),
            (Name: "Fan4",       TachHi: 36, TachLo: 37, DutyIdx: 38, TempIdx: 40, Table: fan34Table, BaseOff: 128),
        };

        var channels = new List<FanChannelReading>(specs.Length);
        foreach (var s in specs)
        {
            int raw = w12.Length > s.TachLo ? ((w12[s.TachHi] << 8) | w12[s.TachLo]) : 0;
            byte duty = w12.Length > s.DutyIdx ? w12[s.DutyIdx] : (byte)0;
            byte temp = w12.Length > s.TempIdx ? w12[s.TempIdx] : (byte)0;

            int minRpm = 0;
            int maxRpm = 0;
            int maxTurboRpm = 0;
            var pts = new List<FanCurvePoint>(10);
            if (s.Table.Length >= s.BaseOff + 112)
            {
                minRpm = (s.Table[s.BaseOff + 8] << 8) | s.Table[s.BaseOff + 9];
                maxRpm = (s.Table[s.BaseOff + 10] << 8) | s.Table[s.BaseOff + 11];
                maxTurboRpm = (s.Table[s.BaseOff + 12] << 8) | s.Table[s.BaseOff + 13];
                for (int i = 0; i < 10; i++)
                {
                    pts.Add(new FanCurvePoint
                    {
                        Index = i,
                        TempC = s.Table[s.BaseOff + 22 + i],
                        DutyPercent = s.Table[s.BaseOff + 32 + i],
                        TargetRpm = (s.Table[s.BaseOff + 42 + 2 * i] << 8) | s.Table[s.BaseOff + 43 + 2 * i],
                    });
                }
            }

            channels.Add(new FanChannelReading
            {
                Name = s.Name,
                RawTachWord = raw,
                Rpm = RawTachToRpm(raw),
                DutyByte = duty,
                DutyPercent = (int)Math.Round(duty / 255.0 * 100.0),
                TemperatureC = temp,
                MinRpm = minRpm,
                MaxRpm = maxRpm,
                MaxTurboRpm = maxTurboRpm,
                FirmwareCurve = pts,
            });
        }

        return new FanTelemetrySnapshot
        {
            RawWmi12 = w12,
            RawWmi13 = w13,
            Channels = channels,
        };
    }

    private static AppSettingsSnapshot ParseAppSettings(byte[] b)
    {
        byte mode = b[0x101];
        string modeName = mode switch
        {
            0 => "Quiet (0)",
            1 => "PowerSaving (1)",
            2 => "Performance (2)",
            3 => "Entertainment (3)",
            4 => "QuietPlus (4)",
            _ => string.Format("Unknown ({0})", mode),
        };

        var kbSlots = new List<KeyboardColorSlot>(4);
        for (int s = 0; s < 4; s++)
        {
            int o = 0x250 + s * 4;
            // Live SH16-71 stores [01, G, B, R] e.g. 01 00 00 C8 for RGB(200,0,0)
            kbSlots.Add(new KeyboardColorSlot(b[o + 3], b[o + 1], b[o + 2], b[o]));
        }

        return new AppSettingsSnapshot
        {
            RawBlob = b,
            ClevoId = (ushort)((b[0] << 8) | b[1]),
            AppVersion = string.Format("{0}.{1}.{2}", b[8], b[9], b[10]),
            PowerMode = mode,
            PowerModeName = modeName,
            TurnOffNvFlag = b[0x105],
            CameraEnabled = b[0x106],
            TouchPadEnabled = b[0x10A],
            LowRefreshSupported = b[0x11B],
            LowRefreshAutoEnabled = b[0x11C],
            CurrentRefreshRateHz = b[0x135],
            FnLockRaw = b[0x124],
            WinKeyFlag = b[0x125],
            WinFnSwapRaw = b[0x126],
            UiStyle = b[0x12D],
            FlexiChargerAppSetting = b[0x12E],
            FlexiChargerAutoEnable = b[0x132],
            KeyboardType = b[0x204],
            KeyboardMode = b[0x220],
            KeyboardBrightness = b[0x223],
            KeyboardSleepSeconds = b[0x227],
            KeyboardColorSlots = kbSlots,
            FanMode = b[0x405],
            FanManualDutyPercent = b[0x407],
            FanTurboEnabled = b[0x408],
            FanSilentEnabled = b[0x409],
            FanAutoOffset = b[0x451] == 1 ? (b[0x452] == 0xFF ? (byte)0 : (byte)(b[0x452] & 0x7F)) : (byte)0,
            FanIqstEnabled = b[0x450],
            PerModeFanModes = new[] { b[0x446], b[0x447], b[0x448], b[0x449] },
            PerModeFanManualDuties = new[] { b[0x44A], b[0x44B], b[0x44C], b[0x44D] },
        };
    }

    private static CapabilitySnapshot ParseCapabilities(byte[] sub8, int w16, int w70, int w82, int w96, int w122)
    {
        // CC40.exe 0x0600001C: Sub-8[17] bit 7 (0x80) clears legacy SupportQuiet (0) and activates QuietPlus (4 -> fw 0) under UIStyle=2.
        bool quietPlus = (sub8[17] & (1 << 7)) != 0;
        bool flag17Quiet = (sub8[17] & 0x01) != 0 && !quietPlus;
        return new CapabilitySnapshot
        {
            RawSub8 = sub8,
            Wmi16 = w16,
            Wmi70 = w70,
            Wmi82 = w82,
            Wmi96 = w96,
            Wmi122 = w122,
            SupportPerformanceMode = (sub8[17] & (1 << 3)) != 0,
            SupportEntertainmentMode = (sub8[17] & (1 << 2)) != 0,
            SupportPowerSavingMode = (sub8[17] & (1 << 1)) != 0 && !quietPlus,
            SupportQuietMode = flag17Quiet,
            SupportQuietPlusMode = quietPlus,
            SupportTurboFan = (sub8[16] & (1 << 4)) != 0,
            SupportSlowFan = (sub8[20] & (1 << 0)) != 0,
            SupportGpuOc = (sub8[20] & (1 << 3)) != 0,
            SupportRpmFanControl = (sub8[20] & (1 << 4)) != 0,
            SupportGpuSwitch = (sub8[18] & (1 << 0)) != 0,
            SupportGc6 = (sub8[15] & (1 << 1)) != 0,
            SupportFlexiChargerAutoEnable = (sub8[21] & (1 << 2)) != 0,
            SupportPdPowerLevel = (sub8[23] & (1 << 1)) != 0,
            SupportKb15ColorBreath = (sub8[24] & (1 << 3)) != 0,
        };
    }

    private static MuxStateSnapshot ParseMux(byte[] sub21)
    {
        byte cur = sub21.Length > 0 ? sub21[0] : (byte)0;
        byte mask = sub21.Length > 1 ? sub21[1] : (byte)0;
        string name = cur switch
        {
            1 => "iGPU Only (1)",
            2 => "Discrete GPU (2)",
            3 => "MSHybrid (3)",
            4 => "Dynamic Display Switch (4)",
            _ => string.Format("Unknown ({0})", cur),
        };

        return new MuxStateSnapshot
        {
            RawSub21 = sub21,
            CurrentMode = cur,
            CurrentModeName = name,
            SupportMask = mask,
            // CC40.exe 0x06000026: bit0=iGPU Only, bit1=MSHybrid, bit2=Discrete, bit3=DDS.
            SupportsIgpuOnly = (mask & 0x01) != 0,
            SupportsMsHybrid = (mask & 0x02) != 0,
            SupportsDiscrete = (mask & 0x04) != 0,
            SupportsDynamicDisplaySwitch = (mask & 0x08) != 0,
        };
    }

    private static FlexiChargerSnapshot ParseFlexiCharger(byte[] sub30)
    {
        var starts = new List<byte>();
        var stops = new List<byte>();
        for (int i = 16; i < 32 && i < sub30.Length; i++)
        {
            if (sub30[i] > 0) starts.Add(sub30[i]);
        }
        for (int i = 32; i < 48 && i < sub30.Length; i++)
        {
            if (sub30[i] > 0) stops.Add(sub30[i]);
        }

        return new FlexiChargerSnapshot
        {
            RawSub30 = sub30,
            Status = sub30.Length > 0 ? sub30[0] : (byte)0,
            StartPercent = sub30.Length > 1 ? sub30[1] : (byte)0,
            StopPercent = sub30.Length > 2 ? sub30[2] : (byte)0,
            SupportedStartThresholds = starts,
            SupportedStopThresholds = stops,
        };
    }

    private DisplayRefreshSnapshot ParseDisplay(byte[] sub12)
    {
        string hwid = string.Empty;
        if (sub12.Length >= 12 && (sub12[10] != 0 || sub12[11] != 0))
        {
            // PNP ID compression verified in CC40 DCHU_T5.Wrap#34/#35
            ushort mfg = (ushort)((sub12[8] << 8) | sub12[9]);
            char c1 = (char)(((mfg >> 10) & 0x1F) + '@');
            char c2 = (char)(((mfg >> 5) & 0x1F) + '@');
            char c3 = (char)((mfg & 0x1F) + '@');
            hwid = string.Format("{0}{1}{2}{3:X2}{4:X2}", c1, c2, c3, sub12[11], sub12[10]);
        }

        var modes = _batDisplayReader.ReadDisplayModes();
        return new DisplayRefreshSnapshot
        {
            RawSub12 = sub12,
            PanelHwid = hwid,
            CurrentWidth = modes.Width,
            CurrentHeight = modes.Height,
            CurrentFrequencyHz = modes.CurrentHz,
            SupportedFrequenciesHz = modes.SupportedHz,
        };
    }
}
