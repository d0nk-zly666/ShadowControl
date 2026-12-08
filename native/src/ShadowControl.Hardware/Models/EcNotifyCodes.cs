namespace ShadowControl.Hardware.Models;

/// <summary>
/// Clevo EC / ACPI Q-Event notification codes delivered by AcpiBridge IOCTL <c>0x00322408</c>
/// (low 32 bits of the 64-bit notify value), verified against
/// <c>FnKey.exe!T266::M1888</c> (token <c>0x06000760</c>, RVA <c>0x35060</c>) and
/// <c>TypeDef #285</c> OSD enum in <c>FnKey.exe</c>.
/// </summary>
public static class EcNotifyCodes
{
    // --- Power Mode & Fan Mode (Fn+3 / Fn+1) ---

    /// <summary>
    /// 0x59 (89) — Power mode cycle (<c>Fn+3</c>, <c>IL_0834</c>).
    /// Software-dispatched: EC only emits the event; software cycles <c>0(quiet)->2(performance)->3(entertainment)->1(pwrsaving)->0</c>
    /// (or <c>4(quiet_plus)</c>), updates <c>AppSettings[0x110]</c>/<c>[0x101]</c>, writes EC <c>cmd 121 sub 0x19</c>, and switches the Windows power plan.
    /// <c>FnKey.exe</c> applies a 3000ms <c>IgnoreDCHUEvent</c> debounce (<c>T256.F1267</c>/<c>T256::M1820</c>) around each switch.
    /// </summary>
    public const uint PowerModeCycle = 0x59;

    /// <summary>
    /// 0x70 (112) — Fan Auto / Silent (<c>Fn+1</c> Max off, <c>IL_2152</c>).
    /// Hardware-executed by EC; software displays <c>osd_fan_speed_auto</c>(28) or <c>osd_fan_speed_silent</c>(56)
    /// and syncs <c>AppSettings[0x405]=0</c> via <c>T3::M14(0)</c> (plus optional <c>AppSettings[0x409]</c> / <c>0x408</c> restore).
    /// </summary>
    public const uint FanModeAuto = 0x70;

    /// <summary>
    /// 0x8F (143) — Fan Max ON (<c>Fn+1</c> Max on, <c>IL_2207</c>).
    /// Hardware-executed by EC; software displays <c>osd_fan_speed_max</c>(29) and syncs <c>AppSettings[0x405]=1</c> via <c>T3::M14(1)</c>.
    /// </summary>
    public const uint FanModeMax = 0x8F;

    /// <summary>0x6A (106) — Fan Max-Q notification (<c>IL_2139</c>): <c>osd_fan_speed_MaxQ</c>(54) + <c>AppSettings[0x405]=5</c>.</summary>
    public const uint FanModeMaxQ = 0x6A;

    /// <summary>0x6B (107) — Fan Custom notification (<c>IL_2120</c>): <c>osd_fan_speed_Custom</c>(55) + <c>AppSettings[0x405]=6</c>.</summary>
    public const uint FanModeCustom = 0x6B;

    /// <summary>0x3A (58) — Fan Turbo OSD notification (<c>IL_2531</c>, <c>osd_fan_speed_Turbo</c>=64). OSD-only.</summary>
    public const uint FanModeTurbo = 0x3A;

    /// <summary>0x40 (64) — Fan Anti-Dust running OSD notification (<c>IL_2112</c>, <c>osd_fan_speed_AntiDustRuning</c>=57). OSD-only.</summary>
    public const uint FanAntiDustRunning = 0x40;

    // --- Control Center & UI Launch ---

    /// <summary>
    /// 0x95 (149) — Open Control Center hotkey (<c>Fn+ESC</c>, <c>IL_0CFD</c>).
    /// Software-dispatched: launches/focuses CC40/CC30 with a 1000ms <c>IgnoreDCHUEvent</c> debounce.
    /// </summary>
    public const uint OpenControlCenter = 0x95;

