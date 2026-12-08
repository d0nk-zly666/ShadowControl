using ShadowControl.App.Forms;

namespace ShadowControl.App.Services;

internal static class OsdFactory
{
    public static OsdPayload ForPowerMode(string mode, int refreshHz, string? fanSub = null, string sourceHint = "FN+3")
    {
        string norm = (mode ?? "entertainment").Trim().ToLowerInvariant();
        string eyebrow = string.IsNullOrWhiteSpace(sourceHint) ? "POWER MODE" : $"POWER MODE · {sourceHint}";
        string fanTag = !string.IsNullOrWhiteSpace(fanSub) && fanSub != "auto"
            ? $" · {TelemetryMapper.FanDisplayName(fanSub)}"
            : string.Empty;

        return norm switch
        {
            "performance" => new OsdPayload(
                eyebrow,
                "性能模式",
                $"105 W · {refreshHz} Hz",
                OsdIconKind.PowerPerformance,
                AccentKey: "performance"),
            "quiet" => new OsdPayload(
                eyebrow,
                "安静模式",
                $"低噪 · {refreshHz} Hz",
                OsdIconKind.PowerQuiet,
                AccentKey: "quiet"),
            _ => new OsdPayload(
                eyebrow,
                "娱乐模式",
                $"70 W{fanTag} · {refreshHz} Hz",
                OsdIconKind.PowerEntertainment,
                AccentKey: "entertainment"),
        };
    }

    public static OsdPayload ForFanStrategy(string mode, string subMode, string sourceHint = "FN+1")
    {
        string normMode = (mode ?? "entertainment").Trim().ToLowerInvariant();
        string normSub = (subMode ?? "auto").Trim().ToLowerInvariant();
        string eyebrow = string.IsNullOrWhiteSpace(sourceHint) ? "FAN STRATEGY" : $"FAN STRATEGY · {sourceHint}";
        string badge = normSub switch
        {
            "max" => "5450 RPM",
            "custom" => "10 点曲线",
            "turbo" => "TURBO",
            "iqst" => "IQST",
            "silent" => "静音控速",
            "maxq" => "MAX-Q",
            "antidust" => "除尘自洁",
            _ => "EC 自动",
        };
        string titleLabel = normSub switch
        {
            "silent" => "静音",
            "maxq" => "Max-Q",
            "antidust" => "除尘",
            _ => TelemetryMapper.FanDisplayName(normSub),
        };

        return new OsdPayload(
            eyebrow,
            $"风扇 · {titleLabel}",
            badge,
            OsdIconKind.Fan,
            AccentKey: normMode);
    }

    public static OsdPayload ForRefreshRate(int hz, string mode)
    {
        return new OsdPayload(
            "DISPLAY REFRESH",
            $"面板 · {hz} Hz",
            hz >= 120 ? "高刷电竞" : "节能续航",
            OsdIconKind.Refresh,
            AccentKey: mode);
    }

    public static OsdPayload ForKeyboardBacklight(int brightness0To4, (byte R, byte G, byte B) rgb, string mode, string sourceHint = "KEYBOARD")
    {
        int clamped = Math.Clamp(brightness0To4, 0, 4);
        Color? customAccent = clamped > 0 ? Color.FromArgb(255, rgb.R, rgb.G, rgb.B) : null;
        string title = clamped == 0 ? "键盘背光 · 关闭" : $"键盘背光 · {clamped} 级";
        string badge = clamped == 0 ? "OFF" : $"{clamped * 25}%";

        return new OsdPayload(
            $"BACKLIGHT · {sourceHint}",
            title,
            badge,
            OsdIconKind.Keyboard,
            AccentKey: clamped == 0 ? "neutral" : mode,
            StepCount: 4,
            StepValue: clamped,
            CustomAccent: customAccent);
    }

    public static OsdPayload ForOneTimeFull(bool enabled, byte savedStart, byte savedStop, string mode)
    {
        return new OsdPayload(
            "BATTERY CHARGER",
            enabled ? "临时充满 100%" : "充电阈值保护",
            enabled ? "单次旁路" : $"{savedStart}–{savedStop}%",
            OsdIconKind.Battery,
            AccentKey: mode);
    }

    public static OsdPayload ForPreference(string key, bool enabled, string mode)
    {
        (string eyebrow, string title, OsdIconKind icon) = key switch
        {
            "touchpad" => ("TOUCHPAD", enabled ? "触控板已开启" : "触控板已禁用", OsdIconKind.Touchpad),
            "camera" => ("CAMERA POWER", enabled ? "摄像头已开启" : "摄像头已关闭", OsdIconKind.Camera),
            "airplane" => ("AIRPLANE MODE", enabled ? "飞行模式已开启" : "飞行模式已关闭", OsdIconKind.Airplane),
            "fnLock" => ("FN LOCK", enabled ? "Fn 键锁已开启" : "Fn 键锁已关闭", OsdIconKind.Lock),
            "winLock" => ("WIN KEY LOCK", enabled ? "Win 键已锁定" : "Win 键已解锁", OsdIconKind.Lock),
            "winFnSwap" => ("WIN-FN SWAP", enabled ? "Win-Fn 已互换" : "Win-Fn 已还原", OsdIconKind.Lock),
            _ => ("SYSTEM PREF", key, OsdIconKind.Lock),
        };

        return new OsdPayload(
            eyebrow,
            title,
            enabled ? "ON" : "OFF",
            icon,
            AccentKey: enabled ? mode : "neutral");
    }

    public static OsdPayload ForLockKey(string lockKey, bool enabled, string mode)
    {
        (string eyebrow, string title) = (lockKey ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "caps" => ("CAPS LOCK", enabled ? "大写锁定 · 开启" : "大写锁定 · 关闭"),
            "num" => ("NUM LOCK", enabled ? "数字锁定 · 开启" : "数字锁定 · 关闭"),
            "scroll" => ("SCROLL LOCK", enabled ? "滚动锁定 · 开启" : "滚动锁定 · 关闭"),
            _ => ("KEY LOCK", enabled ? "键锁已开启" : "键锁已关闭"),
        };

        return new OsdPayload(
            eyebrow,
            title,
            enabled ? "ON" : "OFF",
            OsdIconKind.Lock,
            AccentKey: enabled ? mode : "neutral");
    }
}
