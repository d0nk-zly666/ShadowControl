# ShadowControl 底层硬件写入命令静态规范 (WRITE_COMMANDS)

> [!CAUTION]
> **仅作静态协议参考文档，禁止在只读阶段代码或自动化测试中执行。**
> 本文档所有命令码、子命令字、字节偏移、前置门控条件均提取自本机（Acer Shadow SH16-71，Clevo ID `0x0353`，`CLEVOCO.FnhotkeysandOSD 7.86.1.0`）`CC40.exe`、`FnKey.exe`、`KBLED.dll`、`cc30wk.exe` 与 `InsydeDCHU.dll` 的静态反汇编与 IL 审计。

---

## 0. 全局安全红线与绝对禁区

未来任何阶段（包括后续设计控制功能时）均**严格禁止**触碰以下高风险接口：

| 禁区对象 | 对应路径 / 指令 | 危险原因 |
|---|---|---|
| EC RAM 任意写 | `WMI 4 Sub-0xB2` | 无边界校验直接修改 EC 内部寄存器，极易触发热关断、风扇停转、供电异常或瞬时不可逆故障 |
| BIOS / SPI / EC 刷写 | `SetDCHU_Data` cmd `107`, `115`, `117` | 涉及系统固件/EC 区域更新，误触发直接变砖 |
| 未经校验的 `SetDCHU_Data` / `SetDCHU_DataEx` | 允许白名单以外任意命令字 | 不同机种共用同一套 WMI/DSM 分发入口，未审计命令可能改写出厂校准或功耗表 |
| `WriteAppSettings` 无边界写 | `IOCTL 0x0032240C` (`cmd != 0`) | 共享内存区若写入非法偏移会破坏控制中心与 `FnKey` 状态机同步 |
| 在 `MUX == Discrete (2)` 下执行 `TurnOffNV` | `cc30wk.exe 0x0013 1` | 当核显未接管屏幕时禁用 RTX 4070 (`PCI\VEN_10DE`) 会直接导致内屏及输出黑屏 |
| 盲写不支持的硬件子项 | PowerSaving(1) / CPU OC / AntiDust / PD / 15 色呼吸灯 | 需先依据 `WMI 4 Sub-0x08` 与 `WMI 16/70/82/96/122` 验证机种支持位；但 FlexiCharger 须以 `WMI 4 Sub-0x1E` 非空选项为准 |

**通用写入前提与原则：**
1. 所有写入前必须先经只读接口校验机种能力位（`CapabilitySnapshot`）与当前值，禁止跨能力下发。
2. 任何写入命令封装必须具备参数边界检查（clamp/allowlist）与可回滚目标值。
3. 写入后的状态必须同步刷新 `AppSettings`（若原厂通过 `WriteAppSettings` 维护热键/服务状态机联动）。

---

## 1. 性能模式切换（Mode Switch）

**反编译来源**：`FnKey.exe` `T166::M957`（RVA `0x1291C`）、`T166::M958`（RVA `0x129E8`）。

### 1.1 `AppSettings` 与 `SetDCHU_Data` 协议
- **状态记录偏移**：`AppSettings[0x101]`（Page 1, Offset `0x01`, 1 byte）
  - `0` = 旧版 Quiet（SH16-71 `Sub-0x08[17]=0x8C`，`bit 7 == 1` 清零旧版 `SupportQuiet` 开关，故不使用 `0` 作为 UI 模式编号）
  - `1` = PowerSaving（SH16-71 `bit 1 == 0` 且 `bit 7 == 1` 置位 `ByClevoDefaultNotSupportPowerSavingMode`，**本机不支持**）
  - `2` = Performance（性能模式）
  - `3` = Entertainment（娱乐模式，当前机种默认值）
  - `4` = **QuietPlus（安静模式，SH16-71 实机启用）**：在 `UIStyle=2` 下由 `Sub-0x08[17] bit 7` 激活；写 `AppSettings[0x101] = 4`，向固件下发时映射为载荷 `0`（见 `FnKey M957 IL_0097..00A5`）。
