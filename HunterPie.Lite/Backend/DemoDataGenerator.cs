using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Localization;

namespace HunterPie.Lite.Backend;

/// <summary>
/// Generates realistic live-updating Monster Hunter Wilds data for --demo mode showcasing:
/// - Fixed percentage status ailments with proc counters (Flash x2, Mount x1, Paralysis, Poison)
/// - Severable part with HP progress bar (Tail)
/// - Breakable parts <= 33% HP remaining as fixed percentage chips
/// - Thousands comma & decimal point formatting on large numbers
/// </summary>
public sealed class DemoDataGenerator
{
    private readonly LiteLocalizationRepository _loc;
    private readonly long _startMs = Environment.TickCount64;

    public DemoDataGenerator(LiteLocalizationRepository loc)
    {
        _loc = loc;
    }

    public OverlaySnapshot BuildSnapshot()
    {
        long nowMs = Environment.TickCount64;
        float elapsed = Math.Max(1f, (nowMs - _startMs) / 1000f);
        float cycle = (elapsed % 120f) / 120f;

        float arkveldMax = 28500f;
        float arkveldHp = Math.Max(850f, arkveldMax * (1f - (cycle * 0.88f)));
        bool arkveldEnraged = ((int)(elapsed / 18f) % 2) == 0;
        float enrageRemaining = arkveldEnraged ? 18f - (elapsed % 18f) : 0f;

        var arkveldParts = new List<PartSnapshot>
        {
            // Severable part (shows with HP bar)
            new("PART_TAIL", _loc.LocalizePart("PART_TAIL"), Math.Max(120f, 1800f - ((elapsed * 22f) % 1650f)), 1800f, 0, 1, false, PartType.Severable, nowMs),
            // Breakable parts <= 1/3 HP remaining (dedicated Parts block below States with full readable names)
            new("PART_L_FORELEG", _loc.LocalizePart("PART_L_FORELEG"), 285f, 1200f, 0, 1, false, PartType.Breakable, nowMs),
            new("PART_R_FORELEG", _loc.LocalizePart("PART_R_FORELEG"), 142f, 950f, 0, 1, false, PartType.Breakable, nowMs)
        };

        bool paraActive = ((int)(elapsed / 14f) % 3) == 1;
        var arkveldAilments = new List<AilmentSnapshot>
        {
            new("AILMENT_OFFSET", _loc.LocalizeAilment("AILMENT_OFFSET"),
                200f, 301f, 0f, 0f, 2, false, nowMs, LastHitDelta: 100f),
            new("AILMENT_MOUNT", _loc.LocalizeAilment("AILMENT_MOUNT"),
                120f, 420f, 0f, 15f, 1, false, nowMs, LastHitDelta: 100f),
            new("AILMENT_POWERCLASH", _loc.LocalizeAilment("AILMENT_POWERCLASH"),
                550f, 600f, 0f, 0f, 1, false, nowMs, LastHitDelta: 50f),
            new("AILMENT_FLASH", _loc.LocalizeAilment("AILMENT_FLASH"),
                0f, 200f, 0f, 8f, 2, false, nowMs, LastActiveDuration: 6f, InitialActiveDuration: 12f),
            new("AILMENT_PARALYSIS", _loc.LocalizeAilment("AILMENT_PARALYSIS"),
                paraActive ? 400f : 352f, 400f,
                paraActive ? 14f - (elapsed % 14f) : 0f, 14f,
                1, paraActive, nowMs),
            new("AILMENT_POISON", _loc.LocalizeAilment("AILMENT_POISON"),
                300f, 300f,
                Math.Max(0f, 20f - (elapsed % 25f)), 20f,
                2, (elapsed % 25f) < 20f, nowMs)
        };

        var monsters = new List<MonsterSnapshot>
        {
            new(
                Id: 27,
                Name: _loc.IsSpanish ? "Arkveld Curtido (Demo)" : "Tempered Arkveld (Demo)",
                Health: arkveldHp,
                MaxHealth: arkveldMax,
                CaptureThreshold: 0.20f,
                IsEnraged: arkveldEnraged,
                EnrageTimer: enrageRemaining,
                EnrageMaxTimer: 18f,
                Crown: Crown.Gold,
                IsTargeted: true,
                IsQuestTarget: true,
                Parts: arkveldParts,
                Ailments: arkveldAilments,
                Weaknesses: [Element.Dragon, Element.Thunder]
            )
        };

        float fightSeconds = Math.Max(1f, 320f + (elapsed % 300f));
        int d1 = (int)(fightSeconds * 112.4f);
        int d2 = (int)(fightSeconds * 94.8f);
        int d3 = (int)(fightSeconds * 78.2f);
        int d4 = (int)(fightSeconds * 41.5f);
        int total = Math.Max(1, d1 + d2 + d3 + d4);

        var members = new List<PartyMemberSnapshot>
        {
            new(_loc.IsSpanish ? "CazadorLocal_Pro" : "LocalHunter_Pro", Weapon.Longsword, _loc.LocalizeWeapon(Weapon.Longsword), d1, d1 / fightSeconds, (float)d1 / total, 0, true, false),
            new("Elena_BowMaster", Weapon.Bow, _loc.LocalizeWeapon(Weapon.Bow), d2, d2 / fightSeconds, (float)d2 / total, 1, false, false),
            new("Kaito", Weapon.ChargeBlade, _loc.LocalizeWeapon(Weapon.ChargeBlade), d3, d3 / fightSeconds, (float)d3 / total, 2, false, false),
            new("Olivia", Weapon.Hammer, _loc.LocalizeWeapon(Weapon.Hammer), d4, d4 / fightSeconds, (float)d4 / total, 3, false, true)
        };

        return new OverlaySnapshot(
            ConnectionState: BackendConnectionState.Demo,
            StatusDetail: "DEMO",
            GameWindowHandle: IntPtr.Zero,
            IsGameFocused: true,
            IsInHuntingZone: true,
            IsInQuest: true,
            IsGameUiOpen: false,
            Monsters: monsters,
            Damage: new DamageSnapshot(total, fightSeconds, 0, 3, members),
            LastScanMicroseconds: 420,
            CacheHitPercent: 94.2f,
            SnapshotTimestampMs: nowMs
        );
    }
}
