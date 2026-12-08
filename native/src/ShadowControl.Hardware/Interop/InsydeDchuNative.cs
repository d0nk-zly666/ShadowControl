using System.Runtime.InteropServices;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Read-only P/Invoke cross-check wrapper over C:\Program Files (x86)\ControlCenter\AppInstall\InsydeDCHU.dll.
/// Only loads read-only exports (GetDCHU_Data_Buffer, GetDCHU_Data_Integer, ReadAppSettings) plus
/// ReadOnlyCommandPolicy-gated SetDCHU_DataEx for WMI 4 single-byte queries.
/// WriteAppSettings and SetDCHU_Data are intentionally omitted and never resolved.
/// </summary>
public sealed class InsydeDchuNative : IAcpiDchuTransport
{
    public const string DefaultDllPath = @"C:\Program Files (x86)\ControlCenter\AppInstall\InsydeDCHU.dll";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDchuDataIntegerDelegate(int command, out int data);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDchuDataBufferDelegate(int command, [In, Out] byte[] buffer);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetDchuDataExDelegate(int command, [In] byte[] buffer, int length, [In, Out] byte[] outputBuffer);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadAppSettingsDelegate(int page, int offset, int length, [In, Out] byte[] buffer);

    private readonly nint _moduleHandle;
    private readonly GetDchuDataIntegerDelegate _getInt;
    private readonly GetDchuDataBufferDelegate _getBuf;
    private readonly SetDchuDataExDelegate _queryEx;
    private readonly ReadAppSettingsDelegate _readAppSettings;
    private bool _disposed;

    public string DllPath { get; }
    public string TransportName => "InsydeDCHU.dll (AppInstall CrossCheck)";

    public InsydeDchuNative(string dllPath = DefaultDllPath)
    {
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException("Cross-check DLL not found.", dllPath);
        }

        DllPath = dllPath;
        _moduleHandle = NativeLibrary.Load(dllPath);
        _getInt = Marshal.GetDelegateForFunctionPointer<GetDchuDataIntegerDelegate>(
            NativeLibrary.GetExport(_moduleHandle, "GetDCHU_Data_Integer"));
        _getBuf = Marshal.GetDelegateForFunctionPointer<GetDchuDataBufferDelegate>(
            NativeLibrary.GetExport(_moduleHandle, "GetDCHU_Data_Buffer"));
        _queryEx = Marshal.GetDelegateForFunctionPointer<SetDchuDataExDelegate>(
            NativeLibrary.GetExport(_moduleHandle, "SetDCHU_DataEx"));
        _readAppSettings = Marshal.GetDelegateForFunctionPointer<ReadAppSettingsDelegate>(
            NativeLibrary.GetExport(_moduleHandle, "ReadAppSettings"));
    }

    public byte[] ReadAppSettingsAll()
    {
        EnsureNotDisposed();
        var full = new byte[AcpiBridgeClient.AppSettingsSize];
        var pageBuf = new byte[256];

        // Page-by-page read matching CC40/FnKey ReadAppSettings(page, offset, length, ref buf)
        for (int page = 0; page < 16; page++)
        {
            Array.Clear(pageBuf, 0, pageBuf.Length);
            _readAppSettings(page, 0, 256, pageBuf);
            Buffer.BlockCopy(pageBuf, 0, full, page * 256, 256);
        }

        return full;
    }

    public byte[] QueryDsmBuffer(int command)
    {
        EnsureNotDisposed();
        ReadOnlyCommandPolicy.EnsureAllowedDsmReadCommand(command);

        // Allocate 260 bytes: InsydeDCHU.dll (0x180002EF8) writes one trailing byte at buf[DataLength].
        var raw = new byte[260];
        _getBuf(command, raw);

        var result = new byte[256];
        Buffer.BlockCopy(raw, 0, result, 0, 256);
        return result;
    }

    public int QueryDsmInteger(int command)
    {
        EnsureNotDisposed();
        ReadOnlyCommandPolicy.EnsureAllowedDsmReadCommand(command);
        return _getInt(command, out int val) != 0 ? val : val;
    }

    public byte[] QueryWmi4SubCommand(byte subCommand, int expectedLength = 256)
    {
        EnsureNotDisposed();
        var query = new[] { subCommand };
        ReadOnlyCommandPolicy.EnsureAllowedWmi4ReadSubCommand(subCommand, query.Length);

        // Allocate extra padding because InsydeDCHU.dll!SetDCHU_DataEx (0x180002CCB) writes 1 trailing byte.
        int allocLen = Math.Max(260, expectedLength + 4);
        var raw = new byte[allocLen];
        _queryEx(4, query, query.Length, raw);

        int outLen = expectedLength > 0 ? expectedLength : 256;
        var result = new byte[outLen];
        Buffer.BlockCopy(raw, 0, result, 0, outLen);
        return result;
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(InsydeDchuNative));
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            if (_moduleHandle != nint.Zero)
            {
                NativeLibrary.Free(_moduleHandle);
            }
            _disposed = true;
        }
    }
}
