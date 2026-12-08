using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Direct read-only client communicating with AcpiBridge.sys (ACPI\CLV0001) via DeviceIoControl.
/// Exact IOCTL structures verified by disassembling AcpiBridge.sys and InsydeDCHU.dll:
///   - 0x00322400: _DSM evaluation (0x420 in, 0x40C out)
///   - 0x00322404: ACPI_HSA_WAIT_EVENT (8-byte HANDLE in)
///   - 0x00322408: Read NotifyValue (4-byte uint32 out)
///   - 0x0032240C: Read-only AppSettings (12-byte in with cmd=0, 0x1000 out)
/// </summary>
public sealed class AcpiBridgeClient : IAcpiDchuTransport
{
    private const int DsmInputSize = 0x420;
    private const int DsmOutputSize = 0x40C;
    private const uint DsmSignature = 0x4D53445F; // "_DSM"
    private const ushort AcpiMethodArgBuffer = 2;
    private const ushort AcpiMethodArgInteger = 0;

    public const int AppSettingsSize = 0x1000; // 4096 bytes (16 pages x 256 bytes)
    private const uint AppSettingsReadOnlyCmd = 0; // Proven in InsydeDCHU.dll!ReadAppSettings @ 0x180003015

    private readonly SafeFileHandle _deviceHandle;
    private bool _disposed;

    public string DevicePath { get; }
    public string TransportName => "AcpiBridge.sys (Direct DeviceIoControl)";

    public AcpiBridgeClient()
    {
        IReadOnlyList<string> paths = AcpiBridgeNative.EnumerateDevicePaths();
        if (paths.Count == 0)
        {
            throw new InvalidOperationException("No active AcpiBridge device interface found for GUID {86994c74-ad43-4812-b7e7-0c420b5c5fd7}.");
        }

        DevicePath = paths[0];
        _deviceHandle = AcpiBridgeNative.CreateFileW(
            DevicePath,
            AcpiBridgeNative.GenericRead | AcpiBridgeNative.GenericWrite,
            AcpiBridgeNative.FileShareRead | AcpiBridgeNative.FileShareWrite,
            nint.Zero,
            AcpiBridgeNative.OpenExisting,
            0,
            nint.Zero);

        if (_deviceHandle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            _deviceHandle.Dispose();
            throw new Win32Exception(err, string.Format("Failed to open AcpiBridge device '{0}'.", DevicePath));
        }
    }

    /// <summary>
    /// IOCTL 0x0032240C (cmd=0 strictly hardcoded): reads entire 4096-byte AppSettings blob.
    /// Proven read-only in InsydeDCHU.dll!ReadAppSettings (0x180002F80) and AcpiBridge.sys (0x140006a50).
    /// </summary>
    public byte[] ReadAppSettingsAll()
    {
        EnsureNotDisposed();

        // Struct verified @ 0x180003015:
        //   +0x00 uint32 Command = 0 (ReadOnly)
        //   +0x04 uint16 Offset = 0
        //   +0x06 uint16 Length = 0x1000 (packed 0x10000000)
        //   +0x08 uint32 Reserved = 0
        var inBuf = new byte[12];
        BitConverter.GetBytes(AppSettingsReadOnlyCmd).CopyTo(inBuf, 0);
        BitConverter.GetBytes((ushort)0).CopyTo(inBuf, 4);
        BitConverter.GetBytes((ushort)AppSettingsSize).CopyTo(inBuf, 6);

        var outBuf = new byte[AppSettingsSize];
        if (!AcpiBridgeNative.DeviceIoControl(
                _deviceHandle,
                AcpiBridgeNative.IoctlReadOnlyAppSettings,
                inBuf,
                inBuf.Length,
                outBuf,
                outBuf.Length,
                out uint bytesReturned,
                nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "DeviceIoControl(0x0032240C, ReadOnly) failed.");
        }

        if (bytesReturned == 0)
        {
            throw new InvalidOperationException("DeviceIoControl(0x0032240C) returned 0 bytes.");
        }

        return outBuf;
    }