- **固件下发指令**：`SetDCHU_Data(121, buf4, 4)`
  - `buf4 = [payloadByte, 0x00, 0x00, 0x19]`（即 `subcmd = 25 / 0x19`）
  - `payloadByte` 计算规则（`FnKey M957` `0x060003BD`）：
    - 当 `mode == 2`（Performance）：初始 `val = 2`；
      - 若 `AppSettings[0x120] == 1` 且 `SupportCpuOc`（`WMI 16 bit 6 == 1`）：`val |= 0x80`（**SH16-71 实测 `SupportCpuOc=False`，严禁给 Performance 载荷叠加 `0x80` 位，也禁止写入或开启 `AppSettings[0x120]`**）；
      - 若 `AppSettings[0x408] == 1`（Turbo Fan 联动开启）：`val |= 0x40`。
    - 当 `mode == 4`（QuietPlus）：`val = 0`。
    - 其余模式（`0, 1, 3`）：`val = mode`。
- **ASPM / EnergyStar 联动**：`M958` 调用 `SetDCHU_Data(79, [aspmMode, 0x00, 0x00, 0x00], 4)`。
- **Windows 电源计划联动**：随模式切换激活对应的 Windows Active Power Scheme（`powrprof.dll`）。

### 1.2 SH16-71 实机门控与回滚
- **前置检查**（反编译 `CC40.exe` `0x0600001C`, `0x060001BC`, `0x06000AA4`, `0x06000B11` 与 `FnKey.exe` `0x060003BD`）：
  - 本机 `WMI 4 Sub-0x08[17] = 0x8C`、`UIStyle = 2`：
    - `bit 3 (Performance) = True` -> 支持 `2`；
    - `bit 2 (Entertainment) = True` -> 支持 `3`；
    - `bit 7 (QuietPlus) = True` -> 开放 **`QuietPlus (4 -> 固件载荷 0)`**，同时清零旧版 `SupportQuiet` 并禁用 `PowerSaving (1)`；
    - 实际可切换三档为：**`Performance (2)` / `Entertainment (3)` / `QuietPlus (4 -> 固件载荷 0)`**；严禁下发 `PowerSaving (1)` 或在 `Performance (2)` 上叠加 `CPU OC (0x80)` 位。
- **回滚方案**：切回默认 `Entertainment (3)` -> 写 `AppSettings[0x101] = 3` 并下发 `SetDCHU_Data(121, [0x03, 0x00, 0x00, 0x19], 4)`。

---

## 2. 风扇子档切换（Auto / Max / Custom / Turbo / Slow / AutoOffset）

**反编译来源**：`CC40.exe` `T28::M125`/`M126`、`T173::M933`（RVA `0x1ABD8`）、`M934..M937`、`DCHU_T5.Wrap#15`（RVA `0x217C`）。

### 2.1 `AppSettings` 偏移布局（Page 4）
| 偏移 | 含义 | 说明 |
|---|---|---|
| `0x405` | 当前风扇模式 | `0=Auto`, `1=Max (Full Speed)`, `6=CustomRPM/CustomCurve`, `8=Slow/Noiseless` |
| `0x407` | 手动占空比百分比 | `0..100` |
| `0x408` | Turbo 风扇开关 | `0/1`（与 Performance 模式位 `0x40` 联动） |
| `0x409` | Silent 开关 | `0/1`（本机实测当前值为 `1`） |
| `0x446..0x449` | 各性能模式记忆的风扇子档 | `[Quiet/PwrSave/Perf/Ent]` |
| `0x44A..0x44D` | 各性能模式记忆的手动占空比 | `[0..100]` |
| `0x450` | IQST 智能静音开关 | `0/1`（`CC40 M937/M938`：启用 IQST 时置 `1`） |
| `0x451..0x455` | AutoOffset 偏置块 | 5 字节 `[1, offsetSignPayload, 0, 0, 0]`；默认 `0%` 写 `0xFF`，正向 `1..100%` 写 `0x01..0x64`（`CC40 M940`） |

