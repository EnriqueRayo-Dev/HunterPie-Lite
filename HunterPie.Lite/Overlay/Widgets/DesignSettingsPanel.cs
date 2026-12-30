using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Native;
using HunterPie.Lite.Sync;
using HunterPie.Lite.Update;
using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace HunterPie.Lite.Overlay.Widgets;

public enum SettingsTab
{
    Monsters,
    Damage,
    Sync,
    General
}

public enum SyncTextField
{
    None,
    RoomCode,
    RelayUrl,
    RelayToken,
    DirectHost,
    DirectPort
}

public enum MonsterSubTab
{
    Card,
    Ailments,
    Parts
}

public enum HotkeySlot
{
    None,
    DesignPrimary,
    DesignAlt,
    ToggleOverlay
}

/// <summary>
/// Scalable, cleanly organized Direct2D Settings Widget visible ONLY in Design Mode.
/// - Top level mirrors the exact 2 widgets + app settings: [Monstruos] | [Daño / DPS] | [General].
/// - Inside [Monstruos], sub-tabs cleanly organize [Tarjeta] · [Estados] · [Partes].
/// - Resizable via mouse wheel over the panel, header -/+ zoom buttons, or +/- keys (0.75x - 2.20x).
/// </summary>
public sealed class DesignSettingsPanel
{
    public const float PanelWidth = 396f;
    private const float PanelHeight = 612f;
    private const float HeaderHeight = 30f;
    private const float TabBarHeight = 25f;
    private const float SubTabBarHeight = 21f;
    private const float PadX = 12f;
    private const float RowH = 23.5f;
    private const float SectionHeaderH = 15f;
    private const float PillH = 22f;
    private const float FooterBtnH = 26f;

    private static readonly int[] PollOptions = [50, 100, 150, 250];
    private static readonly int[] FpsOptions = [15, 20, 30, 60];
    private static readonly int[] PillColumnOptions = [2, 3, 4];

    private static readonly (string groupKey, string iconId, string labelId)[] AilmentCatalog =
    [
        ("AILMENT_OFFSET", "ICON_OFFSET", "AILMENT_OFFSET"),
        ("AILMENT_POWERCLASH", "ICON_POWERCLASH", "AILMENT_POWERCLASH"),
        ("AILMENT_MOUNT", "ICON_MOUNT", "AILMENT_MOUNT"),
        ("AILMENT_FLASH", "ICON_FLASH", "AILMENT_FLASH"),
        ("AILMENT_PARALYSIS", "ICON_PARALYSIS", "AILMENT_PARALYSIS"),
        ("AILMENT_SLEEP", "ICON_SLEEP", "AILMENT_SLEEP"),
        ("AILMENT_STUN", "ICON_STUN", "AILMENT_STUN"),
        ("AILMENT_POISON", "ICON_POISON", "AILMENT_POISON"),
        ("AILMENT_BLAST", "ICON_BLAST", "AILMENT_BLAST"),
        ("AILMENT_EXHAUST", "ICON_EXHAUST", "AILMENT_EXHAUST"),
        ("AILMENT_TRANQUILIZE", "ICON_TRANQUILIZE", "AILMENT_TRANQUILIZE"),
        ("AILMENT_TRAPS", "ICON_TRAP", "SETTINGS_AIL_TRAPS"),
        ("AILMENT_CONVERT_ELEMENT", "ICON_CONVERT_ELEMENT", "AILMENT_CONVERT_ELEMENT"),
        ("AILMENT_FLAYER", "ICON_FLAYER", "SETTINGS_AIL_FLAYER")
    ];

    private readonly record struct HitTarget(
        string Id,
        RectangleF LocalRect,
        Action? OnClick,
        string? TooltipTitleKey,
        string? TooltipBodyKey);

    private readonly LiteConfig _config;
    private readonly LiteLocalizationRepository _loc;

    private Func<bool> _getIsDemoMode = static () => false;
    private Action<bool> _setDemoMode = static _ => { };
    private Action _refreshSnapshot = static () => { };
    private Action _refreshLocalization = static () => { };
    private Action _resetLayout = static () => { };
    private Action _openConfig = static () => { };
    private Action _openLog = static () => { };
    private Action _displayTargetChanged = static () => { };
    private Action _resetDamage = static () => { };
    private Action _openWorldResetModeChanged = static () => { };
    private Action _triggerEasterEgg = static () => { };
    private Func<bool> _isEasterEggActive = static () => false;
    private Func<bool> _reloadHotkeys = static () => true;
    private Action<bool> _setCaptureSuspended = static _ => { };
    private HotkeySlot _capturingSlot = HotkeySlot.None;
    private string? _hotkeyFeedbackKey;
    private bool _isOpen = true;

    private Func<SyncStatusSnapshot> _getSyncStatus = static () => SyncStatusSnapshot.Off;
    private Action _applySyncConfig = static () => { };
    private Action _claimHost = static () => { };
    private Action _releaseHost = static () => { };
    private Action _disconnectSync = static () => { };
    private Func<string?> _getClipboard = static () => Win32.TryGetClipboardText();
    private Func<string, bool> _setClipboard = static t => Win32.TrySetClipboardText(t);
    private Func<UpdateStatusSnapshot> _getUpdateStatus = static () => UpdateStatusSnapshot.CreateIdle(Program.AppVersion);
    private Action _checkUpdates = static () => { };
    private Action _applyUpdate = static () => { };
    private SyncTextField _activeTextField = SyncTextField.None;
    private string _editBuffer = string.Empty;
    private string? _syncToastKey;
    private bool _syncToastIsError;
    private long _syncToastUntilMs;
    private bool _showAdvancedSync;

    private readonly List<HitTarget> _hitTargets = new(72);

    private bool _hasPosition;
    private float _x;
    private float _y;
    private float _lastViewportW = 1920f;
    private float _lastViewportH = 1080f;
    private RectangleF _panelBounds;
    private RectangleF _localHeaderDragBounds;
    private RectangleF _localCloseBtnBounds;
    private string? _hoveredId;
    private bool _panelHovered;
    private bool _dragging;
    private float _dragOffsetX;
    private float _dragOffsetY;