    /// <summary>0x83 (131) — Open Keyboard Backlight settings UI (<c>IL_13FC</c>, <c>Launch fnkey -kb</c> / <c>Navigate -kb</c>). Software-dispatched.</summary>
    public const uint OpenKeyboardBacklightUi = 0x83;

    // --- Keyboard Backlight ---

    /// <summary>0x20 (32) — Keyboard backlight brightness DOWN (<c>IL_182D</c>, <c>T213::M1464</c> -> <c>T249::M1747</c>/<c>T70::M465</c>/<c>T205::M1379</c>). Software-dispatched + OSD <c>osd_backlight_low</c>(5).</summary>
    public const uint KeyboardBacklightDown = 0x20;

    /// <summary>0x21 (33) — Keyboard backlight brightness UP (<c>IL_1869</c>, <c>T213::M1463</c> -> <c>T249::M1748</c>/<c>T70::M466</c>/<c>T205::M1380</c>). Software-dispatched + OSD <c>osd_backlight_high</c>(4).</summary>
    public const uint KeyboardBacklightUp = 0x21;

    /// <summary>0x39 (57) — Keyboard RGB preset color cycle (<c>IL_2501</c>, <c>T213::M1548</c> -> <c>T249::M1769</c>). Software-dispatched: steps preset index 1..15/16.</summary>
    public const uint KeyboardBacklightColorCycle = 0x39;

    /// <summary>0x3F (63) — Keyboard backlight ON/OFF toggle (<c>IL_18A5</c>, <c>T213::M1440/M1441/M1460</c>). Software-dispatched + OSD <c>osd_backlight_on</c>(7)/<c>off</c>(6).</summary>
    public const uint KeyboardBacklightToggle = 0x3F;

    /// <summary>0x81 (129) — Keyboard backlight brightness DOWN for KB types 2,3,6,7,22,23,38 (<c>IL_19F0</c>, <c>T213::M1464</c>). Software-dispatched + OSD <c>osd_backlight_low</c>(5).</summary>
    public const uint KeyboardBacklightDownAlt = 0x81;

    /// <summary>0x82 (130) — Keyboard backlight brightness UP for KB types 2,3,6,7,22,23,38 (<c>IL_1ABA</c>, <c>T213::M1463</c>). Software-dispatched + OSD <c>osd_backlight_high</c>(4).</summary>
    public const uint KeyboardBacklightUpAlt = 0x82;

    /// <summary>0x8A (138) — Keyboard backlight level cycle (<c>IL_1687</c>): 4-zone type 0x16 cycles 0..4 (<c>osd_backlight_0..4</c>=42..46); single-color type 1 toggles high/low/off. Software-dispatched.</summary>
    public const uint KeyboardBacklightCycle = 0x8A;

    /// <summary>0x8B (139) — 3-zone keyboard zone 1 LED toggle (<c>IL_1942</c>, KB type 2 only via <c>T213::M1448/M1449</c>). Software-dispatched.</summary>
    public const uint KeyboardBacklightZone1Toggle = 0x8B;

    /// <summary>0x8C (140) — 3-zone keyboard zone 2 LED toggle (<c>IL_197C</c>, KB type 2 only via <c>T213::M1450/M1451</c>). Software-dispatched.</summary>
    public const uint KeyboardBacklightZone2Toggle = 0x8C;

    /// <summary>0x8D (141) — 3-zone keyboard zone 3 LED toggle (<c>IL_19B6</c>, KB type 2 only via <c>T213::M1452/M1453</c>). Software-dispatched.</summary>
    public const uint KeyboardBacklightZone3Toggle = 0x8D;

    /// <summary>0x9E (158) — Keyboard backlight ON/OFF toggle (shared handler with <c>0x9F</c> @ <c>IL_1B8F</c>, KB types 2,3,6,7,22,23,38). Software-dispatched + OSD 7/6.</summary>
    public const uint KeyboardBacklightToggleOn = 0x9E;

    /// <summary>0x9F (159) — Keyboard backlight ON/OFF toggle (shared handler with <c>0x9E</c> @ <c>IL_1B8F</c>, KB types 2,3,6,7,22,23,38). Software-dispatched + OSD 7/6.</summary>
    public const uint KeyboardBacklightToggleOff = 0x9F;

