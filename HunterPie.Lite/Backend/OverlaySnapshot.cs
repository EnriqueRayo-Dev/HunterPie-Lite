using HunterPie.Core.Game.Enums;

namespace HunterPie.Lite.Backend;

public enum BackendConnectionState
{
    Waiting,
    Attached,
    Demo,
    AccessDenied,
    UnsupportedPatch
}

public sealed record PartSnapshot(
    string Id,
    string DisplayName,
    float Current,
    float Max,
    int Breaks,
    int MaxBreaks,
    bool IsFullyBroken,
    PartType Type,
    long LastChangedMs)
{
    public float Ratio => Max > 0.001f ? Math.Clamp(Current / Max, 0f, 1f) : 0f;
}

public sealed record AilmentSnapshot(
    string Id,
    string DisplayName,
    float BuildUp,
    float MaxBuildUp,
    float Timer,
    float MaxTimer,
    int Counter,
    bool IsActive,
    long LastChangedMs,
    float LastHitDelta = 0f,
    float FallbackHitDelta = 0f,
    bool IsAtResistanceCap = false,
    float LastActiveDuration = 0f,
    float InitialActiveDuration = 0f,
    bool AllowHitCountDisplay = true)
{
    public float Ratio => IsActive
        ? (MaxTimer > 0.001f ? Math.Clamp(Timer / MaxTimer, 0f, 1f) : 0f)
        : (MaxBuildUp > 0.001f ? Math.Clamp(BuildUp / MaxBuildUp, 0f, 1f) : 0f);

    /// <summary>True ONLY for Parry (Offset) and Power Clash when solo hit-count estimation is allowed. Mount always displays true %.</summary>
    public bool IsHitCountMechanic => AllowHitCountDisplay && Id is "AILMENT_OFFSET" or "AILMENT_POWERCLASH";

    /// <summary>True for Flash and Traps where practical usefulness is governed by shrinking active duration.</summary>
    public bool IsDurationDecayControl => Id is "AILMENT_FLASH" or "AILMENT_SHOCKTRAP" or "AILMENT_PITFALLTRAP" or "AILMENT_VINETRAP" or "AILMENT_FELYNETRAP";

    /// <summary>True when real measured duration for Flash/Traps has decayed to <= 4.5s or <= 40% of initial duration.</summary>
    public bool IsDurationDepleted => IsDurationDecayControl
        && Counter > 0
        && LastActiveDuration > 0.1f
        && (LastActiveDuration <= 4.5f || (InitialActiveDuration > 2f && LastActiveDuration <= InitialActiveDuration * 0.40f));

    /// <summary>True when remaining hits are estimated from a baseline before an intermediate partial hit is measured.</summary>
    public bool IsEstimatedHitCount => IsHitCountMechanic && LastHitDelta <= 0.1f && FallbackHitDelta > 0.1f;

    /// <summary>
    /// True when a status ailment or accumulated mechanic is right on the verge of triggering
    /// (has active buildup > 0 and either 1 hit remaining or >= 80% of threshold filled).
    /// </summary>
    public bool IsAlmostReady
    {
        get
        {
            if (IsActive || MaxBuildUp <= 0.1f || BuildUp <= 0.1f)
                return false;

            if (IsHitCountMechanic && EstimatedHitsRemaining == 1)
                return true;

            return (BuildUp / MaxBuildUp) >= 0.80f;
        }
    }

    /// <summary>Estimated number of remaining hits needed to trigger the effect (0 if not yet measurable).</summary>
    public int EstimatedHitsRemaining
    {
        get
        {
            float effectiveDelta = LastHitDelta > 0.1f ? LastHitDelta : FallbackHitDelta;
            if (IsActive || MaxBuildUp <= 0.1f || effectiveDelta <= 0.1f)
                return 0;

            float remaining = Math.Max(0f, MaxBuildUp - BuildUp);
            return remaining <= 0.1f ? 1 : (int)Math.Ceiling(remaining / effectiveDelta);
        }
    }
}

public sealed record MonsterSnapshot(
    int Id,
    string Name,
    float Health,
    float MaxHealth,
    float CaptureThreshold,
    bool IsEnraged,
    float EnrageTimer,
    float EnrageMaxTimer,
    Crown Crown,
    bool IsTargeted,
    bool IsQuestTarget,
    IReadOnlyList<PartSnapshot> Parts,
    IReadOnlyList<AilmentSnapshot> Ailments,
    IReadOnlyList<Element>? Weaknesses = null)
{
    public float HealthRatio => MaxHealth > 0.001f ? Math.Clamp(Health / MaxHealth, 0f, 1f) : 0f;
    public bool IsCapturable => CaptureThreshold > 0.001f && MaxHealth > 0.001f && HealthRatio <= CaptureThreshold && Health > 0f;
}

public sealed record PartyMemberSnapshot(
    string Name,
    Weapon Weapon,
    string WeaponName,
    int Damage,
    float Dps,
    float Percentage,
    int Slot,
    bool IsMyself,
    bool IsNpc,
    int HunterRank = 0,
    int? Affinity = null,
    PlayerPlatform Platform = PlayerPlatform.Unknown);

public sealed record DamageSnapshot(
    int TotalDamage,
    float ElapsedSeconds,
    int QuestDeaths,
    int QuestMaxDeaths,
    IReadOnlyList<PartyMemberSnapshot> Members);

public sealed record OverlaySnapshot(
    BackendConnectionState ConnectionState,
    string StatusDetail,
    nint GameWindowHandle,
    bool IsGameFocused,
    bool IsInHuntingZone,
    bool IsInQuest,
    bool IsGameUiOpen,
    IReadOnlyList<MonsterSnapshot> Monsters,
    DamageSnapshot Damage,
    long LastScanMicroseconds,
    float CacheHitPercent,
    long SnapshotTimestampMs)
{
    public static OverlaySnapshot Empty { get; } = new(
        ConnectionState: BackendConnectionState.Waiting,
        StatusDetail: string.Empty,
        GameWindowHandle: IntPtr.Zero,
        IsGameFocused: false,
        IsInHuntingZone: false,
        IsInQuest: false,
        IsGameUiOpen: false,
        Monsters: Array.Empty<MonsterSnapshot>(),
        Damage: new DamageSnapshot(0, 0f, 0, 0, Array.Empty<PartyMemberSnapshot>()),
        LastScanMicroseconds: 0,
        CacheHitPercent: 0f,
        SnapshotTimestampMs: 0
    );
}
