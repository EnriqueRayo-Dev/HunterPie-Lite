using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Sync;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using System.Net;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class SyncEngineIntegrationTests
{
    private static string GetLanguagesDir()
    {
        string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Languages");
        if (Directory.Exists(local))
            return local;

        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Localization", "localization"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000, string message = "Timed out waiting for condition.")
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return;
            await Task.Delay(25).ConfigureAwait(false);
        }
        Assert.Fail(message);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string> failureMessage, int timeoutMs = 4000)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return;
            await Task.Delay(25).ConfigureAwait(false);
        }
        Assert.Fail(failureMessage());
    }

    private static LocalClientContext MakeCtx(string playerName, int slot, int stageId = 100, int lockedTk = 0, int lockedId = 0) => new(
        ConnectionState: BackendConnectionState.Attached,
        StatusDetail: "1.43.0.0",
        GameWindowHandle: IntPtr.Zero,
        IsGameFocused: true,
        IsInHuntingZone: true,
        IsGameUiOpen: false,
        StageId: stageId,
        LocalPlayerName: playerName,
        LocalPlayerSlot: slot,
        LocalWeapon: Weapon.Greatsword,
        LockedMonsterTargetKey: lockedTk,
        LockedMonsterId: lockedId,
        InferredMonsterTargetKey: 0,
        InferredMonsterId: 0,
        LastScanMicroseconds: 200,
        CacheHitPercent: 90f,
        SnapshotTimestampMs: Environment.TickCount64
    );

    private static RawHuntSnapshot MakeHunt(
        int questId,
        int stageId,
        float monsterHp,
        int deaths,
        params RawPartyMemberState[] members) => new(
        IsInHuntingZone: true,
        IsInQuest: questId > 0,
        QuestId: questId,
        StageId: stageId,
        Monsters:
        [
            new RawMonsterState(
                TargetKey: 1001,
                MonsterId: 27,
                Variant: VariantType.Tempered,
                Health: monsterHp,
                MaxHealth: 30000f,
                CaptureThreshold: 0.20f,
                IsEnraged: true,
                EnrageTimer: 35f,
                EnrageMaxTimer: 60f,
                Crown: Crown.Gold,
                IsQuestTarget: true,
                IsDeadOrCaptured: false,
                Parts:
                [
                    new RawPartState("PART_TAIL", PartType.Severable, 700f, 1800f, 0, 1, false),
                    new RawPartState("PART_L_FORELEG", PartType.Breakable, 200f, 1000f, 0, 1, false)
                ],
                Ailments:
                [
                    new RawAilmentState("AILMENT_PARALYSIS", 320f, 400f, 0f, 12f, 1, false),
                    new RawAilmentState("AILMENT_MOUNT", 180f, 240f, 0f, 15f, 0, false, LastHitDelta: 60f)
                ])
        ],
        Party: new RawPartyState(
            IsInQuest: questId > 0,
            QuestId: questId,
            StageId: stageId,
            CombatElapsedSec: 120f,
            IsCombatFrozen: false,
            QuestDeaths: deaths,
            QuestMaxDeaths: 3,
            Members: members
        ),
        TimestampMs: Environment.TickCount64
    );

    [TestMethod]
    public async Task DirectHub_HostToClients_SyncsState_WithIndependentLanguagesFiltersAndLateJoinCache()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
        hub.Start();

        var hostCfg = new LiteConfig
        {
            Language = "es-mx.xml",
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = "MHW-TEST",
                AutoClaimHost = true
            }
        };

        var c1Cfg = new LiteConfig
        {
            Language = "en-us.xml",
            DamageOptions = new DamageWidgetOptions { ShowNpcMembers = false },
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = "MHW-TEST",
                AutoClaimHost = false
            }
        };

        var c2Cfg = new LiteConfig
        {
            Language = "es-mx.xml",
            DamageOptions = new DamageWidgetOptions { ShowNpcMembers = true, TimerMode = DpsTimerMode.ActiveCombatOnly },
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = "MHW-TEST",
                AutoClaimHost = false
            }
        };

        await using var host = new SyncSessionManager(hostCfg);
        await using var c1 = new SyncSessionManager(c1Cfg);
        await using var c2 = new SyncSessionManager(c2Cfg);

        RawHuntSnapshot hostHunt = MakeHunt(101, 100, monsterHp: 14250f, deaths: 1,
            new RawPartyMemberState("HostEs", Weapon.Greatsword, 6000, 0, false, true, 0f, 100f),
            new RawPartyMemberState("ClientEn", Weapon.Bow, 4000, 1, false, false, 20f, 50f),
            new RawPartyMemberState("Olivia", Weapon.Hammer, 2000, 2, true, false, 0f, 80f));

        host.OnLocalRawSnapshotCaptured(hostHunt, MakeCtx("HostEs", 0, lockedTk: 1001, lockedId: 27));
        await host.ApplyConfigAsync();
        await WaitUntilAsync(() => host.Status.IsLocalHost, message: "Host did not acquire host lease.");

        await c1.ApplyConfigAsync();
        await c2.ApplyConfigAsync();
        await WaitUntilAsync(() => c1.Status.UsingRemoteData && c2.Status.UsingRemoteData, message: "Clients did not receive remote state.");

        RawHuntSnapshot localStale = MakeHunt(101, 100, monsterHp: 29999f, deaths: 0,
            new RawPartyMemberState("ClientEn", Weapon.Bow, 100, 1, false, false, 0f, 10f));

        var proj1 = new SnapshotProjector(c1Cfg, new LiteLocalizationRepository("en-us.xml", GetLanguagesDir()));
        OverlaySnapshot snap1 = proj1.Project(c1.MergeSnapshot(localStale, MakeCtx("ClientEn", 1)), MakeCtx("ClientEn", 1, lockedTk: 1001, lockedId: 27));

        Assert.AreEqual(14250f, snap1.Monsters[0].Health, 0.5f);
        Assert.AreEqual(1, snap1.Damage.QuestDeaths);
        Assert.AreEqual(10000, snap1.Damage.TotalDamage, "Client 1 hides NPCs so total must be 6000 + 4000.");
        Assert.AreEqual(2, snap1.Damage.Members.Count);
        Assert.IsTrue(snap1.Damage.Members.First(m => m.Name == "ClientEn").IsMyself);
        Assert.IsFalse(snap1.Damage.Members.First(m => m.Name == "HostEs").IsMyself);
        Assert.AreEqual("Paralysis", snap1.Monsters[0].Ailments.First(a => a.Id == "AILMENT_PARALYSIS").DisplayName);
        Assert.AreEqual(4000f / 100f, snap1.Damage.Members.First(m => m.Name == "ClientEn").Dps, 0.5f);

        var proj2 = new SnapshotProjector(c2Cfg, new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir()));
        OverlaySnapshot snap2 = proj2.Project(c2.MergeSnapshot(localStale, MakeCtx("ClientEn", 1)), MakeCtx("ClientEn", 1, lockedTk: 1001, lockedId: 27));
        Assert.AreEqual(12000, snap2.Damage.TotalDamage, "Client 2 shows NPCs so total must include Olivia.");
        Assert.AreEqual("Parálisis", snap2.Monsters[0].Ailments.First(a => a.Id == "AILMENT_PARALYSIS").DisplayName);
        Assert.AreEqual(4000f / 50f, snap2.Damage.Members.First(m => m.Name == "ClientEn").Dps, 0.5f);

        // Late-joining Client 3 MUST immediately receive cached state without Host re-sending
        var c3Cfg = new LiteConfig
        {
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = "MHW-TEST",
                AutoClaimHost = false
            }
        };
        await using var c3 = new SyncSessionManager(c3Cfg);
        await c3.ApplyConfigAsync();
        await WaitUntilAsync(() => c3.Status.UsingRemoteData, message: "Late-joining client did not receive cached host state.");
        RawHuntSnapshot c3Merged = c3.MergeSnapshot(localStale, MakeCtx("LateClient", 3));
        Assert.AreEqual(14250f, c3Merged.Monsters[0].Health, 0.5f);
    }

    [TestMethod]
    public async Task DirectHub_AutoMode_IsolatesGroups_AutoClaimsHostOnSlot0_AndDisconnectsSolo()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
        hub.Start();

        SyncOptions AutoOpts() => new()
        {
            Mode = SyncMode.Auto,
            Transport = SyncTransportKind.Relay,
            RelayUrl = hub.LoopbackUri.ToString(),
            AutoClaimHost = true
        };

        await using var alice = new SyncSessionManager(new LiteConfig { Sync = AutoOpts() });
        await using var bob = new SyncSessionManager(new LiteConfig { Sync = AutoOpts() });
        await using var zoe = new SyncSessionManager(new LiteConfig { Sync = AutoOpts() });
        await using var max = new SyncSessionManager(new LiteConfig { Sync = AutoOpts() });

        RawHuntSnapshot groupAHunt = MakeHunt(501, 100, monsterHp: 11111f, deaths: 0,
            new RawPartyMemberState("Alice", Weapon.Bow, 3000, 0, false, true, 0f, 30f),
            new RawPartyMemberState("Bob", Weapon.Longsword, 2500, 1, false, false, 0f, 30f));

        RawHuntSnapshot groupBHunt = MakeHunt(501, 100, monsterHp: 22222f, deaths: 2,
            new RawPartyMemberState("Zoe", Weapon.DualBlades, 4000, 0, false, true, 0f, 30f),
            new RawPartyMemberState("Max", Weapon.Hammer, 3500, 1, false, false, 0f, 30f));

        await alice.ApplyConfigAsync();
        await bob.ApplyConfigAsync();
        await zoe.ApplyConfigAsync();
        await max.ApplyConfigAsync();

        // Feed snapshots: Bob joins before Alice to prove order-independent Auto-Host!
        bob.OnLocalRawSnapshotCaptured(groupAHunt with { Monsters = [groupAHunt.Monsters[0] with { Health = 29000f }] }, MakeCtx("Bob", 1));
        alice.OnLocalRawSnapshotCaptured(groupAHunt, MakeCtx("Alice", 0));

        zoe.OnLocalRawSnapshotCaptured(groupBHunt, MakeCtx("Zoe", 0));
        max.OnLocalRawSnapshotCaptured(groupBHunt with { Monsters = [groupBHunt.Monsters[0] with { Health = 28000f }] }, MakeCtx("Max", 1));

        await WaitUntilAsync(() =>
            alice.Status.IsLocalHost && bob.Status.UsingRemoteData &&
            zoe.Status.IsLocalHost && max.Status.UsingRemoteData,
            message: "Auto-mode groups did not self-pair and auto-claim hosts.");

        Assert.AreNotEqual(alice.Status.ActiveRoomId, zoe.Status.ActiveRoomId, "Different groups on same QuestId must stay isolated.");
        Assert.AreEqual(alice.Status.ActiveRoomId, bob.Status.ActiveRoomId);
        Assert.AreEqual(zoe.Status.ActiveRoomId, max.Status.ActiveRoomId);

        Assert.AreEqual(11111f, bob.MergeSnapshot(groupAHunt with { Monsters = [groupAHunt.Monsters[0] with { Health = 29000f }] }, MakeCtx("Bob", 1)).Monsters[0].Health, 0.5f);
        Assert.AreEqual(22222f, max.MergeSnapshot(groupBHunt with { Monsters = [groupBHunt.Monsters[0] with { Health = 28000f }] }, MakeCtx("Max", 1)).Monsters[0].Health, 0.5f);

        // Alice goes solo (1 human) -> disconnects cleanly to IdleSolo
        RawHuntSnapshot aliceSolo = MakeHunt(501, 100, monsterHp: 10000f, deaths: 0,
            new RawPartyMemberState("Alice", Weapon.Bow, 3000, 0, false, true, 0f, 30f));
        alice.OnLocalRawSnapshotCaptured(aliceSolo, MakeCtx("Alice", 0));
        await WaitUntilAsync(() => alice.Status.State == SyncConnectionState.IdleSolo, message: "Solo player must transition to IdleSolo.");
    }

    [TestMethod]
    public async Task DirectHub_ClaimHost_RotatesBroadcasterWithoutDisconnectingRoom()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
        hub.Start();

        await using var peerA = new SyncSessionManager(new LiteConfig
        {
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = "ROTATE1",
                AutoClaimHost = true
            }
        });

        await using var peerB = new SyncSessionManager(new LiteConfig
        {
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = "ROTATE1",
                AutoClaimHost = false
            }
        });

        RawHuntSnapshot huntA = MakeHunt(200, 100, monsterHp: 25000f, deaths: 0,
            new RawPartyMemberState("PeerA", Weapon.Lance, 1000, 0, false, true, 0f, 10f),
            new RawPartyMemberState("PeerB", Weapon.Bow, 900, 1, false, false, 0f, 10f));
        RawHuntSnapshot huntB = MakeHunt(200, 100, monsterHp: 12345f, deaths: 1,
            new RawPartyMemberState("PeerA", Weapon.Lance, 2000, 0, false, true, 0f, 20f),
            new RawPartyMemberState("PeerB", Weapon.Bow, 2500, 1, false, false, 0f, 20f));

        peerA.OnLocalRawSnapshotCaptured(huntA, MakeCtx("PeerA", 0));
        peerB.OnLocalRawSnapshotCaptured(huntB, MakeCtx("PeerB", 1));

        await peerA.ApplyConfigAsync();
        await WaitUntilAsync(() => peerA.Status.IsLocalHost);
        await peerB.ApplyConfigAsync();
        await WaitUntilAsync(() => peerB.Status.UsingRemoteData);
        Assert.AreEqual(25000f, peerB.MergeSnapshot(huntB, MakeCtx("PeerB", 1)).Monsters[0].Health, 0.5f);

        // Rotate host to PeerB inside the exact same room without disconnecting
        await peerB.ClaimHostAsync();
        await WaitUntilAsync(() => peerB.Status.IsLocalHost && !peerA.Status.IsLocalHost && peerA.Status.UsingRemoteData,
            message: "Host rotation failed or PeerA reclaimed host unexpectedly.");

        // PeerA's next snapshot (still Slot 0!) must NOT steal host back from PeerB
        peerA.OnLocalRawSnapshotCaptured(huntA, MakeCtx("PeerA", 0));
        await Task.Delay(50);
        Assert.IsTrue(peerB.Status.IsLocalHost);
        Assert.AreEqual(12345f, peerA.MergeSnapshot(huntA, MakeCtx("PeerA", 0)).Monsters[0].Health, 0.5f);
    }

    [TestMethod]
    public void HybridSnapshotMerger_IndependentToggles_ZoneCoherence_AndStalenessFallback()
    {
        RawHuntSnapshot local = MakeHunt(10, 100, monsterHp: 20000f, deaths: 0,
            new RawPartyMemberState("Client", Weapon.Bow, 1000, 1, false, false, 0f, 10f));
        RawHuntSnapshot remote = MakeHunt(10, 100, monsterHp: 13000f, deaths: 2,
            new RawPartyMemberState("Host", Weapon.Greatsword, 5000, 0, false, true, 0f, 50f),
            new RawPartyMemberState("Client", Weapon.Bow, 3000, 1, false, false, 0f, 50f));
        var remoteState = new RemoteSyncState(remote, "p1", "Host", ReceivedAtMs: 5000, Sequence: 1);

        // Remote Monsters + Deaths ON, Damage OFF
        var opts = new SyncOptions { ReceiveMonsters = true, ReceiveDamage = false, ReceiveDeaths = true };
        MergeResult partial = HybridSnapshotMerger.Merge(local, MakeCtx("Client", 1, stageId: 100), remoteState, opts, nowMs: 5500);
        Assert.IsFalse(partial.IsStaleFallback);
        Assert.AreEqual(13000f, partial.EffectiveSnapshot.Monsters[0].Health, 0.5f);
        Assert.AreEqual(2, partial.EffectiveSnapshot.Party.QuestDeaths);
        Assert.AreEqual(1000, partial.EffectiveSnapshot.Party.Members[0].Damage, "Local damage must stay untouched when ReceiveDamage=false.");

        // Staleness > 4000ms -> automatic fallback to local
        MergeResult stale = HybridSnapshotMerger.Merge(local, MakeCtx("Client", 1, stageId: 100), remoteState, new SyncOptions(), nowMs: 9500);
        Assert.IsTrue(stale.IsStaleFallback);
        Assert.AreEqual(20000f, stale.EffectiveSnapshot.Monsters[0].Health, 0.5f);

        // Zone coherence: Host idle in village (stage 200, no quest, no monsters) while Client hunts in stage 100
        var villageRemote = new RemoteSyncState(
            new RawHuntSnapshot(false, false, 0, 200, [], RawPartyState.Empty with { StageId = 200 }, 5000),
            "p1", "Host", ReceivedAtMs: 5000, Sequence: 2);
        MergeResult coherent = HybridSnapshotMerger.Merge(local, MakeCtx("Client", 1, stageId: 100), villageRemote, new SyncOptions(), nowMs: 5200);
        Assert.IsFalse(coherent.IsStaleFallback);
        Assert.AreEqual(20000f, coherent.EffectiveSnapshot.Monsters[0].Health, 0.5f);
    }

    [TestMethod]
    public async Task DirectHub_EnforcesTokenAndProtocolValidation_AndRoomCodeGeneration()
    {
        // Room code generator & normalizer
        for (int i = 0; i < 20; i++)
        {
            string code = SyncProtocol.GenerateRoomCode();
            Assert.AreEqual(8, code.Length);
            StringAssert.StartsWith(code, "MHW-");
            Assert.IsFalse(code.Contains('0') || code.Contains('O') || code.Contains('1') || code.Contains('I') || code.Contains('L'));
        }

        Assert.IsTrue(SyncProtocol.TryNormalizeRoomId("  auto:0123456789ABCDEF  ", out string normAuto));
        Assert.AreEqual("auto:0123456789abcdef", normAuto);
        Assert.IsTrue(SyncProtocol.TryNormalizeRoomId("mhw-7k4p", out string normManual));
        Assert.AreEqual("MHW-7K4P", normManual);
        Assert.IsFalse(SyncProtocol.TryNormalizeRoomId("auto:short", out _));
        Assert.IsFalse(SyncProtocol.TryNormalizeRoomId("MHW 7K4P", out _));
        Assert.IsFalse(SyncProtocol.TryNormalizeRoomId("a", out _));
        Assert.IsFalse(SyncProtocol.TryNormalizeRoomId("", out _));

        // Token enforcement on DirectWebSocketHub
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0, requiredToken: "secret-123");
        hub.Start();

        await using var badClient = new WebSocketSyncClient();
        SyncWireEnvelope? errorEnv = null;
        badClient.MessageReceived += env =>
        {
            if (env.Type == SyncProtocol.TypeError)
                errorEnv = env;
        };

        await badClient.ConnectAsync(hub.LoopbackUri, CancellationToken.None);
        await badClient.SendAsync(new SyncWireEnvelope
        {
            Type = SyncProtocol.TypeHello,
            Version = SyncProtocol.ProtocolVersion,
            Room = "MHW-TOK1",
            Name = "Intruder",
            Role = "client",
            Token = "wrong-token"
        }, CancellationToken.None);

        await WaitUntilAsync(() => errorEnv is not null, message: "Hub did not reject invalid token.");
        Assert.AreEqual("BAD_TOKEN", errorEnv!.Code);
    }

    [TestMethod]
    public void SyncSessionManager_BuildRoomEndpointUri_AppendsAndEscapesRoomQuery()
    {
        Uri plain = SyncSessionManager.BuildRoomEndpointUri(
            new Uri("wss://relay.example.com/ws"),
            "auto:0123456789abcdef");
        Assert.AreEqual("wss://relay.example.com/ws?room=auto%3A0123456789abcdef", plain.AbsoluteUri);

        Uri withExistingParam = SyncSessionManager.BuildRoomEndpointUri(
            new Uri("wss://relay.example.com/ws?foo=bar"),
            "MHW-7K4P");
        Assert.AreEqual("wss://relay.example.com/ws?foo=bar&room=MHW-7K4P", withExistingParam.AbsoluteUri);

        Uri alreadyHasRoom = new("wss://relay.example.com/ws?room=EXISTING");
        Assert.AreEqual(alreadyHasRoom.AbsoluteUri, SyncSessionManager.BuildRoomEndpointUri(alreadyHasRoom, "MHW-OTHER").AbsoluteUri);

        Uri alreadyHasRoomSecond = new("wss://relay.example.com/ws?foo=1&room=EXISTING");
        Assert.AreEqual(alreadyHasRoomSecond.AbsoluteUri, SyncSessionManager.BuildRoomEndpointUri(alreadyHasRoomSecond, "MHW-OTHER").AbsoluteUri);
    }

    [TestMethod]
    public async Task RelayToken_AuthenticatesValidClient_AndStopsReconnectOnBadToken()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0, requiredToken: "SecretHuntToken_2026");
        hub.Start();

        var validCfg = new LiteConfig
        {
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RelayToken = "SecretHuntToken_2026",
                RoomCode = "MHW-AUTH",
                AutoClaimHost = true
            }
        };

        var invalidCfg = new LiteConfig
        {
            Sync = new SyncOptions
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RelayToken = "WrongToken",
                RoomCode = "MHW-AUTH",
                AutoClaimHost = false
            }
        };

        await using var validMgr = new SyncSessionManager(validCfg);
        await using var invalidMgr = new SyncSessionManager(invalidCfg);

        RawHuntSnapshot hostHunt = MakeHunt(101, 100, monsterHp: 20000f, deaths: 0,
            new RawPartyMemberState("HostAuth", Weapon.Greatsword, 1000, 0, false, true, 0f, 10f));
        validMgr.OnLocalRawSnapshotCaptured(hostHunt, MakeCtx("HostAuth", 0));

        await validMgr.ApplyConfigAsync();
        await WaitUntilAsync(() => validMgr.Status.State == SyncConnectionState.Hosting, message: "Valid token client did not become Host.");

        await invalidMgr.ApplyConfigAsync();
        await WaitUntilAsync(
            () => invalidMgr.Status.State == SyncConnectionState.Error
                && invalidMgr.Status.LastError.Contains("BAD_TOKEN", StringComparison.OrdinalIgnoreCase),
            message: "Invalid token client did not enter Error(BAD_TOKEN) state.");

        // Ensure reconnect loop stopped instead of flipping back to Reconnecting
        await Task.Delay(300).ConfigureAwait(false);
        Assert.AreEqual(SyncConnectionState.Error, invalidMgr.Status.State);
        StringAssert.Contains(invalidMgr.Status.LastError, "BAD_TOKEN");
    }

    [TestMethod]
    public async Task AutoMode_HostlessRoom_ElectsFallbackHost_AndYieldsWhenSlot0Joins()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
        hub.Start();

        long fakeNow = 10_000;
        long Clock() => Volatile.Read(ref fakeNow);

        SyncOptions MakeAutoOpts() => new()
        {
            Mode = SyncMode.Auto,
            Transport = SyncTransportKind.Relay,
            RelayUrl = hub.LoopbackUri.ToString(),
            AutoClaimHost = true
        };

        await using var peer1 = new SyncSessionManager(new LiteConfig { Sync = MakeAutoOpts() }, clockMs: Clock);
        await using var peer2 = new SyncSessionManager(new LiteConfig { Sync = MakeAutoOpts() }, clockMs: Clock);
        await using var slot0 = new SyncSessionManager(new LiteConfig { Sync = MakeAutoOpts() }, clockMs: Clock);

        RawHuntSnapshot MakeGroupSnap(float hp) => MakeHunt(808, 100, monsterHp: hp, deaths: 0,
            new RawPartyMemberState("RandomSosHost", Weapon.Greatsword, 4000, 0, false, true, 0f, 40f),
            new RawPartyMemberState("FriendOne", Weapon.Bow, 3000, 1, false, false, 0f, 40f),
            new RawPartyMemberState("FriendTwo", Weapon.Hammer, 2000, 2, false, false, 0f, 40f));

        await peer1.ApplyConfigAsync();
        await peer2.ApplyConfigAsync();
        await slot0.ApplyConfigAsync();

        peer1.OnLocalRawSnapshotCaptured(MakeGroupSnap(21000f), MakeCtx("FriendOne", 1));
        peer2.OnLocalRawSnapshotCaptured(MakeGroupSnap(22000f), MakeCtx("FriendTwo", 2));

        await WaitUntilAsync(() =>
            peer1.Status.State == SyncConnectionState.ConnectedAsClient
            && peer2.Status.State == SyncConnectionState.ConnectedAsClient
            && peer1.Status.PeerCount == 2
            && peer2.Status.PeerCount == 2
            && string.IsNullOrEmpty(peer1.Status.HostPeerId)
            && string.IsNullOrEmpty(peer2.Status.HostPeerId),
            message: "Peers did not join the same hostless Auto room.");

        // Advance past HostlessFallbackDelayMs (1500 ms) and trigger snapshot evaluation
        Interlocked.Add(ref fakeNow, 2000);
        peer1.OnLocalRawSnapshotCaptured(MakeGroupSnap(21000f), MakeCtx("FriendOne", 1));
        peer2.OnLocalRawSnapshotCaptured(MakeGroupSnap(22000f), MakeCtx("FriendTwo", 2));

        await WaitUntilAsync(() =>
            (peer1.Status.IsLocalHost && peer2.Status.UsingRemoteData)
            || (peer2.Status.IsLocalHost && peer1.Status.UsingRemoteData),
            message: "Hostless room did not deterministically elect a fallback host.");

        // Slot 0 joins with HunterPie.Lite; once connected, the next snapshot tick reclaims host from fallback peer
        slot0.OnLocalRawSnapshotCaptured(MakeGroupSnap(15555f), MakeCtx("RandomSosHost", 0));
        await WaitUntilAsync(() => slot0.Status.State is SyncConnectionState.ConnectedAsClient or SyncConnectionState.Hosting,
            message: "Slot 0 did not finish connecting to the Auto room.");
        if (!slot0.Status.IsLocalHost)
            slot0.OnLocalRawSnapshotCaptured(MakeGroupSnap(15555f), MakeCtx("RandomSosHost", 0));

        await WaitUntilAsync(() =>
            slot0.Status.IsLocalHost
            && peer1.Status.UsingRemoteData
            && peer2.Status.UsingRemoteData,
            message: "Slot 0 did not take over host from fallback peer.");

        // Keep timestamps fresh within staleness window and confirm both clients receive Slot 0's HP
        await WaitUntilAsync(() =>
            Math.Abs(peer1.MergeSnapshot(MakeGroupSnap(21000f), MakeCtx("FriendOne", 1)).Monsters[0].Health - 15555f) < 0.5f
            && Math.Abs(peer2.MergeSnapshot(MakeGroupSnap(22000f), MakeCtx("FriendTwo", 2)).Monsters[0].Health - 15555f) < 0.5f,
            message: "Clients did not receive Slot 0 authoritative monster HP.");
    }

    [TestMethod]
    public void SyncProtocol_Crowded7MonsterHunt_FitsWithin16KbLimit_AndSanitizesNaNAndBounds()
    {
        var monsters = new List<RawMonsterState>(7);
        for (int m = 0; m < 7; m++)
        {
            var parts = new List<RawPartState>(16);
            for (int p = 0; p < 16; p++)
                parts.Add(new RawPartState($"PART_{p}", p == 0 ? PartType.Severable : PartType.Breakable, 900f - (p * 10f), 1000f, 0, 1, false));

            var ailments = new List<RawAilmentState>(18);
            for (int a = 0; a < 18; a++)
                ailments.Add(new RawAilmentState($"AILMENT_{a}", a < 4 ? 120f : 0f, 300f, 0f, 15f, a == 0 ? 1 : 0, false));

            monsters.Add(new RawMonsterState(
                TargetKey: 2000 + m,
                MonsterId: 10 + m,
                Variant: VariantType.Tempered,
                Health: m == 0 ? 12000f : 25000f,
                MaxHealth: 25000f,
                CaptureThreshold: 0.2f,
                IsEnraged: m == 0,
                EnrageTimer: m == 0 ? 45f : 0f,
                EnrageMaxTimer: 90f,
                Crown: Crown.Gold,
                IsQuestTarget: m < 2,
                IsDeadOrCaptured: false,
                Parts: parts,
                Ailments: ailments));
        }

        var members = new[]
        {
            new RawPartyMemberState("Player1", Weapon.Greatsword, 12500, 0, false, true, 0f, 120f),
            new RawPartyMemberState("Player2", Weapon.Longsword, 10200, 1, false, false, 5f, 115f),
            new RawPartyMemberState("Player3", Weapon.Bow, 9800, 2, false, false, 15f, 100f),
            new RawPartyMemberState("Player4", Weapon.ChargeBlade, 8900, 3, false, false, 20f, 95f),
            new RawPartyMemberState("Olivia", Weapon.Hammer, 2100, 4, true, false, 0f, 110f)
        };

        var crowded = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 999,
            StageId: 100,
            Monsters: monsters,
            Party: new RawPartyState(true, 999, 100, 125f, false, 1, 3, members),
            TimestampMs: 5000);

        SyncWireEnvelope env = SyncProtocol.BuildStateEnvelopeWithinLimit(seq: 7, ts: 5000, crowded);
        byte[] bytes = SyncProtocol.Serialize(env);

        Assert.IsTrue(bytes.Length <= SyncProtocol.MaxMessageBytes, $"Payload was {bytes.Length} bytes, exceeding {SyncProtocol.MaxMessageBytes}.");
        Assert.IsTrue(SyncProtocol.TryDeserialize(bytes, out SyncWireEnvelope? roundTrip) && roundTrip?.State is not null);
        RawHuntSnapshot decoded = SyncProtocol.FromDto(roundTrip!.State!, 6000);
        Assert.IsTrue(decoded.Monsters.Count is >= 1 and <= SyncProtocol.MaxSyncMonsters);
        Assert.IsTrue(decoded.Monsters.Any(m => m.TargetKey == 2000 && m.IsQuestTarget), "Quest target monster must be prioritized.");
        Assert.AreEqual(5, decoded.Party.Members.Count);

        // Verify NaN / Infinity / control characters / extreme bounds are sanitized on inbound FromDto
        var hostileDto = new SyncRawStateDto
        {
            IsInHuntingZone = true,
            IsInQuest = true,
            QuestId = -5,
            StageId = 999999,
            Monsters =
            [
                new SyncMonsterDto
                {
                    TargetKey = 1,
                    MonsterId = 27,
                    Health = float.NaN,
                    MaxHealth = float.PositiveInfinity,
                    CaptureThreshold = float.NaN,
                    EnrageTimer = float.NegativeInfinity,
                    Parts = [new SyncPartDto { Id = "PART_HEAD\r\n", Current = float.NaN, Max = float.PositiveInfinity, Breaks = -3 }],
                    Ailments = [new SyncAilmentDto { Id = "AILMENT_STUN", BuildUp = float.NaN, MaxBuildUp = float.PositiveInfinity, Counter = 50000 }]
                }
            ],
            Party = new SyncPartyDto
            {
                CombatElapsedSec = float.NaN,
                QuestDeaths = -2,
                QuestMaxDeaths = 9999,
                Members = [new SyncPartyMemberDto { Name = "Bad\x07Name\n" + new string('X', 60), Damage = -500, Slot = 99, FirstHitOffsetSec = float.NaN }]
            }
        };

        RawHuntSnapshot sanitized = SyncProtocol.FromDto(hostileDto, 7000);
        Assert.AreEqual(0, sanitized.QuestId);
        Assert.AreEqual(0f, sanitized.Monsters[0].Health);
        Assert.AreEqual(0f, sanitized.Monsters[0].MaxHealth);
        Assert.AreEqual(0f, sanitized.Monsters[0].CaptureThreshold);
        Assert.AreEqual("PART_HEAD", sanitized.Monsters[0].Parts[0].Id);
        Assert.AreEqual(0f, sanitized.Monsters[0].Parts[0].Current);
        Assert.AreEqual(999, sanitized.Monsters[0].Ailments[0].Counter);
        Assert.AreEqual(0, sanitized.Party.Members[0].Damage);
        Assert.AreEqual(7, sanitized.Party.Members[0].Slot);
        Assert.IsTrue(sanitized.Party.Members[0].Name.Length <= 32);
        Assert.IsFalse(sanitized.Party.Members[0].Name.Contains('\n'));
    }

    [TestMethod]
    public async Task ManualRoom_SoloFriendInCamp_DoesNotStealHost_AndFailoverWorksOnHostDisconnect()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
        hub.Start();

        long fakeNow = 20_000;
        long Clock() => Volatile.Read(ref fakeNow);

        SyncOptions MakeManualOpts() => new()
        {
            Mode = SyncMode.ManualRoom,
            Transport = SyncTransportKind.Relay,
            RelayUrl = hub.LoopbackUri.ToString(),
            RoomCode = "MHW-CAMP",
            AutoClaimHost = true
        };

        await using var host = new SyncSessionManager(new LiteConfig { Sync = MakeManualOpts() }, clockMs: Clock);
        await using var friendInCamp = new SyncSessionManager(new LiteConfig { Sync = MakeManualOpts() }, clockMs: Clock);
        await using var friendTwo = new SyncSessionManager(new LiteConfig { Sync = MakeManualOpts() }, clockMs: Clock);

        RawHuntSnapshot hostHunt = MakeHunt(301, 100, monsterHp: 17500f, deaths: 0,
            new RawPartyMemberState("RealHost", Weapon.Greatsword, 5000, 0, false, true, 0f, 30f),
            new RawPartyMemberState("FriendTwo", Weapon.Bow, 3000, 1, false, false, 0f, 30f));

        // FriendInCamp is solo in base camp (IsInQuest=false, 1 human -> Slot 0!)
        RawHuntSnapshot campSnap = MakeHunt(0, 12, monsterHp: 0f, deaths: 0,
            new RawPartyMemberState("FriendInCamp", Weapon.Longsword, 0, 0, false, true, 0f, 0f)) with
        {
            IsInHuntingZone = false,
            Monsters = []
        };

        host.OnLocalRawSnapshotCaptured(hostHunt, MakeCtx("RealHost", 0));
        await host.ApplyConfigAsync();
        await WaitUntilAsync(() => host.Status.IsLocalHost, message: "RealHost did not claim host.");

        await friendInCamp.ApplyConfigAsync();
        await friendTwo.ApplyConfigAsync();
        await WaitUntilAsync(
            () => friendInCamp.Status.PeerCount == 3 && friendTwo.Status.PeerCount == 3,
            () => $"Peers did not reach PeerCount=3. host={host.Status}, friendInCamp={friendInCamp.Status}, friendTwo={friendTwo.Status}");

        // FriendInCamp sends multiple local solo snapshots (Slot 0) -> MUST NOT steal Host!
        friendInCamp.OnLocalRawSnapshotCaptured(campSnap, MakeCtx("FriendInCamp", 0, stageId: 12));
        Interlocked.Add(ref fakeNow, 3000);
        friendInCamp.OnLocalRawSnapshotCaptured(campSnap, MakeCtx("FriendInCamp", 0, stageId: 12));
        await Task.Delay(150);

        Assert.IsTrue(host.Status.IsLocalHost, "Solo friend in camp (Slot 0) must NOT steal Host in ManualRoom.");
        Assert.IsFalse(friendInCamp.Status.IsLocalHost);

        // Now RealHost disconnects -> remaining peers MUST failover and elect a new Host cleanly!
        await host.DisconnectAsync();
        await WaitUntilAsync(
            () => string.IsNullOrEmpty(friendInCamp.Status.HostPeerId) && friendInCamp.Status.PeerCount == 2
                && string.IsNullOrEmpty(friendTwo.Status.HostPeerId) && friendTwo.Status.PeerCount == 2,
            () => $"Remaining peers did not observe host disconnect. friendInCamp={friendInCamp.Status}, friendTwo={friendTwo.Status}");

        Interlocked.Add(ref fakeNow, 2500);
        friendInCamp.OnLocalRawSnapshotCaptured(campSnap, MakeCtx("FriendInCamp", 0, stageId: 12));
        friendTwo.OnLocalRawSnapshotCaptured(hostHunt, MakeCtx("FriendTwo", 1));

        await WaitUntilAsync(() => friendInCamp.Status.IsLocalHost || friendTwo.Status.IsLocalHost,
            message: "Remaining peers failed to elect a new Host after previous Host disconnected.");
    }

    [TestMethod]
    public async Task DirectHub_ConcurrentJoins_NeverDeliverStaleRoomSnapshot()
    {
        for (int round = 1; round <= 5; round++)
        {
            await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
            hub.Start();

            SyncOptions MakeOpts(bool autoClaimHost) => new()
            {
                Mode = SyncMode.ManualRoom,
                Transport = SyncTransportKind.Relay,
                RelayUrl = hub.LoopbackUri.ToString(),
                RoomCode = $"MHW-R{round:D3}",
                AutoClaimHost = autoClaimHost
            };

            await using var host = new SyncSessionManager(new LiteConfig { Sync = MakeOpts(autoClaimHost: true) });
            var clients = new SyncSessionManager[4];
            for (int i = 0; i < clients.Length; i++)
                clients[i] = new SyncSessionManager(new LiteConfig { Sync = MakeOpts(autoClaimHost: false) });

            try
            {
                RawHuntSnapshot hostHunt = MakeHunt(400 + round, 100, monsterHp: 18500f, deaths: 0,
                    new RawPartyMemberState("Host", Weapon.Greatsword, 4000, 0, false, true, 0f, 30f));
                host.OnLocalRawSnapshotCaptured(hostHunt, MakeCtx("Host", 0));
                await host.ApplyConfigAsync();
                await WaitUntilAsync(() => host.Status.IsLocalHost,
                    () => $"Round {round}: Host did not claim host. host={host.Status}");

                await Task.WhenAll(clients.Select(c => c.ApplyConfigAsync()));
                await WaitUntilAsync(
                    () => host.Status.PeerCount == 5 && clients.All(c => c.Status.PeerCount == 5 && c.Status.UsingRemoteData),
                    () => $"Round {round}: Concurrent join left stale room state. host={host.Status}, clients=[{string.Join(" | ", clients.Select(c => c.Status.ToString()))}]");
            }
            finally
            {
                for (int i = 0; i < clients.Length; i++)
                    await clients[i].DisposeAsync();
            }
        }
    }

    [TestMethod]
    public async Task DirectHub_RejectsBrowserOriginHeader_AntiCswsh()
    {
        await using var hub = new DirectWebSocketHub(IPAddress.Loopback, 0);
        hub.Start();

        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, hub.BoundPort);
        using var stream = tcp.GetStream();
        string req =
            "GET /ws HTTP/1.1\r\n" +
            $"Host: 127.0.0.1:{hub.BoundPort}\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Origin: https://evil.example.com\r\n" +
            "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
            "Sec-WebSocket-Version: 13\r\n\r\n";
        byte[] reqBytes = System.Text.Encoding.ASCII.GetBytes(req);
        await stream.WriteAsync(reqBytes);

        byte[] respBuf = new byte[256];
        int read = await stream.ReadAsync(respBuf);
        string resp = System.Text.Encoding.ASCII.GetString(respBuf, 0, read);
        StringAssert.StartsWith(resp, "HTTP/1.1 400", "Hub must reject browser Origin header to prevent CSWSH.");
    }

    [TestMethod]
    public void HybridSnapshotMerger_PreservesLocal_WhenHostAndClientAreInDifferentQuestsOrMaps()
    {
        RawHuntSnapshot local = MakeHunt(101, 100, monsterHp: 21000f, deaths: 0,
            new RawPartyMemberState("Client", Weapon.Bow, 1500, 1, false, false, 0f, 15f));
        RawHuntSnapshot remoteOtherQuest = MakeHunt(202, 100, monsterHp: 8000f, deaths: 2,
            new RawPartyMemberState("Host", Weapon.Greatsword, 9000, 0, false, true, 0f, 60f));
        RawHuntSnapshot remoteOtherMap = MakeHunt(0, 200, monsterHp: 9000f, deaths: 0,
            new RawPartyMemberState("Host", Weapon.Greatsword, 4000, 0, false, true, 0f, 40f));

        MergeResult diffQuest = HybridSnapshotMerger.Merge(
            local,
            MakeCtx("Client", 1, stageId: 100),
            new RemoteSyncState(remoteOtherQuest, "p1", "Host", 5000, 1),
            new SyncOptions(),
            nowMs: 5200);
        Assert.IsFalse(diffQuest.UsedRemoteMonsters);
        Assert.AreEqual(21000f, diffQuest.EffectiveSnapshot.Monsters[0].Health, 0.5f);

        MergeResult diffMap = HybridSnapshotMerger.Merge(
            local with { IsInQuest = false, QuestId = 0 },
            MakeCtx("Client", 1, stageId: 100),
            new RemoteSyncState(remoteOtherMap, "p1", "Host", 5000, 2),
            new SyncOptions(),
            nowMs: 5200);
        Assert.IsFalse(diffMap.UsedRemoteMonsters);
        Assert.AreEqual(21000f, diffMap.EffectiveSnapshot.Monsters[0].Health, 0.5f);
    }
}