    // --- Input / Wireless / Function Locks ---

    /// <summary>0x25 (37) — Fn Lock toggle (<c>IL_253F</c>: reads via <c>DCHU cmd 4 sub 0x18</c>, toggles via <c>cmd 4 sub 0x19</c> + <c>AppSettings[0x124]</c>). Software-dispatched + OSD 62/63 or 77/78.</summary>
    public const uint FnLockToggle = 0x25;

    /// <summary>0x5D (93) — TouchPad status OSD helper trigger (<c>IL_0CD9</c>, launches <c>TPStatus.exe</c>). Software-dispatched.</summary>
    public const uint TouchPadStatus = 0x5D;

    /// <summary>0xFC (252) — TouchPad OFF (<c>IL_0BD3</c>): displays <c>osd_touchpad_off</c>(24), or toggles Windows PrecisionTouchPad HKCU state when supported.</summary>
    public const uint TouchPadOff = 0xFC;

    /// <summary>0xFD (253) — TouchPad ON (<c>IL_0C56</c>): displays <c>osd_touchpad_on</c>(25), or toggles Windows PrecisionTouchPad HKCU state when supported.</summary>
    public const uint TouchPadOn = 0xFD;

    /// <summary>0x85 (133) — Airplane mode toggle (<c>IL_1B84</c>, <c>T166::M1023</c>: flips <c>SystemRadioState</c>, calls <c>DCHU cmd 121 sub 0x1A</c> &amp; <c>InsydeAirplanemodehid.dll!SetAirplaneMode</c>). Software-dispatched.</summary>
    public const uint AirplaneModeToggle = 0x85;

    // --- Hardware Lock Key OSD Notifications (Hardware/OS-handled, OSD-only) ---

    /// <summary>0xC7 (199) — NumLock OFF OSD notification (<c>IL_1CB2</c>, <c>osd_num_off</c>=18). Hardware/OS-handled; OSD-only.</summary>
    public const uint NumLockOffOsd = 0xC7;

    /// <summary>0xC8 (200) — NumLock ON OSD notification (<c>IL_1D70</c>, <c>osd_num_on</c>=19). Hardware/OS-handled; OSD-only.</summary>
    public const uint NumLockOnOsd = 0xC8;

    /// <summary>0xC9 (201) — CapsLock OFF OSD notification (<c>IL_1E2E</c>, <c>osd_caps_off</c>=12). Hardware/OS-handled; OSD-only.</summary>
    public const uint CapsLockOffOsd = 0xC9;

    /// <summary>0xCA (202) — CapsLock ON OSD notification (<c>IL_1E49</c>, <c>osd_caps_on</c>=13). Hardware/OS-handled; OSD-only.</summary>
    public const uint CapsLockOnOsd = 0xCA;

    /// <summary>0xCB (203) — ScrollLock OFF OSD notification (<c>IL_1E64</c>, <c>osd_scr_off</c>=20). Hardware/OS-handled; OSD-only.</summary>
    public const uint ScrollLockOffOsd = 0xCB;

    /// <summary>0xCC (204) — ScrollLock ON OSD notification (<c>IL_1E7F</c>, <c>osd_scr_on</c>=21). Hardware/OS-handled; OSD-only.</summary>
    public const uint ScrollLockOnOsd = 0xCC;

    // --- Camera / Audio / Mic ---

    /// <summary>0xF6 (246) — Camera OFF (<c>IL_1F9C</c>, <c>osd_camera_off</c>=10, updates <c>AppSettings[0x106]=0</c>). Hardware toggle + state/OSD sync.</summary>
    public const uint CameraOff = 0xF6;

    /// <summary>0xF7 (247) — Camera ON (<c>IL_2027</c>, <c>osd_camera_on</c>=11, updates <c>AppSettings[0x106]=1</c>). Hardware toggle + state/OSD sync.</summary>
    public const uint CameraOn = 0xF7;

