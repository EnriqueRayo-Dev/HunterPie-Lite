using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Native;
using HunterPie.Lite.Overlay.Widgets;
using HunterPie.Lite.Sync;
using HunterPie.Lite.Update;
using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace HunterPie.Lite.Overlay;

/// <summary>
/// Single-HWND DirectComposition + Direct2D overlay window.
/// - Normal Mode: WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOREDIRECTIONBITMAP (100% click-through to game & Windows).
/// - Design Mode: blocks clicks into the game underneath with a subtle dark veil so misclicks NEVER hit game menus/exit,
///   while automatically exiting & saving if you press Esc/ScrollLock, right-click the backdrop, click the exit button, or Alt+Tab away!
/// - Matches HunterPie visibility rules: Damage widget shows in hunting zone/quest, Monster widget follows target filter,
///   hides on game UI open (optional) and hides when game loses focus.
/// </summary>
public sealed class OverlayWindow : IDisposable
{
    private const int HotkeyDesignModeId = 1;
    private const int HotkeyToggleOverlayId = 2;
    private const int HotkeyEscapeDesignId = 3;
    private const int HotkeyDesignModeAltId = 4;

    private const nuint RenderThrottleTimerId = 10;
    private const nuint BoundsSyncTimerId = 11;

    private const double DesignModeForegroundGraceMs = 450.0;
    private const double HotkeyToggleDebounceMs = 180.0;

    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly LiteConfig _config;
    private readonly LiteLocalizationRepository _localization;
    private readonly OverlayMpoExperimentMode _mpoExperimentMode;
    private readonly WidgetLayoutManager _layout;
    private readonly DesignSettingsPanel _settingsPanel;
    private readonly ArkveldEasterEgg _arkveldEasterEgg = new();
    private readonly Win32.WndProcDelegate _wndProcDelegate;
    private readonly Win32.WinEventDelegate _winEventDelegate;

    private nint _hwnd;
    private nint _foregroundHook;
    private nint _locationHook;
    private nint _minimizeHook;
    private DirectCompositionSurface? _surface;

    private OverlaySnapshot _snapshot = OverlaySnapshot.Empty;
    private SyncStatusSnapshot _syncStatus = SyncStatusSnapshot.Off;
    private bool _designMode;
    private bool _isClickThrough = true;
    private bool _isDirty = true;
    private bool _renderTimerArmed;
    private long _lastRenderTimestamp;
    private bool _isVisible;
    private nint _trackedGameHwnd;
    private uint _trackedGamePid;
    private long _designModeEnteredTimestamp;
    private long _lastDesignHotkeyTimestamp;
    private bool _sawDesignRightButtonDown;
    private Win32.RECT _currentBounds;
    private List<Win32.DisplayMonitorInfo> _monitors = new();
    private Win32.RECT _uiAnchorPixelRect;
    private bool _disposed;

    private RectangleF _bannerBounds;
    private RectangleF _configButtonBounds;
    private RectangleF _exitButtonBounds;
    private bool _configButtonHovered;
    private bool _exitButtonHovered;

    public nint Handle => _hwnd;
    public bool IsDesignMode => _designMode;
    public DesignSettingsPanel SettingsPanel => _settingsPanel;

    public event Action<bool>? DesignModeChanged;
    public event Action<bool>? OverlayVisibilityToggled;
    public event Action<uint, nint>? TrayMessageReceived;
    public event Action<int>? MenuCommandReceived;

    public OverlayWindow(
        LiteConfig config,
        LiteLocalizationRepository localization,
        OverlayMpoExperimentMode mpoExperimentMode = OverlayMpoExperimentMode.Default)
    {
        _config = config;
        _localization = localization;
        _mpoExperimentMode = mpoExperimentMode;
        _layout = new WidgetLayoutManager(config);
        _settingsPanel = new DesignSettingsPanel(config, localization);
        _settingsPanel.ConfigureEasterEgg(
            triggerEasterEgg: () =>
            {
                if (_arkveldEasterEgg.Trigger())
                    RenderNow();
            },
            isEasterEggActive: () => _arkveldEasterEgg.IsActive);
        _settingsPanel.ConfigureHotkeys(
            reloadHotkeys: ReloadHotkeys,
            setCaptureSuspended: SetHotkeysSuspendedForCapture);
        _wndProcDelegate = WndProc;
        _winEventDelegate = OnWinEvent;

        CreateNativeWindow();
        RegisterHotkeys();
        InstallWinEventHooks();
    }

    public void UpdateSnapshot(OverlaySnapshot snapshot)
    {
        Volatile.Write(ref _snapshot, snapshot);
        if (_hwnd != IntPtr.Zero && !_disposed)
            Win32.PostMessageW(_hwnd, Win32.WM_OVERLAY_DIRTY, 0, 0);
    }

    public void UpdateSyncStatus(SyncStatusSnapshot status)
    {
        SyncStatusSnapshot prev = Interlocked.Exchange(ref _syncStatus, status);

        // Avoid waking DWM with full-screen Present()+Commit() on every 5s ping/pong RTT tick during gameplay:
        // in-game widgets only render the coarse HOST / SYNC / LOCAL pill (not RTT ms).
        bool visibleBadgeChanged = _config.Sync.ShowSyncBadge
            && GetSyncBadgeVisualBucket(prev.State) != GetSyncBadgeVisualBucket(status.State);

        if (_designMode || visibleBadgeChanged)
            RequestRedraw();
    }

    private static int GetSyncBadgeVisualBucket(SyncConnectionState state) => state switch
    {
        SyncConnectionState.Hosting => 1,
        SyncConnectionState.ConnectedAsClient => 2,
        SyncConnectionState.FallbackLocal or SyncConnectionState.Reconnecting => 3,
        _ => 0
    };

    public void UpdateAppUpdateStatus(UpdateStatusSnapshot status)
    {
        if (_designMode)
            RequestRedraw();
    }

    public void RequestRedraw()
    {
        if (_hwnd != IntPtr.Zero && !_disposed)
            Win32.PostMessageW(_hwnd, Win32.WM_OVERLAY_DIRTY, 0, 0);
    }

    public void SetDesignMode(bool enabled) => SetDesignMode(enabled, "api");

    internal void SetDesignMode(bool enabled, string reason)
    {
        if (_designMode == enabled)
            return;

        _designMode = enabled;
        _configButtonHovered = false;
        _exitButtonHovered = false;
        _sawDesignRightButtonDown = false;

        if (_designMode)
        {
            _designModeEnteredTimestamp = Stopwatch.GetTimestamp();
            _settingsPanel.IsOpen = true;
            Win32.RegisterHotKey(_hwnd, HotkeyEscapeDesignId, Win32.MOD_NOREPEAT, Win32.VK_ESCAPE);
            // Take true foreground focus away from MH Wilds so Raw Input / DirectInput mouse & keyboard
            // CANNOT reach the game while editing widgets!
            SetClickThrough(false);
            UpdateVisibilityAndBounds();
            Win32.SetWindowPos(
                _hwnd,
                Win32.HWND_TOPMOST,
                0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_SHOWWINDOW
            );
            Win32.ForceForegroundWindow(_hwnd);
            _logger.Info($"Design Mode enabled (reason={reason}, trackedGameHwnd=0x{_trackedGameHwnd:X}, gamePid={_trackedGamePid})");
        }
        else
        {
            if (_settingsPanel.IsCapturingHotkey)
                _settingsPanel.CancelHotkeyCapture();
            if (_settingsPanel.IsEditingText)
                _settingsPanel.CommitActiveTextField();
            Win32.UnregisterHotKey(_hwnd, HotkeyEscapeDesignId);
            bool wasDragging = _layout.OnPointerUp() | _settingsPanel.OnPointerUp();
            if (wasDragging)
                Win32.ReleaseCapture();
            SetClickThrough(true);
            _config.Save();
            _logger.Info($"Design Mode disabled (reason={reason})");

            // Return foreground focus cleanly back to MH Wilds if our overlay was the active window
            if (_trackedGameHwnd != IntPtr.Zero
                && Win32.IsWindow(_trackedGameHwnd)
                && !Win32.IsIconic(_trackedGameHwnd)
                && Win32.GetForegroundWindow() == _hwnd)
            {
                Win32.ForceForegroundWindow(_trackedGameHwnd);
            }
        }

        DesignModeChanged?.Invoke(_designMode);
        UpdateVisibilityAndBounds();
        RenderNow();
    }

