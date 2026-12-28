using System.Security.Cryptography;
using System.Text;

namespace HunterPie.Lite.Backend;

public readonly record struct AutoRoomIdentity(
    string RoomId,
    string LeaderName,
    bool IsLocalLeader,
    bool IsQuestRoom,
    int HumanMemberCount);

/// <summary>
/// Deterministically computes an isolated per-group sync room ID anchored to Slot 0 (party/quest leader)
/// so joining hunters (3rd/4th player) never change the room hash, and solo hunts never connect.
/// </summary>
public static class AutoRoomKeyCalculator
{
    public static AutoRoomIdentity? TryCompute(RawHuntSnapshot snapshot, LocalClientContext local)
    {
        if (snapshot.StageId < 0)
            return null;

        IReadOnlyList<RawPartyMemberState> members = snapshot.Party.Members;
        if (members.Count == 0)
            return null;

        int humanCount = 0;
        RawPartyMemberState? slot0Leader = null;
        RawPartyMemberState? flaggedLeader = null;

        for (int i = 0; i < members.Count; i++)
        {
            RawPartyMemberState m = members[i];
            if (m.IsNpc)
                continue;

            humanCount++;

            if (m.Slot == 0 && !string.IsNullOrWhiteSpace(m.Name))
                slot0Leader ??= m;
            else if (m.IsQuestLeader && !string.IsNullOrWhiteSpace(m.Name))
                flaggedLeader ??= m;
        }

        if (humanCount <= 1)
            return null;

        RawPartyMemberState? leader = slot0Leader ?? flaggedLeader;
        if (leader is null || string.IsNullOrWhiteSpace(leader.Name))
            return null;

        string leaderTrimmed = leader.Name.Trim();
        string leaderLower = leaderTrimmed.ToLowerInvariant();
        bool isQuestRoom = snapshot.IsInQuest && snapshot.QuestId > 0;

        string rawInput = isQuestRoom
            ? $"v2|q|{leaderLower}|{snapshot.QuestId}|{snapshot.StageId}"
            : $"v2|ow|{leaderLower}|{snapshot.StageId}";

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawInput));
        string roomId = $"auto:{Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant()}";

        bool isLocalLeader = local.LocalPlayerSlot == 0
            || (!string.IsNullOrWhiteSpace(local.LocalPlayerName)
                && string.Equals(local.LocalPlayerName.Trim(), leaderTrimmed, StringComparison.OrdinalIgnoreCase));

        return new AutoRoomIdentity(
            RoomId: roomId,
            LeaderName: leaderTrimmed,
            IsLocalLeader: isLocalLeader,
            IsQuestRoom: isQuestRoom,
            HumanMemberCount: humanCount
        );
    }
}