    /// <summary>0xF8 (248) — Camera+Mic OFF OSD notification (<c>IL_20B2</c>, <c>osd_cameraMic_off</c>=76). Hardware/OS-handled; OSD-only.</summary>
    public const uint CameraMicOffOsd = 0xF8;

    /// <summary>0xF9 (249) — Camera+Mic ON notification (<c>IL_20C0</c>, <c>osd_cameraMic_on</c>=75, sets <c>AppSettings[0x106]=1</c>).</summary>
    public const uint CameraMicOn = 0xF9;

    /// <summary>0x26 (38) — Microphone mute toggle (<c>IL_2734</c>, <c>T275::M2032</c> WASAPI mic mute + OSD). Software-dispatched.</summary>
    public const uint MicrophoneMuteToggle = 0x26;

    // --- GPU Turbo / Power / Battery / Display / Sensors ---

    /// <summary>0x60 (96) — GPU Turbo / OC OFF (<c>IL_241E</c>, <c>T54::M380</c>).</summary>
    public const uint GpuTurboOff = 0x60;

    /// <summary>0x61 (97) — GPU Turbo / OC ON (<c>IL_2438</c>, <c>T54::M379(AppSettings[0x101])</c>).</summary>
    public const uint GpuTurboOn = 0x61;

    /// <summary>0x41 (65) — EC PROC_HOT event (<c>IL_03A5</c>, 10ms/5s delay timer).</summary>
    public const uint EcProcHot = 0x41;

    /// <summary>0x42 (66) — AC/AF throttle delay event (<c>IL_04EA</c>).</summary>
    public const uint AcAfDelay42 = 0x42;

    /// <summary>0x43 (67) — AC/AF throttle delay event (<c>IL_062C</c>).</summary>
    public const uint AcAfDelay43 = 0x43;

    /// <summary>0x44 (68) — AC/AF throttle delay event (<c>IL_071F</c>).</summary>
    public const uint AcAfDelay44 = 0x44;

    /// <summary>0x45 (69) — Total power limit refresh (<c>IL_079A</c>, <c>T166::M1048</c>).</summary>
    public const uint PowerLimitChanged = 0x45;

    /// <summary>0x46 (70) — Power limit / AC-DC event (<c>IL_07CE</c>).</summary>
    public const uint AcAdapterEvent46 = 0x46;

    /// <summary>0x47 (71) — Power limit / AC-DC event (<c>IL_07F6</c>).</summary>
    public const uint AcAdapterEvent47 = 0x47;

    /// <summary>0xB8 (184) — Hall lid sensor ON (<c>IL_1C83</c>).</summary>
    public const uint HallSensorOn = 0xB8;

    /// <summary>0xB9 (185) — Hall lid sensor OFF (<c>IL_1C93</c>, sends <c>cmd 121 sub 1 val 0</c>).</summary>
    public const uint HallSensorOff = 0xB9;

    /// <summary>0xC0 (192) — Lid open/close notification (<c>IL_0EE8</c>).</summary>
    public const uint LidStateChanged = 0xC0;

    /// <summary>0x2F (47) — Battery low-temperature warning check (<c>IL_23A4</c>, <c>DCHU cmd 0xDF</c>).</summary>
    public const uint BatteryLowTempCheck = 0x2F;

    /// <summary>0xF0 (240) — FlexiCharger start charger notification (<c>IL_1EE6</c>).</summary>
    public const uint FlexiChargerStart = 0xF0;

    /// <summary>0xF1 (241) — FlexiCharger stop charger notification (<c>IL_1F41</c>).</summary>
    public const uint FlexiChargerStop = 0xF1;

    /// <summary>0x7B (123) — Combo key OSD notification (<c>IL_1385</c>, <c>osd_combo_on</c>=33 / <c>osd_combo_off</c>=34). OSD-only.</summary>
    public const uint ComboKeyOsd = 0x7B;

    /// <summary>0x7C (124) — Screen orientation rotation toggle (<c>IL_13F1</c>, <c>ChangeDisplaySettingsEx</c>). Software-dispatched.</summary>
    public const uint ScreenRotateToggle = 0x7C;

