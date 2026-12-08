using System.Runtime.InteropServices;

namespace ShadowControl.Hardware.Interop;

/// <summary>
/// Strictly read-only P/Invoke bindings for NVIDIA Management Library (nvml.dll).
/// Targets system nvml.dll (with System32 fallback). No write/limit-set APIs are imported.
/// </summary>
internal static class NvmlNative
{
    public const int NvmlSuccess = 0;
    public const int NvmlTemperatureGpu = 0;
    public const int NvmlClockGraphics = 0;
    public const int NvmlClockSm = 1;
    public const int NvmlClockMem = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlInitV2Delegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlShutdownDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetCountV2Delegate(out uint deviceCount);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetHandleByIndexV2Delegate(uint index, out nint device);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetNameDelegate(nint device, [Out] byte[] name, uint length);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetTemperatureDelegate(nint device, int sensorType, out uint temp);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetPowerUsageDelegate(nint device, out uint powerMilliWatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetPowerManagementLimitDelegate(nint device, out uint limitMilliWatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetPowerManagementLimitConstraintsDelegate(nint device, out uint minLimitMilliWatts, out uint maxLimitMilliWatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetPowerManagementDefaultLimitDelegate(nint device, out uint defaultLimitMilliWatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetEnforcedPowerLimitDelegate(nint device, out uint enforcedLimitMilliWatts);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetClockInfoDelegate(nint device, int clockType, out uint clockMhz);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetMaxClockInfoDelegate(nint device, int clockType, out uint clockMhz);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int NvmlDeviceGetUtilizationRatesDelegate(nint device, out NvmlUtilization utilization);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate nint NvmlErrorStringDelegate(int result);

    public static nint LoadNvml()
    {
        if (NativeLibrary.TryLoad("nvml.dll", out nint handle))
        {
            return handle;
        }

        string sysPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        if (File.Exists(sysPath) && NativeLibrary.TryLoad(sysPath, out handle))
        {
            return handle;
        }

        throw new DllNotFoundException("Failed to locate nvml.dll in standard search paths or System32.");
    }
}
