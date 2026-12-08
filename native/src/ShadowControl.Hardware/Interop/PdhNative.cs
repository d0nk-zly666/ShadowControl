using System.Runtime.InteropServices;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Pure P/Invoke wrapper for Windows Performance Data Helper (pdh.dll),
/// avoiding System.Diagnostics.PerformanceCounter to preserve clean .NET 8 portability.
/// </summary>
internal static class PdhNative
{
    public const int ErrorSuccess = 0;
    public const uint PdhFmtDouble = 0x00000200;
    public const uint PdhFmtNoCap100 = 0x00008000;

    [StructLayout(LayoutKind.Sequential)]
    public struct PdhFmtCounterValueDouble
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern int PdhOpenQueryW(nint szDataSource, nint dwUserData, out nint phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern int PdhAddEnglishCounterW(nint hQuery, string szFullCounterPath, nint dwUserData, out nint phCounter);

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern int PdhCollectQueryData(nint hQuery);

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern int PdhGetFormattedCounterValue(
        nint hCounter,
        uint dwFormat,
        out uint lpdwType,
        out PdhFmtCounterValueDouble pValue);

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern int PdhCloseQuery(nint hQuery);
}
