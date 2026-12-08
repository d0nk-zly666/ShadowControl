using System.Runtime.InteropServices;

namespace ShadowControl.App.Interop;

internal static class Win32Native
{
    public const uint WmNcLButtonDown = 0x00A1;
    public const nint HtCaption = 2;
    public const int SwRestore = 9;
    public const int SwShow = 5;
    public const int SwHide = 0;

    public const int WsExTopMost = 0x00000008;
    public const int WsExTransparent = 0x00000020;
    public const int WsExToolWindow = 0x00000080;
    public const int WsExLayered = 0x00080000;
    public const int WsExNoActivate = 0x08000000;

    public static readonly nint HwndTopMost = new(-1);
    public const uint SwpNoActivate = 0x0010;
    public const uint SwpShowWindow = 0x0040;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoSize = 0x0001;

    public const byte AcSrcOver = 0x00;
    public const byte AcSrcAlpha = 0x01;
    public const uint UlwAlpha = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    public struct SizeStruct
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    public const int DwmwaWindowCornerPreference = 33;
    public const int DwmwcpDoNotRound = 1;

    public const int AttachParentProcess = -1;
    private const uint Th32csSnapProcess = 0x00000002;
    private const int MaxPath = 260;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)]
        public string szExeFile;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern nint CreateCompatibleDC(nint hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern nint SelectObject(nint hDC, nint hObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(nint hObject);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateLayeredWindow(
        nint hwnd,
        nint hdcDst,
        ref Point pptDst,
        ref SizeStruct psize,
        nint hdcSrc,
        ref Point pptSrc,
        int crKey,
        ref BlendFunction pblend,
        uint dwFlags);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetThreadDesktop(uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint hObj, int nIndex, System.Text.StringBuilder pvInfo, uint nLength, out uint lpnLengthNeeded);

    public static string GetCurrentDesktopName()
    {
        try
        {
            nint hDesk = GetThreadDesktop(GetCurrentThreadId());
            if (hDesk == nint.Zero)
            {
                return string.Empty;
            }
            var sb = new System.Text.StringBuilder(256);
            if (GetUserObjectInformationW(hDesk, 2, sb, (uint)(sb.Capacity * 2), out _))
            {
                return sb.ToString();
            }
        }
        catch
        {
            // Ignore errors.
        }
        return string.Empty;
    }

    /// <summary>
    /// Initiates native borderless window caption dragging from a WebView2 titlebar gesture.
    /// </summary>
    public static void BeginCaptionDrag(nint hWnd)
    {
        if (hWnd == nint.Zero)
        {
            return;
        }

        _ = ReleaseCapture();
        nint lParam = nint.Zero;
        if (GetCursorPos(out Point pt))
        {
            int packed = (pt.Y << 16) | (pt.X & 0xFFFF);
            lParam = packed;
        }
        _ = SendMessage(hWnd, WmNcLButtonDown, HtCaption, lParam);
    }

    /// <summary>
    /// Disables Windows 11 rounded corners on popup menus so square aesthetic stays crisp.
    /// </summary>
    public static void DisableRoundedCorners(nint hWnd)
    {
        if (hWnd == nint.Zero)
        {
            return;
        }

        try
        {
            int pref = DwmwcpDoNotRound;
            _ = DwmSetWindowAttribute(hWnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch
        {
            // Older Windows builds without DWMWA_WINDOW_CORNER_PREFERENCE ignore safely.
        }
    }

    /// <summary>
    /// Fast, low-allocation process executable enumeration via Toolhelp32 snapshot.
    /// </summary>
    public static HashSet<string> GetRunningProcessExeNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        nint snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == nint.Zero || snap == new nint(-1))
        {
            return names;
        }

        try
        {
            var entry = new ProcessEntry32W
            {
                dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>(),
                szExeFile = string.Empty,
            };

            if (Process32FirstW(snap, ref entry))
            {
                do
                {
                    if (!string.IsNullOrWhiteSpace(entry.szExeFile))
                    {
                        names.Add(entry.szExeFile);
                    }
                }
                while (Process32NextW(snap, ref entry));
            }
        }
        finally
        {
            _ = CloseHandle(snap);
        }

        return names;
    }
}
