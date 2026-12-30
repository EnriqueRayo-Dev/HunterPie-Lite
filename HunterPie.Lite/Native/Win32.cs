using System.Runtime.InteropServices;

namespace HunterPie.Lite.Native;

internal static class Win32
{
    // Window Styles
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_VISIBLE = 0x10000000;

    // Extended Window Styles
    public const uint WS_EX_TRANSPARENT = 0x00000020;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public const uint WS_EX_LAYERED = 0x00080000;
    public const uint WS_EX_NOACTIVATE = 0x08000000;
    public const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;

    // GetWindowLong / SetWindowLong indices
    public const int GWL_EXSTYLE = -20;

    // Window Messages
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_SIZE = 0x0005;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_QUIT = 0x0012;
    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_SETCURSOR = 0x0020;
    public const uint WM_NCHITTEST = 0x0084;
    public const uint WM_DPICHANGED = 0x02E0;
    public const uint WM_DISPLAYCHANGE = 0x007E;
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_COMMAND = 0x0111;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_CHAR = 0x0102;
    public const uint WM_SYSKEYDOWN = 0x0104;
    public const uint WM_TIMER = 0x0113;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const uint WM_USER = 0x0400;
    public const uint WM_TRAYICON = WM_USER + 101;
    public const uint WM_OVERLAY_DIRTY = WM_USER + 102;
    public const uint WM_GAME_BOUNDS_CHANGED = WM_USER + 103;
    public const uint WM_APP_EXIT = WM_USER + 104;
    public const uint WM_DESIGN_FOREGROUND_LOST = WM_USER + 105;

    public const int HTTRANSPARENT = -1;
    public const int HTCLIENT = 1;

    // SetWindowPos flags
    public static readonly nint HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;

    // ShowWindow
    public const int SW_HIDE = 0;
    public const int SW_SHOWNOACTIVATE = 4;

    // Virtual Keys & Modifiers
    public const uint VK_BACK = 0x08;
    public const uint VK_RETURN = 0x0D;
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const uint VK_PAUSE = 0x13;
    public const uint VK_ESCAPE = 0x1B;
    public const uint VK_PRIOR = 0x21;
    public const uint VK_NEXT = 0x22;
    public const uint VK_END = 0x23;
    public const uint VK_HOME = 0x24;
    public const uint VK_LEFT = 0x25;
    public const uint VK_UP = 0x26;
    public const uint VK_RIGHT = 0x27;
    public const uint VK_DOWN = 0x28;
    public const uint VK_INSERT = 0x2D;
    public const uint VK_DELETE = 0x2E;
    public const uint VK_C = 0x43;
    public const uint VK_D = 0x44;
    public const uint VK_V = 0x56;
    public const uint CF_UNICODETEXT = 13;
    public const uint GMEM_MOVEABLE = 0x0002;
    public const uint VK_LWIN = 0x5B;
    public const uint VK_RWIN = 0x5C;
    public const uint VK_NUMPAD0 = 0x60;
    public const uint VK_NUMPAD9 = 0x69;
    public const uint VK_MULTIPLY = 0x6A;
    public const uint VK_ADD = 0x6B;
    public const uint VK_SUBTRACT = 0x6D;
    public const uint VK_DECIMAL = 0x6E;
    public const uint VK_DIVIDE = 0x6F;
    public const uint VK_F1 = 0x70;
    public const uint VK_F8 = 0x77;
    public const uint VK_F9 = 0x78;
    public const uint VK_F24 = 0x87;
    public const uint VK_SCROLL = 0x91;
    public const uint VK_LSHIFT = 0xA0;
    public const uint VK_RMENU = 0xA5;
    public const uint VK_OEM_PLUS = 0xBB;
    public const uint VK_OEM_MINUS = 0xBD;
    public const uint VK_OEM_3 = 0xC0;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_VALID_MASK = 0x0007;
    public const uint MOD_NOREPEAT = 0x4000;

    // WinEventHook
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    public const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;
    public const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    // DPI Awareness
    public static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    // Monitor
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint MONITORINFOF_PRIMARY = 0x00000001;
    public const int MDT_EFFECTIVE_DPI = 0;

