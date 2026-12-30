using HunterPie.Core.Client.Configuration.Enums;
using HunterPie.Core.Game.Data.Repository;
using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;

namespace HunterPie.Lite.Backend;

/// <summary>
/// Projects a neutral RawHuntSnapshot + strictly local LocalClientContext into a localized,
/// filtered OverlaySnapshot honoring each client's own language, filters, sticky pill order,
/// DPS timer mode, and IsMyself highlight.
/// </summary>
public sealed class SnapshotProjector
{
    private const float BreakableVisibleThreshold = (1f / 3f) + 0.002f;
    private const int MaxTrackedMonsterMemories = 128;

    /// <summary>
    /// Tracks first-seen pill slot order per stable monster instance key so once an ailment or breakable part
    /// appears on screen it keeps its exact position for both local and remotely synced monsters.
    /// </summary>
    private sealed class MonsterSlotMemory
    {
        public Dictionary<string, int> AilmentSlots { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> PartSlots { get; } = new(StringComparer.Ordinal);
        public int NextAilmentSlot;
        public int NextPartSlot;
    }

    private static readonly Dictionary<string, int> AilmentFixedOrder = new(StringComparer.Ordinal)
    {
        ["AILMENT_OFFSET"] = 1,
        ["AILMENT_MOUNT"] = 2,
        ["AILMENT_POWERCLASH"] = 3,
        ["AILMENT_SHOCKTRAP"] = 4,
        ["AILMENT_PITFALLTRAP"] = 5,
        ["AILMENT_VINETRAP"] = 6,
        ["AILMENT_FELYNETRAP"] = 7,
        ["AILMENT_FLASH"] = 8,
        ["AILMENT_PARALYSIS"] = 9,
        ["AILMENT_STUN"] = 10,
        ["AILMENT_SLEEP"] = 11,
        ["AILMENT_POISON"] = 12,
        ["AILMENT_BLAST"] = 13,
        ["AILMENT_EXHAUST"] = 14,
        ["AILMENT_TRANQUILIZE"] = 15,
        ["AILMENT_CONVERT_ELEMENT"] = 16,
        ["AILMENT_FLAYER_PL1"] = 17,
        ["AILMENT_FLAYER_PL2"] = 18,
        ["AILMENT_FLAYER_PL3"] = 19,
        ["AILMENT_FLAYER_PL4"] = 20
    };

    private readonly LiteConfig _config;
    private readonly LiteLocalizationRepository _localization;
    private readonly object _stateLock = new();
    private readonly Dictionary<long, MonsterSlotMemory> _monsterSlotMemories = new();
    private readonly Dictionary<string, (float val, int count, long lastMs)> _activityTracker = new(StringComparer.Ordinal);

    public SnapshotProjector(LiteConfig config, LiteLocalizationRepository localization)
    {
        _config = config;
        _localization = localization;
    }

    public void ClearTransientState()
    {
        lock (_stateLock)
        {
            _monsterSlotMemories.Clear();
            _activityTracker.Clear();
        }
    }

    public OverlaySnapshot Project(RawHuntSnapshot raw, LocalClientContext local)
    {
        long nowMs = local.SnapshotTimestampMs > 0 ? local.SnapshotTimestampMs : Environment.TickCount64;

        List<MonsterSnapshot> monsters = BuildFilteredMonsters(raw, local, nowMs);
        DamageSnapshot damage = BuildDamageSnapshot(raw.Party, local);

        return new OverlaySnapshot(
            ConnectionState: local.ConnectionState,
            StatusDetail: local.StatusDetail,
            GameWindowHandle: local.GameWindowHandle,
            IsGameFocused: local.IsGameFocused,
            IsInHuntingZone: local.IsInHuntingZone || raw.IsInHuntingZone,
            IsInQuest: raw.IsInQuest,
            IsGameUiOpen: local.IsGameUiOpen,
            Monsters: monsters,
            Damage: damage,
            LastScanMicroseconds: local.LastScanMicroseconds,
            CacheHitPercent: local.CacheHitPercent,
            SnapshotTimestampMs: nowMs
        );
    }

