using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Localization;

namespace HunterPie.Lite.Backend;

/// <summary>
/// Generates realistic live-updating Monster Hunter Wilds data for --demo mode showcasing:
/// - RawHuntSnapshot + LocalClientContext pipeline so Demo Mode supports client filters &amp; Host->Client Sync testing
/// - Severable part with HP progress bar (Tail) &amp; breakable parts &lt;= 33% HP remaining
/// - Status ailments &amp; mechanics (Parry, Mount, Power Clash, Flash, Paralysis, Poison)
/// </summary>
public sealed class DemoDataGenerator
{
    private readonly LiteLocalizationRepository _loc;
    private readonly long _startMs = Environment.TickCount64;

    public DemoDataGenerator(LiteLocalizationRepository loc)
    {
        _loc = loc;
    }

    public RawHuntSnapshot BuildRawSnapshot(out LocalClientContext localContext)
    {
        long nowMs = Environment.TickCount64;
        float elapsed = Math.Max(1f, (nowMs - _startMs) / 1000f);
        float cycle = (elapsed % 120f) / 120f;

        float arkveldMax = 28500f;
        float arkveldHp = Math.Max(850f, arkveldMax * (1f - (cycle * 0.88f)));
        bool arkveldEnraged = ((int)(elapsed / 18f) % 2) == 0;
        float enrageRemaining = arkveldEnraged ? 18f - (elapsed % 18f) : 0f;

        var arkveldParts = new List<RawPartState>
        {
            new("PART_TAIL", PartType.Severable, Math.Max(120f, 1800f - ((elapsed * 22f) % 1650f)), 1800f, 0, 1, false),
            new("PART_L_FORELEG", PartType.Breakable, 285f, 1200f, 0, 1, false),
            new("PART_R_FORELEG", PartType.Breakable, 142f, 950f, 0, 1, false)
        };

        bool paraActive = ((int)(elapsed / 14f) % 3) == 1;
        var arkveldAilments = new List<RawAilmentState>
        {
            new("AILMENT_OFFSET", 200f, 301f, 0f, 0f, 2, false, LastHitDelta: 100f),
            new("AILMENT_MOUNT", 180f, 240f, 0f, 15f, 1, false, LastHitDelta: 60f),
            new("AILMENT_POWERCLASH", 550f, 600f, 0f, 0f, 1, false, LastHitDelta: 50f),
            new("AILMENT_FLASH", 0f, 200f, 0f, 8f, 2, false, LastActiveDuration: 6f, InitialActiveDuration: 12f),
            new("AILMENT_PARALYSIS", paraActive ? 400f : 352f, 400f, paraActive ? 14f - (elapsed % 14f) : 0f, 14f, 1, paraActive),
            new("AILMENT_POISON", 300f, 300f, Math.Max(0f, 20f - (elapsed % 25f)), 20f, 2, (elapsed % 25f) < 20f)
        };

        var monsters = new List<RawMonsterState>
        {
            new(
                TargetKey: 9001,
                MonsterId: 27,
                Variant: VariantType.Tempered,
                Health: arkveldHp,
                MaxHealth: arkveldMax,
                CaptureThreshold: 0.20f,
                IsEnraged: arkveldEnraged,
                EnrageTimer: enrageRemaining,
                EnrageMaxTimer: 18f,
                Crown: Crown.Gold,
                IsQuestTarget: true,
                IsDeadOrCaptured: false,
                Parts: arkveldParts,
                Ailments: arkveldAilments,
                Weaknesses: [Element.Dragon, Element.Thunder],
                FallbackName: _loc.IsSpanish ? "Arkveld Curtido (Demo)" : "Tempered Arkveld (Demo)"
            )
        };

        float fightSeconds = Math.Max(1f, 320f + (elapsed % 300f));
        int d1 = (int)(fightSeconds * 112.4f);
        int d2 = (int)(fightSeconds * 94.8f);
        int d3 = (int)(fightSeconds * 78.2f);
        int d4 = (int)(fightSeconds * 41.5f);
        string localName = _loc.IsSpanish ? "CazadorLocal_Pro" : "LocalHunter_Pro";

        var members = new List<RawPartyMemberState>
        {
            new(localName, Weapon.Longsword, d1, 0, false, true, 0f, fightSeconds * 0.90f, HunterRank: 142, Affinity: 65, Platform: PlayerPlatform.Steam),
            new("Elena_BowMaster", Weapon.Bow, d2, 1, false, false, 0f, fightSeconds * 0.85f, HunterRank: 98, Affinity: 100, Platform: PlayerPlatform.PlayStation),
            new("Kaito", Weapon.ChargeBlade, d3, 2, false, false, 0f, fightSeconds * 0.80f, HunterRank: 64, Affinity: -15, Platform: PlayerPlatform.Xbox),
            new("Olivia", Weapon.Hammer, d4, 3, true, false, 0f, fightSeconds * 0.92f, HunterRank: 0, Affinity: null, Platform: PlayerPlatform.Unknown)
        };

        localContext = new LocalClientContext(
            ConnectionState: BackendConnectionState.Demo,
            StatusDetail: "DEMO",
            GameWindowHandle: IntPtr.Zero,
            IsGameFocused: true,
            IsInHuntingZone: true,
            IsGameUiOpen: false,
            StageId: 100,
            LocalPlayerName: localName,
            LocalPlayerSlot: 0,
            LocalWeapon: Weapon.Longsword,
            LockedMonsterTargetKey: 9001,
            LockedMonsterId: 27,
            InferredMonsterTargetKey: 9001,
            InferredMonsterId: 27,
            LastScanMicroseconds: 420,
            CacheHitPercent: 94.2f,
            SnapshotTimestampMs: nowMs
        );

        return new RawHuntSnapshot(
            IsInHuntingZone: true,
            IsInQuest: true,
            QuestId: 90001,
            StageId: 100,
            Monsters: monsters,
            Party: new RawPartyState(
                IsInQuest: true,
                QuestId: 90001,
                StageId: 100,
                CombatElapsedSec: fightSeconds,
                IsCombatFrozen: false,
                QuestDeaths: 0,
                QuestMaxDeaths: 3,
                Members: members
            ),
            TimestampMs: nowMs
        );
    }

    public OverlaySnapshot BuildSnapshot()
    {
        RawHuntSnapshot raw = BuildRawSnapshot(out LocalClientContext localCtx);
        var projector = new SnapshotProjector(new Config.LiteConfig(), _loc);
        return projector.Project(raw, localCtx);
    }
}
