using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Read/write system P/Invoke and COM interop bindings for NVML processes, NVAPI Pstates20,
/// PDH counter arrays, WASAPI audio endpoint, GDI gamma ramp, Display refresh, and CfgMgr32 device nodes.
/// </summary>
internal static class PeripheralNative
{
    public const int PdhSuccess = 0;
    public const int PdhMoreData = unchecked((int)0x800007D2);
    public const uint PdhFmtLarge = 0x00000400;

    public const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    public const uint DisplayDevicePrimaryDevice = 0x00000004;
    public const uint DmDisplayFrequency = 0x00400000;
    public const uint CdsUpdateRegistry = 0x00000001;
    public const int DispChangeSuccessful = 0;

    public const uint KeyEventFKeyUp = 0x0002;
    public const byte VkControl = 0x11;
    public const byte VkLWin = 0x5B;
    public const byte VkF24 = 0x87;
    public const int VkCapital = 0x14;
    public const int VkNumLock = 0x90;
    public const int VkScroll = 0x91;

    public const uint DigcfAllClasses = 0x00000004;
    public const uint SpdrpHardwareId = 0x00000001;
    public const uint CrSuccess = 0;
    public const uint IoctlAirplaneHidSet = 0x00322804;

    public static readonly Guid DisplayDeviceClassGuid = new("4d36e968-e325-11ce-bfc1-08002be10318");
    public static readonly Guid AirplaneHidInterfaceGuid = new("6e59105f-34e7-4b3c-b676-c5c8233c008d");

    // -------------------------------------------------------------------------
    // NVML running processes (nvml.dll)
    // -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlProcessInfoV2
    {
        public uint Pid;
        public ulong UsedGpuMemory;
        public uint GpuInstanceId;
        public uint ComputeInstanceId;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetRunningProcessesV3Delegate(nint device, ref uint infoCount, [Out] NvmlProcessInfoV2[] infos);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlSystemGetProcessNameDelegate(uint pid, [Out] byte[] name, uint length);

    // -------------------------------------------------------------------------
    // NVAPI (nvapi64.dll) - Pstates20 clock offset IDs verified against NVGPU_DLL.dll
    // -------------------------------------------------------------------------

    public const uint NvApiIdInitialize = 0x0150E828;
    public const uint NvApiIdEnumPhysicalGpus = 0xE5AC921F;
    public const uint NvApiIdGpuGetPstates20 = 0x6FF81213;
    public const uint NvApiIdGpuSetPstates20 = 0x0F4DAE6B;
    public const uint NvPstates20Version1 = 0x00011C94;
    public const int NvPstates20BufferSize = 0x1CF8;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    public static extern nint NvApiQueryInterface(uint interfaceId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvApiInitializeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvApiEnumPhysicalGpusDelegate([Out] nint[] gpuHandles, out uint gpuCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvApiGpuPstates20Delegate(nint hPhysicalGpu, [In, Out] byte[] pStatesInfo);

    // -------------------------------------------------------------------------
    // PDH formatted counter array (pdh.dll)
    // -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct PdhFmtCounterValueItemLarge
    {
        public nint SzName;
        public uint CStatus;
        public long LargeValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern int PdhGetFormattedCounterArrayW(
        nint hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        out uint lpdwItemCount,
        nint itemBuffer);

    // -------------------------------------------------------------------------
    // Display, Gamma ramp, Input & Key state (user32.dll / gdi32.dll)
    // -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DisplayDeviceW
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplayDevicesW(
        string? lpDevice,
        uint iDevNum,
        ref DisplayDeviceW lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern int ChangeDisplaySettingsExW(
        string? lpszDeviceName,
        ref DisplayAndPowerNative.DevModeW lpDevMode,
        nint hwnd,
        uint dwFlags,
        nint lParam);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern nint CreateDCW(string lpszDriver, string? lpszDevice, string? lpszOutput, nint lpInitData);

    [DllImport("gdi32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDeviceGammaRamp(nint hdc, [Out] ushort[] lpRamp);

    [DllImport("gdi32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDeviceGammaRamp(nint hdc, [In] ushort[] lpRamp);

    [DllImport("user32.dll", SetLastError = false)]
    public static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", SetLastError = false)]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

    // -------------------------------------------------------------------------
    // SetupAPI & CfgMgr32 for Display devnode disable/enable and Airplane HID
    // -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct SpDevinfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nint Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        nint hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiEnumDeviceInfo(
        nint deviceInfoSet,
        uint memberIndex,
        ref SpDevinfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiGetDeviceRegistryPropertyW(
        nint deviceInfoSet,
        ref SpDevinfoData deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        [Out] byte[]? propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [DllImport("cfgmgr32.dll", SetLastError = false)]
    public static extern uint CM_Disable_DevNode(uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", SetLastError = false)]
    public static extern uint CM_Enable_DevNode(uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern uint CM_Get_Device_Interface_List_SizeW(
        out uint pulLen,
        ref Guid interfaceClassGuid,
        string? pDeviceID,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern uint CM_Get_Device_Interface_ListW(
        ref Guid interfaceClassGuid,
        string? pDeviceID,
        [Out] char[] buffer,
        uint bufferLen,
        uint ulFlags);

    // -------------------------------------------------------------------------
    // WASAPI COM interfaces (System master volume & mute)
    // -------------------------------------------------------------------------

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public class MMDeviceEnumeratorCom
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out nint ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, nint pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(nint pNotify);
        int UnregisterControlChangeNotify(nint pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
