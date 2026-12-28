using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class SnapshotProjectorAndAutoRoomTests
{
    private static string GetLanguagesDir()
    {
        string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Languages");
        if (Directory.Exists(local))
            return local;

        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Localization", "localization"));
    }

    private static LocalClientContext CreateLocalContext(
        string localPlayerName = "HostPlayer",
        int localPlayerSlot = 0,
        Weapon localWeapon = Weapon.Greatsword,
        int lockedTargetKey = 0,
        int lockedMonsterId = 0,
        int inferredTargetKey = 0,
        int inferredMonsterId = 0,
        long timestampMs = 1000) => new(
        ConnectionState: BackendConnectionState.Attached,
        StatusDetail: "1.43.0.0",
        GameWindowHandle: IntPtr.Zero,
        IsGameFocused: true,
        IsInHuntingZone: true,
        IsGameUiOpen: false,
        StageId: 100,
        LocalPlayerName: localPlayerName,
        LocalPlayerSlot: localPlayerSlot,
        LocalWeapon: localWeapon,
        LockedMonsterTargetKey: lockedTargetKey,
        LockedMonsterId: lockedMonsterId,
        InferredMonsterTargetKey: inferredTargetKey,
        InferredMonsterId: inferredMonsterId,
        LastScanMicroseconds: 350,
        CacheHitPercent: 95f,
        SnapshotTimestampMs: timestampMs
    );

    [TestMethod]
    public void SnapshotProjector_LocalizesSameRawSnapshot_IndependentlyPerClientLanguage()
    {
        var raw = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 10203,
            StageId: 100,
            Monsters:
            [
                new RawMonsterState(
                    TargetKey: 5001,
                    MonsterId: 27,
                    Variant: VariantType.Tempered,
                    Health: 15000f,
                    MaxHealth: 30000f,
                    CaptureThreshold: 0.20f,
                    IsEnraged: true,
                    EnrageTimer: 30f,
                    EnrageMaxTimer: 60f,
                    Crown: Crown.Gold,
                    IsQuestTarget: true,
                    IsDeadOrCaptured: false,
                    Parts:
                    [
                        new RawPartState("PART_TAIL", PartType.Severable, 900f, 1800f, 0, 1, false),
                        new RawPartState("PART_L_FORELEG", PartType.Breakable, 200f, 1000f, 0, 1, false)
                    ],
                    Ailments:
                    [
                        new RawAilmentState("AILMENT_OFFSET", 100f, 201f, 0f, 0f, 1, false, LastHitDelta: 100f),
                        new RawAilmentState("AILMENT_PARALYSIS", 350f, 400f, 0f, 12f, 0, false)
                    ],
                    Weaknesses: [Element.Dragon, Element.Thunder],
                    FallbackName: "Arkveld"
                )
            ],
            Party: new RawPartyState(
                IsInQuest: true,
                QuestId: 10203,
                StageId: 100,
                CombatElapsedSec: 120f,
                IsCombatFrozen: false,
                QuestDeaths: 1,
                QuestMaxDeaths: 3,
                Members:
                [
                    new RawPartyMemberState("HostPlayer", Weapon.Greatsword, 10000, 0, false, true, 0f, 100f),
                    new RawPartyMemberState("ClientBow", Weapon.Bow, 8000, 1, false, false, 0f, 90f)
                ]
            ),
            TimestampMs: 1000
        );

        var esRepo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var enRepo = new LiteLocalizationRepository("en-us.xml", GetLanguagesDir());
        var esProjector = new SnapshotProjector(new LiteConfig(), esRepo);
        var enProjector = new SnapshotProjector(new LiteConfig(), enRepo);

        LocalClientContext local = CreateLocalContext(lockedTargetKey: 5001, lockedMonsterId: 27);
        OverlaySnapshot esSnap = esProjector.Project(raw, local);
        OverlaySnapshot enSnap = enProjector.Project(raw, local);

        Assert.AreEqual(1, esSnap.Monsters.Count);
        Assert.AreEqual(1, enSnap.Monsters.Count);

        MonsterSnapshot esMon = esSnap.Monsters[0];
        MonsterSnapshot enMon = enSnap.Monsters[0];

        Assert.AreNotEqual(esMon.Name, enMon.Name);
        Assert.AreEqual(esRepo.LocalizeMonsterName(27, VariantType.Tempered), esMon.Name);
        Assert.AreEqual(enRepo.LocalizeMonsterName(27, VariantType.Tempered), enMon.Name);

        Assert.AreEqual(esRepo.LocalizePart("PART_TAIL"), esMon.Parts[0].DisplayName);
        Assert.AreEqual(enRepo.LocalizePart("PART_TAIL"), enMon.Parts[0].DisplayName);
        Assert.AreEqual("Pata del. Izq.", esMon.Parts[1].DisplayName);
        Assert.AreNotEqual(esMon.Parts[1].DisplayName, enMon.Parts[1].DisplayName);

        Assert.AreEqual("Parry", esMon.Ailments.First(a => a.Id == "AILMENT_OFFSET").DisplayName);
        Assert.AreEqual("Parry (Offset)", enMon.Ailments.First(a => a.Id == "AILMENT_OFFSET").DisplayName);
        Assert.AreEqual("Parálisis", esMon.Ailments.First(a => a.Id == "AILMENT_PARALYSIS").DisplayName);
        Assert.AreEqual("Paralysis", enMon.Ailments.First(a => a.Id == "AILMENT_PARALYSIS").DisplayName);

        Assert.AreEqual("Gran Espada", esSnap.Damage.Members.First(m => m.Weapon == Weapon.Greatsword).WeaponName);
        Assert.AreEqual("GS", enSnap.Damage.Members.First(m => m.Weapon == Weapon.Greatsword).WeaponName);
        Assert.AreEqual("Arco", esSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).WeaponName);
        Assert.AreEqual("Bow", enSnap.Damage.Members.First(m => m.Weapon == Weapon.Bow).WeaponName);
    }

    [TestMethod]
    public void SnapshotProjector_AppliesClientLocalTargetFilter_Visibility_AndStickySlots()
    {
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());

        var mon1Parts = new[]
        {
            new RawPartState("PART_HEAD", PartType.Breakable, 400f, 1000f, 0, 1, false) // 40% HP
        };
        var mon1Ailments = new[]
        {
            new RawAilmentState("AILMENT_POISON", 100f, 300f, 0f, 20f, 0, false),
            new RawAilmentState("AILMENT_PARALYSIS", 0f, 300f, 0f, 12f, 0, false),
            new RawAilmentState("AILMENT_FLAYER_PL1", 80f, 200f, 0f, 0f, 0, false)
        };

        var rawTick1 = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: false,
            QuestId: 0,
            StageId: 100,
            Monsters:
            [
                new RawMonsterState(101, 27, VariantType.Normal, 20000f, 25000f, 0.2f, false, 0f, 0f, Crown.None, false, false, mon1Parts, mon1Ailments, [Element.Dragon], "Arkveld"),
                new RawMonsterState(202, 16, VariantType.Normal, 18000f, 20000f, 0.2f, false, 0f, 0f, Crown.None, false, false, [], [], [Element.Fire], "Doshaguma")
            ],
            Party: RawPartyState.Empty,
            TimestampMs: 1000
        );

        // Client A: LockOnOnly with different TargetKey (9999) -> falls back to MonsterId 27!
        // Also hides Flayer (default), BelowOneThird breakables (40% hidden), StickyOnceTriggered ailments
        var cfgA = new LiteConfig();
        cfgA.MonsterOptions.TargetFilter = MonsterTargetFilter.LockOnOnly;
        cfgA.MonsterOptions.BreakableVisibility = BreakableVisibilityMode.BelowOneThird;
        cfgA.MonsterOptions.AilmentVisibility = AilmentVisibilityMode.StickyOnceTriggered;
        var projA = new SnapshotProjector(cfgA, repo);

        OverlaySnapshot snapA1 = projA.Project(rawTick1, CreateLocalContext(lockedTargetKey: 9999, lockedMonsterId: 27, timestampMs: 1000));
        Assert.AreEqual(1, snapA1.Monsters.Count);
        Assert.AreEqual(27, snapA1.Monsters[0].Id);
        Assert.IsTrue(snapA1.Monsters[0].IsTargeted);
        Assert.AreEqual(0, snapA1.Monsters[0].Parts.Count, "40% HP breakable must stay hidden under BelowOneThird.");
        Assert.AreEqual(1, snapA1.Monsters[0].Ailments.Count);
        Assert.AreEqual("AILMENT_POISON", snapA1.Monsters[0].Ailments[0].Id);

        // Tick 2: Paralysis gets hit after Poison, and Poison decays to 0 -> Sticky slots MUST keep Poison first, Paralysis second!
        var rawTick2 = rawTick1 with
        {
            Monsters =
            [
                rawTick1.Monsters[0] with
                {
                    Ailments =
                    [
                        new RawAilmentState("AILMENT_POISON", 0f, 300f, 0f, 20f, 0, false),
                        new RawAilmentState("AILMENT_PARALYSIS", 150f, 300f, 0f, 12f, 0, false),
                        new RawAilmentState("AILMENT_FLAYER_PL1", 80f, 200f, 0f, 0f, 0, false)
                    ]
                },
                rawTick1.Monsters[1]
            ],
            TimestampMs = 2000
        };

        OverlaySnapshot snapA2 = projA.Project(rawTick2, CreateLocalContext(lockedTargetKey: 101, lockedMonsterId: 27, timestampMs: 2000));
        Assert.AreEqual(2, snapA2.Monsters[0].Ailments.Count);
        Assert.AreEqual("AILMENT_POISON", snapA2.Monsters[0].Ailments[0].Id);
        Assert.AreEqual("AILMENT_PARALYSIS", snapA2.Monsters[0].Ailments[1].Id);

        // Client B: All monsters, BelowHalf breakables (40% visible), Flayer ON, AlwaysShow ailments
        var cfgB = new LiteConfig();
        cfgB.MonsterOptions.TargetFilter = MonsterTargetFilter.All;
        cfgB.MonsterOptions.BreakableVisibility = BreakableVisibilityMode.BelowHalf;
        cfgB.MonsterOptions.AilmentVisibility = AilmentVisibilityMode.AlwaysShow;
        cfgB.MonsterOptions.SetAilmentEnabled("AILMENT_FLAYER", true);
        var projB = new SnapshotProjector(cfgB, repo);

        OverlaySnapshot snapB = projB.Project(rawTick1, CreateLocalContext(lockedTargetKey: 202, lockedMonsterId: 16, timestampMs: 1000));
        Assert.AreEqual(2, snapB.Monsters.Count);
        Assert.AreEqual(16, snapB.Monsters[0].Id, "Locked-on monster must sort first for Client B.");
        MonsterSnapshot mon27B = snapB.Monsters.First(m => m.Id == 27);
        Assert.AreEqual(1, mon27B.Parts.Count, "40% HP breakable must be visible under BelowHalf.");
        Assert.IsTrue(mon27B.Ailments.Any(a => a.Id == "AILMENT_FLAYER_PL1"));
        Assert.IsTrue(mon27B.Ailments.Any(a => a.Id == "AILMENT_PARALYSIS"));
    }

    [TestMethod]
    public void SnapshotProjector_RecalculatesIsMyself_ShowNpcMembers_AndTimerModeLocally()
    {
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var raw = new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 500,
            StageId: 100,
            Monsters: [],
            Party: new RawPartyState(
                IsInQuest: true,
                QuestId: 500,
                StageId: 100,
                CombatElapsedSec: 100f,
                IsCombatFrozen: false,
                QuestDeaths: 1,
                QuestMaxDeaths: 3,
                Members:
                [
                    new RawPartyMemberState("HostLeader", Weapon.Longsword, 6000, 0, false, true, FirstHitOffsetSec: 0f, ActiveCombatSec: 50f),
                    new RawPartyMemberState("FriendClient", Weapon.ChargeBlade, 4000, 1, false, false, FirstHitOffsetSec: 20f, ActiveCombatSec: 40f),
                    new RawPartyMemberState("Olivia", Weapon.Hammer, 2000, 2, true, false, FirstHitOffsetSec: 0f, ActiveCombatSec: 80f)
                ]
            ),
            TimestampMs: 5000
        );

        var cfgWithNpc = new LiteConfig();
        cfgWithNpc.DamageOptions.ShowNpcMembers = true;
        cfgWithNpc.DamageOptions.TimerMode = DpsTimerMode.FirstHitToDeath;
        var projWithNpc = new SnapshotProjector(cfgWithNpc, repo);

        LocalClientContext clientCtx = CreateLocalContext(localPlayerName: "friendclient", localPlayerSlot: 1);
        OverlaySnapshot snap1 = projWithNpc.Project(raw, clientCtx);

        Assert.AreEqual(12000, snap1.Damage.TotalDamage);
        Assert.AreEqual(3, snap1.Damage.Members.Count);
        Assert.IsFalse(snap1.Damage.Members.First(m => m.Name == "HostLeader").IsMyself);
        PartyMemberSnapshot client1 = snap1.Damage.Members.First(m => m.Name == "FriendClient");
        Assert.IsTrue(client1.IsMyself);
        Assert.AreEqual(4000f / 80f, client1.Dps, 0.01f, "FirstHitToDeath DPS must use CombatElapsedSec - FirstHitOffsetSec (100 - 20 = 80s).");
        Assert.AreEqual(4000f / 12000f, client1.Percentage, 0.001f);

        // Toggle NPCs off & switch to ActiveCombatOnly
        var cfgNoNpc = new LiteConfig();
        cfgNoNpc.DamageOptions.ShowNpcMembers = false;
        cfgNoNpc.DamageOptions.TimerMode = DpsTimerMode.ActiveCombatOnly;
        var projNoNpc = new SnapshotProjector(cfgNoNpc, repo);

        OverlaySnapshot snap2 = projNoNpc.Project(raw, clientCtx);
        Assert.AreEqual(10000, snap2.Damage.TotalDamage);
        Assert.AreEqual(2, snap2.Damage.Members.Count);
        PartyMemberSnapshot client2 = snap2.Damage.Members.First(m => m.Name == "FriendClient");
        Assert.IsTrue(client2.IsMyself);
        Assert.AreEqual(4000f / 40f, client2.Dps, 0.01f, "ActiveCombatOnly DPS must use ActiveCombatSec (40s).");
        Assert.AreEqual(4000f / 10000f, client2.Percentage, 0.001f);
    }

    [TestMethod]
    public void AutoRoomKeyCalculator_IsolatesGroups_StaysStableOnJoin_AndReturnsNullSolo()
    {
        // Solo player (1 human + 1 NPC) -> null (zero network traffic)
        var solo = new RawHuntSnapshot(
            true, true, 1001, 100, [],
            new RawPartyState(true, 1001, 100, 10f, false, 0, 3,
            [
                new RawPartyMemberState("Alice", Weapon.Bow, 500, 0, false, true, 0f, 10f),
                new RawPartyMemberState("Olivia", Weapon.Hammer, 200, 1, true, false, 0f, 10f)
            ]),
            1000);
        Assert.IsNull(AutoRoomKeyCalculator.TryCompute(solo, CreateLocalContext("Alice", 0)));

        // 2-player quest -> Host and Client compute identical roomId with opposite IsLocalLeader
        var duoQuest = solo with
        {
            Party = solo.Party with
            {
                Members =
                [
                    new RawPartyMemberState("Alice", Weapon.Bow, 500, 0, false, true, 0f, 10f),
                    new RawPartyMemberState("Bob", Weapon.Longsword, 400, 1, false, false, 0f, 10f)
                ]
            }
        };

        AutoRoomIdentity? hostRoom = AutoRoomKeyCalculator.TryCompute(duoQuest, CreateLocalContext("Alice", 0));
        AutoRoomIdentity? clientRoom = AutoRoomKeyCalculator.TryCompute(duoQuest, CreateLocalContext("Bob", 1));
        Assert.IsNotNull(hostRoom);
        Assert.IsNotNull(clientRoom);
        StringAssert.StartsWith(hostRoom.Value.RoomId, "auto:");
        Assert.AreEqual(21, hostRoom.Value.RoomId.Length, "auto: + 16 lowercase hex chars.");
        Assert.AreEqual(hostRoom.Value.RoomId, clientRoom.Value.RoomId);
        Assert.IsTrue(hostRoom.Value.IsLocalLeader);
        Assert.IsFalse(clientRoom.Value.IsLocalLeader);
        Assert.IsTrue(hostRoom.Value.IsQuestRoom);
        Assert.AreEqual(2, hostRoom.Value.HumanMemberCount);

        // 3rd & 4th player joining mid-quest -> roomId MUST remain unchanged!
        var fullQuest = duoQuest with
        {
            Party = duoQuest.Party with
            {
                Members =
                [
                    new RawPartyMemberState("  alice  ", Weapon.Bow, 500, 0, false, true, 0f, 10f),
                    new RawPartyMemberState("Bob", Weapon.Longsword, 400, 1, false, false, 0f, 10f),
                    new RawPartyMemberState("Carol", Weapon.Hammer, 300, 2, false, false, 0f, 5f),
                    new RawPartyMemberState("Dave", Weapon.Lance, 200, 3, false, false, 0f, 3f)
                ]
            }
        };
        AutoRoomIdentity? fullRoom = AutoRoomKeyCalculator.TryCompute(fullQuest, CreateLocalContext("Dave", 3));
        Assert.IsNotNull(fullRoom);
        Assert.AreEqual(hostRoom.Value.RoomId, fullRoom.Value.RoomId);
        Assert.AreEqual(4, fullRoom.Value.HumanMemberCount);
        Assert.IsFalse(fullRoom.Value.IsLocalLeader);

        // Different host on same QuestId & StageId -> isolated distinct roomId
        var otherGroupQuest = duoQuest with
        {
            Party = duoQuest.Party with
            {
                Members =
                [
                    new RawPartyMemberState("Zoe", Weapon.DualBlades, 500, 0, false, true, 0f, 10f),
                    new RawPartyMemberState("Max", Weapon.GunLance, 400, 1, false, false, 0f, 10f)
                ]
            }
        };
        AutoRoomIdentity? otherRoom = AutoRoomKeyCalculator.TryCompute(otherGroupQuest, CreateLocalContext("Zoe", 0));
        Assert.IsNotNull(otherRoom);
        Assert.AreNotEqual(hostRoom.Value.RoomId, otherRoom.Value.RoomId);

        // Open-world Link Party (IsInQuest = false, QuestId = 0) -> deterministic distinct roomId
        var openWorld = duoQuest with
        {
            IsInQuest = false,
            QuestId = 0,
            Party = duoQuest.Party with { IsInQuest = false, QuestId = 0 }
        };
        AutoRoomIdentity? owRoom = AutoRoomKeyCalculator.TryCompute(openWorld, CreateLocalContext("Bob", 1));
        Assert.IsNotNull(owRoom);
        Assert.IsFalse(owRoom.Value.IsQuestRoom);
        Assert.AreNotEqual(hostRoom.Value.RoomId, owRoom.Value.RoomId);
    }

    [TestMethod]
    public void SnapshotProjector_MountAlwaysPercent_AndParryPowerClashPercentInMultiplayer()
    {
        var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        var cfg = new LiteConfig();
        var mon = new RawMonsterState(
            TargetKey: 777,
            MonsterId: 27,
            Variant: VariantType.Normal,
            Health: 20000f,
            MaxHealth: 30000f,
            CaptureThreshold: 0.2f,
            IsEnraged: false,
            EnrageTimer: 0f,
            EnrageMaxTimer: 0f,
            Crown: Crown.None,
            IsQuestTarget: true,
            IsDeadOrCaptured: false,
            Parts: [],
            Ailments:
            [
                new RawAilmentState("AILMENT_MOUNT", 180f, 240f, 0f, 15f, 0, false, LastHitDelta: 60f),
                new RawAilmentState("AILMENT_OFFSET", 100f, 201f, 0f, 0f, 1, false, LastHitDelta: 100f),
                new RawAilmentState("AILMENT_POWERCLASH", 45f, 100f, 0f, 0f, 0, false, LastHitDelta: 0f, InferredProcDelta: 0f)
            ],
            Weaknesses: [Element.Dragon],
            FallbackName: "Arkveld"
        );

        // Solo hunt (1 human + 1 NPC)
        var soloRaw = new RawHuntSnapshot(
            true, true, 100, 100, [mon],
            new RawPartyState(true, 100, 100, 50f, false, 0, 3,
            [
                new RawPartyMemberState("SoloHunter", Weapon.Greatsword, 2000, 0, false, true, 0f, 50f),
                new RawPartyMemberState("Olivia", Weapon.Hammer, 500, 1, true, false, 0f, 50f)
            ]),
            1000);

        var soloProj = new SnapshotProjector(cfg, repo);
        OverlaySnapshot soloSnap = soloProj.Project(soloRaw, CreateLocalContext("SoloHunter", 0, Weapon.Greatsword, 777, 27));
        AilmentSnapshot soloMount = soloSnap.Monsters[0].Ailments.First(a => a.Id == "AILMENT_MOUNT");
        AilmentSnapshot soloParry = soloSnap.Monsters[0].Ailments.First(a => a.Id == "AILMENT_OFFSET");
        AilmentSnapshot soloClash = soloSnap.Monsters[0].Ailments.First(a => a.Id == "AILMENT_POWERCLASH");

        Assert.IsFalse(soloMount.IsHitCountMechanic, "Mount must ALWAYS display true % even in solo.");
        Assert.AreEqual(0f, soloMount.FallbackHitDelta, 0.01f);
        Assert.IsTrue(soloParry.IsHitCountMechanic, "Parry should use hit-count estimation in solo.");
        Assert.IsTrue(soloParry.AllowHitCountDisplay);
        Assert.AreEqual(2, soloParry.EstimatedHitsRemaining);
        Assert.IsTrue(soloClash.IsHitCountMechanic);
        Assert.AreEqual(0f, soloClash.FallbackHitDelta, 0.01f, "Uncalibrated Power Clash must NOT invent a 50f fallback.");
        Assert.AreEqual(0, soloClash.EstimatedHitsRemaining);

        // Multiplayer hunt (2 humans) -> ALL three switch to true % (AllowHitCountDisplay == false)
        var mpRaw = soloRaw with
        {
            Party = soloRaw.Party with
            {
                Members =
                [
                    new RawPartyMemberState("SoloHunter", Weapon.Greatsword, 2000, 0, false, true, 0f, 50f),
                    new RawPartyMemberState("FriendTwo", Weapon.Bow, 1800, 1, false, false, 0f, 50f)
                ]
            }
        };

        var mpProj = new SnapshotProjector(cfg, repo);
        OverlaySnapshot mpSnap = mpProj.Project(mpRaw, CreateLocalContext("SoloHunter", 0, Weapon.Greatsword, 777, 27));
        foreach (string id in new[] { "AILMENT_MOUNT", "AILMENT_OFFSET", "AILMENT_POWERCLASH" })
        {
            AilmentSnapshot ail = mpSnap.Monsters[0].Ailments.First(a => a.Id == id);
            Assert.IsFalse(ail.AllowHitCountDisplay, $"{id} must disable hit-count mode in multiplayer.");
            Assert.IsFalse(ail.IsHitCountMechanic, $"{id} must display true % in multiplayer.");
            Assert.AreEqual(0f, ail.FallbackHitDelta, 0.01f);
        }
    }
}
