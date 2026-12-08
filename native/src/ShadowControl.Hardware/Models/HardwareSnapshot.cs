namespace ShadowControl.Hardware.Models;

public sealed class FanChannelReading
{
    public string Name { get; init; } = string.Empty;
    public int RawTachWord { get; init; }
    public int Rpm { get; init; }
    public byte DutyByte { get; init; }
    public int DutyPercent { get; init; }
    public byte TemperatureC { get; init; }
    public int MinRpm { get; init; }
    public int MaxRpm { get; init; }
    public int MaxTurboRpm { get; init; }
    public IReadOnlyList<FanCurvePoint> FirmwareCurve { get; init; } = Array.Empty<FanCurvePoint>();
}

public sealed class FanCurvePoint
{
    public int Index { get; init; }
    public byte TempC { get; init; }
    public byte DutyPercent { get; init; }
    public int TargetRpm { get; init; }
}

public sealed class FanTelemetrySnapshot
{
    public byte[] RawWmi12 { get; init; } = Array.Empty<byte>();
    public byte[] RawWmi13 { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<FanChannelReading> Channels { get; init; } = Array.Empty<FanChannelReading>();
}

public sealed class AppSettingsSnapshot
{
    public byte[] RawBlob { get; init; } = Array.Empty<byte>();
    public ushort ClevoId { get; init; }
    public string AppVersion { get; init; } = string.Empty;
    public byte PowerMode { get; init; }
    public string PowerModeName { get; init; } = string.Empty;
    public byte TurnOffNvFlag { get; init; }
    public byte CameraEnabled { get; init; }
    public byte TouchPadEnabled { get; init; }
    public byte LowRefreshSupported { get; init; }
    public byte LowRefreshAutoEnabled { get; init; }
    public byte CurrentRefreshRateHz { get; init; }
    public byte FnLockRaw { get; init; }
    public byte WinKeyFlag { get; init; }
    public byte WinFnSwapRaw { get; init; }
    public byte UiStyle { get; init; }
    public byte FlexiChargerAppSetting { get; init; }
    public byte FlexiChargerAutoEnable { get; init; }
    public byte KeyboardType { get; init; }
    public byte KeyboardMode { get; init; }
    public byte KeyboardBrightness { get; init; }
    public byte KeyboardSleepSeconds { get; init; }
    public IReadOnlyList<KeyboardColorSlot> KeyboardColorSlots { get; init; } = Array.Empty<KeyboardColorSlot>();
    public byte FanMode { get; init; }
    public byte FanManualDutyPercent { get; init; }
    public byte FanTurboEnabled { get; init; }
    public byte FanSilentEnabled { get; init; }
    public byte FanAutoOffset { get; init; }
    public byte FanIqstEnabled { get; init; }
    public byte[] PerModeFanModes { get; init; } = Array.Empty<byte>();
    public byte[] PerModeFanManualDuties { get; init; } = Array.Empty<byte>();
}

public sealed class CapabilitySnapshot
{
    public byte[] RawSub8 { get; init; } = Array.Empty<byte>();
    public int Wmi16 { get; init; }
    public int Wmi70 { get; init; }
    public int Wmi82 { get; init; }
    public int Wmi96 { get; init; }
    public int Wmi122 { get; init; }

