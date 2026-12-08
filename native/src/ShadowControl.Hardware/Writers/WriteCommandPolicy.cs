namespace ShadowControl.Hardware.Writers;

/// <summary>
/// Strict allowlist gate for all controlled hardware write operations.
/// Any DSM command, WMI 4 subcommand, cmd-121 subcommand, or AppSettings byte range
/// not explicitly listed here is blocked immediately before touching AcpiBridge.sys.
/// </summary>
public static class WriteCommandPolicy
{
    public const int DsmCmdWmi4 = 4;
    public const int DsmCmdCamera = 34;
    public const int DsmCmdAspm = 79;
    public const int DsmCmdKeyboardLed = 103;
    public const int DsmCmdSystemFanPower = 121;

    private static readonly HashSet<byte> AllowedWmi4WriteSubCommands = new()
    {
        0x16, // GPU MUX switch (Discrete=2 / MSHybrid=3)
        0x19, // KeyLocks (WinLock / FnLock / Win-Fn swap)
        0x1F, // FlexiCharger (status, start, stop)
        0x29, // Fan1 (CPU) & Fan2 (GPU) 10-point curve write (Sub-0x2B Fan3/4 explicitly forbidden)
        0x3F, // Keyboard boot effect override
    };

    private static readonly HashSet<byte> AllowedCmd121SubCommands = new()
    {
        0x01, // Fan mode (0=Auto, 1=Max, 6=Custom, 8=Silent)
        0x0E, // Manual fan duty byte
        0x19, // Power mode + Turbo fan flag (no CPU OC bit allowed)
        0x1A, // Airplane firmware LED / EC state
        0x28, // Auto fan offset
        0x29, // IQST intelligent silent mode
    };

    private static readonly (int Start, int EndExclusive)[] AllowedAppSettingsSpans =
    {
        (0x101, 0x102), // PowerMode
        (0x105, 0x106), // TurnOffNV flag
        (0x106, 0x107), // Camera enabled
        (0x10A, 0x10B), // TouchPad enabled
        (0x11C, 0x11D), // LowRefresh auto enabled
        (0x124, 0x127), // FnLock / WinKey / Win-Fn swap
        (0x12E, 0x12F), // FlexiCharger sync state
        (0x135, 0x136), // Current refresh rate Hz
        (0x200, 0x300), // Page 2: Keyboard LED config & color slots
        (0x400, 0x500), // Page 4: Fan strategy, per-mode memory, AutoOffset
    };

    public static void EnsureAllowedDsmWrite(int command, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        switch (command)
        {
            case DsmCmdWmi4:
                if (payload.Length == 0)
                {
                    throw new InvalidOperationException("Blocked empty WMI 4 write payload.");
                }

                byte sub = payload[0];
                if (!AllowedWmi4WriteSubCommands.Contains(sub))
                {
                    throw new InvalidOperationException(
                        string.Format("Blocked disallowed WMI 4 write subcommand 0x{0:X2}.", sub));
                }

                if (sub == 0x16 && (payload.Length != 2 || (payload[1] != 2 && payload[1] != 3)))
                {
                    throw new InvalidOperationException("Blocked invalid WMI 4 MUX write payload (only Discrete=2 or MSHybrid=3 permitted).");
                }

                if (sub == 0x1F && payload.Length != 4)
                {
                    throw new InvalidOperationException("Blocked invalid WMI 4 FlexiCharger write payload length.");
                }

                if (sub == 0x29 && payload.Length < 240)
                {
                    throw new InvalidOperationException("Blocked incomplete WMI 4 Fan1/Fan2 curve write buffer.");
                }
                break;

            case DsmCmdCamera:
                if (payload.Length != 4 || (payload[0] != 0 && payload[0] != 1))
                {
                    throw new InvalidOperationException("Blocked invalid camera DSM write payload.");
                }
                break;

            case DsmCmdAspm:
                if (payload.Length != 4)
                {
                    throw new InvalidOperationException("Blocked invalid ASPM DSM write payload.");
                }
                break;

            case DsmCmdKeyboardLed:
                if (payload.Length != 4)
                {
                    throw new InvalidOperationException("Blocked invalid keyboard LED DSM write payload.");
                }
                break;

            case DsmCmdSystemFanPower:
                if (payload.Length != 4 || !AllowedCmd121SubCommands.Contains(payload[3]))
                {
                    throw new InvalidOperationException(
                        string.Format("Blocked disallowed cmd 121 subcommand 0x{0:X2}.", payload.Length >= 4 ? payload[3] : 0));
                }

                if (payload[3] == 0x19)
                {
                    if ((payload[0] & 0x80) != 0)
                    {
                        throw new InvalidOperationException("Blocked disallowed CPU OC bit (0x80) in cmd 121 sub 0x19.");
                    }

                    int modeBits = payload[0] & 0x07;
                    if (modeBits != 0 && modeBits != 2 && modeBits != 3)
                    {
                        throw new InvalidOperationException(
                            string.Format("Blocked unsupported power mode ({0}) in cmd 121 sub 0x19.", modeBits));
                    }
                }
                break;

            default:
                throw new InvalidOperationException(
                    string.Format("Blocked non-allowlisted DSM write command {0} (0x{0:X2}).", command));
        }
    }

    public static void EnsureAllowedAppSettingsWrite(int byteOffset, int length)
    {
        if (byteOffset < 0 || length <= 0 || byteOffset + length > 0x1000)
        {
            throw new ArgumentOutOfRangeException(nameof(byteOffset), "AppSettings write span exceeds 4096-byte bounds.");
        }

        int end = byteOffset + length;
        foreach ((int s, int e) in AllowedAppSettingsSpans)
        {
            if (byteOffset >= s && end <= e)
            {
                return;
            }
        }

        throw new InvalidOperationException(
            string.Format("Blocked AppSettings write to protected offset range [0x{0:X3}..0x{1:X3}).", byteOffset, end));
    }
}
