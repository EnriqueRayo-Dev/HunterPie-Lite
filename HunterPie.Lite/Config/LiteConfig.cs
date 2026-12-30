using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System.IO;

namespace HunterPie.Lite.Config;

public sealed class WidgetPlacement
{
    public const float DefaultMonsterWidth = 356f;
    public const float MinMonsterWidth = 300f;
    public const float MaxMonsterWidth = 960f;

    public const float DefaultDamageWidth = 336f;
    public const float MinDamageWidth = 260f;
    public const float MaxDamageWidth = 840f;

    public bool Enabled { get; set; } = true;
    /// <summary>Position in DIPs relative to the overlay viewport left edge.</summary>
    public float X { get; set; }
    /// <summary>Position in DIPs relative to the overlay viewport top edge.</summary>
    public float Y { get; set; }
    /// <summary>Horizontal card width in DIPs (allows stretching widgets horizontally).</summary>
    public float Width { get; set; }
    public float Scale { get; set; } = 1.0f;
    public float Opacity { get; set; } = 0.92f;
}

public enum MonsterTargetFilter
{
    /// <summary>Shows only your locked-on/marked monster; falls back to quest target or actively fought monster, never roaming clutter.</summary>
    MarkedAndQuest,
    /// <summary>Strictly shows only the monster currently locked-on/marked in-game.</summary>
    LockOnOnly,
    /// <summary>Uses HunterPie's weighted target inference (lock-on or nearest/damaged monster within 80m).</summary>
    AutoInfer,
    /// <summary>Shows all living large monsters in the current zone (up to 3).</summary>
    All
}

public enum AilmentVisibilityMode
{
    /// <summary>Hidden at 0%; appears on first hit/effect and stays pinned in its slot for the rest of the hunt.</summary>
    StickyOnceTriggered,
    /// <summary>Shown ONLY while actively running or accumulating (&gt;0%); hides cleanly when back at 0%.</summary>
    OnlyWhileActiveOrBuilding,
    /// <summary>Shown ONLY when the status effect actually triggers / is actively running (hides buildup prior to proc).</summary>
    OnlyWhenActive,
    /// <summary>Always shows all enabled core ailments from the start (even at 0%).</summary>
    AlwaysShow
}

public enum AilmentDisplayStyle
{
    /// <summary>Parry/Mount/PowerClash as remaining hits (Faltan N), other statuses as %.</summary>
    Smart,
    /// <summary>All statuses shown as percentage (%).</summary>
    Percentage,
    /// <summary>All statuses shown as raw numeric buildup (Current/Max).</summary>
    NumericValues,
    /// <summary>Mini progress fill bar inside each pill combined with Smart hits/% text.</summary>
    BarAndText
}

public enum BreakableVisibilityMode
{
    /// <summary>Shows breakable parts only once remaining HP drops to <= 1/3 (33%).</summary>
    BelowOneThird,
    /// <summary>Shows breakable parts once remaining HP drops to <= 50%.</summary>
    BelowHalf,
    /// <summary>Shows breakable parts as soon as they take their first hit (&lt; 100% HP).</summary>
    OnFirstDamage,
    /// <summary>Always shows all breakable parts from the start of the fight (even at 100%).</summary>
    AlwaysShow
}

public enum SeverableVisibilityMode
{
    /// <summary>Always shows severable parts (e.g. Tail) from the start until severed.</summary>
    AlwaysShow,
    /// <summary>Shows severable parts only after taking their first sever damage (&lt; 100%).</summary>
    OnFirstDamage,
    /// <summary>Shows severable parts once remaining sever HP drops to <= 50%.</summary>
    BelowHalf,
    /// <summary>Shows severable parts once remaining sever HP drops to <= 1/3 (33%).</summary>
    BelowOneThird
}

public enum BreakableDisplayStyle
{
    /// <summary>Compact pill with remaining % (default).</summary>
    PillPercentage,
    /// <summary>Compact pill with translucent mini HP bar + %.</summary>
    PillBarAndPct,
    /// <summary>Compact pill with raw numeric HP (Current/Max).</summary>
    PillValues,
    /// <summary>Full-width HP progress bar like severable parts.</summary>
    FullBar
}