    public byte[] QueryDsmBuffer(int command)
    {
        ReadOnlyCommandPolicy.EnsureAllowedDsmReadCommand(command);
        DsmResult res = EvaluateDsmInternal(command, payload: null);
        return res.Buffer ?? new byte[256];
    }

    public int QueryDsmInteger(int command)
    {
        ReadOnlyCommandPolicy.EnsureAllowedDsmReadCommand(command);
        DsmResult res = EvaluateDsmInternal(command, payload: null);
        return res.IntegerValue;
    }

    public byte[] QueryWmi4SubCommand(byte subCommand, int expectedLength = 256)
    {
        var query = new[] { subCommand };
        ReadOnlyCommandPolicy.EnsureAllowedWmi4ReadSubCommand(subCommand, query.Length);
        DsmResult res = EvaluateDsmInternal(command: 4, payload: query);
        byte[] raw = res.Buffer ?? Array.Empty<byte>();
        if (expectedLength <= 0 || raw.Length == expectedLength)
        {
            return raw;
        }

        var sized = new byte[expectedLength];
        Buffer.BlockCopy(raw, 0, sized, 0, Math.Min(raw.Length, expectedLength));
        return sized;
    }

    /// <summary>
    /// Registers an OS manual-reset event via IOCTL 0x00322404 and waits once for an EC/BIOS ACPI Notify.
    /// When signaled, reads the 4-byte NotifyValue via IOCTL 0x00322408 (verified @ AcpiBridge.sys 0x14000670c).
    /// Strictly read-only event monitoring.
    /// </summary>
    public bool TryWaitForEcNotify(int timeoutMs, out uint notifyValue)
    {
        EnsureNotDisposed();
        notifyValue = 0;

        using SafeWaitHandle eventHandle = AcpiBridgeNative.CreateEventW(nint.Zero, bManualReset: true, bInitialState: false, lpName: null);
        if (eventHandle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateEventW failed.");
        }

        // AcpiBridge.sys @ 0x140006936 retrieves 8-byte HANDLE input buffer and calls ObReferenceObjectByHandle.
        var handleBuf = BitConverter.GetBytes(eventHandle.DangerousGetHandle().ToInt64());
        var dummyOut = Array.Empty<byte>();

        if (!AcpiBridgeNative.DeviceIoControl(
                _deviceHandle,
                AcpiBridgeNative.IoctlRegisterWaitEvent,
                handleBuf,
                handleBuf.Length,
                dummyOut,
                0,
                out _,
                nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "DeviceIoControl(0x00322404, RegisterWaitEvent) failed.");
        }

        uint waitStatus = AcpiBridgeNative.WaitForSingleObject(eventHandle, (uint)Math.Max(0, timeoutMs));
        if (waitStatus != AcpiBridgeNative.WaitObject0)
        {
            return false;
        }

        var notifyOut = new byte[4];
        if (!AcpiBridgeNative.DeviceIoControl(
                _deviceHandle,
                AcpiBridgeNative.IoctlReadNotifyValue,
                Array.Empty<byte>(),
                0,
                notifyOut,
                notifyOut.Length,
                out uint bytesReturned,
                nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "DeviceIoControl(0x00322408, ReadNotifyValue) failed.");
        }

        AcpiBridgeNative.ResetEvent(eventHandle);
        if (bytesReturned >= 4)
        {
            notifyValue = BitConverter.ToUInt32(notifyOut, 0);
            return true;
        }

        return false;
    }