    private List<MonsterSnapshot> BuildFilteredMonsters(RawHuntSnapshot raw, LocalClientContext local, long nowMs)
    {
        if (raw.Monsters.Count == 0)
            return [];

        var alive = new List<RawMonsterState>(raw.Monsters.Count);
        for (int i = 0; i < raw.Monsters.Count; i++)
        {
            RawMonsterState m = raw.Monsters[i];
            if (m.IsDeadOrCaptured || m.MaxHealth <= 1f || m.Health <= 0f)
                continue;
            alive.Add(m);
        }

        if (alive.Count == 0)
            return [];

        bool hasExactLockMatch = false;
        bool hasExactInferMatch = false;
        for (int i = 0; i < alive.Count; i++)
        {
            if (local.LockedMonsterTargetKey != 0 && alive[i].TargetKey == local.LockedMonsterTargetKey)
                hasExactLockMatch = true;
            if (local.InferredMonsterTargetKey != 0 && alive[i].TargetKey == local.InferredMonsterTargetKey)
                hasExactInferMatch = true;
        }

        var evaluated = new List<(RawMonsterState monster, bool isLockedOn, bool isQuestTarget, bool isInferred)>(alive.Count);
        for (int i = 0; i < alive.Count; i++)
        {
            RawMonsterState m = alive[i];
            bool isLockedOn = hasExactLockMatch
                ? m.TargetKey == local.LockedMonsterTargetKey
                : (local.LockedMonsterId > 0 && m.MonsterId == local.LockedMonsterId);

            bool isInferred = hasExactInferMatch
                ? m.TargetKey == local.InferredMonsterTargetKey
                : (local.InferredMonsterId > 0 && m.MonsterId == local.InferredMonsterId);

            evaluated.Add((m, isLockedOn, m.IsQuestTarget, isInferred));
        }

        var selected = new List<(RawMonsterState monster, bool isLockedOn, bool isQuestTarget)>(3);
        MonsterTargetFilter filter = _config.MonsterOptions.TargetFilter;

        switch (filter)
        {
            case MonsterTargetFilter.LockOnOnly:
                foreach (var entry in evaluated)
                {
                    if (entry.isLockedOn)
                        selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                }
                break;

            case MonsterTargetFilter.MarkedAndQuest:
                foreach (var entry in evaluated)
                {
                    if (entry.isLockedOn)
                        selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                }

                if (selected.Count == 0 && raw.IsInQuest)
                {
                    foreach (var entry in evaluated)
                    {
                        if (entry.isQuestTarget)
                            selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                    }
                }

                if (selected.Count == 0)
                {
                    foreach (var entry in evaluated)
                    {
                        bool damaged = entry.monster.Health < entry.monster.MaxHealth - 1f;
                        if (entry.isInferred && damaged)
                        {
                            selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                            break;
                        }
                    }
                }
                break;

            case MonsterTargetFilter.AutoInfer:
                foreach (var entry in evaluated)
                {
                    if (entry.isLockedOn)
                        selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                }
                if (selected.Count == 0)
                {
                    foreach (var entry in evaluated)
                    {
                        if (entry.isInferred)
                        {
                            selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                            break;
                        }
                    }
                }
                break;

            case MonsterTargetFilter.All:
            default:
                foreach (var entry in evaluated)
                    selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                break;
        }

        if (selected.Count == 0)
            return [];

        int humanCount = 0;
        for (int i = 0; i < raw.Party.Members.Count; i++)
        {
            if (!raw.Party.Members[i].IsNpc)
                humanCount++;
        }
        bool allowHitCountDisplay = humanCount <= 1;

        var snapshots = new List<MonsterSnapshot>(selected.Count);
        lock (_stateLock)
        {
            if (_monsterSlotMemories.Count > MaxTrackedMonsterMemories)
            {
                _monsterSlotMemories.Clear();
                _activityTracker.Clear();
            }

            foreach (var (monster, isLockedOn, isQuestTarget) in selected)
            {
                long instanceKey = ComputeMonsterInstanceKey(monster);
                if (!_monsterSlotMemories.TryGetValue(instanceKey, out MonsterSlotMemory? slotMemory))
                {
                    slotMemory = new MonsterSlotMemory();
                    _monsterSlotMemories[instanceKey] = slotMemory;
                }

                string monsterName = _localization.LocalizeMonsterName(monster.MonsterId, monster.Variant);
                if (monsterName.StartsWith("Unknown [id:", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(monster.FallbackName))
                    monsterName = monster.FallbackName;

                IReadOnlyList<Element> weaknesses = monster.Weaknesses is { Count: > 0 }
                    ? monster.Weaknesses
                    : TryResolveWeaknesses(monster.MonsterId);

                snapshots.Add(new MonsterSnapshot(
                    Id: monster.MonsterId,
                    Name: monsterName,
                    Health: Math.Max(0f, monster.Health),
                    MaxHealth: monster.MaxHealth,
                    CaptureThreshold: monster.CaptureThreshold,
                    IsEnraged: monster.IsEnraged,
                    EnrageTimer: monster.EnrageTimer,
                    EnrageMaxTimer: monster.EnrageMaxTimer,
                    Crown: monster.Crown,
                    IsTargeted: isLockedOn,
                    IsQuestTarget: isQuestTarget,
                    Parts: BuildPartSnapshotsUnsafe(monster, instanceKey, slotMemory, nowMs),
                    Ailments: BuildAilmentSnapshotsUnsafe(monster, instanceKey, slotMemory, local.LocalWeapon, allowHitCountDisplay, nowMs),
                    Weaknesses: weaknesses
                ));
            }
        }

        snapshots.Sort(static (a, b) =>
        {
            int t = b.IsTargeted.CompareTo(a.IsTargeted);
            if (t != 0) return t;
            int q = b.IsQuestTarget.CompareTo(a.IsQuestTarget);
            return q != 0 ? q : b.MaxHealth.CompareTo(a.MaxHealth);
        });

        return snapshots;
    }

    private List<PartSnapshot> BuildPartSnapshotsUnsafe(
        RawMonsterState monster,
        long instanceKey,
        MonsterSlotMemory slotMemory,
        long nowMs)
    {
        MonsterWidgetOptions opts = _config.MonsterOptions;
        if (!opts.ShowParts || (!opts.ShowSeverableParts && !opts.ShowBreakableParts))
            return [];

        IReadOnlyList<RawPartState> source = monster.Parts;
        var severables = new List<PartSnapshot>(4);
        var breakables = new List<(PartSnapshot snap, int slot)>(Math.Min(source.Count, 16));

        for (int idx = 0; idx < source.Count; idx++)
        {
            RawPartState part = source[idx];
            int maxBreaks = part.MaxBreaks;
            bool isFullyBroken = part.IsFullyBroken;

            if (part.Type == PartType.Severable && opts.ShowSeverableParts)
            {
                float max = part.Max;
                float current = part.Current;
                bool severed = isFullyBroken || (max > 0.5f && current <= 0.1f && part.Breaks > 0);
                if (max > 0.5f && (!severed || !opts.HideBrokenParts))
                {
                    float remainingRatio = severed ? 0f : Math.Clamp(current / max, 0f, 1f);
                    bool passesVisibility = severed || opts.SeverableVisibility switch
                    {
                        SeverableVisibilityMode.OnFirstDamage => remainingRatio < 0.999f,
                        SeverableVisibilityMode.BelowHalf => remainingRatio <= 0.502f,
                        SeverableVisibilityMode.BelowOneThird => remainingRatio <= BreakableVisibleThreshold,
                        _ => true
                    };

                    if (passesVisibility)
                    {
                        string trackKey = $"P:{instanceKey}:{idx}:{part.Id}";
                        long lastChanged = TrackActivityUnsafe(trackKey, current, part.Breaks, nowMs);
                        if (opts.AutoHideInactiveParts && !severed && (nowMs - lastChanged) > 20_000)
                            continue;

                        severables.Add(new PartSnapshot(
                            Id: part.Id,
                            DisplayName: _localization.LocalizePart(part.Id),
                            Current: severed ? 0f : Math.Max(0f, current),
                            Max: max,
                            Breaks: part.Breaks,
                            MaxBreaks: maxBreaks,
                            IsFullyBroken: severed,
                            Type: PartType.Severable,
                            LastChangedMs: lastChanged
                        ));
                    }
                }
            }
            else if (part.Type == PartType.Breakable && opts.ShowBreakableParts)
            {
                float max = part.Max;
                float current = part.Current;
                bool broken = isFullyBroken || (max > 0.5f && current <= 0.1f && part.Breaks > 0);
                if (max > 0.5f && (!broken || !opts.HideBrokenParts))
                {
                    float remainingRatio = broken ? 0f : Math.Clamp(current / max, 0f, 1f);
                    bool passesVisibility = broken || opts.BreakableVisibility switch
                    {
                        BreakableVisibilityMode.BelowHalf => remainingRatio <= 0.502f,
                        BreakableVisibilityMode.OnFirstDamage => remainingRatio < 0.999f,
                        BreakableVisibilityMode.AlwaysShow => true,
                        _ => remainingRatio <= BreakableVisibleThreshold
                    };

                    if (passesVisibility)
                    {
                        string trackKey = $"P:{instanceKey}:{idx}:{part.Id}";
                        long lastChanged = TrackActivityUnsafe(trackKey, current, part.Breaks, nowMs);
                        if (opts.AutoHideInactiveParts && !broken && (nowMs - lastChanged) > 20_000)
                            continue;

                        string partSlotKey = $"{idx}:{part.Id}";
                        if (!slotMemory.PartSlots.TryGetValue(partSlotKey, out int slot))
                        {
                            slot = slotMemory.NextPartSlot++;
                            slotMemory.PartSlots[partSlotKey] = slot;
                        }

                        breakables.Add((new PartSnapshot(
                            Id: part.Id,
                            DisplayName: _localization.LocalizePart(part.Id),
                            Current: broken ? 0f : Math.Max(0f, current),
                            Max: max,
                            Breaks: part.Breaks,
                            MaxBreaks: maxBreaks,
                            IsFullyBroken: broken,
                            Type: PartType.Breakable,
                            LastChangedMs: lastChanged
                        ), slot));
                    }
                }
            }
        }

        breakables.Sort(static (a, b) => a.slot.CompareTo(b.slot));

        var result = new List<PartSnapshot>(severables.Count + breakables.Count);
        result.AddRange(severables);
        for (int i = 0; i < breakables.Count; i++)
            result.Add(breakables[i].snap);

        int limit = opts.MaxVisibleParts;
        if (result.Count > limit)
            result.RemoveRange(limit, result.Count - limit);

        return result;
    }

    private List<AilmentSnapshot> BuildAilmentSnapshotsUnsafe(
        RawMonsterState monster,
        long instanceKey,
        MonsterSlotMemory slotMemory,
        Weapon localWeapon,
        bool allowHitCountDisplay,
        long nowMs)
    {
        if (!_config.MonsterOptions.ShowAilments)
            return [];

        IReadOnlyList<RawAilmentState> source = monster.Ailments;
        AilmentVisibilityMode visMode = _config.MonsterOptions.AilmentVisibility;
        var deduped = new Dictionary<string, AilmentSnapshot>(StringComparer.Ordinal);

        for (int idx = 0; idx < source.Count; idx++)
        {
            RawAilmentState ailment = source[idx];
            if (ailment.Id.StartsWith("unk", StringComparison.OrdinalIgnoreCase)
                || ailment.Id == "AILMENT_ENRAGE"
                || ailment.Id == "AILMENT_DUNG"
                || !_config.MonsterOptions.IsAilmentEnabled(ailment.Id))
            {
                continue;
            }

            bool isActive = ailment.Timer > 0.05f || ailment.IsActive;
            bool hasBuildup = ailment.MaxBuildUp > 0.1f && ailment.BuildUp > 0.1f;
            bool hasProcs = ailment.Counter > 0;
            bool isCoreStatus = AilmentFixedOrder.ContainsKey(ailment.Id);
            bool hasAnyTouch = isActive || hasBuildup || hasProcs;

            string trackKey = $"A:{instanceKey}:{idx}:{ailment.Id}";
            float metric = isActive ? ailment.Timer : ailment.BuildUp;
            long lastChanged = TrackActivityUnsafe(trackKey, metric, ailment.Counter, nowMs);

            bool alreadyPinned = slotMemory.AilmentSlots.ContainsKey(ailment.Id);
            if (hasAnyTouch && !alreadyPinned)
            {
                slotMemory.AilmentSlots[ailment.Id] = slotMemory.NextAilmentSlot++;
                alreadyPinned = true;
            }

            bool isInstantProcRecent = hasProcs && !isActive && ailment.MaxTimer <= 0.1f && (nowMs - lastChanged) <= 12_000;

            bool shouldInclude = visMode switch
            {
                AilmentVisibilityMode.AlwaysShow => alreadyPinned || hasAnyTouch || (isCoreStatus && ailment.MaxBuildUp > 0.1f),
                AilmentVisibilityMode.OnlyWhileActiveOrBuilding => isActive || hasBuildup,
                AilmentVisibilityMode.OnlyWhenActive => isActive || isInstantProcRecent,
                _ => alreadyPinned
            };

            if (shouldInclude && _config.MonsterOptions.AutoHideInactiveAilments && !isActive && (nowMs - lastChanged) > 20_000)
                shouldInclude = false;

            if (!shouldInclude)
                continue;

            bool hasTriggeredOrBuilding = ailment.Counter > 0 || ailment.BuildUp > 0.1f;
            float fallbackHitDelta = ComputeFallbackHitDelta(
                ailment.Id,
                ailment.InferredProcDelta,
                localWeapon,
                allowHitCountDisplay,
                hasTriggeredOrBuilding);

            var candidate = new AilmentSnapshot(
                Id: ailment.Id,
                DisplayName: _localization.LocalizeAilment(ailment.Id),
                BuildUp: ailment.BuildUp,
                MaxBuildUp: ailment.MaxBuildUp,
                Timer: ailment.Timer,
                MaxTimer: ailment.MaxTimer,
                Counter: ailment.Counter,
                IsActive: isActive,
                LastChangedMs: lastChanged,
                LastHitDelta: ailment.LastHitDelta,
                FallbackHitDelta: fallbackHitDelta,
                IsAtResistanceCap: ailment.IsAtResistanceCap,
                LastActiveDuration: ailment.LastActiveDuration,
                InitialActiveDuration: ailment.InitialActiveDuration,
                AllowHitCountDisplay: allowHitCountDisplay
            );

            if (!deduped.TryGetValue(ailment.Id, out AilmentSnapshot? existing))
            {
                deduped[ailment.Id] = candidate;
            }
            else
            {
                int mergedCount = Math.Max(existing.Counter, candidate.Counter);
                float mergedDelta = Math.Max(existing.LastHitDelta, candidate.LastHitDelta);
                float mergedFallback = Math.Max(existing.FallbackHitDelta, candidate.FallbackHitDelta);
                bool mergedCap = existing.IsAtResistanceCap || candidate.IsAtResistanceCap;
                float mergedInitDur = Math.Max(existing.InitialActiveDuration, candidate.InitialActiveDuration);
                float mergedLastDur = candidate.LastActiveDuration > 0.1f ? candidate.LastActiveDuration : existing.LastActiveDuration;
                bool preferCandidate = (candidate.IsActive && !existing.IsActive)
                    || (candidate.IsActive == existing.IsActive && candidate.BuildUp > existing.BuildUp)
                    || (candidate.IsActive == existing.IsActive && candidate.BuildUp == existing.BuildUp && candidate.MaxBuildUp > existing.MaxBuildUp);

                AilmentSnapshot winner = preferCandidate ? candidate : existing;
                deduped[ailment.Id] = winner with
                {
                    Counter = mergedCount,
                    LastHitDelta = mergedDelta,
                    FallbackHitDelta = mergedFallback,
                    IsAtResistanceCap = mergedCap,
                    InitialActiveDuration = mergedInitDur,
                    LastActiveDuration = mergedLastDur
                };
            }
        }

        var result = new List<AilmentSnapshot>(deduped.Values);
        result.Sort((a, b) =>
        {
            bool aPinned = slotMemory.AilmentSlots.TryGetValue(a.Id, out int slotA);
            bool bPinned = slotMemory.AilmentSlots.TryGetValue(b.Id, out int slotB);
            if (aPinned && bPinned)
                return slotA.CompareTo(slotB);
            if (aPinned != bPinned)
                return aPinned ? -1 : 1;

            int pa = AilmentFixedOrder.GetValueOrDefault(a.Id, 100);
            int pb = AilmentFixedOrder.GetValueOrDefault(b.Id, 100);
            int cmp = pa.CompareTo(pb);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Id, b.Id);
        });

        int limit = Math.Max(14, _config.MonsterOptions.MaxVisibleAilments);
        if (result.Count > limit)
            result.RemoveRange(limit, result.Count - limit);

        return result;
    }

