using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ShadowControl.App.Config;
using ShadowControl.Hardware.Services;

namespace ShadowControl.App.Services;

internal interface IHostWindowActions
{
    bool IsWindowVisible { get; }
    void BeginWindowDrag();
    void MinimizeToTray();
    void CloseOrHideWindow();
    Task<T> InvokeOnUiThreadAsync<T>(Func<T> action);
    void PostJsonMessage(object message);
}

/// <summary>
/// Routes all WebView2 JSON RPC messages defined in BRIDGE_SPEC.md Section 3.3.
/// </summary>
internal sealed class RpcBridgeRouter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly AppHostController _controller;
    private readonly IHostWindowActions _window;

    public event Action? AppInitCompleted;

    public RpcBridgeRouter(AppHostController controller, IHostWindowActions window)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public string SerializeJson(object obj) => JsonSerializer.Serialize(obj, JsonOptions);

    public async Task HandleRawMessageAsync(string rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return;
        }

        string reqId = string.Empty;
        string cmd = string.Empty;
        JsonElement payload = default;
        bool hasPayload = false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawMessage);
            JsonElement root = doc.RootElement;

            // If postMessage passed a JSON-encoded string inside WebMessageReceivedAsJson, unwrap once
            if (root.ValueKind == JsonValueKind.String)
            {
                string? inner = root.GetString();
                if (string.IsNullOrWhiteSpace(inner))
                {
                    return;
                }
                using JsonDocument innerDoc = JsonDocument.Parse(inner);
                ParseEnvelope(innerDoc.RootElement, out reqId, out cmd, out payload, out hasPayload);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                ParseEnvelope(root, out reqId, out cmd, out payload, out hasPayload);
            }
            else
            {
                return;
            }
        }
        catch (Exception ex)
        {
            SendResponse(reqId, ok: false, $"JSON 请求格式错误：{ex.Message}", new { });
            return;
        }

        if (string.IsNullOrWhiteSpace(cmd))
        {
            return;
        }

        // Fast synchronous UI-thread window gestures
        switch (cmd)
        {
            case "window.drag":
                _ = await _window.InvokeOnUiThreadAsync(() =>
                {
                    _window.BeginWindowDrag();
                    return true;
                });
                if (!string.IsNullOrEmpty(reqId))
                {
                    SendResponse(reqId, ok: true, string.Empty, new { });
                }
                return;

            case "window.minimize":
                _ = await _window.InvokeOnUiThreadAsync(() =>
                {
                    _window.MinimizeToTray();
                    return true;
                });
                if (!string.IsNullOrEmpty(reqId))
                {
                    SendResponse(reqId, ok: true, "已隐藏至系统托盘", new { });
                }
                return;

            case "window.close":
                if (!string.IsNullOrEmpty(reqId))
                {
                    SendResponse(reqId, ok: true, string.Empty, new { });
                }
                _ = await _window.InvokeOnUiThreadAsync(() =>
                {
                    _window.CloseOrHideWindow();
                    return true;
                });
                return;
        }

        // Dispatch hardware & file dialog commands off the UI thread (marshaling only file dialogs back to STA UI)
        try
        {
            (CommandResult res, object? data) = await Task.Run(() => DispatchCommandAsync(cmd, hasPayload ? payload : null));
            SendResponse(reqId, res.Ok, res.Message, data ?? new { });
        }
        catch (Exception ex)
        {
            SendResponse(reqId, ok: false, $"命令执行异常 ({cmd})：{ex.Message}", new { });
        }
    }

    private async Task<(CommandResult Result, object? Data)> DispatchCommandAsync(string cmd, JsonElement? payload)
    {
        bool vis = _window.IsWindowVisible;

        switch (cmd)
        {
            case "app.init":
            {
                object snapshot = _controller.CaptureAndPublishTelemetry(windowVisible: true, publishEvent: true)
                    ?? new { };
                AppInitCompleted?.Invoke();
                return (new CommandResult(true, "已同步实机状态"), snapshot);
            }

            case "app.openStockCC":
                return (_controller.OpenStockControlCenter(), null);

            case "app.saveSettings":
            {
                bool? autoStart = TryGetBool(payload, "autoStart") ?? TryGetBool(payload, "autostart");
                string? closeAction = TryGetString(payload, "closeAction");
                string? theme = TryGetString(payload, "theme");
                return (_controller.SaveAppSettings(autoStart, closeAction, theme, vis), null);
            }

            case "app.resetAll":
                return (_controller.ResetAllSettings(vis), null);

            case "power.setMode":
            {
                string mode = TryGetString(payload, "mode") ?? string.Empty;
                return (_controller.SetPowerModeAndSync(mode, vis), null);
            }

            case "fan.setStrategy":
            {
                string? mode = TryGetString(payload, "mode");
                string subMode = TryGetString(payload, "subMode") ?? "auto";
                bool? silent = TryGetBool(payload, "silent");
                int? autoOffset = TryGetInt(payload, "autoOffset");
                return (_controller.SetFanStrategyAndSync(mode, subMode, silent, autoOffset, vis), null);
            }

            case "fan.applyCurve":
            {
                string? mode = TryGetString(payload, "mode");
                if (!TryGetByteArray(payload, "cpu", 10, out byte[] cpu) ||
                    !TryGetByteArray(payload, "gpu", 10, out byte[] gpu))
                {
                    return (new CommandResult(false, "风扇曲线必须包含 10 个 0..100% 的 CPU 与 GPU 节点", "INVALID_CURVE_ARRAY"), null);
                }
                return (_controller.ApplyCustomCurveAndSync(mode, cpu, gpu, vis), null);
            }

            case "fan.savePresets":
            {
                var presets = new List<FanPresetConfig>();
                if (payload.HasValue && payload.Value.TryGetProperty("presets", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in arr.EnumerateArray())
                    {
                        FanPresetConfig? parsed = JsonSerializer.Deserialize<FanPresetConfig>(item.GetRawText(), JsonOptions);
                        if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.Name))
                        {
                            parsed.Cpu = FanCurvePairConfig.SanitizeCurve(parsed.Cpu);
                            parsed.Gpu = FanCurvePairConfig.SanitizeCurve(parsed.Gpu);
                            presets.Add(parsed);
                        }
                    }
                }
                _controller.SaveFanPresets(presets, vis);
                return (new CommandResult(true, "曲线预设已保存"), new { presets });
            }

            case "fan.importXml":
                return await HandleFanImportXmlAsync(payload, vis);

            case "fan.exportXml":
                return await HandleFanExportXmlAsync(payload);

            case "fan.resetDefault":
            {
                bool allModes = TryGetBool(payload, "allModes") ?? false;
                string? targetMode = TryGetString(payload, "mode");
                return (_controller.ResetFanToAutoAndSync(allModes, targetMode, vis), null);
            }

            case "gpu.setMux":
            {
                string mux = TryGetString(payload, "mux") ?? string.Empty;
                return (_controller.SetMuxAndSync(mux, vis), null);
            }

            case "gpu.setRefresh":
            {
                int? hz = TryGetInt(payload, "hz");
                bool? quietAuto = TryGetBool(payload, "quietAuto60Hz");
                return (_controller.SetRefreshRateAndSync(hz, quietAuto, vis), null);
            }

            case "gpu.setEcoDisable":
            {
                bool disable = TryGetBool(payload, "disable") ?? false;
                return (_controller.SetGpuEcoDisableAndSync(disable, vis), null);
            }

            case "gpu.recover":
                return (_controller.RecoverGpuAndSync(vis), null);

            case "gpu.killProc":
            {
                int pid = TryGetInt(payload, "pid") ?? -1;
                if (pid < 0)
                {
                    return (new CommandResult(false, "无效的进程 PID", "INVALID_PID"), null);
                }
                return (_controller.KillGpuProcessAndSync((uint)pid, vis), null);
            }

            case "gpu.setOffset":
            {
                int coreMhz = TryGetInt(payload, "coreMhz") ?? 0;
                int memMhz = TryGetInt(payload, "memMhz") ?? 0;
                return (_controller.SetGpuOffsetAndSync(coreMhz, memMhz, vis), null);
            }

            case "battery.setPolicy":
            {
                string mode = TryGetString(payload, "mode") ?? "custom";
                int start = Math.Clamp(TryGetInt(payload, "start") ?? 80, 0, 100);
                int stop = Math.Clamp(TryGetInt(payload, "stop") ?? 90, 0, 100);
                return (_controller.SetBatteryPolicyAndSync(mode, (byte)start, (byte)stop, vis), null);
            }

            case "battery.setOneTimeFull":
            {
                bool enabled = TryGetBool(payload, "enabled") ?? false;
                return (_controller.SetOneTimeFullAndSync(enabled, vis), null);
            }

            case "kb.setBacklight":
            {
                byte r = 200, g = 0, b = 0;
                if (payload.HasValue && payload.Value.TryGetProperty("color", out JsonElement cArr) &&
                    cArr.ValueKind == JsonValueKind.Array && cArr.GetArrayLength() >= 3)
                {
                    r = (byte)Math.Clamp(cArr[0].GetInt32(), 0, 255);
                    g = (byte)Math.Clamp(cArr[1].GetInt32(), 0, 255);
                    b = (byte)Math.Clamp(cArr[2].GetInt32(), 0, 255);
                }

                int brightness = TryGetInt(payload, "brightness") ?? _controller.CurrentKbBrightness;
                int sleep = TryGetInt(payload, "sleep") ?? _controller.CurrentKbSleepSeconds;
                bool sleepEnabled = TryGetBool(payload, "sleepEnabled") ?? (sleep > 0);
                bool bootOverride = TryGetBool(payload, "bootOverride") ?? _controller.Config.BootOverride;
                return (_controller.SetKeyboardBacklightAndSync(r, g, b, brightness, sleep, sleepEnabled, bootOverride, vis), null);
            }

            case "prefs.set":
            {
                string key = TryGetString(payload, "key") ?? string.Empty;
                bool enabled = TryGetBool(payload, "enabled") ?? false;
                return (_controller.SetPreferenceAndSync(key, enabled, vis), null);
            }

            case "prefs.setSlider":
            {
                string key = TryGetString(payload, "key") ?? string.Empty;
                int val = TryGetInt(payload, "value") ?? 0;
                bool? muted = TryGetBool(payload, "muted");
                return (_controller.SetSliderAndSync(key, val, muted, vis), null);
            }

            case "flexikey.saveState":
            {
                if (payload.HasValue && payload.Value.TryGetProperty("state", out JsonElement stateEl))
                {
                    _controller.SaveFlexiKeyState(stateEl);
                    return (new CommandResult(true, "FlexiKey 配置已保存"), null);
                }
                return (new CommandResult(false, "缺少 FlexiKey state 字段", "MISSING_STATE"), null);
            }

            case "flexikey.importXml":
                return await HandleFlexiKeyImportXmlAsync();

            case "flexikey.exportXml":
                return await HandleFlexiKeyExportXmlAsync(payload);

            case "auto.saveConfig":
                return HandleAutoSaveConfig(payload, vis);

            case "auto.pickExe":
                return await HandleAutoPickExeAsync();

            default:
                return (new CommandResult(false, $"不支持的命令：{cmd}", "UNKNOWN_CMD"), null);
        }
    }

    private async Task<(CommandResult Result, object? Data)> HandleFanImportXmlAsync(JsonElement? payload, bool vis)
    {
        string? inlineXml = TryGetString(payload, "xml");
        if (!string.IsNullOrWhiteSpace(inlineXml))
        {
            (CommandResult res, _) = _controller.ImportFanCurvesXmlAndApply(inlineXml, vis);
            return (res, new { xml = inlineXml, curves = _controller.Config.Curves });
        }

        string? selectedPath = await _window.InvokeOnUiThreadAsync(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "导入风扇曲线配置 (profile_Fan.xml)",
                Filter = "风扇配置 XML (*.xml)|*.xml|所有文件 (*.*)|*.*",
                FileName = "profile_Fan.xml",
                InitialDirectory = Directory.Exists(@"C:\ComboKey")
                    ? @"C:\ComboKey"
                    : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return (new CommandResult(true, string.Empty), new { cancelled = true });
        }

        string xmlContent = await File.ReadAllTextAsync(selectedPath, Encoding.UTF8);
        (CommandResult importRes, _) = _controller.ImportFanCurvesXmlAndApply(xmlContent, vis);
        return (importRes, new { path = selectedPath, xml = xmlContent, curves = _controller.Config.Curves });
    }

    private async Task<(CommandResult Result, object? Data)> HandleFanExportXmlAsync(JsonElement? payload)
    {
        string xml = _controller.ExportCurrentFanCurvesXml();
        if (payload.HasValue && payload.Value.TryGetProperty("curves", out JsonElement curvesEl) && curvesEl.ValueKind == JsonValueKind.Object)
        {
            var customMap = new Dictionary<string, (byte[] Cpu, byte[] Gpu)>(StringComparer.OrdinalIgnoreCase);
            foreach (string mk in new[] { "quiet", "performance", "entertainment" })
            {
                if (curvesEl.TryGetProperty(mk, out JsonElement pairEl) &&
                    TryGetByteArray(pairEl, "cpu", 10, out byte[] c) &&
                    TryGetByteArray(pairEl, "gpu", 10, out byte[] g))
                {
                    customMap[mk] = (c, g);
                }
            }
            if (customMap.Count > 0)
            {
                xml = _controller.Hardware.ExportFanProfileXml(customMap);
            }
        }
        string? savePath = await _window.InvokeOnUiThreadAsync(() =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = "导出风扇曲线配置 (profile_Fan.xml)",
                Filter = "风扇配置 XML (*.xml)|*.xml|所有文件 (*.*)|*.*",
                FileName = "profile_Fan.xml",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(savePath))
        {
            return (new CommandResult(true, string.Empty), new { cancelled = true, xml });
        }

        await File.WriteAllTextAsync(savePath, xml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (new CommandResult(true, $"已导出至 {Path.GetFileName(savePath)}"), new { path = savePath, xml });
    }

    private async Task<(CommandResult Result, object? Data)> HandleFlexiKeyImportXmlAsync()
    {
        string? selectedPath = await _window.InvokeOnUiThreadAsync(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "导入 FlexiKey 宏配置 XML",
                Filter = "FlexiKey XML (*.xml)|*.xml|所有文件 (*.*)|*.*",
                FileName = "profile.xml",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return (new CommandResult(true, string.Empty), new { cancelled = true });
        }

        string xml = await File.ReadAllTextAsync(selectedPath, Encoding.UTF8);
        return (new CommandResult(true, $"已导入 {Path.GetFileName(selectedPath)}"), new { path = selectedPath, xml });
    }

    private async Task<(CommandResult Result, object? Data)> HandleFlexiKeyExportXmlAsync(JsonElement? payload)
    {
        string xml = TryGetString(payload, "xml") ?? _controller.BuildFallbackFlexiKeyXml();
        string? profileName = TryGetString(payload, "profileName");
        string defaultName = TryGetString(payload, "fileName")
            ?? (!string.IsNullOrWhiteSpace(profileName) ? $"{SanitizeFileName(profileName)}.xml" : "profile.xml");

        string? savePath = await _window.InvokeOnUiThreadAsync(() =>
        {
            using var dlg = new SaveFileDialog
            {
                Title = "导出 FlexiKey 宏配置 XML",
                Filter = "FlexiKey XML (*.xml)|*.xml|所有文件 (*.*)|*.*",
                FileName = defaultName,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(savePath))
        {
            return (new CommandResult(true, string.Empty), new { cancelled = true, xml });
        }

        await File.WriteAllTextAsync(savePath, xml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return (new CommandResult(true, $"已导出至 {Path.GetFileName(savePath)}"), new { path = savePath });
    }

    private (CommandResult Result, object? Data) HandleAutoSaveConfig(JsonElement? payload, bool vis)
    {
        bool? enabled = TryGetBool(payload, "enabled");
        int? exitDelay = TryGetInt(payload, "exitDelaySec") ?? TryGetInt(payload, "exitDelay");

        List<AutoRuleConfig>? rules = null;
        if (payload.HasValue && payload.Value.TryGetProperty("rules", out JsonElement rulesEl) && rulesEl.ValueKind == JsonValueKind.Array)
        {
            rules = [];
            foreach (JsonElement r in rulesEl.EnumerateArray())
            {
                string id = TryGetString(r, "id") ?? ("r" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                string exe = TryGetString(r, "exe") ?? TryGetString(r, "proc") ?? string.Empty;
                string name = TryGetString(r, "name") ?? TryGetString(r, "label") ?? Path.GetFileNameWithoutExtension(exe);
                string mode = TryGetString(r, "mode") ?? "performance";
                string fan = TryGetString(r, "fan") ?? "auto";
                bool ruleEnabled = TryGetBool(r, "enabled") ?? true;

                if (!string.IsNullOrWhiteSpace(exe))
                {
                    rules.Add(new AutoRuleConfig
                    {
                        Id = id,
                        Name = name,
                        Exe = exe,
                        Mode = mode,
                        Fan = fan,
                        Enabled = ruleEnabled,
                    });
                }
            }
        }

        AutoOnBatteryConfig? onBat = null;
        if (payload.HasValue && payload.Value.TryGetProperty("onBattery", out JsonElement batEl) && batEl.ValueKind == JsonValueKind.Object)
        {
            onBat = new AutoOnBatteryConfig
            {
                Quiet = TryGetBool(batEl, "quiet") ?? TryGetBool(batEl, "quietMode") ?? true,
                Hz60 = TryGetBool(batEl, "hz60") ?? TryGetBool(batEl, "refresh60") ?? true,
                KbOff = TryGetBool(batEl, "kbOff") ?? true,
            };
        }

        AutoOnAcConfig? onAc = null;
        JsonElement? acSource = null;
        if (payload.HasValue)
        {
            if (payload.Value.TryGetProperty("onAc", out JsonElement ac1) && ac1.ValueKind == JsonValueKind.Object)
            {
                acSource = ac1;
            }
            else if (payload.Value.TryGetProperty("onAC", out JsonElement ac2) && ac2.ValueKind == JsonValueKind.Object)
            {
                acSource = ac2;
            }
        }

        if (acSource.HasValue)
        {
            onAc = new AutoOnAcConfig
            {
                Hz165 = TryGetBool(acSource.Value, "hz165") ?? TryGetBool(acSource.Value, "restoreRefresh165") ?? true,
                Restore = TryGetBool(acSource.Value, "restore") ?? TryGetBool(acSource.Value, "restoreMode") ?? true,
            };
        }

        _controller.UpdateAutoConfig(enabled, exitDelay, rules, onBat, onAc, vis);
        return (new CommandResult(true, "自动场景规则已保存"), null);
    }

    private async Task<(CommandResult Result, object? Data)> HandleAutoPickExeAsync()
    {
        string? selectedPath = await _window.InvokeOnUiThreadAsync(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择游戏或应用程序 (.exe)",
                Filter = "可执行程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
                CheckFileExists = true,
            };
            return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
        });

        if (string.IsNullOrWhiteSpace(selectedPath))
        {
            return (new CommandResult(true, string.Empty), new { cancelled = true });
        }

        string exeName = Path.GetFileName(selectedPath);
        string friendlyName = Path.GetFileNameWithoutExtension(selectedPath);
        try
        {
            string? desc = FileVersionInfo.GetVersionInfo(selectedPath).FileDescription?.Trim();
            if (!string.IsNullOrWhiteSpace(desc))
            {
                friendlyName = desc;
            }
        }
        catch
        {
            // Keep filename stem if FileVersionInfo fails.
        }

        return (new CommandResult(true, $"已选择 {exeName}"), new { name = friendlyName, exe = exeName, path = selectedPath });
    }

    private void SendResponse(string id, bool ok, string message, object data)
    {
        _window.PostJsonMessage(new
        {
            type = "resp",
            id,
            ok,
            message,
            data,
        });
    }

    private static void ParseEnvelope(JsonElement root, out string reqId, out string cmd, out JsonElement payload, out bool hasPayload)
    {
        reqId = TryGetString(root, "id") ?? string.Empty;
        cmd = TryGetString(root, "cmd") ?? string.Empty;
        if (root.TryGetProperty("payload", out JsonElement p) && p.ValueKind == JsonValueKind.Object)
        {
            payload = p.Clone();
            hasPayload = true;
        }
        else
        {
            payload = default;
            hasPayload = false;
        }
    }

    private static string? TryGetString(JsonElement? el, string prop)
        => el.HasValue ? TryGetString(el.Value, prop) : null;

    private static string? TryGetString(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out JsonElement val))
        {
            return val.ValueKind switch
            {
                JsonValueKind.String => val.GetString(),
                JsonValueKind.Number => val.GetRawText(),
                _ => null,
            };
        }
        return null;
    }

    private static int? TryGetInt(JsonElement? el, string prop)
        => el.HasValue ? TryGetInt(el.Value, prop) : null;

    private static int? TryGetInt(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out JsonElement val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num))
            {
                return num;
            }
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static bool? TryGetBool(JsonElement? el, string prop)
        => el.HasValue ? TryGetBool(el.Value, prop) : null;

    private static bool? TryGetBool(JsonElement el, string prop)
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out JsonElement val))
        {
            return val.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(val.GetString(), out bool b) => b,
                _ => null,
            };
        }
        return null;
    }

    private static string SanitizeFileName(string raw)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new string(raw.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "profile" : clean;
    }

    private static bool TryGetByteArray(JsonElement? el, string prop, int expectedLength, out byte[] result)
    {
        result = Array.Empty<byte>();
        if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Object ||
            !el.Value.TryGetProperty(prop, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array ||
            arr.GetArrayLength() != expectedLength)
        {
            return false;
        }

        var buf = new byte[expectedLength];
        int idx = 0;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int v) || v < 0 || v > 255)
            {
                return false;
            }
            buf[idx++] = (byte)v;
        }

        result = buf;
        return true;
    }
}