    public bool SupportPerformanceMode { get; init; }
    public bool SupportEntertainmentMode { get; init; }
    public bool SupportPowerSavingMode { get; init; }
    public bool SupportQuietMode { get; init; }
    public bool SupportQuietPlusMode { get; init; }
    public bool SupportTurboFan { get; init; }
    public bool SupportSlowFan { get; init; }
    public bool SupportRpmFanControl { get; init; }
    public bool SupportCustomFan => (Wmi122 & (1 << 4)) != 0;
    public bool SupportFanOffset => (Wmi96 & (1 << 10)) == 0;
    public bool SupportGpuSwitch { get; init; }
    public bool SupportGc6 { get; init; }
    public bool SupportGpuOc { get; init; }
    public bool SupportCpuOc => (Wmi16 & (1 << 6)) != 0;
    public bool SupportPdPowerLevel { get; init; }
    public bool SupportFlexiChargerAutoEnable { get; init; }
    public bool SupportKb15ColorBreath { get; init; }
    public bool SupportDtt => (Wmi96 & (1 << 12)) != 0;
}

public sealed class MuxStateSnapshot
{
    public byte[] RawSub21 { get; init; } = Array.Empty<byte>();
    public byte CurrentMode { get; init; }
    public string CurrentModeName { get; init; } = string.Empty;
    public byte SupportMask { get; init; }
    public bool SupportsMsHybrid { get; init; }
    public bool SupportsDiscrete { get; init; }
    public bool SupportsDynamicDisplaySwitch { get; init; }
    public bool SupportsIgpuOnly { get; init; }
}

public sealed class FlexiChargerSnapshot
{
    public byte[] RawSub30 { get; init; } = Array.Empty<byte>();
    public byte Status { get; init; }
    public byte StartPercent { get; init; }
    public byte StopPercent { get; init; }
    public IReadOnlyList<byte> SupportedStartThresholds { get; init; } = Array.Empty<byte>();
    public IReadOnlyList<byte> SupportedStopThresholds { get; init; } = Array.Empty<byte>();
}

public sealed class DisplayRefreshSnapshot
{
    public byte[] RawSub12 { get; init; } = Array.Empty<byte>();
    public string PanelHwid { get; init; } = string.Empty;
    public int CurrentWidth { get; init; }
    public int CurrentHeight { get; init; }
    public int CurrentFrequencyHz { get; init; }
    public IReadOnlyList<int> SupportedFrequenciesHz { get; init; } = Array.Empty<int>();
}

public sealed class GpuTelemetrySnapshot
{
    public bool Available { get; init; }
    public string? Error { get; init; }
    public string Name { get; init; } = string.Empty;
    public int TemperatureC { get; init; }
    public double PowerDrawWatts { get; init; }
    public double? PowerLimitWatts { get; init; }
    public double? EnforcedPowerLimitWatts { get; init; }
    public double? DefaultPowerLimitWatts { get; init; }
    public double? MinPowerLimitWatts { get; init; }
    public double? MaxPowerLimitWatts { get; init; }
    public int GraphicsClockMhz { get; init; }
    public int MaxGraphicsClockMhz { get; init; }
    public int MemoryClockMhz { get; init; }
    public int UtilizationGpuPercent { get; init; }
    public int UtilizationMemoryPercent { get; init; }
}

public sealed class CpuTelemetrySnapshot
{
    public bool Available { get; init; }
    public string? Error { get; init; }
    public double? UtilizationPercent { get; init; }
    public double? ProcessorTimePercent { get; init; }
    public double? BaseClockMhz { get; init; }
    public double? PerformancePercent { get; init; }
    public double? EstimatedClockMhz { get; init; }
}

public sealed record KeyboardColorSlot(byte R, byte G, byte B, byte Raw0);

public sealed class BatteryStatusSnapshot
{
    public bool AcOnline { get; init; }
    public bool BatteryPresent { get; init; }
    public bool Charging { get; init; }
    public bool Discharging { get; init; }
    public int ChargePercent { get; init; }
    public uint MaxCapacityMwh { get; init; }
    public uint RemainingCapacityMwh { get; init; }
    public int RateMw { get; init; }
}

public sealed class HardwareSnapshot
{
    public DateTimeOffset Timestamp { get; init; }
    public string TransportName { get; init; } = string.Empty;
    public AppSettingsSnapshot AppSettings { get; init; } = new();
    public FanTelemetrySnapshot Fans { get; init; } = new();
    public CapabilitySnapshot Capabilities { get; init; } = new();
    public MuxStateSnapshot Mux { get; init; } = new();
    public FlexiChargerSnapshot FlexiCharger { get; init; } = new();
    public DisplayRefreshSnapshot Display { get; init; } = new();
    public byte[] RawKeyLocksSub24 { get; init; } = Array.Empty<byte>();
    public byte[] RawGpuModeCapsSub9 { get; init; } = Array.Empty<byte>();
    public byte[] RawWmi17 { get; init; } = Array.Empty<byte>();
    public byte[] RawWmi18 { get; init; } = Array.Empty<byte>();
    public GpuTelemetrySnapshot Gpu { get; init; } = new();
    public CpuTelemetrySnapshot Cpu { get; init; } = new();
    public BatteryStatusSnapshot Battery { get; init; } = new();
}
