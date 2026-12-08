using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Win32 SetupAPI and Kernel32 P/Invoke definitions for AcpiBridge.sys (ACPI\CLV0001).
/// Interface GUID verified from acpibridge.inf and FnKey.exe T250::M1785.
/// </summary>
internal static class AcpiBridgeNative
{
    /// <summary>
    /// Device interface GUID registered by acpibridge.inf [AcpiBridge_Device.NT.Interfaces].
    /// </summary>
    public static readonly Guid InterfaceGuid = new("86994c74-ad43-4812-b7e7-0c420b5c5fd7");

    /// <summary>
    /// _DSM method GUID verified in InsydeDCHU.dll (0x180208658): {93f224e4-fbdc-4bbf-add6-db71bdc0afad}.
    /// </summary>
    public static readonly Guid DsmMethodGuid = new("93f224e4-fbdc-4bbf-add6-db71bdc0afad");

    // AcpiBridge.sys IOCTL codes (METHOD_BUFFERED, FILE_ANY_ACCESS) verified in AcpiBridge.sys @ 0x1400078f1
    public const uint IoctlEvaluateDsm = 0x00322400;
    public const uint IoctlRegisterWaitEvent = 0x00322404;
    public const uint IoctlReadNotifyValue = 0x00322408;
    public const uint IoctlReadOnlyAppSettings = 0x0032240C;

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorNoMoreItems = 259;

    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint FileShareRead = 0x00000001;
    public const uint FileShareWrite = 0x00000002;
    public const uint OpenExisting = 3;
    public const uint WaitObject0 = 0x00000000;
    public const uint WaitTimeout = 0x00000102;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nint Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SetupDiGetClassDevsW(
        ref Guid classGuid,
        nint enumerator,
        nint hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        nint deviceInfoSet,
        nint deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        nint deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        nint deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        nint deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeWaitHandle CreateEventW(
        nint lpEventAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState,
        string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(SafeWaitHandle hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ResetEvent(SafeWaitHandle hEvent);

    /// <summary>
    /// Enumerates all active device interface paths matching AcpiBridge GUID.
    /// </summary>
    public static IReadOnlyList<string> EnumerateDevicePaths()
    {
        var paths = new List<string>();
        Guid guid = InterfaceGuid;
        nint devInfo = SetupDiGetClassDevsW(ref guid, nint.Zero, nint.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == new nint(-1) || devInfo == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetClassDevsW failed for AcpiBridge interface.");
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                var ifData = new SpDeviceInterfaceData
                {
                    cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>()
                };

                if (!SetupDiEnumDeviceInterfaces(devInfo, nint.Zero, ref guid, index, ref ifData))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorNoMoreItems)
                    {
                        break;
                    }

                    throw new Win32Exception(err, "SetupDiEnumDeviceInterfaces failed.");
                }

                SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, nint.Zero, 0, out uint requiredSize, nint.Zero);
                int detailErr = Marshal.GetLastWin32Error();
                if (requiredSize == 0 || (detailErr != ErrorInsufficientBuffer && detailErr != 0))
                {
                    throw new Win32Exception(detailErr, "SetupDiGetDeviceInterfaceDetailW size query failed.");
                }

                nint detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W on x64 has cbSize = 8 (DWORD cbSize + WCHAR DevicePath[1]).
                    Marshal.WriteInt32(detailBuf, 8);
                    if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, detailBuf, requiredSize, out _, nint.Zero))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetDeviceInterfaceDetailW failed.");
                    }

                    string? devicePath = Marshal.PtrToStringUni(detailBuf + 4);
                    if (!string.IsNullOrWhiteSpace(devicePath))
                    {
                        paths.Add(devicePath);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }

        return paths;
    }
}