### 2.2 `SetDCHU_Data(121, ...)` 子命令字
通过 `Wrap#15(121, subcmd, uintVal)` 构造 `buf4 = [val & 0xFF, 0x00, 0x00, subcmd]`：
- **切换风扇模式**：`subcmd = 1` (`0x01`)，`val` 为 `0` (Auto)、`1` (Max)、`6` (Custom)、`8` (Slow)。
- **设置固定占空比**：`subcmd = 14` (`0x0E`)，`val = (byte)Math.Round(255.0 * dutyPercent / 100.0)`。
- **切换 Turbo / 功耗联动**：`subcmd = 25` (`0x19`)，见第 1 节（`0x40` 位）。
- **除尘模式（AntiDust）**：`subcmd = 34` (`0x22`)，SH16-71 未支持该特性，禁止下发。
- **AutoOffset 偏置**：`subcmd = 40` (`0x28`)，`val = 0xFF`（关闭/0%）或 `0x01..0x64`（`1..100%`）。
- **IQST 智能静音**：`subcmd = 41` (`0x29`)，`val = 1`（`CC40 M937`）。

### 2.3 SH16-71 支持状态与安全限制
- 本机实测能力位：`SupportTurboFan=True`、`SupportSlowFan=True`、`SupportCustomFan=True`、`SupportRpmFanControl=True`；`IQST` 仅限 Entertainment 模式（`Sub-8[21] bit 1`）。
- 手动占空比建议限制安全下限（不低于当前温度区间合理值），避免高负载下风扇停转。
- **回滚方案**：恢复默认自动调速 `SetDCHU_Data(121, [0x00, 0x00, 0x00, 0x01], 4)` 并同步 `AppSettings[0x405] = 0`。

---

## 3. 自定义风扇曲线下发（`WMI 4 Sub-0x28/0x29` & `profile_Fan.xml` & 旧版 `cmd 14`）

**反编译来源**：`CC40.exe` `T98::M429/M430/M431/M432/M433/M434`、`T173::M929`（token `0x060003A1`, RVA `0x194E0`）、`T173::M932`（RVA `0x1A360`）。

### 3.1 主控接口：`SetDCHU_DataEx(4, buf256)` —— `Sub-0x29` 10 点温控表
- **SH16-71 适用路由**：本机 `SupportRpmFanControl=True`（`Sub-0x08[20] bit 4 == 1`）且 `SupportCustomFan=True`（`WMI 122 bit 4 == 1`），**主固件曲线下发走 `WMI 4 Sub-0x28`（读）/ `Sub-0x29`（写）10 点表**。
- `M432` 下发 Fan1 (CPU) + Fan2 (GPU)：`buf[0] = 0x29`，`buf[16..127]` 为 Fan1 112B，`buf[128..239]` 为 Fan2 112B。
- `M433` 下发 `Sub-0x2B`（Fan3/Fan4）：**SH16-71 无物理 Fan3/Fan4（`WMI 12` 实测 `RPM=0, Temp=0C`），严禁对本机下发 `Sub-0x2B`**（注：`Sub-0x2A` 返回的 `Fan4 Min=3200/Max=6500` 仅为固件模板占位值）。
- 每通道 **112 字节块精确格式**（由 `M431` 与 `M434` IL 交叉确认）：
  - `+0x00..+0x07`：8B 头字节（`+0` 为 `FanID`，其余保持从 `Sub-0x28` 读回的原样字段）
  - `+0x08..+0x09`：`BE u16` 最低/基准转速 `MinRPM`（本机 Fan1/Fan2 = `850`）
  - `+0x0A..+0x0B`：`BE u16` 常规最高转速 `FanMax_RPM`（本机 CPU = `5450`, GPU = `5330`）
  - `+0x0C..+0x0D`：`BE u16` `FanMax_Turbo_RPM`（注：`M434` 回写仅填充 `+0..+11`，读时来自 `Sub-0x28`）
  - `+0x16..+0x1F`（`22..31`）：10 个节点温度字节 `Temp[0..9]`（°C）
  - `+0x20..+0x29`（`32..41`）：10 个节点占空比 `Duty[0..9]`（`0..100%`）
  - `+0x2A..+0x3D`（`42..61`）：10 个 `BE u16` 目标转速表 1
  - `+0x3E..+0x51`（`62..81`）：10 个 `BE u16` 目标转速表 2
  - `+0x52..+0x5B`（`82..91`）：10× `u8`
  - `+0x5C..+0x65`（`92..101`）：10× `u8`
  - `+0x66..+0x6F`（`102..111`）：10× 压缩半字节 `(hi << 4) | (lo & 0xF)`

