using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;
using ShadowControl.Hardware.Services;

namespace ShadowControl.Hardware.Readers;

/// <summary>
/// Strictly read-only NVIDIA GPU telemetry via nvml.dll.
/// </summary>
public sealed class GpuTelemetryReader
{
    public GpuTelemetrySnapshot Read()
    {
        nint nvml = nint.Zero;
        try
        {
            nvml = NvmlNative.LoadNvml();

            var init = GetFunc<NvmlNative.NvmlInitV2Delegate>(nvml, "nvmlInit_v2");
            var shutdown = GetFunc<NvmlNative.NvmlShutdownDelegate>(nvml, "nvmlShutdown");
            var getCount = GetFunc<NvmlNative.NvmlDeviceGetCountV2Delegate>(nvml, "nvmlDeviceGetCount_v2");
            var getHandle = GetFunc<NvmlNative.NvmlDeviceGetHandleByIndexV2Delegate>(nvml, "nvmlDeviceGetHandleByIndex_v2");
            var getName = GetFunc<NvmlNative.NvmlDeviceGetNameDelegate>(nvml, "nvmlDeviceGetName");
            var getTemp = GetFunc<NvmlNative.NvmlDeviceGetTemperatureDelegate>(nvml, "nvmlDeviceGetTemperature");
            var getPower = GetFunc<NvmlNative.NvmlDeviceGetPowerUsageDelegate>(nvml, "nvmlDeviceGetPowerUsage");
            var getLimit = GetFunc<NvmlNative.NvmlDeviceGetPowerManagementLimitDelegate>(nvml, "nvmlDeviceGetPowerManagementLimit");
            var getConstraints = GetFunc<NvmlNative.NvmlDeviceGetPowerManagementLimitConstraintsDelegate>(nvml, "nvmlDeviceGetPowerManagementLimitConstraints");
            var getDefaultLimit = GetFunc<NvmlNative.NvmlDeviceGetPowerManagementDefaultLimitDelegate>(nvml, "nvmlDeviceGetPowerManagementDefaultLimit");
            var getEnforced = GetFunc<NvmlNative.NvmlDeviceGetEnforcedPowerLimitDelegate>(nvml, "nvmlDeviceGetEnforcedPowerLimit");
            var getClock = GetFunc<NvmlNative.NvmlDeviceGetClockInfoDelegate>(nvml, "nvmlDeviceGetClockInfo");
            var getMaxClock = GetFunc<NvmlNative.NvmlDeviceGetMaxClockInfoDelegate>(nvml, "nvmlDeviceGetMaxClockInfo");
            var getUtil = GetFunc<NvmlNative.NvmlDeviceGetUtilizationRatesDelegate>(nvml, "nvmlDeviceGetUtilizationRates");

            int rc = init();
            if (rc != NvmlNative.NvmlSuccess)
            {
                return new GpuTelemetrySnapshot { Available = false, Error = string.Format("nvmlInit_v2 failed: {0}", rc) };
            }

            try
            {
                rc = getCount(out uint count);
                if (rc != NvmlNative.NvmlSuccess || count == 0)
                {
                    return new GpuTelemetrySnapshot { Available = false, Error = string.Format("No NVML GPU found (rc={0}, count={1}).", rc, count) };
                }

                rc = getHandle(0, out nint dev);
                if (rc != NvmlNative.NvmlSuccess || dev == nint.Zero)
                {
                    return new GpuTelemetrySnapshot { Available = false, Error = string.Format("nvmlDeviceGetHandleByIndex_v2 failed: {0}", rc) };
                }

                var nameBuf = new byte[96];
                string gpuName = getName(dev, nameBuf, (uint)nameBuf.Length) == NvmlNative.NvmlSuccess
                    ? Encoding.UTF8.GetString(nameBuf).TrimEnd('\0')
                    : "NVIDIA GPU";

                _ = getTemp(dev, NvmlNative.NvmlTemperatureGpu, out uint tempC);
                _ = getPower(dev, out uint powerMw);
                int limitRc = getLimit(dev, out uint limitMw);
                int enforcedRc = getEnforced(dev, out uint enforcedMw);
                int defaultRc = getDefaultLimit(dev, out uint defaultMw);
                int constrRc = getConstraints(dev, out uint minMw, out uint maxMw);
                _ = getClock(dev, NvmlNative.NvmlClockGraphics, out uint gfxClock);
                _ = getMaxClock(dev, NvmlNative.NvmlClockGraphics, out uint maxGfxClock);
                _ = getClock(dev, NvmlNative.NvmlClockMem, out uint memClock);
                _ = getUtil(dev, out NvmlNative.NvmlUtilization util);

                return new GpuTelemetrySnapshot
                {
                    Available = true,
                    Name = gpuName,
                    TemperatureC = (int)tempC,
                    PowerDrawWatts = powerMw / 1000.0,
                    PowerLimitWatts = limitRc == NvmlNative.NvmlSuccess ? limitMw / 1000.0 : null,
                    EnforcedPowerLimitWatts = enforcedRc == NvmlNative.NvmlSuccess ? enforcedMw / 1000.0 : null,
                    DefaultPowerLimitWatts = defaultRc == NvmlNative.NvmlSuccess ? defaultMw / 1000.0 : null,
                    MinPowerLimitWatts = constrRc == NvmlNative.NvmlSuccess ? minMw / 1000.0 : null,
                    MaxPowerLimitWatts = constrRc == NvmlNative.NvmlSuccess ? maxMw / 1000.0 : null,
                    GraphicsClockMhz = (int)gfxClock,
                    MaxGraphicsClockMhz = (int)maxGfxClock,
                    MemoryClockMhz = (int)memClock,
                    UtilizationGpuPercent = (int)util.Gpu,
                    UtilizationMemoryPercent = (int)util.Memory,
                };
            }
            finally
            {
                _ = shutdown();
            }
        }
        catch (Exception ex)
        {
            return new GpuTelemetrySnapshot { Available = false, Error = ex.Message };
        }
        finally
        {
            if (nvml != nint.Zero)
            {
                NativeLibrary.Free(nvml);
            }
        }
    }