    private DamageSnapshot BuildDamageSnapshot(RawPartyState party, LocalClientContext local)
    {
        bool showNpcs = _config.DamageOptions.ShowNpcMembers;
        DpsTimerMode timerMode = _config.DamageOptions.TimerMode;

        var visibleMembers = new List<RawPartyMemberState>(party.Members.Count);
        int totalDamage = 0;

        for (int i = 0; i < party.Members.Count; i++)
        {
            RawPartyMemberState m = party.Members[i];
            if (!showNpcs && m.IsNpc)
                continue;

            visibleMembers.Add(m);
            totalDamage += Math.Max(0, m.Damage);
        }

        var memberSnapshots = new List<PartyMemberSnapshot>(visibleMembers.Count);
        string localName = local.LocalPlayerName?.Trim() ?? string.Empty;

        for (int i = 0; i < visibleMembers.Count; i++)
        {
            RawPartyMemberState m = visibleMembers[i];
            int dmg = Math.Max(0, m.Damage);
            float pct = totalDamage > 0 ? (float)dmg / totalDamage : 0f;

            float dps = 0f;
            if (dmg > 0)
            {
                double denomSec = timerMode == DpsTimerMode.ActiveCombatOnly
                    ? Math.Max(1.0, m.ActiveCombatSec)
                    : Math.Max(1.0, Math.Max(0.0, party.CombatElapsedSec - m.FirstHitOffsetSec));
                dps = (float)(dmg / denomSec);
            }

            bool isMyself = !m.IsNpc && (localName.Length > 0
                ? string.Equals(m.Name.Trim(), localName, StringComparison.OrdinalIgnoreCase)
                : (local.LocalPlayerSlot >= 0 && m.Slot == local.LocalPlayerSlot));

            memberSnapshots.Add(new PartyMemberSnapshot(
                Name: string.IsNullOrWhiteSpace(m.Name) ? $"Hunter {m.Slot + 1}" : m.Name,
                Weapon: m.Weapon,
                WeaponName: _localization.LocalizeWeapon(m.Weapon),
                Damage: dmg,
                Dps: dps,
                Percentage: pct,
                Slot: m.Slot,
                IsMyself: isMyself,
                IsNpc: m.IsNpc,
                HunterRank: m.IsNpc ? 0 : Math.Max(0, m.HunterRank),
                Affinity: m.IsNpc || !m.Affinity.HasValue ? null : Math.Clamp(m.Affinity.Value, -100, 300),
                Platform: m.IsNpc ? PlayerPlatform.Unknown : m.Platform
            ));
        }

        memberSnapshots.Sort(static (a, b) =>
        {
            int dmgCmp = b.Damage.CompareTo(a.Damage);
            return dmgCmp != 0 ? dmgCmp : a.Slot.CompareTo(b.Slot);
        });

        return new DamageSnapshot(
            TotalDamage: totalDamage,
            ElapsedSeconds: party.CombatElapsedSec,
            QuestDeaths: party.QuestDeaths,
            QuestMaxDeaths: party.QuestMaxDeaths,
            Members: memberSnapshots
        );
    }