    private DsmResult EvaluateDsmInternal(int command, byte[]? payload)
    {
        EnsureNotDisposed();

        // Exact input buffer layout verified in InsydeDCHU.dll (0x180002D50 / 0x180002AE0):
        //   +0x00 (16B): {93f224e4-fbdc-4bbf-add6-db71bdc0afad}
        //   +0x10 (4B):  Revision = 0
        //   +0x14 (4B):  Signature = 0x4D53445F ("_DSM")
        //   +0x18 (4B):  Command
        //   +0x1C (2B):  ArgumentSize = 0x0104 (4 + 256)
        //   +0x1E (2B):  ACPI_METHOD_ARGUMENT.Type = 2 (Buffer)
        //   +0x20 (2B):  ACPI_METHOD_ARGUMENT.DataLength = 0x0100 (256)
        //   +0x22 (256B): Payload
        var inBuf = new byte[DsmInputSize];
        AcpiBridgeNative.DsmMethodGuid.ToByteArray().CopyTo(inBuf, 0x00);
        BitConverter.GetBytes(0u).CopyTo(inBuf, 0x10);
        BitConverter.GetBytes(DsmSignature).CopyTo(inBuf, 0x14);
        BitConverter.GetBytes((uint)command).CopyTo(inBuf, 0x18);
        BitConverter.GetBytes((ushort)0x0104).CopyTo(inBuf, 0x1C);
        BitConverter.GetBytes(AcpiMethodArgBuffer).CopyTo(inBuf, 0x1E);
        BitConverter.GetBytes((ushort)0x0100).CopyTo(inBuf, 0x20);
        if (payload != null && payload.Length > 0)
        {
            Buffer.BlockCopy(payload, 0, inBuf, 0x22, Math.Min(payload.Length, 256));
        }

        var outBuf = new byte[DsmOutputSize];
        if (!AcpiBridgeNative.DeviceIoControl(
                _deviceHandle,
                AcpiBridgeNative.IoctlEvaluateDsm,
                inBuf,
                inBuf.Length,
                outBuf,
                outBuf.Length,
                out uint bytesReturned,
                nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), string.Format("DeviceIoControl(0x00322400, cmd={0}) failed.", command));
        }

        return ParseAcpiEvalOutput(outBuf, (int)bytesReturned);
    }

    private static DsmResult ParseAcpiEvalOutput(byte[] outBuf, int bytesReturned)
    {
        if (bytesReturned < 12)
        {
            return new DsmResult(0, Array.Empty<byte>());
        }

        uint argCount = BitConverter.ToUInt32(outBuf, 8);
        int offset = 12;
        int intVal = 0;
        byte[]? bufVal = null;

        for (uint i = 0; i < argCount && offset + 4 <= bytesReturned; i++)
        {
            ushort argType = BitConverter.ToUInt16(outBuf, offset);
            ushort dataLen = BitConverter.ToUInt16(outBuf, offset + 2);
            int payloadStart = offset + 4;
            int available = Math.Max(0, Math.Min((int)dataLen, bytesReturned - payloadStart));

            if (argType == AcpiMethodArgInteger && available >= 4)
            {
                intVal = BitConverter.ToInt32(outBuf, payloadStart);
            }
            else if (argType == AcpiMethodArgBuffer)
            {
                bufVal = new byte[available];
                Buffer.BlockCopy(outBuf, payloadStart, bufVal, 0, available);
            }

            // InsydeDCHU.dll advances by 4 + max(4, dataLen)
            offset += 4 + Math.Max(4, (int)dataLen);
        }

        if (bufVal != null && bufVal.Length >= 4 && intVal == 0)
        {
            intVal = BitConverter.ToInt32(bufVal, 0);
        }

        return new DsmResult(intVal, bufVal);
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(AcpiBridgeClient));
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _deviceHandle.Dispose();
            _disposed = true;
        }
    }

    private readonly struct DsmResult
    {
        public readonly int IntegerValue;
        public readonly byte[]? Buffer;

        public DsmResult(int integerValue, byte[]? buffer)
        {
            IntegerValue = integerValue;
            Buffer = buffer;
        }
    }
}
