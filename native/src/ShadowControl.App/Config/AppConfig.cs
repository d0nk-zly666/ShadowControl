using System.Text.Json.Serialization;

namespace ShadowControl.App.Config;

public sealed class AppConfig
{
    public string Theme { get; set; } = "dark";
    public string CloseAction { get; set; } = "tray";
    public bool AutoStart { get; set; }
    public bool QuietAuto60Hz { get; set; } = true;
    public int PreQuietRefreshHz { get; set; } = 165;
    public bool EcoDisableGpuInQuiet { get; set; }
    public bool BootOverride { get; set; } = true;
    public int LastKeyboardSleepSeconds { get; set; } = 30;
    public int BlueLightLevel { get; set; }

    public Dictionary<string, string> FanSub { get; set; } = CreateDefaultFanSub();
    public Dictionary<string, bool> Slow { get; set; } = CreateDefaultSlow();
    public Dictionary<string, int> AutoOffset { get; set; } = CreateDefaultAutoOffset();
    public Dictionary<string, FanCurvePairConfig> Curves { get; set; } = CreateDefaultCurves();
    public List<FanPresetConfig> FanPresets { get; set; } = [];

    public BatteryConfig Battery { get; set; } = new();
    public AutoConfig Auto { get; set; } = new();

    public static int[] DefaultCurve => [0, 30, 40, 45, 50, 60, 70, 80, 90, 100];

    public static AppConfig CreateDefault() => new();

    public static Dictionary<string, string> CreateDefaultFanSub() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["performance"] = "auto",
        ["entertainment"] = "auto",
        ["quiet"] = "auto",
    };

    public static Dictionary<string, bool> CreateDefaultSlow() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["entertainment"] = true,
        ["quiet"] = true,
    };

    public static Dictionary<string, int> CreateDefaultAutoOffset() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["performance"] = 0,
        ["entertainment"] = 0,
        ["quiet"] = 0,
    };

    public static Dictionary<string, FanCurvePairConfig> CreateDefaultCurves() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["performance"] = new FanCurvePairConfig(),
        ["entertainment"] = new FanCurvePairConfig(),
        ["quiet"] = new FanCurvePairConfig(),
    };

    public void EnsureDefaults()
    {
        Theme = Theme == "light" ? "light" : "dark";
        CloseAction = CloseAction == "exit" ? "exit" : "tray";
        PreQuietRefreshHz = PreQuietRefreshHz == 60 ? 60 : 165;
        LastKeyboardSleepSeconds = LastKeyboardSleepSeconds > 0 ? LastKeyboardSleepSeconds : 30;
        BlueLightLevel = Math.Clamp(BlueLightLevel, 0, 10);

        FanSub ??= CreateDefaultFanSub();
        foreach (string m in new[] { "performance", "entertainment", "quiet" })
        {
            if (!FanSub.TryGetValue(m, out string? sub) || string.IsNullOrWhiteSpace(sub))
            {
                FanSub[m] = "auto";
            }
        }

        Slow ??= CreateDefaultSlow();
        Slow.TryAdd("entertainment", true);
        Slow.TryAdd("quiet", true);

        AutoOffset ??= CreateDefaultAutoOffset();
        foreach (string m in new[] { "performance", "entertainment", "quiet" })
        {
            AutoOffset[m] = AutoOffset.TryGetValue(m, out int off) ? Math.Clamp(off, 0, 100) : 0;
        }

        Curves ??= CreateDefaultCurves();
        foreach (string m in new[] { "performance", "entertainment", "quiet" })
        {
            if (!Curves.TryGetValue(m, out FanCurvePairConfig? pair) || pair is null)
            {
                Curves[m] = new FanCurvePairConfig();
            }
            else
            {
                pair.Normalize();
            }
        }

        FanPresets ??= [];
        Battery ??= new BatteryConfig();
        Battery.Normalize();

        Auto ??= new AutoConfig();
        Auto.Normalize();
    }
}

public sealed class FanCurvePairConfig
{
    [JsonPropertyName("cpu")]
    public int[] Cpu { get; set; } = AppConfig.DefaultCurve;

    [JsonPropertyName("gpu")]
    public int[] Gpu { get; set; } = AppConfig.DefaultCurve;

    public void Normalize()
    {
        Cpu = SanitizeCurve(Cpu);
        Gpu = SanitizeCurve(Gpu);
    }

    public byte[] CpuBytes() => ToBytes(Cpu);
    public byte[] GpuBytes() => ToBytes(Gpu);

    public static byte[] ToBytes(int[]? curve)
    {
        int[] clean = SanitizeCurve(curve);
        var bytes = new byte[10];
        for (int i = 0; i < 10; i++)
        {
            bytes[i] = (byte)clean[i];
        }
        return bytes;
    }

