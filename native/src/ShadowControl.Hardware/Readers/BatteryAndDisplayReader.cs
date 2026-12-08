using System.Runtime.InteropServices;
using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;

namespace ShadowControl.Hardware.Readers;

/// <summary>
/// Strictly read-only Windows display refresh rate enumeration and OS battery/AC reader.
/// </summary>
public sealed class BatteryAndDisplayReader
{
    public (int Width, int Height, int CurrentHz, IReadOnlyList<int> SupportedHz) ReadDisplayModes()
    {
        var cur = new DisplayAndPowerNative.DevModeW
        {
            dmSize = (ushort)Marshal.SizeOf<DisplayAndPowerNative.DevModeW>()
        };

        int width = 0;
        int height = 0;
        int currentHz = 0;
        if (DisplayAndPowerNative.EnumDisplaySettingsW(null, DisplayAndPowerNative.EnumCurrentSettings, ref cur))
        {
            width = (int)cur.dmPelsWidth;
            height = (int)cur.dmPelsHeight;
            currentHz = (int)cur.dmDisplayFrequency;
        }

        var freqs = new SortedSet<int>();
        var mode = new DisplayAndPowerNative.DevModeW
        {
            dmSize = (ushort)Marshal.SizeOf<DisplayAndPowerNative.DevModeW>()
        };

        for (int i = 0; DisplayAndPowerNative.EnumDisplaySettingsW(null, i, ref mode); i++)
        {
            if ((width == 0 || (mode.dmPelsWidth == width && mode.dmPelsHeight == height)) && mode.dmDisplayFrequency > 0)
            {
                freqs.Add((int)mode.dmDisplayFrequency);
            }
        }

        return (width, height, currentHz, freqs.ToArray());
    }

    public BatteryStatusSnapshot ReadBattery()
    {
        DisplayAndPowerNative.GetSystemPowerStatus(out DisplayAndPowerNative.SystemPowerStatus sps);
        uint ntStatus = DisplayAndPowerNative.CallNtPowerInformation(
            DisplayAndPowerNative.SystemBatteryStateInformationLevel,
            nint.Zero,
            0,
            out DisplayAndPowerNative.SystemBatteryState sbs,
            (uint)Marshal.SizeOf<DisplayAndPowerNative.SystemBatteryState>());

        if (ntStatus == 0)
        {
            return new BatteryStatusSnapshot
            {
                AcOnline = sbs.AcOnLine,
                BatteryPresent = sbs.BatteryPresent,
                Charging = sbs.Charging,
                Discharging = sbs.Discharging,
                ChargePercent = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : -1,
                MaxCapacityMwh = sbs.MaxCapacity,
                RemainingCapacityMwh = sbs.RemainingCapacity,
                RateMw = sbs.Rate,
            };
        }

        return new BatteryStatusSnapshot
        {
            AcOnline = sps.ACLineStatus == 1,
            BatteryPresent = sps.BatteryFlag != 128 && sps.BatteryFlag != 255,
            Charging = (sps.BatteryFlag & 8) != 0,
            Discharging = sps.ACLineStatus == 0,
            ChargePercent = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : -1,
        };
    }
}