public enum SeverableDisplayStyle
{
    /// <summary>Full-width HP progress bar with Current / Max (Pct%) text (default).</summary>
    BarWithHp,
    /// <summary>Full-width HP progress bar with clean % text only.</summary>
    BarPercentage,
    /// <summary>Compact pill with % (same grid layout as breakable pills).</summary>
    PillPercentage
}

public sealed class MonsterWidgetOptions
{
    public MonsterTargetFilter TargetFilter { get; set; } = MonsterTargetFilter.MarkedAndQuest;
    public bool ShowMonsterIcon { get; set; } = true;
    public bool ShowParts { get; set; } = true;
    public bool ShowBreakableParts { get; set; } = true;
    public bool ShowSeverableParts { get; set; } = true;
    public bool HideBrokenParts { get; set; } = true;
    public bool AutoHideInactiveParts { get; set; } = false;
    public BreakableVisibilityMode BreakableVisibility { get; set; } = BreakableVisibilityMode.BelowOneThird;
    public SeverableVisibilityMode SeverableVisibility { get; set; } = SeverableVisibilityMode.AlwaysShow;
    public BreakableDisplayStyle BreakableStyle { get; set; } = BreakableDisplayStyle.PillPercentage;
    public SeverableDisplayStyle SeverableStyle { get; set; } = SeverableDisplayStyle.BarWithHp;
    public bool ShowAilments { get; set; } = true;
    public bool AutoHideInactiveAilments { get; set; } = false;
    public bool ShowWeaknesses { get; set; } = true;
    public bool ShowAilmentIcons { get; set; } = true;
    public bool EnableAlmostReadyPulse { get; set; } = true;
    /// <summary>Number of columns for status ailment and breakable part pills (2, 3, or 4).</summary>
    public int PillColumns { get; set; } = 2;
    public AilmentVisibilityMode AilmentVisibility { get; set; } = AilmentVisibilityMode.StickyOnceTriggered;
    public AilmentDisplayStyle AilmentStyle { get; set; } = AilmentDisplayStyle.Smart;

    /// <summary>Legacy toggle kept for backward config compatibility; synced with AilmentVisibility == AlwaysShow.</summary>
    public bool ShowZeroPercentAilments { get; set; } = false;
    /// <summary>Legacy toggle kept for backward config compatibility; synced with DisabledAilments["AILMENT_FLAYER"].</summary>
    public bool ShowFlayerAilment { get; set; } = false;

    /// <summary>Ailment group IDs explicitly disabled by the user (exclusion set so new/existing ailments default ON except Flayer).</summary>
    public HashSet<string> DisabledAilments { get; set; } = new(StringComparer.Ordinal) { "AILMENT_FLAYER" };

    /// <summary>Legacy inactivity filter (kept for config compatibility; breakable <=33% and severable parts remain fixed).</summary>
    public int HideInactivePartsAfterSeconds { get; set; } = 0;
    public int MaxVisibleParts { get; set; } = 12;
    public int MaxVisibleAilments { get; set; } = 14;
    public bool ShowCaptureBadge { get; set; } = true;
    public bool ShowCaptureThreshold { get; set; } = true;
    public bool ShowCrown { get; set; } = true;
    public bool ShowEnrage { get; set; } = true;
    public bool CompactMode { get; set; } = false;

    public static string NormalizeAilmentGroupKey(string ailmentId)
    {
        if (ailmentId.StartsWith("AILMENT_FLAYER", StringComparison.Ordinal))
            return "AILMENT_FLAYER";

        if (ailmentId is "AILMENT_SHOCKTRAP" or "AILMENT_PITFALLTRAP" or "AILMENT_VINETRAP" or "AILMENT_FELYNETRAP")
            return "AILMENT_TRAPS";

        if (ailmentId == "AILMENT_RIDE")
            return "AILMENT_MOUNT";

        return ailmentId;
    }

    public bool IsAilmentEnabled(string ailmentId)
    {
        string key = NormalizeAilmentGroupKey(ailmentId);
        return DisabledAilments is null || !DisabledAilments.Contains(key);
    }