### 3.2 `profile_Fan.xml`、`AppSettings` 持久化与旧接口 `SetDCHU_Data(14)` 的区分
- **SH16-71 实机 `Sub-0x28` 出厂曲线 vs `profile_Fan.xml` 网格**：
  - `Sub-0x28` 实机出厂 10 点曲线（第 10 节点即全速节点）：
    - CPU：`Temp = [0, 38, 52, 56, 60, 65, 68, 71, 74, 77]°C`，`Duty = [37, 51, 55, 59, 64, 67, 70, 73, 76, 100]%`
    - GPU：`Temp = [0, 38, 51, 56, 60, 63, 66, 69, 72, 75]°C`，`Duty = [37, 50, 55, 59, 62, 65, 68, 71, 74, 100]%`
  - `C:\ComboKey\profile_Fan.xml` UI 配置网格（`ProfileIndex 0/2/3`）：固定 10 点温度轴 `temp="35,40,45,50,60,65,70,80,90,100"`、`duty="0,30,40,45,50,60,70,80,90,100"`；UI/XML 编辑器锁定 `90°C`（`>=90%`）与 `100°C`（`=100%`）高温节点。
- **`WriteAppSettings(page=4)` 同步**：`CC40 T173::M932` 回写 Page 4（`0x400..0x4FF`）保存 UI 曲线/滑块节点并切换风扇子档为 `6`（Custom）。
- **旧版 3 点曲线接口 `SetDCHU_Data(14, buf256, 256)`（`CC40 0x060003A1` / `M929`）**：
  - 仅用于不走 `Sub-0x28/0x29` 10 点表的旧平台：`buf[2..13]` 仅打包 3 组各 2 个 `(TempC, (byte)Math.Round(DutyPct / 100.0 * 255.0))` 节点，`buf[14..31]` 存放对应 3 组各 3 个 `BE u16` 转速。**SH16-71 已启用 `SupportRpmFanControl=True`，应使用 `Sub-0x29` 10 点表，不以 3 点 `cmd 14` 替代 10 点固件表。**

### 3.3 安全约束与校验规则
1. **必须先读后写**：先读 `WMI 4 Sub-0x28` 保留 `+0..+11`、`MinRPM`/`MaxRPM` 及未改动保留字段，严禁全零构造新块直接覆盖；禁止对 SH16-71 下发 `Sub-0x2B`。
2. **严格单调性校验**：10 点温度 `Temp[i] <= Temp[i+1]`，占空比 `Duty[i] <= Duty[i+1]` 且范围 `[0..100]`。
3. **高温兜底节点锁定**：`Sub-0x28/0x29` 第 10 节点（本机出厂 CPU `77°C` / GPU `75°C`）与 `profile_Fan.xml` 高温节点（`90°C / 100°C`）占空比禁止低于原厂安全值（末节点 `100%`）。
4. **回滚方案**：若曲线异常，先从 `Sub-0x28` / XML 备份恢复，或直接通过 `SetDCHU_Data(121, [0x00, 0x00, 0x00, 0x01], 4)` 切回 EC 默认 `Auto` 控制。

---

## 4. FlexiCharger 充电阈值控制（`WMI 4 Sub-0x1F`）

**反编译来源**：`CC40.exe` `M1513`（RVA `0x2C2F0`）、`M1519`、`M1673`（RVA `0x368C0`）。

