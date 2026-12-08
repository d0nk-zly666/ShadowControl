using ShadowControl.Hardware.Interop;
using ShadowControl.Hardware.Models;

namespace ShadowControl.Hardware.Readers;

/// <summary>
/// Strictly read-only CPU utilization and clock telemetry via pdh.dll (PdhAddEnglishCounterW).
/// </summary>
public sealed class CpuTelemetryReader
{
    private const string UtilityCounter = @"\Processor Information(_Total)\% Processor Utility";
    private const string TimeCounter = @"\Processor Information(_Total)\% Processor Time";
    private const string PerfCounter = @"\Processor Information(_Total)\% Processor Performance";
    private const string FreqCounter = @"\Processor Information(_Total)\Processor Frequency";

    public CpuTelemetrySnapshot Read(int sampleIntervalMs = 250)
    {
        nint hQuery = nint.Zero;
        try
        {
            int status = PdhNative.PdhOpenQueryW(nint.Zero, nint.Zero, out hQuery);
            if (status != PdhNative.ErrorSuccess || hQuery == nint.Zero)
            {
                return new CpuTelemetrySnapshot { Available = false, Error = string.Format("PdhOpenQueryW failed: 0x{0:X8}", status) };
            }

            _ = PdhNative.PdhAddEnglishCounterW(hQuery, UtilityCounter, nint.Zero, out nint cUtil);
            _ = PdhNative.PdhAddEnglishCounterW(hQuery, TimeCounter, nint.Zero, out nint cTime);
            _ = PdhNative.PdhAddEnglishCounterW(hQuery, PerfCounter, nint.Zero, out nint cPerf);
            _ = PdhNative.PdhAddEnglishCounterW(hQuery, FreqCounter, nint.Zero, out nint cFreq);

            status = PdhNative.PdhCollectQueryData(hQuery);
            if (status != PdhNative.ErrorSuccess)
            {
                return new CpuTelemetrySnapshot { Available = false, Error = string.Format("Initial PdhCollectQueryData failed: 0x{0:X8}", status) };
            }

            Thread.Sleep(Math.Max(100, sampleIntervalMs));

            status = PdhNative.PdhCollectQueryData(hQuery);
            if (status != PdhNative.ErrorSuccess)
            {
                return new CpuTelemetrySnapshot { Available = false, Error = string.Format("Second PdhCollectQueryData failed: 0x{0:X8}", status) };
            }

            double? util = ReadDouble(cUtil, capAt100: true);
            double? time = ReadDouble(cTime, capAt100: true);
            double? perf = ReadDouble(cPerf, capAt100: false);
            double? baseMhz = ReadDouble(cFreq, capAt100: false);
            double? estMhz = baseMhz > 0 && perf > 0 ? baseMhz.Value * (perf.Value / 100.0) : baseMhz;

            return new CpuTelemetrySnapshot
            {
                Available = true,
                UtilizationPercent = util,
                ProcessorTimePercent = time,
                BaseClockMhz = baseMhz,
                PerformancePercent = perf,
                EstimatedClockMhz = estMhz,
            };
        }
        catch (Exception ex)
        {
            return new CpuTelemetrySnapshot { Available = false, Error = ex.Message };
        }
        finally
        {
            if (hQuery != nint.Zero)
            {
                _ = PdhNative.PdhCloseQuery(hQuery);
            }
        }
    }

    private static double? ReadDouble(nint counter, bool capAt100)
    {
        if (counter == nint.Zero)
        {
            return null;
        }

        uint fmt = capAt100 ? PdhNative.PdhFmtDouble : (PdhNative.PdhFmtDouble | PdhNative.PdhFmtNoCap100);
        int rc = PdhNative.PdhGetFormattedCounterValue(counter, fmt, out _, out PdhNative.PdhFmtCounterValueDouble val);
        return rc == PdhNative.ErrorSuccess ? val.DoubleValue : null;
    }
}
