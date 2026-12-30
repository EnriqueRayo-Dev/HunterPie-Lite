using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Native;
using HunterPie.Lite.Overlay;
using HunterPie.Lite.Overlay.Widgets;
using HunterPie.Lite.Sync;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class SyncUiAndDemoTests
{
    private static string GetLanguagesDir()
    {
        string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Languages");
        if (Directory.Exists(local))
            return local;

        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Localization", "localization"));
    }

    [TestMethod]
    public void DesignSettingsPanel_SyncTab_EditsTextFieldsAndValidatesInput()
    {
        string defaultCfgPath = LiteConfig.GetConfigPath();
        bool existedBefore = File.Exists(defaultCfgPath);
        string? backupJson = existedBefore ? File.ReadAllText(defaultCfgPath) : null;
        try
        {
            var cfg = new LiteConfig();
            var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
            var panel = new DesignSettingsPanel(cfg, repo);

            string? fakeClipboard = "wss://my-relay.workers.dev/ws\r\n";
            int applyCount = 0;
            panel.ConfigureSync(
                getStatus: () => SyncStatusSnapshot.Off,
                applyConfig: () => applyCount++,
                claimHost: static () => { },
                releaseHost: static () => { },
                disconnect: static () => { },
                getClipboard: () => fakeClipboard,
                setClipboard: text => { fakeClipboard = text; return true; });

            // RelayUrl: type chars, Backspace, Ctrl+V paste (strips CRLF), commit on Enter
            panel.BeginTextEdit(SyncTextField.RelayUrl);
            Assert.IsTrue(panel.IsEditingText);
            Assert.IsTrue(panel.HandleChar('w'));
            Assert.IsTrue(panel.HandleChar('s'));
            Assert.IsTrue(panel.HandleChar(' ')); // whitespace rejected in URL
            Assert.AreEqual("ws", panel.ActiveEditBuffer);
            Assert.IsTrue(panel.HandleTextKeyDown(Win32.VK_BACK, ctrl: false));
            Assert.AreEqual("w", panel.ActiveEditBuffer);
            Assert.IsTrue(panel.HandleTextKeyDown(Win32.VK_V, ctrl: true));
            Assert.AreEqual("wss://my-relay.workers.dev/ws", panel.ActiveEditBuffer);
            Assert.IsTrue(panel.HandleTextKeyDown(Win32.VK_RETURN, ctrl: false));
            Assert.IsFalse(panel.IsEditingText);
            Assert.AreEqual("wss://my-relay.workers.dev/ws", cfg.Sync.RelayUrl);
            Assert.AreEqual(1, applyCount);

            // DirectPort: rejects non-digits, commits valid digits & clamps
            panel.BeginTextEdit(SyncTextField.DirectPort);
            while (panel.ActiveEditBuffer.Length > 0)
                panel.HandleTextKeyDown(Win32.VK_BACK, ctrl: false);
            panel.HandleChar('a');
            panel.HandleChar('9');
            panel.HandleChar('9');
            panel.HandleChar('9');
            panel.HandleChar('9');
            panel.HandleChar('9');
            Assert.AreEqual("99999", panel.ActiveEditBuffer);
            panel.CommitActiveTextField();
            Assert.AreEqual(65535, cfg.Sync.DirectPort);

            // RoomCode: Esc discards edits without mutating config
            cfg.Sync.RoomCode = "MHW-KEEP";
            panel.BeginTextEdit(SyncTextField.RoomCode);
            panel.HandleChar('X');
            Assert.AreEqual("MHW-KEEPX", panel.ActiveEditBuffer);
            Assert.IsTrue(panel.HandleTextKeyDown(Win32.VK_ESCAPE, ctrl: false));
            Assert.IsFalse(panel.IsEditingText);
            Assert.AreEqual("MHW-KEEP", cfg.Sync.RoomCode);
        }
        finally
        {
            if (existedBefore && backupJson is not null)
                File.WriteAllText(defaultCfgPath, backupJson);
            else if (File.Exists(defaultCfgPath))
                File.Delete(defaultCfgPath);
        }
    }

    [TestMethod]
    public void DemoDataGenerator_RawSnapshot_ProjectsInEsAndEn_AndComputesAutoRoom()
    {
        var esRepo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var enRepo = new LiteLocalizationRepository("en-us.xml", GetLanguagesDir());
        var demo = new DemoDataGenerator(esRepo);

        RawHuntSnapshot raw = demo.BuildRawSnapshot(out LocalClientContext localCtx);
        Assert.AreEqual(BackendConnectionState.Demo, localCtx.ConnectionState);
        Assert.AreEqual(1, raw.Monsters.Count);
        Assert.AreEqual(4, raw.Party.Members.Count);

        AutoRoomIdentity? autoRoom = AutoRoomKeyCalculator.TryCompute(raw, localCtx);
        Assert.IsNotNull(autoRoom);
        StringAssert.StartsWith(autoRoom.Value.RoomId, "auto:");
        Assert.IsTrue(autoRoom.Value.IsLocalLeader);
        Assert.AreEqual(3, autoRoom.Value.HumanMemberCount, "Demo has 3 humans + 1 NPC (Olivia).");

        var esSnap = new SnapshotProjector(new LiteConfig(), esRepo).Project(raw, localCtx);
        var enSnap = new SnapshotProjector(new LiteConfig(), enRepo).Project(raw, localCtx);

        Assert.AreEqual(1, esSnap.Monsters.Count);
        Assert.AreEqual(1, enSnap.Monsters.Count);
        Assert.AreNotEqual(esSnap.Monsters[0].Name, enSnap.Monsters[0].Name);
        Assert.AreEqual("Parálisis", esSnap.Monsters[0].Ailments.First(a => a.Id == "AILMENT_PARALYSIS").DisplayName);
        Assert.AreEqual("Paralysis", enSnap.Monsters[0].Ailments.First(a => a.Id == "AILMENT_PARALYSIS").DisplayName);
        Assert.IsFalse(esSnap.Monsters[0].Ailments.First(a => a.Id == "AILMENT_MOUNT").IsHitCountMechanic);
        Assert.AreEqual("Arco", esSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).WeaponName);
        Assert.AreEqual("Bow", enSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).WeaponName);
        Assert.AreEqual(142, esSnap.Damage.Members.First(m => m.Slot == 0).HunterRank);
        Assert.AreEqual(98, esSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).HunterRank);
        Assert.AreEqual(64, esSnap.Damage.Members.First(m => m.Weapon == Weapon.ChargeBlade).HunterRank);
        Assert.AreEqual(0, esSnap.Damage.Members.First(m => m.IsNpc).HunterRank);
        Assert.AreEqual(65, esSnap.Damage.Members.First(m => m.Slot == 0).Affinity);
        Assert.AreEqual(100, esSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).Affinity);
        Assert.AreEqual(-15, esSnap.Damage.Members.First(m => m.Weapon == Weapon.ChargeBlade).Affinity);
        Assert.IsNull(esSnap.Damage.Members.First(m => m.IsNpc).Affinity);
        Assert.AreEqual(PlayerPlatform.Steam, esSnap.Damage.Members.First(m => m.Slot == 0).Platform);
        Assert.AreEqual(PlayerPlatform.PlayStation, esSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).Platform);
        Assert.AreEqual(PlayerPlatform.Xbox, esSnap.Damage.Members.First(m => m.Weapon == Weapon.ChargeBlade).Platform);
        Assert.AreEqual(PlayerPlatform.Unknown, esSnap.Damage.Members.First(m => m.IsNpc).Platform);
    }

    [TestMethod]
    public void SyncLocalization_ResolvesAllKeysInEsAndEn()
    {
        string[] keys =
        [
            "TAB_SYNC", "SYNC_STATE_OFF", "SYNC_STATE_SOLO", "SYNC_STATE_CONNECTING",
            "SYNC_STATE_HOST", "SYNC_STATE_CLIENT", "SYNC_STATE_FALLBACK", "SYNC_STATE_RECONNECTING",
            "SYNC_STATE_ERROR", "SYNC_SEC_MODE", "SYNC_MODE_OFF", "SYNC_MODE_AUTO", "SYNC_MODE_MANUAL",
            "SYNC_SEC_TRANSPORT", "SYNC_TRANS_RELAY", "SYNC_TRANS_DIRECT", "SYNC_RELAY_URL",
            "SYNC_RELAY_PLACEHOLDER", "SYNC_ROOM_CODE", "SYNC_ROOM_PLACEHOLDER", "SYNC_LAN_ROLE",
            "SYNC_LAN_HOST", "SYNC_LAN_CLIENT", "SYNC_LAN_IP", "SYNC_LAN_PORT", "SYNC_AUTO_HINT",
            "SYNC_BTN_COPY", "SYNC_BTN_PASTE", "SYNC_BTN_NEW", "SYNC_BTN_APPLY",
            "SYNC_BTN_CLAIM_HOST", "SYNC_BTN_RELEASE_HOST", "SYNC_BTN_DISCONNECT",
            "SYNC_TOAST_COPIED", "SYNC_TOAST_NEW_CODE", "SYNC_SEC_RECEIVE",
            "SYNC_OPT_AUTO_HOST", "SYNC_OPT_MONSTERS", "SYNC_OPT_DAMAGE", "SYNC_OPT_DEATHS", "SYNC_OPT_BADGE",
            "TRAY_SYNC_COPY", "TRAY_SYNC_DISCONNECT",
            "TIP_SYNC_COPY_T", "TIP_SYNC_COPY_B", "TIP_SYNC_AUTO_T", "TIP_SYNC_AUTO_B",
            "TIP_SYNC_MANUAL_T", "TIP_SYNC_MANUAL_B", "TIP_SYNC_DIRECT_T", "TIP_SYNC_DIRECT_B",
            "TIP_SYNC_CLM_T", "TIP_SYNC_CLM_B", "TIP_SYNC_OPT_MON_B", "TIP_SYNC_OPT_DMG_B",
            "SYNC_RELAY_TOKEN", "SYNC_TOKEN_PLACEHOLDER",
            "SYNC_BTN_COPY_INVITE", "SYNC_BTN_PASTE_INVITE",
            "SYNC_TOAST_INVITE_COPIED", "SYNC_TOAST_INVITE_APPLIED",
            "SYNC_TOAST_INVITE_INVALID", "SYNC_TOAST_INVITE_ERR",
            "TIP_SYNC_TOKEN_T", "TIP_SYNC_TOKEN_B", "TIP_SYNC_TOKEN_CLR_T", "TIP_SYNC_TOKEN_CLR_B",
            "SYNC_SEC_INVITE", "SYNC_SEC_RELAY",
            "SYNC_SEC_LINKED", "SYNC_SIMPLE_JUST_LINKED", "SYNC_SIMPLE_LINKED_DESC",
            "SYNC_BTN_COPIED_OK", "SYNC_BTN_CHANGE_INVITE", "TIP_SYNC_CHANGE_T", "TIP_SYNC_CHANGE_B",
            "SYNC_STATE_UNCONFIGURED", "SYNC_SIMPLE_READY_PRIVATE", "SYNC_SIMPLE_READY_PUBLIC",
            "SYNC_SIMPLE_UNCONFIGURED_HINT", "SYNC_SIMPLE_AUTO_DESC", "SYNC_SIMPLE_AUTO_TOGGLE",
            "SYNC_BTN_ADVANCED", "SYNC_BTN_SIMPLE",
            "TIP_SYNC_SIMPLE_AUTO_T", "TIP_SYNC_SIMPLE_AUTO_B",
            "TIP_SYNC_ADVANCED_T", "TIP_SYNC_ADVANCED_B",
            "TIP_SYNC_SIMPLE_T", "TIP_SYNC_SIMPLE_B",
            "TIP_SYNC_INV_COPY_T", "TIP_SYNC_INV_COPY_B", "TIP_SYNC_INV_PASTE_T", "TIP_SYNC_INV_PASTE_B",
            "RANK_SHORT", "SETTINGS_SHOW_HR", "TIP_SHOW_HR_T", "TIP_SHOW_HR_B",
            "AFFINITY_SHORT", "SETTINGS_SHOW_AFFINITY", "TIP_SHOW_AFFINITY_T", "TIP_SHOW_AFFINITY_B"
        ];

        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        foreach (string key in keys)
            Assert.AreNotEqual(key, repo.UiText(key), $"Missing ES-MX key: {key}");

        repo.Reload("en-us.xml");
        foreach (string key in keys)
            Assert.AreNotEqual(key, repo.UiText(key), $"Missing EN-US key: {key}");
    }

    [TestMethod]
    public void SyncInvite_FormatParse_OneClickPanelAndBootstrapFile()
    {
        // Auto + Token round-trip
        string autoInvite = SyncProtocol.FormatInvite("wss://sync.example.com/ws", "tok_ABC123!", SyncMode.Auto, "MHW-IGNORED");
        Assert.AreEqual("hplite://wss://sync.example.com/ws#tok_ABC123!", autoInvite);
        Assert.IsTrue(SyncProtocol.TryParseInvite(autoInvite, out SyncInvitePayload parsedAuto));
        Assert.AreEqual("wss://sync.example.com/ws", parsedAuto.RelayUrl);
        Assert.AreEqual("tok_ABC123!", parsedAuto.RelayToken);
        Assert.AreEqual(SyncMode.Auto, parsedAuto.Mode);
        Assert.AreEqual(string.Empty, parsedAuto.RoomCode);

        // ManualRoom + Token round-trip (and strips room= from RelayUrl cleanly)
        string manualInvite = SyncProtocol.FormatInvite("wss://sync.example.com/ws?foo=1", "tok_MAN", SyncMode.ManualRoom, "mhw-7k4p");
        Assert.AreEqual("hplite://wss://sync.example.com/ws?foo=1&room=MHW-7K4P#tok_MAN", manualInvite);
        Assert.IsTrue(SyncProtocol.TryParseInvite(manualInvite, out SyncInvitePayload parsedManual));
        Assert.AreEqual("wss://sync.example.com/ws?foo=1", parsedManual.RelayUrl);
        Assert.AreEqual("tok_MAN", parsedManual.RelayToken);
        Assert.AreEqual(SyncMode.ManualRoom, parsedManual.Mode);
        Assert.AreEqual("MHW-7K4P", parsedManual.RoomCode);

        // Auto without token
        string noTokInvite = SyncProtocol.FormatInvite("wss://sync.example.com/ws", "", SyncMode.Auto, "");
        Assert.AreEqual("hplite://wss://sync.example.com/ws", noTokInvite);
        Assert.IsTrue(SyncProtocol.TryParseInvite(noTokInvite, out SyncInvitePayload parsedNoTok));
        Assert.AreEqual(string.Empty, parsedNoTok.RelayToken);
        Assert.AreEqual(SyncMode.Auto, parsedNoTok.Mode);

        // Reject invalid invites
        Assert.IsFalse(SyncProtocol.TryParseInvite("hplite://https://evil.com/ws", out _));
        Assert.IsFalse(SyncProtocol.TryParseInvite("hplite://wss://sync.example.com/ws\n#tok", out _));
        Assert.IsFalse(SyncProtocol.TryParseInvite("hplite://wss://sync.example.com/ws?room=x#tok", out _));
        Assert.IsFalse(SyncProtocol.TryParseInvite("wss://sync.example.com/ws#bad token", out _));

        // Panel 1-click Copy / Paste Invite + Ctrl+C blocked on RelayToken + Bootstrap file
        string tempDir = Path.Combine(Path.GetTempPath(), $"hplite_inv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string defaultCfgPath = LiteConfig.GetConfigPath();
        bool existedBefore = File.Exists(defaultCfgPath);
        string? backupJson = existedBefore ? File.ReadAllText(defaultCfgPath) : null;
        try
        {
            var hostCfg = new LiteConfig
            {
                Sync = new SyncOptions
                {
                    Mode = SyncMode.ManualRoom,
                    Transport = SyncTransportKind.Relay,
                    RelayUrl = "wss://sync.example.com/ws",
                    RelayToken = "PrivToken_99",
                    RoomCode = "MHW-9Z2K"
                }
            };
            var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
            var hostPanel = new DesignSettingsPanel(hostCfg, repo);
            Assert.IsFalse(hostPanel.ShowAdvancedSync, "Sala / Sync must default to the clean Simple view.");
            string? clipboard = null;
            hostPanel.ConfigureSync(
                getStatus: () => SyncStatusSnapshot.Off,
                applyConfig: static () => { },
                claimHost: static () => { },
                releaseHost: static () => { },
                disconnect: static () => { },
                getClipboard: () => clipboard,
                setClipboard: t => { clipboard = t; return true; });

            Assert.IsTrue(hostPanel.TryCopyInvite());
            Assert.AreEqual("hplite://wss://sync.example.com/ws?room=MHW-9Z2K#PrivToken_99", clipboard);
            Assert.AreEqual("SYNC_TOAST_INVITE_COPIED", hostPanel.ActiveSyncToastKey);
            Assert.IsFalse(hostPanel.ActiveSyncToastIsError);

            // Ctrl+C must NOT copy raw RelayToken
            string? sentinel = "KEEP_ME";
            clipboard = sentinel;
            hostPanel.BeginTextEdit(SyncTextField.RelayToken);
            Assert.IsTrue(hostPanel.HandleTextKeyDown(Win32.VK_C, ctrl: true));
            Assert.AreEqual(sentinel, clipboard);
            hostPanel.CommitActiveTextField();

            // Client invalid clipboard gives red error toast feedback
            clipboard = "not-an-invite";
            var clientCfg = new LiteConfig { Sync = new SyncOptions { Mode = SyncMode.Off, Transport = SyncTransportKind.DirectLan } };
            var clientPanel = new DesignSettingsPanel(clientCfg, repo);
            int applied = 0;
            clientPanel.ConfigureSync(
                getStatus: () => SyncStatusSnapshot.Off,
                applyConfig: () => applied++,
                claimHost: static () => { },
                releaseHost: static () => { },
                disconnect: static () => { },
                getClipboard: () => clipboard,
                setClipboard: t => { clipboard = t; return true; });

            Assert.IsFalse(clientPanel.TryPasteInvite());
            Assert.AreEqual(0, applied);
            Assert.AreEqual("SYNC_TOAST_INVITE_INVALID", clientPanel.ActiveSyncToastKey);
            Assert.IsTrue(clientPanel.ActiveSyncToastIsError);

            // Client 1-click paste invite gives green success feedback
            clipboard = "hplite://wss://sync.example.com/ws?room=MHW-9Z2K#PrivToken_99";
            Assert.IsTrue(clientPanel.TryPasteInvite());
            Assert.AreEqual(1, applied);
            Assert.AreEqual("SYNC_TOAST_INVITE_APPLIED", clientPanel.ActiveSyncToastKey);
            Assert.IsFalse(clientPanel.ActiveSyncToastIsError);
            Assert.AreEqual(SyncTransportKind.Relay, clientCfg.Sync.Transport);
            Assert.AreEqual(SyncMode.ManualRoom, clientCfg.Sync.Mode);
            Assert.AreEqual("wss://sync.example.com/ws", clientCfg.Sync.RelayUrl);
            Assert.AreEqual("PrivToken_99", clientCfg.Sync.RelayToken);
            Assert.AreEqual("MHW-9Z2K", clientCfg.Sync.RoomCode);

            // Bootstrap sync-invite.txt import & delete
            string cfgPath = Path.Combine(tempDir, "lite-config.json");
            string inviteFile = Path.Combine(tempDir, SyncProtocol.BootstrapInviteFileName);
            File.WriteAllText(inviteFile, "# comentario opcional\r\nhplite://wss://boot.example.com/ws#BootTok_42\r\n");

            var bootCfg = new LiteConfig();
            Assert.IsTrue(SyncProtocol.TryImportBootstrapInvite(tempDir, bootCfg, cfgPath, out SyncMode impMode, out bool hasTok));
            Assert.AreEqual(SyncMode.Auto, impMode);
            Assert.IsTrue(hasTok);
            Assert.AreEqual(SyncTransportKind.Relay, bootCfg.Sync.Transport);
            Assert.AreEqual("wss://boot.example.com/ws", bootCfg.Sync.RelayUrl);
            Assert.AreEqual("BootTok_42", bootCfg.Sync.RelayToken);
            Assert.IsFalse(File.Exists(inviteFile), "sync-invite.txt must be deleted after import.");
            Assert.IsTrue(File.Exists(cfgPath));
        }
        finally
        {
            if (existedBefore && backupJson is not null)
                File.WriteAllText(defaultCfgPath, backupJson);
            else if (File.Exists(defaultCfgPath))
                File.Delete(defaultCfgPath);

            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void OverlayWindow_DesignModeForegroundFilter_PreventsSpuriousAutoExit()
    {
        const nint overlay = 0x100;
        const nint game = 0x200;
        const nint other = 0x300;
        const uint ownPid = 1000;
        const uint gamePid = 2000;
        const uint otherPid = 3000;

        // Grace period (< 450 ms) always ignores foreground events
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, otherPid, ownPid, gamePid, "Chrome_WidgetWin_1", elapsedSinceEnterMs: 120));

        // Stale event when live foreground is overlay, game, or null
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            IntPtr.Zero, overlay, game, 0, ownPid, gamePid, "", elapsedSinceEnterMs: 800));
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            overlay, overlay, game, ownPid, ownPid, gamePid, "HunterPieLiteOverlayWindowClass", elapsedSinceEnterMs: 800));
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            game, overlay, game, gamePid, ownPid, gamePid, "REEngine", elapsedSinceEnterMs: 800));

        // Secondary window belonging to own process or tracked game PID
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, ownPid, ownPid, gamePid, "SomePopup", elapsedSinceEnterMs: 800));
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, gamePid, ownPid, gamePid, "REEngineChild", elapsedSinceEnterMs: 800));

        // Transient shell / desktop classes
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, otherPid, ownPid, gamePid, "Progman", elapsedSinceEnterMs: 800));
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, otherPid, ownPid, gamePid, "WorkerW", elapsedSinceEnterMs: 800));
        Assert.IsFalse(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, otherPid, ownPid, gamePid, "Shell_TrayWnd", elapsedSinceEnterMs: 800));

        // Genuine Alt+Tab or Windows Start Menu exits Design Mode cleanly
        Assert.IsTrue(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, otherPid, ownPid, gamePid, "Chrome_WidgetWin_1", elapsedSinceEnterMs: 500));
        Assert.IsTrue(OverlayWindow.ShouldAutoExitDesignOnForeground(
            other, overlay, game, otherPid, ownPid, gamePid, "Windows.UI.Core.CoreWindow", elapsedSinceEnterMs: 500));
    }

    [TestMethod]
    public void SyncProtocol_RoundTripsHunterRank_AndClearsNpcRank()
    {
        var raw = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 392,
            StageId: 4,
            Monsters: [],
            Party: new RawPartyState(
                IsInQuest: true,
                QuestId: 392,
                StageId: 4,
                CombatElapsedSec: 100f,
                IsCombatFrozen: false,
                QuestDeaths: 0,
                QuestMaxDeaths: 3,
                Members:
                [
                    new RawPartyMemberState("Host", Weapon.Greatsword, 5000, 0, false, true, 0f, 90f, HunterRank: 215),
                    new RawPartyMemberState("Client", Weapon.Bow, 4200, 1, false, false, 5f, 85f, HunterRank: 84),
                    new RawPartyMemberState("Olivia", Weapon.Hammer, 2000, 2, true, false, 0f, 80f, HunterRank: 100)
                ]),
            TimestampMs: 1000);

        SyncWireEnvelope env = SyncProtocol.BuildStateEnvelopeWithinLimit(seq: 7, ts: 1000, raw);
        byte[] bytes = SyncProtocol.Serialize(env);
        Assert.IsTrue(SyncProtocol.TryDeserialize(bytes, out SyncWireEnvelope? decoded));
        Assert.IsNotNull(decoded?.State);

        RawHuntSnapshot roundTripped = SyncProtocol.FromDto(decoded.State, receivedAtMs: 1050);
        Assert.AreEqual(215, roundTripped.Party.Members[0].HunterRank);
        Assert.AreEqual(84, roundTripped.Party.Members[1].HunterRank);
        Assert.AreEqual(0, roundTripped.Party.Members[2].HunterRank, "NPC placeholder HunterRank must be cleared to 0.");

        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var localCtx = new LocalClientContext(
            BackendConnectionState.Attached, "1.43.0.0", IntPtr.Zero, true, true, false, 4,
            "Client", 1, Weapon.Bow, 0, 0, 0, 0, 100, 90f, 1050);
        OverlaySnapshot snap = new SnapshotProjector(new LiteConfig(), repo).Project(roundTripped, localCtx);

        Assert.AreEqual(215, snap.Damage.Members.First(m => m.Name == "Host").HunterRank);
        Assert.AreEqual(84, snap.Damage.Members.First(m => m.Name == "Client").HunterRank);
        Assert.AreEqual(0, snap.Damage.Members.First(m => m.IsNpc).HunterRank);
    }

    [TestMethod]
    public void SyncProtocol_RoundTripsAffinity_PreservesZeroAndNegative_ClearsNpc_AndHandlesLegacyOmittedField()
    {
        var raw = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 393,
            StageId: 4,
            Monsters: [],
            Party: new RawPartyState(
                IsInQuest: true,
                QuestId: 393,
                StageId: 4,
                CombatElapsedSec: 120f,
                IsCombatFrozen: false,
                QuestDeaths: 0,
                QuestMaxDeaths: 3,
                Members:
                [
                    new RawPartyMemberState("Pos", Weapon.Longsword, 4000, 0, false, true, 0f, 100f, HunterRank: 150, Affinity: 65),
                    new RawPartyMemberState("Zero", Weapon.Greatsword, 3500, 1, false, false, 0f, 100f, HunterRank: 120, Affinity: 0),
                    new RawPartyMemberState("Neg", Weapon.Hammer, 3000, 2, false, false, 0f, 100f, HunterRank: 90, Affinity: -15),
                    new RawPartyMemberState("HighClamp", Weapon.Bow, 2500, 3, false, false, 0f, 100f, HunterRank: 80, Affinity: 999),
                    new RawPartyMemberState("LowClamp", Weapon.Lance, 2000, 4, false, false, 0f, 100f, HunterRank: 70, Affinity: -500),
                    new RawPartyMemberState("Olivia", Weapon.Hammer, 1500, 5, true, false, 0f, 100f, HunterRank: 100, Affinity: 50)
                ]),
            TimestampMs: 2000);

        SyncWireEnvelope env = SyncProtocol.BuildStateEnvelopeWithinLimit(seq: 8, ts: 2000, raw);
        byte[] bytes = SyncProtocol.Serialize(env);
        string json = System.Text.Encoding.UTF8.GetString(bytes);
        StringAssert.Contains(json, "\"aff\":0", "Zero affinity must be serialized explicitly so clients distinguish 0% from unavailable.");

        Assert.IsTrue(SyncProtocol.TryDeserialize(bytes, out SyncWireEnvelope? decoded));
        Assert.IsNotNull(decoded?.State);

        RawHuntSnapshot roundTripped = SyncProtocol.FromDto(decoded.State, receivedAtMs: 2050);
        Assert.AreEqual(65, roundTripped.Party.Members[0].Affinity);
        Assert.AreEqual(0, roundTripped.Party.Members[1].Affinity);
        Assert.AreEqual(-15, roundTripped.Party.Members[2].Affinity);
        Assert.AreEqual(300, roundTripped.Party.Members[3].Affinity);
        Assert.AreEqual(-100, roundTripped.Party.Members[4].Affinity);
        Assert.IsNull(roundTripped.Party.Members[5].Affinity, "NPC affinity must be cleared to null.");

        // Legacy v2.1.1 payload omitting "aff" must deserialize cleanly as null
        const string legacyJson = """{"t":"state","seq":9,"ts":2100,"s":{"hz":true,"iq":true,"qid":393,"stg":4,"p":{"el":50,"mem":[{"n":"OldHost","w":1,"dmg":1000,"s":0,"hr":110}]}}}""";
        byte[] legacyBytes = System.Text.Encoding.UTF8.GetBytes(legacyJson);
        Assert.IsTrue(SyncProtocol.TryDeserialize(legacyBytes, out SyncWireEnvelope? legacyDecoded));
        RawHuntSnapshot legacySnap = SyncProtocol.FromDto(legacyDecoded!.State!, receivedAtMs: 2150);
        Assert.IsNull(legacySnap.Party.Members[0].Affinity);
        Assert.AreEqual(110, legacySnap.Party.Members[0].HunterRank);

        // Verify DamageWidgetOptions defaults and JSON round-trip for both toggles
        var cfg = new LiteConfig();
        Assert.IsTrue(cfg.DamageOptions.ShowHunterRank);
        Assert.IsTrue(cfg.DamageOptions.ShowAffinity);

        string tempPath = Path.Combine(Path.GetTempPath(), $"hplite_cfg_aff_{Guid.NewGuid():N}.json");
        try
        {
            cfg.DamageOptions.ShowHunterRank = false;
            cfg.DamageOptions.ShowAffinity = false;
            cfg.Save(tempPath);

            LiteConfig loaded = LiteConfig.Load(tempPath);
            Assert.IsFalse(loaded.DamageOptions.ShowHunterRank);
            Assert.IsFalse(loaded.DamageOptions.ShowAffinity);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [TestMethod]
    public void PlayerPlatform_Mapping_AddressMap_Config_Sync_Icons_And_Localization()
    {
        // 1. MHWilds EnumAuthPlatformType mapping
        Assert.AreEqual(PlayerPlatform.PlayStation, HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.MapWildsPlatformId(1));
        Assert.AreEqual(PlayerPlatform.PlayStation, HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.MapWildsPlatformId(2));
        Assert.AreEqual(PlayerPlatform.Xbox, HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.MapWildsPlatformId(3));
        Assert.AreEqual(PlayerPlatform.Xbox, HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.MapWildsPlatformId(4));
        Assert.AreEqual(PlayerPlatform.Steam, HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.MapWildsPlatformId(5));
        foreach (byte rawId in new byte[] { 0, 6, 7, 8, 255 })
            Assert.AreEqual(PlayerPlatform.Unknown, HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.MapWildsPlatformId(rawId));

        // 2. Non-throwing AddressMap.TryGetOffsets against 1.43.0.0 map
        string mapPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Address", "MonsterHunterWilds.1.43.0.0.map");
        if (!File.Exists(mapPath))
            mapPath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "HunterPie", "Address", "MonsterHunterWilds.1.43.0.0.map"));
        Assert.IsTrue(HunterPie.Core.Address.Map.AddressMap.Parse(mapPath));
        CollectionAssert.AreEqual(new[] { 0x10, 0x90 }, HunterPie.Core.Address.Map.AddressMap.TryGetOffsets("Network::Party::Member::Platform"));
        Assert.IsNull(HunterPie.Core.Address.Map.AddressMap.TryGetOffsets("Network::Party::Member::DoesNotExist"));

        // 3. Config default, JSON round-trip for all 4 modes, and invalid enum sanitization
        var cfg = new LiteConfig();
        Assert.AreEqual(PlatformDisplayMode.Icon, cfg.DamageOptions.PlatformDisplay);

        string tempPath = Path.Combine(Path.GetTempPath(), $"hplite_cfg_plt_{Guid.NewGuid():N}.json");
        try
        {
            foreach (PlatformDisplayMode mode in Enum.GetValues<PlatformDisplayMode>())
            {
                cfg.DamageOptions.PlatformDisplay = mode;
                cfg.Save(tempPath);
                LiteConfig loaded = LiteConfig.Load(tempPath);
                Assert.AreEqual(mode, loaded.DamageOptions.PlatformDisplay);
            }

            cfg.DamageOptions.PlatformDisplay = (PlatformDisplayMode)999;
            cfg.Sanitize();
            Assert.AreEqual(PlatformDisplayMode.Icon, cfg.DamageOptions.PlatformDisplay);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }

        // 4. SyncProtocol round-trip, NPC stripping, invalid wire value, and legacy JSON omission
        var raw = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 393,
            StageId: 4,
            Monsters: [],
            Party: new RawPartyState(
                IsInQuest: true,
                QuestId: 393,
                StageId: 4,
                CombatElapsedSec: 90f,
                IsCombatFrozen: false,
                QuestDeaths: 0,
                QuestMaxDeaths: 3,
                Members:
                [
                    new RawPartyMemberState("SteamP", Weapon.Longsword, 4000, 0, false, true, 0f, 80f, Platform: PlayerPlatform.Steam),
                    new RawPartyMemberState("PsP", Weapon.Bow, 3500, 1, false, false, 0f, 80f, Platform: PlayerPlatform.PlayStation),
                    new RawPartyMemberState("XboxP", Weapon.ChargeBlade, 3000, 2, false, false, 0f, 80f, Platform: PlayerPlatform.Xbox),
                    new RawPartyMemberState("UnknownP", Weapon.Lance, 2500, 3, false, false, 0f, 80f, Platform: PlayerPlatform.Unknown),
                    new RawPartyMemberState("Olivia", Weapon.Hammer, 1500, 4, true, false, 0f, 80f, Platform: PlayerPlatform.Steam)
                ]),
            TimestampMs: 3000);

        SyncWireEnvelope env = SyncProtocol.BuildStateEnvelopeWithinLimit(seq: 10, ts: 3000, raw);
        byte[] bytes = SyncProtocol.Serialize(env);
        Assert.IsTrue(SyncProtocol.TryDeserialize(bytes, out SyncWireEnvelope? decoded));
        RawHuntSnapshot roundTripped = SyncProtocol.FromDto(decoded!.State!, receivedAtMs: 3050);
        Assert.AreEqual(PlayerPlatform.Steam, roundTripped.Party.Members[0].Platform);
        Assert.AreEqual(PlayerPlatform.PlayStation, roundTripped.Party.Members[1].Platform);
        Assert.AreEqual(PlayerPlatform.Xbox, roundTripped.Party.Members[2].Platform);
        Assert.AreEqual(PlayerPlatform.Unknown, roundTripped.Party.Members[3].Platform);
        Assert.AreEqual(PlayerPlatform.Unknown, roundTripped.Party.Members[4].Platform, "NPC platform must be stripped to Unknown.");

        const string invalidPfJson = """{"t":"state","seq":11,"ts":3100,"s":{"hz":true,"iq":true,"qid":393,"stg":4,"p":{"el":50,"mem":[{"n":"BadPf","w":1,"dmg":1000,"s":0,"pf":99},{"n":"Legacy","w":2,"dmg":800,"s":1}]}}}""";
        Assert.IsTrue(SyncProtocol.TryDeserialize(System.Text.Encoding.UTF8.GetBytes(invalidPfJson), out SyncWireEnvelope? legacyDecoded));
        RawHuntSnapshot legacySnap = SyncProtocol.FromDto(legacyDecoded!.State!, receivedAtMs: 3150);
        Assert.AreEqual(PlayerPlatform.Unknown, legacySnap.Party.Members[0].Platform);
        Assert.AreEqual(PlayerPlatform.Unknown, legacySnap.Party.Members[1].Platform);

        // 5. Labels, VectorIconAtlas keys, and Direct2D path geometry parsing for all 3 platform icons
        Assert.AreEqual("PC", DamageWidgetRenderer.GetPlatformLabel(PlayerPlatform.Steam));
        Assert.AreEqual("PS5", DamageWidgetRenderer.GetPlatformLabel(PlayerPlatform.PlayStation));
        Assert.AreEqual("XBOX", DamageWidgetRenderer.GetPlatformLabel(PlayerPlatform.Xbox));
        Assert.AreEqual(string.Empty, DamageWidgetRenderer.GetPlatformLabel(PlayerPlatform.Unknown));

        Assert.AreEqual("ICON_PLATFORM_STEAM", VectorIconAtlas.GetPlatformIconId(PlayerPlatform.Steam));
        Assert.AreEqual("ICON_PLATFORM_PLAYSTATION", VectorIconAtlas.GetPlatformIconId(PlayerPlatform.PlayStation));
        Assert.AreEqual("ICON_PLATFORM_XBOX", VectorIconAtlas.GetPlatformIconId(PlayerPlatform.Xbox));
        Assert.IsNull(VectorIconAtlas.GetPlatformIconId(PlayerPlatform.Unknown));

        string iconsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "LiteIcons.xml");
        Assert.IsTrue(File.Exists(iconsPath));
        var xml = new System.Xml.XmlDocument();
        xml.Load(iconsPath);
        using Vortice.Direct2D1.ID2D1Factory1 factory = Vortice.Direct2D1.D2D1.D2D1CreateFactory<Vortice.Direct2D1.ID2D1Factory1>();
        foreach (string iconId in new[] { "ICON_PLATFORM_STEAM", "ICON_PLATFORM_PLAYSTATION", "ICON_PLATFORM_XBOX" })
        {
            System.Xml.XmlNodeList? paths = xml.SelectNodes($"/LiteIcons/Icon[@Id='{iconId}']/Path");
            Assert.IsNotNull(paths);
            Assert.IsTrue(paths.Count > 0, $"Icon {iconId} must define at least one Path.");
            foreach (System.Xml.XmlNode pathNode in paths)
            {
                string data = pathNode.Attributes?["Data"]?.Value ?? string.Empty;
                using Vortice.Direct2D1.ID2D1PathGeometry? geom = VectorIconAtlas.BuildPathGeometry(factory, data);
                Assert.IsNotNull(geom, $"Failed to parse Direct2D path geometry for {iconId}.");
                Vortice.RawRectF bounds = geom.GetBounds();
                Assert.IsTrue(bounds.Right > bounds.Left && bounds.Bottom > bounds.Top, $"Geometry bounds for {iconId} must be non-empty.");
            }
        }

        // 6. Localization keys resolve cleanly in ES and EN
        string[] keys =
        [
            "SETTINGS_PLATFORM_SEC",
            "PLATFORM_MODE_HIDDEN",
            "PLATFORM_MODE_ICON",
            "PLATFORM_MODE_LABEL",
            "PLATFORM_MODE_BOTH",
            "TIP_PLT_HIDDEN_T",
            "TIP_PLT_HIDDEN_B",
            "TIP_PLT_ICON_T",
            "TIP_PLT_ICON_B",
            "TIP_PLT_LABEL_T",
            "TIP_PLT_LABEL_B",
            "TIP_PLT_BOTH_T",
            "TIP_PLT_BOTH_B"
        ];
        var esRepo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var enRepo = new LiteLocalizationRepository("en-us.xml", GetLanguagesDir());
        foreach (string key in keys)
        {
            Assert.AreNotEqual(key, esRepo.UiText(key), $"Missing ES localization for '{key}'.");
            Assert.AreNotEqual(key, enRepo.UiText(key), $"Missing EN localization for '{key}'.");
        }
    }
}