- **指令格式**：`SetDCHU_DataEx(4, [0x1F, status, startPercent, stopPercent], 4, ref outBuf)`
  - `status`: `0=禁用（随插即充至 100%）`, `1=启用阈值控制`。
  - `startPercent`: 开始充电阈值（低于该电量才开始充电）。
  - `stopPercent`: 停止充电阈值（充至该电量后停充）。
- **SH16-71 实机只读合法选项与旧标志位冲突勘误**：
  - 当前固件状态（来自 `WMI 4 Sub-0x1E` 实测）：`[1, 80, 90]`（且 OS 电池实测 89% 接交流电未充，`Rate=0 mW`，证实固件阈值规则正在生效）。
  - 合法 `StartPercent`：`[40, 50, 60, 70, 80, 95]`
  - 合法 `StopPercent`：`[60, 70, 80, 90, 100]`
  - **关键门控冲突说明**：本机 `WMI 16 bit 9 = 0`（`BatteryUtility`，`0x0000089F`）、`WMI 82 bit 27 = 0`（`BatteryChargeControl`，`0x04680025`）、`WMI 17 = 0` 且 `AppSettings[0x12E] = 0`（原厂控制中心因此隐藏了电池保护页），但 `WMI 4 Sub-0x1E` 依然返回有效配置和完整选项表。**因此写入前置校验必须严格以 `WMI 4 Sub-0x1E` 的 `StartOpts`/`StopOpts` 非空为准，严禁误用 `WMI 16 bit 9` 或 `WMI 82 bit 27` 屏蔽本机。**
  - **状态同步说明**：写 `Sub-0x1F` 后如需要与原厂配置页同步状态，可同步更新 `AppSettings[0x12E]`（原厂未开启页面前默认值为 `0`）；禁止修改未开放的 `AppSettings[0x132]`（`FlexiChargerAutoEnable`）。
- **不适用接口警示**：
  - `EnergySave`（`cmd 118` / `WMI 17`）、`FlexiChargerAutoEnable`（`Sub-0x08[21] bit 2 == 0`）和 `PD Power Level`（`Sub-0x08[23] bit 1 == 0`）在 SH16-71 均不支持，禁止下发。
- **参数校验与回滚**：
  - 必须同时满足 `startPercent in StartOpts`、`stopPercent in StopOpts` 且 `startPercent < stopPercent`。
  - 回滚：可恢复为原厂默认 `[1, 80, 90]` 或临时充满 `[0, 80, 100]`。

---

## 5. GPU MUX 切换（`WMI 4 Sub-0x16`）与屏幕刷新率切换

**反编译来源**：`CC40.exe` `T351::M1839` / `M1842`、`DCHU_T5.Wrap#38`（RVA `0x3A68`）。

### 5.1 GPU MUX 切换（需重启）
- **指令格式**：`SetDCHU_DataEx(4, [0x16, mode], 2, ref outBuf)`
  - `2 = Discrete GPU`（独显直连，SH16-71 当前值）
  - `3 = MSHybrid`（混合模式 / Optimus）
  - `1 = iGPU Only`、`4 = Dynamic Display Switch`（本机不支持）
- **前置门控**：先读取 `WMI 4 Sub-0x15`：本机返回 `[02, 06]`，支持掩码 `0x06`（仅允许 `2` 与 `3`）。**切模式前必须确认 `TurnOffNV (0x105) == 0`，切换后必须重启系统方生效。**
- **回滚方案**：若需撤回未重启前的修改，在重启前再次调用 `Sub-0x16` 写回原模式值 `2` 或 `3`。

### 5.2 屏幕刷新率切换（纯 Win32 API，无 EC/ACPI 命令）
- SH16-71 内屏（`CSW1652`）支持 `[60, 165] Hz`，通过标准 Win32 `User32.dll!ChangeDisplaySettingsExW` 修改 `DEVMODEW.dmDisplayFrequency`（搭配 `CDS_UPDATEREGISTRY` 等标志），同时在 `AppSettings[0x11B]`（LowRefresh 支持）、`[0x11C]`（LowRefresh Auto 开关）、`[0x135]`（当前 Hz 记录）保存偏好。