    // Shell_NotifyIcon
    public const uint NIM_ADD = 0x00000000;
    public const uint NIM_MODIFY = 0x00000001;
    public const uint NIM_DELETE = 0x00000002;
    public const uint NIF_MESSAGE = 0x00000001;
    public const uint NIF_ICON = 0x00000002;
    public const uint NIF_TIP = 0x00000004;
    public const uint NIF_INFO = 0x00000010;
    public const uint NIIF_INFO = 0x00000001;
    public const uint NIIF_WARNING = 0x00000002;

    // Menu flags
    public const uint MF_STRING = 0x00000000;
    public const uint MF_SEPARATOR = 0x00000800;
    public const uint MF_CHECKED = 0x00000008;
    public const uint MF_UNCHECKED = 0x00000000;
    public const uint MF_POPUP = 0x00000010;
    public const uint MF_GRAYED = 0x00000001;
    public const uint TPM_RETURNCMD = 0x0100;
    public const uint TPM_RIGHTBUTTON = 0x0002;
    public const uint TPM_BOTTOMALIGN = 0x0020;

    // LoadImage
    public const uint IMAGE_ICON = 1;
    public const uint LR_LOADFROMFILE = 0x00000010;
    public const uint LR_DEFAULTSIZE = 0x00000040;
    public static readonly nint IDI_APPLICATION = new(32512);
    public static readonly nint IDC_ARROW = new(32512);
    public static readonly nint IDC_SIZEWE = new(32644);
    public static readonly nint IDC_SIZEALL = new(32646);

    // GDI stock objects
    public const int DKGRAY_BRUSH = 3;