    private int _eggClickCount;
    private long _lastEggClickTimestamp;

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (_isOpen == value)
                return;
            _isOpen = value;
            if (!value)
            {
                CancelHotkeyCapture();
                CommitActiveTextField();
            }
        }
    }
    public bool IsCapturingHotkey => _capturingSlot != HotkeySlot.None;
    public HotkeySlot CapturingSlot => _capturingSlot;
    public string? HotkeyFeedbackKey => _hotkeyFeedbackKey;
    public bool IsEditingText => _activeTextField != SyncTextField.None;
    public bool ShowAdvancedSync { get => _showAdvancedSync; set => _showAdvancedSync = value; }
    internal string? ActiveSyncToastKey => _syncToastKey;
    internal bool ActiveSyncToastIsError => _syncToastIsError;
    public SyncTextField ActiveTextField => _activeTextField;
    public string ActiveEditBuffer => _editBuffer;
    public SettingsTab ActiveTab { get; set; } = SettingsTab.Monsters;
    public MonsterSubTab ActiveMonsterSubTab { get; set; } = MonsterSubTab.Card;
    public bool IsDragging => _dragging;
    public bool IsHovered => IsOpen && _panelHovered;
    public float Scale => Math.Clamp(_config.SettingsPanelScale <= 0.1f ? 1.0f : _config.SettingsPanelScale, 0.75f, 2.20f);
    public float ScaledWidth => PanelWidth * Scale;
    public float ScaledHeight => PanelHeight * Scale;
    public RectangleF Bounds => IsOpen ? _panelBounds : RectangleF.Empty;

    public DesignSettingsPanel(LiteConfig config, LiteLocalizationRepository loc)
    {
        _config = config;
        _loc = loc;
    }

    public void ConfigureActions(
        Func<bool> getIsDemoMode,
        Action<bool> setDemoMode,
        Action refreshSnapshot,
        Action refreshLocalization,
        Action resetLayout,
        Action openConfig,
        Action openLog,
        Action? displayTargetChanged = null,
        Action? resetDamage = null,
        Action? openWorldResetModeChanged = null)
    {
        _getIsDemoMode = getIsDemoMode;
        _setDemoMode = setDemoMode;
        _refreshSnapshot = refreshSnapshot;
        _refreshLocalization = refreshLocalization;
        _resetLayout = resetLayout;
        _openConfig = openConfig;
        _openLog = openLog;
        _displayTargetChanged = displayTargetChanged ?? (static () => { });
        _resetDamage = resetDamage ?? (static () => { });
        _openWorldResetModeChanged = openWorldResetModeChanged ?? (static () => { });
    }

    public void ConfigureEasterEgg(Action triggerEasterEgg, Func<bool>? isEasterEggActive = null)
    {
        _triggerEasterEgg = triggerEasterEgg ?? (static () => { });
        _isEasterEggActive = isEasterEggActive ?? (static () => false);
    }

    public void ConfigureHotkeys(Func<bool> reloadHotkeys, Action<bool> setCaptureSuspended)
    {
        _reloadHotkeys = reloadHotkeys ?? (static () => true);
        _setCaptureSuspended = setCaptureSuspended ?? (static _ => { });
    }

    public void ConfigureUpdates(Func<UpdateStatusSnapshot> getStatus, Action checkNow, Action applyNow)
    {
        _getUpdateStatus = getStatus ?? (static () => UpdateStatusSnapshot.CreateIdle(Program.AppVersion));
        _checkUpdates = checkNow ?? (static () => { });
        _applyUpdate = applyNow ?? (static () => { });
    }

    public void ConfigureSync(
        Func<SyncStatusSnapshot> getStatus,
        Action applyConfig,
        Action claimHost,
        Action releaseHost,
        Action disconnect,
        Func<string?>? getClipboard = null,
        Func<string, bool>? setClipboard = null)
    {
        _getSyncStatus = getStatus ?? (static () => SyncStatusSnapshot.Off);
        _applySyncConfig = applyConfig ?? (static () => { });
        _claimHost = claimHost ?? (static () => { });
        _releaseHost = releaseHost ?? (static () => { });
        _disconnectSync = disconnect ?? (static () => { });
        if (getClipboard is not null) _getClipboard = getClipboard;
        if (setClipboard is not null) _setClipboard = setClipboard;
    }

    public void BeginTextEdit(SyncTextField field)
    {
        if (field == SyncTextField.None)
        {
            CommitActiveTextField();
            return;
        }

        CancelHotkeyCapture();
        if (_activeTextField != SyncTextField.None && _activeTextField != field)
            CommitActiveTextField();

        _activeTextField = field;
        _editBuffer = field switch
        {
            SyncTextField.RoomCode => _config.Sync.RoomCode ?? string.Empty,
            SyncTextField.RelayUrl => _config.Sync.RelayUrl ?? string.Empty,
            SyncTextField.RelayToken => _config.Sync.RelayToken ?? string.Empty,
            SyncTextField.DirectHost => _config.Sync.DirectHostAddress ?? string.Empty,
            SyncTextField.DirectPort => _config.Sync.DirectPort.ToString(),
            _ => string.Empty
        };
    }

    public void CommitActiveTextField()
    {
        if (_activeTextField == SyncTextField.None)
            return;

        SyncTextField field = _activeTextField;
        string val = _editBuffer.Trim();
        _activeTextField = SyncTextField.None;
        _editBuffer = string.Empty;

        switch (field)
        {
            case SyncTextField.RoomCode:
                _config.Sync.RoomCode = val;
                break;

            case SyncTextField.RelayUrl:
                _config.Sync.RelayUrl = val;
                break;

            case SyncTextField.RelayToken:
                _config.Sync.RelayToken = val;
                break;

            case SyncTextField.DirectHost:
                if (!string.IsNullOrWhiteSpace(val))
                    _config.Sync.DirectHostAddress = val;
                break;

            case SyncTextField.DirectPort:
                if (int.TryParse(val, out int port))
                    _config.Sync.DirectPort = Math.Clamp(port, 1024, 65535);
                break;
        }

        _config.Sync.Sanitize();
        _config.Save();
    }

    public bool HandleTextKeyDown(uint vk, bool ctrl)
    {
        if (_activeTextField == SyncTextField.None)
            return false;

        if (vk == Win32.VK_ESCAPE)
        {
            _activeTextField = SyncTextField.None;
            _editBuffer = string.Empty;
            return true;
        }

        if (vk == Win32.VK_RETURN)
        {
            CommitActiveTextField();
            _applySyncConfig();
            return true;
        }

        if (vk == Win32.VK_BACK)
        {
            if (_editBuffer.Length > 0)
                _editBuffer = _editBuffer[..^1];
            return true;
        }

        if (ctrl && vk == Win32.VK_V)
        {
            string? clip = _getClipboard();
            if (!string.IsNullOrEmpty(clip))
                _editBuffer = FilterFieldString(_activeTextField, clip);
            return true;
        }

        if (ctrl && vk == Win32.VK_C)
        {
            if (_activeTextField != SyncTextField.RelayToken)
                _setClipboard(_editBuffer);
            return true;
        }

        return true;
    }

    public bool HandleChar(char ch)
    {
        if (_activeTextField == SyncTextField.None || ch < 0x20)
            return false;

        int maxLen = GetFieldMaxLength(_activeTextField);
        if (_editBuffer.Length >= maxLen)
            return true;

        if (IsAllowedFieldChar(_activeTextField, ch))
            _editBuffer += ch;

        return true;
    }

    public bool TryCopyInvite()
    {
        CommitActiveTextField();
        SyncOptions opts = _config.Sync;
        string invite = SyncProtocol.FormatInvite(opts.RelayUrl, opts.RelayToken, opts.Mode, opts.RoomCode);
        if (string.IsNullOrEmpty(invite) || !_setClipboard(invite))
        {
            ShowSyncToast("SYNC_TOAST_INVITE_ERR", isError: true, durationMs: 3500);
            return false;
        }

        ShowSyncToast("SYNC_TOAST_INVITE_COPIED", isError: false, durationMs: 3000);
        return true;
    }

    public bool TryPasteInvite()
    {
        string? clip = _getClipboard();
        if (!SyncProtocol.TryParseInvite(clip, out SyncInvitePayload invite))
        {
            ShowSyncToast("SYNC_TOAST_INVITE_INVALID", isError: true, durationMs: 4000);
            return false;
        }

        SyncOptions opts = _config.Sync;
        opts.Transport = SyncTransportKind.Relay;
        opts.RelayUrl = invite.RelayUrl;
        opts.RelayToken = invite.RelayToken;
        opts.Mode = invite.Mode;
        if (invite.Mode == SyncMode.ManualRoom)
            opts.RoomCode = invite.RoomCode;

        _activeTextField = SyncTextField.None;
        _editBuffer = string.Empty;

        opts.Sanitize();
        _config.Save();
        _applySyncConfig();
        ShowSyncToast("SYNC_TOAST_INVITE_APPLIED", isError: false, durationMs: 4500);
        return true;
    }

    private void PasteIntoField(SyncTextField field)
    {
        string? clip = _getClipboard();
        if (string.IsNullOrWhiteSpace(clip))
            return;

        if (field == SyncTextField.RelayUrl)
        {
            string t = clip.Trim();
            if (t.StartsWith(SyncProtocol.InviteSchemePrefix, StringComparison.OrdinalIgnoreCase)
                || t.Contains('#')
                || t.Contains("?room=", StringComparison.OrdinalIgnoreCase)
                || t.Contains("&room=", StringComparison.OrdinalIgnoreCase))
            {
                TryPasteInvite();
                return;
            }
        }

        string filtered = FilterFieldString(field, clip);
        if (filtered.Length == 0)
            return;

        switch (field)
        {
            case SyncTextField.RoomCode:
                _config.Sync.RoomCode = filtered;
                break;
            case SyncTextField.RelayUrl:
                _config.Sync.RelayUrl = filtered;
                break;
            case SyncTextField.RelayToken:
                _config.Sync.RelayToken = filtered;
                break;
            case SyncTextField.DirectHost:
                _config.Sync.DirectHostAddress = filtered;
                break;
            case SyncTextField.DirectPort:
                if (int.TryParse(filtered, out int port))
                    _config.Sync.DirectPort = Math.Clamp(port, 1024, 65535);
                break;
        }

        if (_activeTextField == field)
            _editBuffer = filtered;

        _config.Sync.Sanitize();
        _config.Save();
    }

    private void ShowSyncToast(string locKey, bool isError = false, int durationMs = 3500)
    {
        _syncToastKey = locKey;
        _syncToastIsError = isError;
        _syncToastUntilMs = Environment.TickCount64 + durationMs;
    }

    private static int GetFieldMaxLength(SyncTextField field) => field switch
    {
        SyncTextField.DirectPort => 5,
        SyncTextField.RoomCode => 32,
        SyncTextField.DirectHost => 64,
        SyncTextField.RelayToken => SyncOptions.MaxRelayTokenLength,
        SyncTextField.RelayUrl => 160,
        _ => 0
    };

    private static bool IsAllowedFieldChar(SyncTextField field, char c) => field switch
    {
        SyncTextField.DirectPort => c >= '0' && c <= '9',
        SyncTextField.RoomCode => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '-' or '_' or ':',
        SyncTextField.DirectHost => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '.' or '-' or ':',
        SyncTextField.RelayToken => c >= 0x21 && c <= 0x7E,
        SyncTextField.RelayUrl => c >= 0x21 && c <= 0x7E,
        _ => false
    };

    private static string FilterFieldString(SyncTextField field, string raw)
    {
        int maxLen = GetFieldMaxLength(field);
        var sb = new System.Text.StringBuilder(Math.Min(raw.Length, maxLen));
        foreach (char c in raw.Trim())
        {
            if (sb.Length >= maxLen)
                break;
            if (IsAllowedFieldChar(field, c))
                sb.Append(c);
        }
        return sb.ToString();
    }

    public void BeginHotkeyCapture(HotkeySlot slot)
    {
        if (slot == HotkeySlot.None)
        {
            CancelHotkeyCapture();
            return;
        }

        if (_capturingSlot == slot)
        {
            CancelHotkeyCapture();
            return;
        }

        _hotkeyFeedbackKey = null;
        CommitActiveTextField();
        bool wasCapturing = _capturingSlot != HotkeySlot.None;
        _capturingSlot = slot;
        if (!wasCapturing)
            _setCaptureSuspended(true);
    }

    public void CancelHotkeyCapture()
    {
        if (_capturingSlot == HotkeySlot.None)
            return;

        _capturingSlot = HotkeySlot.None;
        _setCaptureSuspended(false);
    }

    public bool HandleCapturedKey(uint vk, uint modifiers)
    {
        HotkeySlot slot = _capturingSlot;
        if (slot == HotkeySlot.None)
            return false;

        if (vk == Win32.VK_ESCAPE)
        {
            CancelHotkeyCapture();
            return true;
        }

        if (Win32.IsModifierVirtualKey(vk))
            return true;

        uint cleanMods = modifiers & Win32.MOD_VALID_MASK;
        if (!Win32.IsAllowedHotkey(vk, cleanMods))
        {
            _hotkeyFeedbackKey = "SETTINGS_HK_INVALID";
            CancelHotkeyCapture();
            return true;
        }

        // Check conflict against ToggleOverlay (or vice versa)
        if (slot is HotkeySlot.DesignPrimary or HotkeySlot.DesignAlt
            && vk == _config.ToggleOverlayVirtualKey && cleanMods == _config.ToggleOverlayModifiers)
        {
            _hotkeyFeedbackKey = "SETTINGS_HK_CONFLICT";
            CancelHotkeyCapture();
            return true;
        }

        if (slot == HotkeySlot.ToggleOverlay
            && ((vk == _config.DesignModeVirtualKey && cleanMods == _config.DesignModeModifiers)
                || (vk == _config.DesignModeAltVirtualKey && cleanMods == _config.DesignModeAltModifiers)))
        {
            _hotkeyFeedbackKey = "SETTINGS_HK_CONFLICT";
            CancelHotkeyCapture();
            return true;
        }

        uint prevPriVk = _config.DesignModeVirtualKey;
        uint prevPriMods = _config.DesignModeModifiers;
        uint prevAltVk = _config.DesignModeAltVirtualKey;
        uint prevAltMods = _config.DesignModeAltModifiers;
        uint prevTogVk = _config.ToggleOverlayVirtualKey;
        uint prevTogMods = _config.ToggleOverlayModifiers;

        switch (slot)
        {
            case HotkeySlot.DesignPrimary:
                _config.DesignModeVirtualKey = vk;
                _config.DesignModeModifiers = cleanMods;
                if (_config.DesignModeAltVirtualKey == vk && _config.DesignModeAltModifiers == cleanMods)
                {
                    _config.DesignModeAltVirtualKey = 0;
                    _config.DesignModeAltModifiers = 0;
                }
                break;

            case HotkeySlot.DesignAlt:
                _config.DesignModeAltVirtualKey = vk;
                _config.DesignModeAltModifiers = cleanMods;
                if (_config.DesignModeVirtualKey == vk && _config.DesignModeModifiers == cleanMods)
                {
                    _config.DesignModeAltVirtualKey = 0;
                    _config.DesignModeAltModifiers = 0;
                }
                break;

            case HotkeySlot.ToggleOverlay:
                _config.ToggleOverlayVirtualKey = vk;
                _config.ToggleOverlayModifiers = cleanMods;
                break;
        }

        _capturingSlot = HotkeySlot.None;
        bool registered = _reloadHotkeys();
        if (!registered)
        {
            _config.DesignModeVirtualKey = prevPriVk;
            _config.DesignModeModifiers = prevPriMods;
            _config.DesignModeAltVirtualKey = prevAltVk;
            _config.DesignModeAltModifiers = prevAltMods;
            _config.ToggleOverlayVirtualKey = prevTogVk;
            _config.ToggleOverlayModifiers = prevTogMods;
            _reloadHotkeys();
            _hotkeyFeedbackKey = "SETTINGS_HK_IN_USE";
            return true;
        }

        _hotkeyFeedbackKey = null;
        _config.Save();
        return true;
    }

    private void ApplyDesignPreset(uint vk, uint mods)
    {
        CancelHotkeyCapture();
        if (vk == _config.ToggleOverlayVirtualKey && mods == _config.ToggleOverlayModifiers)
        {
            _hotkeyFeedbackKey = "SETTINGS_HK_CONFLICT";
            return;
        }

        uint prevVk = _config.DesignModeVirtualKey;
        uint prevMods = _config.DesignModeModifiers;
        uint prevAltVk = _config.DesignModeAltVirtualKey;
        uint prevAltMods = _config.DesignModeAltModifiers;

        _config.DesignModeVirtualKey = vk;
        _config.DesignModeModifiers = mods;
        if (_config.DesignModeAltVirtualKey == vk && _config.DesignModeAltModifiers == mods)
        {
            _config.DesignModeAltVirtualKey = 0;
            _config.DesignModeAltModifiers = 0;
        }

        if (!_reloadHotkeys())
        {
            _config.DesignModeVirtualKey = prevVk;
            _config.DesignModeModifiers = prevMods;
            _config.DesignModeAltVirtualKey = prevAltVk;
            _config.DesignModeAltModifiers = prevAltMods;
            _reloadHotkeys();
            _hotkeyFeedbackKey = "SETTINGS_HK_IN_USE";
            return;
        }

        _hotkeyFeedbackKey = null;
        _config.Save();
    }

    public void ResetDefaultPosition()
    {
        _hasPosition = false;
        _hoveredId = null;
        _panelHovered = false;
    }

    public bool ContainsPoint(float dipX, float dipY) =>
        IsOpen && _panelBounds.Contains(dipX, dipY);

    public bool AdjustScale(float delta, float viewportW, float viewportH)
    {
        float prev = Scale;
        float next = Math.Clamp(MathF.Round(prev + delta, 2), 0.75f, 2.20f);
        if (Math.Abs(next - prev) < 0.001f)
            return false;

        // Keep top-right corner anchored softly when scaling so panel doesn't jump off-screen on the right
        float oldScaledW = PanelWidth * prev;
        float newScaledW = PanelWidth * next;
        _config.SettingsPanelScale = next;
        _x -= (newScaledW - oldScaledW) * 0.5f;
        EnsureLayoutBounds(viewportW, viewportH, null);
        return true;
    }

    public bool OnMouseWheel(float dipX, float dipY, int wheelDelta, float viewportW, float viewportH)
    {
        if (!IsOpen)
            return false;

        EnsureLayoutBounds(viewportW, viewportH, null);
        if (!_panelBounds.Contains(dipX, dipY))
            return false;

        float step = wheelDelta > 0 ? 0.05f : -0.05f;
        return AdjustScale(step, viewportW, viewportH);
    }

    public bool OnPointerDown(float dipX, float dipY, float viewportW, float viewportH)
    {
        if (!IsOpen)
            return false;

        EnsureLayoutBounds(viewportW, viewportH, null);

        if (!_panelBounds.Contains(dipX, dipY))
            return false;

        float s = Scale;
        float lx = (dipX - _x) / s;
        float ly = (dipY - _y) / s;

        if (_localCloseBtnBounds.Contains(lx, ly))
        {
            IsOpen = false;
            _hoveredId = null;
            _panelHovered = false;
            return true;
        }

        for (int i = 0; i < _hitTargets.Count; i++)
        {
            HitTarget target = _hitTargets[i];
            if (target.OnClick is not null && target.LocalRect.Contains(lx, ly))
            {
                if (_activeTextField != SyncTextField.None && !target.Id.StartsWith("SYNC_TXT_", StringComparison.Ordinal))
                    CommitActiveTextField();
                target.OnClick!();
                return true;
            }
        }

        if (_activeTextField != SyncTextField.None)
            CommitActiveTextField();

        if (_localHeaderDragBounds.Contains(lx, ly))
        {
            _dragging = true;
            _dragOffsetX = dipX - _x;
            _dragOffsetY = dipY - _y;
            return true;
        }

        // Swallow clicks inside the settings panel so widgets underneath aren't grabbed accidentally
        return true;
    }

    public bool OnPointerMove(float dipX, float dipY, float viewportW, float viewportH)
    {
        if (!IsOpen)
            return false;

        if (_dragging)
        {
            _x = Math.Clamp(dipX - _dragOffsetX, 8f, Math.Max(8f, viewportW - ScaledWidth - 8f));
            _y = Math.Clamp(dipY - _dragOffsetY, 44f, Math.Max(44f, viewportH - ScaledHeight - 8f));
            UpdateBoundsOnly();
            return true;
        }

        bool inside = _panelBounds.Contains(dipX, dipY);
        _panelHovered = inside;

        string? nextHover = null;
        if (inside)
        {
            float s = Scale;
            float lx = (dipX - _x) / s;
            float ly = (dipY - _y) / s;

            if (_localCloseBtnBounds.Contains(lx, ly))
            {
                nextHover = "CLOSE";
            }
            else
            {
                for (int i = 0; i < _hitTargets.Count; i++)
                {
                    if (_hitTargets[i].LocalRect.Contains(lx, ly))
                    {
                        nextHover = _hitTargets[i].Id;
                        break;
                    }
                }
            }
        }

        if (nextHover != _hoveredId)
        {
            _hoveredId = nextHover;
            return true;
        }

        return false;
    }

    public bool OnPointerUp()
    {
        if (!_dragging)
            return false;

        _dragging = false;
        return true;
    }

    public void Draw(ID2D1DeviceContext ctx, RenderResources res, float viewportW, float viewportH, RectangleF? anchorRect = null)
    {
        if (!IsOpen)
        {
            _hitTargets.Clear();
            _panelBounds = RectangleF.Empty;
            return;
        }

        EnsureLayoutBounds(viewportW, viewportH, anchorRect);
        _hitTargets.Clear();

        float s = Scale;
        Matrix3x2 prevTransform = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateScale(s) * Matrix3x2.CreateTranslation(_x, _y);

        // Outer glass card (drawn in clean unscaled local coords 0..PanelWidth x 0..PanelHeight)
        var panelRect = new RoundedRectangle(new RectangleF(0f, 0f, PanelWidth, PanelHeight), 8f, 8f);
        ctx.FillRoundedRectangle(panelRect, res.PanelBg);
        ctx.DrawRoundedRectangle(panelRect, res.DesignBorder, 1.3f);

        // Draggable Header Bar with Version Easter Egg trigger + Panel Scale [- 100% +] + Close [✕]
        var hdrRect = new RoundedRectangle(new RectangleF(1f, 1f, PanelWidth - 2f, HeaderHeight - 1f), 7f, 7f);
        ctx.FillRoundedRectangle(hdrRect, res.DesignHeaderBg);
        ctx.DrawText(
            $"⚙  {_loc.UiText("SETTINGS_TITLE")}",
            res.SubtitleFont,
            new Rect(PadX, 0f, 150f, HeaderHeight),
            res.TextPrimary,
            DrawTextOptions.Clip
        );

        // Version pill (3x click triggers Hypercurtido Arkveld Easter Egg for Enriqu32001!)
        var verRect = new RectangleF(166f, 5f, 104f, 20f);
        _hitTargets.Add(new HitTarget("VER_EGG", verRect, OnVersionEggClicked, "TIP_VERSION_EGG_T", "TIP_VERSION_EGG_B"));
        if (_hoveredId == "VER_EGG")
            ctx.FillRoundedRectangle(new RoundedRectangle(verRect, 4f, 4f), res.LocalPlayerHighlight);
        ctx.DrawText(
            $"v{Program.AppVersion}",
            res.BadgeFont,
            new Rect(verRect.X, verRect.Y, verRect.Width, verRect.Height),
            _hoveredId == "VER_EGG" ? res.ArkveldGold : res.TextMuted,
            DrawTextOptions.Clip
        );

        // Panel Zoom Controls: [−] 100% [+] right in header (wheel-free scaling!)
        var zoomMinusRect = new RectangleF(276f, 5f, 20f, 20f);
        var zoomValRect = new RectangleF(298f, 5f, 40f, 20f);
        var zoomPlusRect = new RectangleF(340f, 5f, 20f, 20f);
        _hitTargets.Add(new HitTarget("PZOOM_M", zoomMinusRect, () => { AdjustScale(-0.10f, _lastViewportW, _lastViewportH); _config.Save(); }, "TIP_PANEL_SCALE_T", "TIP_PANEL_SCALE_B"));
        _hitTargets.Add(new HitTarget("PZOOM_V", zoomValRect, () => { _config.SettingsPanelScale = 1.0f; EnsureLayoutBounds(_lastViewportW, _lastViewportH, null); _config.Save(); }, "TIP_PANEL_SCALE_T", "TIP_PANEL_SCALE_B"));
        _hitTargets.Add(new HitTarget("PZOOM_P", zoomPlusRect, () => { AdjustScale(+0.10f, _lastViewportW, _lastViewportH); _config.Save(); }, "TIP_PANEL_SCALE_T", "TIP_PANEL_SCALE_B"));

        DrawMiniBtn(ctx, res, "PZOOM_M", zoomMinusRect, "−");
        DrawMiniBtn(ctx, res, "PZOOM_P", zoomPlusRect, "+");
        var zValRR = new RoundedRectangle(zoomValRect, 4f, 4f);
        ctx.FillRoundedRectangle(zValRR, res.TrackBg);
        ctx.DrawRoundedRectangle(zValRR, _hoveredId == "PZOOM_V" ? res.DesignBorder : res.PanelBorder, 0.85f);
        ctx.DrawText($"{MathF.Round(s * 100f):0}%", res.BadgeFont, new Rect(zoomValRect.X, zoomValRect.Y, zoomValRect.Width, zoomValRect.Height), res.TextPrimary, DrawTextOptions.Clip);

        // Close button (✕)
        var closeRect = new RoundedRectangle(_localCloseBtnBounds, 4f, 4f);
        if (_hoveredId == "CLOSE")
            ctx.FillRoundedRectangle(closeRect, res.EnrageAccent);
        ctx.DrawText(
            "✕",
            res.BadgeFont,
            new Rect(_localCloseBtnBounds.X, _localCloseBtnBounds.Y, _localCloseBtnBounds.Width, _localCloseBtnBounds.Height),
            res.TextPrimary,
            DrawTextOptions.Clip
        );

        float innerX = PadX;
        float innerW = PanelWidth - (PadX * 2f);

        // --- 4 Clear Top-Level Tabs: Monstruos | Daño / DPS | Sala / Sync | General ---
        float tabY = HeaderHeight + 7f;
        (SettingsTab tab, string key)[] tabs =
        [
            (SettingsTab.Monsters, "TAB_MONSTERS"),
            (SettingsTab.Damage, "TAB_DAMAGE"),
            (SettingsTab.Sync, "TAB_SYNC"),
            (SettingsTab.General, "TAB_GENERAL")
        ];
        DrawTabBar(ctx, res, innerX, tabY, innerW, tabs);

        float cy = tabY + TabBarHeight + 8f;

        switch (ActiveTab)
        {
            case SettingsTab.Monsters:
                cy = DrawMonsterSubTabBar(ctx, res, innerX, cy, innerW);
                switch (ActiveMonsterSubTab)
                {
                    case MonsterSubTab.Card:
                        DrawMonstersCardSubTab(ctx, res, innerX, cy, innerW);
                        break;
                    case MonsterSubTab.Ailments:
                        DrawMonstersAilmentsSubTab(ctx, res, innerX, cy, innerW);
                        break;
                    case MonsterSubTab.Parts:
                        DrawMonstersPartsSubTab(ctx, res, innerX, cy, innerW);
                        break;
                }
                break;

            case SettingsTab.Damage:
                DrawDamageTab(ctx, res, innerX, cy + 2f, innerW);
                break;

            case SettingsTab.Sync:
                DrawSyncTab(ctx, res, innerX, cy + 2f, innerW);
                break;

            case SettingsTab.General:
                DrawGeneralTab(ctx, res, innerX, cy + 2f, innerW);
                break;
        }

        // --- Persistent Footer Actions ---
        float footerY = PanelHeight - FooterBtnH - 10f;
        ctx.DrawLine(
            new Vector2(innerX, footerY - 6f),
            new Vector2(innerX + innerW, footerY - 6f),
            res.SubBlockBorder,
            0.8f
        );

        float btnGap = 6f;
        float btnW = (innerW - (btnGap * 2f)) / 3f;
        DrawActionButton(ctx, res, "ACT_RESET", new RectangleF(innerX, footerY, btnW, FooterBtnH), _loc.UiText("SETTINGS_RESET_BTN"), _resetLayout, "TIP_RESET_T", "TIP_RESET_B");
        DrawActionButton(ctx, res, "ACT_CFG", new RectangleF(innerX + btnW + btnGap, footerY, btnW, FooterBtnH), _loc.UiText("SETTINGS_CONFIG_BTN"), _openConfig, "TIP_CFG_T", "TIP_CFG_B");
        DrawActionButton(ctx, res, "ACT_LOG", new RectangleF(innerX + ((btnW + btnGap) * 2f), footerY, btnW, FooterBtnH), _loc.UiText("SETTINGS_LOG_BTN"), _openLog, "TIP_LOG_T", "TIP_LOG_B");

        ctx.Transform = prevTransform;

        // --- Floating Hover Tooltip (positioned in viewport DIPs & scaled with panel so it stays readable and never clips!) ---
        if (!_dragging && _hoveredId is not null)
            DrawActiveTooltip(ctx, res, viewportW, viewportH, s);
    }

    private void OnVersionEggClicked()
    {
        // Ignore clicks while the Easter Egg is already playing so it cannot be spammed
        if (_isEasterEggActive())
        {
            _eggClickCount = 0;
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double elapsedSec = (now - _lastEggClickTimestamp) / (double)Stopwatch.Frequency;
        _eggClickCount = elapsedSec <= 1.8 ? _eggClickCount + 1 : 1;
        _lastEggClickTimestamp = now;

        if (_eggClickCount >= 3)
        {
            _eggClickCount = 0;
            _triggerEasterEgg();
        }
    }

    private void DrawTabBar(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float x,
        float y,
        float w,
        (SettingsTab tab, string key)[] tabs)
    {
        float gap = 3.5f;
        float tabW = (w - (gap * (tabs.Length - 1))) / tabs.Length;

        for (int i = 0; i < tabs.Length; i++)
        {
            SettingsTab tab = tabs[i].tab;
            string id = $"TAB_{i}";
            var rect = new RectangleF(x + (i * (tabW + gap)), y, tabW, TabBarHeight);
            _hitTargets.Add(new HitTarget(id, rect, () =>
            {
                if (ActiveTab != tab)
                {
                    CancelHotkeyCapture();
                    CommitActiveTextField();
                }
                ActiveTab = tab;
            }, null, null));

            bool active = ActiveTab == tab;
            bool hovered = _hoveredId == id;

            var rr = new RoundedRectangle(rect, 5f, 5f);
            ctx.FillRoundedRectangle(rr, active ? res.DesignBorder : (hovered ? res.DesignHeaderBg : res.SubBlockBg));
            ctx.DrawRoundedRectangle(rr, active ? res.DesignBorder : (hovered ? res.DesignBorder : res.SubBlockBorder), active ? 1.2f : 0.85f);

            ctx.DrawText(
                _loc.UiText(tabs[i].key),
                res.BadgeFont,
                new Rect(rect.X + 2f, rect.Y, rect.Width - 4f, rect.Height),
                active ? res.TrackBg : res.TextPrimary,
                DrawTextOptions.Clip
            );
        }
    }

    private float DrawMonsterSubTabBar(ID2D1DeviceContext ctx, RenderResources res, float x, float y, float w)
    {
        // Indented pill container clearly showing Tarjeta / Estados / Partes belong INSIDE the Monstruos widget
        var trayRect = new RoundedRectangle(new RectangleF(x, y, w, SubTabBarHeight + 4f), 5f, 5f);
        ctx.FillRoundedRectangle(trayRect, res.SubBlockBg);
        ctx.DrawRoundedRectangle(trayRect, res.SubBlockBorder, 0.8f);

        (MonsterSubTab sub, string key)[] subs =
        [
            (MonsterSubTab.Card, "SUBTAB_MON_CARD"),
            (MonsterSubTab.Ailments, "SUBTAB_MON_AILMENTS"),
            (MonsterSubTab.Parts, "SUBTAB_MON_PARTS")
        ];

        float pad = 2.5f;
        float gap = 3f;
        float subW = (w - (pad * 2f) - (gap * (subs.Length - 1))) / subs.Length;

        for (int i = 0; i < subs.Length; i++)
        {
            MonsterSubTab sub = subs[i].sub;
            string id = $"MSUB_{i}";
            var rect = new RectangleF(x + pad + (i * (subW + gap)), y + 2f, subW, SubTabBarHeight);
            _hitTargets.Add(new HitTarget(id, rect, () => ActiveMonsterSubTab = sub, null, null));

            bool active = ActiveMonsterSubTab == sub;
            bool hovered = _hoveredId == id;

            var rr = new RoundedRectangle(rect, 4f, 4f);
            if (active || hovered)
                ctx.FillRoundedRectangle(rr, active ? res.DesignHeaderBg : res.HeaderBg);
            if (active)
                ctx.DrawRoundedRectangle(rr, res.DesignBorder, 1.05f);

            ctx.DrawText(
                _loc.UiText(subs[i].key),
                res.BadgeFont,
                new Rect(rect.X + 2f, rect.Y, rect.Width - 4f, rect.Height),
                active ? res.DesignBorder : (hovered ? res.TextPrimary : res.TextSecondary),
                DrawTextOptions.Clip
            );
        }

        return y + SubTabBarHeight + 11f;
    }

    private void DrawMonstersCardSubTab(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w)
    {
        DrawToggleRow(ctx, res, x, cy, w, "M_ENABLED", _loc.UiText("SETTINGS_MONSTER_WIDGET"), _config.MonsterWidget.Enabled, () =>
        {
            _config.MonsterWidget.Enabled = !_config.MonsterWidget.Enabled;
            _config.Save();
        }, "TIP_M_ENABLED_T", "TIP_M_ENABLED_B");
        cy += RowH + 6f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_APPEARANCE"));
        cy += SectionHeaderH + 2f;
        cy = DrawWidgetWidthScaleOpacity(ctx, res, x, cy, w, "MON", _config.MonsterWidget, WidgetKind.Monsters);
        cy += 8f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("TRAY_TARGET_FILTER"));
        cy += SectionHeaderH + 3f;

        (MonsterTargetFilter filter, string labelKey, string tipT, string tipB)[] filterItems =
        [
            (MonsterTargetFilter.MarkedAndQuest, "TARGET_SHORT_MARKED", "TIP_FILTER_MARKED_T", "TIP_FILTER_MARKED_B"),
            (MonsterTargetFilter.LockOnOnly, "TARGET_SHORT_LOCKON", "TIP_FILTER_LOCKON_T", "TIP_FILTER_LOCKON_B"),
            (MonsterTargetFilter.AutoInfer, "TARGET_SHORT_AUTO", "TIP_FILTER_AUTO_T", "TIP_FILTER_AUTO_B"),
            (MonsterTargetFilter.All, "TARGET_SHORT_ALL", "TIP_FILTER_ALL_T", "TIP_FILTER_ALL_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "FILTER_", filterItems.Length,
            i => _loc.UiText(filterItems[i].labelKey),
            i => _config.MonsterOptions.TargetFilter == filterItems[i].filter,
            i =>
            {
                _config.MonsterOptions.TargetFilter = filterItems[i].filter;
                _config.Save();
                _refreshSnapshot();
            },
            i => (filterItems[i].tipT, filterItems[i].tipB));
        cy += PillH + 10f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_ELEMENTS"));
        cy += SectionHeaderH + 2f;

        DrawToggleRow(ctx, res, x, cy, w, "M_ICON", _loc.UiText("SETTINGS_SHOW_MONSTER_ICON"), _config.MonsterOptions.ShowMonsterIcon, () =>
        {
            _config.MonsterOptions.ShowMonsterIcon = !_config.MonsterOptions.ShowMonsterIcon;
            _config.Save();
        }, "TIP_MONSTER_ICON_T", "TIP_MONSTER_ICON_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "M_WEAK", _loc.UiText("SETTINGS_SHOW_WEAKNESSES"), _config.MonsterOptions.ShowWeaknesses, () =>
        {
            _config.MonsterOptions.ShowWeaknesses = !_config.MonsterOptions.ShowWeaknesses;
            _config.Save();
        }, "TIP_WEAK_T", "TIP_WEAK_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "M_CROWN", _loc.UiText("SETTINGS_SHOW_CROWN"), _config.MonsterOptions.ShowCrown, () =>
        {
            _config.MonsterOptions.ShowCrown = !_config.MonsterOptions.ShowCrown;
            _config.Save();
        }, "TIP_CROWN_T", "TIP_CROWN_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "M_ENRAGE", _loc.UiText("SETTINGS_SHOW_ENRAGE"), _config.MonsterOptions.ShowEnrage, () =>
        {
            _config.MonsterOptions.ShowEnrage = !_config.MonsterOptions.ShowEnrage;
            _config.Save();
        }, "TIP_ENRAGE_T", "TIP_ENRAGE_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "M_CAP_BADGE", _loc.UiText("SETTINGS_SHOW_CAPTURE_BADGE"), _config.MonsterOptions.ShowCaptureBadge, () =>
        {
            _config.MonsterOptions.ShowCaptureBadge = !_config.MonsterOptions.ShowCaptureBadge;
            _config.Save();
        }, "TIP_CAP_BADGE_T", "TIP_CAP_BADGE_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "M_CAP", _loc.UiText("SETTINGS_SHOW_CAPTURE"), _config.MonsterOptions.ShowCaptureThreshold, () =>
        {
            _config.MonsterOptions.ShowCaptureThreshold = !_config.MonsterOptions.ShowCaptureThreshold;
            _config.Save();
        }, "TIP_CAP_T", "TIP_CAP_B");
    }

    private void DrawMonstersAilmentsSubTab(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w)
    {
        DrawToggleRow(ctx, res, x, cy, w, "M_AILS", _loc.UiText("SETTINGS_SHOW_AILMENTS"), _config.MonsterOptions.ShowAilments, () =>
        {
            _config.MonsterOptions.ShowAilments = !_config.MonsterOptions.ShowAilments;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_AILS_T", "TIP_AILS_B", rowHeight: 22f);
        cy += 23f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_AIL_WHEN"));
        cy += SectionHeaderH + 2f;

        (AilmentVisibilityMode mode, string key, string tipT, string tipB)[] visModes =
        [
            (AilmentVisibilityMode.StickyOnceTriggered, "AIL_VIS_STICKY", "TIP_AVIS_STICKY_T", "TIP_AVIS_STICKY_B"),
            (AilmentVisibilityMode.OnlyWhileActiveOrBuilding, "AIL_VIS_ACTIVE", "TIP_AVIS_ACTIVE_T", "TIP_AVIS_ACTIVE_B"),
            (AilmentVisibilityMode.OnlyWhenActive, "AIL_VIS_PROC", "TIP_AVIS_PROC_T", "TIP_AVIS_PROC_B"),
            (AilmentVisibilityMode.AlwaysShow, "AIL_VIS_ALWAYS", "TIP_AVIS_ALWAYS_T", "TIP_AVIS_ALWAYS_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "AVIS_", visModes.Length,
            i => _loc.UiText(visModes[i].key),
            i => _config.MonsterOptions.AilmentVisibility == visModes[i].mode,
            i =>
            {
                _config.MonsterOptions.AilmentVisibility = visModes[i].mode;
                _config.MonsterOptions.ShowZeroPercentAilments = visModes[i].mode == AilmentVisibilityMode.AlwaysShow;
                _config.Save();
                _refreshSnapshot();
            },
            i => (visModes[i].tipT, visModes[i].tipB));
        cy += PillH + 5f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_AIL_HOW"));
        cy += SectionHeaderH + 2f;

        (AilmentDisplayStyle style, string key, string tipT, string tipB)[] styles =
        [
            (AilmentDisplayStyle.Smart, "AIL_STYLE_SMART", "TIP_ASTY_SMART_T", "TIP_ASTY_SMART_B"),
            (AilmentDisplayStyle.Percentage, "AIL_STYLE_PCT", "TIP_ASTY_PCT_T", "TIP_ASTY_PCT_B"),
            (AilmentDisplayStyle.NumericValues, "AIL_STYLE_VAL", "TIP_ASTY_VAL_T", "TIP_ASTY_VAL_B"),
            (AilmentDisplayStyle.BarAndText, "AIL_STYLE_BAR", "TIP_ASTY_BAR_T", "TIP_ASTY_BAR_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "ASTY_", styles.Length,
            i => _loc.UiText(styles[i].key),
            i => _config.MonsterOptions.AilmentStyle == styles[i].style,
            i =>
            {
                _config.MonsterOptions.AilmentStyle = styles[i].style;
                _config.Save();
            },
            i => (styles[i].tipT, styles[i].tipB));
        cy += PillH + 5f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_PILL_COLUMNS"));
        cy += SectionHeaderH + 2f;

        string[] colKeys = ["SETTINGS_COL_2", "SETTINGS_COL_3", "SETTINGS_COL_4"];
        DrawSegmentedRow(ctx, res, x, cy, w, "ACOL_", PillColumnOptions.Length,
            i => _loc.UiText(colKeys[i]),
            i => _config.MonsterOptions.PillColumns == PillColumnOptions[i],
            i => ApplyPillColumns(PillColumnOptions[i]),
            _ => ("TIP_PILL_COLS_T", "TIP_PILL_COLS_B"));
        cy += PillH + 4f;

        DrawToggleRow(ctx, res, x, cy, w, "A_PULSE", _loc.UiText("SETTINGS_AIL_PULSE"), _config.MonsterOptions.EnableAlmostReadyPulse, () =>
        {
            _config.MonsterOptions.EnableAlmostReadyPulse = !_config.MonsterOptions.EnableAlmostReadyPulse;
            _config.Save();
        }, "TIP_PULSE_T", "TIP_PULSE_B", rowHeight: 21.5f);
        cy += 21.5f;

        DrawToggleRow(ctx, res, x, cy, w, "A_ICONS", _loc.UiText("SETTINGS_AIL_ICONS"), _config.MonsterOptions.ShowAilmentIcons, () =>
        {
            _config.MonsterOptions.ShowAilmentIcons = !_config.MonsterOptions.ShowAilmentIcons;
            _config.Save();
        }, "TIP_AIL_ICONS_T", "TIP_AIL_ICONS_B", rowHeight: 21f);
        cy += 21f;

        DrawToggleRow(ctx, res, x, cy, w, "A_AUTOHIDE", _loc.UiText("SETTINGS_AIL_AUTOHIDE"), _config.MonsterOptions.AutoHideInactiveAilments, () =>
        {
            _config.MonsterOptions.AutoHideInactiveAilments = !_config.MonsterOptions.AutoHideInactiveAilments;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_AIL_AUTOHIDE_T", "TIP_AIL_AUTOHIDE_B", rowHeight: 21f);
        cy += 21f + 4f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_AIL_SELECT"));
        cy += SectionHeaderH + 2f;

        float colGap = 5f;
        float pillW = (w - colGap) * 0.5f;
        float pillH = 19f;
        float rowStep = 21.2f;

        for (int i = 0; i < AilmentCatalog.Length; i++)
        {
            var (groupKey, iconId, labelId) = AilmentCatalog[i];
            int col = i % 2;
            int row = i / 2;
            float px = x + (col * (pillW + colGap));
            float py = cy + (row * rowStep);

            bool enabled = _config.MonsterOptions.IsAilmentEnabled(groupKey);
            string hitId = $"AIL_TOG_{i}";
            var rect = new RectangleF(px, py, pillW, pillH);
            string capturedKey = groupKey;
            _hitTargets.Add(new HitTarget(hitId, rect, () =>
            {
                bool cur = _config.MonsterOptions.IsAilmentEnabled(capturedKey);
                _config.MonsterOptions.SetAilmentEnabled(capturedKey, !cur);
                _config.Save();
                _refreshSnapshot();
            }, "TIP_AIL_TOGGLE_T", "TIP_AIL_TOGGLE_B"));

            bool hovered = _hoveredId == hitId;
            var rr = new RoundedRectangle(rect, 4f, 4f);
            ctx.FillRoundedRectangle(rr, enabled ? res.SubBlockBg : res.TrackBg);
            ctx.DrawRoundedRectangle(
                rr,
                hovered ? res.DesignBorder : (enabled ? res.HealthGreen : res.PanelBorder),
                (hovered || enabled) ? 1.05f : 0.8f
            );

            float textLeft = px + 5f;
            if (res.Icons.DrawIcon(ctx, iconId, px + 4f, py + 3f, 13f))
                textLeft = px + 20f;

            string label = labelId.StartsWith("SETTINGS_", StringComparison.Ordinal)
                ? _loc.UiText(labelId)
                : _loc.LocalizeAilment(labelId);

            ctx.DrawText(
                label,
                res.SmallFont,
                new Rect(textLeft, py, pillW - (textLeft - px) - 30f, pillH),
                enabled ? res.TextPrimary : res.TextMuted,
                DrawTextOptions.Clip
            );
            ctx.DrawText(
                enabled ? "ON" : "OFF",
                res.BadgeFont,
                new Rect(px + pillW - 28f, py, 24f, pillH),
                enabled ? res.HealthGreen : res.TextMuted,
                DrawTextOptions.Clip
            );
        }
    }

    private void DrawMonstersPartsSubTab(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w)
    {
        DrawToggleRow(ctx, res, x, cy, w, "M_PARTS", _loc.UiText("SETTINGS_SHOW_PARTS"), _config.MonsterOptions.ShowParts, () =>
        {
            _config.MonsterOptions.ShowParts = !_config.MonsterOptions.ShowParts;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_PARTS_T", "TIP_PARTS_B", rowHeight: 22.5f);
        cy += 25f;

        // --- Section 1: Breakable Parts ---
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_BREAKABLE"));
        cy += SectionHeaderH + 2f;

        DrawToggleRow(ctx, res, x, cy, w, "P_SHOW_BRK", _loc.UiText("SETTINGS_SHOW_BREAKABLE"), _config.MonsterOptions.ShowBreakableParts, () =>
        {
            _config.MonsterOptions.ShowBreakableParts = !_config.MonsterOptions.ShowBreakableParts;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_PART_SHOW_BRK_T", "TIP_PART_SHOW_BRK_B", rowHeight: 22.5f);
        cy += 24f;

        ctx.DrawText(_loc.UiText("SETTINGS_PART_WHEN"), res.BadgeFont, new Rect(x, cy, w, 13f), res.TextMuted, DrawTextOptions.Clip);
        cy += 14f;

        (BreakableVisibilityMode mode, string key, string tipT, string tipB)[] brkVis =
        [
            (BreakableVisibilityMode.BelowOneThird, "PART_BRK_VIS_33", "TIP_PART_BRK_33_T", "TIP_PART_BRK_33_B"),
            (BreakableVisibilityMode.BelowHalf, "PART_BRK_VIS_50", "TIP_PART_BRK_50_T", "TIP_PART_BRK_50_B"),
            (BreakableVisibilityMode.OnFirstDamage, "PART_BRK_VIS_DMG", "TIP_PART_BRK_DMG_T", "TIP_PART_BRK_DMG_B"),
            (BreakableVisibilityMode.AlwaysShow, "PART_BRK_VIS_ALL", "TIP_PART_BRK_ALL_T", "TIP_PART_BRK_ALL_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "PBRKV_", brkVis.Length,
            i => _loc.UiText(brkVis[i].key),
            i => _config.MonsterOptions.BreakableVisibility == brkVis[i].mode,
            i =>
            {
                _config.MonsterOptions.BreakableVisibility = brkVis[i].mode;
                _config.Save();
                _refreshSnapshot();
            },
            i => (brkVis[i].tipT, brkVis[i].tipB));
        cy += PillH + 6f;

        ctx.DrawText(_loc.UiText("SETTINGS_PART_HOW"), res.BadgeFont, new Rect(x, cy, w, 13f), res.TextMuted, DrawTextOptions.Clip);
        cy += 14f;

        (BreakableDisplayStyle style, string key, string tipT, string tipB)[] brkStyle =
        [
            (BreakableDisplayStyle.PillPercentage, "PART_BRK_STY_PCT", "TIP_PART_BRK_PCT_T", "TIP_PART_BRK_PCT_B"),
            (BreakableDisplayStyle.PillBarAndPct, "PART_BRK_STY_BAR", "TIP_PART_BRK_BAR_T", "TIP_PART_BRK_BAR_B"),
            (BreakableDisplayStyle.PillValues, "PART_BRK_STY_VAL", "TIP_PART_BRK_VAL_T", "TIP_PART_BRK_VAL_B"),
            (BreakableDisplayStyle.FullBar, "PART_BRK_STY_FULL", "TIP_PART_BRK_FULL_T", "TIP_PART_BRK_FULL_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "PBRKS_", brkStyle.Length,
            i => _loc.UiText(brkStyle[i].key),
            i => _config.MonsterOptions.BreakableStyle == brkStyle[i].style,
            i =>
            {
                _config.MonsterOptions.BreakableStyle = brkStyle[i].style;
                _config.Save();
            },
            i => (brkStyle[i].tipT, brkStyle[i].tipB));
        cy += PillH + 10f;

        // --- Section 2: Severable Parts ---
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_SEVERABLE"));
        cy += SectionHeaderH + 2f;

        DrawToggleRow(ctx, res, x, cy, w, "P_SHOW_SEV", _loc.UiText("SETTINGS_SHOW_SEVERABLE"), _config.MonsterOptions.ShowSeverableParts, () =>
        {
            _config.MonsterOptions.ShowSeverableParts = !_config.MonsterOptions.ShowSeverableParts;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_PART_SHOW_SEV_T", "TIP_PART_SHOW_SEV_B", rowHeight: 22.5f);
        cy += 24f;

        ctx.DrawText(_loc.UiText("SETTINGS_PART_WHEN"), res.BadgeFont, new Rect(x, cy, w, 13f), res.TextMuted, DrawTextOptions.Clip);
        cy += 14f;

        (SeverableVisibilityMode mode, string key, string tipT, string tipB)[] sevVis =
        [
            (SeverableVisibilityMode.AlwaysShow, "PART_SEV_VIS_ALL", "TIP_PART_SEV_ALL_T", "TIP_PART_SEV_ALL_B"),
            (SeverableVisibilityMode.OnFirstDamage, "PART_SEV_VIS_DMG", "TIP_PART_SEV_DMG_T", "TIP_PART_SEV_DMG_B"),
            (SeverableVisibilityMode.BelowHalf, "PART_SEV_VIS_50", "TIP_PART_SEV_50_T", "TIP_PART_SEV_50_B"),
            (SeverableVisibilityMode.BelowOneThird, "PART_SEV_VIS_33", "TIP_PART_SEV_33_T", "TIP_PART_SEV_33_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "PSEVV_", sevVis.Length,
            i => _loc.UiText(sevVis[i].key),
            i => _config.MonsterOptions.SeverableVisibility == sevVis[i].mode,
            i =>
            {
                _config.MonsterOptions.SeverableVisibility = sevVis[i].mode;
                _config.Save();
                _refreshSnapshot();
            },
            i => (sevVis[i].tipT, sevVis[i].tipB));
        cy += PillH + 6f;

        ctx.DrawText(_loc.UiText("SETTINGS_PART_HOW"), res.BadgeFont, new Rect(x, cy, w, 13f), res.TextMuted, DrawTextOptions.Clip);
        cy += 14f;

        (SeverableDisplayStyle style, string key, string tipT, string tipB)[] sevStyle =
        [
            (SeverableDisplayStyle.BarWithHp, "PART_SEV_STY_HP", "TIP_PART_SEV_HP_T", "TIP_PART_SEV_HP_B"),
            (SeverableDisplayStyle.BarPercentage, "PART_SEV_STY_PCT", "TIP_PART_SEV_PCT_T", "TIP_PART_SEV_PCT_B"),
            (SeverableDisplayStyle.PillPercentage, "PART_SEV_STY_PILL", "TIP_PART_SEV_PILL_T", "TIP_PART_SEV_PILL_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "PSEVS_", sevStyle.Length,
            i => _loc.UiText(sevStyle[i].key),
            i => _config.MonsterOptions.SeverableStyle == sevStyle[i].style,
            i =>
            {
                _config.MonsterOptions.SeverableStyle = sevStyle[i].style;
                _config.Save();
            },
            i => (sevStyle[i].tipT, sevStyle[i].tipB));
        cy += PillH + 10f;

        // --- Shared Broken/Severed & Auto-Hide Toggles ---
        DrawToggleRow(ctx, res, x, cy, w, "P_HIDE_BRK", _loc.UiText("SETTINGS_HIDE_BROKEN"), _config.MonsterOptions.HideBrokenParts, () =>
        {
            _config.MonsterOptions.HideBrokenParts = !_config.MonsterOptions.HideBrokenParts;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_PART_HIDE_BRK_T", "TIP_PART_HIDE_BRK_B", rowHeight: 22.5f);
        cy += 23f;

        DrawToggleRow(ctx, res, x, cy, w, "P_AUTOHIDE", _loc.UiText("SETTINGS_PART_AUTOHIDE"), _config.MonsterOptions.AutoHideInactiveParts, () =>
        {
            _config.MonsterOptions.AutoHideInactiveParts = !_config.MonsterOptions.AutoHideInactiveParts;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_PART_AUTOHIDE_T", "TIP_PART_AUTOHIDE_B", rowHeight: 22.5f);
    }

    private void ApplyPillColumns(int cols)
    {
        int clamped = Math.Clamp(cols, 2, 4);
        _config.MonsterOptions.PillColumns = clamped;

        float curW = _config.MonsterWidget.Width;
        bool isPresetWidth = Math.Abs(curW - 356f) < 1.5f || Math.Abs(curW - 480f) < 1.5f || Math.Abs(curW - 620f) < 1.5f;
        float recommendedW = clamped switch
        {
            3 => 480f,
            4 => 620f,
            _ => WidgetPlacement.DefaultMonsterWidth
        };

        if (isPresetWidth || curW < clamped * 110f)
            _config.MonsterWidget.Width = recommendedW;

        _config.Save();
    }

    private void DrawSyncTab(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w)
    {
        SyncOptions opts = _config.Sync;
        SyncStatusSnapshot st = _getSyncStatus();
        long nowMs = Environment.TickCount64;
        if (_syncToastKey is not null && nowMs > _syncToastUntilMs)
        {
            _syncToastKey = null;
            _syncToastIsError = false;
        }

        // --- Live Status Card ---
        float statusH = 36f;
        var statusRR = new RoundedRectangle(new RectangleF(x, cy, w, statusH), 5f, 5f);
        ctx.FillRoundedRectangle(statusRR, res.SubBlockBg);

        (ID2D1SolidColorBrush dotBrush, string stateLine) = st.State switch
        {
            SyncConnectionState.Hosting => (res.HealthGreen, string.Format(_loc.UiText("SYNC_STATE_HOST"), Math.Max(1, st.PeerCount), SyncProtocol.MaxPeersPerRoom)),
            SyncConnectionState.ConnectedAsClient => (res.CaptureMarker, string.Format(_loc.UiText("SYNC_STATE_CLIENT"), string.IsNullOrEmpty(st.HostName) ? "?" : st.HostName, st.RttMs)),
            SyncConnectionState.IdleSolo => (res.TextMuted, _loc.UiText("SYNC_STATE_SOLO")),
            SyncConnectionState.Connecting => (res.HealthYellow, _loc.UiText("SYNC_STATE_CONNECTING")),
            SyncConnectionState.FallbackLocal => (res.HealthYellow, _loc.UiText("SYNC_STATE_FALLBACK")),
            SyncConnectionState.Reconnecting => (res.HealthYellow, _loc.UiText("SYNC_STATE_RECONNECTING")),
            SyncConnectionState.Error => (res.HealthRed, _loc.UiText("SYNC_STATE_ERROR")),
            _ => (res.TextMuted, string.IsNullOrEmpty(opts.RelayUrl) ? _loc.UiText("SYNC_STATE_UNCONFIGURED") : _loc.UiText("SYNC_STATE_OFF"))
        };

        ctx.DrawRoundedRectangle(statusRR, st.State == SyncConnectionState.Hosting ? res.HealthGreen : (st.State == SyncConnectionState.ConnectedAsClient ? res.CaptureMarker : res.SubBlockBorder), 1f);
        ctx.FillEllipse(new Ellipse(new Vector2(x + 12f, cy + 12f), 4f, 4f), dotBrush);

        bool canCopyRoom = !string.IsNullOrEmpty(st.ActiveRoomId) || (opts.Mode == SyncMode.ManualRoom && !string.IsNullOrEmpty(opts.RoomCode));
        float copyBtnW = canCopyRoom ? 48f : 0f;
        float textW = w - 26f - (canCopyRoom ? copyBtnW + 8f : 0f);

        ctx.DrawText(stateLine, res.SmallFont, new Rect(x + 21f, cy + 3f, textW, 16f), res.TextPrimary, DrawTextOptions.Clip);

        string subLine = _syncToastKey is not null
            ? _loc.UiText(_syncToastKey)
            : (!string.IsNullOrEmpty(st.LastError)
                ? st.LastError
                : (!string.IsNullOrEmpty(st.ActiveRoomId) ? st.ActiveRoomId : (opts.RoomCode.Length > 0 ? opts.RoomCode : "—")));
        ID2D1SolidColorBrush subBrush = _syncToastKey is not null
            ? (_syncToastIsError ? res.HealthRed : res.HealthGreen)
            : (!string.IsNullOrEmpty(st.LastError) ? res.HealthRed : res.TextMuted);
        ctx.DrawText(subLine, res.BadgeFont, new Rect(x + 21f, cy + 19f, textW, 14f), subBrush, DrawTextOptions.Clip);

        if (canCopyRoom)
        {
            var copyRect = new RectangleF(x + w - copyBtnW - 6f, cy + 7f, copyBtnW, 22f);
            DrawActionButton(ctx, res, "SYNC_COPY", copyRect, _loc.UiText("SYNC_BTN_COPY"), () =>
            {
                string toCopy = !string.IsNullOrEmpty(st.ActiveRoomId) ? st.ActiveRoomId : opts.RoomCode;
                if (_setClipboard(toCopy))
                    ShowSyncToast("SYNC_TOAST_COPIED");
            }, "TIP_SYNC_COPY_T", "TIP_SYNC_COPY_B");
        }
        cy += statusH + 8f;

        if (!_showAdvancedSync)
        {
            DrawSimpleSyncView(ctx, res, x, cy, w, opts);
            return;
        }

        // --- Advanced View Back Link ---
        DrawActionButton(ctx, res, "SYNC_BACK_SIMPLE", new RectangleF(x, cy, w, 22f),
            _loc.UiText("SYNC_BTN_SIMPLE"), () =>
            {
                CommitActiveTextField();
                _showAdvancedSync = false;
            }, "TIP_SYNC_SIMPLE_T", "TIP_SYNC_SIMPLE_B");
        cy += 22f + 7f;

        // --- Sync Mode (Off / Auto / ManualRoom) ---
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SYNC_SEC_MODE"));
        cy += SectionHeaderH + 3f;
        (SyncMode mode, string labelKey, string tipT, string tipB)[] modes =
        [
            (SyncMode.Off, "SYNC_MODE_OFF", "TIP_SYNC_OFF_T", "TIP_SYNC_OFF_B"),
            (SyncMode.Auto, "SYNC_MODE_AUTO", "TIP_SYNC_AUTO_T", "TIP_SYNC_AUTO_B"),
            (SyncMode.ManualRoom, "SYNC_MODE_MANUAL", "TIP_SYNC_MANUAL_T", "TIP_SYNC_MANUAL_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "SMOD_", modes.Length,
            i => _loc.UiText(modes[i].labelKey),
            i => opts.Mode == modes[i].mode,
            i =>
            {
                opts.Mode = modes[i].mode;
                if (opts.Mode != SyncMode.Off)
                    opts.Transport = SyncTransportKind.Relay;
                _config.Save();
                _applySyncConfig();
            },
            i => (modes[i].tipT, modes[i].tipB));
        cy += PillH + 5f;

        float labelColW = 74f;
        float ctrlX = x + labelColW;
        float ctrlW = w - labelColW;
        float pasteW = 44f;

        if (opts.Mode == SyncMode.ManualRoom)
        {
            ctx.DrawText(_loc.UiText("SYNC_ROOM_CODE"), res.BadgeFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
            float btnW = 42f;
            float boxW = ctrlW - (btnW * 2f) - 8f;
            DrawTextInputBox(ctx, res, "SYNC_TXT_ROOM", SyncTextField.RoomCode,
                new RectangleF(ctrlX, cy, boxW, PillH),
                opts.RoomCode, _loc.UiText("SYNC_ROOM_PLACEHOLDER"),
                "TIP_SYNC_ROOM_T", "TIP_SYNC_ROOM_B");
            DrawActionButton(ctx, res, "SYNC_NEW_ROOM", new RectangleF(ctrlX + boxW + 4f, cy, btnW, PillH),
                _loc.UiText("SYNC_BTN_NEW"), () =>
                {
                    opts.RoomCode = SyncProtocol.GenerateRoomCode();
                    if (_activeTextField == SyncTextField.RoomCode) _editBuffer = opts.RoomCode;
                    _setClipboard(opts.RoomCode);
                    ShowSyncToast("SYNC_TOAST_NEW_CODE");
                    _config.Save();
                }, "TIP_SYNC_NEW_T", "TIP_SYNC_NEW_B");
            DrawActionButton(ctx, res, "SYNC_PASTE_ROOM", new RectangleF(ctrlX + boxW + btnW + 8f, cy, btnW, PillH),
                _loc.UiText("SYNC_BTN_PASTE"), () => PasteIntoField(SyncTextField.RoomCode), "TIP_SYNC_PASTE_T", "TIP_SYNC_PASTE_B");
            cy += PillH + 6f;
        }
        else
        {
            ctx.DrawText(_loc.UiText("SYNC_AUTO_HINT"), res.BadgeFont, new Rect(x + 2f, cy, w - 4f, 16f), res.TextMuted, DrawTextOptions.Clip);
            cy += 16f + 6f;
        }

        // --- Relay Server (Cloudflare Worker) ---
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SYNC_SEC_RELAY"));
        cy += SectionHeaderH + 3f;

        ctx.DrawText(_loc.UiText("SYNC_RELAY_URL"), res.BadgeFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        DrawTextInputBox(ctx, res, "SYNC_TXT_RELAY", SyncTextField.RelayUrl,
            new RectangleF(ctrlX, cy, ctrlW - pasteW - 4f, PillH),
            opts.RelayUrl, _loc.UiText("SYNC_RELAY_PLACEHOLDER"),
            "TIP_SYNC_RELAY_URL_T", "TIP_SYNC_RELAY_URL_B");
        DrawActionButton(ctx, res, "SYNC_PASTE_RELAY", new RectangleF(ctrlX + ctrlW - pasteW, cy, pasteW, PillH),
            _loc.UiText("SYNC_BTN_PASTE"), () => PasteIntoField(SyncTextField.RelayUrl), "TIP_SYNC_PASTE_T", "TIP_SYNC_PASTE_B");
        cy += PillH + 4f;

        ctx.DrawText(_loc.UiText("SYNC_RELAY_TOKEN"), res.BadgeFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        float clrTokW = 22f;
        float tokBoxW = Math.Max(60f, ctrlW - pasteW - clrTokW - 8f);
        DrawTextInputBox(ctx, res, "SYNC_TXT_TOKEN", SyncTextField.RelayToken,
            new RectangleF(ctrlX, cy, tokBoxW, PillH),
            opts.RelayToken, _loc.UiText("SYNC_TOKEN_PLACEHOLDER"),
            "TIP_SYNC_TOKEN_T", "TIP_SYNC_TOKEN_B",
            masked: true);
        DrawActionButton(ctx, res, "SYNC_PASTE_TOKEN", new RectangleF(ctrlX + tokBoxW + 4f, cy, pasteW, PillH),
            _loc.UiText("SYNC_BTN_PASTE"), () => PasteIntoField(SyncTextField.RelayToken), "TIP_SYNC_PASTE_T", "TIP_SYNC_PASTE_B");
        var clrTokRect = new RectangleF(ctrlX + tokBoxW + pasteW + 8f, cy, clrTokW, PillH);
        _hitTargets.Add(new HitTarget("SYNC_CLR_TOKEN", clrTokRect, () =>
        {
            if (_activeTextField == SyncTextField.RelayToken)
            {
                _activeTextField = SyncTextField.None;
                _editBuffer = string.Empty;
            }
            opts.RelayToken = string.Empty;
            _config.Save();
            if (opts.Mode != SyncMode.Off)
                _applySyncConfig();
        }, "TIP_SYNC_TOKEN_CLR_T", "TIP_SYNC_TOKEN_CLR_B"));
        DrawMiniBtn(ctx, res, "SYNC_CLR_TOKEN", clrTokRect, "✕");
        cy += PillH + 4f;

        float invGap = 6f;
        float invBtnW = (w - invGap) * 0.5f;
        DrawActionButton(ctx, res, "SYNC_PASTE_INVITE", new RectangleF(x, cy, invBtnW, 22f),
            _loc.UiText("SYNC_BTN_PASTE_INVITE"), () => TryPasteInvite(), "TIP_SYNC_INV_PASTE_T", "TIP_SYNC_INV_PASTE_B");
        bool advCopied = _syncToastKey == "SYNC_TOAST_INVITE_COPIED";
        DrawActionButton(ctx, res, "SYNC_COPY_INVITE", new RectangleF(x + invBtnW + invGap, cy, invBtnW, 22f),
            _loc.UiText(advCopied ? "SYNC_BTN_COPIED_OK" : "SYNC_BTN_COPY_INVITE"), () => TryCopyInvite(),
            "TIP_SYNC_INV_COPY_T", "TIP_SYNC_INV_COPY_B",
            accentBorder: advCopied ? res.HealthGreen : null,
            accentText: advCopied ? res.HealthGreen : null);
        cy += 22f + 6f;

        // --- Action Buttons (when Sync != Off) ---
        if (opts.Mode != SyncMode.Off)
        {
            float gap = 5f;
            float bW = (w - (gap * 2f)) / 3f;
            float bH = 23f;
            DrawActionButton(ctx, res, "SYNC_APPLY", new RectangleF(x, cy, bW, bH), _loc.UiText("SYNC_BTN_APPLY"), () =>
            {
                CommitActiveTextField();
                opts.Transport = SyncTransportKind.Relay;
                _config.Save();
                _applySyncConfig();
            }, "TIP_SYNC_APPLY_T", "TIP_SYNC_APPLY_B");

            if (st.IsLocalHost)
            {
                DrawActionButton(ctx, res, "SYNC_REL_HOST", new RectangleF(x + bW + gap, cy, bW, bH),
                    _loc.UiText("SYNC_BTN_RELEASE_HOST"), _releaseHost, "TIP_SYNC_REL_T", "TIP_SYNC_REL_B");
            }
            else
            {
                DrawActionButton(ctx, res, "SYNC_CLM_HOST", new RectangleF(x + bW + gap, cy, bW, bH),
                    _loc.UiText("SYNC_BTN_CLAIM_HOST"), _claimHost, "TIP_SYNC_CLM_T", "TIP_SYNC_CLM_B");
            }

            DrawActionButton(ctx, res, "SYNC_DISC", new RectangleF(x + ((bW + gap) * 2f), cy, bW, bH),
                _loc.UiText("SYNC_BTN_DISCONNECT"), () =>
                {
                    opts.Mode = SyncMode.Off;
                    _config.Save();
                    _disconnectSync();
                }, "TIP_SYNC_DISC_T", "TIP_SYNC_DISC_B");
            cy += bH + 7f;
        }

        // --- Independent Client Receive Toggles ---
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SYNC_SEC_RECEIVE"));
        cy += SectionHeaderH + 2f;

        const float toggleStep = 20.5f;
        DrawToggleRow(ctx, res, x, cy, w, "S_AUTOHOST", _loc.UiText("SYNC_OPT_AUTO_HOST"), opts.AutoClaimHost, () =>
        {
            opts.AutoClaimHost = !opts.AutoClaimHost;
            _config.Save();
        }, "TIP_SYNC_OPT_AUTO_T", "TIP_SYNC_OPT_AUTO_B", rowHeight: toggleStep);
        cy += toggleStep;

        DrawToggleRow(ctx, res, x, cy, w, "S_MON", _loc.UiText("SYNC_OPT_MONSTERS"), opts.ReceiveMonsters, () =>
        {
            opts.ReceiveMonsters = !opts.ReceiveMonsters;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_SYNC_OPT_MON_T", "TIP_SYNC_OPT_MON_B", rowHeight: toggleStep);
        cy += toggleStep;

        DrawToggleRow(ctx, res, x, cy, w, "S_DMG", _loc.UiText("SYNC_OPT_DAMAGE"), opts.ReceiveDamage, () =>
        {
            opts.ReceiveDamage = !opts.ReceiveDamage;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_SYNC_OPT_DMG_T", "TIP_SYNC_OPT_DMG_B", rowHeight: toggleStep);
        cy += toggleStep;

        DrawToggleRow(ctx, res, x, cy, w, "S_DTH", _loc.UiText("SYNC_OPT_DEATHS"), opts.ReceiveDeaths, () =>
        {
            opts.ReceiveDeaths = !opts.ReceiveDeaths;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_SYNC_OPT_DTH_T", "TIP_SYNC_OPT_DTH_B", rowHeight: toggleStep);
        cy += toggleStep;

        DrawToggleRow(ctx, res, x, cy, w, "S_BDG", _loc.UiText("SYNC_OPT_BADGE"), opts.ShowSyncBadge, () =>
        {
            opts.ShowSyncBadge = !opts.ShowSyncBadge;
            _config.Save();
        }, "TIP_SYNC_OPT_BDG_T", "TIP_SYNC_OPT_BDG_B", rowHeight: toggleStep);
    }

    private void DrawSimpleSyncView(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w, SyncOptions opts)
    {
        bool configured = !string.IsNullOrEmpty(opts.RelayUrl);
        bool hasErrorToast = _syncToastKey is not null && _syncToastIsError;

        if (!configured)
        {
            // --- Unconfigured State: Single prominent Paste Invite CTA ---
            DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SYNC_SEC_INVITE"));
            cy += SectionHeaderH + 4f;
            DrawActionButton(ctx, res, "SYNC_PASTE_INVITE", new RectangleF(x, cy, w, 30f),
                _loc.UiText("SYNC_BTN_PASTE_INVITE"), () => TryPasteInvite(),
                "TIP_SYNC_INV_PASTE_T", "TIP_SYNC_INV_PASTE_B",
                accentBorder: res.DesignBorder);
            cy += 30f + 8f;

            // Onboarding / error feedback card
            float infoH = 48f;
            var infoRR = new RoundedRectangle(new RectangleF(x, cy, w, infoH), 5f, 5f);
            ctx.FillRoundedRectangle(infoRR, res.SubBlockBg);
            ctx.DrawRoundedRectangle(infoRR, hasErrorToast ? res.HealthRed : res.SubBlockBorder, hasErrorToast ? 1.1f : 0.9f);

            string topMsg = hasErrorToast
                ? _loc.UiText(_syncToastKey!)
                : _loc.UiText("SYNC_SIMPLE_UNCONFIGURED_HINT");
            ctx.DrawText(topMsg, res.SmallFont, new Rect(x + 9f, cy + 5f, w - 18f, 16f),
                hasErrorToast ? res.HealthRed : res.TextPrimary, DrawTextOptions.Clip);
            ctx.DrawText(_loc.UiText("SYNC_SIMPLE_AUTO_DESC"), res.BadgeFont, new Rect(x + 9f, cy + 22f, w - 18f, 24f),
                res.TextMuted, DrawTextOptions.Clip);
            cy += infoH + 10f;
        }
        else
        {
            // --- Linked State: Hide "Paste Invite", show clear confirmation card + Copy / Change ---
            DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SYNC_SEC_LINKED"));
            cy += SectionHeaderH + 4f;

            float cardH = 52f;
            ID2D1SolidColorBrush accent = hasErrorToast ? res.HealthRed : res.HealthGreen;
            var cardRR = new RoundedRectangle(new RectangleF(x, cy, w, cardH), 5f, 5f);
            ctx.FillRoundedRectangle(cardRR, res.SubBlockBg);
            ctx.DrawRoundedRectangle(cardRR, accent, 1.1f);
            ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(x + 1.5f, cy + 5f, 3f, cardH - 10f), 1.5f, 1.5f), accent);

            string topMsg = _syncToastKey == "SYNC_TOAST_INVITE_APPLIED"
                ? _loc.UiText("SYNC_SIMPLE_JUST_LINKED")
                : (hasErrorToast
                    ? _loc.UiText(_syncToastKey!)
                    : _loc.UiText(!string.IsNullOrEmpty(opts.RelayToken) ? "SYNC_SIMPLE_READY_PRIVATE" : "SYNC_SIMPLE_READY_PUBLIC"));
            ctx.DrawText(topMsg, res.SmallFont, new Rect(x + 11f, cy + 5f, w - 20f, 16f), accent, DrawTextOptions.Clip);
            ctx.DrawText(_loc.UiText("SYNC_SIMPLE_LINKED_DESC"), res.BadgeFont, new Rect(x + 11f, cy + 22f, w - 20f, 26f),
                res.TextSecondary, DrawTextOptions.Clip);
            cy += cardH + 8f;

            const float changeW = 84f;
            const float btnGap = 6f;
            bool copiedOk = _syncToastKey == "SYNC_TOAST_INVITE_COPIED";
            DrawActionButton(ctx, res, "SYNC_COPY_INVITE", new RectangleF(x, cy, w - changeW - btnGap, 24f),
                _loc.UiText(copiedOk ? "SYNC_BTN_COPIED_OK" : "SYNC_BTN_COPY_INVITE"), () => TryCopyInvite(),
                "TIP_SYNC_INV_COPY_T", "TIP_SYNC_INV_COPY_B",
                accentBorder: copiedOk ? res.HealthGreen : null,
                accentText: copiedOk ? res.HealthGreen : null);
            DrawActionButton(ctx, res, "SYNC_CHANGE_INVITE", new RectangleF(x + w - changeW, cy, changeW, 24f),
                _loc.UiText("SYNC_BTN_CHANGE_INVITE"), () => TryPasteInvite(),
                "TIP_SYNC_CHANGE_T", "TIP_SYNC_CHANGE_B");
            cy += 24f + 10f;
        }

        // --- Master Auto-Sync Toggle ---
        DrawToggleRow(ctx, res, x, cy, w, "S_SIMPLE_AUTO", _loc.UiText("SYNC_SIMPLE_AUTO_TOGGLE"), opts.Mode != SyncMode.Off, () =>
        {
            if (opts.Mode == SyncMode.Off)
            {
                if (string.IsNullOrWhiteSpace(opts.RelayUrl))
                {
                    ShowSyncToast("SYNC_TOAST_INVITE_ERR", isError: true, durationMs: 3500);
                    return;
                }
                opts.Transport = SyncTransportKind.Relay;
                opts.Mode = SyncMode.Auto;
                _config.Save();
                _applySyncConfig();
            }
            else
            {
                opts.Mode = SyncMode.Off;
                _config.Save();
                _disconnectSync();
            }
        }, "TIP_SYNC_SIMPLE_AUTO_T", "TIP_SYNC_SIMPLE_AUTO_B", rowHeight: 24f);
        cy += 24f + 10f;

        // --- Clean Receive Toggles ---
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SYNC_SEC_RECEIVE"));
        cy += SectionHeaderH + 3f;

        const float step = 22.5f;
        DrawToggleRow(ctx, res, x, cy, w, "S_MON", _loc.UiText("SYNC_OPT_MONSTERS"), opts.ReceiveMonsters, () =>
        {
            opts.ReceiveMonsters = !opts.ReceiveMonsters;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_SYNC_OPT_MON_T", "TIP_SYNC_OPT_MON_B", rowHeight: step);
        cy += step;

        DrawToggleRow(ctx, res, x, cy, w, "S_DMG", _loc.UiText("SYNC_OPT_DAMAGE"), opts.ReceiveDamage, () =>
        {
            opts.ReceiveDamage = !opts.ReceiveDamage;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_SYNC_OPT_DMG_T", "TIP_SYNC_OPT_DMG_B", rowHeight: step);
        cy += step;

        DrawToggleRow(ctx, res, x, cy, w, "S_DTH", _loc.UiText("SYNC_OPT_DEATHS"), opts.ReceiveDeaths, () =>
        {
            opts.ReceiveDeaths = !opts.ReceiveDeaths;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_SYNC_OPT_DTH_T", "TIP_SYNC_OPT_DTH_B", rowHeight: step);
        cy += step;

        DrawToggleRow(ctx, res, x, cy, w, "S_BDG", _loc.UiText("SYNC_OPT_BADGE"), opts.ShowSyncBadge, () =>
        {
            opts.ShowSyncBadge = !opts.ShowSyncBadge;
            _config.Save();
        }, "TIP_SYNC_OPT_BDG_T", "TIP_SYNC_OPT_BDG_B", rowHeight: step);
        cy += step + 10f;

        // --- Advanced Settings Toggle Button ---
        DrawActionButton(ctx, res, "SYNC_OPEN_ADV", new RectangleF(x, cy, w, 24f),
            _loc.UiText("SYNC_BTN_ADVANCED"), () =>
            {
                CommitActiveTextField();
                _showAdvancedSync = true;
            }, "TIP_SYNC_ADVANCED_T", "TIP_SYNC_ADVANCED_B");
    }

    private void DrawTextInputBox(
        ID2D1DeviceContext ctx,
        RenderResources res,
        string id,
        SyncTextField field,
        RectangleF rect,
        string storedValue,
        string placeholder,
        string tipT,
        string tipB,
        bool masked = false)
    {
        bool focused = _activeTextField == field;
        bool hovered = _hoveredId == id;
        _hitTargets.Add(new HitTarget(id, rect, () => BeginTextEdit(field), tipT, tipB));

        var rr = new RoundedRectangle(rect, 4f, 4f);
        ctx.FillRoundedRectangle(rr, focused ? res.LocalPlayerHighlight : res.TrackBg);
        ctx.DrawRoundedRectangle(rr, focused ? res.AlmostReadyBorder : (hovered ? res.DesignBorder : res.PanelBorder), focused ? 1.25f : 0.85f);

        string rawText = focused ? _editBuffer : storedValue;
        string displayText = masked && rawText.Length > 0
            ? new string('•', Math.Min(rawText.Length, 20))
            : rawText;
        string shown = focused ? (displayText + "|") : displayText;
        bool isEmpty = !focused && string.IsNullOrEmpty(storedValue);
        ctx.DrawText(
            isEmpty ? placeholder : shown,
            res.BadgeFont,
            new Rect(rect.X + 5f, rect.Y, Math.Max(10f, rect.Width - 10f), rect.Height),
            focused ? res.TextPrimary : (isEmpty ? res.TextMuted : res.TextPrimary),
            DrawTextOptions.Clip
        );
    }

    private void DrawDamageTab(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w)
    {
        DrawToggleRow(ctx, res, x, cy, w, "D_ENABLED", _loc.UiText("SETTINGS_DAMAGE_WIDGET"), _config.DamageWidget.Enabled, () =>
        {
            _config.DamageWidget.Enabled = !_config.DamageWidget.Enabled;
            _config.Save();
        }, "TIP_D_ENABLED_T", "TIP_D_ENABLED_B");
        cy += RowH + 6f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_APPEARANCE"));
        cy += SectionHeaderH + 2f;
        cy = DrawWidgetWidthScaleOpacity(ctx, res, x, cy, w, "DMG", _config.DamageWidget, WidgetKind.Damage);
        cy += 8f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("TRAY_DPS_MODE"));
        cy += SectionHeaderH + 3f;

        (DpsTimerMode mode, string labelKey, string tipT, string tipB)[] dpsItems =
        [
            (DpsTimerMode.FirstHitToDeath, "DPS_SHORT_FIRST_HIT", "TIP_DPS_FIRST_HIT_T", "TIP_DPS_FIRST_HIT_B"),
            (DpsTimerMode.ActiveCombatOnly, "DPS_SHORT_ACTIVE", "TIP_DPS_ACTIVE_T", "TIP_DPS_ACTIVE_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "DPS_", dpsItems.Length,
            i => _loc.UiText(dpsItems[i].labelKey),
            i => _config.DamageOptions.TimerMode == dpsItems[i].mode,
            i =>
            {
                _config.DamageOptions.TimerMode = dpsItems[i].mode;
                _config.Save();
                _refreshSnapshot();
            },
            i => (dpsItems[i].tipT, dpsItems[i].tipB));
        cy += PillH + 8f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_OW_RESET_SEC"));
        cy += SectionHeaderH + 3f;

        (OpenWorldDamageResetMode mode, string labelKey, string tipT, string tipB)[] owItems =
        [
            (OpenWorldDamageResetMode.ResetOnNextMonster, "OW_RESET_NEXT", "TIP_OW_NEXT_T", "TIP_OW_NEXT_B"),
            (OpenWorldDamageResetMode.ResetImmediatelyOnKill, "OW_RESET_KILL", "TIP_OW_KILL_T", "TIP_OW_KILL_B"),
            (OpenWorldDamageResetMode.KeepUntilMapChange, "OW_RESET_MAP", "TIP_OW_MAP_T", "TIP_OW_MAP_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "OWR_", owItems.Length,
            i => _loc.UiText(owItems[i].labelKey),
            i => _config.DamageOptions.OpenWorldResetMode == owItems[i].mode,
            i =>
            {
                _config.DamageOptions.OpenWorldResetMode = owItems[i].mode;
                _config.Save();
                _openWorldResetModeChanged();
            },
            i => (owItems[i].tipT, owItems[i].tipB));
        cy += PillH + 5f;

        DrawActionButton(ctx, res, "ACT_RESET_DMG", new RectangleF(x, cy, w, 22f), _loc.UiText("SETTINGS_RESET_DMG_BTN"), _resetDamage, "TIP_RESET_DMG_T", "TIP_RESET_DMG_B");
        cy += 22f + 8f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_ELEMENTS"));
        cy += SectionHeaderH + 2f;

        DrawToggleRow(ctx, res, x, cy, w, "D_WICON", _loc.UiText("SETTINGS_SHOW_WEAPON_ICON"), _config.DamageOptions.ShowWeaponIcon, () =>
        {
            _config.DamageOptions.ShowWeaponIcon = !_config.DamageOptions.ShowWeaponIcon;
            _config.Save();
        }, "TIP_WICON_T", "TIP_WICON_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_WNAME", _loc.UiText("SETTINGS_SHOW_WEAPON_NAME"), _config.DamageOptions.ShowWeapon, () =>
        {
            _config.DamageOptions.ShowWeapon = !_config.DamageOptions.ShowWeapon;
            _config.Save();
        }, "TIP_WNAME_T", "TIP_WNAME_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_HR", _loc.UiText("SETTINGS_SHOW_HR"), _config.DamageOptions.ShowHunterRank, () =>
        {
            _config.DamageOptions.ShowHunterRank = !_config.DamageOptions.ShowHunterRank;
            _config.Save();
        }, "TIP_SHOW_HR_T", "TIP_SHOW_HR_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_AFF", _loc.UiText("SETTINGS_SHOW_AFFINITY"), _config.DamageOptions.ShowAffinity, () =>
        {
            _config.DamageOptions.ShowAffinity = !_config.DamageOptions.ShowAffinity;
            _config.Save();
        }, "TIP_SHOW_AFFINITY_T", "TIP_SHOW_AFFINITY_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_DPS", _loc.UiText("SETTINGS_SHOW_DPS"), _config.DamageOptions.ShowDps, () =>
        {
            _config.DamageOptions.ShowDps = !_config.DamageOptions.ShowDps;
            _config.Save();
        }, "TIP_SHOW_DPS_T", "TIP_SHOW_DPS_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_PCT", _loc.UiText("SETTINGS_SHOW_PCT"), _config.DamageOptions.ShowPercentage, () =>
        {
            _config.DamageOptions.ShowPercentage = !_config.DamageOptions.ShowPercentage;
            _config.Save();
        }, "TIP_SHOW_PCT_T", "TIP_SHOW_PCT_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_NPC", _loc.UiText("SETTINGS_SHOW_NPCS"), _config.DamageOptions.ShowNpcMembers, () =>
        {
            _config.DamageOptions.ShowNpcMembers = !_config.DamageOptions.ShowNpcMembers;
            _config.Save();
            _refreshSnapshot();
        }, "TIP_NPCS_T", "TIP_NPCS_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "D_COMBAT", _loc.UiText("SETTINGS_ONLY_COMBAT"), _config.DamageOptions.ShowOnlyDuringCombat, () =>
        {
            _config.DamageOptions.ShowOnlyDuringCombat = !_config.DamageOptions.ShowOnlyDuringCombat;
            _config.Save();
        }, "TIP_ONLY_COMBAT_T", "TIP_ONLY_COMBAT_B");
        cy += RowH + 6f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_PLATFORM_SEC"));
        cy += SectionHeaderH + 3f;

        (PlatformDisplayMode mode, string labelKey, string tipT, string tipB)[] platItems =
        [
            (PlatformDisplayMode.Hidden, "PLATFORM_MODE_HIDDEN", "TIP_PLT_HIDDEN_T", "TIP_PLT_HIDDEN_B"),
            (PlatformDisplayMode.Icon, "PLATFORM_MODE_ICON", "TIP_PLT_ICON_T", "TIP_PLT_ICON_B"),
            (PlatformDisplayMode.Label, "PLATFORM_MODE_LABEL", "TIP_PLT_LABEL_T", "TIP_PLT_LABEL_B"),
            (PlatformDisplayMode.IconAndLabel, "PLATFORM_MODE_BOTH", "TIP_PLT_BOTH_T", "TIP_PLT_BOTH_B")
        ];
        DrawSegmentedRow(ctx, res, x, cy, w, "DPLT_", platItems.Length,
            i => _loc.UiText(platItems[i].labelKey),
            i => _config.DamageOptions.PlatformDisplay == platItems[i].mode,
            i =>
            {
                _config.DamageOptions.PlatformDisplay = platItems[i].mode;
                _config.Save();
            },
            i => (platItems[i].tipT, platItems[i].tipB));
    }

    private void DrawGeneralTab(ID2D1DeviceContext ctx, RenderResources res, float x, float cy, float w)
    {
        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_WINDOW"));
        cy += SectionHeaderH + 4f;

        float labelColW = 112f;
        float ctrlX = x + labelColW;
        float ctrlW = w - labelColW;

        ctx.DrawText(_loc.UiText("SETTINGS_MONITOR_LABEL"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextPrimary, DrawTextOptions.Clip);
        DrawMonitorSelector(ctx, res, ctrlX, cy, ctrlW);
        cy += PillH + 7f;

        DrawToggleRow(ctx, res, x, cy, w, "B_UNFOCUSED", _loc.UiText("TRAY_HIDE_UNFOCUSED"), _config.HideWhenUnfocused, () =>
        {
            _config.HideWhenUnfocused = !_config.HideWhenUnfocused;
            _config.Save();
        }, "TIP_UNFOCUSED_T", "TIP_UNFOCUSED_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "B_GAMEUI", _loc.UiText("TRAY_HIDE_GAME_UI"), _config.HideWhenGameUiOpen, () =>
        {
            _config.HideWhenGameUiOpen = !_config.HideWhenGameUiOpen;
            _config.Save();
        }, "TIP_GAMEUI_T", "TIP_GAMEUI_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "B_DEMO", _loc.UiText("TRAY_DEMO_MODE"), _getIsDemoMode(), () =>
        {
            _setDemoMode(!_getIsDemoMode());
        }, "TIP_DEMO_T", "TIP_DEMO_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "B_DECIMALS", _loc.UiText("SETTINGS_SHOW_DECIMALS"), _config.ShowDecimals, () =>
        {
            _config.ShowDecimals = !_config.ShowDecimals;
            _config.Save();
        }, "TIP_DECIMALS_T", "TIP_DECIMALS_B");
        cy += RowH + 10f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_PERF"));
        cy += SectionHeaderH + 4f;

        ctx.DrawText(_loc.UiText("SETTINGS_POLLING_SHORT"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        DrawSegmentedRow(ctx, res, ctrlX, cy, ctrlW, "POLL_", PollOptions.Length,
            i => $"{PollOptions[i]}ms",
            i => _config.PollingRateMs == PollOptions[i],
            i =>
            {
                _config.PollingRateMs = PollOptions[i];
                _config.Save();
            },
            _ => ("TIP_POLL_T", "TIP_POLL_B"));
        cy += PillH + 6f;

        ctx.DrawText(_loc.UiText("SETTINGS_FPS_SHORT"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        DrawSegmentedRow(ctx, res, ctrlX, cy, ctrlW, "FPS_", FpsOptions.Length,
            i => $"{FpsOptions[i]}",
            i => _config.MaxOverlayFps == FpsOptions[i],
            i =>
            {
                _config.MaxOverlayFps = FpsOptions[i];
                _config.Save();
            },
            _ => ("TIP_FPS_T", "TIP_FPS_B"));
        cy += PillH + 6f;

        ctx.DrawText(_loc.UiText("TRAY_LANGUAGE"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        DrawLanguageSelector(ctx, res, ctrlX, cy, ctrlW);
        cy += PillH + 8f;

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_HOTKEYS"));
        cy += SectionHeaderH + 4f;

        float actionBtnW = 22f;
        float hkBtnW = ctrlW - actionBtnW - 3f;

        // Row 1: Primary Design Mode hotkey (replaces ScrollLock)
        ctx.DrawText(_loc.UiText("SETTINGS_HK_DESIGN"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextPrimary, DrawTextOptions.Clip);
        DrawHotkeyCaptureButton(
            ctx, res, "HK_DESIGN_PRI", new RectangleF(ctrlX, cy, hkBtnW, PillH),
            HotkeySlot.DesignPrimary, _config.DesignModeVirtualKey, _config.DesignModeModifiers,
            "TIP_HK_DESIGN_T", "TIP_HK_DESIGN_B");
        var rstDesignRect = new RectangleF(ctrlX + hkBtnW + 3f, cy, actionBtnW, PillH);
        _hitTargets.Add(new HitTarget("HK_DESIGN_RST", rstDesignRect, () =>
        {
            CancelHotkeyCapture();
            _config.DesignModeVirtualKey = LiteConfig.DefaultDesignModeVirtualKey;
            _config.DesignModeModifiers = LiteConfig.DefaultDesignModeModifiers;
            _config.DesignModeAltVirtualKey = LiteConfig.DefaultDesignModeAltVirtualKey;
            _config.DesignModeAltModifiers = LiteConfig.DefaultDesignModeAltModifiers;
            _hotkeyFeedbackKey = _reloadHotkeys() ? null : "SETTINGS_HK_IN_USE";
            _config.Save();
        }, "TIP_HK_RST_T", "TIP_HK_RST_B"));
        DrawMiniBtn(ctx, res, "HK_DESIGN_RST", rstDesignRect, "↺");
        cy += PillH + 5f;

        // Row 2: 1-click quick presets for keyboards without ScrollLock
        ctx.DrawText(_loc.UiText("SETTINGS_HK_PRESETS"), res.BadgeFont, new Rect(x, cy, labelColW - 4f, 20f), res.TextMuted, DrawTextOptions.Clip);
        (string label, uint vk, uint mods)[] presets =
        [
            ("ScrLk", Win32.VK_SCROLL, 0),
            ("F8", Win32.VK_F8, 0),
            ("Insert", Win32.VK_INSERT, 0),
            ("Pause", Win32.VK_PAUSE, 0)
        ];
        DrawSegmentedRow(ctx, res, ctrlX, cy, ctrlW, "HKP_", presets.Length,
            i => presets[i].label,
            i => _config.DesignModeVirtualKey == presets[i].vk && _config.DesignModeModifiers == presets[i].mods,
            i => ApplyDesignPreset(presets[i].vk, presets[i].mods),
            _ => ("TIP_HK_PRESETS_T", "TIP_HK_PRESETS_B"));
        cy += PillH + 5f;

        // Row 3: Alternative Design Mode hotkey (default: Ctrl+Alt+D)
        ctx.DrawText(_loc.UiText("SETTINGS_HK_DESIGN_ALT"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        DrawHotkeyCaptureButton(
            ctx, res, "HK_DESIGN_ALT", new RectangleF(ctrlX, cy, hkBtnW, PillH),
            HotkeySlot.DesignAlt, _config.DesignModeAltVirtualKey, _config.DesignModeAltModifiers,
            "TIP_HK_ALT_T", "TIP_HK_ALT_B");
        var clrAltRect = new RectangleF(ctrlX + hkBtnW + 3f, cy, actionBtnW, PillH);
        _hitTargets.Add(new HitTarget("HK_ALT_CLR", clrAltRect, () =>
        {
            CancelHotkeyCapture();
            if (_config.DesignModeVirtualKey == 0)
                return;
            _config.DesignModeAltVirtualKey = 0;
            _config.DesignModeAltModifiers = 0;
            _hotkeyFeedbackKey = _reloadHotkeys() ? null : "SETTINGS_HK_IN_USE";
            _config.Save();
        }, "TIP_HK_CLR_T", "TIP_HK_CLR_B"));
        DrawMiniBtn(ctx, res, "HK_ALT_CLR", clrAltRect, "✕");
        cy += PillH + 5f;

        // Row 4: Show/Hide Overlay hotkey (default: F9)
        ctx.DrawText(_loc.UiText("SETTINGS_HK_TOGGLE"), res.SmallFont, new Rect(x, cy, labelColW - 4f, PillH), res.TextSecondary, DrawTextOptions.Clip);
        DrawHotkeyCaptureButton(
            ctx, res, "HK_TOGGLE", new RectangleF(ctrlX, cy, hkBtnW, PillH),
            HotkeySlot.ToggleOverlay, _config.ToggleOverlayVirtualKey, _config.ToggleOverlayModifiers,
            "TIP_HK_TOGGLE_T", "TIP_HK_TOGGLE_B");
        var rstToggleRect = new RectangleF(ctrlX + hkBtnW + 3f, cy, actionBtnW, PillH);
        _hitTargets.Add(new HitTarget("HK_TOGGLE_RST", rstToggleRect, () =>
        {
            CancelHotkeyCapture();
            _config.ToggleOverlayVirtualKey = LiteConfig.DefaultToggleOverlayVirtualKey;
            _config.ToggleOverlayModifiers = LiteConfig.DefaultToggleOverlayModifiers;
            _hotkeyFeedbackKey = _reloadHotkeys() ? null : "SETTINGS_HK_IN_USE";
            _config.Save();
        }, "TIP_HK_RST_T", "TIP_HK_RST_B"));
        DrawMiniBtn(ctx, res, "HK_TOGGLE_RST", rstToggleRect, "↺");
        cy += PillH + 4f;

        if (!string.IsNullOrEmpty(_hotkeyFeedbackKey))
        {
            ctx.DrawText(
                _loc.UiText(_hotkeyFeedbackKey),
                res.BadgeFont,
                new Rect(x, cy, w, 14f),
                res.HealthYellow,
                DrawTextOptions.Clip
            );
            cy += 16f;
        }
        else
        {
            cy += 4f;
        }

        DrawSectionHeader(ctx, res, x, cy, w, _loc.UiText("SETTINGS_SEC_UPDATES"));
        cy += SectionHeaderH + 4f;

        DrawToggleRow(ctx, res, x, cy, w, "UPD_AUTO", _loc.UiText("SETTINGS_UPD_AUTO"), _config.Updates.AutoUpdateEnabled, () =>
        {
            bool next = !_config.Updates.AutoUpdateEnabled;
            _config.Updates.AutoUpdateEnabled = next;
            _config.Updates.AutoInstallWhenIdle = next;
            _config.Save();
        }, "TIP_UPD_AUTO_T", "TIP_UPD_AUTO_B");
        cy += RowH;

        DrawToggleRow(ctx, res, x, cy, w, "UPD_MAPS", _loc.UiText("SETTINGS_UPD_MAPS"), _config.Updates.AutoUpdateMaps, () =>
        {
            _config.Updates.AutoUpdateMaps = !_config.Updates.AutoUpdateMaps;
            _config.Save();
        }, "TIP_UPD_MAPS_T", "TIP_UPD_MAPS_B");
        cy += RowH + 1f;

        UpdateStatusSnapshot upd = _getUpdateStatus();
        (string statusText, ID2D1SolidColorBrush statusBrush, string btnText, bool highlightBtn, bool btnEnabled, Action btnAction) = upd.State switch
        {
            UpdateState.Checking => (
                _loc.UiText("SETTINGS_UPD_CHECKING"),
                res.TextSecondary,
                _loc.UiText("SETTINGS_UPD_BTN_CHECKING"),
                false,
                false,
                static () => { }),
            UpdateState.UpToDate => (
                string.Format(_loc.UiText("SETTINGS_UPD_UPTODATE"), upd.CurrentVersion),
                res.HealthGreen,
                _loc.UiText("SETTINGS_UPD_BTN_CHECK"),
                false,
                true,
                _checkUpdates),
            UpdateState.Downloading => (
                string.Format(_loc.UiText("SETTINGS_UPD_DOWNLOADING"), upd.LatestVersion ?? "", upd.DownloadPercent),
                res.DesignBorder,
                $"{upd.DownloadPercent}%",
                false,
                false,
                static () => { }),
            UpdateState.ReadyToApply => (
                string.Format(_loc.UiText("SETTINGS_UPD_READY"), upd.LatestVersion ?? ""),
                res.AlmostReadyBorder,
                string.Format(_loc.UiText("SETTINGS_UPD_BTN_APPLY"), upd.LatestVersion ?? ""),
                true,
                true,
                _applyUpdate),
            UpdateState.ReadyManualDownload => (
                string.Format(_loc.UiText("SETTINGS_UPD_MANUAL"), upd.LatestVersion ?? ""),
                res.AlmostReadyBorder,
                string.Format(_loc.UiText("SETTINGS_UPD_BTN_DOWNLOAD"), upd.LatestVersion ?? ""),
                true,
                true,
                _applyUpdate),
            UpdateState.Applying => (
                string.Format(_loc.UiText("SETTINGS_UPD_APPLYING"), upd.LatestVersion ?? ""),
                res.DesignBorder,
                _loc.UiText("SETTINGS_UPD_BTN_CHECKING"),
                false,
                false,
                static () => { }),
            UpdateState.UpdatedRestarting => (
                string.Format(_loc.UiText("SETTINGS_UPD_RESTARTING"), upd.LatestVersion ?? ""),
                res.HealthGreen,
                _loc.UiText("SETTINGS_UPD_BTN_CHECKING"),
                false,
                false,
                static () => { }),
            UpdateState.Error => (
                _loc.UiText("SETTINGS_UPD_ERROR"),
                res.HealthRed,
                _loc.UiText("SETTINGS_UPD_BTN_CHECK"),
                false,
                true,
                _checkUpdates),
            _ => (
                string.Format(_loc.UiText("SETTINGS_UPD_IDLE"), upd.CurrentVersion),
                res.TextSecondary,
                _loc.UiText("SETTINGS_UPD_BTN_CHECK"),
                false,
                true,
                _checkUpdates)
        };

        float updBtnW = 118f;
        float updStatusW = w - updBtnW - 4f;
        ctx.DrawText(statusText, res.BadgeFont, new Rect(x + 2f, cy, updStatusW - 4f, PillH), statusBrush, DrawTextOptions.Clip);

        var updBtnRect = new RectangleF(x + w - updBtnW, cy, updBtnW, PillH);
        _hitTargets.Add(new HitTarget("UPD_ACT", updBtnRect, btnEnabled ? btnAction : null, "TIP_UPD_ACT_T", "TIP_UPD_ACT_B"));
        bool updHovered = btnEnabled && _hoveredId == "UPD_ACT";
        var updRR = new RoundedRectangle(updBtnRect, 4.5f, 4.5f);
        ctx.FillRoundedRectangle(updRR, highlightBtn ? res.DesignHeaderBg : (updHovered ? res.DesignHeaderBg : res.HeaderBg));
        ctx.DrawRoundedRectangle(updRR, highlightBtn ? res.AlmostReadyBorder : (updHovered ? res.DesignBorder : res.PanelBorder), (highlightBtn || updHovered) ? 1.2f : 0.9f);
        ctx.DrawText(btnText, res.BadgeFont, new Rect(updBtnRect.X + 3f, updBtnRect.Y, updBtnRect.Width - 6f, updBtnRect.Height), btnEnabled ? res.TextPrimary : res.TextMuted, DrawTextOptions.Clip);
    }

    private void DrawHotkeyCaptureButton(
        ID2D1DeviceContext ctx,
        RenderResources res,
        string id,
        RectangleF rect,
        HotkeySlot slot,
        uint vk,
        uint mods,
        string tipT,
        string tipB)
    {
        bool capturing = _capturingSlot == slot;
        bool hovered = _hoveredId == id;

        _hitTargets.Add(new HitTarget(id, rect, () => BeginHotkeyCapture(slot), tipT, tipB));

        var rr = new RoundedRectangle(rect, 4f, 4f);
        ctx.FillRoundedRectangle(rr, capturing ? res.LocalPlayerHighlight : (hovered ? res.HeaderBg : res.TrackBg));
        ctx.DrawRoundedRectangle(rr, capturing ? res.AlmostReadyBorder : (hovered ? res.DesignBorder : res.PanelBorder), capturing ? 1.3f : 0.9f);

        string label = capturing
            ? _loc.UiText("SETTINGS_HK_PRESS")
            : (vk == 0 ? _loc.UiText("SETTINGS_HK_NONE") : Win32.FormatHotkey(vk, mods));

        ctx.DrawText(
            label,
            res.BadgeFont,
            new Rect(rect.X + 4f, rect.Y, rect.Width - 8f, rect.Height),
            capturing ? res.AlmostReadyBorder : (vk == 0 ? res.TextMuted : res.TextPrimary),
            DrawTextOptions.Clip
        );
    }

    private float DrawWidgetWidthScaleOpacity(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float x,
        float y,
        float w,
        string keyPrefix,
        WidgetPlacement placement,
        WidgetKind kind)
    {
        float gap = 6f;
        float colW = (w - (gap * 2f)) / 3f;
        (float minW, float maxW, float defW) = WidgetLayoutManager.GetWidthLimits(kind);
        float curW = placement.Width <= 1f ? defW : placement.Width;

        ctx.DrawText(_loc.UiText("SETTINGS_WIDTH_COL"), res.BadgeFont, new Rect(x, y, colW, 13f), res.TextMuted, DrawTextOptions.Clip);
        ctx.DrawText(_loc.UiText("SETTINGS_SCALE_COL"), res.BadgeFont, new Rect(x + colW + gap, y, colW, 13f), res.TextMuted, DrawTextOptions.Clip);
        ctx.DrawText(_loc.UiText("SETTINGS_OPACITY_COL"), res.BadgeFont, new Rect(x + ((colW + gap) * 2f), y, colW, 13f), res.TextMuted, DrawTextOptions.Clip);
        y += 14f;

        DrawStepper(
            ctx, res, x, y, colW,
            $"{keyPrefix}_WIDTH",
            $"{MathF.Round(curW):0}px",
            onMinus: () =>
            {
                float c = placement.Width <= 1f ? defW : placement.Width;
                placement.Width = Math.Clamp(MathF.Round(c - 20f), minW, maxW);
                _config.Save();
            },
            onPlus: () =>
            {
                float c = placement.Width <= 1f ? defW : placement.Width;
                placement.Width = Math.Clamp(MathF.Round(c + 20f), minW, maxW);
                _config.Save();
            },
            "TIP_WIDTH_T", "TIP_WIDTH_B");

        DrawStepper(
            ctx, res, x + colW + gap, y, colW,
            $"{keyPrefix}_SCALE",
            $"{MathF.Round(placement.Scale * 100f):0}%",
            onMinus: () =>
            {
                placement.Scale = Math.Clamp(MathF.Round(placement.Scale - 0.05f, 2), 0.50f, 2.50f);
                _config.Save();
            },
            onPlus: () =>
            {
                placement.Scale = Math.Clamp(MathF.Round(placement.Scale + 0.05f, 2), 0.50f, 2.50f);
                _config.Save();
            },
            "TIP_SCALE_T", "TIP_SCALE_B");

        DrawStepper(
            ctx, res, x + ((colW + gap) * 2f), y, colW,
            $"{keyPrefix}_OPAC",
            $"{MathF.Round(placement.Opacity * 100f):0}%",
            onMinus: () =>
            {
                placement.Opacity = Math.Clamp(MathF.Round(placement.Opacity - 0.05f, 2), 0.20f, 1.0f);
                _config.Save();
            },
            onPlus: () =>
            {
                placement.Opacity = Math.Clamp(MathF.Round(placement.Opacity + 0.05f, 2), 0.20f, 1.0f);
                _config.Save();
            },
            "TIP_OPACITY_T", "TIP_OPACITY_B");

        return y + PillH;
    }

    private void DrawMonitorSelector(ID2D1DeviceContext ctx, RenderResources res, float x, float y, float w)
    {
        float arrowW = 24f;
        var prevRect = new RectangleF(x, y, arrowW, PillH);
        var nextRect = new RectangleF(x + w - arrowW, y, arrowW, PillH);
        var midRect = new RectangleF(x + arrowW + 3f, y, w - (arrowW * 2f) - 6f, PillH);

        _hitTargets.Add(new HitTarget("MON_PREV", prevRect, () => CycleDisplayTarget(-1), "TIP_MONITOR_T", "TIP_MONITOR_B"));
        _hitTargets.Add(new HitTarget("MON_NEXT", nextRect, () => CycleDisplayTarget(+1), "TIP_MONITOR_T", "TIP_MONITOR_B"));
        _hitTargets.Add(new HitTarget("MON_VAL", midRect, () => CycleDisplayTarget(+1), "TIP_MONITOR_T", "TIP_MONITOR_B"));

        DrawMiniBtn(ctx, res, "MON_PREV", prevRect, "◀");
        DrawMiniBtn(ctx, res, "MON_NEXT", nextRect, "▶");

        bool hovered = _hoveredId == "MON_VAL";
        var midRR = new RoundedRectangle(midRect, 4f, 4f);
        ctx.FillRoundedRectangle(midRR, hovered ? res.HeaderBg : res.TrackBg);
        ctx.DrawRoundedRectangle(midRR, hovered ? res.DesignBorder : res.PanelBorder, 0.9f);

        ctx.DrawText(
            FormatDisplayTargetLabel(_config.DisplayTarget),
            res.BadgeFont,
            new Rect(midRect.X + 4f, midRect.Y, midRect.Width - 8f, midRect.Height),
            res.TextPrimary,
            DrawTextOptions.Clip
        );
    }

    private List<(string value, string label)> BuildDisplayTargetOptions()
    {
        List<Win32.DisplayMonitorInfo> monitors = Win32.GetMonitors();
        var options = new List<(string value, string label)>(monitors.Count + 2)
        {
            (LiteConfig.DisplayTargetGameWindow, _loc.UiText("MONITOR_GAME_AUTO"))
        };

        for (int i = 0; i < monitors.Count; i++)
        {
            Win32.DisplayMonitorInfo m = monitors[i];
            string tag = m.IsPrimary
                ? $"{_loc.UiText("MONITOR_SHORT")} {m.Index} ★ ({m.Bounds.Width}×{m.Bounds.Height})"
                : $"{_loc.UiText("MONITOR_SHORT")} {m.Index} ({m.Bounds.Width}×{m.Bounds.Height})";
            options.Add((m.DeviceName, tag));
        }

        if (monitors.Count >= 2)
            options.Add((LiteConfig.DisplayTargetAllMonitors, _loc.UiText("MONITOR_ALL")));

        return options;
    }

    private string FormatDisplayTargetLabel(string target)
    {
        List<(string value, string label)> options = BuildDisplayTargetOptions();
        for (int i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].value, target, StringComparison.OrdinalIgnoreCase))
                return options[i].label;
        }
        return _loc.UiText("MONITOR_GAME_AUTO");
    }

    private void CycleDisplayTarget(int step)
    {
        List<(string value, string label)> options = BuildDisplayTargetOptions();
        if (options.Count == 0)
            return;

        int currentIdx = options.FindIndex(o => string.Equals(o.value, _config.DisplayTarget, StringComparison.OrdinalIgnoreCase));
        if (currentIdx < 0)
            currentIdx = 0;

        int nextIdx = (currentIdx + step + options.Count) % options.Count;
        _config.DisplayTarget = options[nextIdx].value;
        _config.Save();
        _displayTargetChanged();
    }

    private void DrawActiveTooltip(ID2D1DeviceContext ctx, RenderResources res, float viewportW, float viewportH, float scale)
    {
        HitTarget? match = null;
        for (int i = 0; i < _hitTargets.Count; i++)
        {
            if (_hitTargets[i].Id == _hoveredId)
            {
                match = _hitTargets[i];
                break;
            }
        }

        if (match is null || string.IsNullOrEmpty(match.Value.TooltipBodyKey))
            return;

        string title = string.IsNullOrEmpty(match.Value.TooltipTitleKey) ? string.Empty : _loc.UiText(match.Value.TooltipTitleKey);
        string body = _loc.UiText(match.Value.TooltipBodyKey);
        if (string.IsNullOrWhiteSpace(body))
            return;

        float tipScale = Math.Clamp(scale, 0.90f, 1.65f);
        float tipLocalW = 268f;
        float padX = 11f;
        float padY = 8f;
        float innerW = tipLocalW - (padX * 2f) - 3f;

        using IDWriteTextLayout? titleLayout = !string.IsNullOrEmpty(title)
            ? res.DWriteFactory.CreateTextLayout(title, res.TooltipTitleFont, innerW, 80f)
            : null;
        using IDWriteTextLayout bodyLayout = res.DWriteFactory.CreateTextLayout(body, res.TooltipBodyFont, innerW, 240f);

        float titleH = titleLayout is not null ? titleLayout.Metrics.Height : 0f;
        float bodyH = bodyLayout.Metrics.Height;
        float gap = titleH > 0f ? 4f : 0f;
        float tipLocalH = padY + titleH + gap + bodyH + padY;

        float tipW = tipLocalW * tipScale;
        float tipH = tipLocalH * tipScale;
        float targetScreenTop = _y + (match.Value.LocalRect.Y * scale);
        float targetScreenBottom = _y + (match.Value.LocalRect.Bottom * scale);

        // Smart placement: left of scaled Settings Panel -> right -> above/below fallback
        float tipX = _x - tipW - 10f;
        float tipY = Math.Clamp(targetScreenTop - 6f, 46f, Math.Max(46f, viewportH - tipH - 10f));

        if (tipX < 8f)
        {
            float rightCandidate = _x + ScaledWidth + 10f;
            if (rightCandidate + tipW <= viewportW - 8f)
            {
                tipX = rightCandidate;
            }
            else
            {
                tipX = Math.Clamp(_x + ((ScaledWidth - tipW) * 0.5f), 8f, Math.Max(8f, viewportW - tipW - 8f));
                tipY = targetScreenBottom + 8f;
                if (tipY + tipH > viewportH - 8f)
                    tipY = Math.Max(46f, targetScreenTop - tipH - 8f);
            }
        }

        Matrix3x2 prev = ctx.Transform;
        ctx.Transform = Matrix3x2.CreateScale(tipScale) * Matrix3x2.CreateTranslation(tipX, tipY);

        ctx.FillRoundedRectangle(new RoundedRectangle(new RectangleF(2f, 3f, tipLocalW, tipLocalH), 7f, 7f), res.TooltipShadow);

        var cardRect = new RoundedRectangle(new RectangleF(0f, 0f, tipLocalW, tipLocalH), 6.5f, 6.5f);
        ctx.FillRoundedRectangle(cardRect, res.TooltipBg);
        ctx.DrawRoundedRectangle(cardRect, res.DesignBorder, 1.15f);

        ctx.FillRoundedRectangle(
            new RoundedRectangle(new RectangleF(1.5f, 6f, 2.8f, tipLocalH - 12f), 1.4f, 1.4f),
            res.DesignBorder);

        float textX = padX + 3f;
        float textY = padY;

        if (titleLayout is not null)
        {
            ctx.DrawTextLayout(new Vector2(textX, textY), titleLayout, res.DesignBorder, DrawTextOptions.Clip);
            textY += titleH + gap;
        }

        ctx.DrawTextLayout(new Vector2(textX, textY), bodyLayout, res.TextPrimary, DrawTextOptions.Clip);

        ctx.Transform = prev;
    }

    private void EnsureLayoutBounds(float viewportW, float viewportH, RectangleF? anchorRect)
    {
        _lastViewportW = viewportW;
        _lastViewportH = viewportH;

        if (!_hasPosition)
        {
            float anchorRight = anchorRect is { Width: > 0f } a ? a.Right : viewportW;
            float anchorTop = anchorRect is { Height: > 0f } a2 ? a2.Top : 0f;
            _x = Math.Max(12f, anchorRight - ScaledWidth - 24f);
            _y = anchorTop + 54f;
            _hasPosition = true;
        }

        _x = Math.Clamp(_x, 8f, Math.Max(8f, viewportW - ScaledWidth - 8f));
        _y = Math.Clamp(_y, 44f, Math.Max(44f, viewportH - ScaledHeight - 8f));
        UpdateBoundsOnly();
    }

    private void UpdateBoundsOnly()
    {
        _panelBounds = new RectangleF(_x, _y, ScaledWidth, ScaledHeight);
        _localHeaderDragBounds = new RectangleF(0f, 0f, PanelWidth - 32f, HeaderHeight);
        _localCloseBtnBounds = new RectangleF(PanelWidth - 26f, 4f, 22f, 22f);
    }

    private static void DrawSectionHeader(ID2D1DeviceContext ctx, RenderResources res, float x, float y, float w, string title)
    {
        ctx.DrawText(title.ToUpperInvariant(), res.SmallFont, new Rect(x, y - 1f, w, 14f), res.DesignBorder, DrawTextOptions.Clip);
        ctx.DrawLine(new Vector2(x, y + 13.5f), new Vector2(x + w, y + 13.5f), res.SubBlockBorder, 0.8f);
    }

    private void DrawToggleRow(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float x,
        float y,
        float w,
        string id,
        string label,
        bool isOn,
        Action onToggle,
        string? tipTitleKey = null,
        string? tipBodyKey = null,
        float rowHeight = RowH)
    {
        var rowRect = new RectangleF(x, y, w, rowHeight - 2f);
        _hitTargets.Add(new HitTarget(id, rowRect, onToggle, tipTitleKey, tipBodyKey));

        bool hovered = _hoveredId == id;
        if (hovered)
            ctx.FillRoundedRectangle(new RoundedRectangle(rowRect, 4f, 4f), res.LocalPlayerHighlight);

        float switchW = 40f;
        float switchH = 16.5f;
        float sx = x + w - switchW - 2f;
        float sy = y + ((rowHeight - 2f - switchH) * 0.5f);

        ctx.DrawText(label, res.SmallFont, new Rect(x + 4f, y, w - switchW - 10f, rowHeight - 2f), res.TextPrimary, DrawTextOptions.Clip);

        var pill = new RoundedRectangle(new RectangleF(sx, sy, switchW, switchH), 8.25f, 8.25f);
        ctx.FillRoundedRectangle(pill, isOn ? res.HealthGreen : res.TrackBg);
        ctx.DrawRoundedRectangle(pill, isOn ? res.HealthGreen : res.PanelBorder, 1f);

        ctx.DrawText(
            isOn ? "ON" : "OFF",
            res.BadgeFont,
            new Rect(sx, sy, switchW, switchH),
            isOn ? res.TrackBg : res.TextMuted,
            DrawTextOptions.Clip
        );
    }

    private void DrawSegmentedRow(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float x,
        float y,
        float w,
        string idPrefix,
        int count,
        Func<int, string> getLabel,
        Func<int, bool> isSelected,
        Action<int> onSelect,
        Func<int, (string? titleKey, string? bodyKey)>? getTooltip = null)
    {
        float gap = 4f;
        float segW = (w - (gap * (count - 1))) / count;

        for (int i = 0; i < count; i++)
        {
            int idx = i;
            string id = $"{idPrefix}{idx}";
            var rect = new RectangleF(x + (idx * (segW + gap)), y, segW, PillH);
            (string? tipT, string? tipB) = getTooltip is not null ? getTooltip(idx) : (null, null);
            _hitTargets.Add(new HitTarget(id, rect, () => onSelect(idx), tipT, tipB));

            bool selected = isSelected(idx);
            bool hovered = _hoveredId == id;

            var rr = new RoundedRectangle(rect, 4f, 4f);
            ctx.FillRoundedRectangle(rr, selected ? res.DesignHeaderBg : (hovered ? res.HeaderBg : res.TrackBg));
            ctx.DrawRoundedRectangle(rr, selected ? res.DesignBorder : (hovered ? res.TextMuted : res.PanelBorder), selected ? 1.2f : 0.85f);

            ctx.DrawText(
                getLabel(idx),
                res.BadgeFont,
                new Rect(rect.X + 2f, rect.Y, rect.Width - 4f, rect.Height),
                selected ? res.TextPrimary : res.TextSecondary,
                DrawTextOptions.Clip
            );
        }
    }

    private void DrawStepper(
        ID2D1DeviceContext ctx,
        RenderResources res,
        float x,
        float y,
        float w,
        string idPrefix,
        string valueText,
        Action onMinus,
        Action onPlus,
        string? tipTitleKey = null,
        string? tipBodyKey = null)
    {
        float btnW = 24f;
        var minusRect = new RectangleF(x, y, btnW, PillH);
        var plusRect = new RectangleF(x + w - btnW, y, btnW, PillH);
        var midRect = new RectangleF(x + btnW + 2.5f, y, w - (btnW * 2f) - 5f, PillH);

        string minusId = $"{idPrefix}_M";
        string plusId = $"{idPrefix}_P";
        string valId = $"{idPrefix}_V";
        _hitTargets.Add(new HitTarget(minusId, minusRect, onMinus, tipTitleKey, tipBodyKey));
        _hitTargets.Add(new HitTarget(plusId, plusRect, onPlus, tipTitleKey, tipBodyKey));
        _hitTargets.Add(new HitTarget(valId, midRect, null, tipTitleKey, tipBodyKey));

        DrawMiniBtn(ctx, res, minusId, minusRect, "−");
        DrawMiniBtn(ctx, res, plusId, plusRect, "+");

        var midRR = new RoundedRectangle(midRect, 4f, 4f);
        ctx.FillRoundedRectangle(midRR, res.TrackBg);
        ctx.DrawRoundedRectangle(midRR, _hoveredId == valId ? res.DesignBorder : res.PanelBorder, 0.85f);
        ctx.DrawText(valueText, res.BadgeFont, new Rect(midRect.X + 2f, midRect.Y, midRect.Width - 4f, midRect.Height), res.TextPrimary, DrawTextOptions.Clip);
    }

    private void DrawLanguageSelector(ID2D1DeviceContext ctx, RenderResources res, float x, float y, float w)
    {
        float arrowW = 24f;
        var prevRect = new RectangleF(x, y, arrowW, PillH);
        var nextRect = new RectangleF(x + w - arrowW, y, arrowW, PillH);
        var midRect = new RectangleF(x + arrowW + 3f, y, w - (arrowW * 2f) - 6f, PillH);

        _hitTargets.Add(new HitTarget("LANG_PREV", prevRect, () => CycleLanguage(-1), "TIP_LANG_T", "TIP_LANG_B"));
        _hitTargets.Add(new HitTarget("LANG_NEXT", nextRect, () => CycleLanguage(+1), "TIP_LANG_T", "TIP_LANG_B"));
        _hitTargets.Add(new HitTarget("LANG_VAL", midRect, () => CycleLanguage(+1), "TIP_LANG_T", "TIP_LANG_B"));

        DrawMiniBtn(ctx, res, "LANG_PREV", prevRect, "◀");
        DrawMiniBtn(ctx, res, "LANG_NEXT", nextRect, "▶");

        var midRR = new RoundedRectangle(midRect, 4f, 4f);
        ctx.FillRoundedRectangle(midRR, res.TrackBg);
        ctx.DrawRoundedRectangle(midRR, _hoveredId == "LANG_VAL" ? res.DesignBorder : res.PanelBorder, 0.85f);

        ctx.DrawText(
            FormatLanguageLabel(_config.Language),
            res.BadgeFont,
            new Rect(midRect.X + 4f, midRect.Y, midRect.Width - 8f, midRect.Height),
            res.TextPrimary,
            DrawTextOptions.Clip
        );
    }

    private void DrawMiniBtn(ID2D1DeviceContext ctx, RenderResources res, string id, RectangleF rect, string text)
    {
        bool hovered = _hoveredId == id;
        var rr = new RoundedRectangle(rect, 4f, 4f);
        ctx.FillRoundedRectangle(rr, hovered ? res.DesignHeaderBg : res.HeaderBg);
        ctx.DrawRoundedRectangle(rr, hovered ? res.DesignBorder : res.PanelBorder, 0.9f);
        ctx.DrawText(text, res.BadgeFont, new Rect(rect.X, rect.Y, rect.Width, rect.Height), res.TextPrimary, DrawTextOptions.Clip);
    }

    private void DrawActionButton(
        ID2D1DeviceContext ctx,
        RenderResources res,
        string id,
        RectangleF rect,
        string text,
        Action onClick,
        string? tipTitleKey = null,
        string? tipBodyKey = null,
        ID2D1SolidColorBrush? accentBorder = null,
        ID2D1SolidColorBrush? accentText = null)
    {
        _hitTargets.Add(new HitTarget(id, rect, onClick, tipTitleKey, tipBodyKey));
        bool hovered = _hoveredId == id;

        var rr = new RoundedRectangle(rect, 4.5f, 4.5f);
        ctx.FillRoundedRectangle(rr, hovered ? res.DesignHeaderBg : res.HeaderBg);
        ctx.DrawRoundedRectangle(rr, accentBorder ?? (hovered ? res.DesignBorder : res.PanelBorder), (hovered || accentBorder is not null) ? 1.2f : 0.9f);
        ctx.DrawText(text, res.BadgeFont, new Rect(rect.X + 3f, rect.Y, rect.Width - 6f, rect.Height), accentText ?? res.TextPrimary, DrawTextOptions.Clip);
    }

    private void CycleLanguage(int step)
    {
        string[] langs = _loc.GetAvailableLanguages();
        if (langs.Length == 0)
            return;

        int currentIdx = Array.FindIndex(langs, l => l.Equals(_config.Language, StringComparison.OrdinalIgnoreCase));
        if (currentIdx < 0)
            currentIdx = 0;

        int nextIdx = (currentIdx + step + langs.Length) % langs.Length;
        string selected = langs[nextIdx];
        _config.Language = selected;
        _config.Save();
        _loc.Reload(selected);
        _refreshLocalization();
    }

    internal static string FormatLanguageLabel(string fileName) => fileName.ToLowerInvariant() switch
    {
        "es-mx.xml" => "Español (LATAM)",
        "es-es.xml" => "Español (España)",
        "en-us.xml" => "English (US)",
        "pt-br.xml" => "Português (BR)",
        "ja-jp.xml" => "日本語",
        "ko-kr.xml" => "한국어",
        "zh-cn.xml" => "简体中文",
        "zh-tw.xml" => "繁體中文",
        "fr-fr.xml" => "Français",
        "de-de.xml" => "Deutsch",
        "it-it.xml" => "Italiano",
        "ru-ru.xml" => "Русский",
        _ => Path.GetFileNameWithoutExtension(fileName)
    };
}
