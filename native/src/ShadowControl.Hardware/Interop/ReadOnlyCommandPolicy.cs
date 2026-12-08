namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Hardcoded allowlist of strictly read-only ACPI/WMI commands and subcommands.
/// Every entry must cite its decompilation provenance from CC40.exe / FnKey.exe / CC30_BG.exe.
/// Any command not explicitly listed here is rejected before touching AcpiBridge.sys or InsydeDCHU.dll.
/// </summary>
public static class ReadOnlyCommandPolicy
{
    /// <summary>
    /// Proven read-only zero-argument commands equivalent to InsydeDCHU.dll!GetDCHU_Data_Buffer / GetDCHU_Data_Integer.
    /// </summary>
    private static readonly IReadOnlyDictionary<int, string> AllowedDsmReadCommands = new Dictionary<int, string>
    {
        // CC40.exe T173::M927 (RVA 0x18470): GetDCHU_Data_Buffer(12) -> Fan1..4 raw tach, duty, temp
        [12] = "Fan telemetry (RPM/duty/temp): CC40 T173::M927",
        // CC40.exe T173::M928 (RVA 0x18570) & DCHU_T5.Wrap#31: GetDCHU_Data_Buffer(13) -> Fan default pts, duty%, KB colors
        [13] = "Fan default points / duty% / KB state: CC40 T173::M928, DCHU_T5.Wrap#31",
        // CC40.exe DCHU_T5.Wrap#27 & Wrap#30: GetDCHU_Data_Integer(16) -> Model capability bitmask
        [16] = "Capability bitmask WMI 16: CC40 DCHU_T5.Wrap#27/#30",
        // CC40.exe DCHU_T5.Wrap#32 & FnKey.exe T166::M1041: GetDCHU_Data_Buffer(17) -> Battery / EnergySave charge limits
        [17] = "Battery/EnergySave WMI 17 (0xD0/0xD1): CC40 DCHU_T5.Wrap#32, FnKey T166::M1041",
        // CC30_BG.exe (XTU_V10): GetDCHU_Data_Buffer(18) -> CPU PL1/PL2 defaults ([8..11], [12..15])
        [18] = "CPU Power Limits WMI 18: CC30_BG.exe",
        // CC40.exe DCHU_T5.Wrap#27 & Wrap#30: GetDCHU_Data_Integer(70) -> Firmware flags
        [70] = "Firmware flags WMI 70: CC40 DCHU_T5.Wrap#27/#30",
        // CC40.exe DCHU_T5.Wrap#27: GetDCHU_Data_Integer(82) -> Power/Fan/Battery flags
        [82] = "Power/Fan/Battery flags WMI 82: CC40 DCHU_T5.Wrap#27",
        // CC40.exe DCHU_T5.Wrap#27 & Wrap#30: GetDCHU_Data_Integer(96) -> Thermal/DTT flags
        [96] = "Thermal/DTT flags WMI 96: CC40 DCHU_T5.Wrap#27/#30",
        // CC40.exe DCHU_T5.Wrap#27 & Wrap#30: GetDCHU_Data_Integer(122) -> Platform feature bitmask
        [122] = "Platform feature bitmask WMI 122: CC40 DCHU_T5.Wrap#27/#30",
    };

    /// <summary>
    /// Proven read-only WMI command 4 subcommands (strictly 1-byte query payload [subCommand]).
    /// Never includes write subcommands (e.g. 0x16 MUX write, 0x19 key-lock write, 0x1F FlexiCharger write, 0x29/0x2B curve write, 0xB2 ECRAM).
    /// </summary>
    private static readonly IReadOnlyDictionary<byte, string> AllowedWmi4ReadSubCommands = new Dictionary<byte, string>
    {
        // CC40.exe DCHU_T5.Wrap#28 (RVA 0x2EC0): WMI 4 [0x08] -> Extended capability bitmap bytes [15..25]
        [0x08] = "Extended capability bitmap (Sub-8): CC40 DCHU_T5.Wrap#28",
        // FnKey.exe T54::M387: WMI 4 [0x09] -> Per-mode GPU boost frequency cap table [2..9]
        [0x09] = "GPU per-mode boost clock caps (Sub-9): FnKey T54::M387",
        // CC40.exe DCHU_T5.Wrap#34 (RVA 0x3848): WMI 4 [0x0C] -> Internal display EDID/HWID bytes [8..11]
        [0x0C] = "Internal display EDID/HWID (Sub-12): CC40 DCHU_T5.Wrap#34",
        // CC40.exe DCHU_T5.Wrap#38 (RVA 0x3A68): WMI 4 [0x15] -> GPU MUX current mode [0] & support bitmask [1]
        [0x15] = "GPU MUX state & support mask (Sub-21): CC40 DCHU_T5.Wrap#38",
        // FnKey.exe T166::M1175 (RVA 0x1E894): WMI 4 [0x18] -> FnLock / WinKey / Win-Fn swap status bytes
        [0x18] = "FnLock / WinLock / Swap query (Sub-24): FnKey T166::M1175",
        // CC40.exe M1513 (RVA 0x2C2F0) & M1673 (RVA 0x368C0): WMI 4 [0x1E] -> FlexiCharger status/start/stop & candidate thresholds
        [0x1E] = "FlexiCharger status & thresholds (Sub-30): CC40 M1513/M1673",
        // CC40.exe T98::M429 & M431 (L10453): WMI 4 [0x28] -> Read Fan1(CPU) & Fan2(GPU) MaxRPM and 10-pt curves (0x29 is write)
        [0x28] = "Read Fan1/Fan2 MaxRPM & 10-pt tables (Sub-40): CC40 T98::M429/M431",
        // CC40.exe T98::M430 & M431 (L10524): WMI 4 [0x2A] -> Read Fan3 & Fan4 MaxRPM and 10-pt tables (0x2B is write)
        [0x2A] = "Read Fan3/Fan4 MaxRPM & 10-pt tables (Sub-42): CC40 T98::M430/M431",
    };

    public static void EnsureAllowedDsmReadCommand(int command)
    {
        if (!AllowedDsmReadCommands.ContainsKey(command))
        {
            throw new InvalidOperationException(
                string.Format("Blocked non-allowlisted DSM command {0} (0x{0:X2}). Only proven read-only commands are permitted.", command));
        }
    }

    public static void EnsureAllowedWmi4ReadSubCommand(byte subCommand, int payloadLength)
    {
        if (payloadLength != 1)
        {
            throw new InvalidOperationException(
                string.Format("Blocked WMI 4 Sub-0x{0:X2} with payload length {1}; read queries must have length 1.", subCommand, payloadLength));
        }

        if (!AllowedWmi4ReadSubCommands.ContainsKey(subCommand))
        {
            throw new InvalidOperationException(
                string.Format("Blocked non-allowlisted WMI 4 subcommand 0x{0:X2}. Only proven read-only subcommands are permitted.", subCommand));
        }
    }

    public static IReadOnlyDictionary<int, string> GetAllowedDsmCommands() => AllowedDsmReadCommands;
    public static IReadOnlyDictionary<byte, string> GetAllowedWmi4SubCommands() => AllowedWmi4ReadSubCommands;
}