    // SystemMetrics
    public const int SM_CXSCREEN = 0;
    public const int SM_CYSCREEN = 1;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    public delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    public delegate nint WndProcDelegate(nint hWnd, uint msg, nuint wParam, nint lParam);
    public delegate void WinEventDelegate(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    public readonly record struct DisplayMonitorInfo(
        int Index,
        string DeviceName,
        RECT Bounds,
        uint Dpi,
        bool IsPrimary);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("gdi32.dll")]
    public static extern nint GetStockObject(int i);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetProcessDpiAwarenessContext(nint value);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    public static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern nint DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetClientRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll")]
    public static extern nint SetFocus(nint hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    public static string GetWindowClassName(nint hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return string.Empty;

        var sb = new System.Text.StringBuilder(128);
        int len = GetClassNameW(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    public static void ForceForegroundWindow(nint targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd))
            return;

        nint currentFg = GetForegroundWindow();
        if (currentFg == targetHwnd)
            return;

        uint fgThread = currentFg != IntPtr.Zero ? GetWindowThreadProcessId(currentFg, out _) : 0;
        uint curThread = GetCurrentThreadId();
        bool attached = false;

        try
        {
            if (fgThread != 0 && fgThread != curThread)
                attached = AttachThreadInput(curThread, fgThread, true);

            BringWindowToTop(targetHwnd);
            SetForegroundWindow(targetHwnd);
            SetFocus(targetHwnd);
        }
        finally
        {
            if (attached)
                AttachThreadInput(curThread, fgThread, false);
        }
    }

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern nint SetCapture(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern nint SetCursor(nint hCursor);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint LoadCursorW(nint hInstance, nint lpCursorName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint LoadImageW(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll")]
    public static extern nint LoadIconW(nint hInstance, nint lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(nint hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nuint SetTimer(nint hWnd, nuint nIDEvent, uint uElapse, nint lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool KillTimer(nint hWnd, nuint uIDEvent);

    [DllImport("user32.dll")]
    public static extern nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(nint hWinEventHook);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    // Menus
    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    // Shell_NotifyIcon
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    // Clipboard (CF_UNICODETEXT)
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);

    public static string? TryGetClipboardText(nint ownerHwnd = 0)
    {
        try
        {
            if (!OpenClipboard(ownerHwnd))
                return null;

            try
            {
                nint hData = GetClipboardData(CF_UNICODETEXT);
                if (hData == IntPtr.Zero)
                    return null;

                nint pData = GlobalLock(hData);
                if (pData == IntPtr.Zero)
                    return null;

                try
                {
                    string? text = Marshal.PtrToStringUni(pData);
                    if (string.IsNullOrEmpty(text))
                        return null;
                    return text.Length > 512 ? text[..512] : text;
                }
                finally
                {
                    GlobalUnlock(hData);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
            return null;
        }
    }

    public static bool TrySetClipboardText(string text, nint ownerHwnd = 0)
    {
        if (text is null)
            return false;

        try
        {
            if (!OpenClipboard(ownerHwnd))
                return false;

            try
            {
                if (!EmptyClipboard())
                    return false;

                int byteCount = (text.Length + 1) * sizeof(char);
                nint hGlobal = GlobalAlloc(GMEM_MOVEABLE, (nuint)byteCount);
                if (hGlobal == IntPtr.Zero)
                    return false;

                nint pGlobal = GlobalLock(hGlobal);
                if (pGlobal == IntPtr.Zero)
                {
                    GlobalFree(hGlobal);
                    return false;
                }

                try
                {
                    unsafe
                    {
                        fixed (char* src = text)
                            Buffer.MemoryCopy(src, (void*)pGlobal, byteCount, text.Length * sizeof(char));
                        *((char*)pGlobal + text.Length) = '\0';
                    }
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                // Ownership transfers to Windows when SetClipboardData succeeds; free ONLY on failure.
                if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                {
                    GlobalFree(hGlobal);
                    return false;
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
            return false;
        }
    }

    // WinMM asynchronous WAV audio playback (zero external dependencies)
    public const uint SND_ASYNC = 0x0001;
    public const uint SND_NODEFAULT = 0x0002;
    public const uint SND_FILENAME = 0x00020000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool PlaySoundW(string? pszSound, nint hmod, uint fdwSound);

    public static void PlayWavAsync(string filePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(filePath) && System.IO.File.Exists(filePath))
                PlaySoundW(filePath, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);
        }
        catch
        {
            // Audio device unavailable; keep visual animation running smoothly
        }
    }

    public static void StopWavPlayback()
    {
        try
        {
            PlaySoundW(null, IntPtr.Zero, SND_ASYNC);
        }
        catch
        {
            // Ignore audio stop errors
        }
    }

    public static int GetXParam(nint lParam) => (short)(lParam.ToInt64() & 0xFFFF);
    public static int GetYParam(nint lParam) => (short)((lParam.ToInt64() >> 16) & 0xFFFF);
    public static int GetWheelDelta(nuint wParam) => (short)((wParam.ToUInt64() >> 16) & 0xFFFF);
    public static bool IsCtrlPressed() => (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    public static bool IsShiftPressed() => (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
    public static bool IsAltPressed() => (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;

    public static uint GetCurrentHotkeyModifiers()
    {
        uint mods = 0;
        if (IsAltPressed()) mods |= MOD_ALT;
        if (IsCtrlPressed()) mods |= MOD_CONTROL;
        if (IsShiftPressed()) mods |= MOD_SHIFT;
        return mods;
    }

    public static bool IsModifierVirtualKey(uint vk) =>
        vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN
        || (vk >= VK_LSHIFT && vk <= VK_RMENU);

    public static bool IsAllowedHotkey(uint vk, uint modifiers)
    {
        if (vk == 0 || vk <= 0x06 || vk == VK_ESCAPE || IsModifierVirtualKey(vk))
            return false;

        bool isBareSafeKey = (vk >= VK_F1 && vk <= VK_F24)
            || vk is VK_SCROLL or VK_PAUSE or VK_INSERT or VK_DELETE or VK_HOME or VK_END or VK_PRIOR or VK_NEXT or VK_OEM_3
            || (vk >= VK_NUMPAD0 && vk <= VK_DIVIDE);

        if (isBareSafeKey)
            return true;

        // Letters, digits, and standard keys require Ctrl or Alt so gameplay movement/typing is never broken.
        return (modifiers & (MOD_CONTROL | MOD_ALT)) != 0;
    }

    public static string FormatHotkey(uint vk, uint modifiers)
    {
        if (vk == 0)
            return string.Empty;

        string keyName = vk switch
        {
            VK_SCROLL => "ScrollLock",
            VK_PAUSE => "Pause",
            VK_INSERT => "Insert",
            VK_DELETE => "Delete",
            VK_HOME => "Home",
            VK_END => "End",
            VK_PRIOR => "PgUp",
            VK_NEXT => "PgDn",
            VK_MULTIPLY => "Num *",
            VK_ADD => "Num +",
            VK_SUBTRACT => "Num -",
            VK_DECIMAL => "Num .",
            VK_DIVIDE => "Num /",
            VK_OEM_3 => "~",
            >= VK_F1 and <= VK_F24 => $"F{vk - VK_F1 + 1}",
            >= VK_NUMPAD0 and <= VK_NUMPAD9 => $"Num {vk - VK_NUMPAD0}",
            >= 0x30 and <= 0x39 => ((char)vk).ToString(),
            >= 0x41 and <= 0x5A => ((char)vk).ToString(),
            _ => $"Key 0x{vk:X2}"
        };

        var sb = new System.Text.StringBuilder(24);
        if ((modifiers & MOD_CONTROL) != 0) sb.Append("Ctrl+");
        if ((modifiers & MOD_ALT) != 0) sb.Append("Alt+");
        if ((modifiers & MOD_SHIFT) != 0) sb.Append("Shift+");
        sb.Append(keyName);
        return sb.ToString();
    }

    public static uint GetMonitorDpi(nint hMonitor)
    {
        if (hMonitor != IntPtr.Zero)
        {
            try
            {
                if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 48)
                    return dpiX;
            }
            catch
            {
                // Fallback if shcore is unavailable
            }
        }
        return 96;
    }

    public static List<DisplayMonitorInfo> GetMonitors()
    {
        var raw = new List<(string device, RECT bounds, uint dpi, bool isPrimary)>(4);

        MonitorEnumProc callback = (nint hMon, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (GetMonitorInfoW(hMon, ref info) && info.rcMonitor.Width > 0 && info.rcMonitor.Height > 0)
            {
                bool isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                uint dpi = GetMonitorDpi(hMon);
                string dev = string.IsNullOrWhiteSpace(info.szDevice) ? $"DISPLAY_{raw.Count + 1}" : info.szDevice;
                raw.Add((dev, info.rcMonitor, dpi, isPrimary));
            }
            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);

        if (raw.Count == 0)
        {
            RECT primary = GetPrimaryMonitorRect();
            return [new DisplayMonitorInfo(1, @"\\.\DISPLAY1", primary, 96, true)];
        }

        // Deterministic ordering: Primary monitor = 1, then secondary monitors left-to-right, top-to-bottom
        raw.Sort(static (a, b) =>
        {
            if (a.isPrimary != b.isPrimary)
                return a.isPrimary ? -1 : 1;
            int cmpX = a.bounds.Left.CompareTo(b.bounds.Left);
            return cmpX != 0 ? cmpX : a.bounds.Top.CompareTo(b.bounds.Top);
        });

        var result = new List<DisplayMonitorInfo>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            var item = raw[i];
            result.Add(new DisplayMonitorInfo(i + 1, item.device, item.bounds, item.dpi, item.isPrimary));
        }
        return result;
    }

    public static RECT GetVirtualScreenRect()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
            return GetPrimaryMonitorRect();

        return new RECT
        {
            Left = x,
            Top = y,
            Right = x + w,
            Bottom = y + h
        };
    }

    public static RECT GetPrimaryMonitorRect()
    {
        nint monitor = MonitorFromWindow(IntPtr.Zero, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfoW(monitor, ref info))
            return info.rcMonitor;

        return new RECT
        {
            Left = 0,
            Top = 0,
            Right = Math.Max(1280, GetSystemMetrics(SM_CXSCREEN)),
            Bottom = Math.Max(720, GetSystemMetrics(SM_CYSCREEN))
        };
    }

    public static bool TryGetClientScreenRect(nint hwnd, out RECT rect)
    {
        rect = default;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd))
            return false;

        if (!GetClientRect(hwnd, out RECT client) || client.Width <= 0 || client.Height <= 0)
            return false;

        var topLeft = new POINT { X = client.Left, Y = client.Top };
        if (!ClientToScreen(hwnd, ref topLeft))
            return false;

        rect = new RECT
        {
            Left = topLeft.X,
            Top = topLeft.Y,
            Right = topLeft.X + client.Width,
            Bottom = topLeft.Y + client.Height
        };
        return true;
    }
}