---

## 6. Quiet 模式 `TurnOffNV` 独显禁用流程

**反编译来源**：`FnKey.exe` `T296::M2187` / `WarningForm_TurnOff_NV`、`M1128`、`cc30wk.exe` `M117`。

- **重要结论**：**无任何 EC / ACPI / `InsydeDCHU` 写命令。**
- **实际执行链**：
  1. 写 `AppSettings[0x105] = 1`（禁用）或 `0`（启用）。
  2. 拉起服务/助手执行 `cc30wk.exe 0x0013 1`（禁用）或 `cc30wk.exe 0x0013 0`（启用）。
  3. `cc30wk.exe` (`M117`) 调用 `cfgmgr32.dll` 的 `CM_Disable_DevNode` / `CM_Enable_DevNode` 作用于 `PCI\VEN_10DE` Display 设备节点。
- **高危前置检查（强制红线）**：
  - 必须 `WMI 4 Sub-0x15[0] == 3`（**MSHybrid**）且无外接直连独显显示器！
  - 当前本机 `MUX == 2 (Discrete GPU)`，任何情况下**绝不允许**禁用 `PCI\VEN_10DE`，否则直接失去所有显示输出。
- **回滚方案**：调用 `CM_Enable_DevNode` 或执行 `cc30wk.exe 0x0013 0`（并清零 `AppSettings[0x105] = 0`）。

---

## 7. 键盘背光控制（`cmd 103`, `Sub-0x3F`, `AppSettings[0x204..0x25F]`）

**反编译来源**：`KBLED.dll` methods `[223]`, `[238]`, `[246]`, `[602]`, `CC.Page_LED`、`FnKey.exe` `[1745]`。

### 7.1 `AppSettings` 键区偏移（Page 2）
| 偏移 | 含义 | SH16-71 实机值 |
|---|---|---|
| `0x204` | KeyboardType（背光类型） | `6`（单区/镜像多槽） |
| `0x220` | KeyboardMode（开关/模式） | `1` |
| `0x223` | KeyboardBrightness 档位（`0..4`） | `4` |
| `0x227` | 背光自动休眠秒数（`sleep_s`） | `30` |
| `0x250..0x25F` | 4 槽颜色（每槽 4B：`[01, G, B, R]`） | `01 00 00 C8` -> RGB(200,0,0) |

### 7.2 `SetDCHU_Data(103, buf4, 4)` 与 `Sub-0x3F` 协议
- **亮度档位下发**（`KBLED.dll [602]`）：
  - 档位 `0..4` 映射字节值：`[0, 47 (0x2F), 95 (0x5F), 143 (0x8F), 191 (0xBF)]`
  - 构造 `uint32 payload = 0xF4000000u | val`，以小端 4 字节调用 `SetDCHU_Data(103, BitConverter.GetBytes(payload), 4)`。
- **颜色下发**（`KBLED.dll [238]`）：
  - `subcmd` 对应槽位：`0xF0`（左/全区）, `0xF1`, `0xF2`, `0xF3`, `0xF6`；对 `KeyboardType == 6`（单区），软件层将 `R, G, B` 各除以 `2`（或按协议缩放 `0..127`）后打包：
    `uint32 payload = ((uint)subcmd << 24) | ((uint)B << 16) | ((uint)R << 8) | (uint)G`
  - 转小端 4 字节：`[G, R, B, subcmd]` -> `SetDCHU_Data(103, buf4, 4)`。
- **开机灯效覆写**：`SetDCHU_DataEx(4, [0x3F, val], 2, ref outBuf)`（`KBLED.dll [246]`）。
- **SH16-71 限制与回滚**：`SupportKb15ColorBreath = False`（`Sub-8[24] bit 3 == 0`），不支持 15 色呼吸灯命令；回滚可按 `AppSettings[0x223]` / `[0x250]` 记录值重发 `0xF4`/`0xF0` 恢复。

---

## 8. 按键锁控制（`WMI 4 Sub-0x19`）与外设快捷开关

