using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;

namespace HunterPie.Lite.Backend;

/// <summary>
/// Unlocalized, unfiltered raw state of a monster part suitable for local projection or Host -> Client sync.
/// </summary>
public sealed record RawPartState(
    string Id,
    PartType Type,
    float Current,
    float Max,
    int Breaks,
    int MaxBreaks,
    bool IsFullyBroken);

/// <summary>
/// Unlocalized, unfiltered raw state of a monster ailment/mechanic suitable for local projection or Host -> Client sync.
/// </summary>
public sealed record RawAilmentState(
    string Id,
    float BuildUp,
    float MaxBuildUp,
    float Timer,
    float MaxTimer,
    int Counter,
    bool IsActive,
    float LastHitDelta = 0f,
    float InferredProcDelta = 0f,
    bool IsAtResistanceCap = false,
    float LastActiveDuration = 0f,
    float InitialActiveDuration = 0f);

/// <summary>
/// Unlocalized, unfiltered raw monster snapshot emitted by WildsBackendHost or received from a remote Host.
/// </summary>
public sealed record RawMonsterState(
    int TargetKey,
    int MonsterId,
    VariantType Variant,
    float Health,
    float MaxHealth,
    float CaptureThreshold,
    bool IsEnraged,
    float EnrageTimer,
    float EnrageMaxTimer,
    Crown Crown,
    bool IsQuestTarget,
    bool IsDeadOrCaptured,
    IReadOnlyList<RawPartState> Parts,
    IReadOnlyList<RawAilmentState> Ailments,
    IReadOnlyList<Element>? Weaknesses = null,
    string? FallbackName = null);

/// <summary>
/// Unlocalized raw party member damage &amp; timing entry.
/// IsMyself is intentionally NOT stored here — it is always computed locally per client in SnapshotProjector.
/// </summary>
public sealed record RawPartyMemberState(
    string Name,
    Weapon Weapon,
    int Damage,
    int Slot,
    bool IsNpc,
    bool IsQuestLeader,
    float FirstHitOffsetSec,
    float ActiveCombatSec,
    int HunterRank = 0,
    int? Affinity = null,
    PlayerPlatform Platform = PlayerPlatform.Unknown);

/// <summary>
/// Unlocalized raw party/quest combat state.
/// </summary>
public sealed record RawPartyState(
    bool IsInQuest,
    int QuestId,
    int StageId,
    float CombatElapsedSec,
    bool IsCombatFrozen,
    int QuestDeaths,
    int QuestMaxDeaths,
    IReadOnlyList<RawPartyMemberState> Members)
{
    public static RawPartyState Empty { get; } = new(
        IsInQuest: false,
        QuestId: 0,
        StageId: -1,
        CombatElapsedSec: 0f,
        IsCombatFrozen: false,
        QuestDeaths: 0,
        QuestMaxDeaths: 0,
        Members: Array.Empty<RawPartyMemberState>());
}

/// <summary>
/// Neutral, unlocalized, unfiltered hunt snapshot used as the single data contract for local rendering and v2 sync.
/// </summary>
public sealed record RawHuntSnapshot(
    bool IsInHuntingZone,
    bool IsInQuest,
    int QuestId,
    int StageId,
    IReadOnlyList<RawMonsterState> Monsters,
    RawPartyState Party,
    long TimestampMs)
{
    public static RawHuntSnapshot Empty { get; } = new(
        IsInHuntingZone: false,
        IsInQuest: false,
        QuestId: 0,
        StageId: -1,
        Monsters: Array.Empty<RawMonsterState>(),
        Party: RawPartyState.Empty,
        TimestampMs: 0);
}

/// <summary>
/// Strictly local client context that is never transmitted over the network.
/// </summary>
public sealed record LocalClientContext(
    BackendConnectionState ConnectionState,
    string StatusDetail,
    nint GameWindowHandle,
    bool IsGameFocused,
    bool IsInHuntingZone,
    bool IsGameUiOpen,
    int StageId,
    string LocalPlayerName,
    int LocalPlayerSlot,
    Weapon LocalWeapon,
    int LockedMonsterTargetKey,
    int LockedMonsterId,
    int InferredMonsterTargetKey,
    int InferredMonsterId,
    long LastScanMicroseconds,
    float CacheHitPercent,
    long SnapshotTimestampMs)
{
    public bool IsLocalQuestLeader => LocalPlayerSlot == 0 && !string.IsNullOrWhiteSpace(LocalPlayerName);
}