    public IReadOnlyList<GpuProcessInfo> ReadRunningProcesses()
    {
        nint nvml = nint.Zero;
        try
        {
            nvml = NvmlNative.LoadNvml();
            var init = GetFunc<NvmlNative.NvmlInitV2Delegate>(nvml, "nvmlInit_v2");
            var shutdown = GetFunc<NvmlNative.NvmlShutdownDelegate>(nvml, "nvmlShutdown");
            var getCount = GetFunc<NvmlNative.NvmlDeviceGetCountV2Delegate>(nvml, "nvmlDeviceGetCount_v2");
            var getHandle = GetFunc<NvmlNative.NvmlDeviceGetHandleByIndexV2Delegate>(nvml, "nvmlDeviceGetHandleByIndex_v2");
            var getGfxProcs = GetFunc<PeripheralNative.NvmlDeviceGetRunningProcessesV3Delegate>(nvml, "nvmlDeviceGetGraphicsRunningProcesses_v3");
            var getCompProcs = GetFunc<PeripheralNative.NvmlDeviceGetRunningProcessesV3Delegate>(nvml, "nvmlDeviceGetComputeRunningProcesses_v3");
            var getProcName = GetFunc<PeripheralNative.NvmlSystemGetProcessNameDelegate>(nvml, "nvmlSystemGetProcessName");

            if (init() != NvmlNative.NvmlSuccess)
            {
                return Array.Empty<GpuProcessInfo>();
            }

            try
            {
                if (getCount(out uint devCount) != NvmlNative.NvmlSuccess || devCount == 0 ||
                    getHandle(0, out nint dev) != NvmlNative.NvmlSuccess || dev == nint.Zero)
                {
                    return Array.Empty<GpuProcessInfo>();
                }

                Dictionary<uint, long> pdhVramByPid = ReadPdhGpuProcessMemoryBytes();
                var merged = new Dictionary<uint, ulong>();

                CollectProcesses(getGfxProcs, dev, merged);
                CollectProcesses(getCompProcs, dev, merged);

                var list = new List<GpuProcessInfo>(merged.Count);
                var nameBuf = new byte[260];
                foreach (var kv in merged)
                {
                    uint pid = kv.Key;
                    string procName = ResolveProcessShortName(pid, getProcName, nameBuf);

                    double vramMb = 0.0;
                    if (kv.Value != ulong.MaxValue && kv.Value < (1UL << 40))
                    {
                        vramMb = Math.Round(kv.Value / (1024.0 * 1024.0), 1);
                    }
                    else if (pdhVramByPid.TryGetValue(pid, out long pdhBytes) && pdhBytes > 0)
                    {
                        vramMb = Math.Round(pdhBytes / (1024.0 * 1024.0), 1);
                    }

                    list.Add(new GpuProcessInfo(pid, procName, vramMb));
                }

                return list
                    .OrderByDescending(p => p.VramMb)
                    .ThenBy(p => p.Pid)
                    .ToArray();
            }
            finally
            {
                _ = shutdown();
            }
        }
        catch
        {
            return Array.Empty<GpuProcessInfo>();
        }
        finally
        {
            if (nvml != nint.Zero)
            {
                NativeLibrary.Free(nvml);
            }
        }
    }

