using System.IO.Pipes;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using ShadowControl.App.Interop;
using ShadowControl.App.Services;
using ShadowControl.App.Tray;

namespace ShadowControl.App.Forms;

internal sealed class MainForm : Form, IHostWindowActions
{
    public const string SingleInstancePipeName = "ShadowControl_SingleInstance_Pipe";
    private const int LogicalWidth = 1120;
    private const int LogicalHeight = 700;
    private const string VirtualHostName = "shadowcontrol.local";
    private static readonly Color StartupDarkBg = Color.FromArgb(255, 11, 12, 15); // #0b0c0f

    private readonly AppHostController _controller;
    private readonly RpcBridgeRouter _router;
    private readonly AutomationDaemon? _daemon;
    private readonly EcHotkeyService? _hotkeyService;
    private readonly bool _startMinimized;
    private readonly bool _selfTestMode;
    private readonly string _webViewUserDataFolder;

    private readonly WebView2 _webView;
    private readonly System.Windows.Forms.Timer _telemetryTimer;
    private CoreWebView2Controller? _headlessController;
    private CoreWebView2? _coreWebView;
    private OsdOverlayForm? _osdOverlay;

    private NotifyIcon? _trayIcon;
    private ContextMenuStrip? _trayMenu;
    private SquareDarkMenuRenderer? _trayRenderer;
    private Icon? _currentIcon;

    // Tray menu items
    private ToolStripMenuItem? _miModePerf;
    private ToolStripMenuItem? _miModeEnt;
    private ToolStripMenuItem? _miModeQuiet;
    private ToolStripMenuItem? _miFanAuto;
    private ToolStripMenuItem? _miFanMax;
    private ToolStripMenuItem? _miFanCustom;
    private ToolStripMenuItem? _miHz165;
    private ToolStripMenuItem? _miHz60;
    private ToolStripMenuItem? _miOneTimeFull;

    private CancellationTokenSource? _pipeCts;
    private bool _webViewReady;
    private bool _allowRealExit;
    private bool _initialHiddenApplied;
    private int _telemetryPollBusy;

    public RpcBridgeRouter Router => _router;
    public CoreWebView2? CoreWebView => _coreWebView ?? _webView.CoreWebView2;
    public bool IsWindowVisible => !_selfTestMode && Visible && WindowState != FormWindowState.Minimized;

    public event Action? WebViewInitialized;
    public event Action<Exception>? WebViewInitFailed;