    public void ToggleDesignMode() => SetDesignMode(!_designMode, "toggle");

    internal static bool ShouldAutoExitDesignOnForeground(
        nint liveFg,
        nint overlayHwnd,
        nint trackedGameHwnd,
        uint liveFgPid,
        uint ownPid,
        uint trackedGamePid,
        string? liveFgClass,
        double elapsedSinceEnterMs)
    {
        if (elapsedSinceEnterMs < DesignModeForegroundGraceMs)
            return false;

        if (liveFg == IntPtr.Zero || liveFg == overlayHwnd || liveFg == trackedGameHwnd)
            return false;

        if (liveFgPid != 0 && (liveFgPid == ownPid || (trackedGamePid != 0 && liveFgPid == trackedGamePid)))
            return false;

        if (!string.IsNullOrEmpty(liveFgClass) && IsTransientShellClass(liveFgClass))
            return false;

        return true;
    }

    private static bool IsTransientShellClass(string className) =>
        className.Equals("Progman", StringComparison.OrdinalIgnoreCase)
        || className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase)
        || className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
        || className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
        || className.Equals("NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase)
        || className.Equals("TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase)
        || className.Equals("TaskListThumbnailWnd", StringComparison.OrdinalIgnoreCase);

    public void ToggleOverlayEnabled()
    {
        _config.OverlayEnabled = !_config.OverlayEnabled;
        _config.Save();
        OverlayVisibilityToggled?.Invoke(_config.OverlayEnabled);
        UpdateVisibilityAndBounds();
        if (_isVisible)
            RenderNow();
    }

    public void ResetLayout()
    {
        float dipW = _surface?.DipWidth ?? 1920f;
        float dipH = _surface?.DipHeight ?? 1080f;
        _layout.ResetDefaults(dipW, dipH, GetUiAnchorDipRect(dipW, dipH));
        _config.Save();
        RequestRedraw();
    }

    public void ApplyDisplayTargetChange()
    {
        _settingsPanel.ResetDefaultPosition();
        UpdateVisibilityAndBounds();
        RenderNow();
    }

    public void RequestExit()
    {
        if (_hwnd != IntPtr.Zero)
            Win32.PostMessageW(_hwnd, Win32.WM_APP_EXIT, 0, 0);
    }

    public void RunMessageLoop()
    {
        UpdateVisibilityAndBounds();
        RenderNow();

        while (Win32.GetMessageW(out Win32.MSG msg, IntPtr.Zero, 0, 0) > 0)
        {
            Win32.TranslateMessage(ref msg);
            Win32.DispatchMessageW(ref msg);
        }
    }

    private void CreateNativeWindow()
    {
        nint hInstance = Win32.GetModuleHandleW(null);
        const string className = "HunterPieLiteOverlayWindowClass";

        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            hCursor = Win32.LoadCursorW(IntPtr.Zero, Win32.IDC_ARROW),
            hbrBackground = _mpoExperimentMode.UseStaticGdiOnly() ? Win32.GetStockObject(Win32.DKGRAY_BRUSH) : IntPtr.Zero,
            lpszClassName = className
        };

        Win32.RegisterClassExW(ref wc);

        _monitors = Win32.GetMonitors();
        _currentBounds = _monitors.Count > 0 ? _monitors[0].Bounds : Win32.GetPrimaryMonitorRect();
        _uiAnchorPixelRect = new Win32.RECT { Left = 0, Top = 0, Right = _currentBounds.Width, Bottom = _currentBounds.Height };

        uint exStyle = Win32.WS_EX_TOPMOST
            | Win32.WS_EX_TOOLWINDOW
            | Win32.WS_EX_NOACTIVATE;

        if (_mpoExperimentMode.UseNoRedirectionBitmap())
            exStyle |= Win32.WS_EX_NOREDIRECTIONBITMAP;
        if (_mpoExperimentMode.UseLayeredStyle())
            exStyle |= Win32.WS_EX_LAYERED;
        if (!_mpoExperimentMode.UseHwndSwapChain() && !_mpoExperimentMode.UseStaticGdiOnly())
            exStyle |= Win32.WS_EX_TRANSPARENT;

        if (_mpoExperimentMode != OverlayMpoExperimentMode.Default)
            _logger.Info($"Creating overlay HWND (mode={_mpoExperimentMode.ToCliName()}, exStyle=0x{exStyle:X8})");

        _hwnd = Win32.CreateWindowExW(
            dwExStyle: exStyle,
            lpClassName: className,
            lpWindowName: "HunterPie.Lite Overlay",
            dwStyle: Win32.WS_POPUP,
            x: _currentBounds.Left,
            y: _currentBounds.Top,
            nWidth: _currentBounds.Width,
            nHeight: _currentBounds.Height,
            hWndParent: IntPtr.Zero,
            hMenu: IntPtr.Zero,
            hInstance: hInstance,
            lpParam: IntPtr.Zero
        );

        if (_hwnd == IntPtr.Zero)
            throw new InvalidOperationException($"Failed to create overlay window (Win32 error {Marshal.GetLastWin32Error()}).");

        if (_mpoExperimentMode.UseStaticGdiOnly())
        {
            _surface = null;
            _logger.Info("Overlay Surface: STATIC GDI ONLY (zero D3D11/DXGI/DirectComposition)");
        }
        else
        {
            uint dpi = Win32.GetDpiForWindow(_hwnd);
            _surface = new DirectCompositionSurface(_hwnd, _currentBounds.Width, _currentBounds.Height, dpi == 0 ? 96f : dpi, _mpoExperimentMode);
        }

        Win32.SetTimer(_hwnd, BoundsSyncTimerId, 2000, IntPtr.Zero);
    }

    private void RegisterHotkeys() => ReloadHotkeys();

    private void UnregisterGlobalHotkeys()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        Win32.UnregisterHotKey(_hwnd, HotkeyDesignModeId);
        Win32.UnregisterHotKey(_hwnd, HotkeyDesignModeAltId);
        Win32.UnregisterHotKey(_hwnd, HotkeyToggleOverlayId);
    }

    private void SetHotkeysSuspendedForCapture(bool suspended)
    {
        if (suspended)
            UnregisterGlobalHotkeys();
        else
            ReloadHotkeys();
    }

    public bool ReloadHotkeys()
    {
        if (_hwnd == IntPtr.Zero)
            return false;

        UnregisterGlobalHotkeys();

        bool allOk = true;
        if (_config.DesignModeVirtualKey != 0)
            allOk &= Win32.RegisterHotKey(_hwnd, HotkeyDesignModeId, _config.DesignModeModifiers | Win32.MOD_NOREPEAT, _config.DesignModeVirtualKey);

        if (_config.DesignModeAltVirtualKey != 0)
            allOk &= Win32.RegisterHotKey(_hwnd, HotkeyDesignModeAltId, _config.DesignModeAltModifiers | Win32.MOD_NOREPEAT, _config.DesignModeAltVirtualKey);

        if (_config.ToggleOverlayVirtualKey != 0)
            allOk &= Win32.RegisterHotKey(_hwnd, HotkeyToggleOverlayId, _config.ToggleOverlayModifiers | Win32.MOD_NOREPEAT, _config.ToggleOverlayVirtualKey);

        return allOk;
    }

    private void InstallWinEventHooks()
    {
        const uint flags = Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS;

        _foregroundHook = Win32.SetWinEventHook(
            Win32.EVENT_SYSTEM_FOREGROUND,
            Win32.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventDelegate,
            0, 0, flags);

        _locationHook = Win32.SetWinEventHook(
            Win32.EVENT_OBJECT_LOCATIONCHANGE,
            Win32.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero,
            _winEventDelegate,
            0, 0, flags);

        _minimizeHook = Win32.SetWinEventHook(
            Win32.EVENT_SYSTEM_MINIMIZESTART,
            Win32.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero,
            _winEventDelegate,
            0, 0, flags);
    }

    private void OnWinEvent(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return;

        if (eventType == Win32.EVENT_OBJECT_LOCATIONCHANGE && (idObject != 0 || hwnd != _trackedGameHwnd))
            return;

        // Verify asynchronously on UI thread against live foreground window & grace period so
        // DX12 focus bounces, stale tray events, or same-PID game windows never kill Design Mode.
        if (eventType == Win32.EVENT_SYSTEM_FOREGROUND
            && _designMode
            && hwnd != IntPtr.Zero
            && hwnd != _hwnd)
        {
            Win32.PostMessageW(_hwnd, Win32.WM_DESIGN_FOREGROUND_LOST, 0, hwnd);
            return;
        }

        Win32.PostMessageW(_hwnd, Win32.WM_GAME_BOUNDS_CHANGED, 0, 0);
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero || _isClickThrough == clickThrough)
            return;

        _isClickThrough = clickThrough;
        long exStyle = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64();
        long clickThroughMask = Win32.WS_EX_NOACTIVATE;
        if (_mpoExperimentMode.UseLayeredStyle())
            clickThroughMask |= Win32.WS_EX_LAYERED;
        if (!_mpoExperimentMode.UseHwndSwapChain() && !_mpoExperimentMode.UseStaticGdiOnly())
            clickThroughMask |= Win32.WS_EX_TRANSPARENT;

        if (clickThrough)
            exStyle |= clickThroughMask;
        else
            exStyle &= ~clickThroughMask;

        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new nint(exStyle));
        Win32.SetWindowPos(
            _hwnd,
            IntPtr.Zero,
            0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED
        );
    }

    private Win32.RECT ResolveDesiredBounds(bool hasTrackedWindow, Win32.RECT gameRect, out uint desiredDpi, out Win32.RECT uiAnchorPixelRect)
    {
        Win32.RECT baseRect = ResolveBaseDesiredBounds(hasTrackedWindow, gameRect, out desiredDpi, out uiAnchorPixelRect);
        if (_mpoExperimentMode.UseStaticGdiOnly() && !_designMode)
        {
            int w = Math.Min(320, baseRect.Width);
            int h = Math.Min(120, baseRect.Height);
            int left = baseRect.Left + (baseRect.Width - w) / 2;
            int top = baseRect.Top + Math.Min(40, Math.Max(0, baseRect.Height - h));
            uiAnchorPixelRect = new Win32.RECT { Left = 0, Top = 0, Right = w, Bottom = h };
            return new Win32.RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
        }
        if (_mpoExperimentMode.IsCompactWindow() && !_designMode)
        {
            int w = Math.Min(720, baseRect.Width);
            int h = Math.Min(300, baseRect.Height);
            int left = baseRect.Left + (baseRect.Width - w) / 2;
            int top = baseRect.Top + Math.Min(40, Math.Max(0, baseRect.Height - h));
            uiAnchorPixelRect = new Win32.RECT { Left = 0, Top = 0, Right = w, Bottom = h };
            return new Win32.RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
        }
        return baseRect;
    }

    private Win32.RECT ResolveBaseDesiredBounds(bool hasTrackedWindow, Win32.RECT gameRect, out uint desiredDpi, out Win32.RECT uiAnchorPixelRect)
    {
        _monitors = Win32.GetMonitors();
        Win32.DisplayMonitorInfo primary = _monitors.Count > 0
            ? _monitors[0]
            : new Win32.DisplayMonitorInfo(1, @"\\.\DISPLAY1", Win32.GetPrimaryMonitorRect(), 96, true);

        string target = _config.DisplayTarget;

        // 1. Span ALL connected monitors (full virtual desktop so widgets can live on Monitor 1 & Monitor 2 simultaneously)
        if (string.Equals(target, LiteConfig.DisplayTargetAllMonitors, StringComparison.OrdinalIgnoreCase) && _monitors.Count >= 2)
        {
            Win32.RECT virt = Win32.GetVirtualScreenRect();
            desiredDpi = primary.Dpi;
            uiAnchorPixelRect = new Win32.RECT
            {
                Left = primary.Bounds.Left - virt.Left,
                Top = primary.Bounds.Top - virt.Top,
                Right = primary.Bounds.Right - virt.Left,
                Bottom = primary.Bounds.Bottom - virt.Top
            };
            return virt;
        }

        // 2. Pinned to a specific monitor (e.g. Monitor 2)
        if (!string.IsNullOrWhiteSpace(target)
            && !string.Equals(target, LiteConfig.DisplayTargetGameWindow, StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 0; i < _monitors.Count; i++)
            {
                if (string.Equals(_monitors[i].DeviceName, target, StringComparison.OrdinalIgnoreCase))
                {
                    Win32.RECT mRect = _monitors[i].Bounds;
                    desiredDpi = _monitors[i].Dpi;
                    uiAnchorPixelRect = new Win32.RECT { Left = 0, Top = 0, Right = mRect.Width, Bottom = mRect.Height };
                    return mRect;
                }
            }
        }

        // 3. Default ("GameWindow"): follow MH Wilds window if open, else primary monitor
        if (hasTrackedWindow)
        {
            nint gameMon = Win32.MonitorFromWindow(_trackedGameHwnd, Win32.MONITOR_DEFAULTTONEAREST);
            desiredDpi = Win32.GetMonitorDpi(gameMon);
            uiAnchorPixelRect = new Win32.RECT { Left = 0, Top = 0, Right = gameRect.Width, Bottom = gameRect.Height };
            return gameRect;
        }

        desiredDpi = primary.Dpi;
        uiAnchorPixelRect = new Win32.RECT { Left = 0, Top = 0, Right = primary.Bounds.Width, Bottom = primary.Bounds.Height };
        return primary.Bounds;
    }

    private RectangleF GetUiAnchorDipRect(float dipW, float dipH)
    {
        if (_uiAnchorPixelRect.Width <= 0 || _uiAnchorPixelRect.Height <= 0)
            return new RectangleF(0f, 0f, dipW, dipH);

        float dpi = _surface?.Dpi ?? 96f;
        float invScale = 96f / dpi;
        return new RectangleF(
            _uiAnchorPixelRect.Left * invScale,
            _uiAnchorPixelRect.Top * invScale,
            _uiAnchorPixelRect.Width * invScale,
            _uiAnchorPixelRect.Height * invScale
        );
    }

    private void UpdateVisibilityAndBounds()
    {
        if (_layout.DraggingKind != WidgetKind.None || _settingsPanel.IsDragging)
            return;

        OverlaySnapshot snap = Volatile.Read(ref _snapshot);
        _trackedGameHwnd = snap.GameWindowHandle;
        if (_trackedGameHwnd != IntPtr.Zero)
            Win32.GetWindowThreadProcessId(_trackedGameHwnd, out _trackedGamePid);
        else
            _trackedGamePid = 0;

        Win32.RECT gameRect = default;
        bool hasTrackedWindow = _trackedGameHwnd != IntPtr.Zero
            && Win32.TryGetClientScreenRect(_trackedGameHwnd, out gameRect);

        Win32.RECT desiredRect = ResolveDesiredBounds(hasTrackedWindow, gameRect, out uint desiredDpi, out Win32.RECT anchorRect);
        _uiAnchorPixelRect = anchorRect;

        bool shouldBeVisible = DetermineShouldShow(snap, hasTrackedWindow);

        if (!shouldBeVisible)
        {
            if (_isVisible)
            {
                Win32.ShowWindow(_hwnd, Win32.SW_HIDE);
                _isVisible = false;
            }
            return;
        }

        bool boundsChanged = desiredRect.Left != _currentBounds.Left
            || desiredRect.Top != _currentBounds.Top
            || desiredRect.Width != _currentBounds.Width
            || desiredRect.Height != _currentBounds.Height;

        bool dpiChanged = _surface is not null && Math.Abs(_surface.Dpi - desiredDpi) > 0.5f;

        if (boundsChanged || dpiChanged || !_isVisible)
        {
            _currentBounds = desiredRect;
            uint flags = _designMode
                ? Win32.SWP_SHOWWINDOW
                : (Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
            Win32.SetWindowPos(
                _hwnd,
                Win32.HWND_TOPMOST,
                desiredRect.Left,
                desiredRect.Top,
                desiredRect.Width,
                desiredRect.Height,
                flags
            );
            _isVisible = true;

            float effectiveDpi = desiredDpi >= 48 ? desiredDpi : (Win32.GetDpiForWindow(_hwnd) is var d && d > 0 ? d : 96f);
            _surface?.Resize(desiredRect.Width, desiredRect.Height, effectiveDpi);
            _isDirty = true;
        }
    }

    private bool ShouldShowMonsterWidget(OverlaySnapshot snap)
    {
        if (!_config.MonsterWidget.Enabled)
            return false;

        if (_designMode)
            return true;

        return snap.Monsters.Count > 0;
    }

    private bool ShouldShowDamageWidget(OverlaySnapshot snap)
    {
        if (!_config.DamageWidget.Enabled)
            return false;

        if (_designMode)
            return true;

        // Matches HunterPie MeterViewV2: visible only while in a hunting zone or active quest (hidden in village/camp)
        if (snap.ConnectionState == BackendConnectionState.Attached && !snap.IsInHuntingZone && !snap.IsInQuest)
            return false;

        if (snap.Damage.Members.Count == 0)
            return false;

        if (_config.DamageOptions.ShowOnlyDuringCombat && snap.Damage.TotalDamage <= 0)
            return false;

        return true;
    }

    private bool DetermineShouldShow(OverlaySnapshot snap, bool hasTrackedWindow)
    {
        if (!_config.OverlayEnabled)
            return false;

        if (_designMode)
            return true;

        if (snap.ConnectionState == BackendConnectionState.Demo)
            return true;

        if (snap.ConnectionState != BackendConnectionState.Attached)
            return false;

        if (!hasTrackedWindow)
            return false;

        if (_config.HideWhenUnfocused)
        {
            nint fg = Win32.GetForegroundWindow();
            if (fg != _trackedGameHwnd && fg != _hwnd)
                return false;
        }

        if (_config.HideWhenGameUiOpen && snap.IsGameUiOpen)
            return false;

        return ShouldShowMonsterWidget(snap) || ShouldShowDamageWidget(snap);
    }

    private void ScheduleRender()
    {
        _isDirty = true;

        if (!_isVisible)
            return;

        if (_layout.DraggingKind != WidgetKind.None || _settingsPanel.IsDragging)
        {
            double elapsedDragMs = (Stopwatch.GetTimestamp() - _lastRenderTimestamp) * TicksToMs;
            if (elapsedDragMs >= 4.0)
            {
                RenderNow();
            }
            else if (!_renderTimerArmed)
            {
                Win32.SetTimer(_hwnd, RenderThrottleTimerId, 10, IntPtr.Zero);
                _renderTimerArmed = true;
            }
            return;
        }

        int maxFps = _designMode ? 60 : Math.Clamp(_config.MaxOverlayFps, 10, 60);
        double minIntervalMs = 1000.0 / maxFps;
        double elapsedMs = (Stopwatch.GetTimestamp() - _lastRenderTimestamp) * TicksToMs;

        if (elapsedMs >= minIntervalMs)
        {
            RenderNow();
        }
        else if (!_renderTimerArmed)
        {
            uint waitMs = (uint)Math.Max(10.0, Math.Ceiling(minIntervalMs - elapsedMs));
            Win32.SetTimer(_hwnd, RenderThrottleTimerId, waitMs, IntPtr.Zero);
            _renderTimerArmed = true;
        }
    }

    private void RenderNow()
    {
        if (_renderTimerArmed)
        {
            Win32.KillTimer(_hwnd, RenderThrottleTimerId);
            _renderTimerArmed = false;
        }

        if (!_isVisible || _surface is null || _disposed)
            return;

        _isDirty = false;
        _lastRenderTimestamp = Stopwatch.GetTimestamp();

        OverlaySnapshot snap = Volatile.Read(ref _snapshot);
        Vortice.RawRect? dirtyPixelRect = _mpoExperimentMode.UseVirtualSurface() && !_designMode
            ? ComputeWidgetsDirtyPixelRect(snap, _surface.DipWidth, _surface.DipHeight, _surface.Dpi, _surface.PixelWidth, _surface.PixelHeight)
            : null;
        _surface.Render((ctx, res, dipW, dipH) => DrawFrame(ctx, res, snap, dipW, dipH), dirtyPixelRect);

        // Animate smoothly ONLY while Easter Egg is playing OR at least one visible ailment is almost ready;
        // never re-arm during active drag, and stay completely off when idle (0% idle GPU/CPU).
        bool isDragging = _layout.DraggingKind != WidgetKind.None || _settingsPanel.IsDragging;
        if (_arkveldEasterEgg.IsActive)
        {
            Win32.SetTimer(_hwnd, RenderThrottleTimerId, 16, IntPtr.Zero);
            _renderTimerArmed = true;
            _isDirty = true;
        }
        else if (!isDragging && ShouldShowMonsterWidget(snap) && HasAlmostReadyAilment(snap))
        {
            // Cap almost-ready gold pulse commits to <=12 Hz to minimize DWM/MPO churn under DLSS Frame Generation
            int pulseFps = Math.Min(12, Math.Clamp(_config.MaxOverlayFps, 10, 60));
            uint pulseIntervalMs = (uint)Math.Max(80, 1000 / pulseFps);
            Win32.SetTimer(_hwnd, RenderThrottleTimerId, pulseIntervalMs, IntPtr.Zero);
            _renderTimerArmed = true;
            _isDirty = true;
        }
    }

    private bool HasAlmostReadyAilment(OverlaySnapshot snap)
    {
        if (!_config.MonsterOptions.ShowAilments || !_config.MonsterOptions.EnableAlmostReadyPulse)
            return false;

        if (snap.Monsters.Count == 0)
            return _designMode; // Design Mode preview monster includes almost-ready pulsing pills

        int visibleCards = Math.Min(snap.Monsters.Count, 3);
        for (int i = 0; i < visibleCards; i++)
        {
            IReadOnlyList<AilmentSnapshot> ailments = snap.Monsters[i].Ailments;
            for (int j = 0; j < ailments.Count; j++)
            {
                if (ailments[j].IsAlmostReady)
                    return true;
            }
        }
        return false;
    }

    private Vortice.RawRect ComputeWidgetsDirtyPixelRect(
        OverlaySnapshot snap,
        float dipW,
        float dipH,
        float dpi,
        int pixelW,
        int pixelH)
    {
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;

        void Include(WidgetKind kind, float unscaledW, float unscaledH, int cardCount)
        {
            if (unscaledW <= 0f || unscaledH <= 0f)
                return;

            (float ox, float oy) = _layout.ComputeClampedOrigin(kind, unscaledW, unscaledH, dipW, dipH, cardCount);
            float scale = _layout.GetPlacement(kind).Scale;
            minX = Math.Min(minX, ox);
            minY = Math.Min(minY, oy);
            maxX = Math.Max(maxX, ox + (unscaledW * scale));
            maxY = Math.Max(maxY, oy + (unscaledH * scale));
        }

        if (ShouldShowMonsterWidget(snap))
        {
            (float w, float h) = MonsterWidgetRenderer.Measure(snap.Monsters, _config.MonsterOptions, _config.MonsterWidget, false);
            int cardCount = snap.Monsters.Count == 0 ? 1 : Math.Min(snap.Monsters.Count, 3);
            Include(WidgetKind.Monsters, w, h, cardCount);
        }

        if (ShouldShowDamageWidget(snap))
        {
            (float w, float h) = DamageWidgetRenderer.Measure(snap.Damage, _config.DamageOptions, _config.DamageWidget, false);
            Include(WidgetKind.Damage, w, h, 1);
        }

        if (minX > maxX || minY > maxY)
        {
            int fallbackW = Math.Min(64, Math.Max(1, pixelW));
            int fallbackH = Math.Min(64, Math.Max(1, pixelH));
            return new Vortice.RawRect(0, 0, fallbackW, fallbackH);
        }

        float scaleToPx = dpi / 96f;
        const int padPx = 12;
        int left = Math.Clamp((int)Math.Floor(minX * scaleToPx) - padPx, 0, Math.Max(0, pixelW - 1));
        int top = Math.Clamp((int)Math.Floor(minY * scaleToPx) - padPx, 0, Math.Max(0, pixelH - 1));
        int right = Math.Clamp((int)Math.Ceiling(maxX * scaleToPx) + padPx, left + 1, Math.Max(left + 1, pixelW));
        int bottom = Math.Clamp((int)Math.Ceiling(maxY * scaleToPx) + padPx, top + 1, Math.Max(top + 1, pixelH));
        return new Vortice.RawRect(left, top, right, bottom);
    }

    private void DrawFrame(ID2D1DeviceContext ctx, RenderResources res, OverlaySnapshot snap, float dipW, float dipH)
    {
        if (_mpoExperimentMode.IsCompactWindow() && !_designMode)
        {
            DrawCompactExperimentFrame(ctx, res, snap, dipW, dipH);
            return;
        }

        // In Design Mode, draw a subtle protective veil over the game so misclicks cannot hit game menus/exit
        RectangleF uiAnchor = GetUiAnchorDipRect(dipW, dipH);
        if (_designMode)
        {
            ctx.FillRectangle(new Vortice.RawRectF(0f, 0f, dipW, dipH), res.DesignBackdropBg);

            // In All-Monitors span mode, draw subtle screen guide frames + labels so you can see where each monitor starts/ends
            if (string.Equals(_config.DisplayTarget, LiteConfig.DisplayTargetAllMonitors, StringComparison.OrdinalIgnoreCase) && _monitors.Count >= 2)
            {
                float invScale = 96f / (_surface?.Dpi ?? 96f);
                for (int i = 0; i < _monitors.Count; i++)
                {
                    Win32.DisplayMonitorInfo m = _monitors[i];
                    float mx = (m.Bounds.Left - _currentBounds.Left) * invScale;
                    float my = (m.Bounds.Top - _currentBounds.Top) * invScale;
                    float mw = m.Bounds.Width * invScale;
                    float mh = m.Bounds.Height * invScale;

                    ctx.DrawRectangle(new Vortice.RawRectF(mx + 1f, my + 1f, mx + mw - 1f, my + mh - 1f), res.MonitorGuideBorder, 1.5f);

                    string monLabel = m.IsPrimary
                        ? $"{_localization.UiText("MONITOR_SHORT")} {m.Index} ({_localization.UiText("MONITOR_PRIMARY_SHORT")})  •  {m.Bounds.Width}×{m.Bounds.Height}"
                        : $"{_localization.UiText("MONITOR_SHORT")} {m.Index}  •  {m.Bounds.Width}×{m.Bounds.Height}";
                    var tagRect = new RoundedRectangle(new RectangleF(mx + 10f, my + mh - 30f, 210f, 20f), 4f, 4f);
                    ctx.FillRoundedRectangle(tagRect, res.DesignBannerBg);
                    ctx.DrawRoundedRectangle(tagRect, res.MonitorGuideBorder, 0.9f);
                    ctx.DrawText(monLabel, res.BadgeFont, new Rect(mx + 12f, my + mh - 30f, 206f, 20f), res.TextSecondary, DrawTextOptions.Clip);
                }
            }

            float exitBtnW = 148f;
            float cfgBtnW = 86f;
            float bannerW = Math.Min(uiAnchor.Width - 32f, 880f);
            float bannerX = uiAnchor.X + ((uiAnchor.Width - bannerW) * 0.5f);
            float bannerY = uiAnchor.Y + 10f;
            float bannerH = 30f;

            _bannerBounds = new RectangleF(bannerX, bannerY, bannerW, bannerH);
            _exitButtonBounds = new RectangleF(bannerX + bannerW - exitBtnW - 4f, bannerY + 4f, exitBtnW, bannerH - 8f);
            _configButtonBounds = new RectangleF(_exitButtonBounds.X - cfgBtnW - 6f, bannerY + 4f, cfgBtnW, bannerH - 8f);

            var bannerRect = new RoundedRectangle(_bannerBounds, 6f, 6f);
            ctx.FillRoundedRectangle(bannerRect, res.DesignBannerBg);
            ctx.DrawRoundedRectangle(bannerRect, res.DesignBorder, 1.2f);

            ctx.DrawText(
                _localization.UiText("DESIGN_MODE_BANNER"),
                res.BannerFont,
                new Rect(bannerX + 10f, bannerY, bannerW - exitBtnW - cfgBtnW - 26f, bannerH),
                res.TextPrimary,
                DrawTextOptions.Clip
            );

            bool cfgActive = _settingsPanel.IsOpen;
            var cfgRect = new RoundedRectangle(_configButtonBounds, 4f, 4f);
            ctx.FillRoundedRectangle(cfgRect, (_configButtonHovered || cfgActive) ? res.DesignBorder : res.DesignHeaderBg);
            ctx.DrawRoundedRectangle(cfgRect, res.DesignBorder, 1f);
            ctx.DrawText(
                _localization.UiText("DESIGN_MODE_CONFIG_BTN"),
                res.BadgeFont,
                new Rect(_configButtonBounds.X, _configButtonBounds.Y, _configButtonBounds.Width, _configButtonBounds.Height),
                (_configButtonHovered || cfgActive) ? res.TrackBg : res.TextPrimary,
                DrawTextOptions.Clip
            );

            var btnRect = new RoundedRectangle(_exitButtonBounds, 4f, 4f);
            ctx.FillRoundedRectangle(btnRect, _exitButtonHovered ? res.DesignBorder : res.DesignHeaderBg);
            ctx.DrawRoundedRectangle(btnRect, res.DesignBorder, 1f);
            ctx.DrawText(
                _localization.UiText("DESIGN_MODE_EXIT_BTN"),
                res.BadgeFont,
                new Rect(_exitButtonBounds.X, _exitButtonBounds.Y, _exitButtonBounds.Width, _exitButtonBounds.Height),
                _exitButtonHovered ? res.TrackBg : res.TextPrimary,
                DrawTextOptions.Clip
            );
        }
        else
        {
            _bannerBounds = RectangleF.Empty;
            _configButtonBounds = RectangleF.Empty;
            _exitButtonBounds = RectangleF.Empty;
        }

        SyncStatusSnapshot? badgeStatus = _config.Sync.ShowSyncBadge ? Volatile.Read(ref _syncStatus) : null;

        // --- Widget 1: Monsters ---
        if (ShouldShowMonsterWidget(snap))
        {
            (float w, float h) = MonsterWidgetRenderer.Measure(snap.Monsters, _config.MonsterOptions, _config.MonsterWidget, _designMode);
            if (w > 0f && h > 0f)
            {
                int cardCount = snap.Monsters.Count == 0 ? 1 : Math.Min(snap.Monsters.Count, 3);
                float estY = Math.Clamp(_config.MonsterWidget.Y, 0f, Math.Max(0f, dipH - (h * _config.MonsterWidget.Scale)));
                bool headerAbove = estY >= (MonsterWidgetRenderer.DesignHeaderHeight * _config.MonsterWidget.Scale) + 2f;
                float extraTop = (_designMode && headerAbove) ? MonsterWidgetRenderer.DesignHeaderHeight : 0f;
                float extraBot = (_designMode && !headerAbove) ? MonsterWidgetRenderer.DesignHeaderHeight : 0f;

                (float ox, float oy) = _layout.ComputeClampedOrigin(WidgetKind.Monsters, w, h, dipW, dipH, cardCount, extraTop, extraBot);
                DrawWidgetTransformed(ctx, _config.MonsterWidget, ox, oy, w, h, _designMode, () =>
                {
                    MonsterWidgetRenderer.Draw(
                        ctx,
                        res,
                        _localization,
                        snap.Monsters,
                        _config.MonsterOptions,
                        _config.MonsterWidget,
                        _designMode,
                        _layout.HoveredKind == WidgetKind.Monsters || _layout.DraggingKind == WidgetKind.Monsters,
                        _layout.GetActiveOrHoveredResizeEdge(WidgetKind.Monsters),
                        headerAbove,
                        _config.ShowDecimals,
                        badgeStatus
                    );
                });
            }
            else
            {
                _layout.ClearBounds(WidgetKind.Monsters);
            }
        }
        else
        {
            _layout.ClearBounds(WidgetKind.Monsters);
        }

        // --- Widget 2: Damage / DPS ---
        if (ShouldShowDamageWidget(snap))
        {
            (float w, float h) = DamageWidgetRenderer.Measure(snap.Damage, _config.DamageOptions, _config.DamageWidget, _designMode);
            if (w > 0f && h > 0f)
            {
                float estY = Math.Clamp(_config.DamageWidget.Y, 0f, Math.Max(0f, dipH - (h * _config.DamageWidget.Scale)));
                bool headerAbove = estY >= (MonsterWidgetRenderer.DesignHeaderHeight * _config.DamageWidget.Scale) + 2f;
                float extraTop = (_designMode && headerAbove) ? MonsterWidgetRenderer.DesignHeaderHeight : 0f;
                float extraBot = (_designMode && !headerAbove) ? MonsterWidgetRenderer.DesignHeaderHeight : 0f;

                (float ox, float oy) = _layout.ComputeClampedOrigin(WidgetKind.Damage, w, h, dipW, dipH, 1, extraTop, extraBot);
                DrawWidgetTransformed(ctx, _config.DamageWidget, ox, oy, w, h, _designMode, () =>
                {
                    DamageWidgetRenderer.Draw(
                        ctx,
                        res,
                        _localization,
                        snap.Damage,
                        _config.DamageOptions,
                        _config.DamageWidget,
                        _designMode,
                        _layout.HoveredKind == WidgetKind.Damage || _layout.DraggingKind == WidgetKind.Damage,
                        _layout.GetActiveOrHoveredResizeEdge(WidgetKind.Damage),
                        headerAbove,
                        _config.ShowDecimals,
                        badgeStatus
                    );
                });
            }
            else
            {
                _layout.ClearBounds(WidgetKind.Damage);
            }
        }
        else
        {
            _layout.ClearBounds(WidgetKind.Damage);
        }

        // --- Design-Mode Interactive Settings Panel (rendered on top of widgets only while editing) ---
        if (_designMode)
        {
            _settingsPanel.Draw(ctx, res, dipW, dipH, uiAnchor);
        }

        // --- Hypercurtido Arkveld Creator Easter Egg (Enriqu32001) ---
        if (_arkveldEasterEgg.IsActive)
        {
            _arkveldEasterEgg.Draw(ctx, res, _localization, dipW, dipH, uiAnchor);
        }
    }

    private void DrawCompactExperimentFrame(ID2D1DeviceContext ctx, RenderResources res, OverlaySnapshot snap, float dipW, float dipH)
    {
        SyncStatusSnapshot? badgeStatus = _config.Sync.ShowSyncBadge ? Volatile.Read(ref _syncStatus) : null;
        float availW = Math.Max(40f, dipW - 16f);
        float availH = Math.Max(30f, dipH - 16f);

        if (ShouldShowMonsterWidget(snap))
        {
            (float w, float h) = MonsterWidgetRenderer.Measure(snap.Monsters, _config.MonsterOptions, _config.MonsterWidget, false);
            if (w > 0f && h > 0f)
            {
                float fitScale = Math.Max(0.45f, Math.Min(_config.MonsterWidget.Scale, Math.Min(availW / w, availH / h)));
                DrawWidgetFitted(ctx, _config.MonsterWidget, 8f, 8f, fitScale, w, h, () =>
                {
                    MonsterWidgetRenderer.Draw(
                        ctx,
                        res,
                        _localization,
                        snap.Monsters,
                        _config.MonsterOptions,
                        _config.MonsterWidget,
                        false,
                        false,
                        WidgetDragMode.None,
                        true,
                        _config.ShowDecimals,
                        badgeStatus
                    );
                });
                _layout.ClearBounds(WidgetKind.Damage);
                return;
            }
        }

        if (ShouldShowDamageWidget(snap))
        {
            (float w, float h) = DamageWidgetRenderer.Measure(snap.Damage, _config.DamageOptions, _config.DamageWidget, false);
            if (w > 0f && h > 0f)
            {
                float fitScale = Math.Max(0.45f, Math.Min(_config.DamageWidget.Scale, Math.Min(availW / w, availH / h)));
                DrawWidgetFitted(ctx, _config.DamageWidget, 8f, 8f, fitScale, w, h, () =>
                {
                    DamageWidgetRenderer.Draw(
                        ctx,
                        res,
                        _localization,
                        snap.Damage,
                        _config.DamageOptions,
                        _config.DamageWidget,
                        false,
                        false,
                        WidgetDragMode.None,
                        true,
                        _config.ShowDecimals,
                        badgeStatus
                    );
                });
                _layout.ClearBounds(WidgetKind.Monsters);
                return;
            }
        }

        _layout.ClearBounds(WidgetKind.Monsters);
        _layout.ClearBounds(WidgetKind.Damage);
    }

    private static void DrawWidgetFitted(
        ID2D1DeviceContext ctx,
        WidgetPlacement placement,
        float originX,
        float originY,
        float fitScale,
        float unscaledW,
        float unscaledH,
        Action draw)
    {
        Matrix3x2 prevTransform = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateScale(fitScale) * Matrix3x2.CreateTranslation(originX, originY);

        bool useLayer = placement.Opacity < 0.995f;
        if (useLayer)
        {
            var layerParams = new LayerParameters
            {
                ContentBounds = new Vortice.RawRectF(-6f, -4f, unscaledW + 6f, unscaledH + 4f),
                GeometricMask = null,
                MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.Identity,
                Opacity = placement.Opacity,
                OpacityBrush = null,
                LayerOptions = LayerOptions.None
            };
            ctx.PushLayer(layerParams, null);
        }

        draw();

        if (useLayer)
            ctx.PopLayer();

        ctx.Transform = prevTransform;
    }

    private static void DrawWidgetTransformed(
        ID2D1DeviceContext ctx,
        WidgetPlacement placement,
        float originX,
        float originY,
        float unscaledW,
        float unscaledH,
        bool designMode,
        Action draw)
    {
        Matrix3x2 prevTransform = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateScale(placement.Scale) * Matrix3x2.CreateTranslation(originX, originY);

        bool useLayer = placement.Opacity < 0.995f;
        if (useLayer)
        {
            float padV = designMode ? MonsterWidgetRenderer.DesignHeaderHeight + 6f : 4f;
            var layerParams = new LayerParameters
            {
                ContentBounds = new Vortice.RawRectF(-6f, -padV, unscaledW + 6f, unscaledH + padV),
                GeometricMask = null,
                MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.Identity,
                Opacity = placement.Opacity,
                OpacityBrush = null,
                LayerOptions = LayerOptions.None
            };
            ctx.PushLayer(layerParams, null);
        }

        draw();

        if (useLayer)
            ctx.PopLayer();

        ctx.Transform = prevTransform;
    }

    private (float dipX, float dipY) PixelToDip(int px, int py)
    {
        float dpi = _surface?.Dpi ?? 96f;
        float scale = 96f / dpi;
        return (px * scale, py * scale);
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32.WM_ERASEBKGND when !_mpoExperimentMode.UseStaticGdiOnly():
                return 1;

            case Win32.WM_NCHITTEST when _isClickThrough && !_designMode && !_mpoExperimentMode.UseLayeredStyle():
                return Win32.HTTRANSPARENT;

            case Win32.WM_OVERLAY_DIRTY:
                UpdateVisibilityAndBounds();
                ScheduleRender();
                return 0;

            case Win32.WM_GAME_BOUNDS_CHANGED:
            case Win32.WM_DISPLAYCHANGE:
                UpdateVisibilityAndBounds();
                if (_isVisible && _isDirty)
                    ScheduleRender();
                return 0;

            case Win32.WM_DPICHANGED:
                {
                    if (!string.Equals(_config.DisplayTarget, LiteConfig.DisplayTargetAllMonitors, StringComparison.OrdinalIgnoreCase))
                    {
                        uint newDpi = (uint)(wParam.ToUInt64() & 0xFFFF);
                        _surface?.Resize(_currentBounds.Width, _currentBounds.Height, newDpi == 0 ? 96f : newDpi);
                        RenderNow();
                    }
                    return 0;
                }

            case Win32.WM_SETCURSOR when _designMode && (lParam.ToInt64() & 0xFFFF) == Win32.HTCLIENT:
                {
                    UpdateDesignCursor();
                    return 1;
                }

            case Win32.WM_TIMER:
                if (wParam == RenderThrottleTimerId)
                {
                    RenderNow();
                    return 0;
                }
                if (wParam == BoundsSyncTimerId)
                {
                    UpdateVisibilityAndBounds();
                    return 0;
                }
                break;

            case Win32.WM_DESIGN_FOREGROUND_LOST when _designMode:
                {
                    double elapsedMs = (Stopwatch.GetTimestamp() - _designModeEnteredTimestamp) * TicksToMs;
                    nint liveFg = Win32.GetForegroundWindow();
                    Win32.GetWindowThreadProcessId(liveFg, out uint fgPid);
                    string fgClass = Win32.GetWindowClassName(liveFg);
                    if (ShouldAutoExitDesignOnForeground(
                        liveFg,
                        _hwnd,
                        _trackedGameHwnd,
                        fgPid,
                        (uint)Environment.ProcessId,
                        _trackedGamePid,
                        fgClass,
                        elapsedMs))
                    {
                        SetDesignMode(false, $"foreground-changed:{fgClass}:pid={fgPid}");
                    }
                    return 0;
                }

            case Win32.WM_HOTKEY:
                {
                    int id = (int)wParam.ToUInt64();
                    if (id is HotkeyDesignModeId or HotkeyDesignModeAltId)
                    {
                        long now = Stopwatch.GetTimestamp();
                        if (_lastDesignHotkeyTimestamp != 0 && (now - _lastDesignHotkeyTimestamp) * TicksToMs < HotkeyToggleDebounceMs)
                            return 0;
                        _lastDesignHotkeyTimestamp = now;
                        SetDesignMode(!_designMode, id == HotkeyDesignModeAltId ? "hotkey-alt" : "hotkey-primary");
                    }
                    else if (id == HotkeyToggleOverlayId)
                        ToggleOverlayEnabled();
                    else if (id == HotkeyEscapeDesignId && _designMode)
                    {
                        if (_settingsPanel.IsCapturingHotkey)
                        {
                            _settingsPanel.CancelHotkeyCapture();
                            RenderNow();
                        }
                        else if (_settingsPanel.IsEditingText)
                        {
                            _settingsPanel.HandleTextKeyDown(Win32.VK_ESCAPE, false);
                            RenderNow();
                        }
                        else
                        {
                            SetDesignMode(false, "hotkey-escape");
                        }
                    }
                    return 0;
                }

            case Win32.WM_TRAYICON:
                TrayMessageReceived?.Invoke((uint)lParam.ToInt64(), hWnd);
                return 0;

            case Win32.WM_COMMAND:
                MenuCommandReceived?.Invoke((int)(wParam.ToUInt64() & 0xFFFF));
                return 0;

            case Win32.WM_KEYDOWN when _designMode:
            case Win32.WM_SYSKEYDOWN when _designMode:
                {
                    uint vk = (uint)wParam.ToUInt64();
                    if (_settingsPanel.IsCapturingHotkey)
                    {
                        _settingsPanel.HandleCapturedKey(vk, Win32.GetCurrentHotkeyModifiers());
                        RenderNow();
                        return 0;
                    }

                    if (_settingsPanel.IsEditingText)
                    {
                        _settingsPanel.HandleTextKeyDown(vk, Win32.IsCtrlPressed());
                        RenderNow();
                        return 0;
                    }

                    if (vk == Win32.VK_ESCAPE)
                    {
                        SetDesignMode(false, "keydown-escape");
                        return 0;
                    }

                    // Keyboard alternatives to mouse wheel in Design Mode:
                    // +/- scales hovered/selected widget; Ctrl + +/- adjusts opacity; Arrow keys nudge position!
                    WidgetKind target = _layout.HoveredKind != WidgetKind.None
                        ? _layout.HoveredKind
                        : _layout.SelectedKind;

                    bool ctrl = Win32.IsCtrlPressed();
                    float stepPx = Win32.IsShiftPressed() ? 1f : 4f;
                    float dipW = _surface?.DipWidth ?? 1920f;
                    float dipH = _surface?.DipHeight ?? 1080f;
                    bool modified = false;

                    if (vk is Win32.VK_ADD or Win32.VK_OEM_PLUS)
                    {
                        if (!ctrl && _settingsPanel.IsHovered)
                        {
                            _settingsPanel.AdjustScale(+0.05f, dipW, dipH);
                            modified = true;
                        }
                        else
                        {
                            if (ctrl) _layout.AdjustOpacity(target, +0.05f);
                            else _layout.AdjustScale(target, +0.05f);
                            modified = true;
                        }
                    }
                    else if (vk is Win32.VK_SUBTRACT or Win32.VK_OEM_MINUS)
                    {
                        if (!ctrl && _settingsPanel.IsHovered)
                        {
                            _settingsPanel.AdjustScale(-0.05f, dipW, dipH);
                            modified = true;
                        }
                        else
                        {
                            if (ctrl) _layout.AdjustOpacity(target, -0.05f);
                            else _layout.AdjustScale(target, -0.05f);
                            modified = true;
                        }
                    }
                    else if (vk == Win32.VK_LEFT)
                        modified = _layout.Nudge(target, -stepPx, 0f, dipW, dipH);
                    else if (vk == Win32.VK_RIGHT)
                        modified = _layout.Nudge(target, +stepPx, 0f, dipW, dipH);
                    else if (vk == Win32.VK_UP)
                        modified = _layout.Nudge(target, 0f, -stepPx, dipW, dipH);
                    else if (vk == Win32.VK_DOWN)
                        modified = _layout.Nudge(target, 0f, +stepPx, dipW, dipH);

                    if (modified)
                    {
                        _config.Save();
                        RenderNow();
                    }

                    // Eat all keyboard inputs while in Design Mode so nothing touches the game
                    return 0;
                }

            case Win32.WM_KEYUP when _designMode:
                return 0;

            case Win32.WM_CHAR when _designMode:
                if (_settingsPanel.IsEditingText)
                {
                    _settingsPanel.HandleChar((char)wParam.ToUInt64());
                    RenderNow();
                }
                return 0;

            case Win32.WM_LBUTTONDOWN when _designMode:
                {
                    if (Win32.GetForegroundWindow() != hWnd)
                        Win32.ForceForegroundWindow(hWnd);

                    (float dx, float dy) = PixelToDip(Win32.GetXParam(lParam), Win32.GetYParam(lParam));
                    float dipW = _surface?.DipWidth ?? 1920f;
                    float dipH = _surface?.DipHeight ?? 1080f;

                    if (_exitButtonBounds.Contains(dx, dy))
                    {
                        SetDesignMode(false, "exit-button");
                        return 0;
                    }

                    if (_configButtonBounds.Contains(dx, dy))
                    {
                        _settingsPanel.IsOpen = !_settingsPanel.IsOpen;
                        RenderNow();
                        return 0;
                    }

                    if (_settingsPanel.OnPointerDown(dx, dy, dipW, dipH))
                    {
                        if (_settingsPanel.IsDragging)
                        {
                            Win32.SetCapture(hWnd);
                            Win32.SetCursor(Win32.LoadCursorW(IntPtr.Zero, Win32.IDC_SIZEALL));
                        }
                        RenderNow();
                        return 0;
                    }

                    if (_layout.OnPointerDown(dx, dy))
                    {
                        Win32.SetCapture(hWnd);
                        UpdateDesignCursor();
                        RenderNow();
                    }
                    // Empty backdrop clicks are intentionally swallowed in Design Mode to protect the game underneath
                    return 0;
                }

            case Win32.WM_RBUTTONDOWN when _designMode:
                _sawDesignRightButtonDown = true;
                return 0;

            case Win32.WM_RBUTTONUP when _designMode:
                {
                    bool sawDown = _sawDesignRightButtonDown;
                    _sawDesignRightButtonDown = false;
                    if (!sawDown)
                        return 0;

                    (float dx, float dy) = PixelToDip(Win32.GetXParam(lParam), Win32.GetYParam(lParam));
                    if (_settingsPanel.ContainsPoint(dx, dy))
                        return 0;

                    // Convenient quick-exit from Design Mode on right-click outside the settings panel
                    SetDesignMode(false, "right-click");
                    return 0;
                }

            case Win32.WM_MOUSEMOVE when _designMode:
                {
                    (float dx, float dy) = PixelToDip(Win32.GetXParam(lParam), Win32.GetYParam(lParam));
                    float dipW = _surface?.DipWidth ?? 1920f;
                    float dipH = _surface?.DipHeight ?? 1080f;

                    bool exitHover = _exitButtonBounds.Contains(dx, dy);
                    bool cfgHover = _configButtonBounds.Contains(dx, dy);
                    bool bannerHoverChanged = exitHover != _exitButtonHovered || cfgHover != _configButtonHovered;
                    _exitButtonHovered = exitHover;
                    _configButtonHovered = cfgHover;

                    bool panelChanged = _settingsPanel.OnPointerMove(dx, dy, dipW, dipH);
                    if (_settingsPanel.IsDragging)
                    {
                        ScheduleRender();
                        return 0;
                    }

                    bool overPanel = _settingsPanel.ContainsPoint(dx, dy);
                    bool layoutChanged = overPanel
                        ? _layout.OnPointerMove(-10000f, -10000f, dipW, dipH)
                        : _layout.OnPointerMove(dx, dy, dipW, dipH);

                    UpdateDesignCursor();

                    if (layoutChanged || panelChanged || bannerHoverChanged)
                    {
                        if (_layout.DraggingKind != WidgetKind.None)
                            ScheduleRender();
                        else
                            RenderNow();
                    }
                    return 0;
                }

            case Win32.WM_LBUTTONUP when _designMode:
                {
                    bool endedPanelDrag = _settingsPanel.OnPointerUp();
                    bool endedWidgetDrag = _layout.OnPointerUp();
                    if (endedPanelDrag || endedWidgetDrag)
                    {
                        Win32.ReleaseCapture();
                        if (endedWidgetDrag)
                            _config.Save();
                        RenderNow();
                    }
                    return 0;
                }

            case Win32.WM_MOUSEWHEEL when _designMode:
                {
                    int sx = Win32.GetXParam(lParam) - _currentBounds.Left;
                    int sy = Win32.GetYParam(lParam) - _currentBounds.Top;
                    (float dx, float dy) = PixelToDip(sx, sy);
                    int delta = Win32.GetWheelDelta(wParam);
                    float dipW = _surface?.DipWidth ?? 1920f;
                    float dipH = _surface?.DipHeight ?? 1080f;

                    if (_settingsPanel.OnMouseWheel(dx, dy, delta, dipW, dipH))
                    {
                        _config.Save();
                        RenderNow();
                        return 0;
                    }

                    if (_layout.OnMouseWheel(dx, dy, delta, Win32.IsCtrlPressed()))
                    {
                        _config.Save();
                        RenderNow();
                    }
                    return 0;
                }

            case Win32.WM_APP_EXIT:
            case Win32.WM_CLOSE:
                Win32.DestroyWindow(hWnd);
                return 0;

            case Win32.WM_DESTROY:
                Win32.PostQuitMessage(0);
                return 0;
        }

        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void UpdateDesignCursor()
    {
        nint cursorId = Win32.IDC_ARROW;

        if (_settingsPanel.IsDragging)
        {
            cursorId = Win32.IDC_SIZEALL;
        }
        else if (_layout.DraggingKind != WidgetKind.None)
        {
            cursorId = _layout.DragMode is WidgetDragMode.ResizeLeft or WidgetDragMode.ResizeRight
                ? Win32.IDC_SIZEWE
                : Win32.IDC_SIZEALL;
        }
        else if (_layout.HoveredKind != WidgetKind.None)
        {
            cursorId = _layout.HoveredMode is WidgetDragMode.ResizeLeft or WidgetDragMode.ResizeRight
                ? Win32.IDC_SIZEWE
                : Win32.IDC_ARROW;
        }

        Win32.SetCursor(Win32.LoadCursorW(IntPtr.Zero, cursorId));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_foregroundHook != IntPtr.Zero) Win32.UnhookWinEvent(_foregroundHook);
        if (_locationHook != IntPtr.Zero) Win32.UnhookWinEvent(_locationHook);
        if (_minimizeHook != IntPtr.Zero) Win32.UnhookWinEvent(_minimizeHook);

        if (_hwnd != IntPtr.Zero)
        {
            Win32.KillTimer(_hwnd, RenderThrottleTimerId);
            Win32.KillTimer(_hwnd, BoundsSyncTimerId);
            Win32.UnregisterHotKey(_hwnd, HotkeyDesignModeId);
            Win32.UnregisterHotKey(_hwnd, HotkeyDesignModeAltId);
            Win32.UnregisterHotKey(_hwnd, HotkeyToggleOverlayId);
            Win32.UnregisterHotKey(_hwnd, HotkeyEscapeDesignId);
        }

        _surface?.Dispose();
        _surface = null;

        if (_hwnd != IntPtr.Zero && Win32.IsWindow(_hwnd))
            Win32.DestroyWindow(_hwnd);

        _hwnd = IntPtr.Zero;
    }
}
