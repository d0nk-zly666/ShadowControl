# ShadowControl · Acer Shadow SH16-71 原生轻量控制中心

面向 **Acer Shadow SH16-71**（蓝天 ODM `0x1558 / 0x0353`，`i5-14450HX + RTX 4070 Laptop 105 W`）的原生 `.NET 8` Windows 桌面控制中心，替代原厂臃肿的 Clevo Control Center 4.0（`CC40.exe` + `FnKey.exe` + `DCHUService.exe`）。

## 目录结构

```text
ShadowControl/
├── prototype/                     # 前端 UI 源码与单文件打包器
│   ├── SPEC.md                    # 7 页视觉与交互规范
│   ├── build.py                   # 单文件内联打包脚本 -> dist/shadow_control.html
│   ├── src/                       # shell.html / styles.css / core.js / pages/*
│   └── dist/shadow_control.html   # 编译产出的单文件前端（由 .NET 构建自动打包进 ui/index.html）
└── native/                        # .NET 8 (x64) 原生硬件层与桌面宿主
    ├── ShadowControl.sln          # 解决方案
    ├── README.md                  # 架构与命令行详细说明
    ├── docs/
    │   ├── BRIDGE_SPEC.md         # WebView2 双向 JSON RPC 协议
    │   └── WRITE_COMMANDS.md      # 实机核验的 EC/WMI 写指令与安全红线
    └── src/
        ├── ShadowControl.Hardware/ # AcpiBridge.sys 直连、EC 热键监听、NVML/PDH/WASAPI/显示封装
        ├── ShadowControl.Probe/    # 只读底层硬件交叉核验 CLI
        └── ShadowControl.App/      # WinForms + WebView2 宿主、32位无焦点桌面 OSD、双模热键与自动化
```

## 快速启动与常用命令

- **已发布可执行文件**：
  `native\src\ShadowControl.App\bin\Release\net8.0-windows\win-x64\publish\ShadowControl.App.exe`
- **构建前端单文件**（仅修改 `prototype/src/` 时执行）：
  ```powershell
  python prototype\build.py
  ```
- **编译、只读自检与重新发布**：
  ```powershell
  cd native
  dotnet build ShadowControl.sln -c Release
  .\src\ShadowControl.App\bin\Release\net8.0-windows\ShadowControl.App.exe --self-test
  dotnet publish src\ShadowControl.App\ShadowControl.App.csproj -c Release -r win-x64 --self-contained false
  ```

## 原厂老软件停用与恢复（管理员 PowerShell）

> **注意**：`AcpiBridge.sys` 为底层签名内核驱动，ShadowControl 直接依赖它与 EC 通信，**切勿卸载或禁用**。

```powershell
# 停用老版控制中心后台（ShadowControl 会在 3 秒内自动接管 Fn+3 / Fn+1 / Fn+ESC 等热键）
Stop-Process -Name FnKey, CC40 -Force -ErrorAction SilentlyContinue
Stop-Service -Name CCDCHUService -Force
Set-Service -Name CCDCHUService -StartupType Disabled

# 如需恢复原厂服务：
# Set-Service -Name CCDCHUService -StartupType Automatic
# Start-Service -Name CCDCHUService
```

## 运行期配置位置

- 用户配置：`%LocalAppData%\ShadowControl\config.json`
- FlexiKey 状态：`%LocalAppData%\ShadowControl\flexikey.json`
- 开机自启注册表项：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ShadowControl`（应用内「设置 → 开机自启」开关管理）
