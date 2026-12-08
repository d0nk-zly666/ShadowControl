namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Strictly read-only abstraction over AcpiBridge.sys direct IOCTL access
/// and InsydeDCHU.dll cross-checking.
/// No write methods exist on this contract by design.
/// </summary>
public interface IAcpiDchuTransport : IDisposable
{
    string TransportName { get; }

    /// <summary>
    /// Reads the entire 4096-byte (16 x 256) AppSettings blob (read-only).
    /// Proven read-only in InsydeDCHU.dll!ReadAppSettings (RVA 0x2F80) and AcpiBridge.sys (IOCTL 0x0032240C cmd=0).
    /// </summary>
    byte[] ReadAppSettingsAll();

    /// <summary>
    /// Evaluates a proven read-only ACPI _DSM command returning a 256-byte buffer.
    /// Enforces an explicit command allowlist.
    /// </summary>
    byte[] QueryDsmBuffer(int command);

    /// <summary>
    /// Evaluates a proven read-only ACPI _DSM command returning a 32-bit integer.
    /// Enforces an explicit command allowlist.
    /// </summary>
    int QueryDsmInteger(int command);

    /// <summary>
    /// Evaluates a proven read-only WMI command 4 subcommand (1-byte query payload).
    /// Enforces an explicit subcommand allowlist.
    /// </summary>
    byte[] QueryWmi4SubCommand(byte subCommand, int expectedLength = 256);
}
