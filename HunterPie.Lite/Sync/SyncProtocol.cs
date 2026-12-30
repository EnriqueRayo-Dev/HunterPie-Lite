using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Enums;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HunterPie.Lite.Sync;

internal readonly record struct SyncInvitePayload(
    string RelayUrl,
    string RelayToken,
    SyncMode Mode,
    string RoomCode);

internal static class SyncProtocol
{
    public const int ProtocolVersion = 2;
    public const int MaxMessageBytes = 16 * 1024;
    public const int MaxPeersPerRoom = 8;
    public const int MaxHostFramesPerSecond = 8;
    public const int HostPublishMinIntervalMs = 220;
    public const int HostHeartbeatIntervalMs = 2000;
    public const int ClientStalenessTimeoutMs = 4000;

    public const string TypeHello = "hello";
    public const string TypeWelcome = "welcome";
    public const string TypeClaimHost = "claim_host";
    public const string TypeReleaseHost = "release_host";
    public const string TypeRoomUpdate = "room_update";
    public const string TypeState = "state";
    public const string TypePing = "ping";
    public const string TypePong = "pong";
    public const string TypeError = "error";

    private const string RoomCodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const string InviteSchemePrefix = "hplite://";
    public const string BootstrapInviteFileName = "sync-invite.txt";
    private const int MaxInviteUrlLength = 200;
    private const int MaxBootstrapFileBytes = 4096;

    public static string FormatInvite(string? relayUrl, string? relayToken, SyncMode mode, string? roomCode)
    {
        string trimmedUrl = (relayUrl ?? string.Empty).Trim();
        int fragIdx = trimmedUrl.IndexOf('#');
        if (fragIdx >= 0)
            trimmedUrl = trimmedUrl[..fragIdx];

        if (trimmedUrl.Length == 0 || trimmedUrl.Length > MaxInviteUrlLength)
            return string.Empty;

        if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("ws" or "wss")
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return string.Empty;
        }

        string baseUrl = StripRoomQueryParam(trimmedUrl, out _, out _);
        if (mode == SyncMode.ManualRoom && TryNormalizeRoomId(roomCode, out string normRoom))
        {
            string sep = baseUrl.Contains('?') ? "&" : "?";
            baseUrl = $"{baseUrl}{sep}room={Uri.EscapeDataString(normRoom)}";
        }

        string cleanToken = (relayToken ?? string.Empty).Trim();
        if (cleanToken.Length > 0 && !IsValidToken(cleanToken))
            return string.Empty;

