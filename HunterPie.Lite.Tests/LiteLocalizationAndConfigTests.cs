using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Overlay;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class LiteLocalizationAndConfigTests
{
    private static string GetLanguagesDir()
    {
        string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Languages");
        if (Directory.Exists(local))
            return local;

        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Localization", "localization"));
    }

    [TestMethod]
    public void Localization_DefaultsToEsMx_AndCascadesToEsEsAndEnUs()
    {
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());

        Assert.IsTrue(repo.IsSpanish);
        Assert.AreEqual("es-mx.xml", repo.CurrentLanguage);

        // Shared part & ailment localized in Spanish (including compact unambiguous left/right leg names)
        string head = repo.LocalizePart("PART_HEAD");
        string lForeleg = repo.LocalizePart("PART_L_FORELEG");
        string rForeleg = repo.LocalizePart("PART_R_FORELEG");
        string para = repo.LocalizeAilment("AILMENT_PARALYSIS");
        Assert.IsFalse(string.IsNullOrWhiteSpace(head));
        Assert.AreNotEqual("PART_HEAD", head);
        Assert.AreEqual("Pata del. Izq.", lForeleg);
        Assert.AreEqual("Pata del. Der.", rForeleg);
        Assert.AreEqual("Parálisis", para);

        // UI labels localized in Spanish
        Assert.AreEqual("Monstruos", repo.UiText("WIDGET_MONSTERS"));
        Assert.AreEqual("Gran Espada", repo.LocalizeWeapon(Weapon.Greatsword));

        // Hot-reload to English
        repo.Reload("en-us.xml");
        Assert.IsFalse(repo.IsSpanish);
        Assert.AreEqual("Monsters", repo.UiText("WIDGET_MONSTERS"));
        Assert.AreEqual("Paralysis", repo.LocalizeAilment("AILMENT_PARALYSIS"));
    }

    [TestMethod]
    public void LiteConfig_SanitizesInvalidValues_AndRoundTripsJson()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"hunterpie-lite-test-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = new LiteConfig
            {
                Language = "",
                PollingRateMs = 5,
                MaxOverlayFps = 999,
                MonsterWidget = new WidgetPlacement { X = 120, Y = 40, Scale = 10f, Opacity = 0.01f }
            };

            cfg.Save(tempFile);
            LiteConfig reloaded = LiteConfig.Load(tempFile);

            Assert.AreEqual("es-mx.xml", reloaded.Language);
            Assert.AreEqual(50, reloaded.PollingRateMs);
            Assert.AreEqual(60, reloaded.MaxOverlayFps);
            Assert.AreEqual(2.5f, reloaded.MonsterWidget.Scale);
            Assert.AreEqual(0.2f, reloaded.MonsterWidget.Opacity);
            Assert.AreEqual(MonsterTargetFilter.MarkedAndQuest, reloaded.MonsterOptions.TargetFilter);
            Assert.IsFalse(reloaded.HideWhenGameUiOpen);
            Assert.IsFalse(reloaded.MonsterOptions.ShowZeroPercentAilments);
            Assert.IsFalse(reloaded.MonsterOptions.ShowFlayerAilment);
            Assert.IsFalse(reloaded.MonsterOptions.IsAilmentEnabled("AILMENT_FLAYER_PL1"));
            Assert.IsTrue(reloaded.MonsterOptions.IsAilmentEnabled("AILMENT_OFFSET"));
            Assert.IsTrue(reloaded.MonsterOptions.IsAilmentEnabled("AILMENT_POWERCLASH"));
            Assert.AreEqual(AilmentVisibilityMode.StickyOnceTriggered, reloaded.MonsterOptions.AilmentVisibility);
            Assert.AreEqual(AilmentDisplayStyle.Smart, reloaded.MonsterOptions.AilmentStyle);
            Assert.IsTrue(reloaded.MonsterOptions.ShowWeaknesses);
            Assert.IsTrue(reloaded.MonsterOptions.ShowAilmentIcons);
            Assert.IsTrue(reloaded.MonsterOptions.EnableAlmostReadyPulse);
            Assert.IsTrue(reloaded.DamageOptions.ShowWeaponIcon);
            Assert.AreEqual(14, reloaded.MonsterOptions.MaxVisibleAilments);
            Assert.AreEqual(DpsTimerMode.FirstHitToDeath, reloaded.DamageOptions.TimerMode);
            Assert.AreEqual(LiteConfig.DisplayTargetGameWindow, reloaded.DisplayTarget);
            Assert.AreEqual(WidgetPlacement.DefaultMonsterWidth, reloaded.MonsterWidget.Width);
            Assert.AreEqual(WidgetPlacement.DefaultDamageWidth, reloaded.DamageWidget.Width);
            Assert.AreEqual(2, reloaded.MonsterOptions.PillColumns);

            reloaded.MonsterOptions.SetAilmentEnabled("AILMENT_POISON", false);
            reloaded.MonsterOptions.SetAilmentEnabled("AILMENT_FLAYER", true);
            reloaded.MonsterOptions.PillColumns = 4;
            reloaded.MonsterWidget.Width = 640f;
            reloaded.DamageWidget.Width = 480f;
            reloaded.DisplayTarget = LiteConfig.DisplayTargetAllMonitors;
            reloaded.Save(tempFile);
            LiteConfig reloaded2 = LiteConfig.Load(tempFile);
            Assert.IsFalse(reloaded2.MonsterOptions.IsAilmentEnabled("AILMENT_POISON"));
            Assert.IsTrue(reloaded2.MonsterOptions.IsAilmentEnabled("AILMENT_FLAYER_PL2"));
            Assert.AreEqual(4, reloaded2.MonsterOptions.PillColumns);
            Assert.AreEqual(640f, reloaded2.MonsterWidget.Width);
            Assert.AreEqual(480f, reloaded2.DamageWidget.Width);
            Assert.AreEqual(LiteConfig.DisplayTargetAllMonitors, reloaded2.DisplayTarget);

            // Clamping bounds on extreme width & pill columns
            reloaded2.MonsterOptions.PillColumns = 99;
            reloaded2.MonsterWidget.Width = 9999f;
            reloaded2.DamageWidget.Width = 50f;
            reloaded2.Sanitize();
            Assert.AreEqual(4, reloaded2.MonsterOptions.PillColumns);
            Assert.AreEqual(WidgetPlacement.MaxMonsterWidth, reloaded2.MonsterWidget.Width);
            Assert.AreEqual(WidgetPlacement.MinDamageWidth, reloaded2.DamageWidget.Width);

            // SettingsPanelScale, ShowDecimals, ShowMonsterIcon, and Parts/Ailments visibility options round-trip
            reloaded2.SettingsPanelScale = 5.0f;
            reloaded2.ShowDecimals = false;
            reloaded2.MonsterOptions.ShowMonsterIcon = false;
            reloaded2.MonsterOptions.AilmentVisibility = AilmentVisibilityMode.OnlyWhenActive;
            reloaded2.MonsterOptions.AutoHideInactiveAilments = true;
            reloaded2.MonsterOptions.AutoHideInactiveParts = true;
            reloaded2.MonsterOptions.BreakableVisibility = BreakableVisibilityMode.BelowHalf;
            reloaded2.MonsterOptions.BreakableStyle = BreakableDisplayStyle.FullBar;
            reloaded2.MonsterOptions.SeverableVisibility = SeverableVisibilityMode.BelowOneThird;
            reloaded2.MonsterOptions.SeverableStyle = SeverableDisplayStyle.PillPercentage;
            reloaded2.MonsterOptions.HideBrokenParts = false;
            reloaded2.MonsterOptions.ShowCaptureBadge = true;
            reloaded2.MonsterOptions.ShowCaptureThreshold = false;
            reloaded2.DamageOptions.OpenWorldResetMode = OpenWorldDamageResetMode.ResetImmediatelyOnKill;
            reloaded2.Save(tempFile);
            LiteConfig reloaded3 = LiteConfig.Load(tempFile);
            Assert.AreEqual(2.20f, reloaded3.SettingsPanelScale, 0.001f);
            Assert.IsFalse(reloaded3.ShowDecimals);
            Assert.IsFalse(reloaded3.MonsterOptions.ShowMonsterIcon);
            Assert.AreEqual(AilmentVisibilityMode.OnlyWhenActive, reloaded3.MonsterOptions.AilmentVisibility);
            Assert.IsTrue(reloaded3.MonsterOptions.AutoHideInactiveAilments);
            Assert.IsTrue(reloaded3.MonsterOptions.AutoHideInactiveParts);
            Assert.AreEqual(BreakableVisibilityMode.BelowHalf, reloaded3.MonsterOptions.BreakableVisibility);
            Assert.AreEqual(BreakableDisplayStyle.FullBar, reloaded3.MonsterOptions.BreakableStyle);
            Assert.AreEqual(SeverableVisibilityMode.BelowOneThird, reloaded3.MonsterOptions.SeverableVisibility);
            Assert.AreEqual(SeverableDisplayStyle.PillPercentage, reloaded3.MonsterOptions.SeverableStyle);
            Assert.IsFalse(reloaded3.MonsterOptions.HideBrokenParts);
            Assert.IsTrue(reloaded3.MonsterOptions.ShowCaptureBadge);
            Assert.IsFalse(reloaded3.MonsterOptions.ShowCaptureThreshold);
            Assert.AreEqual(OpenWorldDamageResetMode.ResetImmediatelyOnKill, reloaded3.DamageOptions.OpenWorldResetMode);

            // SyncOptions defaults, sanitization, and JSON round-trip
            Assert.AreEqual(SyncMode.Off, reloaded3.Sync.Mode);
            Assert.AreEqual(SyncTransportKind.Relay, reloaded3.Sync.Transport);
            Assert.AreEqual(SyncOptions.DefaultDirectPort, reloaded3.Sync.DirectPort);
            Assert.IsTrue(reloaded3.Sync.AutoClaimHost);
            Assert.IsTrue(reloaded3.Sync.ReceiveMonsters);
            Assert.IsTrue(reloaded3.Sync.ReceiveDamage);
            Assert.IsTrue(reloaded3.Sync.ReceiveDeaths);
            Assert.IsTrue(reloaded3.Sync.ShowSyncBadge);

            reloaded3.Sync.Mode = SyncMode.Auto;
            reloaded3.Sync.Transport = SyncTransportKind.DirectLan;
            reloaded3.Sync.RelayUrl = "  wss://relay.example.com/ws  ";
            reloaded3.Sync.RoomCode = "  MHW-7K4P  ";
            reloaded3.Sync.DirectHostAddress = "   ";
            reloaded3.Sync.DirectPort = 99999;
            reloaded3.Sync.ReceiveDamage = false;
            reloaded3.Save(tempFile);
            LiteConfig reloaded4 = LiteConfig.Load(tempFile);
            Assert.AreEqual(SyncMode.Auto, reloaded4.Sync.Mode);
            Assert.AreEqual(SyncTransportKind.DirectLan, reloaded4.Sync.Transport);
            Assert.AreEqual("wss://relay.example.com/ws", reloaded4.Sync.RelayUrl);
            Assert.AreEqual("MHW-7K4P", reloaded4.Sync.RoomCode);
            Assert.AreEqual("127.0.0.1", reloaded4.Sync.DirectHostAddress);
            Assert.AreEqual(65535, reloaded4.Sync.DirectPort);
            Assert.IsFalse(reloaded4.Sync.ReceiveDamage);

            // Hotkey defaults, sanitization, and JSON round-trip
            Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_SCROLL, reloaded4.DesignModeVirtualKey);
            Assert.AreEqual(0u, reloaded4.DesignModeModifiers);
            Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_D, reloaded4.DesignModeAltVirtualKey);
            Assert.AreEqual(HunterPie.Lite.Native.Win32.MOD_CONTROL | HunterPie.Lite.Native.Win32.MOD_ALT, reloaded4.DesignModeAltModifiers);
            Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_F9, reloaded4.ToggleOverlayVirtualKey);
            Assert.AreEqual(0u, reloaded4.ToggleOverlayModifiers);

            // Mask invalid modifier bits first (while DesignModeVirtualKey is still non-zero)
            reloaded4.DesignModeModifiers = 0xFF;
            reloaded4.ToggleOverlayModifiers = 0xFE;
            reloaded4.Sanitize();
            Assert.AreEqual(0x07u, reloaded4.DesignModeModifiers);
            Assert.AreEqual(0x06u, reloaded4.ToggleOverlayModifiers);

            // Prevent both Design keys from being disabled
            reloaded4.DesignModeVirtualKey = 0;
            reloaded4.DesignModeAltVirtualKey = 0;
            reloaded4.Sanitize();
            Assert.AreEqual(LiteConfig.DefaultDesignModeVirtualKey, reloaded4.DesignModeVirtualKey);
            Assert.AreEqual(LiteConfig.DefaultDesignModeModifiers, reloaded4.DesignModeModifiers);

            // Deduplicate identical Alt key against Primary
            reloaded4.DesignModeVirtualKey = HunterPie.Lite.Native.Win32.VK_F8;
            reloaded4.DesignModeModifiers = 0;
            reloaded4.DesignModeAltVirtualKey = HunterPie.Lite.Native.Win32.VK_F8;
            reloaded4.DesignModeAltModifiers = 0;
            reloaded4.Sanitize();
            Assert.AreEqual(0u, reloaded4.DesignModeAltVirtualKey);
            reloaded4.Save(tempFile);
            LiteConfig reloaded5 = LiteConfig.Load(tempFile);
            Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_F8, reloaded5.DesignModeVirtualKey);
            Assert.AreEqual(0u, reloaded5.DesignModeAltVirtualKey);

            // Verify MHWildsMonsterTargetKeyManager open-world completion exclusion & quest target overlap
            var keyMgr = new HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy.MHWildsMonsterTargetKeyManager();
            keyMgr.AddMonster(101);
            keyMgr.AddMonster(202);
            Assert.IsTrue(keyMgr.IsActiveOpenWorldMonster(101));
            Assert.IsTrue(keyMgr.IsActiveOpenWorldMonster(202));
            keyMgr.MarkCompletedOpenWorldMonster(101);
            Assert.IsFalse(keyMgr.IsActiveOpenWorldMonster(101));
            Assert.IsTrue(keyMgr.IsActiveOpenWorldMonster(202));
            keyMgr.ClearCompletedOpenWorldMonsters();
            Assert.IsTrue(keyMgr.IsActiveOpenWorldMonster(101));
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [TestMethod]
    public void WidgetLayoutManager_ClampsToAnyResolution_AndHandlesDragScaleOpacity()
    {
        var cfg = new LiteConfig
        {
            MonsterWidget = new WidgetPlacement { X = 3500f, Y = 1900f, Scale = 1.0f, Opacity = 0.9f },
            DamageWidget = new WidgetPlacement { X = 50f, Y = 200f, Scale = 1.0f, Opacity = 0.9f }
        };

        var layout = new WidgetLayoutManager(cfg);

        // Clamped to a 1280x720 viewport even if config came from a 4K screen
        (float mx, float my) = layout.ComputeClampedOrigin(WidgetKind.Monsters, 340f, 120f, 1280f, 720f);
        Assert.AreEqual(1280f - 340f, mx);
        Assert.AreEqual(720f - 120f, my);

        (float dx, float dy) = layout.ComputeClampedOrigin(WidgetKind.Damage, 310f, 150f, 1280f, 720f);
        Assert.AreEqual(50f, dx);
        Assert.AreEqual(200f, dy);

        // Hit-test & drag Damage widget
        Assert.AreEqual(WidgetKind.Damage, layout.HitTest(100f, 250f));
        Assert.IsTrue(layout.OnPointerDown(100f, 250f));
        Assert.IsTrue(layout.OnPointerMove(250f, 350f, 1280f, 720f));
        Assert.IsTrue(layout.OnPointerUp());
        Assert.AreEqual(200f, cfg.DamageWidget.X);
        Assert.AreEqual(300f, cfg.DamageWidget.Y);

        // Recompute bounds and test wheel scale + Ctrl+wheel opacity
        layout.ComputeClampedOrigin(WidgetKind.Damage, 310f, 150f, 1280f, 720f);
        Assert.IsTrue(layout.OnMouseWheel(220f, 320f, +120, isCtrlPressed: false));
        Assert.AreEqual(1.05f, cfg.DamageWidget.Scale);

        Assert.IsTrue(layout.OnMouseWheel(220f, 320f, -120, isCtrlPressed: true));
        Assert.AreEqual(0.85f, cfg.DamageWidget.Opacity);

        // Keyboard / button alternatives (AdjustScale, AdjustOpacity, AdjustWidth, Nudge)
        layout.AdjustScale(WidgetKind.Monsters, +0.10f);
        Assert.AreEqual(1.10f, cfg.MonsterWidget.Scale, 0.001f);
        layout.AdjustOpacity(WidgetKind.Monsters, -0.15f);
        Assert.AreEqual(0.75f, cfg.MonsterWidget.Opacity, 0.001f);
        layout.AdjustWidth(WidgetKind.Monsters, +80f);
        Assert.AreEqual(WidgetPlacement.DefaultMonsterWidth + 80f, cfg.MonsterWidget.Width, 0.01f);
        Assert.IsTrue(layout.Nudge(WidgetKind.Damage, +10f, -5f, 1280f, 720f));
        Assert.AreEqual(210f, cfg.DamageWidget.X, 0.01f);
        Assert.AreEqual(295f, cfg.DamageWidget.Y, 0.01f);

        // Horizontal edge stretching via right & left resize handles
        cfg.DamageWidget.Scale = 1.0f;
        cfg.DamageWidget.Width = 336f;
        cfg.DamageWidget.X = 200f;
        cfg.DamageWidget.Y = 100f;
        layout.ComputeClampedOrigin(WidgetKind.Damage, 336f, 150f, 1280f, 720f, 1);

        // Grab right edge (x = 200 + 336 = 536) and stretch +100px right
        Assert.AreEqual((WidgetKind.Damage, WidgetDragMode.ResizeRight), layout.HitTestWithMode(536f, 160f));
        Assert.IsTrue(layout.OnPointerDown(536f, 160f));
        Assert.IsTrue(layout.OnPointerMove(636f, 160f, 1280f, 720f));
        Assert.IsTrue(layout.OnPointerUp());
        Assert.AreEqual(436f, cfg.DamageWidget.Width, 0.5f);
        Assert.AreEqual(200f, cfg.DamageWidget.X, 0.5f);

        // Recompute bounds and grab left edge (x = 200) and stretch -60px left -> width +60, X shifts -60
        layout.ComputeClampedOrigin(WidgetKind.Damage, 436f, 150f, 1280f, 720f, 1);
        Assert.AreEqual((WidgetKind.Damage, WidgetDragMode.ResizeLeft), layout.HitTestWithMode(200f, 160f));
        Assert.IsTrue(layout.OnPointerDown(200f, 160f));
        Assert.IsTrue(layout.OnPointerMove(140f, 160f, 1280f, 720f));
        Assert.IsTrue(layout.OnPointerUp());
        Assert.AreEqual(496f, cfg.DamageWidget.Width, 0.5f);
        Assert.AreEqual(140f, cfg.DamageWidget.X, 0.5f);
    }

    [TestMethod]
    public void MonsterWidget_PillColumnsAndWidthAffectLayout_AndTooltipsAreLocalized()
    {
        var cfg = new LiteConfig();
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());

        // 2 columns vs 3 columns vs 4 columns on preview monster (6 active ailments + 3 breakable parts)
        cfg.MonsterOptions.PillColumns = 2;
        cfg.MonsterWidget.Width = 356f;
        (float w2, float h2) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([], cfg.MonsterOptions, cfg.MonsterWidget, designMode: true);

        cfg.MonsterOptions.PillColumns = 3;
        cfg.MonsterWidget.Width = 480f;
        (float w3, float h3) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([], cfg.MonsterOptions, cfg.MonsterWidget, designMode: true);

        cfg.MonsterOptions.PillColumns = 4;
        cfg.MonsterWidget.Width = 620f;
        (float w4, float h4) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([], cfg.MonsterOptions, cfg.MonsterWidget, designMode: true);

        Assert.AreEqual(356f, w2, 0.1f);
        Assert.AreEqual(480f, w3, 0.1f);
        Assert.AreEqual(620f, w4, 0.1f);
        Assert.IsTrue(h3 < h2, "3 columns should take fewer rows than 2 columns for 6 ailments + 3 breakables.");
        Assert.IsTrue(h4 <= h3, "4 columns should take same or fewer rows than 3 columns.");

        // Verify Spanish & English tooltips for DPS modes, monitor, width, and columns resolve cleanly
        string[] tipKeys = ["TIP_DPS_FIRST_HIT_B", "TIP_DPS_ACTIVE_B", "TIP_MONITOR_B", "TIP_PILL_COLS_B", "TIP_WIDTH_B"];
        foreach (string key in tipKeys)
        {
            string es = repo.UiText(key);
            Assert.AreNotEqual(key, es);
            Assert.IsTrue(es.Length > 30);
        }

        repo.Reload("en-us.xml");
        foreach (string key in tipKeys)
        {
            string en = repo.UiText(key);
            Assert.AreNotEqual(key, en);
            Assert.IsTrue(en.Length > 30);
        }
    }

    [TestMethod]
    public void DesignSettingsPanel_DragsAndClosesCleanlyWithinViewport()
    {
        var cfg = new LiteConfig();
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var panel = new HunterPie.Lite.Overlay.Widgets.DesignSettingsPanel(cfg, repo);

        Assert.IsTrue(panel.IsOpen);

        // Start dragging panel by its header bar on a 1920x1080 viewport (default x = 1920 - PanelWidth - 24 = 1512, y = 54)
        float expectedDefaultX = 1920f - HunterPie.Lite.Overlay.Widgets.DesignSettingsPanel.PanelWidth - 24f;
        Assert.IsTrue(panel.OnPointerDown(expectedDefaultX + 60f, 65f, 1920f, 1080f));
        Assert.IsTrue(panel.IsDragging);
        Assert.IsTrue(panel.OnPointerMove(expectedDefaultX - 340f, 165f, 1920f, 1080f));
        Assert.IsTrue(panel.OnPointerUp());
        Assert.IsFalse(panel.IsDragging);
        Assert.AreEqual(expectedDefaultX - 400f, panel.Bounds.X, 1f);
        Assert.AreEqual(154f, panel.Bounds.Y, 1f);

        // Verify all 14 weapons, 5 elements, and core statuses resolve to valid icon keys in VectorIconAtlas
        foreach (Weapon w in new[] { Weapon.Greatsword, Weapon.SwordAndShield, Weapon.DualBlades, Weapon.Longsword, Weapon.Hammer, Weapon.HuntingHorn, Weapon.Lance, Weapon.GunLance, Weapon.SwitchAxe, Weapon.ChargeBlade, Weapon.InsectGlaive, Weapon.Bow, Weapon.HeavyBowgun, Weapon.LightBowgun })
            Assert.IsNotNull(VectorIconAtlas.GetWeaponIconId(w));

        foreach (Element el in new[] { Element.Fire, Element.Water, Element.Ice, Element.Thunder, Element.Dragon })
            Assert.IsNotNull(VectorIconAtlas.GetElementIconId(el));

        foreach (string ail in new[] { "AILMENT_OFFSET", "AILMENT_POWERCLASH", "AILMENT_MOUNT", "AILMENT_FLASH", "AILMENT_PARALYSIS", "AILMENT_SLEEP", "AILMENT_STUN", "AILMENT_POISON", "AILMENT_BLAST", "AILMENT_EXHAUST", "AILMENT_TRANQUILIZE", "AILMENT_SHOCKTRAP", "AILMENT_CONVERT_ELEMENT", "AILMENT_FLAYER_PL1" })
            Assert.IsNotNull(VectorIconAtlas.GetAilmentIconId(ail));

        // Click close button (x + PanelWidth - 15, y + 15) -> panel closes
        Assert.IsTrue(panel.OnPointerDown(panel.Bounds.Right - 15f, panel.Bounds.Top + 15f, 1920f, 1080f));
        Assert.IsFalse(panel.IsOpen);
    }

    [TestMethod]
    public void DesignSettingsPanel_ScalesWithMouseWheel_AndPartsAndArkveldEasterEggWork()
    {
        var cfg = new LiteConfig();
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var panel = new HunterPie.Lite.Overlay.Widgets.DesignSettingsPanel(cfg, repo);

        // Scale panel via mouse wheel over its bounds
        float centerX = 1920f - (HunterPie.Lite.Overlay.Widgets.DesignSettingsPanel.PanelWidth * 0.5f) - 24f;
        Assert.IsTrue(panel.OnMouseWheel(centerX, 120f, +120, 1920f, 1080f));
        Assert.AreEqual(1.05f, cfg.SettingsPanelScale, 0.001f);
        Assert.AreEqual(HunterPie.Lite.Overlay.Widgets.DesignSettingsPanel.PanelWidth * 1.05f, panel.Bounds.Width, 0.5f);

        // Scale up to 1.5x and verify scaled close-button hit-testing still works cleanly
        panel.AdjustScale(+0.45f, 1920f, 1080f);
        Assert.AreEqual(1.50f, cfg.SettingsPanelScale, 0.001f);
        Assert.IsTrue(panel.OnPointerDown(panel.Bounds.Right - 18f, panel.Bounds.Top + 18f, 1920f, 1080f));
        Assert.IsFalse(panel.IsOpen);

        // Parts visibility & style affect MonsterWidget preview height
        cfg.MonsterOptions.ShowAilments = false;
        cfg.MonsterOptions.BreakableVisibility = BreakableVisibilityMode.BelowOneThird;
        cfg.MonsterOptions.BreakableStyle = BreakableDisplayStyle.PillPercentage;
        cfg.MonsterOptions.HideBrokenParts = true;
        (_, float hCompact) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([], cfg.MonsterOptions, cfg.MonsterWidget, designMode: true);

        cfg.MonsterOptions.BreakableVisibility = BreakableVisibilityMode.AlwaysShow;
        cfg.MonsterOptions.BreakableStyle = BreakableDisplayStyle.FullBar;
        cfg.MonsterOptions.HideBrokenParts = false;
        (_, float hFullBars) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([], cfg.MonsterOptions, cfg.MonsterWidget, designMode: true);
        Assert.IsTrue(hFullBars > hCompact, "AlwaysShow + FullBar + showing broken parts should increase monster card height.");

        // Easter Egg lifecycle: cannot be spammed while active, re-triggers cleanly once finished/dismissed
        var egg = new HunterPie.Lite.Overlay.Widgets.ArkveldEasterEgg();
        Assert.AreEqual("Enriqu32001", HunterPie.Lite.Overlay.Widgets.ArkveldEasterEgg.CreatorName);
        Assert.IsFalse(egg.IsActive);
        Assert.IsTrue(egg.Trigger());
        Assert.IsTrue(egg.IsActive);
        Assert.IsFalse(egg.Trigger(), "Easter Egg must not allow re-triggering/spamming while already playing.");
        egg.Dismiss();
        Assert.IsFalse(egg.IsActive);
        Assert.IsTrue(egg.Trigger(), "Easter Egg should trigger again once finished.");
        egg.Dismiss();

        // Zero-jump Design Mode invariant: widget body size & clamped origin are identical in Normal vs Design Mode!
        var sampleMonster = new HunterPie.Lite.Backend.MonsterSnapshot(
            Id: 27, Name: "Arkveld", Health: 15000f, MaxHealth: 25000f, CaptureThreshold: 0.2f,
            IsEnraged: true, EnrageTimer: 12f, EnrageMaxTimer: 60f, Crown: Crown.Gold,
            IsTargeted: true, IsQuestTarget: true, Parts: [], Ailments: [], Weaknesses: [Element.Dragon]);
        (float mwNorm, float mhNorm) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([sampleMonster], cfg.MonsterOptions, cfg.MonsterWidget, designMode: false);
        (float mwDes, float mhDes) = HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.Measure([sampleMonster], cfg.MonsterOptions, cfg.MonsterWidget, designMode: true);
        Assert.AreEqual(mwNorm, mwDes, 0.01f);
        Assert.AreEqual(mhNorm, mhDes, 0.01f);

        var layout = new WidgetLayoutManager(cfg);
        cfg.MonsterWidget.X = 500f;
        cfg.MonsterWidget.Y = 120f;
        (float oxNorm, float oyNorm) = layout.ComputeClampedOrigin(WidgetKind.Monsters, mwNorm, mhNorm, 1920f, 1080f, 1, 0f, 0f);
        (float oxDes, float oyDes) = layout.ComputeClampedOrigin(WidgetKind.Monsters, mwDes, mhDes, 1920f, 1080f, 1, HunterPie.Lite.Overlay.Widgets.MonsterWidgetRenderer.DesignHeaderHeight, 0f);
        Assert.AreEqual(oxNorm, oxDes, 0.01f);
        Assert.AreEqual(oyNorm, oyDes, 0.01f);
        // Clicking floating header above body (Y = 120 - 12 = 108) still hits Monsters for dragging
        Assert.AreEqual((WidgetKind.Monsters, WidgetDragMode.Move), layout.HitTestWithMode(560f, 108f));
    }

    [TestMethod]
    public void Hotkeys_FormatValidateAndCaptureInSettingsPanel()
    {
        // FormatHotkey checks
        Assert.AreEqual("ScrollLock", HunterPie.Lite.Native.Win32.FormatHotkey(HunterPie.Lite.Native.Win32.VK_SCROLL, 0));
        Assert.AreEqual("Ctrl+Alt+D", HunterPie.Lite.Native.Win32.FormatHotkey(HunterPie.Lite.Native.Win32.VK_D, HunterPie.Lite.Native.Win32.MOD_CONTROL | HunterPie.Lite.Native.Win32.MOD_ALT));
        Assert.AreEqual("F8", HunterPie.Lite.Native.Win32.FormatHotkey(HunterPie.Lite.Native.Win32.VK_F8, 0));
        Assert.AreEqual("Insert", HunterPie.Lite.Native.Win32.FormatHotkey(HunterPie.Lite.Native.Win32.VK_INSERT, 0));
        Assert.AreEqual("Ctrl+Shift+M", HunterPie.Lite.Native.Win32.FormatHotkey('M', HunterPie.Lite.Native.Win32.MOD_CONTROL | HunterPie.Lite.Native.Win32.MOD_SHIFT));
        Assert.AreEqual("Num 0", HunterPie.Lite.Native.Win32.FormatHotkey(HunterPie.Lite.Native.Win32.VK_NUMPAD0, 0));

        // IsAllowedHotkey checks
        Assert.IsTrue(HunterPie.Lite.Native.Win32.IsAllowedHotkey(HunterPie.Lite.Native.Win32.VK_F8, 0));
        Assert.IsTrue(HunterPie.Lite.Native.Win32.IsAllowedHotkey(HunterPie.Lite.Native.Win32.VK_SCROLL, 0));
        Assert.IsTrue(HunterPie.Lite.Native.Win32.IsAllowedHotkey(HunterPie.Lite.Native.Win32.VK_INSERT, 0));
        Assert.IsTrue(HunterPie.Lite.Native.Win32.IsAllowedHotkey(HunterPie.Lite.Native.Win32.VK_PAUSE, 0));
        Assert.IsTrue(HunterPie.Lite.Native.Win32.IsAllowedHotkey(HunterPie.Lite.Native.Win32.VK_D, HunterPie.Lite.Native.Win32.MOD_CONTROL | HunterPie.Lite.Native.Win32.MOD_ALT));
        Assert.IsTrue(HunterPie.Lite.Native.Win32.IsAllowedHotkey('M', HunterPie.Lite.Native.Win32.MOD_CONTROL | HunterPie.Lite.Native.Win32.MOD_SHIFT));
        Assert.IsFalse(HunterPie.Lite.Native.Win32.IsAllowedHotkey('W', 0));
        Assert.IsFalse(HunterPie.Lite.Native.Win32.IsAllowedHotkey(0x20, 0)); // Space
        Assert.IsFalse(HunterPie.Lite.Native.Win32.IsAllowedHotkey('W', HunterPie.Lite.Native.Win32.MOD_SHIFT));
        Assert.IsFalse(HunterPie.Lite.Native.Win32.IsAllowedHotkey((uint)HunterPie.Lite.Native.Win32.VK_CONTROL, HunterPie.Lite.Native.Win32.MOD_CONTROL));
        Assert.IsFalse(HunterPie.Lite.Native.Win32.IsAllowedHotkey(HunterPie.Lite.Native.Win32.VK_ESCAPE, 0));

        // DesignSettingsPanel capture lifecycle
        var cfg = new LiteConfig();
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var panel = new HunterPie.Lite.Overlay.Widgets.DesignSettingsPanel(cfg, repo);

        bool allowReload = true;
        int reloadCalls = 0;
        int suspendTrue = 0;
        int suspendFalse = 0;
        panel.ConfigureHotkeys(
            reloadHotkeys: () => { reloadCalls++; return allowReload; },
            setCaptureSuspended: suspended => { if (suspended) suspendTrue++; else suspendFalse++; });

        // Valid rebind to F8
        panel.BeginHotkeyCapture(HunterPie.Lite.Overlay.Widgets.HotkeySlot.DesignPrimary);
        Assert.IsTrue(panel.IsCapturingHotkey);
        Assert.AreEqual(1, suspendTrue);
        Assert.IsTrue(panel.HandleCapturedKey(HunterPie.Lite.Native.Win32.VK_F8, 0));
        Assert.IsFalse(panel.IsCapturingHotkey);
        Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_F8, cfg.DesignModeVirtualKey);
        Assert.IsNull(panel.HotkeyFeedbackKey);
        Assert.AreEqual(1, reloadCalls);

        // Reject bare 'W' with feedback
        panel.BeginHotkeyCapture(HunterPie.Lite.Overlay.Widgets.HotkeySlot.DesignPrimary);
        Assert.IsTrue(panel.HandleCapturedKey('W', 0));
        Assert.IsFalse(panel.IsCapturingHotkey);
        Assert.AreEqual("SETTINGS_HK_INVALID", panel.HotkeyFeedbackKey);
        Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_F8, cfg.DesignModeVirtualKey);

        // Reject conflict with ToggleOverlay (F9)
        panel.BeginHotkeyCapture(HunterPie.Lite.Overlay.Widgets.HotkeySlot.DesignPrimary);
        Assert.IsTrue(panel.HandleCapturedKey(HunterPie.Lite.Native.Win32.VK_F9, 0));
        Assert.IsFalse(panel.IsCapturingHotkey);
        Assert.AreEqual("SETTINGS_HK_CONFLICT", panel.HotkeyFeedbackKey);
        Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_F8, cfg.DesignModeVirtualKey);

        // Rollback when OS rejects hotkey (already in use)
        allowReload = false;
        panel.BeginHotkeyCapture(HunterPie.Lite.Overlay.Widgets.HotkeySlot.DesignPrimary);
        Assert.IsTrue(panel.HandleCapturedKey(HunterPie.Lite.Native.Win32.VK_INSERT, 0));
        Assert.AreEqual("SETTINGS_HK_IN_USE", panel.HotkeyFeedbackKey);
        Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_F8, cfg.DesignModeVirtualKey, "Must roll back on RegisterHotKey failure.");

        // Esc cancels capture cleanly without changing config
        allowReload = true;
        panel.BeginHotkeyCapture(HunterPie.Lite.Overlay.Widgets.HotkeySlot.DesignAlt);
        Assert.IsTrue(panel.HandleCapturedKey(HunterPie.Lite.Native.Win32.VK_ESCAPE, 0));
        Assert.IsFalse(panel.IsCapturingHotkey);
        Assert.AreEqual(HunterPie.Lite.Native.Win32.VK_D, cfg.DesignModeAltVirtualKey);
        Assert.IsTrue(suspendFalse >= 3);
    }
}
