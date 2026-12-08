using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Services;

namespace ShadowControl.Hardware.Writers;

/// <summary>
/// Controls standard Windows peripherals and NVIDIA NVAPI Pstates20 clock offsets
/// without relying on WinForms, WCF, or System.Management.
/// </summary>
internal sealed class SystemPeripheralController
{
    private const double BlueLightGreenStep = 0.025;
    private const double BlueLightBlueStep = 0.055;

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "smss", "csrss", "wininit", "services", "lsass", "svchost",
        "winlogon", "dwm", "fontdrvhost", "explorer", "sihost", "ctfmon", "audiodg",
        "spoolsv", "searchindexer", "runtimebroker", "shellexperiencehost",
        "startmenuexperiencehost", "textinputhost", "securityhealthservice", "msmpeng",
        "nvcontainer", "nvdisplay.container", "shadowcontrol.app", "shadowcontrol.probe",
        "cc40", "fnkey", "conhost", "wudfhost", "dashost",
    };

    private int? _cachedBlueLightLevel;

    public static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsProtectedProcess(uint pid, string? processName)
    {
        if (pid <= 4 || pid == (uint)Environment.ProcessId)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(processName))
        {
            return true;
        }

        string normalized = Path.GetFileNameWithoutExtension(processName.Trim());
        return ProtectedProcessNames.Contains(normalized);
    }

    public SystemAudioDisplayState ReadAudioDisplayState()
    {
        int brightness = ReadScreenBrightness();
        (int vol, bool muted) = ReadVolumeAndMute();
        int blueLight = ReadBlueLightLevel();
        bool caps = (PeripheralNative.GetKeyState(PeripheralNative.VkCapital) & 1) != 0;
        bool num = (PeripheralNative.GetKeyState(PeripheralNative.VkNumLock) & 1) != 0;
        bool scr = (PeripheralNative.GetKeyState(PeripheralNative.VkScroll) & 1) != 0;

        return new SystemAudioDisplayState(brightness, vol, muted, blueLight, caps, num, scr);
    }

    public int ReadScreenBrightness()
    {
        try
        {
            Type? locType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locType == null) return 50;

            dynamic locator = Activator.CreateInstance(locType)!;
            dynamic service = locator.ConnectServer(".", @"root\wmi");
            dynamic instances = service.InstancesOf("WmiMonitorBrightness");
            foreach (dynamic inst in instances)
            {
                object val = inst.Properties_.Item("CurrentBrightness").Value;
                if (val != null)
                {
                    return Math.Clamp(Convert.ToInt32(val), 0, 100);
                }
            }
        }
        catch
        {
            // External desktop displays or locked sessions may not expose WmiMonitorBrightness.
        }

        return 50;
    }

    public bool TrySetScreenBrightness(int percent0To100, out string detail)
    {
        try
        {
            Type? locType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locType == null)
            {
                detail = "当前系统未注册 WbemScripting.SWbemLocator。";
                return false;
            }

            dynamic locator = Activator.CreateInstance(locType)!;
            dynamic service = locator.ConnectServer(".", @"root\wmi");
            dynamic instances = service.InstancesOf("WmiMonitorBrightnessMethods");
            int count = 0;
            foreach (dynamic inst in instances)
            {
                inst.WmiSetBrightness(1u, (byte)percent0To100);
                count++;
            }

            if (count == 0)
            {
                detail = "未检测到支持 WMI 亮度调节的内建显示器。";
                return false;
            }

            detail = string.Format("已将屏幕亮度设为 {0}%。", percent0To100);
            return true;
        }
        catch (Exception ex)
        {
            detail = string.Format("设置屏幕亮度失败：{0}", ex.Message);
            return false;
        }
    }

    public (int VolumePercent, bool Muted) ReadVolumeAndMute()
    {
        try
        {
            PeripheralNative.IAudioEndpointVolume? vol = ActivateEndpointVolume();
            if (vol == null) return (0, false);

            try
            {
                vol.GetMasterVolumeLevelScalar(out float scalar);
                vol.GetMute(out bool muted);
                return (Math.Clamp((int)Math.Round(scalar * 100.0f), 0, 100), muted);
            }
            finally
            {
                Marshal.ReleaseComObject(vol);
            }
        }
        catch
        {
            return (0, false);
        }
    }

    public bool TrySetSystemVolume(int percent0To100, bool? mute, out string detail)
    {
        try
        {
            PeripheralNative.IAudioEndpointVolume? vol = ActivateEndpointVolume();
            if (vol == null)
            {
                detail = "未找到默认音频输出端点。";
                return false;
            }

            try
            {
                Guid ctx = Guid.Empty;
                int hr = vol.SetMasterVolumeLevelScalar(percent0To100 / 100.0f, ref ctx);
                if (hr != 0)
                {
                    detail = string.Format("设置系统音量失败：HRESULT=0x{0:X8}", hr);
                    return false;
                }

                if (mute.HasValue)
                {
                    hr = vol.SetMute(mute.Value, ref ctx);
                    if (hr != 0)
                    {
                        detail = string.Format("设置静音状态失败：HRESULT=0x{0:X8}", hr);
                        return false;
                    }
                }

                detail = mute.HasValue
                    ? string.Format("已设置系统音量为 {0}%（静音={1}）。", percent0To100, mute.Value)
                    : string.Format("已设置系统音量为 {0}%。", percent0To100);
                return true;
            }
            finally
            {
                Marshal.ReleaseComObject(vol);
            }
        }
        catch (Exception ex)
        {
            detail = string.Format("音频端点调用异常：{0}", ex.Message);
            return false;
        }
    }

    public int ReadBlueLightLevel()
    {
        if (_cachedBlueLightLevel.HasValue)
        {
            return _cachedBlueLightLevel.Value;
        }

        string? primary = GetPrimaryDisplayDeviceName();
        if (string.IsNullOrEmpty(primary))
        {
            return 0;
        }

        nint hdc = PeripheralNative.CreateDCW("DISPLAY", primary, null, nint.Zero);
        if (hdc == nint.Zero)
        {
            return 0;
        }

        try
        {
            var ramp = new ushort[768];
            if (!PeripheralNative.GetDeviceGammaRamp(hdc, ramp) || ramp[128] == 0)
            {
                return 0;
            }

            double blueRatio = ramp[512 + 128] / (double)ramp[128];
            int level = (int)Math.Round((1.0 - blueRatio) / BlueLightBlueStep);
            return Math.Clamp(level, 0, 10);
        }
        finally
        {
            PeripheralNative.DeleteDC(hdc);
        }
    }

    public bool TrySetBlueLightLevel(int level0To10, out string detail)
    {
        string? primary = GetPrimaryDisplayDeviceName();
        if (string.IsNullOrEmpty(primary))
        {
            detail = "未检测到主显示设备接口。";
            return false;
        }

        nint hdc = PeripheralNative.CreateDCW("DISPLAY", primary, null, nint.Zero);
        if (hdc == nint.Zero)
        {
            detail = "无法创建显示设备 DC。";
            return false;
        }

        try
        {
            double gScale = 1.0 - (BlueLightGreenStep * level0To10);
            double bScale = 1.0 - (BlueLightBlueStep * level0To10);
            var ramp = new ushort[768];
            for (int i = 0; i < 256; i++)
            {
                int baseVal = i * 257;
                ramp[i] = (ushort)baseVal;
                ramp[256 + i] = (ushort)Math.Clamp((int)Math.Round(baseVal * gScale), 0, 65535);
                ramp[512 + i] = (ushort)Math.Clamp((int)Math.Round(baseVal * bScale), 0, 65535);
            }

            bool ok = PeripheralNative.SetDeviceGammaRamp(hdc, ramp);
            if (!ok)
            {
                detail = "SetDeviceGammaRamp 被显示驱动拒绝。";
                return false;
            }

            _cachedBlueLightLevel = level0To10;
            detail = string.Format("已将护眼滤蓝光设为 {0} 级。", level0To10);
            return true;
        }
        finally
        {
            PeripheralNative.DeleteDC(hdc);
        }
    }

    public bool TrySetPanelRefreshRate(int hz, out string detail)
    {
        var dm = new DisplayAndPowerNative.DevModeW
        {
            dmSize = (ushort)Marshal.SizeOf<DisplayAndPowerNative.DevModeW>()
        };

        if (!DisplayAndPowerNative.EnumDisplaySettingsW(null, DisplayAndPowerNative.EnumCurrentSettings, ref dm))
        {
            detail = "无法枚举当前显示设置。";
            return false;
        }

        if (dm.dmDisplayFrequency == hz)
        {
            detail = string.Format("当前屏幕已处于 {0} Hz。", hz);
            return true;
        }

        dm.dmDisplayFrequency = (uint)hz;
        dm.dmFields = PeripheralNative.DmDisplayFrequency;
        int rc = PeripheralNative.ChangeDisplaySettingsExW(null, ref dm, nint.Zero, PeripheralNative.CdsUpdateRegistry, nint.Zero);
        if (rc != PeripheralNative.DispChangeSuccessful)
        {
            detail = string.Format("ChangeDisplaySettingsExW 失败：返回码 {0}。", rc);
            return false;
        }

        detail = string.Format("已切换刷新率至 {0} Hz。", hz);
        return true;
    }

    public void InjectTouchpadHotkey()
    {
        // Verified in FnKey.exe 0x060003B1: Win + Ctrl + F24 down then up.
        PeripheralNative.keybd_event(PeripheralNative.VkControl, 0, 0, nuint.Zero);
        PeripheralNative.keybd_event(PeripheralNative.VkLWin, 0, 0, nuint.Zero);
        PeripheralNative.keybd_event(PeripheralNative.VkF24, 0, 0, nuint.Zero);
        PeripheralNative.keybd_event(PeripheralNative.VkControl, 0, PeripheralNative.KeyEventFKeyUp, nuint.Zero);
        PeripheralNative.keybd_event(PeripheralNative.VkLWin, 0, PeripheralNative.KeyEventFKeyUp, nuint.Zero);
        PeripheralNative.keybd_event(PeripheralNative.VkF24, 0, PeripheralNative.KeyEventFKeyUp, nuint.Zero);
    }

    public bool HasExternalDisplayOnDiscreteGpu()
    {
        var dd = new PeripheralNative.DisplayDeviceW
        {
            cb = (uint)Marshal.SizeOf<PeripheralNative.DisplayDeviceW>()
        };

        for (uint i = 0; PeripheralNative.EnumDisplayDevicesW(null, i, ref dd, 0); i++)
        {
            if ((dd.StateFlags & PeripheralNative.DisplayDeviceAttachedToDesktop) == 0)
            {
                continue;
            }

            // In MSHybrid, the internal eDP panel is driven by iGPU; any attached desktop output
            // matching NVIDIA (even if assigned \\.\DISPLAY1 in "Second screen only") is an external monitor on the dGPU.
            if (dd.DeviceString.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public CommandResult SetDiscreteGpuDevNodeState(bool enable)
    {
        if (!IsAdministrator())
        {
            return new CommandResult(false, "启用/禁用独显设备节点需要管理员权限。", "ADMIN_REQUIRED");
        }

        uint? devInst = FindNvidiaDisplayDevInst();
        if (!devInst.HasValue)
        {
            return new CommandResult(false, "未找到 NVIDIA 独显设备节点 (PCI\\VEN_10DE)。", "DGPU_DEVNODE_NOT_FOUND");
        }

        uint cr = enable
            ? PeripheralNative.CM_Enable_DevNode(devInst.Value, 0)
            : PeripheralNative.CM_Disable_DevNode(devInst.Value, 0);

        if (cr != PeripheralNative.CrSuccess)
        {
            return new CommandResult(false,
                string.Format("{0}独显设备节点失败 (CfgMgr CR=0x{1:X})。", enable ? "启用" : "禁用", cr),
                "CM_DEVNODE_FAILED");
        }

        return new CommandResult(true, enable ? "已恢复启用独显设备。" : "已关闭禁用独显设备。");
    }

    public CommandResult SetGpuClockOffsetViaNvApi(int coreMhz, int memMhz)
    {
        try
        {
            nint initPtr = PeripheralNative.NvApiQueryInterface(PeripheralNative.NvApiIdInitialize);
            nint enumPtr = PeripheralNative.NvApiQueryInterface(PeripheralNative.NvApiIdEnumPhysicalGpus);
            nint setPtr = PeripheralNative.NvApiQueryInterface(PeripheralNative.NvApiIdGpuSetPstates20);
            if (initPtr == nint.Zero || enumPtr == nint.Zero || setPtr == nint.Zero)
            {
                return new CommandResult(false, "nvapi64.dll 未导出所需频偏控制接口。", "NVAPI_UNAVAILABLE");
            }

            var init = Marshal.GetDelegateForFunctionPointer<PeripheralNative.NvApiInitializeDelegate>(initPtr);
            var enumGpus = Marshal.GetDelegateForFunctionPointer<PeripheralNative.NvApiEnumPhysicalGpusDelegate>(enumPtr);
            var setPstates = Marshal.GetDelegateForFunctionPointer<PeripheralNative.NvApiGpuPstates20Delegate>(setPtr);

            int rc = init();
            if (rc != 0)
            {
                return new CommandResult(false, string.Format("NvAPI_Initialize 失败：{0}", rc), "NVAPI_INIT_FAILED");
            }

            var gpus = new nint[64];
            rc = enumGpus(gpus, out uint gpuCount);
            if (rc != 0 || gpuCount == 0 || gpus[0] == nint.Zero)
            {
                return new CommandResult(false, "当前未检测到活动的 NVIDIA 物理 GPU（可能已处于独显休眠禁用态）。", "NVAPI_NO_GPU");
            }

            rc = ApplySingleClockDomainOffset(setPstates, gpus[0], domainId: 0, coreMhz);
            if (rc != 0)
            {
                return new CommandResult(false, string.Format("设置核心频率偏移失败：NVAPI rc={0}", rc), "NVAPI_SET_CORE_FAILED");
            }

            rc = ApplySingleClockDomainOffset(setPstates, gpus[0], domainId: 4, memMhz);
            if (rc != 0)
            {
                return new CommandResult(false, string.Format("设置显存频率偏移失败：NVAPI rc={0}", rc), "NVAPI_SET_MEM_FAILED");
            }

            return new CommandResult(true, string.Format("已应用频偏：核心 {0:+#;-#;0} MHz，显存 {1:+#;-#;0} MHz。", coreMhz, memMhz));
        }
        catch (DllNotFoundException)
        {
            return new CommandResult(false, "未找到 nvapi64.dll。", "NVAPI_NOT_FOUND");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, string.Format("NVAPI 频偏调整异常：{0}", ex.Message), "NVAPI_ERROR");
        }
    }

    private static int ApplySingleClockDomainOffset(
        PeripheralNative.NvApiGpuPstates20Delegate setPstates,
        nint hGpu,
        int domainId,
        int offsetMhz)
    {
        // Layout verified against NVGPU_DLL.dll Set_CoreOC / Set_MEMOC and live GetPstates20(0x11C94):
        //   +0x00 uint32 version = 0x11C94
        //   +0x08 uint32 numPstates = 1
        //   +0x0C uint32 numClocks = 1
        //   +0x14 uint32 pstateId = 0 (P0)
        //   +0x1C uint32 domainId (0 = Graphics, 4 = Memory)
        //   +0x28 int32  freqDelta_kHz = offsetMhz * 1000
        var buf = new byte[PeripheralNative.NvPstates20BufferSize];
        BitConverter.GetBytes(PeripheralNative.NvPstates20Version1).CopyTo(buf, 0x00);
        BitConverter.GetBytes(1u).CopyTo(buf, 0x08);
        BitConverter.GetBytes(1u).CopyTo(buf, 0x0C);
        BitConverter.GetBytes(0u).CopyTo(buf, 0x14);
        BitConverter.GetBytes((uint)domainId).CopyTo(buf, 0x1C);
        BitConverter.GetBytes(offsetMhz * 1000).CopyTo(buf, 0x28);
        return setPstates(hGpu, buf);
    }

    private static uint? FindNvidiaDisplayDevInst()
    {
        Guid dispGuid = PeripheralNative.DisplayDeviceClassGuid;
        nint devInfo = PeripheralNative.SetupDiGetClassDevsW(ref dispGuid, null, nint.Zero, 0);
        if (devInfo == new nint(-1) || devInfo == nint.Zero)
        {
            return null;
        }

        try
        {
            var devData = new PeripheralNative.SpDevinfoData
            {
                cbSize = (uint)Marshal.SizeOf<PeripheralNative.SpDevinfoData>()
            };

            for (uint i = 0; PeripheralNative.SetupDiEnumDeviceInfo(devInfo, i, ref devData); i++)
            {
                PeripheralNative.SetupDiGetDeviceRegistryPropertyW(
                    devInfo,
                    ref devData,
                    PeripheralNative.SpdrpHardwareId,
                    out _,
                    null,
                    0,
                    out uint reqBytes);

                if (reqBytes == 0) continue;

                var buf = new byte[reqBytes];
                if (!PeripheralNative.SetupDiGetDeviceRegistryPropertyW(
                        devInfo,
                        ref devData,
                        PeripheralNative.SpdrpHardwareId,
                        out _,
                        buf,
                        reqBytes,
                        out _))
                {
                    continue;
                }

                string hwIds = System.Text.Encoding.Unicode.GetString(buf);
                if (hwIds.Contains("PCI\\VEN_10DE", StringComparison.OrdinalIgnoreCase))
                {
                    return devData.DevInst;
                }
            }
        }
        finally
        {
            PeripheralNative.SetupDiDestroyDeviceInfoList(devInfo);
        }

        return null;
    }

    private static string? GetPrimaryDisplayDeviceName()
    {
        var dd = new PeripheralNative.DisplayDeviceW
        {
            cb = (uint)Marshal.SizeOf<PeripheralNative.DisplayDeviceW>()
        };

        string? fallback = null;
        for (uint i = 0; PeripheralNative.EnumDisplayDevicesW(null, i, ref dd, 0); i++)
        {
            if ((dd.StateFlags & PeripheralNative.DisplayDeviceAttachedToDesktop) == 0)
            {
                continue;
            }

            if ((dd.StateFlags & PeripheralNative.DisplayDevicePrimaryDevice) != 0)
            {
                return dd.DeviceName;
            }

            fallback ??= dd.DeviceName;
        }

        return fallback;
    }

    private static PeripheralNative.IAudioEndpointVolume? ActivateEndpointVolume()
    {
        var enumerator = (PeripheralNative.IMMDeviceEnumerator)new PeripheralNative.MMDeviceEnumeratorCom();
        try
        {
            // eRender (0), eMultimedia (1)
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out PeripheralNative.IMMDevice dev) != 0 || dev == null)
            {
                return null;
            }

            try
            {
                Guid iid = typeof(PeripheralNative.IAudioEndpointVolume).GUID;
                if (dev.Activate(ref iid, 23, nint.Zero, out object volObj) != 0 || volObj == null)
                {
                    return null;
                }

                return (PeripheralNative.IAudioEndpointVolume)volObj;
            }
            finally
            {
                Marshal.ReleaseComObject(dev);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }
}