        return cleanToken.Length > 0
            ? $"{InviteSchemePrefix}{baseUrl}#{cleanToken}"
            : $"{InviteSchemePrefix}{baseUrl}";
    }

    public static bool TryParseInvite(string? raw, out SyncInvitePayload invite)
    {
        invite = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c is '\r' or '\n' or '\t' or ' ')
                return false;
        }

        if (trimmed.StartsWith(InviteSchemePrefix, StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[InviteSchemePrefix.Length..];

        string urlPart;
        string tokenPart = string.Empty;
        int fragIdx = trimmed.IndexOf('#');
        if (fragIdx >= 0)
        {
            urlPart = trimmed[..fragIdx];
            tokenPart = trimmed[(fragIdx + 1)..];
            if (tokenPart.Length > 0 && !IsValidToken(tokenPart))
                return false;
        }
        else
        {
            urlPart = trimmed;
        }

        if (urlPart.Length == 0 || urlPart.Length > MaxInviteUrlLength)
            return false;

        if (!Uri.TryCreate(urlPart, UriKind.Absolute, out Uri? uri)
            || uri.Scheme is not ("ws" or "wss")
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        string cleanRelayUrl = StripRoomQueryParam(urlPart, out string? roomValue, out bool hasRoomParam);
        if (hasRoomParam)
        {
            if (!TryNormalizeRoomId(roomValue, out string normRoom))
                return false;

            invite = new SyncInvitePayload(cleanRelayUrl, tokenPart, SyncMode.ManualRoom, normRoom);
            return true;
        }

        invite = new SyncInvitePayload(cleanRelayUrl, tokenPart, SyncMode.Auto, string.Empty);
        return true;
    }

    public static bool TryImportBootstrapInvite(
        string directory,
        LiteConfig config,
        string configPath,
        out SyncMode importedMode,
        out bool hasToken)
    {
        importedMode = SyncMode.Off;
        hasToken = false;

        if (string.IsNullOrWhiteSpace(directory))
            return false;

        string invitePath = Path.Combine(directory, BootstrapInviteFileName);
        if (!File.Exists(invitePath))
            return false;

        try
        {
            var info = new FileInfo(invitePath);
            if (info.Length <= 0 || info.Length > MaxBootstrapFileBytes)
                return false;

            string content = File.ReadAllText(invitePath);
            string? candidate = null;
            foreach (string rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                candidate = line;
                break;
            }

            if (candidate is null || !TryParseInvite(candidate, out SyncInvitePayload invite))
                return false;

            config.Sync.Transport = SyncTransportKind.Relay;
            config.Sync.RelayUrl = invite.RelayUrl;
            config.Sync.RelayToken = invite.RelayToken;
            config.Sync.Mode = invite.Mode;
            if (invite.Mode == SyncMode.ManualRoom)
                config.Sync.RoomCode = invite.RoomCode;

            config.Sync.Sanitize();
            config.Save(configPath);

            importedMode = invite.Mode;
            hasToken = invite.RelayToken.Length > 0;

            try { File.Delete(invitePath); } catch { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidToken(string token)
    {
        if (token.Length is 0 or > SyncOptions.MaxRelayTokenLength)
            return false;

        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (c < 0x21 || c > 0x7E)
                return false;
        }
        return true;
    }

    private static string StripRoomQueryParam(string urlWithoutFragment, out string? roomValue, out bool hasRoomParam)
    {
        roomValue = null;
        hasRoomParam = false;

        int qIdx = urlWithoutFragment.IndexOf('?');
        if (qIdx < 0)
            return urlWithoutFragment;

        string basePath = urlWithoutFragment[..qIdx];
        string query = urlWithoutFragment[(qIdx + 1)..];
        var kept = new List<string>();
        foreach (string segment in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eqIdx = segment.IndexOf('=');
            string key = eqIdx >= 0 ? segment[..eqIdx] : segment;
            if (key.Equals("room", StringComparison.OrdinalIgnoreCase))
            {
                hasRoomParam = true;
                roomValue = eqIdx >= 0 ? Uri.UnescapeDataString(segment[(eqIdx + 1)..]) : string.Empty;
            }
            else
            {
                kept.Add(segment);
            }
        }

        return kept.Count > 0 ? $"{basePath}?{string.Join("&", kept)}" : basePath;
    }

    public static byte[] Serialize(SyncWireEnvelope envelope) =>
        JsonSerializer.SerializeToUtf8Bytes(envelope, SyncJsonContext.Default.SyncWireEnvelope);

    public static bool TryDeserialize(ReadOnlySpan<byte> utf8, out SyncWireEnvelope? envelope)
    {
        envelope = null;
        if (utf8.IsEmpty || utf8.Length > MaxMessageBytes)
            return false;

        try
        {
            envelope = JsonSerializer.Deserialize(utf8, SyncJsonContext.Default.SyncWireEnvelope);
            return envelope is not null && !string.IsNullOrWhiteSpace(envelope.Type);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string GenerateRoomCode()
    {
        Span<char> chars = stackalloc char[8];
        chars[0] = 'M';
        chars[1] = 'H';
        chars[2] = 'W';
        chars[3] = '-';
        for (int i = 4; i < 8; i++)
            chars[i] = RoomCodeAlphabet[RandomNumberGenerator.GetInt32(RoomCodeAlphabet.Length)];
        return new string(chars);
    }

    public static bool TryNormalizeRoomId(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        if (trimmed.StartsWith("auto:", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmed.Length != 21)
                return false;

            for (int i = 5; i < trimmed.Length; i++)
            {
                if (!Uri.IsHexDigit(trimmed[i]))
                    return false;
            }

            normalized = trimmed.ToLowerInvariant();
            return true;
        }

        if (trimmed.Length is < 3 or > 32)
            return false;

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            bool ok = (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '-' or '_';
            if (!ok)
                return false;
        }

        normalized = trimmed.ToUpperInvariant();
        return true;
    }

    public const int MaxSyncMonsters = 4;
    private const int MaxInboundMonsters = 8;
    private const int MaxInboundParts = 40;
    private const int MaxInboundAilments = 40;
    private const int MaxInboundMembers = 8;

    public static SyncWireEnvelope BuildStateEnvelopeWithinLimit(long seq, long ts, RawHuntSnapshot snapshot)
    {
        // Progressive compact tiers guarantee wire frames stay safely within 16 KB even on crowded 7-monster maps.
        ReadOnlySpan<(int maxMonsters, bool pruneAilments, bool pruneParts)> tiers =
        [
            (MaxSyncMonsters, false, false),
            (3, true, false),
            (2, true, true),
            (1, true, true),
            (0, true, true)
        ];

        SyncWireEnvelope? candidate = null;
        for (int i = 0; i < tiers.Length; i++)
        {
            var tier = tiers[i];
            candidate = new SyncWireEnvelope
            {
                Type = TypeState,
                Version = ProtocolVersion,
                Seq = seq,
                Ts = ts,
                State = ToDto(snapshot, tier.maxMonsters, tier.pruneAilments, tier.pruneParts)
            };

            if (Serialize(candidate).Length <= MaxMessageBytes)
                return candidate;
        }

        return candidate!;
    }

    public static SyncRawStateDto ToDto(
        RawHuntSnapshot snapshot,
        int maxMonsters = MaxSyncMonsters,
        bool pruneUntouchedAilments = false,
        bool pruneUntouchedParts = false)
    {
        List<RawMonsterState> selectedMonsters = SelectMonstersForSync(snapshot.Monsters, maxMonsters);
        var monsters = new List<SyncMonsterDto>(selectedMonsters.Count);
        for (int i = 0; i < selectedMonsters.Count; i++)
        {
            RawMonsterState m = selectedMonsters[i];
            var parts = new List<SyncPartDto>(m.Parts.Count);
            for (int p = 0; p < m.Parts.Count && parts.Count < MaxInboundParts; p++)
            {
                RawPartState part = m.Parts[p];
                if (part.Max <= 0.5f)
                    continue;
                if (pruneUntouchedParts
                    && part.Type != PartType.Severable
                    && !part.IsFullyBroken
                    && part.Breaks == 0
                    && part.Current >= part.Max - 0.5f)
                {
                    continue;
                }

                parts.Add(new SyncPartDto
                {
                    Id = part.Id,
                    Type = (int)part.Type,
                    Current = Round1(part.Current),
                    Max = Round1(part.Max),
                    Breaks = part.Breaks,
                    MaxBreaks = part.MaxBreaks,
                    IsFullyBroken = part.IsFullyBroken
                });
            }

            var ailments = new List<SyncAilmentDto>(m.Ailments.Count);
            for (int a = 0; a < m.Ailments.Count && ailments.Count < MaxInboundAilments; a++)
            {
                RawAilmentState ail = m.Ailments[a];
                if (pruneUntouchedAilments
                    && !ail.IsActive
                    && ail.Counter == 0
                    && ail.BuildUp <= 0.1f
                    && ail.Timer <= 0.05f)
                {
                    continue;
                }

                ailments.Add(new SyncAilmentDto
                {
                    Id = ail.Id,
                    BuildUp = Round1(ail.BuildUp),
                    MaxBuildUp = Round1(ail.MaxBuildUp),
                    Timer = Round1(ail.Timer),
                    MaxTimer = Round1(ail.MaxTimer),
                    Counter = ail.Counter,
                    IsActive = ail.IsActive,
                    LastHitDelta = Round1(ail.LastHitDelta),
                    InferredProcDelta = Round1(ail.InferredProcDelta),
                    IsAtResistanceCap = ail.IsAtResistanceCap,
                    LastActiveDuration = Round1(ail.LastActiveDuration),
                    InitialActiveDuration = Round1(ail.InitialActiveDuration)
                });
            }

            monsters.Add(new SyncMonsterDto
            {
                TargetKey = m.TargetKey,
                MonsterId = m.MonsterId,
                Variant = (int)m.Variant,
                Health = Round1(m.Health),
                MaxHealth = Round1(m.MaxHealth),
                CaptureThreshold = Round3(m.CaptureThreshold),
                IsEnraged = m.IsEnraged,
                EnrageTimer = Round1(m.EnrageTimer),
                EnrageMaxTimer = Round1(m.EnrageMaxTimer),
                Crown = (int)m.Crown,
                IsQuestTarget = m.IsQuestTarget,
                IsDeadOrCaptured = m.IsDeadOrCaptured,
                Parts = parts,
                Ailments = ailments
            });
        }

        var members = new List<SyncPartyMemberDto>(Math.Min(snapshot.Party.Members.Count, MaxInboundMembers));
        for (int i = 0; i < snapshot.Party.Members.Count && i < MaxInboundMembers; i++)
        {
            RawPartyMemberState mem = snapshot.Party.Members[i];
            members.Add(new SyncPartyMemberDto
            {
                Name = SanitizeText(mem.Name, 32, $"Hunter {Math.Clamp(mem.Slot, 0, 7) + 1}"),
                Weapon = (int)mem.Weapon,
                Damage = Math.Clamp(mem.Damage, 0, 100_000_000),
                Slot = Math.Clamp(mem.Slot, 0, 7),
                IsNpc = mem.IsNpc,
                IsQuestLeader = mem.IsQuestLeader,
                FirstHitOffsetSec = Round1(mem.FirstHitOffsetSec),
                ActiveCombatSec = Round1(mem.ActiveCombatSec),
                HunterRank = mem.IsNpc ? 0 : Math.Clamp(mem.HunterRank, 0, 9999),
                Affinity = mem.IsNpc || !mem.Affinity.HasValue ? null : Math.Clamp(mem.Affinity.Value, -100, 300),
                Platform = mem.IsNpc ? 0 : (int)mem.Platform
            });
        }

        return new SyncRawStateDto
        {
            IsInHuntingZone = snapshot.IsInHuntingZone,
            IsInQuest = snapshot.IsInQuest,
            QuestId = snapshot.QuestId,
            StageId = snapshot.StageId,
            Monsters = monsters,
            Party = new SyncPartyDto
            {
                CombatElapsedSec = Round1(snapshot.Party.CombatElapsedSec),
                IsCombatFrozen = snapshot.Party.IsCombatFrozen,
                QuestDeaths = Math.Clamp(snapshot.Party.QuestDeaths, 0, 99),
                QuestMaxDeaths = Math.Clamp(snapshot.Party.QuestMaxDeaths, 0, 99),
                Members = members
            }
        };
    }

    private static List<RawMonsterState> SelectMonstersForSync(IReadOnlyList<RawMonsterState> source, int maxMonsters)
    {
        if (maxMonsters <= 0 || source.Count == 0)
            return [];

        if (source.Count <= maxMonsters)
            return new List<RawMonsterState>(source);

        var ranked = new List<RawMonsterState>(source);
        ranked.Sort(static (a, b) =>
        {
            int aliveCmp = (!a.IsDeadOrCaptured && a.Health > 0f).CompareTo(!b.IsDeadOrCaptured && b.Health > 0f);
            if (aliveCmp != 0) return -aliveCmp;

            int questCmp = a.IsQuestTarget.CompareTo(b.IsQuestTarget);
            if (questCmp != 0) return -questCmp;

            bool aDamaged = a.MaxHealth > 1f && a.Health < a.MaxHealth - 1f;
            bool bDamaged = b.MaxHealth > 1f && b.Health < b.MaxHealth - 1f;
            int dmgCmp = aDamaged.CompareTo(bDamaged);
            if (dmgCmp != 0) return -dmgCmp;

            return b.MaxHealth.CompareTo(a.MaxHealth);
        });

        ranked.RemoveRange(maxMonsters, ranked.Count - maxMonsters);
        return ranked;
    }

    public static RawHuntSnapshot FromDto(SyncRawStateDto dto, long receivedAtMs)
    {
        List<RawMonsterState> monsters;
        if (dto.Monsters is { Count: > 0 })
        {
            int monCount = Math.Min(dto.Monsters.Count, MaxInboundMonsters);
            monsters = new List<RawMonsterState>(monCount);
            for (int i = 0; i < monCount; i++)
            {
                SyncMonsterDto m = dto.Monsters[i];
                List<RawPartState> parts;
                if (m.Parts is { Count: > 0 })
                {
                    int partCount = Math.Min(m.Parts.Count, MaxInboundParts);
                    parts = new List<RawPartState>(partCount);
                    for (int p = 0; p < partCount; p++)
                    {
                        SyncPartDto part = m.Parts[p];
                        string partId = SanitizeText(part.Id, 48, string.Empty);
                        if (partId.Length == 0)
                            continue;
                        PartType pt = Enum.IsDefined((PartType)part.Type) ? (PartType)part.Type : PartType.Breakable;
                        parts.Add(new RawPartState(
                            partId,
                            pt,
                            SanitizeNonNegative(part.Current),
                            SanitizeNonNegative(part.Max),
                            Math.Clamp(part.Breaks, 0, 999),
                            Math.Clamp(part.MaxBreaks, 0, 999),
                            part.IsFullyBroken));
                    }
                }
                else
                {
                    parts = [];
                }

                List<RawAilmentState> ailments;
                if (m.Ailments is { Count: > 0 })
                {
                    int ailCount = Math.Min(m.Ailments.Count, MaxInboundAilments);
                    ailments = new List<RawAilmentState>(ailCount);
                    for (int a = 0; a < ailCount; a++)
                    {
                        SyncAilmentDto ail = m.Ailments[a];
                        string ailId = SanitizeText(ail.Id, 48, string.Empty);
                        if (ailId.Length == 0)
                            continue;
                        ailments.Add(new RawAilmentState(
                            Id: ailId,
                            BuildUp: SanitizeNonNegative(ail.BuildUp),
                            MaxBuildUp: SanitizeNonNegative(ail.MaxBuildUp),
                            Timer: SanitizeNonNegative(ail.Timer, 86_400f),
                            MaxTimer: SanitizeNonNegative(ail.MaxTimer, 86_400f),
                            Counter: Math.Clamp(ail.Counter, 0, 999),
                            IsActive: ail.IsActive,
                            LastHitDelta: SanitizeNonNegative(ail.LastHitDelta),
                            InferredProcDelta: SanitizeNonNegative(ail.InferredProcDelta),
                            IsAtResistanceCap: ail.IsAtResistanceCap,
                            LastActiveDuration: SanitizeNonNegative(ail.LastActiveDuration, 86_400f),
                            InitialActiveDuration: SanitizeNonNegative(ail.InitialActiveDuration, 86_400f)
                        ));
                    }
                }
                else
                {
                    ailments = [];
                }

                Crown crown = Enum.IsDefined((Crown)m.Crown) ? (Crown)m.Crown : Crown.None;
                monsters.Add(new RawMonsterState(
                    TargetKey: m.TargetKey,
                    MonsterId: Math.Clamp(m.MonsterId, 0, 10_000),
                    Variant: (VariantType)m.Variant,
                    Health: SanitizeNonNegative(m.Health),
                    MaxHealth: SanitizeNonNegative(m.MaxHealth),
                    CaptureThreshold: SanitizeUnit(m.CaptureThreshold),
                    IsEnraged: m.IsEnraged,
                    EnrageTimer: SanitizeNonNegative(m.EnrageTimer, 86_400f),
                    EnrageMaxTimer: SanitizeNonNegative(m.EnrageMaxTimer, 86_400f),
                    Crown: crown,
                    IsQuestTarget: m.IsQuestTarget,
                    IsDeadOrCaptured: m.IsDeadOrCaptured,
                    Parts: parts,
                    Ailments: ailments
                ));
            }
        }
        else
        {
            monsters = [];
        }

        List<RawPartyMemberState> members;
        SyncPartyDto? pDto = dto.Party;
        if (pDto?.Members is { Count: > 0 })
        {
            int memCount = Math.Min(pDto.Members.Count, MaxInboundMembers);
            members = new List<RawPartyMemberState>(memCount);
            for (int i = 0; i < memCount; i++)
            {
                SyncPartyMemberDto mem = pDto.Members[i];
                int slot = Math.Clamp(mem.Slot, 0, 7);
                Weapon weapon = Enum.IsDefined((Weapon)mem.Weapon) ? (Weapon)mem.Weapon : Weapon.None;
                PlayerPlatform platform = mem.IsNpc
                    ? PlayerPlatform.Unknown
                    : (Enum.IsDefined((PlayerPlatform)mem.Platform) ? (PlayerPlatform)mem.Platform : PlayerPlatform.Unknown);
                members.Add(new RawPartyMemberState(
                    Name: SanitizeText(mem.Name, 32, $"Hunter {slot + 1}"),
                    Weapon: weapon,
                    Damage: Math.Clamp(mem.Damage, 0, 100_000_000),
                    Slot: slot,
                    IsNpc: mem.IsNpc,
                    IsQuestLeader: mem.IsQuestLeader,
                    FirstHitOffsetSec: SanitizeNonNegative(mem.FirstHitOffsetSec, 86_400f),
                    ActiveCombatSec: SanitizeNonNegative(mem.ActiveCombatSec, 86_400f),
                    HunterRank: mem.IsNpc ? 0 : Math.Clamp(mem.HunterRank, 0, 9999),
                    Affinity: mem.IsNpc || !mem.Affinity.HasValue ? null : Math.Clamp(mem.Affinity.Value, -100, 300),
                    Platform: platform
                ));
            }
        }
        else
        {
            members = [];
        }

        var party = new RawPartyState(
            IsInQuest: dto.IsInQuest,
            QuestId: Math.Max(0, dto.QuestId),
            StageId: Math.Clamp(dto.StageId, -1, 10_000),
            CombatElapsedSec: SanitizeNonNegative(pDto?.CombatElapsedSec ?? 0f, 86_400f),
            IsCombatFrozen: pDto?.IsCombatFrozen ?? false,
            QuestDeaths: Math.Clamp(pDto?.QuestDeaths ?? 0, 0, 99),
            QuestMaxDeaths: Math.Clamp(pDto?.QuestMaxDeaths ?? 0, 0, 99),
            Members: members
        );

        return new RawHuntSnapshot(
            IsInHuntingZone: dto.IsInHuntingZone,
            IsInQuest: dto.IsInQuest,
            QuestId: Math.Max(0, dto.QuestId),
            StageId: Math.Clamp(dto.StageId, -1, 10_000),
            Monsters: monsters,
            Party: party,
            TimestampMs: receivedAtMs
        );
    }

    private static float Round1(float v) => float.IsFinite(v) ? MathF.Round(v, 1) : 0f;
    private static float Round3(float v) => float.IsFinite(v) ? MathF.Round(v, 3) : 0f;
    private static float SanitizeNonNegative(float v, float max = 10_000_000f) => float.IsFinite(v) ? Math.Clamp(v, 0f, max) : 0f;
    private static float SanitizeUnit(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;

    private static string SanitizeText(string? raw, int maxLen, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        ReadOnlySpan<char> trimmed = raw.AsSpan().Trim();
        var sb = new System.Text.StringBuilder(Math.Min(trimmed.Length, maxLen));
        for (int i = 0; i < trimmed.Length && sb.Length < maxLen; i++)
        {
            char c = trimmed[i];
            if (c >= 0x20 && c != 0x7F)
                sb.Append(c);
        }

        string cleaned = sb.ToString().Trim();
        return cleaned.Length > 0 ? cleaned : fallback;
    }
}

internal sealed class SyncWireEnvelope
{
    [JsonPropertyName("t")] public string Type { get; set; } = string.Empty;
    [JsonPropertyName("v")] public int? Version { get; set; }
    [JsonPropertyName("room")] public string? Room { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("role")] public string? Role { get; set; }
    [JsonPropertyName("tok")] public string? Token { get; set; }
    [JsonPropertyName("peerId")] public string? PeerId { get; set; }
    [JsonPropertyName("hostPeerId")] public string? HostPeerId { get; set; }
    [JsonPropertyName("peers")] public List<SyncPeerInfo>? Peers { get; set; }
    [JsonPropertyName("seq")] public long? Seq { get; set; }
    [JsonPropertyName("ts")] public long? Ts { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("msg")] public string? Message { get; set; }
    [JsonPropertyName("s")] public SyncRawStateDto? State { get; set; }
}

internal sealed class SyncPeerInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("n")] public string Name { get; set; } = string.Empty;
}

internal sealed class SyncRawStateDto
{
    [JsonPropertyName("hz")] public bool IsInHuntingZone { get; set; }
    [JsonPropertyName("iq")] public bool IsInQuest { get; set; }
    [JsonPropertyName("qid")] public int QuestId { get; set; }
    [JsonPropertyName("stg")] public int StageId { get; set; }
    [JsonPropertyName("m")] public List<SyncMonsterDto>? Monsters { get; set; }
    [JsonPropertyName("p")] public SyncPartyDto? Party { get; set; }
}

internal sealed class SyncMonsterDto
{
    [JsonPropertyName("tk")] public int TargetKey { get; set; }
    [JsonPropertyName("id")] public int MonsterId { get; set; }
    [JsonPropertyName("var")] public int Variant { get; set; }
    [JsonPropertyName("hp")] public float Health { get; set; }
    [JsonPropertyName("mhp")] public float MaxHealth { get; set; }
    [JsonPropertyName("cap")] public float CaptureThreshold { get; set; }
    [JsonPropertyName("enr")] public bool IsEnraged { get; set; }
    [JsonPropertyName("et")] public float EnrageTimer { get; set; }
    [JsonPropertyName("emt")] public float EnrageMaxTimer { get; set; }
    [JsonPropertyName("cr")] public int Crown { get; set; }
    [JsonPropertyName("qt")] public bool IsQuestTarget { get; set; }
    [JsonPropertyName("dead")] public bool IsDeadOrCaptured { get; set; }
    [JsonPropertyName("pt")] public List<SyncPartDto>? Parts { get; set; }
    [JsonPropertyName("al")] public List<SyncAilmentDto>? Ailments { get; set; }
}

internal sealed class SyncPartDto
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("ty")] public int Type { get; set; }
    [JsonPropertyName("cur")] public float Current { get; set; }
    [JsonPropertyName("max")] public float Max { get; set; }
    [JsonPropertyName("b")] public int Breaks { get; set; }
    [JsonPropertyName("mb")] public int MaxBreaks { get; set; }
    [JsonPropertyName("fb")] public bool IsFullyBroken { get; set; }
}

internal sealed class SyncAilmentDto
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("bu")] public float BuildUp { get; set; }
    [JsonPropertyName("mbu")] public float MaxBuildUp { get; set; }
    [JsonPropertyName("tm")] public float Timer { get; set; }
    [JsonPropertyName("mt")] public float MaxTimer { get; set; }
    [JsonPropertyName("c")] public int Counter { get; set; }
    [JsonPropertyName("act")] public bool IsActive { get; set; }
    [JsonPropertyName("ld")] public float LastHitDelta { get; set; }
    [JsonPropertyName("idlt")] public float InferredProcDelta { get; set; }
    [JsonPropertyName("cap")] public bool IsAtResistanceCap { get; set; }
    [JsonPropertyName("lad")] public float LastActiveDuration { get; set; }
    [JsonPropertyName("iad")] public float InitialActiveDuration { get; set; }
}