    public MainForm(
        AppHostController controller,
        bool startMinimized = false,
        bool selfTestMode = false,
        string? webViewUserDataFolderOverride = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _startMinimized = startMinimized;
        _selfTestMode = selfTestMode;
        _webViewUserDataFolder = webViewUserDataFolderOverride ?? _controller.ConfigStore.WebView2UserDataDirectory;

        _router = new RpcBridgeRouter(_controller, this);

        // Borderless 1120x700 DPI-aware dark window (zero white flash)
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = StartupDarkBg;
        Text = "ShadowControl · SH16-71";
        MaximizeBox = false;
        MinimizeBox = true;

        if (_selfTestMode)
        {
            ShowInTaskbar = false;
            Opacity = 0.01;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-3200, -3200);
            ClientSize = new Size(LogicalWidth, LogicalHeight);
        }
        else
        {
            ShowInTaskbar = !startMinimized;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = LogicalToDeviceUnits(new Size(LogicalWidth, LogicalHeight));
        }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = StartupDarkBg,
            BackColor = StartupDarkBg,
        };
        Controls.Add(_webView);

        _telemetryTimer = new System.Windows.Forms.Timer
        {
            Interval = 1000,
        };
        _telemetryTimer.Tick += OnTelemetryTimerTick;

        _controller.TelemetryUpdated += OnControllerTelemetryUpdated;
        _controller.ModeChanged += OnControllerModeChanged;
        _controller.ThemeChanged += OnControllerThemeChanged;
        _controller.OsdRequested += OnControllerOsdRequested;

        if (!_selfTestMode)
        {
            InitializeTrayIcon();
            _osdOverlay = new OsdOverlayForm();
            _osdOverlay.WarmUpHandle();
            _daemon = new AutomationDaemon(_controller, () => IsWindowVisible);
            _hotkeyService = new EcHotkeyService(
                _controller,
                () => IsWindowVisible,
                onToggleMainWindow: ToggleShowOrHideFromHotkey,
                onShowMainWindow: ShowFromTray,
                onShowOsd: ShowDesktopOsd);
        }

        ApplyModeIcon(_controller.CurrentMode, _controller.Config.Theme);
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startMinimized && !_selfTestMode && !_initialHiddenApplied)
        {
            _initialHiddenApplied = true;
            if (!IsHandleCreated)
            {
                CreateHandle();
            }
            base.SetVisibleCore(false);
            StartStartupServices();
            return;
        }

        base.SetVisibleCore(value);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!_selfTestMode)
        {
            EnsureLogicalWindowSize();
        }
        StartStartupServices();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!_selfTestMode)
        {
            int w = (int)Math.Round(LogicalWidth * e.DeviceDpiNew / 96.0);
            int h = (int)Math.Round(LogicalHeight * e.DeviceDpiNew / 96.0);
            ClientSize = new Size(w, h);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_selfTestMode && !_allowRealExit && e.CloseReason == CloseReason.UserClosing &&
            !string.Equals(_controller.Config.CloseAction, "exit", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        CleanupResources();
        base.OnFormClosing(e);
    }

    private bool _startupServicesStarted;

    private void StartStartupServices()
    {
        if (_startupServicesStarted)
        {
            return;
        }
        _startupServicesStarted = true;

        if (!_selfTestMode)
        {
            StartSingleInstancePipeServer();
            _daemon?.Start();
            _hotkeyService?.Start();
        }

        _ = InitializeWebViewAsync();
    }

    private void EnsureLogicalWindowSize()
    {
        Size expected = LogicalToDeviceUnits(new Size(LogicalWidth, LogicalHeight));
        if (ClientSize != expected)
        {
            ClientSize = expected;
        }
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            Directory.CreateDirectory(_webViewUserDataFolder);
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: _webViewUserDataFolder);

            await _webView.EnsureCoreWebView2Async(env);
            CoreWebView2 core = _webView.CoreWebView2;
            _coreWebView = core;

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;

            if (_selfTestMode)
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(
                    """
                    window.__scSelfTestErrors = [];
                    window.addEventListener('error', function (ev) {
                        window.__scSelfTestErrors.push('onerror: ' + (ev && ev.message ? ev.message : String(ev)));
                    });
                    window.addEventListener('unhandledrejection', function (ev) {
                        window.__scSelfTestErrors.push('rejection: ' + (ev && ev.reason ? String(ev.reason) : 'unknown'));
                    });
                    const _origConsoleError = console.error;
                    console.error = function () {
                        try {
                            window.__scSelfTestErrors.push('console.error: ' + Array.from(arguments).map(String).join(' '));
                        } catch (_) {}
                        if (_origConsoleError) return _origConsoleError.apply(console, arguments);
                    };
                    """);
            }

            string uiDir = Path.Combine(AppContext.BaseDirectory, "ui");
            if (!Directory.Exists(uiDir))
            {
                throw new DirectoryNotFoundException($"UI 资源目录不存在：{uiDir}");
            }

            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                uiDir,
                CoreWebView2HostResourceAccessKind.Allow);

            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith($"https://{VirtualHostName}/", StringComparison.OrdinalIgnoreCase) &&
                    !args.Uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
            };

            core.WebMessageReceived += (_, args) =>
            {
                string raw = args.WebMessageAsJson;
                _ = _router.HandleRawMessageAsync(raw);
            };

            _webViewReady = true;
            core.Navigate($"https://{VirtualHostName}/index.html");

            if (!_selfTestMode && Visible)
            {
                _telemetryTimer.Start();
            }

            WebViewInitialized?.Invoke();
        }
        catch (Exception ex)
        {
            WebViewInitFailed?.Invoke(ex);
            if (!_selfTestMode)
            {
                MessageBox.Show(
                    $"WebView2 初始化失败：{ex.Message}\n请确认系统已安装 Microsoft Edge WebView2 Runtime。",
                    "ShadowControl 启动错误",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                RequestRealExit();
            }
        }
    }

    private void InitializeTrayIcon()
    {
        string theme = _controller.Config.Theme;
        bool isLight = TrayIconRenderer.IsLightTheme(theme);

        _trayRenderer = new SquareDarkMenuRenderer
        {
            IsLightTheme = isLight,
            AccentColor = TrayIconRenderer.GetModeAccent(_controller.CurrentMode, theme),
        };

        _trayMenu = new ContextMenuStrip
        {
            Renderer = _trayRenderer,
            ShowImageMargin = true,
            ShowCheckMargin = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            BackColor = _trayRenderer.CurrentBg,
            ForeColor = _trayRenderer.CurrentTextPrimary,
        };

        _miModePerf = new ToolStripMenuItem("性能模式 (105 W)", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetPowerModeAndSync("performance", !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForPowerMode("performance", _controller.CurrentRefreshHz, _controller.CurrentFanSub, "TRAY"));
            }
        }));
        _miModeEnt = new ToolStripMenuItem("娱乐模式 (70 W)", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetPowerModeAndSync("entertainment", !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForPowerMode("entertainment", _controller.CurrentRefreshHz, _controller.CurrentFanSub, "TRAY"));
            }
        }));
        _miModeQuiet = new ToolStripMenuItem("安静模式", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetPowerModeAndSync("quiet", !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForPowerMode("quiet", _controller.CurrentRefreshHz, _controller.CurrentFanSub, "TRAY"));
            }
        }));

        _miFanAuto = new ToolStripMenuItem("风扇 · 自动", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetFanStrategyAndSync(null, "auto", null, null, !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "auto", "TRAY"));
            }
        }));
        _miFanMax = new ToolStripMenuItem("风扇 · 最大", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetFanStrategyAndSync(null, "max", null, null, !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "max", "TRAY"));
            }
        }));
        _miFanCustom = new ToolStripMenuItem("风扇 · 自定义", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetFanStrategyAndSync(null, "custom", null, null, !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForFanStrategy(_controller.CurrentMode, "custom", "TRAY"));
            }
        }));

        _miHz165 = new ToolStripMenuItem("刷新率 · 165 Hz", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetRefreshRateAndSync(165, null, !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForRefreshRate(165, _controller.CurrentMode));
            }
        }));
        _miHz60 = new ToolStripMenuItem("刷新率 · 60 Hz", null, (_, _) => RunTrayAction(() =>
        {
            bool hidden = !IsWindowVisible;
            var res = _controller.SetRefreshRateAndSync(60, null, !hidden);
            if (res.Ok && hidden)
            {
                ShowDesktopOsd(OsdFactory.ForRefreshRate(60, _controller.CurrentMode));
            }
        }));

        _miOneTimeFull = new ToolStripMenuItem("临时充满 100%", null, (_, _) =>
        {
            bool next = !_controller.Config.Battery.OneTimeFull;
            RunTrayAction(() =>
            {
                bool hidden = !IsWindowVisible;
                var res = _controller.SetOneTimeFullAndSync(next, !hidden);
                if (res.Ok && hidden)
                {
                    ShowDesktopOsd(OsdFactory.ForOneTimeFull(
                        next,
                        _controller.Config.Battery.PreOneTimeStart,
                        _controller.Config.Battery.PreOneTimeStop,
                        _controller.CurrentMode));
                }
            });
        });

        var miShow = new ToolStripMenuItem("显示主界面", null, (_, _) => ShowFromTray());
        var miExit = new ToolStripMenuItem("退出", null, (_, _) => RequestRealExit());

        _trayMenu.Items.AddRange(
        [
            _miModePerf,
            _miModeEnt,
            _miModeQuiet,
            new ToolStripSeparator(),
            _miFanAuto,
            _miFanMax,
            _miFanCustom,
            new ToolStripSeparator(),
            _miHz165,
            _miHz60,
            new ToolStripSeparator(),
            _miOneTimeFull,
            new ToolStripSeparator(),
            miShow,
            miExit,
        ]);

        _trayMenu.Opening += (_, _) => SyncTrayMenuState();
        _trayMenu.Opened += (_, _) =>
        {
            if (_trayMenu.IsHandleCreated)
            {
                Win32Native.DisableRoundedCorners(_trayMenu.Handle);
            }
        };

        _trayIcon = new NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _trayMenu,
            Text = BuildTrayTooltip(_controller.CurrentMode),
        };

        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowFromTray();
            }
        };
    }

    private void SyncTrayMenuState()
    {
        string mode = _controller.CurrentMode;
        string theme = _controller.Config.Theme;
        bool isLight = TrayIconRenderer.IsLightTheme(theme);
        string fan = _controller.CurrentFanSub;
        int hz = _controller.CurrentRefreshHz;
        bool oneTime = _controller.Config.Battery.OneTimeFull;

        if (_trayRenderer is not null)
        {
            _trayRenderer.IsLightTheme = isLight;
            _trayRenderer.AccentColor = TrayIconRenderer.GetModeAccent(mode, theme);
        }
        if (_trayMenu is not null && _trayRenderer is not null)
        {
            _trayMenu.BackColor = _trayRenderer.CurrentBg;
            _trayMenu.ForeColor = _trayRenderer.CurrentTextPrimary;
        }

        if (_miModePerf is not null) _miModePerf.Checked = mode == "performance";
        if (_miModeEnt is not null) _miModeEnt.Checked = mode == "entertainment";
        if (_miModeQuiet is not null) _miModeQuiet.Checked = mode == "quiet";

        if (_miFanAuto is not null) _miFanAuto.Checked = fan is "auto" or "turbo" or "iqst";
        if (_miFanMax is not null) _miFanMax.Checked = fan == "max";
        if (_miFanCustom is not null) _miFanCustom.Checked = fan == "custom";

        if (_miHz165 is not null) _miHz165.Checked = hz >= 120;
        if (_miHz60 is not null) _miHz60.Checked = hz < 120;

        if (_miOneTimeFull is not null) _miOneTimeFull.Checked = oneTime;
    }

    private void RunTrayAction(Action action)
    {
        _ = Task.Run(() =>
        {
            try
            {
                action();
            }
            catch
            {
                // Avoid unobserved exceptions on tray quick actions.
            }
        });
    }

    private void ApplyModeIcon(string mode, string? themeOverride = null)
    {
        if (IsDisposed)
        {
            return;
        }

        string theme = themeOverride ?? _controller.Config.Theme;
        bool isLight = TrayIconRenderer.IsLightTheme(theme);

        void Update()
        {
            if (IsDisposed)
            {
                return;
            }

            Icon nextIcon = TrayIconRenderer.CreateModeIcon(mode, theme);
            Icon? oldIcon = _currentIcon;
            _currentIcon = nextIcon;

            Icon = nextIcon;
            Color formBg = isLight ? TrayIconRenderer.LightSurface : StartupDarkBg;
            BackColor = formBg;
            _webView.BackColor = formBg;
            _webView.DefaultBackgroundColor = formBg;

            if (_trayIcon is not null)
            {
                _trayIcon.Icon = nextIcon;
                _trayIcon.Text = BuildTrayTooltip(mode);
            }
            if (_trayRenderer is not null)
            {
                _trayRenderer.IsLightTheme = isLight;
                _trayRenderer.AccentColor = TrayIconRenderer.GetModeAccent(mode, theme);
            }
            if (_trayMenu is not null && _trayRenderer is not null)
            {
                _trayMenu.BackColor = _trayRenderer.CurrentBg;
                _trayMenu.ForeColor = _trayRenderer.CurrentTextPrimary;
                _trayMenu.Invalidate();
            }

            oldIcon?.Dispose();
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(Update);
            }
            catch
            {
                // Form may be shutting down.
            }
        }
        else
        {
            Update();
        }
    }

    private static string BuildTrayTooltip(string mode) => mode switch
    {
        "performance" => "ShadowControl · 性能模式 (105 W)",
        "quiet" => "ShadowControl · 安静模式",
        _ => "ShadowControl · 娱乐模式 (70 W)",
    };

    /// <summary>
    /// Instant (&lt; 30ms) restore from tray without blocking on hardware reads.
    /// </summary>
    public void ShowFromTray()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(ShowFromTray);
            return;
        }

        ShowInTaskbar = true;
        EnsureLogicalWindowSize();

        if (!Visible)
        {
            Show();
        }
        if (WindowState == FormWindowState.Minimized || Win32Native.IsIconic(Handle))
        {
            WindowState = FormWindowState.Normal;
            _ = Win32Native.ShowWindow(Handle, Win32Native.SwRestore);
        }

        BringToFront();
        Activate();
        _ = Win32Native.SetForegroundWindow(Handle);

        if (_webViewReady && !_selfTestMode)
        {
            _telemetryTimer.Start();
            TriggerTelemetryPollOnce();
        }
    }

    /// <summary>
    /// Hides the window to system tray and immediately pauses the 1000ms telemetry loop.
    /// </summary>
    public void HideToTray()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(HideToTray);
            return;
        }

        _telemetryTimer.Stop();
        Hide();
    }

    public void RequestRealExit()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(RequestRealExit);
            return;
        }

        _allowRealExit = true;
        Close();
    }

    public void ToggleShowOrHideFromHotkey()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(ToggleShowOrHideFromHotkey);
            return;
        }

        if (IsWindowVisible && Win32Native.GetForegroundWindow() == Handle)
        {
            HideToTray();
        }
        else
        {
            ShowFromTray();
        }
    }

    public void ShowDesktopOsd(OsdPayload payload)
    {
        if (_selfTestMode || IsDisposed || _osdOverlay is null)
        {
            return;
        }

        _osdOverlay.ShowOsd(payload, _controller.Config.Theme);
    }

    private void OnTelemetryTimerTick(object? sender, EventArgs e)
    {
        if (!IsWindowVisible || !_webViewReady || _selfTestMode)
        {
            _telemetryTimer.Stop();
            return;
        }

        if (_controller.IsHardwareWriteInProgress)
        {
            return;
        }

        TriggerTelemetryPollOnce();
    }

    private void TriggerTelemetryPollOnce()
    {
        if (_controller.IsHardwareWriteInProgress || Interlocked.Exchange(ref _telemetryPollBusy, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (IsWindowVisible)
                {
                    _ = _controller.CaptureAndPublishTelemetry(windowVisible: true, publishEvent: true, dropIfStale: true);
                }
            }
            catch
            {
                // Transient telemetry read failure should not disrupt UI.
            }
            finally
            {
                Interlocked.Exchange(ref _telemetryPollBusy, 0);
            }
        });
    }

    private void OnControllerTelemetryUpdated(object telemetryData)
    {
        PostJsonMessage(new
        {
            type = "telemetry",
            data = telemetryData,
        });
    }

    private void OnControllerModeChanged(string mode)
    {
        ApplyModeIcon(mode, _controller.Config.Theme);
    }

    private void OnControllerThemeChanged(string theme)
    {
        ApplyModeIcon(_controller.CurrentMode, theme);
    }

    private void OnControllerOsdRequested(OsdPayload payload)
    {
        ShowDesktopOsd(payload);
    }

    private void StartSingleInstancePipeServer()
    {
        _pipeCts = new CancellationTokenSource();
        CancellationToken ct = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        SingleInstancePipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.Equals(line?.Trim(), "SHOW", StringComparison.OrdinalIgnoreCase))
                    {
                        ShowFromTray();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try
                    {
                        await Task.Delay(250, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }, ct);
    }

    // ===== IHostWindowActions =====

    public void BeginWindowDrag()
    {
        Win32Native.BeginCaptionDrag(Handle);
    }

    public void MinimizeToTray()
    {
        HideToTray();
    }

    public void CloseOrHideWindow()
    {
        if (string.Equals(_controller.Config.CloseAction, "exit", StringComparison.OrdinalIgnoreCase))
        {
            RequestRealExit();
        }
        else
        {
            HideToTray();
        }
    }

    public Task<T> InvokeOnUiThreadAsync<T>(Func<T> action)
    {
        if (IsDisposed)
        {
            return Task.FromCanceled<T>(new CancellationToken(canceled: true));
        }

        if (!InvokeRequired)
        {
            return Task.FromResult(action());
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke(() =>
            {
                try
                {
                    tcs.TrySetResult(action());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
        return tcs.Task;
    }

    public void PostJsonMessage(object message)
    {
        if (IsDisposed || !_webViewReady)
        {
            return;
        }

        string json = _router.SerializeJson(message);

        void Send()
        {
            CoreWebView2? core = _coreWebView ?? _webView.CoreWebView2;
            if (IsDisposed || core is null)
            {
                return;
            }

            try
            {
                core.PostWebMessageAsJson(json);
            }
            catch
            {
                // Ignore if WebView2 is closing.
            }
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(Send);
            }
            catch
            {
                // Ignore during shutdown.
            }
        }
        else
        {
            Send();
        }
    }

    private void CleanupResources()
    {
        _telemetryTimer.Stop();
        _telemetryTimer.Dispose();

        _controller.TelemetryUpdated -= OnControllerTelemetryUpdated;
        _controller.ModeChanged -= OnControllerModeChanged;
        _controller.ThemeChanged -= OnControllerThemeChanged;
        _controller.OsdRequested -= OnControllerOsdRequested;

        if (_pipeCts is not null)
        {
            try { _pipeCts.Cancel(); } catch { }
            _pipeCts.Dispose();
            _pipeCts = null;
        }

        _headlessController?.Close();
        _headlessController = null;
        _coreWebView = null;

        _hotkeyService?.Dispose();
        _daemon?.Dispose();

        _osdOverlay?.HideImmediate();
        _osdOverlay?.Dispose();
        _osdOverlay = null;

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _trayMenu?.Dispose();
        _trayMenu = null;

        _currentIcon?.Dispose();
        _currentIcon = null;
    }
}
