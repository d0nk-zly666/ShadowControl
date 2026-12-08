using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ShadowControl.Hardware.Interop;

namespace ShadowControl.Hardware.Writers;

/// <summary>
/// Controlled direct IOCTL writer for AcpiBridge.sys (ACPI\CLV0001) and Airplane HID.
/// Every write passes through WriteCommandPolicy before calling DeviceIoControl.
/// </summary>
internal sealed class AcpiBridgeWriteTransport : IDisposable
{
    private const int DsmInputSize = 0x420;
    private const int DsmOutputSize = 0x40C;
    private const uint DsmSignature = 0x4D53445F; // "_DSM"
    private const ushort AcpiMethodArgBuffer = 2;
    private const ushort AcpiMethodArgInteger = 0;

    private const int AppSettingsWriteBufferSize = 0x1008;
    private const uint AppSettingsWriteCmd = 1; // Proven in InsydeDCHU.dll!WriteAppSettings @ 0x18000311E

    private SafeFileHandle? _deviceHandle;
    private bool _disposed;

    private SafeFileHandle GetOrOpenHandle()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AcpiBridgeWriteTransport));
        }

        if (_deviceHandle is { IsInvalid: false, IsClosed: false })
        {
            return _deviceHandle;
        }

        IReadOnlyList<string> paths = AcpiBridgeNative.EnumerateDevicePaths();
        if (paths.Count == 0)
        {
            throw new InvalidOperationException("No active AcpiBridge device interface found.");
        }

        SafeFileHandle handle = AcpiBridgeNative.CreateFileW(
            paths[0],
            AcpiBridgeNative.GenericRead | AcpiBridgeNative.GenericWrite,
            AcpiBridgeNative.FileShareRead | AcpiBridgeNative.FileShareWrite,
            nint.Zero,
            AcpiBridgeNative.OpenExisting,
            0,
            nint.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(err, string.Format("Failed to open AcpiBridge device '{0}'.", paths[0]));
        }

        _deviceHandle = handle;
        return handle;
    }

    public int EvaluateDsmWrite(int command, byte[] payload)
    {
        WriteCommandPolicy.EnsureAllowedDsmWrite(command, payload);
        SafeFileHandle handle = GetOrOpenHandle();

        var inBuf = new byte[DsmInputSize];
        AcpiBridgeNative.DsmMethodGuid.ToByteArray().CopyTo(inBuf, 0x00);
        BitConverter.GetBytes(0u).CopyTo(inBuf, 0x10);
        BitConverter.GetBytes(DsmSignature).CopyTo(inBuf, 0x14);
        BitConverter.GetBytes((uint)command).CopyTo(inBuf, 0x18);
        BitConverter.GetBytes((ushort)0x0104).CopyTo(inBuf, 0x1C);
        BitConverter.GetBytes(AcpiMethodArgBuffer).CopyTo(inBuf, 0x1E);
        BitConverter.GetBytes((ushort)0x0100).CopyTo(inBuf, 0x20);
        Buffer.BlockCopy(payload, 0, inBuf, 0x22, Math.Min(payload.Length, 256));

        var outBuf = new byte[DsmOutputSize];
        if (!AcpiBridgeNative.DeviceIoControl(
                handle,
                AcpiBridgeNative.IoctlEvaluateDsm,
                inBuf,
                inBuf.Length,
                outBuf,
                outBuf.Length,
                out uint bytesReturned,
                nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), string.Format("DeviceIoControl(0x00322400, cmd={0}) write failed.", command));
        }

        return ParseResultCode(outBuf, (int)bytesReturned, command);
    }

    public void WriteAppSettings(int byteOffset, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        WriteCommandPolicy.EnsureAllowedAppSettingsWrite(byteOffset, data.Length);
        SafeFileHandle handle = GetOrOpenHandle();

        // Struct verified in InsydeDCHU.dll @ 0x18000311E:
        //   +0x00 uint32 Command = 1 (Write)
        //   +0x04 uint16 ByteOffset
        //   +0x06 uint16 Length
        //   +0x08 byte[] Payload (total inBuffer length = 0x1008)
        var inBuf = new byte[AppSettingsWriteBufferSize];
        BitConverter.GetBytes(AppSettingsWriteCmd).CopyTo(inBuf, 0x00);
        BitConverter.GetBytes((ushort)byteOffset).CopyTo(inBuf, 0x04);
        BitConverter.GetBytes((ushort)data.Length).CopyTo(inBuf, 0x06);
        Buffer.BlockCopy(data, 0, inBuf, 0x08, data.Length);

        var outBuf = Array.Empty<byte>();
        if (!AcpiBridgeNative.DeviceIoControl(
                handle,
                AcpiBridgeNative.IoctlReadOnlyAppSettings,
                inBuf,
                inBuf.Length,
                outBuf,
                0,
                out _,
                nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), string.Format("DeviceIoControl(0x0032240C, write offset=0x{0:X3}) failed.", byteOffset));
        }
    }

    public bool TrySendAirplaneHidToggle(bool enable, out string detail)
    {
        Guid guid = PeripheralNative.AirplaneHidInterfaceGuid;
        uint cr = PeripheralNative.CM_Get_Device_Interface_List_SizeW(out uint len, ref guid, null, 0);
        if (cr != PeripheralNative.CrSuccess || len <= 1)
        {
            detail = "No Insyde Airplane HID interface present on platform; skipped HID IOCTL.";
            return false;
        }

        var buf = new char[len];
        cr = PeripheralNative.CM_Get_Device_Interface_ListW(ref guid, null, buf, len, 0);
        if (cr != PeripheralNative.CrSuccess)
        {
            detail = string.Format("CM_Get_Device_Interface_ListW failed: CR={0}.", cr);
            return false;
        }

        int end = Array.IndexOf(buf, '\0');
        string path = end >= 0 ? new string(buf, 0, end) : new string(buf);
        if (string.IsNullOrWhiteSpace(path))
        {
            detail = "Airplane HID device path is empty.";
            return false;
        }

        using SafeFileHandle hid = AcpiBridgeNative.CreateFileW(
            path,
            AcpiBridgeNative.GenericRead | AcpiBridgeNative.GenericWrite,
            AcpiBridgeNative.FileShareRead | AcpiBridgeNative.FileShareWrite,
            nint.Zero,
            AcpiBridgeNative.OpenExisting,
            0x40000080, // FILE_FLAG_OVERLAPPED | FILE_ATTRIBUTE_NORMAL matching InsydeAirplanemodehid.dll
            nint.Zero);

        if (hid.IsInvalid)
        {
            detail = string.Format("CreateFileW('{0}') failed: Win32={1}.", path, Marshal.GetLastWin32Error());
            return false;
        }

        var inBuf = new[] { enable ? (byte)1 : (byte)0 };
        bool ok = AcpiBridgeNative.DeviceIoControl(
            hid,
            PeripheralNative.IoctlAirplaneHidSet,
            inBuf,
            1,
            Array.Empty<byte>(),
            0,
            out _,
            nint.Zero);

        detail = ok
            ? string.Format("Airplane HID IOCTL 0x00322804({0}) succeeded.", enable ? 1 : 0)
            : string.Format("Airplane HID IOCTL 0x00322804 failed: Win32={0}.", Marshal.GetLastWin32Error());
        return ok;
    }

    private static int ParseResultCode(byte[] outBuf, int bytesReturned, int fallback)
    {
        if (bytesReturned < 12)
        {
            return 0;
        }

        uint argCount = BitConverter.ToUInt32(outBuf, 8);
        int offset = 12;
        for (uint i = 0; i < argCount && offset + 4 <= bytesReturned; i++)
        {
            ushort argType = BitConverter.ToUInt16(outBuf, offset);
            ushort dataLen = BitConverter.ToUInt16(outBuf, offset + 2);
            if (argType == AcpiMethodArgInteger && offset + 8 <= bytesReturned)
            {
                return BitConverter.ToInt32(outBuf, offset + 4);
            }
            if (argType == AcpiMethodArgBuffer)
            {
                return fallback;
            }
            offset += 4 + Math.Max(4, (int)dataLen);
        }

        return 0;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _deviceHandle?.Dispose();
            _deviceHandle = null;
            _disposed = true;
        }
    }
}
