using System.Diagnostics;
using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Readers;
using ShadowControl.Hardware.Writers;

namespace ShadowControl.Hardware.Services;

public sealed record CommandResult(bool Ok, string Message, string? Code = null);

public sealed record GpuProcessInfo(uint Pid, string Name, double VramMb);

public sealed record SystemAudioDisplayState(
    int BrightnessPercent,
    int VolumePercent,
    bool Muted,
    int BlueLightLevel,
    bool CapsLock,
    bool NumLock,
    bool ScrollLock);

/// <summary>
/// Thread-safe, capability-gated hardware control service implementing BRIDGE_SPEC.md section 2.
/// Supports DryRun = true for zero-side-effect validation and --self-test verification.
/// </summary>
public sealed class HardwareControlService : IDisposable
{
    private readonly object _sync = new();
    private readonly AcpiBridgeClient _readClient;
    private readonly DchuReadService _readService;
    private readonly AcpiBridgeWriteTransport _writeTransport;
    private readonly SystemPeripheralController _peripherals;
    private readonly List<string> _auditLog = new();
    private bool _disposed;

    public bool DryRun { get; set; }

    public HardwareControlService()
    {
        _readClient = new AcpiBridgeClient();
        _readService = new DchuReadService(_readClient);
        _writeTransport = new AcpiBridgeWriteTransport();
        _peripherals = new SystemPeripheralController();
    }

    public IReadOnlyList<string> GetAuditLog()
    {
        lock (_sync)
        {
            return _auditLog.ToArray();
        }
    }