    public void SetAilmentEnabled(string groupKey, bool enabled)
    {
        DisabledAilments ??= new HashSet<string>(StringComparer.Ordinal);
        string key = NormalizeAilmentGroupKey(groupKey);
        if (enabled)
            DisabledAilments.Remove(key);
        else
            DisabledAilments.Add(key);

        if (key == "AILMENT_FLAYER")
            ShowFlayerAilment = enabled;
    }
}

public enum DpsTimerMode
{
    /// <summary>Standard fair MH DPS: starts on first hit to the monster and freezes the instant the monster dies/is captured.</summary>
    FirstHitToDeath,
    /// <summary>Active uptime DPS: only counts seconds while the player is actively dealing damage (pauses after 10s idle/camp/cart).</summary>
    ActiveCombatOnly
}

public enum OpenWorldDamageResetMode
{
    /// <summary>Keeps final frozen summary while carving; auto-resets to 0 on first hit to a new open-world monster (multi-target quests always sum all quest targets).</summary>
    ResetOnNextMonster,
    /// <summary>Immediately clears damage and timer to 0 as soon as an open-world monster dies or is captured.</summary>
    ResetImmediatelyOnKill,
    /// <summary>Accumulates open-world damage across all monsters until changing map, starting a quest, or pressing Reset DPS.</summary>
    KeepUntilMapChange
}

public enum PlatformDisplayMode
{
    /// <summary>Do not display player platform indicators (minimalist).</summary>
    Hidden,
    /// <summary>Show a compact vector platform icon (Steam / PlayStation / Xbox).</summary>
    Icon,
    /// <summary>Show a compact colored text pill (PC / PS5 / XBOX).</summary>
    Label,
    /// <summary>Show a compact pill combining vector icon and text label.</summary>
    IconAndLabel
}

public sealed class DamageWidgetOptions
{
    public DpsTimerMode TimerMode { get; set; } = DpsTimerMode.FirstHitToDeath;
    public OpenWorldDamageResetMode OpenWorldResetMode { get; set; } = OpenWorldDamageResetMode.ResetOnNextMonster;
    public bool ShowDps { get; set; } = true;
    public bool ShowPercentage { get; set; } = true;
    public bool ShowWeapon { get; set; } = true;
    public bool ShowWeaponIcon { get; set; } = true;
    public bool ShowHunterRank { get; set; } = true;
    public bool ShowAffinity { get; set; } = true;
    public bool ShowNpcMembers { get; set; } = true;
    public bool ShowOnlyDuringCombat { get; set; } = false;
    public PlatformDisplayMode PlatformDisplay { get; set; } = PlatformDisplayMode.Icon;
}

public enum SyncMode
{
    /// <summary>Sync disabled (default, strictly offline/local read-only).</summary>
    Off,
    /// <summary>Automatically isolates each hunt group using SHA-256 room IDs anchored to Slot 0 and auto-claims Host.</summary>
    Auto,
    /// <summary>Joins or hosts a fixed manual room code (e.g. MHW-7K4P).</summary>
    ManualRoom
}

public enum SyncTransportKind
{
    /// <summary>Connects to a configurable WebSocket Relay URL (BYOR / Cloudflare Durable Object).</summary>
    Relay,
    /// <summary>Uses the embedded non-admin WebSocket hub for LAN, Tailscale, Radmin VPN, or ZeroTier.</summary>
    DirectLan
}

public sealed class SyncOptions
{
    public const int DefaultDirectPort = 38472;

    public SyncMode Mode { get; set; } = SyncMode.Off;
    public SyncTransportKind Transport { get; set; } = SyncTransportKind.Relay;
    public string RelayUrl { get; set; } = string.Empty;
    public string RelayToken { get; set; } = string.Empty;
    public string RoomCode { get; set; } = string.Empty;
    public bool HostDirectHub { get; set; } = false;
    public string DirectHostAddress { get; set; } = "127.0.0.1";
    public int DirectPort { get; set; } = DefaultDirectPort;
    public bool AutoClaimHost { get; set; } = true;
    public bool ReceiveMonsters { get; set; } = true;
    public bool ReceiveDamage { get; set; } = true;
    public bool ReceiveDeaths { get; set; } = true;
    public bool ShowSyncBadge { get; set; } = true;

    public const int MaxRelayTokenLength = 128;