    private static void CollectProcesses(
        PeripheralNative.NvmlDeviceGetRunningProcessesV3Delegate queryFn,
        nint dev,
        Dictionary<uint, ulong> merged)
    {
        uint count = 64;
        var infos = new PeripheralNative.NvmlProcessInfoV2[count];
        int rc = queryFn(dev, ref count, infos);
        if (rc == 7 && count > 0) // NVML_ERROR_INSUFFICIENT_SIZE
        {
            infos = new PeripheralNative.NvmlProcessInfoV2[count];
            rc = queryFn(dev, ref count, infos);
        }

        if (rc != NvmlNative.NvmlSuccess)
        {
            return;
        }

        for (int i = 0; i < count && i < infos.Length; i++)
        {
            uint pid = infos[i].Pid;
            if (pid == 0) continue;

            ulong mem = infos[i].UsedGpuMemory;
            if (!merged.TryGetValue(pid, out ulong existing) ||
                (existing == ulong.MaxValue && mem != ulong.MaxValue) ||
                (mem != ulong.MaxValue && mem < (1UL << 40) && mem > existing))
            {
                merged[pid] = mem;
            }
        }
    }

    private static string ResolveProcessShortName(
        uint pid,
        PeripheralNative.NvmlSystemGetProcessNameDelegate getProcName,
        byte[] nameBuf)
    {
        Array.Clear(nameBuf, 0, nameBuf.Length);
        if (getProcName(pid, nameBuf, (uint)nameBuf.Length) == NvmlNative.NvmlSuccess)
        {
            int nul = Array.IndexOf(nameBuf, (byte)0);
            string full = Encoding.UTF8.GetString(nameBuf, 0, nul >= 0 ? nul : nameBuf.Length).Trim();
            if (!string.IsNullOrEmpty(full))
            {
                return Path.GetFileName(full);
            }
        }

        try
        {
            using Process p = Process.GetProcessById((int)pid);
            return p.ProcessName + ".exe";
        }
        catch
        {
            return string.Format("pid_{0}.exe", pid);
        }
    }

    private static Dictionary<uint, long> ReadPdhGpuProcessMemoryBytes()
    {
        var result = new Dictionary<uint, long>();
        nint hQuery = nint.Zero;
        try
        {
            if (PdhNative.PdhOpenQueryW(nint.Zero, nint.Zero, out hQuery) != PeripheralNative.PdhSuccess || hQuery == nint.Zero)
            {
                return result;
            }

            if (PdhNative.PdhAddEnglishCounterW(hQuery, @"\GPU Process Memory(*)\Local Usage", nint.Zero, out nint hCounter) != PeripheralNative.PdhSuccess ||
                hCounter == nint.Zero)
            {
                return result;
            }

            if (PdhNative.PdhCollectQueryData(hQuery) != PeripheralNative.PdhSuccess)
            {
                return result;
            }

            uint bufSize = 0;
            int rc = PeripheralNative.PdhGetFormattedCounterArrayW(hCounter, PeripheralNative.PdhFmtLarge, ref bufSize, out uint itemCount, nint.Zero);
            if (rc != PeripheralNative.PdhMoreData || bufSize == 0)
            {
                return result;
            }

            nint buffer = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                rc = PeripheralNative.PdhGetFormattedCounterArrayW(hCounter, PeripheralNative.PdhFmtLarge, ref bufSize, out itemCount, buffer);
                if (rc != PeripheralNative.PdhSuccess)
                {
                    return result;
                }

                int stride = Marshal.SizeOf<PeripheralNative.PdhFmtCounterValueItemLarge>();
                for (int i = 0; i < itemCount; i++)
                {
                    var item = Marshal.PtrToStructure<PeripheralNative.PdhFmtCounterValueItemLarge>(buffer + i * stride);
                    if (item.SzName == nint.Zero || item.LargeValue <= 0) continue;

                    string? instName = Marshal.PtrToStringUni(item.SzName);
                    if (string.IsNullOrEmpty(instName)) continue;

                    Match m = Regex.Match(instName, @"^pid_(\d+)_");
                    if (m.Success && uint.TryParse(m.Groups[1].Value, out uint pid))
                    {
                        result[pid] = result.TryGetValue(pid, out long prev) ? prev + item.LargeValue : item.LargeValue;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            // Ignore PDH fallback failures cleanly
        }
        finally
        {
            if (hQuery != nint.Zero)
            {
                _ = PdhNative.PdhCloseQuery(hQuery);
            }
        }

        return result;
    }

    private static T GetFunc<T>(nint module, string exportName) where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, exportName));
    }
}