    /// <summary>0x30 (48) — Display brightness step base 0x30..0x38 (<c>IL_248C..IL_24F4</c>, <c>T166::M1089</c>).</summary>
    public const uint DisplayBrightnessStepBase = 0x30;

    /// <summary>0x4E (78) — Display brightness step (<c>IL_2468</c>, <c>T166::M1089</c> + <c>M982</c>).</summary>
    public const uint DisplayBrightnessStep4E = 0x4E;

    /// <summary>0x4F (79) — Display brightness step (<c>IL_247F</c>, <c>T166::M1089</c>).</summary>
    public const uint DisplayBrightnessStep4F = 0x4F;

    /// <summary>0xD1 (209) — Store DC low/critical battery thresholds to <c>AppSettings[0x12F..0x131]</c> (<c>IL_1E9A</c>, <c>T166::M1182</c>).</summary>
    public const uint BatteryThresholdStore = 0xD1;

    /// <summary>0xD2 (210) — Restore DC low/critical battery thresholds from <c>AppSettings[0x12F..0x131]</c> (<c>IL_1EA5</c>, <c>T166::M1183</c>).</summary>
    public const uint BatteryThresholdRestore = 0xD2;

    /// <summary>0xDE (222) — Silent mode ON OSD notification (<c>IL_1EB0</c>, <c>osd_silent_on</c>=23). OSD-only.</summary>
    public const uint SilentModeOnOsd = 0xDE;

    /// <summary>0xDF (223) — Silent mode OFF OSD notification (<c>IL_1EBE</c>, <c>osd_silent_off</c>=22). OSD-only.</summary>
    public const uint SilentModeOffOsd = 0xDF;

    /// <summary>0x12D (301) — FlexiAccess ON OSD notification (<c>IL_20D9</c>, <c>osd_flexiaccess_on</c>=50). OSD-only.</summary>
    public const uint FlexiAccessOnOsd = 0x12D;

    /// <summary>0x12E (302) — FlexiAccess OFF OSD notification (<c>IL_20E7</c>, <c>osd_flexiaccess_off</c>=51). OSD-only.</summary>
    public const uint FlexiAccessOffOsd = 0x12E;

    /// <summary>0x12F (303) — Graphics Control ON OSD notification (<c>IL_20F5</c>, <c>osd_gc_on</c>=52). OSD-only.</summary>
    public const uint GraphicsControlOnOsd = 0x12F;

    /// <summary>0x130 (304) — Graphics Control OFF OSD notification (<c>IL_2103</c>, <c>osd_gc_off</c>=53). OSD-only.</summary>
    public const uint GraphicsControlOffOsd = 0x130;

