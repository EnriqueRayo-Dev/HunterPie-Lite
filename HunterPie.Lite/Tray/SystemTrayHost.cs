using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Native;
using HunterPie.Lite.Overlay;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace HunterPie.Lite.Tray;

/// <summary>
/// Minimalist Win32 System Tray host (Shell_NotifyIconW + compact 5-item menu).
/// Full configuration lives inside the interactive Design Mode Settings Panel so the tray stays clean and small.
/// </summary>
public sealed class SystemTrayHost : IDisposable
{
    private const uint TrayIconId = 1;

    private const uint CmdDesignMode = 1001;
    private const uint CmdShowOverlay = 1002;
    private const uint CmdDemoMode = 1003;
    private const uint CmdOpenLog = 1004;
    private const uint CmdExit = 1005;

    private readonly OverlayWindow _window;
    private readonly WildsBackendHost _backend;
    private readonly LiteConfig _config;
    private readonly LiteLocalizationRepository _loc;
    private readonly string _logPath;

    private nint _hIcon;
    private bool _ownsIcon;
    private bool _iconAdded;
    private BackendConnectionState _state = BackendConnectionState.Waiting;
    private string _statusDetail = string.Empty;
    private bool _disposed;

    public SystemTrayHost(
        OverlayWindow window,
        WildsBackendHost backend,
        LiteConfig config,
        LiteLocalizationRepository loc,
        string logPath)
    {
        _window = window;
        _backend = backend;
        _config = config;
        _loc = loc;
        _logPath = logPath;

        LoadTrayIcon();
        AddTrayIcon();

        _window.TrayMessageReceived += OnTrayMessage;
        _backend.ConnectionStateChanged += OnConnectionStateChanged;
    }

    public void RefreshStatusTooltip() => UpdateTooltipAndBalloon();

    public static void OpenShellFile(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { }
    }

    private void LoadTrayIcon()
    {
        string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Icon.ico");
        if (File.Exists(iconPath))
        {
            _hIcon = Win32.LoadImageW(IntPtr.Zero, iconPath, Win32.IMAGE_ICON, 32, 32, Win32.LR_LOADFROMFILE);
            if (_hIcon != IntPtr.Zero)
            {
                _ownsIcon = true;
                return;
            }
        }

        _hIcon = Win32.LoadIconW(IntPtr.Zero, Win32.IDI_APPLICATION);
    }

    private void AddTrayIcon()
    {
        var nid = CreateBaseNotifyData();
        nid.uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP;
        nid.szTip = TruncateTip(GetStatusTooltip());

        _iconAdded = Win32.Shell_NotifyIconW(Win32.NIM_ADD, ref nid);
    }

    private void UpdateTooltipAndBalloon(string? balloonTitle = null, string? balloonBody = null, bool isWarning = false)
    {
        if (!_iconAdded || _disposed)
            return;

        var nid = CreateBaseNotifyData();
        nid.uFlags = Win32.NIF_TIP;
        nid.szTip = TruncateTip(GetStatusTooltip());

        if (!string.IsNullOrWhiteSpace(balloonTitle) && !string.IsNullOrWhiteSpace(balloonBody))
        {
            nid.uFlags |= Win32.NIF_INFO;
            nid.szInfoTitle = balloonTitle.Length > 60 ? balloonTitle[..60] : balloonTitle;
            nid.szInfo = balloonBody.Length > 250 ? balloonBody[..250] : balloonBody;
            nid.dwInfoFlags = isWarning ? Win32.NIIF_WARNING : Win32.NIIF_INFO;
        }

        Win32.Shell_NotifyIconW(Win32.NIM_MODIFY, ref nid);
    }

    private Win32.NOTIFYICONDATAW CreateBaseNotifyData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<Win32.NOTIFYICONDATAW>(),
        hWnd = _window.Handle,
        uID = TrayIconId,
        uCallbackMessage = Win32.WM_TRAYICON,
        hIcon = _hIcon,
        szTip = "HunterPie.Lite",
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private void OnConnectionStateChanged(BackendConnectionState state, string detail)
    {
        _state = state;
        _statusDetail = detail;

        switch (state)
        {
            case BackendConnectionState.AccessDenied:
                UpdateTooltipAndBalloon("HunterPie.Lite", _loc.UiText("STATUS_ADMIN_NEEDED"), isWarning: true);
                break;

            case BackendConnectionState.UnsupportedPatch:
                UpdateTooltipAndBalloon("HunterPie.Lite", $"{_loc.UiText("STATUS_UNSUPPORTED_PATCH")} (v{detail})", isWarning: true);
                break;

            default:
                UpdateTooltipAndBalloon();
                break;
        }
    }