    public AppSettingsSnapshot ReadAppSettingsQuick()
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            return _readService.ReadAppSettingsOnly();
        }
    }

    public HardwareSnapshot ReadFullSnapshot(bool skipGpuWakeWhenEco = false)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            return _readService.CaptureFullSnapshotWithEcoGuard(skipGpuWakeWhenEco);
        }
    }

    public IReadOnlyList<GpuProcessInfo> GetGpuRunningProcesses()
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            return _readService.ReadGpuProcesses();
        }
    }

    public SystemAudioDisplayState ReadAudioDisplayState()
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            return _peripherals.ReadAudioDisplayState();
        }
    }

    // =========================================================================
    // 1. Power Mode
    // =========================================================================

    public CommandResult SetPowerMode(string mode)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            string norm = (mode ?? string.Empty).Trim().ToLowerInvariant();
            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            CapabilitySnapshot caps = snap.Capabilities;

            byte appMode;
            byte fwPayload;
            string successMsg;
            byte aspmVal = 0;

            switch (norm)
            {
                case "performance":
                    if (!caps.SupportPerformanceMode)
                    {
                        return Reject("当前机型固件未开放性能模式。", "UNSUPPORTED_MODE");
                    }
                    appMode = 2;
                    fwPayload = 2;
                    // SupportCpuOc is strictly false on SH16-71 (WMI 16 bit 6 == 0); never OR 0x80 and never touch 0x120.
                    if (snap.AppSettings.FanTurboEnabled == 1)
                    {
                        fwPayload |= 0x40;
                    }
                    successMsg = "已切换至性能模式 (105 W)";
                    break;

                case "entertainment":
                    if (!caps.SupportEntertainmentMode)
                    {
                        return Reject("当前机型固件未开放娱乐模式。", "UNSUPPORTED_MODE");
                    }
                    appMode = 3;
                    fwPayload = 3;
                    successMsg = "已切换至娱乐模式 (70 W)";
                    break;

                case "quiet":
                case "quietplus":
                    if (caps.SupportQuietPlusMode)
                    {
                        // CC40 0x0600001C: Sub-8[17] bit 7 == 1 enables QuietPlus (AppSettings[0x101]=4 -> fw payload 0).
                        appMode = 4;
                        fwPayload = 0;
                    }
                    else if (caps.SupportQuietMode)
                    {
                        appMode = 0;
                        fwPayload = 0;
                    }
                    else
                    {
                        return Reject("当前机型固件未开放安静模式。", "UNSUPPORTED_MODE");
                    }
                    aspmVal = 1;
                    successMsg = "已切换至安静模式";
                    break;

                default:
                    return Reject(string.Format("不支持的电源模式 '{0}'（仅允许 performance / entertainment / quiet）。", mode), "UNSUPPORTED_MODE");
            }

            if (DryRun)
            {
                return DryRunSuccess(successMsg,
                    string.Format("SetPowerMode({0}): AppSettings[0x101]=0x{1:X2}, DSM121(sub=0x19, val=0x{2:X2}), DSM79(val={3})",
                        norm, appMode, fwPayload, aspmVal));
            }

            _writeTransport.WriteAppSettings(0x101, new[] { appMode });
            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { fwPayload, 0, 0, 0x19 });
            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdAspm, new byte[] { aspmVal, 0, 0, 0 });
            LogLive(string.Format("SetPowerMode({0}) -> App[0x101]={1}, DSM121=0x{2:X2}", norm, appMode, fwPayload));
            return new CommandResult(true, successMsg);
        }
    }

    // =========================================================================
    // 2. Fan Strategy & 10-Point Custom Curves
    // =========================================================================

    public CommandResult SetFanStrategy(string powerMode, string subMode, bool silent, int autoOffset)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (!TryNormalizeFanModeTarget(powerMode, out byte targetPowerMode, out int perModeFanOffset))
            {
                return Reject(string.Format("无效的电源模式 '{0}'。", powerMode), "INVALID_MODE");
            }

            if (autoOffset < 0 || autoOffset > 100)
            {
                return Reject(string.Format("自动增量 {0}% 超出合法范围 [0..100]。", autoOffset), "INVALID_AUTO_OFFSET");
            }

            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            CapabilitySnapshot caps = snap.Capabilities;

            if (autoOffset > 0 && !caps.SupportFanOffset)
            {
                return Reject("当前固件未开放自动风扇增量 (FanOffset)。", "UNSUPPORTED_FAN_OFFSET");
            }

            string sub = (subMode ?? string.Empty).Trim().ToLowerInvariant();
            byte fanModeByte;
            bool enableTurbo = false;
            bool enableIqst = false;

            switch (sub)
            {
                case "auto":
                    fanModeByte = 0;
                    break;
                case "max":
                    fanModeByte = 1;
                    silent = false;
                    break;
                case "custom":
                    if (!caps.SupportCustomFan)
                    {
                        return Reject("当前固件未开放自定义风扇曲线。", "UNSUPPORTED_FAN_SUBMODE");
                    }
                    fanModeByte = 6;
                    silent = false;
                    break;
                case "turbo":
                    if (targetPowerMode != 2 || !caps.SupportTurboFan)
                    {
                        return Reject("Turbo 风扇仅在性能模式且硬件支持时可用。", "UNSUPPORTED_FAN_SUBMODE");
                    }
                    fanModeByte = 0;
                    enableTurbo = true;
                    silent = false;
                    break;
                case "iqst":
                    bool supportsIqst = caps.RawSub8.Length > 21 && (caps.RawSub8[21] & 0x02) != 0;
                    if (targetPowerMode != 3 || !supportsIqst)
                    {
                        return Reject("IQST 智能静音仅在娱乐模式且硬件支持时可用。", "UNSUPPORTED_FAN_SUBMODE");
                    }
                    fanModeByte = 0;
                    enableIqst = true;
                    break;
                default:
                    return Reject(string.Format("不支持的风扇子模式 '{0}'。", subMode), "INVALID_FAN_SUBMODE");
            }

            if (silent && (targetPowerMode == 2 || !caps.SupportSlowFan))
            {
                return Reject("当前模式或固件不支持寂静低噪风扇子开关。", "UNSUPPORTED_SLOW_FAN");
            }

            bool applyLiveToCurrentMode = snap.AppSettings.PowerMode == targetPowerMode ||
                (targetPowerMode == 4 && snap.AppSettings.PowerMode == 0);
            byte silentByte = (silent && sub == "auto") ? (byte)1 : (byte)0;
            byte offsetSignPayload = autoOffset == 0 ? (byte)0xFF : (byte)(autoOffset & 0x7F);
            byte activeFanCmdVal = silentByte == 1 ? (byte)8 : fanModeByte;

            string msg = string.Format("已更新 {0} 档风扇策略 ({1})", powerMode, sub);
            if (DryRun)
            {
                return DryRunSuccess(msg,
                    string.Format("SetFanStrategy({0}, {1}, silent={2}, offset={3}): App[0x{4:X3}]={5}, App[0x450]={6}, App[0x451..455]=[1,0x{7:X2},0,0,0], Live={8}, DSM121(sub1={9}, turbo={10}, iqst={11}, offset=0x{7:X2})",
                        powerMode, sub, silent, autoOffset, perModeFanOffset, fanModeByte,
                        enableIqst ? 1 : 0, offsetSignPayload, applyLiveToCurrentMode,
                        activeFanCmdVal, enableTurbo, enableIqst));
            }

            _writeTransport.WriteAppSettings(perModeFanOffset, new[] { fanModeByte });
            if (applyLiveToCurrentMode)
            {
                if (targetPowerMode == 2)
                {
                    byte turboFlag = enableTurbo ? (byte)1 : (byte)0;
                    _writeTransport.WriteAppSettings(0x408, new[] { turboFlag });
                    byte powerPayload = (byte)(2 | (turboFlag << 6));
                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { powerPayload, 0, 0, 0x19 });
                }

                _writeTransport.WriteAppSettings(0x409, new[] { silentByte });
                _writeTransport.WriteAppSettings(0x405, new[] { fanModeByte });

                if (enableIqst)
                {
                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { 1, 0, 0, 0x29 });
                    _writeTransport.WriteAppSettings(0x450, new byte[] { 1 });
                }
                else
                {
                    _writeTransport.WriteAppSettings(0x450, new byte[] { 0 });
                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { activeFanCmdVal, 0, 0, 0x01 });
                }

                if (sub == "auto")
                {
                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { offsetSignPayload, 0, 0, 0x28 });
                    _writeTransport.WriteAppSettings(0x451, new byte[] { 1, offsetSignPayload, 0, 0, 0 });
                }
            }

            LogLive(string.Format("SetFanStrategy({0}, {1}, silent={2}, offset={3})", powerMode, sub, silent, autoOffset));
            return new CommandResult(true, msg);
        }
    }

    public CommandResult ApplyCustomFanCurve(string powerMode, byte[] cpuDuties10, byte[] gpuDuties10)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (!TryNormalizeFanModeTarget(powerMode, out byte targetPowerMode, out int perModeFanOffset))
            {
                return Reject(string.Format("无效的电源模式 '{0}'。", powerMode), "INVALID_MODE");
            }

            if (!FanProfileXmlSerializer.TryValidateCurve10(cpuDuties10, "CPU", out string cpuErr))
            {
                return Reject(cpuErr, "INVALID_FAN_CURVE");
            }
            if (!FanProfileXmlSerializer.TryValidateCurve10(gpuDuties10, "GPU", out string gpuErr))
            {
                return Reject(gpuErr, "INVALID_FAN_CURVE");
            }

            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            if (!snap.Capabilities.SupportCustomFan || !snap.Capabilities.SupportRpmFanControl)
            {
                return Reject("当前固件未开放 10 点自定义风扇曲线控制。", "UNSUPPORTED_CUSTOM_FAN");
            }

            // Read live Sub-0x28 Fan1/Fan2 112-byte tables to preserve header, MinRPM, MaxRPM, and factory temps.
            // Never construct or emit Sub-0x2B (Fan3/Fan4 are physically absent on SH16-71).
            byte[] currentTable256 = _readClient.QueryWmi4SubCommand(0x28, 256);
            byte[] writeBuf = new byte[256];
            writeBuf[0] = 0x29;
            Buffer.BlockCopy(currentTable256, 0, writeBuf, 16, 112);
            Buffer.BlockCopy(currentTable256, 128, writeBuf, 128, 112);

            PatchCurveBlock(writeBuf, baseOffset: 16, cpuDuties10);
            PatchCurveBlock(writeBuf, baseOffset: 128, gpuDuties10);

            bool isCurrentMode = snap.AppSettings.PowerMode == targetPowerMode ||
                (targetPowerMode == 4 && snap.AppSettings.PowerMode == 0);

            if (DryRun)
            {
                return DryRunSuccess("自定义风扇曲线已校验通过并就绪。",
                    string.Format("ApplyCustomFanCurve({0}): WMI4 Sub-0x29 (256B), CPU=[{1}], GPU=[{2}]",
                        powerMode, string.Join(",", cpuDuties10), string.Join(",", gpuDuties10)));
            }

            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdWmi4, writeBuf);
            _writeTransport.WriteAppSettings(perModeFanOffset, new byte[] { 6 });
            if (isCurrentMode)
            {
                _writeTransport.WriteAppSettings(0x405, new byte[] { 6 });
                _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { 6, 0, 0, 0x01 });
            }

            string xmlNote = string.Empty;
            try
            {
                FanProfileXmlSerializer.SyncSingleModeToDisk(powerMode, cpuDuties10, gpuDuties10);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                xmlNote = string.Format("（已下发至 EC，但 {0} 写入受权限限制：{1}）", FanProfileXmlSerializer.DefaultXmlPath, ex.Message);
            }

            LogLive(string.Format("ApplyCustomFanCurve({0}) via Sub-0x29", powerMode));
            return new CommandResult(true, "自定义风扇曲线已应用" + xmlNote);
        }
    }

    public CommandResult ResetFanToAuto(bool allModes)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);

            if (DryRun)
            {
                return DryRunSuccess(allModes ? "已恢复全部模式风扇为默认自动。" : "已恢复当前模式风扇为自动。",
                    string.Format("ResetFanToAuto(allModes={0}): App[0x405]=0, App[0x450]=0, App[0x451..455]=[1,FF,0,0,0], DSM121(sub=1, val=0)", allModes));
            }

            _writeTransport.WriteAppSettings(0x405, new byte[] { 0 });
            _writeTransport.WriteAppSettings(0x407, new byte[] { 0 });
            _writeTransport.WriteAppSettings(0x409, new byte[] { 0 });
            _writeTransport.WriteAppSettings(0x450, new byte[] { 0 });
            _writeTransport.WriteAppSettings(0x451, new byte[] { 1, 0xFF, 0, 0, 0 });

            if (snap.AppSettings.PowerMode == 2 || allModes)
            {
                _writeTransport.WriteAppSettings(0x408, new byte[] { 0 });
                if (snap.AppSettings.PowerMode == 2)
                {
                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { 2, 0, 0, 0x19 });
                }
            }

            if (allModes)
            {
                _writeTransport.WriteAppSettings(0x446, new byte[8]); // resets 0x446..0x44D
                try
                {
                    var defaults = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>
                    {
                        ["quiet"] = ((byte[])FanProfileXmlSerializer.DefaultDuties.Clone(), (byte[])FanProfileXmlSerializer.DefaultDuties.Clone()),
                        ["performance"] = ((byte[])FanProfileXmlSerializer.DefaultDuties.Clone(), (byte[])FanProfileXmlSerializer.DefaultDuties.Clone()),
                        ["entertainment"] = ((byte[])FanProfileXmlSerializer.DefaultDuties.Clone(), (byte[])FanProfileXmlSerializer.DefaultDuties.Clone()),
                    };
                    string xml = FanProfileXmlSerializer.ExportXml(defaults);
                    string? dir = Path.GetDirectoryName(FanProfileXmlSerializer.DefaultXmlPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(FanProfileXmlSerializer.DefaultXmlPath, xml);
                }
                catch
                {
                    // Non-fatal if C:\ComboKey requires elevation
                }
            }
            else if (TryNormalizeFanModeTarget(snap.AppSettings.PowerMode.ToString(), out _, out int perModeOff))
            {
                _writeTransport.WriteAppSettings(perModeOff, new byte[] { 0 });
            }

            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { 0, 0, 0, 0x01 });
            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { 0xFF, 0, 0, 0x28 });
            LogLive(string.Format("ResetFanToAuto(allModes={0})", allModes));
            return new CommandResult(true, allModes ? "已恢复全部模式风扇为默认自动。" : "已恢复当前模式风扇为自动。");
        }
    }

    public string ExportFanProfileXml(IDictionary<string, (byte[] Cpu, byte[] Gpu)> curves)
    {
        return FanProfileXmlSerializer.ExportXml(curves);
    }

    public IDictionary<string, (byte[] Cpu, byte[] Gpu)> ImportFanProfileXml(string xmlContent)
    {
        return FanProfileXmlSerializer.ImportXml(xmlContent);
    }

    // =========================================================================
    // 3. Battery FlexiCharger
    // =========================================================================

    public CommandResult SetFlexiCharger(string mode, byte startPercent, byte stopPercent)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            FlexiChargerSnapshot fc = snap.FlexiCharger;

            // Mandatory gate per WRITE_COMMANDS.md section 4: check WMI 4 Sub-0x1E non-empty lists (never WMI 16 bit 9 / WMI 82 bit 27).
            if (fc.SupportedStartThresholds.Count == 0 || fc.SupportedStopThresholds.Count == 0)
            {
                return Reject("当前固件未返回有效的 FlexiCharger 起停充阈值支持列表。", "UNSUPPORTED_FLEXICHARGER");
            }

            byte status;
            byte targetStart;
            byte targetStop;
            string norm = (mode ?? string.Empty).Trim().ToLowerInvariant();
            string successMsg;

            switch (norm)
            {
                case "max":
                    status = 0;
                    targetStart = fc.SupportedStartThresholds.Contains((byte)80) ? (byte)80 : fc.SupportedStartThresholds[0];
                    targetStop = fc.SupportedStopThresholds.Contains((byte)100) ? (byte)100 : fc.SupportedStopThresholds[^1];
                    successMsg = "已设为最大续航模式（允许充至 100%）";
                    break;

                case "recommended":
                    status = 1;
                    targetStart = 70;
                    targetStop = 80;
                    successMsg = "已启用推荐电池保护 (70%–80%)";
                    break;

                case "custom":
                    status = 1;
                    targetStart = startPercent;
                    targetStop = stopPercent;
                    successMsg = string.Format("已应用自定义充电阈值 ({0}%–{1}%)", targetStart, targetStop);
                    break;

                default:
                    return Reject(string.Format("不支持的电池保护模式 '{0}'。", mode), "INVALID_FLEXICHARGER_MODE");
            }

            if (targetStart >= targetStop)
            {
                return Reject(string.Format("起充阈值 ({0}%) 必须严格小于停充阈值 ({1}%)。", targetStart, targetStop), "INVALID_FLEXICHARGER_THRESHOLDS");
            }

            if (!fc.SupportedStartThresholds.Contains(targetStart))
            {
                return Reject(
                    string.Format("起充阈值 {0}% 不在固件允许集合 [{1}] 内。", targetStart, string.Join(",", fc.SupportedStartThresholds)),
                    "INVALID_FLEXICHARGER_THRESHOLDS");
            }

            if (!fc.SupportedStopThresholds.Contains(targetStop))
            {
                return Reject(
                    string.Format("停充阈值 {0}% 不在固件允许集合 [{1}] 内。", targetStop, string.Join(",", fc.SupportedStopThresholds)),
                    "INVALID_FLEXICHARGER_THRESHOLDS");
            }

            if (DryRun)
            {
                return DryRunSuccess(successMsg,
                    string.Format("SetFlexiCharger({0}): WMI4 Sub-0x1F=[0x1F, {1}, {2}, {3}], App[0x12E]={1}",
                        norm, status, targetStart, targetStop));
            }

            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdWmi4, new byte[] { 0x1F, status, targetStart, targetStop });
            _writeTransport.WriteAppSettings(0x12E, new[] { status });
            LogLive(string.Format("SetFlexiCharger({0}, start={1}, stop={2})", norm, targetStart, targetStop));
            return new CommandResult(true, successMsg);
        }
    }

    // =========================================================================
    // 4. GPU / MUX / Display / Clock Offset
    // =========================================================================

    public CommandResult SetMuxMode(string target)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            if (!snap.Capabilities.SupportGpuSwitch)
            {
                return Reject("当前机型固件不支持显卡输出模式切换 (MUX)。", "UNSUPPORTED_MUX");
            }

            string norm = (target ?? string.Empty).Trim().ToLowerInvariant();
            byte modeByte;
            string successMsg;

            switch (norm)
            {
                case "mshybrid":
                    if (!snap.Mux.SupportsMsHybrid)
                    {
                        return Reject("当前固件不支持 MSHybrid 混合模式。", "UNSUPPORTED_MUX_MODE");
                    }
                    modeByte = 3;
                    successMsg = "已写入 MSHybrid 混合模式标志，请手动重启电脑生效。";
                    break;

                case "discrete":
                    if (!snap.Mux.SupportsDiscrete)
                    {
                        return Reject("当前固件不支持独显直连模式。", "UNSUPPORTED_MUX_MODE");
                    }
                    if (snap.AppSettings.TurnOffNvFlag != 0)
                    {
                        return Reject("独显当前处于休眠禁用态，请先恢复独显后再切换为独显直连。", "DGPU_DISABLED");
                    }
                    modeByte = 2;
                    successMsg = "已写入独显直连模式标志，请手动重启电脑生效。";
                    break;

                default:
                    return Reject(string.Format("不支持的 MUX 模式 '{0}'（仅允许 mshybrid / discrete）。", target), "INVALID_MUX_MODE");
            }

            if (DryRun)
            {
                return DryRunSuccess(successMsg, string.Format("SetMuxMode({0}): WMI4 Sub-0x16=[0x16, {1}]", norm, modeByte));
            }

            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdWmi4, new byte[] { 0x16, modeByte });
            LogLive(string.Format("SetMuxMode({0}) -> WMI4[0x16]={1}", norm, modeByte));
            return new CommandResult(true, successMsg);
        }
    }

    public CommandResult SetPanelRefreshRate(int hz)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            if (!snap.Display.SupportedFrequenciesHz.Contains(hz))
            {
                return Reject(
                    string.Format("内建面板不支持 {0} Hz（支持集合：[{1}] Hz）。", hz, string.Join(",", snap.Display.SupportedFrequenciesHz)),
                    "UNSUPPORTED_REFRESH_RATE");
            }

            if (DryRun)
            {
                return DryRunSuccess(string.Format("已切换刷新率至 {0} Hz。", hz),
                    string.Format("SetPanelRefreshRate({0}): ChangeDisplaySettingsExW({0}Hz), App[0x135]={0}", hz));
            }

            if (!_peripherals.TrySetPanelRefreshRate(hz, out string detail))
            {
                return new CommandResult(false, detail, "DISPLAY_SETTINGS_FAILED");
            }

            _writeTransport.WriteAppSettings(0x135, new[] { (byte)Math.Clamp(hz, 0, 255) });
            LogLive(string.Format("SetPanelRefreshRate({0})", hz));
            return new CommandResult(true, detail);
        }
    }

    public CommandResult KillGpuProcess(uint pid)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (pid > 0)
            {
                if (pid <= 4 || pid == (uint)Environment.ProcessId)
                {
                    return Reject("系统核心进程与自身进程受保护，禁止结束。", "PROTECTED_PROCESS");
                }

                Process proc;
                try
                {
                    proc = Process.GetProcessById((int)pid);
                }
                catch
                {
                    return Reject(string.Format("进程 PID {0} 已不存在。", pid), "PROCESS_NOT_FOUND");
                }

                using (proc)
                {
                    if (SystemPeripheralController.IsProtectedProcess(pid, proc.ProcessName))
                    {
                        return Reject(string.Format("系统关键进程 '{0}' 受保护，禁止结束。", proc.ProcessName), "PROTECTED_PROCESS");
                    }

                    string msg = string.Format("已结束占卡进程 {0} (PID {1})。", proc.ProcessName, pid);
                    if (DryRun)
                    {
                        return DryRunSuccess(msg, string.Format("KillGpuProcess({0}, {1})", pid, proc.ProcessName));
                    }

                    try
                    {
                        proc.Kill(entireProcessTree: false);
                        LogLive(msg);
                        return new CommandResult(true, msg);
                    }
                    catch (Exception ex)
                    {
                        return new CommandResult(false, string.Format("结束进程失败：{0}", ex.Message), "KILL_PROCESS_FAILED");
                    }
                }
            }

            IReadOnlyList<GpuProcessInfo> procs = _readService.ReadGpuProcesses();
            var targets = procs.Where(p => !SystemPeripheralController.IsProtectedProcess(p.Pid, p.Name)).ToList();
            if (targets.Count == 0)
            {
                return new CommandResult(true, "当前无可清理的非系统占卡进程。");
            }

            if (DryRun)
            {
                return DryRunSuccess(string.Format("已识别 {0} 个可清理非系统占卡进程。", targets.Count),
                    string.Format("KillGpuProcess(0): targets=[{0}]", string.Join(",", targets.Select(t => t.Name + ":" + t.Pid))));
            }

            int killed = 0;
            foreach (GpuProcessInfo t in targets)
            {
                try
                {
                    using Process p = Process.GetProcessById((int)t.Pid);
                    if (!SystemPeripheralController.IsProtectedProcess(t.Pid, p.ProcessName))
                    {
                        p.Kill(entireProcessTree: false);
                        killed++;
                    }
                }
                catch
                {
                    // Process already exited or insufficient privileges
                }
            }

            string batchMsg = string.Format("已清理 {0}/{1} 个非系统占卡进程。", killed, targets.Count);
            LogLive(batchMsg);
            return new CommandResult(true, batchMsg);
        }
    }

    public CommandResult SetGpuEcoDisabled(bool disable)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (!disable)
            {
                return RecoverDiscreteGpu();
            }

            HardwareSnapshot snap = _readService.CaptureFullSnapshot(includeCpuPdh: false, includeGpuNvml: false, includeOsBattery: false);
            if (snap.Mux.CurrentMode != 3)
            {
                return Reject("仅在 MSHybrid 混合模式下才允许关闭独显；当前为独显直连，关闭独显会导致黑屏。", "MUX_NOT_MSHYBRID");
            }

            if (_peripherals.HasExternalDisplayOnDiscreteGpu())
            {
                return Reject("检测到外接显示器正在使用独显输出，禁止禁用独显。", "EXTERNAL_DISPLAY_ON_DGPU");
            }

            if (!SystemPeripheralController.IsAdministrator())
            {
                return Reject("禁用独显设备节点需要以管理员身份运行 ShadowControl。", "ADMIN_REQUIRED");
            }

            if (DryRun)
            {
                return DryRunSuccess("已在 MSHybrid 校验通过并准备禁用独显设备节点。",
                    "SetGpuEcoDisabled(true): CM_Disable_DevNode(PCI\\VEN_10DE), App[0x105]=1");
            }

            CommandResult res = _peripherals.SetDiscreteGpuDevNodeState(enable: false);
            if (!res.Ok)
            {
                return res;
            }

            _writeTransport.WriteAppSettings(0x105, new byte[] { 1 });
            LogLive("SetGpuEcoDisabled(true)");
            return res;
        }
    }

    public CommandResult RecoverDiscreteGpu()
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (!SystemPeripheralController.IsAdministrator())
            {
                return Reject("恢复独显设备节点需要以管理员身份运行 ShadowControl。", "ADMIN_REQUIRED");
            }

            if (DryRun)
            {
                return DryRunSuccess("已准备好恢复启用独显设备节点。",
                    "RecoverDiscreteGpu(): CM_Enable_DevNode(PCI\\VEN_10DE), App[0x105]=0");
            }

            CommandResult res = _peripherals.SetDiscreteGpuDevNodeState(enable: true);
            if (!res.Ok)
            {
                return res;
            }

            _writeTransport.WriteAppSettings(0x105, new byte[] { 0 });
            LogLive("RecoverDiscreteGpu()");
            return res;
        }
    }

    public CommandResult SetGpuClockOffset(int coreMhz, int memMhz)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (coreMhz < -150 || coreMhz > 150)
            {
                return Reject(string.Format("核心频率偏移 {0} MHz 超出安全限幅 [-150, +150] MHz。", coreMhz), "CLOCK_OFFSET_OUT_OF_RANGE");
            }

            if (memMhz < -200 || memMhz > 300)
            {
                return Reject(string.Format("显存频率偏移 {0} MHz 超出安全限幅 [-200, +300] MHz。", memMhz), "CLOCK_OFFSET_OUT_OF_RANGE");
            }

            if (DryRun)
            {
                return DryRunSuccess(
                    string.Format("已校验频偏参数：核心 {0:+#;-#;0} MHz，显存 {1:+#;-#;0} MHz。", coreMhz, memMhz),
                    string.Format("SetGpuClockOffset(core={0}, mem={1}): NvAPI_GPU_SetPstates20(0x0F4DAE6B)", coreMhz, memMhz));
            }

            CommandResult res = _peripherals.SetGpuClockOffsetViaNvApi(coreMhz, memMhz);
            if (res.Ok)
            {
                LogLive(string.Format("SetGpuClockOffset(core={0}, mem={1})", coreMhz, memMhz));
            }
            return res;
        }
    }

    // =========================================================================
    // 5. Keyboard Single-Zone Backlight
    // =========================================================================

    public CommandResult SetKeyboardBacklight(byte r, byte g, byte b, int brightness0To4, int sleepSeconds, bool sleepEnabled, bool bootOverride)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (brightness0To4 < 0 || brightness0To4 > 4)
            {
                return Reject(string.Format("背光亮度档位 {0} 超出 [0..4] 范围。", brightness0To4), "INVALID_KB_BRIGHTNESS");
            }

            byte[] brightnessMap = { 0, 47, 95, 143, 191 };
            uint brightnessCmd = 0xF4000000u | brightnessMap[brightness0To4];
            byte ecR = (byte)(r / 2);
            byte ecG = (byte)(g / 2);
            byte ecB = (byte)(b / 2);
            byte effectiveSleep = (byte)(sleepEnabled ? Math.Clamp(sleepSeconds, 1, 255) : 0);
            byte bootByte = bootOverride ? (byte)1 : (byte)0;

            string msg = string.Format("已设置键盘背光 RGB({0},{1},{2}) 亮度 {3} 级", r, g, b, brightness0To4);
            if (DryRun)
            {
                return DryRunSuccess(msg,
                    string.Format("SetKeyboardBacklight: DSM103(bright=0x{0:X8}, 7bit=({1},{2},{3})), Sub-0x3F={4}, Sleep={5}s",
                        brightnessCmd, ecR, ecG, ecB, bootByte, effectiveSleep));
            }

            // Mirror across single-zone slots 0xF0..0xF3 matching KBLED.dll KeyboardType=6.
            byte[] zoneSubcmds = { 0xF0, 0xF1, 0xF2, 0xF3 };
            foreach (byte subcmd in zoneSubcmds)
            {
                uint colorCmd = ((uint)subcmd << 24) | ((uint)ecB << 16) | ((uint)ecR << 8) | ecG;
                _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdKeyboardLed, BitConverter.GetBytes(colorCmd));
            }

            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdKeyboardLed, BitConverter.GetBytes(brightnessCmd));
            _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdWmi4, new byte[] { 0x3F, bootByte });

            // Sync AppSettings Page 2: [0x220]=mode(1), [0x223]=brightness, [0x227]=sleep, [0x250..0x25F]=4 slots [01, G, B, R].
            _writeTransport.WriteAppSettings(0x220, new byte[] { 1 });
            _writeTransport.WriteAppSettings(0x223, new[] { (byte)brightness0To4 });
            _writeTransport.WriteAppSettings(0x227, new[] { effectiveSleep });
            var slotBlob = new byte[16];
            for (int i = 0; i < 4; i++)
            {
                int o = i * 4;
                slotBlob[o + 0] = 0x01;
                slotBlob[o + 1] = g;
                slotBlob[o + 2] = b;
                slotBlob[o + 3] = r;
            }
            _writeTransport.WriteAppSettings(0x250, slotBlob);

            LogLive(string.Format("SetKeyboardBacklight(RGB=({0},{1},{2}), bright={3}, sleep={4}s, boot={5})",
                r, g, b, brightness0To4, effectiveSleep, bootOverride));
            return new CommandResult(true, msg);
        }
    }

    // =========================================================================
    // 6. System Preferences & Audio/Display Sliders
    // =========================================================================

    public CommandResult SetPreference(string key, bool enabled)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            string norm = (key ?? string.Empty).Trim();

            switch (norm)
            {
                case "winLock":
                case "fnLock":
                case "winFnSwap":
                {
                    byte[] sub18 = _readClient.QueryWmi4SubCommand(0x18, 256);
                    var sub19 = new byte[16];
                    sub19[0] = 0x19;
                    sub19[1] = sub18.Length > 0 && sub18[0] != 0 ? sub18[0] : (byte)2; // FnLock
                    sub19[2] = sub18.Length > 1 && sub18[1] != 0 ? sub18[1] : (byte)1; // WinKey (1=normal, 2=locked)
                    sub19[3] = sub18.Length > 2 && sub18[2] != 0 ? sub18[2] : (byte)2; // Win-Fn Swap
                    sub19[4] = sub18.Length > 3 ? sub18[3] : (byte)0;
                    sub19[5] = sub18.Length > 4 ? sub18[4] : (byte)0;

                    int appOff;
                    byte appVal;
                    if (norm == "fnLock")
                    {
                        appOff = 0x124;
                        appVal = enabled ? (byte)1 : (byte)2;
                        sub19[1] = appVal;
                    }
                    else if (norm == "winLock")
                    {
                        appOff = 0x125;
                        appVal = enabled ? (byte)2 : (byte)1; // CC40 0x125 inverted polarity
                        sub19[2] = appVal;
                    }
                    else
                    {
                        appOff = 0x126;
                        appVal = enabled ? (byte)1 : (byte)2;
                        sub19[3] = appVal;
                    }

                    string msg = string.Format("已{0} {1}", enabled ? "开启" : "关闭", norm);
                    if (DryRun)
                    {
                        return DryRunSuccess(msg,
                            string.Format("SetPreference({0}={1}): WMI4 Sub-0x19=[{2}], App[0x{3:X3}]={4}",
                                norm, enabled, BitConverter.ToString(sub19, 0, 6), appOff, appVal));
                    }

                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdWmi4, sub19);
                    _writeTransport.WriteAppSettings(appOff, new[] { appVal });
                    LogLive(string.Format("SetPreference({0}={1})", norm, enabled));
                    return new CommandResult(true, msg);
                }

                case "touchpad":
                {
                    byte val = enabled ? (byte)1 : (byte)0;
                    string msg = enabled ? "已切换开启触控板" : "已切换关闭触控板";
                    if (DryRun)
                    {
                        return DryRunSuccess(msg,
                            string.Format("SetPreference(touchpad={0}): Inject Win+Ctrl+F24 + App[0x10A]={1} (no SetDCHU_Data)", enabled, val));
                    }

                    // Verified in FnKey 0x060003B1: injects Win+Ctrl+F24 and writes AppSettings[0x10A] only.
                    _peripherals.InjectTouchpadHotkey();
                    _writeTransport.WriteAppSettings(0x10A, new[] { val });
                    LogLive(string.Format("SetPreference(touchpad={0})", enabled));
                    return new CommandResult(true, msg);
                }

                case "camera":
                {
                    byte val = enabled ? (byte)1 : (byte)0;
                    string msg = enabled ? "已启用摄像头电源" : "已关闭摄像头电源";
                    if (DryRun)
                    {
                        return DryRunSuccess(msg, string.Format("SetPreference(camera={0}): App[0x106]={1}, DSM34([{1},0,0,0])", enabled, val));
                    }

                    _writeTransport.WriteAppSettings(0x106, new[] { val });
                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdCamera, new byte[] { val, 0, 0, 0 });
                    LogLive(string.Format("SetPreference(camera={0})", enabled));
                    return new CommandResult(true, msg);
                }

                case "airplane":
                {
                    byte val = enabled ? (byte)1 : (byte)0;
                    string msg = enabled ? "已开启飞行模式" : "已关闭飞行模式";
                    if (DryRun)
                    {
                        return DryRunSuccess(msg, string.Format("SetPreference(airplane={0}): DSM121([{1},0,0,0x1A]) + AirplaneHidIoctl", enabled, val));
                    }

                    _writeTransport.EvaluateDsmWrite(WriteCommandPolicy.DsmCmdSystemFanPower, new byte[] { val, 0, 0, 0x1A });
                    _ = _writeTransport.TrySendAirplaneHidToggle(enabled, out string hidDetail);
                    LogLive(string.Format("SetPreference(airplane={0}) -> {1}", enabled, hidDetail));
                    return new CommandResult(true, msg);
                }

                default:
                    return Reject(string.Format("不支持的偏好设置键 '{0}'。", key), "INVALID_PREFERENCE_KEY");
            }
        }
    }

    public CommandResult SetBlueLightLevel(int level0To10)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (level0To10 < 0 || level0To10 > 10)
            {
                return Reject(string.Format("滤蓝光等级 {0} 超出 [0..10] 范围。", level0To10), "INVALID_BLUE_LIGHT_LEVEL");
            }

            if (DryRun)
            {
                return DryRunSuccess(string.Format("已设置护眼滤蓝光为 {0} 级。", level0To10),
                    string.Format("SetBlueLightLevel({0}): gdi32!SetDeviceGammaRamp", level0To10));
            }

            bool ok = _peripherals.TrySetBlueLightLevel(level0To10, out string detail);
            if (ok) LogLive(detail);
            return new CommandResult(ok, detail, ok ? null : "GAMMA_RAMP_FAILED");
        }
    }

    public CommandResult SetScreenBrightness(int percent0To100)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (percent0To100 < 0 || percent0To100 > 100)
            {
                return Reject(string.Format("屏幕亮度 {0}% 超出 [0..100] 范围。", percent0To100), "INVALID_BRIGHTNESS");
            }

            if (DryRun)
            {
                return DryRunSuccess(string.Format("已设置屏幕亮度为 {0}%。", percent0To100),
                    string.Format("SetScreenBrightness({0}): WmiMonitorBrightnessMethods::WmiSetBrightness", percent0To100));
            }

            bool ok = _peripherals.TrySetScreenBrightness(percent0To100, out string detail);
            if (ok) LogLive(detail);
            return new CommandResult(ok, detail, ok ? null : "WMI_BRIGHTNESS_FAILED");
        }
    }

    public CommandResult SetSystemVolume(int percent0To100, bool? mute = null)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            if (percent0To100 < 0 || percent0To100 > 100)
            {
                return Reject(string.Format("系统音量 {0}% 超出 [0..100] 范围。", percent0To100), "INVALID_VOLUME");
            }

            if (DryRun)
            {
                return DryRunSuccess(string.Format("已设置系统音量为 {0}%。", percent0To100),
                    string.Format("SetSystemVolume({0}, mute={1}): WASAPI IAudioEndpointVolume", percent0To100, mute));
            }

            bool ok = _peripherals.TrySetSystemVolume(percent0To100, mute, out string detail);
            if (ok) LogLive(detail);
            return new CommandResult(ok, detail, ok ? null : "WASAPI_FAILED");
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static bool TryNormalizeFanModeTarget(string powerMode, out byte modeByte, out int perModeAppOffset)
    {
        switch ((powerMode ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "quiet":
            case "quietplus":
            case "0":
            case "4":
                modeByte = 4;
                perModeAppOffset = 0x446;
                return true;

            case "performance":
            case "2":
                modeByte = 2;
                perModeAppOffset = 0x448;
                return true;

            case "entertainment":
            case "3":
                modeByte = 3;
                perModeAppOffset = 0x449;
                return true;

            default:
                modeByte = 0;
                perModeAppOffset = 0;
                return false;
        }
    }

    private static void PatchCurveBlock(byte[] buf, int baseOffset, byte[] duties10)
    {
        int maxRpm = (buf[baseOffset + 10] << 8) | buf[baseOffset + 11];
        for (int i = 0; i < 10; i++)
        {
            buf[baseOffset + 32 + i] = duties10[i];
            if (maxRpm > 0)
            {
                int targetRpm = Math.Clamp((int)Math.Round(maxRpm * (duties10[i] / 100.0)), 0, maxRpm);
                buf[baseOffset + 42 + 2 * i] = (byte)((targetRpm >> 8) & 0xFF);
                buf[baseOffset + 43 + 2 * i] = (byte)(targetRpm & 0xFF);
                buf[baseOffset + 62 + 2 * i] = (byte)((targetRpm >> 8) & 0xFF);
                buf[baseOffset + 63 + 2 * i] = (byte)(targetRpm & 0xFF);
            }
        }
    }

    /// <summary>
    /// Syncs the AcpiBridge <c>AppSettings[0x405]</c> fan-mode mirror byte after hardware-executed EC fan
    /// hotkeys (e.g. <c>Fn+1</c>: <c>0x70</c> -> <c>0</c>, <c>0x8F</c> -> <c>1</c>), aligned with
    /// <c>FnKey.exe!T3::M14</c>. Never emits any DSM/EC write command.
    /// </summary>
    public CommandResult SyncEcFanModeMirror(byte fanModeByte)
    {
        if (fanModeByte is not (0 or 1 or 2 or 5 or 6))
        {
            return Reject(
                string.Format("不支持的风扇模式镜像字节 {0}（仅允许 0/1/2/5/6）。", fanModeByte),
                "INVALID_FAN_MODE_MIRROR");
        }

        return SyncAppSettingsByteMirror(
            0x405,
            fanModeByte,
            string.Format("SyncEcFanModeMirror: App[0x405]={0}", fanModeByte),
            string.Format("已同步风扇状态镜像 (0x405={0})", fanModeByte));
    }

    /// <summary>
    /// Syncs AcpiBridge <c>AppSettings</c> toggle mirror bytes (<c>0x106</c> camera / <c>0x10A</c> touchpad)
    /// after hardware Q-Events without issuing any DSM/EC write command.
    /// </summary>
    public CommandResult SyncEcToggleMirror(string key, bool enabled)
    {
        string norm = (key ?? string.Empty).Trim().ToLowerInvariant();
        (int offset, string label) = norm switch
        {
            "camera" => (0x106, "摄像头"),
            "touchpad" => (0x10A, "触控板"),
            _ => (-1, string.Empty),
        };

        if (offset < 0)
        {
            return Reject(
                string.Format("不支持的 EC 状态镜像键 '{0}'（仅允许 camera / touchpad）。", key),
                "INVALID_TOGGLE_MIRROR_KEY");
        }

        byte val = enabled ? (byte)1 : (byte)0;
        return SyncAppSettingsByteMirror(
            offset,
            val,
            string.Format("SyncEcToggleMirror({0}={1}): App[0x{2:X3}]={3}", norm, enabled, offset, val),
            string.Format("已同步{0}状态镜像", label));
    }

    private CommandResult SyncAppSettingsByteMirror(int offset, byte value, string auditAction, string okMessage)
    {
        lock (_sync)
        {
            EnsureNotDisposed();
            WriteCommandPolicy.EnsureAllowedAppSettingsWrite(offset, 1);

            if (DryRun)
            {
                return DryRunSuccess(okMessage, auditAction + " (mirror-only)");
            }

            _writeTransport.WriteAppSettings(offset, new[] { value });
            LogLive(auditAction);
            return new CommandResult(true, okMessage);
        }
    }

    private CommandResult Reject(string message, string code)
    {
        AppendAudit(string.Format("[REJECT:{0}] {1}", code, message));
        return new CommandResult(false, message, code);
    }

    private CommandResult DryRunSuccess(string message, string auditDetail)
    {
        AppendAudit("[DRY-RUN] " + auditDetail);
        return new CommandResult(true, message);
    }

    private void LogLive(string auditDetail)
    {
        AppendAudit("[LIVE] " + auditDetail);
    }

    private void AppendAudit(string entry)
    {
        _auditLog.Add(entry);
        if (_auditLog.Count > 200)
        {
            _auditLog.RemoveAt(0);
        }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(HardwareControlService));
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                _writeTransport.Dispose();
                _readClient.Dispose();
                _disposed = true;
            }
        }
    }
}