### 8.1 WinLock / FnLock / Win-Fn 互换（`FnKey.exe T166::M1175 / M1176`）
- **只读查询**：`SetDCHU_DataEx(4, [0x18], 1, ref outBuf)`（本机实测前 8B：`02-01-02-00-00-00-00-00`）。
- **状态记录**：`AppSettings[0x124]`（FnLock，本机 `2`）、`[0x125]`（WinKey 标记，反向逻辑，本机 `1`）、`[0x126]`（Win-Fn Swap，本机 `2`）。
- **写入协议**：读回 `Sub-0x18` 字节块并修改对应字段后，以 `16` 字节缓冲调用 `SetDCHU_DataEx(4, [0x19, ...], 16, ref outBuf)`。
- **安全约束**：必须先读 `Sub-0x18` 再保留其余保留字节修改目标位；不可全零覆盖。

### 8.2 摄像头（Camera）开关（`FnKey.exe M970` / `0x060003CA`）
- **前置检查**：先读取 `AppSettings[0x106]` 当前状态（`1=启用`, `0=禁用`）及运行模式分支（若采用 `cc30wk` 分支需确保目标组件在原厂安装目录完整且未占用来流敏感会议软件）。
- **执行协议**：
  - 直接固件分支：写 `AppSettings[0x106]`（Page 1, Offset `6`）= `1|0`，并调用 `SetDCHU_Data(34, [0|1, 0x00, 0x00, 0x00], 4)`；
  - `cc30wk` 分支：拉起 `cc30wk.exe 0x0034 0|1`（联合 `SetupDi` 启停设备）。
- **回滚方案**：若设备消失或调用异常，重新下发 `SetDCHU_Data(34, [0x01, 0x00, 0x00, 0x00], 4)`（或执行 `cc30wk.exe 0x0034 1`）并恢复 `AppSettings[0x106] = 1`。

### 8.3 触控板（TouchPad）开关（`FnKey.exe M945` / `0x060003B1`）
- **前置检查**：读取 `AppSettings[0x10A]` 当前状态（`1=启用`, `0=禁用`），并确认当前存在可接收输入事件的用户交互桌面会话（`Win+Ctrl+F24` 由系统 Precision Touchpad 驱动拦截处理）。
- **执行协议（无 `SetDCHU_Data` 调用）**：
  - 通过 `user32.dll!keybd_event` 依次按下并释放虚拟键 `0x11` (`VK_CONTROL`)、`0x5B` (`VK_LWIN`)、`0x87` (`VK_F24`)（`KEYEVENTF_KEYUP = 2`）；
  - 随后写 `AppSettings[0x10A]`（Page 1, Offset `0x0A`）= `1|0` 同步状态。**反编译已证实本方法不调用 `SetDCHU_Data`。**
- **回滚方案**：若状态与 `AppSettings[0x10A]` 反向或误禁，再次注入 `Win + Ctrl + F24` 组合键并写回 `AppSettings[0x10A] = 1`（或可在 Windows 设置 -> 蓝牙和其他设备 -> 触摸板中手动开启）。

### 8.4 飞行模式（Airplane Mode）（`FnKey.exe M1023` / `0x060003FF`）
- **前置检查**：先读取系统/注册表当前飞行模式开关状态（与 `M1023` 一致，防止与当前无线电开关反相），确认非高可用网络/远程维护会话。
- **执行协议**：
  - 通知固件 LED/EC 状态：`SetDCHU_Data(121, [1|0, 0x00, 0x00, 0x1A], 4)`（`subcmd = 26 / 0x1A`）；
  - 系统级无线电开关：`InsydeAirplanemodehid.dll!SetAirplaneMode(1|0)`（通过 `IOCTL 0x322804` 驱动 HID 上报）。
- **回滚方案**：下发 `SetDCHU_Data(121, [0x00, 0x00, 0x00, 0x1A], 4)` 并调用 `InsydeAirplanemodehid.dll!SetAirplaneMode(0)` 退出飞行模式。