    public void Sanitize()
    {
        RelayUrl = (RelayUrl ?? string.Empty).Trim();
        RelayToken = SanitizeToken(RelayToken);
        RoomCode = (RoomCode ?? string.Empty).Trim();
        DirectHostAddress = string.IsNullOrWhiteSpace(DirectHostAddress) ? "127.0.0.1" : DirectHostAddress.Trim();
        DirectPort = Math.Clamp(DirectPort <= 0 ? DefaultDirectPort : DirectPort, 1024, 65535);
    }

    internal static string SanitizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        var sb = new System.Text.StringBuilder(Math.Min(trimmed.Length, MaxRelayTokenLength));
        for (int i = 0; i < trimmed.Length && sb.Length < MaxRelayTokenLength; i++)
        {
            char c = trimmed[i];
            if (c >= 0x21 && c <= 0x7E)
                sb.Append(c);
        }
        return sb.ToString();
    }
}

public sealed class UpdateOptions
{
    public const string DefaultRepositoryOwner = "EnriqueRayo-Dev";
    public const string DefaultRepositoryName = "HunterPie-Lite";
    public const string DefaultManifestUrl = "https://github.com/EnriqueRayo-Dev/HunterPie-Lite/releases/latest/download/manifest.json";
    public const string DefaultOriginMapBaseUrl = "https://raw.githubusercontent.com/EnriqueRayo-Dev/HunterPie-Lite/lite/main/HunterPie/Address/";
    public const string DefaultUpstreamMapBaseUrl = "https://raw.githubusercontent.com/HunterPie/HunterPie/main/HunterPie/Address/";

    public bool AutoUpdateEnabled { get; set; } = true;
    public bool AutoInstallWhenIdle { get; set; } = true;
    public bool AutoUpdateMaps { get; set; } = true;
    public string ManifestUrl { get; set; } = string.Empty;

    public void Sanitize()
    {
        ManifestUrl = (ManifestUrl ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(ManifestUrl) && !ManifestUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ManifestUrl = string.Empty;
    }

    public string GetEffectiveManifestUrl() =>
        string.IsNullOrWhiteSpace(ManifestUrl) ? DefaultManifestUrl : ManifestUrl;
}

public sealed class LiteConfig
{
    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        Formatting = Formatting.Indented,
        ContractResolver = new DefaultContractResolver()
    };

    /// <summary>Language file name without path (default: es-mx.xml for Spanish LATAM).</summary>
    public string Language { get; set; } = "es-mx.xml";

    /// <summary>Memory polling interval in milliseconds (50-500). 100ms gives very low CPU while staying responsive.</summary>
    public int PollingRateMs { get; set; } = 100;

    /// <summary>Maximum overlay redraw frequency when data changes (10-60 Hz). Idle = 0 Hz.</summary>
    public int MaxOverlayFps { get; set; } = 20;

    public const string DisplayTargetGameWindow = "GameWindow";
    public const string DisplayTargetAllMonitors = "AllMonitors";

    /// <summary>
    /// Target monitor for the overlay:
    /// "GameWindow" (follows MH Wilds), "AllMonitors" (spans full virtual desktop),
    /// or a specific Windows display device name (e.g. "\\.\DISPLAY2").
    /// </summary>
    public string DisplayTarget { get; set; } = DisplayTargetGameWindow;

    /// <summary>Hide overlay automatically when Monster Hunter Wilds is not the foreground window.</summary>
    public bool HideWhenUnfocused { get; set; } = true;

    /// <summary>Hide widgets automatically when in-game menus/UI/dialogues are open (matches HunterPie HideWhenUiOpen).</summary>
    public bool HideWhenGameUiOpen { get; set; } = false;

    /// <summary>Master visibility toggle for the entire overlay.</summary>
    public bool OverlayEnabled { get; set; } = true;

    /// <summary>Global formatting toggle: show decimal places (.0) on HP, percentages, parts, and DPS values.</summary>
    public bool ShowDecimals { get; set; } = true;

    /// <summary>Scale multiplier for the Design Mode Settings Panel (0.75 - 2.20), resizable via mouse wheel or +/- buttons.</summary>
    public float SettingsPanelScale { get; set; } = 1.0f;