    private long TrackActivityUnsafe(string key, float value, int count, long nowMs)
    {
        if (_activityTracker.TryGetValue(key, out var prev))
        {
            if (Math.Abs(prev.val - value) > 0.1f || prev.count != count)
            {
                _activityTracker[key] = (value, count, nowMs);
                return nowMs;
            }

            return prev.lastMs;
        }

        _activityTracker[key] = (value, count, nowMs);
        return nowMs;
    }

    private static long ComputeMonsterInstanceKey(RawMonsterState m)
    {
        uint low = m.TargetKey != 0
            ? (uint)m.TargetKey
            : (uint)Math.Max(1, (int)MathF.Round(m.MaxHealth));
        return ((long)m.MonsterId << 32) | low;
    }

    private static IReadOnlyList<Element> TryResolveWeaknesses(int monsterId)
    {
        try
        {
            return MonsterRepository.FindBy(GameType.Wilds, monsterId)?.Weaknesses ?? Array.Empty<Element>();
        }
        catch
        {
            return Array.Empty<Element>();
        }
    }

    /// <summary>
    /// Baseline single-hit buildup estimate used ONLY in solo hunts after a 1-hit Parry proc (e.g. 1 -> 201)
    /// before an intermediate partial hit calibrates LastHitDelta from real memory reads.
    /// Power Clash only uses an inferred delta from real memory (never an invented constant), and Mount always displays %.
    /// </summary>
    private static float ComputeFallbackHitDelta(
        string ailmentId,
        float inferredProcDelta,
        Weapon localWeapon,
        bool allowHitCountDisplay,
        bool hasTriggeredOrBuilding)
    {
        if (!allowHitCountDisplay)
            return 0f;

        if (ailmentId == "AILMENT_OFFSET")
        {
            if (!hasTriggeredOrBuilding)
                return 0f;

            return localWeapon switch
            {
                Weapon.Hammer or Weapon.HuntingHorn => 150f,
                Weapon.SwitchAxe or Weapon.HeavyBowgun => 50f,
                Weapon.Greatsword or Weapon.InsectGlaive => 100f,
                _ => inferredProcDelta > 10f ? inferredProcDelta : 100f
            };
        }

        if (ailmentId == "AILMENT_POWERCLASH")
            return inferredProcDelta > 5f ? inferredProcDelta : 0f;

        return 0f;
    }
}