    private void OnTrayMessage(uint mouseMsg, nint hwnd)
    {
        if (mouseMsg == Win32.WM_RBUTTONUP)
            ShowContextMenu();
        else if (mouseMsg == Win32.WM_LBUTTONUP)
            _window.ToggleDesignMode();
    }

    private void ShowContextMenu()
    {
        nint menu = Win32.CreatePopupMenu();
        if (menu == IntPtr.Zero)
            return;

        try
        {
            Win32.AppendMenuW(menu, Win32.MF_STRING | Win32.MF_GRAYED, 0, GetStatusLine());
            Win32.AppendMenuW(menu, Win32.MF_SEPARATOR, 0, null);

            Win32.AppendMenuW(menu, Win32.MF_STRING | (_window.IsDesignMode ? Win32.MF_CHECKED : Win32.MF_UNCHECKED), CmdDesignMode, _loc.UiText("TRAY_DESIGN_MODE"));
            Win32.AppendMenuW(menu, Win32.MF_STRING | (_config.OverlayEnabled ? Win32.MF_CHECKED : Win32.MF_UNCHECKED), CmdShowOverlay, _loc.UiText("TRAY_SHOW_OVERLAY"));
            Win32.AppendMenuW(menu, Win32.MF_STRING | (_backend.IsDemoMode ? Win32.MF_CHECKED : Win32.MF_UNCHECKED), CmdDemoMode, _loc.UiText("TRAY_DEMO_MODE"));
            Win32.AppendMenuW(menu, Win32.MF_SEPARATOR, 0, null);

            Win32.AppendMenuW(menu, Win32.MF_STRING, CmdOpenLog, _loc.UiText("TRAY_OPEN_LOG"));
            Win32.AppendMenuW(menu, Win32.MF_STRING, CmdExit, _loc.UiText("TRAY_EXIT"));

            Win32.GetCursorPos(out Win32.POINT pt);
            Win32.SetForegroundWindow(_window.Handle);
            uint cmd = Win32.TrackPopupMenu(
                menu,
                Win32.TPM_RETURNCMD | Win32.TPM_RIGHTBUTTON | Win32.TPM_BOTTOMALIGN,
                pt.X,
                pt.Y,
                0,
                _window.Handle,
                IntPtr.Zero
            );

            if (cmd != 0)
                HandleCommand(cmd);
        }
        finally
        {
            Win32.DestroyMenu(menu);
        }
    }

    private void HandleCommand(uint cmd)
    {
        switch (cmd)
        {
            case CmdDesignMode:
                _window.ToggleDesignMode();
                return;

            case CmdShowOverlay:
                _window.ToggleOverlayEnabled();
                return;

            case CmdDemoMode:
                _backend.SetDemoMode(!_backend.IsDemoMode);
                _window.RequestRedraw();
                return;

            case CmdOpenLog:
                OpenShellFile(_logPath);
                return;

            case CmdExit:
                _window.RequestExit();
                return;
        }
    }

    private string GetStatusLine() => _state switch
    {
        BackendConnectionState.Attached => $"v{Program.AppVersion} • {_loc.UiText("STATUS_ATTACHED")} (v{_statusDetail})",
        BackendConnectionState.Demo => $"v{Program.AppVersion} • {_loc.UiText("DEMO_MODE_TAG")}",
        BackendConnectionState.AccessDenied => $"v{Program.AppVersion} • {_loc.UiText("STATUS_ADMIN_NEEDED")}",
        BackendConnectionState.UnsupportedPatch => $"v{Program.AppVersion} • {_loc.UiText("STATUS_UNSUPPORTED_PATCH")} (v{_statusDetail})",
        _ => $"v{Program.AppVersion} • {_loc.UiText("STATUS_WAITING")}"
    };

    private string GetStatusTooltip() => $"HunterPie.Lite {GetStatusLine()}";

    private static string TruncateTip(string tip) =>
        tip.Length > 120 ? tip[..120] : tip;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _window.TrayMessageReceived -= OnTrayMessage;
        _backend.ConnectionStateChanged -= OnConnectionStateChanged;

        if (_iconAdded)
        {
            var nid = CreateBaseNotifyData();
            Win32.Shell_NotifyIconW(Win32.NIM_DELETE, ref nid);
            _iconAdded = false;
        }

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            Win32.DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }
    }
}