    public const uint DefaultDesignModeVirtualKey = 0x91; // VK_SCROLL
    public const uint DefaultDesignModeModifiers = 0;
    public const uint DefaultDesignModeAltVirtualKey = 0x44; // VK_D
    public const uint DefaultDesignModeAltModifiers = 0x03; // MOD_ALT | MOD_CONTROL (Ctrl+Alt+D)
    public const uint DefaultToggleOverlayVirtualKey = 0x78; // VK_F9
    public const uint DefaultToggleOverlayModifiers = 0;

    /// <summary>Virtual-key code for primary Design Mode toggle (default: 0x91 = ScrollLock).</summary>
    public uint DesignModeVirtualKey { get; set; } = DefaultDesignModeVirtualKey;

    /// <summary>Win32 modifier flags for primary Design Mode toggle (MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4).</summary>
    public uint DesignModeModifiers { get; set; } = DefaultDesignModeModifiers;

    /// <summary>Alternative Design Mode toggle for 60%/65%/TKL/laptop keyboards without ScrollLock (default: Ctrl+Alt+D).</summary>
    public uint DesignModeAltVirtualKey { get; set; } = DefaultDesignModeAltVirtualKey;

    /// <summary>Win32 modifier flags for alternative Design Mode toggle (default: Ctrl+Alt).</summary>
    public uint DesignModeAltModifiers { get; set; } = DefaultDesignModeAltModifiers;

    /// <summary>Virtual-key code for Overlay Show/Hide toggle (default: 0x78 = F9).</summary>
    public uint ToggleOverlayVirtualKey { get; set; } = DefaultToggleOverlayVirtualKey;

    /// <summary>Win32 modifier flags for Overlay Show/Hide toggle.</summary>
    public uint ToggleOverlayModifiers { get; set; } = DefaultToggleOverlayModifiers;

    /// <summary>Default widgets layout (calibrated for 1920x1080 DIPs and auto-clamped to any resolution/DPI).</summary>
    public WidgetPlacement MonsterWidget { get; set; } = new()
    {
        Enabled = true,
        X = 560f,
        Y = 24f,
        Width = WidgetPlacement.DefaultMonsterWidth,
        Scale = 1.0f,
        Opacity = 0.92f
    };

    public WidgetPlacement DamageWidget { get; set; } = new()
    {
        Enabled = true,
        X = 24f,
        Y = 320f,
        Width = WidgetPlacement.DefaultDamageWidth,
        Scale = 1.0f,
        Opacity = 0.92f
    };

    public MonsterWidgetOptions MonsterOptions { get; set; } = new();
    public DamageWidgetOptions DamageOptions { get; set; } = new();
    public SyncOptions Sync { get; set; } = new();
    public UpdateOptions Updates { get; set; } = new();

