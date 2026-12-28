using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;

namespace HunterPie.Lite.Sync;

internal sealed record RemoteSyncState(
    RawHuntSnapshot Snapshot,
    string HostPeerId,
    string HostName,
    long ReceivedAtMs,
    long Sequence);

internal readonly record struct MergeResult(
    RawHuntSnapshot EffectiveSnapshot,
    bool UsedRemoteMonsters,
    bool UsedRemoteDamage,
    bool UsedRemoteDeaths,
    bool IsStaleFallback);

/// <summary>
/// Combines a client's local RawHuntSnapshot with the remote Host's RawHuntSnapshot honoring
/// independent toggles (Monsters, Damage, Deaths), zone coherence, and 4-second staleness fallback.
/// </summary>
internal static class HybridSnapshotMerger
{
    public static MergeResult Merge(
        RawHuntSnapshot local,
        LocalClientContext localCtx,
        RemoteSyncState? remote,
        SyncOptions options,
        long nowMs)
    {
        if (remote is null)
            return new MergeResult(local, false, false, false, false);

        if ((nowMs - remote.ReceivedAtMs) > SyncProtocol.ClientStalenessTimeoutMs)
            return new MergeResult(local, false, false, false, true);

        // Zone & quest coherence guard:
        // 1) If Client and Host are in different active quests, preserve Client's local quest data.
        // 2) If Client is actively hunting on a different map than Host (whether Host is idle in village or hunting another map),
        //    preserve Client's local hunt snapshot instead of overwriting with another map's monsters.
        bool differentActiveQuests = local.IsInQuest
            && remote.Snapshot.IsInQuest
            && local.QuestId > 0
            && remote.Snapshot.QuestId > 0
            && local.QuestId != remote.Snapshot.QuestId;

        bool differentHuntingMap = local.IsInHuntingZone
            && localCtx.StageId >= 0
            && remote.Snapshot.StageId >= 0
            && localCtx.StageId != remote.Snapshot.StageId;

        if (differentActiveQuests || differentHuntingMap)
            return new MergeResult(local, false, false, false, false);

        bool useMonsters = options.ReceiveMonsters;
        bool useDamage = options.ReceiveDamage;
        bool useDeaths = options.ReceiveDeaths;

        if (!useMonsters && !useDamage && !useDeaths)
            return new MergeResult(local, false, false, false, false);

        bool isInQuest = useDamage
            ? remote.Snapshot.Party.IsInQuest
            : (useDeaths ? remote.Snapshot.IsInQuest : local.IsInQuest);

        int questId = useDamage
            ? remote.Snapshot.Party.QuestId
            : (useDeaths ? remote.Snapshot.QuestId : local.QuestId);

        int stageId = useMonsters ? remote.Snapshot.StageId : local.StageId;
        bool isInHuntingZone = useMonsters
            ? (local.IsInHuntingZone || remote.Snapshot.IsInHuntingZone)
            : local.IsInHuntingZone;

        var mergedParty = new RawPartyState(
            IsInQuest: isInQuest,
            QuestId: questId,
            StageId: stageId,
            CombatElapsedSec: useDamage ? remote.Snapshot.Party.CombatElapsedSec : local.Party.CombatElapsedSec,
            IsCombatFrozen: useDamage ? remote.Snapshot.Party.IsCombatFrozen : local.Party.IsCombatFrozen,
            QuestDeaths: useDeaths ? remote.Snapshot.Party.QuestDeaths : local.Party.QuestDeaths,
            QuestMaxDeaths: useDeaths ? remote.Snapshot.Party.QuestMaxDeaths : local.Party.QuestMaxDeaths,
            Members: useDamage ? remote.Snapshot.Party.Members : local.Party.Members
        );

        var merged = new RawHuntSnapshot(
            IsInHuntingZone: isInHuntingZone,
            IsInQuest: isInQuest,
            QuestId: questId,
            StageId: stageId,
            Monsters: useMonsters ? remote.Snapshot.Monsters : local.Monsters,
            Party: mergedParty,
            TimestampMs: remote.Snapshot.TimestampMs
        );

        return new MergeResult(merged, useMonsters, useDamage, useDeaths, false);
    }
}