    public static int[] FromBytes(byte[]? raw)
    {
        if (raw is null || raw.Length != 10)
        {
            return (int[])AppConfig.DefaultCurve.Clone();
        }
        var ints = new int[10];
        for (int i = 0; i < 10; i++)
        {
            ints[i] = raw[i];
        }
        return SanitizeCurve(ints);
    }

    public static int[] SanitizeCurve(int[]? raw)
    {
        int[] def = AppConfig.DefaultCurve;
        if (raw is null || raw.Length != 10)
        {
            return (int[])def.Clone();
        }

        var result = new int[10];
        for (int i = 0; i < 10; i++)
        {
            result[i] = Math.Clamp(raw[i], 0, 100);
        }

        result[8] = Math.Clamp(result[8], 90, 100);
        result[9] = 100;

        for (int i = 1; i <= 7; i++)
        {
            if (result[i] < result[i - 1])
            {
                result[i] = result[i - 1];
            }
        }
        for (int i = 7; i >= 0; i--)
        {
            if (result[i] > result[i + 1])
            {
                result[i] = result[i + 1];
            }
        }

        return result;
    }
}

public sealed class FanPresetConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("user")]
    public bool User { get; set; } = true;

    [JsonPropertyName("cpu")]
    public int[] Cpu { get; set; } = AppConfig.DefaultCurve;

    [JsonPropertyName("gpu")]
    public int[] Gpu { get; set; } = AppConfig.DefaultCurve;
}

public sealed class BatteryConfig
{
    public string Mode { get; set; } = "custom";
    public byte SavedStart { get; set; } = 80;
    public byte SavedStop { get; set; } = 90;
    public bool OneTimeFull { get; set; }
    public string PreOneTimeMode { get; set; } = "custom";
    public byte PreOneTimeStart { get; set; } = 80;
    public byte PreOneTimeStop { get; set; } = 90;

    public void Normalize()
    {
        Mode = Mode is "max" or "recommended" or "custom" ? Mode : "custom";
        PreOneTimeMode = PreOneTimeMode is "max" or "recommended" or "custom" ? PreOneTimeMode : "custom";
        if (SavedStart >= SavedStop)
        {
            SavedStart = 80;
            SavedStop = 90;
        }
        if (PreOneTimeStart >= PreOneTimeStop)
        {
            PreOneTimeStart = 80;
            PreOneTimeStop = 90;
        }
    }
}

public sealed class AutoConfig
{
    public bool Enabled { get; set; } = true;
    public int ExitDelaySec { get; set; } = 15;
    public List<AutoRuleConfig> Rules { get; set; } = CreateDefaultRules();
    public List<AutoLogEntry> Logs { get; set; } = [];
    public AutoOnBatteryConfig OnBattery { get; set; } = new();
    public AutoOnAcConfig OnAc { get; set; } = new();

    public static List<AutoRuleConfig> CreateDefaultRules() =>
    [
        new AutoRuleConfig { Id = "r1", Name = "黑神话：悟空", Exe = "b1-Win64-Shipping.exe", Mode = "performance", Fan = "custom", Enabled = true },
        new AutoRuleConfig { Id = "r2", Name = "赛博朋克 2077", Exe = "Cyberpunk2077.exe", Mode = "performance", Fan = "custom", Enabled = true },
        new AutoRuleConfig { Id = "r3", Name = "Blender 3D", Exe = "blender.exe", Mode = "performance", Fan = "auto", Enabled = true },
        new AutoRuleConfig { Id = "r4", Name = "VS Code", Exe = "Code.exe", Mode = "quiet", Fan = "auto", Enabled = false },
    ];

    public void Normalize()
    {
        ExitDelaySec = Math.Clamp(ExitDelaySec, 0, 120);
        Rules ??= CreateDefaultRules();
        Logs ??= [];
        if (Logs.Count > 30)
        {
            Logs.RemoveRange(30, Logs.Count - 30);
        }
        OnBattery ??= new AutoOnBatteryConfig();
        OnAc ??= new AutoOnAcConfig();
    }
}

public sealed class AutoRuleConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("exe")]
    public string Exe { get; set; } = string.Empty;

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "performance";

    [JsonPropertyName("fan")]
    public string Fan { get; set; } = "auto";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}

public sealed class AutoLogEntry
{
    [JsonPropertyName("time")]
    public string Time { get; set; } = string.Empty;

    [JsonPropertyName("event")]
    public string Event { get; set; } = string.Empty;

    [JsonPropertyName("result")]
    public string Result { get; set; } = string.Empty;
}

public sealed class AutoOnBatteryConfig
{
    [JsonPropertyName("quiet")]
    public bool Quiet { get; set; } = true;

    [JsonPropertyName("hz60")]
    public bool Hz60 { get; set; } = true;

    [JsonPropertyName("kbOff")]
    public bool KbOff { get; set; } = true;
}

public sealed class AutoOnAcConfig
{
    [JsonPropertyName("hz165")]
    public bool Hz165 { get; set; } = true;

    [JsonPropertyName("restore")]
    public bool Restore { get; set; } = true;
}