    public static string GetConfigPath()
    {
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        string portablePath = Path.Combine(exeDir, "lite-config.json");

        // Portable-first: if executable folder is writable (or portable config already exists), store config alongside exe.
        // Fall back to %LOCALAPPDATA%\HunterPie.Lite if extracted to a read-only folder (e.g. Program Files).
        if (File.Exists(portablePath) || IsDirectoryWritable(exeDir))
            return portablePath;

        string appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HunterPie.Lite"
        );
        Directory.CreateDirectory(appDataDir);
        return Path.Combine(appDataDir, "lite-config.json");
    }

    public static LiteConfig Load(string? path = null)
    {
        string configPath = path ?? GetConfigPath();

        if (!File.Exists(configPath))
        {
            var fresh = new LiteConfig();
            fresh.Save(configPath);
            return fresh;
        }

        try
        {
            string json = File.ReadAllText(configPath);
            LiteConfig loaded = JsonConvert.DeserializeObject<LiteConfig>(json, SerializerSettings) ?? new LiteConfig();
            loaded.Sanitize();
            return loaded;
        }
        catch
        {
            var fallback = new LiteConfig();
            fallback.Sanitize();
            return fallback;
        }
    }

    public void Save(string? path = null)
    {
        Sanitize();
        string configPath = path ?? GetConfigPath();
        string? dir = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = configPath + ".tmp";
        File.WriteAllText(tempPath, JsonConvert.SerializeObject(this, SerializerSettings));
        File.Move(tempPath, configPath, overwrite: true);
    }

    public void Sanitize()
    {
        if (string.IsNullOrWhiteSpace(Language))
            Language = "es-mx.xml";

        if (string.IsNullOrWhiteSpace(DisplayTarget))
            DisplayTarget = DisplayTargetGameWindow;

        PollingRateMs = Math.Clamp(PollingRateMs, 50, 500);
        MaxOverlayFps = Math.Clamp(MaxOverlayFps, 10, 60);
        SettingsPanelScale = Math.Clamp(MathF.Round(SettingsPanelScale <= 0.1f ? 1.0f : SettingsPanelScale, 2), 0.75f, 2.20f);

        DesignModeModifiers &= 0x07u;
        DesignModeAltModifiers &= 0x07u;
        ToggleOverlayModifiers &= 0x07u;

        if (DesignModeVirtualKey == 0 && DesignModeAltVirtualKey == 0)
        {
            DesignModeVirtualKey = DefaultDesignModeVirtualKey;
            DesignModeModifiers = DefaultDesignModeModifiers;
        }

        if (DesignModeAltVirtualKey != 0
            && DesignModeAltVirtualKey == DesignModeVirtualKey
            && DesignModeAltModifiers == DesignModeModifiers)
        {
            DesignModeAltVirtualKey = 0;
            DesignModeAltModifiers = 0;
        }

        MonsterWidget ??= new WidgetPlacement { X = 560f, Y = 24f, Width = WidgetPlacement.DefaultMonsterWidth };
        DamageWidget ??= new WidgetPlacement { X = 24f, Y = 320f, Width = WidgetPlacement.DefaultDamageWidth };
        MonsterOptions ??= new MonsterWidgetOptions();
        DamageOptions ??= new DamageWidgetOptions();
        if (!Enum.IsDefined(DamageOptions.PlatformDisplay))
            DamageOptions.PlatformDisplay = PlatformDisplayMode.Icon;
        (Sync ??= new SyncOptions()).Sanitize();
        (Updates ??= new UpdateOptions()).Sanitize();

        MonsterWidget.Width = MonsterWidget.Width <= 1f
            ? WidgetPlacement.DefaultMonsterWidth
            : Math.Clamp(MathF.Round(MonsterWidget.Width), WidgetPlacement.MinMonsterWidth, WidgetPlacement.MaxMonsterWidth);
        DamageWidget.Width = DamageWidget.Width <= 1f
            ? WidgetPlacement.DefaultDamageWidth
            : Math.Clamp(MathF.Round(DamageWidget.Width), WidgetPlacement.MinDamageWidth, WidgetPlacement.MaxDamageWidth);

        MonsterWidget.Scale = Math.Clamp(MonsterWidget.Scale, 0.5f, 2.5f);
        MonsterWidget.Opacity = Math.Clamp(MonsterWidget.Opacity, 0.2f, 1.0f);
        DamageWidget.Scale = Math.Clamp(DamageWidget.Scale, 0.5f, 2.5f);
        DamageWidget.Opacity = Math.Clamp(DamageWidget.Opacity, 0.2f, 1.0f);

        MonsterOptions.PillColumns = Math.Clamp(MonsterOptions.PillColumns, 2, 4);
        MonsterOptions.HideInactivePartsAfterSeconds = Math.Clamp(MonsterOptions.HideInactivePartsAfterSeconds, 0, 300);
        MonsterOptions.MaxVisibleParts = Math.Clamp(MonsterOptions.MaxVisibleParts, 1, 20);
        MonsterOptions.MaxVisibleAilments = Math.Clamp(MonsterOptions.MaxVisibleAilments, 1, 20);
        MonsterOptions.DisabledAilments ??= new HashSet<string>(StringComparer.Ordinal) { "AILMENT_FLAYER" };
        if (MonsterOptions.ShowFlayerAilment)
            MonsterOptions.DisabledAilments.Remove("AILMENT_FLAYER");
        if (MonsterOptions.ShowZeroPercentAilments && MonsterOptions.AilmentVisibility == AilmentVisibilityMode.StickyOnceTriggered)
            MonsterOptions.AilmentVisibility = AilmentVisibilityMode.AlwaysShow;
    }

    private static bool IsDirectoryWritable(string dirPath)
    {
        try
        {
            string probe = Path.Combine(dirPath, $".write-test-{Environment.ProcessId}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