internal sealed class SyncPartyDto
{
    [JsonPropertyName("el")] public float CombatElapsedSec { get; set; }
    [JsonPropertyName("frz")] public bool IsCombatFrozen { get; set; }
    [JsonPropertyName("d")] public int QuestDeaths { get; set; }
    [JsonPropertyName("md")] public int QuestMaxDeaths { get; set; }
    [JsonPropertyName("mem")] public List<SyncPartyMemberDto>? Members { get; set; }
}

internal sealed class SyncPartyMemberDto
{
    [JsonPropertyName("n")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("w")] public int Weapon { get; set; }
    [JsonPropertyName("dmg")] public int Damage { get; set; }
    [JsonPropertyName("s")] public int Slot { get; set; }
    [JsonPropertyName("npc")] public bool IsNpc { get; set; }
    [JsonPropertyName("ldr")] public bool IsQuestLeader { get; set; }
    [JsonPropertyName("fho")] public float FirstHitOffsetSec { get; set; }
    [JsonPropertyName("act")] public float ActiveCombatSec { get; set; }
    [JsonPropertyName("hr")] public int HunterRank { get; set; }
    [JsonPropertyName("aff")] public int? Affinity { get; set; }
    [JsonPropertyName("pf")] public int Platform { get; set; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(SyncWireEnvelope))]
internal sealed partial class SyncJsonContext : JsonSerializerContext;