    /// <summary>
    /// Returns a concise description for a known EC Q-Event code, or <c>null</c> if unmapped in
    /// <c>FnKey.exe!T266::M1888</c>.
    /// </summary>
    public static string? Describe(uint code) => code switch
    {
        PowerModeCycle => "PowerModeCycle (Fn+3, software-dispatched)",
        FanModeAuto => "FanModeAuto (Fn+1 Max off, EC-handled + AppSettings[0x405]=0)",
        FanModeMax => "FanModeMax (Fn+1 Max on, EC-handled + AppSettings[0x405]=1)",
        FanModeMaxQ => "FanModeMaxQ (AppSettings[0x405]=5 + OSD)",
        FanModeCustom => "FanModeCustom (AppSettings[0x405]=6 + OSD)",
        FanModeTurbo => "FanModeTurbo (OSD-only)",
        FanAntiDustRunning => "FanAntiDustRunning (OSD-only)",
        OpenControlCenter => "OpenControlCenter (Fn+ESC, software-dispatched)",
        OpenKeyboardBacklightUi => "OpenKeyboardBacklightUi (software-dispatched)",
        KeyboardBacklightDown or KeyboardBacklightDownAlt => "KeyboardBacklightDown (software-dispatched)",
        KeyboardBacklightUp or KeyboardBacklightUpAlt => "KeyboardBacklightUp (software-dispatched)",
        KeyboardBacklightColorCycle => "KeyboardBacklightColorCycle (software-dispatched RGB preset step)",
        KeyboardBacklightToggle or KeyboardBacklightToggleOn or KeyboardBacklightToggleOff => "KeyboardBacklightToggle (software-dispatched)",
        KeyboardBacklightCycle => "KeyboardBacklightCycle (software-dispatched level cycle)",
        KeyboardBacklightZone1Toggle => "KeyboardBacklightZone1Toggle (3-zone KB only)",
        KeyboardBacklightZone2Toggle => "KeyboardBacklightZone2Toggle (3-zone KB only)",
        KeyboardBacklightZone3Toggle => "KeyboardBacklightZone3Toggle (3-zone KB only)",
        FnLockToggle => "FnLockToggle (software-dispatched)",
        TouchPadStatus => "TouchPadStatus (software-dispatched TPStatus)",
        TouchPadOff => "TouchPadOff (OSD / PrecisionTouchPad toggle)",
        TouchPadOn => "TouchPadOn (OSD / PrecisionTouchPad toggle)",
        AirplaneModeToggle => "AirplaneModeToggle (software-dispatched)",
        NumLockOffOsd => "NumLockOffOsd (OSD-only)",
        NumLockOnOsd => "NumLockOnOsd (OSD-only)",
        CapsLockOffOsd => "CapsLockOffOsd (OSD-only)",
        CapsLockOnOsd => "CapsLockOnOsd (OSD-only)",
        ScrollLockOffOsd => "ScrollLockOffOsd (OSD-only)",
        ScrollLockOnOsd => "ScrollLockOnOsd (OSD-only)",
        CameraOff => "CameraOff (HW toggle + AppSettings[0x106]=0 + OSD)",
        CameraOn => "CameraOn (HW toggle + AppSettings[0x106]=1 + OSD)",
        CameraMicOffOsd => "CameraMicOffOsd (OSD-only)",
        CameraMicOn => "CameraMicOn (AppSettings[0x106]=1 + OSD)",
        MicrophoneMuteToggle => "MicrophoneMuteToggle (software-dispatched)",
        GpuTurboOff => "GpuTurboOff",
        GpuTurboOn => "GpuTurboOn",
        EcProcHot => "EcProcHot",
        AcAfDelay42 => "AcAfDelay42",
        AcAfDelay43 => "AcAfDelay43",
        AcAfDelay44 => "AcAfDelay44",
        PowerLimitChanged => "PowerLimitChanged",
        AcAdapterEvent46 => "AcAdapterEvent46",
        AcAdapterEvent47 => "AcAdapterEvent47",
        HallSensorOn => "HallSensorOn",
        HallSensorOff => "HallSensorOff",
        LidStateChanged => "LidStateChanged",
        BatteryLowTempCheck => "BatteryLowTempCheck",
        FlexiChargerStart => "FlexiChargerStart",
        FlexiChargerStop => "FlexiChargerStop",
        ComboKeyOsd => "ComboKeyOsd (OSD-only)",
        ScreenRotateToggle => "ScreenRotateToggle (software-dispatched)",
        DisplayBrightnessStep4E => "DisplayBrightnessStep4E",
        DisplayBrightnessStep4F => "DisplayBrightnessStep4F",
        BatteryThresholdStore => "BatteryThresholdStore",
        BatteryThresholdRestore => "BatteryThresholdRestore",
        SilentModeOnOsd => "SilentModeOnOsd (OSD-only)",
        SilentModeOffOsd => "SilentModeOffOsd (OSD-only)",
        FlexiAccessOnOsd => "FlexiAccessOnOsd (OSD-only)",
        FlexiAccessOffOsd => "FlexiAccessOffOsd (OSD-only)",
        GraphicsControlOnOsd => "GraphicsControlOnOsd (OSD-only)",
        GraphicsControlOffOsd => "GraphicsControlOffOsd (OSD-only)",
        >= 0x30 and <= 0x38 => "DisplayBrightnessStep",
        _ => null,
    };
}
