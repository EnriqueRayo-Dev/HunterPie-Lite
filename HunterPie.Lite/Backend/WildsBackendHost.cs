using HunterPie.Core.Domain.Mapper;
using HunterPie.Core.Domain.Mapper.Internal;
using HunterPie.Core.Domain.Process.Events;
using HunterPie.Core.Domain.Process.Exceptions;
using HunterPie.Core.Game.Entity.Enemy;
using HunterPie.Core.Game.Entity.Game.Quest;
using HunterPie.Core.Game.Entity.Party;
using HunterPie.Core.Game.Enums;
using HunterPie.Core.Observability.Logging;
using HunterPie.Integrations.Datasources.Common.Monster;
using HunterPie.Integrations.Datasources.MonsterHunterRise.Services;
using HunterPie.Integrations.Datasources.MonsterHunterWilds;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Game;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Process;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Native;
using HunterPie.Platforms.Windows.Memory;
using HunterPie.Platforms.Windows.Process;
using System.Diagnostics;
using System.Numerics;

namespace HunterPie.Lite.Backend;

/// <summary>
/// Headless Monster Hunter Wilds host reusing HunterPie's official Core/Integrations/Platforms
/// without WPF, Poogie, accounts, Discord RPC, or native DLL injection.
/// - First-Hit-to-Death/Capture DPS: starts on first hit and locks frozen on kill, capture, or quest end.
/// - Breakable parts shown as fixed % when <= 1/3 HP remains and removed once broken.
/// - Severable parts shown with HP bar until severed.
/// - Ailments hidden at 0% by default (configurable), with full proc counters (Flash, Mount, Paralysis, etc.).
/// </summary>
public sealed class WildsBackendHost : IDisposable
{
    private const double ActiveCombatIdlePauseSec = 10.0;

    private sealed class MemberDpsState
    {
        public double FirstHitOffsetSec;
        public int LastDamage;
        public double LastHitClockSec;
        public double LastSampleClockSec;
        public double ActiveCombatSec;
    }

    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly LiteConfig _config;
    private readonly LiteLocalizationRepository _localization;
    private readonly SnapshotProjector _projector;
    private readonly LiteScanService _scanService;
    private readonly MHWildsProcessAttachStrategy _attachStrategy;
    private readonly WindowsProcessWatcher _watcher;
    private readonly DemoDataGenerator _demoGenerator;

    private readonly object _stateLock = new();

    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private readonly Dictionary<string, MemberDpsState> _memberDpsStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _damageResetBaseline = new(StringComparer.Ordinal);
    private readonly HashSet<int> _engagedOpenWorldKeys = new();
    private double? _combatFirstHitClockSec;
    private double? _combatFrozenElapsedSec;
    private double _lastDamageIncreaseClockSec;
    private bool _questEndedFreeze;
    private bool _awaitingNewOpenWorldFight;
    private int _frozenRawTotalDamage;
    private int _lastRawTotalDamage;
    private int _lastTotalDamage;
    private bool _hadLivingTargetMonster;
    private RawPartyState? _postQuestRawParty;
    private RawHuntSnapshot _latestRawSnapshot = RawHuntSnapshot.Empty;
    private LocalClientContext? _latestLocalContext;
    private Func<RawHuntSnapshot, LocalClientContext, RawHuntSnapshot>? _snapshotMerger;
    private string? _lastLoggedAutoRoomKey;

    private MHWildsContext? _context;
    private MHWildsMonsterTargetKeyManager? _targetKeyManager;
    private WeightedTargetDetectionService? _targetDetectionService;
    private WindowsGameProcess? _currentGameProcess;
    private WindowsMemory? _currentMemory;
    private bool _isGameFocused;
    private bool _isDemoMode;
    private bool _watcherStarted;
    private string _liveGameVersion = string.Empty;
    private Timer? _demoTimer;
    private BackendConnectionState _connectionState = BackendConnectionState.Waiting;
    private string _statusDetail = string.Empty;
    private OverlaySnapshot _latestSnapshot = OverlaySnapshot.Empty;
    private int _lastSnapshotDigest;
    private bool _disposed;

    public event Action<OverlaySnapshot>? SnapshotUpdated;
    public event Action<BackendConnectionState, string>? ConnectionStateChanged;

    public OverlaySnapshot LatestSnapshot => _latestSnapshot;
    public RawHuntSnapshot LatestRawSnapshot => _latestRawSnapshot;
    public LocalClientContext? LatestLocalContext => _latestLocalContext;
    public BackendConnectionState ConnectionState => _connectionState;
    public bool IsDemoMode => _isDemoMode;

    public event Action<RawHuntSnapshot, LocalClientContext>? RawSnapshotCaptured;

    public void SetSnapshotMerger(Func<RawHuntSnapshot, LocalClientContext, RawHuntSnapshot>? merger)
    {
        _snapshotMerger = merger;
        ForceRefreshSnapshot();
    }

    public WildsBackendHost(LiteConfig config, LiteLocalizationRepository localization, bool startInDemoMode = false)
    {
        _config = config;
        _localization = localization;
        _projector = new SnapshotProjector(config, localization);
        _isDemoMode = startInDemoMode;
        _demoGenerator = new DemoDataGenerator(localization);
        HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.SkipPartyMemberStatusReads = false;
        HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Player.MHWildsPlayer.ReadPartyMemberAffinityOnly = true;

        RegisterXmlMappers();

        _scanService = new LiteScanService(
            getPollingRateMs: () => _config.PollingRateMs,
            onTickCompleted: OnScanTickCompleted
        );

        _attachStrategy = new MHWildsProcessAttachStrategy();
        _watcher = new WindowsProcessWatcher([_attachStrategy]);
        _watcher.ProcessStart += OnProcessStart;
        _watcher.ProcessExit += OnProcessExit;
        _watcher.AttachFailed += OnAttachFailed;
    }

    public void Start()
    {
        if (!_watcherStarted)
        {
            _watcherStarted = true;
            _watcher.Start();
        }

        if (_isDemoMode)
        {
            StartDemoLoop();
            return;
        }

        PublishState(BackendConnectionState.Waiting, string.Empty);
    }

    public void SetDemoMode(bool enabled)
    {
        if (_isDemoMode == enabled)
            return;

        _isDemoMode = enabled;

        if (enabled)
        {
            // Keep live MH Wilds attachment, timers, and monster slot memories intact in the background!
            StartDemoLoop();
        }
        else
        {
            StopDemoLoop();

            bool hasLiveGame;
            lock (_stateLock)
                hasLiveGame = _context is not null && _currentGameProcess is not null;

            if (hasLiveGame)
            {
                _connectionState = BackendConnectionState.Attached;
                _statusDetail = _liveGameVersion;
                ConnectionStateChanged?.Invoke(_connectionState, _statusDetail);
                ForceRefreshSnapshot();
            }
            else
            {
                if (!_watcherStarted)
                {
                    _watcherStarted = true;
                    _watcher.Start();
                }
                PublishState(BackendConnectionState.Waiting, string.Empty);
            }
        }
    }

    public void RefreshLocalization() => ForceRefreshSnapshot();

    public void ResetDamageMeter()
    {
        lock (_stateLock)
        {
            _damageResetBaseline.Clear();
            if (_context?.Game is MHWildsGame game)
            {
                foreach (IPartyMember m in game.Player.Party.Members)
                {
                    string memberKey = $"{m.Slot}:{m.Name}:{m.Type}";
                    _damageResetBaseline[memberKey] = Math.Max(0, m.Damage);
                }
            }

            ResetCombatTimersUnsafe();
            _postQuestRawParty = null;
            _awaitingNewOpenWorldFight = false;
            _frozenRawTotalDamage = 0;
            _engagedOpenWorldKeys.Clear();
        }

        _logger.Info("Damage meter manually reset to 0.");
        ForceRefreshSnapshot();
    }

    public void OnOpenWorldResetModeChanged()
    {
        lock (_stateLock)
        {
            if (_config.DamageOptions.OpenWorldResetMode == OpenWorldDamageResetMode.KeepUntilMapChange)
                _targetKeyManager?.ClearCompletedOpenWorldMonsters();
        }
        ForceRefreshSnapshot();
    }

    public void RetryAttachAfterMapUpdate()
    {
        lock (_stateLock)
        {
            if (_disposed || _currentGameProcess is not null)
                return;
        }

        _logger.Info("Retrying Monster Hunter Wilds attach after downloading new address map...");
        _watcher.Start();
    }

    public void ForceRefreshSnapshot()
    {
        _lastSnapshotDigest = 0;
        if (_isDemoMode)
            PublishDemoTick(force: true);
        else
            OnScanTickCompleted(_scanService.ElapsedTime.Value);
    }

    /// <summary>
    /// Fast, thread-safe re-projection invoked when a remote Host state arrives over WebSocket:
    /// reuses the latest already-captured local snapshot without re-scanning game memory, racing timers,
    /// or forcing redundant DWM redraws on identical heartbeats.
    /// </summary>
    public void ReprojectFromRemoteUpdate()
    {
        if (_disposed || _isDemoMode)
            return;

        RawHuntSnapshot localRaw = Volatile.Read(ref _latestRawSnapshot);
        LocalClientContext? localCtx = Volatile.Read(ref _latestLocalContext);
        if (localCtx is null || localCtx.ConnectionState != BackendConnectionState.Attached)
            return;

        LocalClientContext freshCtx = localCtx with { SnapshotTimestampMs = Environment.TickCount64 };
        RawHuntSnapshot effectiveRaw = _snapshotMerger is { } merger
            ? merger(localRaw, freshCtx)
            : localRaw;

        OverlaySnapshot snapshot = _projector.Project(effectiveRaw, freshCtx);
        PublishSnapshot(snapshot, force: false);
    }

    private void PublishDemoTick(bool force)
    {
        RawHuntSnapshot raw = _demoGenerator.BuildRawSnapshot(out LocalClientContext localCtx);
        _latestRawSnapshot = raw;
        _latestLocalContext = localCtx;

        RawSnapshotCaptured?.Invoke(raw, localCtx);

        RawHuntSnapshot effectiveRaw = _snapshotMerger is { } merger
            ? merger(raw, localCtx)
            : raw;

        OverlaySnapshot snapshot = _projector.Project(effectiveRaw, localCtx);
        PublishSnapshot(snapshot, force);
    }

    private void StartDemoLoop()
    {
        StopDemoLoop();
        _connectionState = BackendConnectionState.Demo;
        _statusDetail = "DEMO";
        ConnectionStateChanged?.Invoke(_connectionState, _statusDetail);

        PublishDemoTick(force: true);
        _demoTimer = new Timer(_ =>
        {
            if (!_isDemoMode || _disposed)
                return;

            PublishDemoTick(force: false);
        }, null, 250, 250);
    }

    private void StopDemoLoop()
    {
        _demoTimer?.Dispose();
        _demoTimer = null;
    }

    private void OnProcessStart(object? sender, ProcessEventArgs e)
    {
        if (_disposed)
            return;

        lock (_stateLock)
        {
            DetachLiveGameUnsafe();

            if (e.Game is WindowsGameProcess winProcess)
            {
                _currentGameProcess = winProcess;
                _currentMemory = winProcess.Memory as WindowsMemory;
                _scanService.AttachMemory(_currentMemory);
                winProcess.Focus += OnGameFocus;
                winProcess.Blur += OnGameBlur;
                _isGameFocused = true;
            }

            var targetKeyManager = new MHWildsMonsterTargetKeyManager();
            _targetKeyManager = targetKeyManager;
            _context = new MHWildsContext(
                process: e.Game,
                scanService: _scanService,
                localizationRepository: _localization,
                monsterTargetKeyManager: targetKeyManager
            );

            _targetDetectionService = new WeightedTargetDetectionService(_context, Vector3.Distance);
            _targetDetectionService.Initialize();

            _context.Game.OnQuestStart += OnQuestStart;
            _context.Game.OnQuestEnd += OnQuestEnd;
            _context.Game.Player.OnStageUpdate += OnStageUpdate;
            _context.Game.OnMonsterSpawn += OnMonsterSpawn;
            _context.Game.OnMonsterDespawn += OnMonsterDespawn;

            foreach (IMonster existing in _context.Game.Monsters)
                HookMonsterLifecycle(existing);

            ResetCombatTimersUnsafe();
            _projector.ClearTransientState();
            _lastLoggedAutoRoomKey = null;
            _scanService.Start();
        }

        _liveGameVersion = e.Game.SystemProcess.MainModule?.FileVersionInfo.FileVersion ?? string.Empty;
        _logger.Info($"Attached to {e.Game.Name} in strict read-only mode (PID: {e.Game.SystemProcess.Id})");
        if (!_isDemoMode)
            PublishState(BackendConnectionState.Attached, _liveGameVersion);
    }

    private void HookMonsterLifecycle(IMonster monster)
    {
        monster.OnDeath -= OnMonsterKilledOrCaptured;
        monster.OnCapture -= OnMonsterKilledOrCaptured;
        monster.OnDeath += OnMonsterKilledOrCaptured;
        monster.OnCapture += OnMonsterKilledOrCaptured;
    }

    private void OnQuestStart(object? sender, IQuest quest)
    {
        lock (_stateLock)
        {
            // If Alma promoted an active open-world fight into a Field Survey quest on the SAME monster,
            // preserve the ongoing combat timer instead of resetting mid-fight!
            bool continuingSameFight = !_questEndedFreeze
                && !_awaitingNewOpenWorldFight
                && _combatFirstHitClockSec is not null
                && _engagedOpenWorldKeys.Count > 0
                && (_targetKeyManager?.AnyQuestTargetIn(_engagedOpenWorldKeys) ?? false);

            _damageResetBaseline.Clear();
            _postQuestRawParty = null;
            _awaitingNewOpenWorldFight = false;
            _frozenRawTotalDamage = 0;

            if (!continuingSameFight)
                ResetCombatTimersUnsafe();

            _engagedOpenWorldKeys.Clear();
        }
        _logger.Info($"Quest started (ID: {quest.Id})");
    }

    private void OnQuestEnd(object? sender, HunterPie.Core.Game.Events.QuestEndEventArgs e)
    {
        lock (_stateLock)
        {
            // Lock DPS timer frozen immediately on quest completion (covers BOTH kill and capture cleanly!)
            _questEndedFreeze = true;
            FreezeCombatTimerUnsafe(useLastHitTimestamp: false);
            if (_latestRawSnapshot.Party.Members.Any(static m => m.Damage > 0))
                _postQuestRawParty = _latestRawSnapshot.Party;
            _awaitingNewOpenWorldFight = true;
            _frozenRawTotalDamage = _lastRawTotalDamage;
            _engagedOpenWorldKeys.Clear();
        }
        _logger.Info($"Quest ended (Status: {e.Status}) — DPS timer frozen.");
    }

    private void OnStageUpdate(object? sender, EventArgs e)
    {
        lock (_stateLock)
        {
            if (_context?.Game.Quest is null)
            {
                ResetCombatTimersUnsafe();
                _damageResetBaseline.Clear();
                _postQuestRawParty = null;
                _awaitingNewOpenWorldFight = false;
                _frozenRawTotalDamage = 0;
                _engagedOpenWorldKeys.Clear();
                _projector.ClearTransientState();
            }
        }
    }

    private void OnMonsterSpawn(object? sender, IMonster monster)
    {
        HookMonsterLifecycle(monster);
        _logger.Info($"Monster spawned: {monster.Name} (ID: {monster.Id})");
    }

    private void OnMonsterDespawn(object? sender, IMonster monster)
    {
        monster.OnDeath -= OnMonsterKilledOrCaptured;
        monster.OnCapture -= OnMonsterKilledOrCaptured;

        lock (_stateLock)
        {
            if (_context?.Game is not MHWildsGame game)
                return;

            bool isOpenWorld = game.Quest is null;
            if (isOpenWorld)
            {
                HandleOpenWorldMonsterFinishedUnsafe(game, monster, useLastHitTimestamp: true);
            }
            else if (_combatFirstHitClockSec is not null
                && _combatFrozenElapsedSec is null
                && !HasLivingQuestOrEngagedMonster(game))
            {
                FreezeCombatTimerUnsafe(useLastHitTimestamp: true);
                _logger.Info($"Quest target despawned/captured ({monster.Name}) — DPS timer frozen.");
            }
        }
    }

    private void OnMonsterKilledOrCaptured(object? sender, EventArgs e)
    {
        IMonster? monster = sender as IMonster;
        if (monster is not null)
        {
            monster.OnDeath -= OnMonsterKilledOrCaptured;
            monster.OnCapture -= OnMonsterKilledOrCaptured;
            _logger.Info($"Monster defeated/captured: {monster.Name}");
        }

        lock (_stateLock)
        {
            if (_context?.Game is not MHWildsGame game)
                return;

            if (game.Quest is null)
            {
                HandleOpenWorldMonsterFinishedUnsafe(game, monster, useLastHitTimestamp: false);
            }
            else
            {
                // Multi-target quests: NEVER reset between targets; only freeze once ALL quest targets are defeated!
                bool anyTargetStillAlive = HasLivingQuestOrEngagedMonster(game);
                if (!anyTargetStillAlive)
                    FreezeCombatTimerUnsafe(useLastHitTimestamp: false);
            }
        }
    }

    private void HandleOpenWorldMonsterFinishedUnsafe(MHWildsGame game, IMonster? monster, bool useLastHitTimestamp)
    {
        OpenWorldDamageResetMode mode = _config.DamageOptions.OpenWorldResetMode;
        int finishedKey = monster is MHWildsMonster wm ? wm.TargetKey : 0;

        if (finishedKey != 0)
            _engagedOpenWorldKeys.Remove(finishedKey);

        if (mode != OpenWorldDamageResetMode.KeepUntilMapChange && finishedKey != 0)
            _targetKeyManager?.MarkCompletedOpenWorldMonster(finishedKey);

        if (HasLivingQuestOrEngagedMonster(game))
            return;

        if (mode == OpenWorldDamageResetMode.KeepUntilMapChange)
        {
            // Keep cumulative open-world session totals; just pause timer until hitting next monster
            if (_combatFirstHitClockSec is not null && _combatFrozenElapsedSec is null)
                FreezeCombatTimerUnsafe(useLastHitTimestamp);
            return;
        }

        if (_combatFirstHitClockSec is not null && _combatFrozenElapsedSec is null)
            FreezeCombatTimerUnsafe(useLastHitTimestamp);

        if (mode == OpenWorldDamageResetMode.ResetImmediatelyOnKill)
        {
            _postQuestRawParty = null;
            _damageResetBaseline.Clear();
            ResetCombatTimersUnsafe();
            _awaitingNewOpenWorldFight = true;
            _frozenRawTotalDamage = _lastRawTotalDamage;
            _engagedOpenWorldKeys.Clear();
            _logger.Info("Open-world monster defeated — damage meter cleared immediately.");
        }
        else // ResetOnNextMonster (Default)
        {
            if (_latestRawSnapshot.Party.Members.Any(static m => m.Damage > 0))
                _postQuestRawParty = _latestRawSnapshot.Party;
            _awaitingNewOpenWorldFight = true;
            _frozenRawTotalDamage = _lastRawTotalDamage;
            _engagedOpenWorldKeys.Clear();
            _logger.Info("Open-world monster defeated — final summary frozen until hitting next monster.");
        }
    }

    private static bool HasLivingQuestOrEngagedMonster(MHWildsGame game)
    {
        bool inQuest = game.Quest is not null;
        foreach (IMonster m in game.Monsters)
        {
            if (m.MaxHealth <= 1f || m.Health <= 0f)
                continue;
            if (m is MHWildsMonster wm && wm.IsDeadOrCaptured)
                continue;

            if (inQuest)
            {
                if (m is MHWildsMonster qm && qm.IsQuestTarget)
                    return true;
            }
            else if (m.Target == Target.Self || m.Health < m.MaxHealth - 1f)
            {
                return true;
            }
        }
        return false;
    }

    private void FreezeCombatTimerUnsafe(bool useLastHitTimestamp)
    {
        if (_combatFirstHitClockSec is not { } start || _combatFrozenElapsedSec is not null)
            return;

        double endClock = useLastHitTimestamp && _lastDamageIncreaseClockSec >= start
            ? _lastDamageIncreaseClockSec
            : _wallClock.Elapsed.TotalSeconds;

        _combatFrozenElapsedSec = Math.Max(1.0, endClock - start);
    }

    private void ResetCombatTimersUnsafe()
    {
        _memberDpsStates.Clear();
        _combatFirstHitClockSec = null;
        _combatFrozenElapsedSec = null;
        _lastDamageIncreaseClockSec = 0;
        _questEndedFreeze = false;
        _lastTotalDamage = 0;
        _hadLivingTargetMonster = false;
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        DetachLiveGame();
        _liveGameVersion = string.Empty;
        _logger.Info("Monster Hunter Wilds process closed.");
        if (!_isDemoMode)
            PublishState(BackendConnectionState.Waiting, string.Empty);
    }

    private void OnAttachFailed(object? sender, Exception ex)
    {
        if (_isDemoMode || _disposed)
            return;

        if (ex is UnauthorizedAccessException)
            PublishState(BackendConnectionState.AccessDenied, ex.Message);
        else if (ex is UnsupportedGamePatchException patchEx)
            PublishState(BackendConnectionState.UnsupportedPatch, patchEx.Version);
    }

    private void OnGameFocus(object? sender, EventArgs e)
    {
        _isGameFocused = true;
        OnScanTickCompleted(_scanService.ElapsedTime.Value);
    }

    private void OnGameBlur(object? sender, EventArgs e)
    {
        _isGameFocused = false;
        OnScanTickCompleted(_scanService.ElapsedTime.Value);
    }

    private void OnScanTickCompleted(long elapsedMicroseconds)
    {
        if (_disposed || _isDemoMode)
            return;

        MHWildsContext? ctx;
        WindowsGameProcess? proc;
        WindowsMemory? mem;
        WeightedTargetDetectionService? targetService;

        lock (_stateLock)
        {
            ctx = _context;
            proc = _currentGameProcess;
            mem = _currentMemory;
            targetService = _targetDetectionService;
        }

        if (ctx is null || proc is null || ctx.Game is not MHWildsGame game)
            return;

        long nowMs = Environment.TickCount64;
        nint gameHwnd = IntPtr.Zero;
        try
        {
            gameHwnd = proc.SystemProcess.MainWindowHandle;
            if (gameHwnd == IntPtr.Zero || !Win32.IsWindow(gameHwnd))
            {
                proc.SystemProcess.Refresh();
                gameHwnd = proc.SystemProcess.MainWindowHandle;
            }
        }
        catch { }

        bool isInQuest = game.Quest is not null;
        int questId = game.Quest?.Id ?? 0;
        int stageId = game.Player.StageId;
        bool isInHuntingZone = game.Player.InHuntingZone || isInQuest;

        if (!isInHuntingZone)
        {
            lock (_stateLock)
            {
                _postQuestRawParty = null;
                _awaitingNewOpenWorldFight = false;
                _frozenRawTotalDamage = 0;
                _damageResetBaseline.Clear();
                _engagedOpenWorldKeys.Clear();
                if (_questEndedFreeze)
                    ResetCombatTimersUnsafe();
            }
        }

        // --- 1. Capture neutral raw monster states + local targeting info ---
        List<RawMonsterState> rawMonsters = BuildRawMonsters(
            game,
            targetService,
            out int lockedTargetKey,
            out int lockedMonsterId,
            out int inferredTargetKey,
            out int inferredMonsterId);

        // Detect transition from having living quest/engaged monster -> none left (backup freeze for kills/captures)
        bool hasLivingNow = HasLivingQuestOrEngagedMonster(game);
        lock (_stateLock)
        {
            if (_hadLivingTargetMonster && !hasLivingNow && _combatFirstHitClockSec is not null && _combatFrozenElapsedSec is null)
                FreezeCombatTimerUnsafe(useLastHitTimestamp: false);

            if (hasLivingNow)
                _hadLivingTargetMonster = true;
        }

        // --- 2. Capture neutral raw party/damage state + local player identity ---
        RawPartyState rawParty = BuildRawPartyState(
            game,
            isInQuest,
            isInHuntingZone,
            questId,
            stageId,
            out string localPlayerName,
            out int localPlayerSlot);

        float cacheHitPct = 0f;
        if (mem is not null)
        {
            long hits = mem.CacheHits;
            long totalReads = hits + mem.CacheMisses + mem.DirectReads;
            if (totalReads > 0)
                cacheHitPct = (hits * 100f) / totalReads;
        }

        var rawSnapshot = new RawHuntSnapshot(
            IsInHuntingZone: isInHuntingZone,
            IsInQuest: isInQuest,
            QuestId: questId,
            StageId: stageId,
            Monsters: rawMonsters,
            Party: rawParty,
            TimestampMs: nowMs
        );

        var localContext = new LocalClientContext(
            ConnectionState: BackendConnectionState.Attached,
            StatusDetail: _statusDetail,
            GameWindowHandle: gameHwnd,
            IsGameFocused: _isGameFocused,
            IsInHuntingZone: isInHuntingZone,
            IsGameUiOpen: game.IsHudOpen,
            StageId: stageId,
            LocalPlayerName: localPlayerName,
            LocalPlayerSlot: localPlayerSlot,
            LocalWeapon: game.Player.Weapon.Id,
            LockedMonsterTargetKey: lockedTargetKey,
            LockedMonsterId: lockedMonsterId,
            InferredMonsterTargetKey: inferredTargetKey,
            InferredMonsterId: inferredMonsterId,
            LastScanMicroseconds: elapsedMicroseconds,
            CacheHitPercent: cacheHitPct,
            SnapshotTimestampMs: nowMs
        );

        Volatile.Write(ref _latestRawSnapshot, rawSnapshot);
        Volatile.Write(ref _latestLocalContext, localContext);

        // Lightweight read-only diagnostic log on auto-room changes (verifies Slot 0 in live multiplayer)
        AutoRoomIdentity? autoRoom = AutoRoomKeyCalculator.TryCompute(rawSnapshot, localContext);
        string? autoRoomKey = autoRoom?.RoomId;
        if (!string.Equals(autoRoomKey, _lastLoggedAutoRoomKey, StringComparison.Ordinal))
        {
            _lastLoggedAutoRoomKey = autoRoomKey;
            if (autoRoom is { } r)
            {
                _logger.Info($"[SyncDiag] AutoRoom={r.RoomId} Quest={rawSnapshot.QuestId} Stage={rawSnapshot.StageId} Self={localContext.LocalPlayerName}(Slot {localContext.LocalPlayerSlot}) Leader={r.LeaderName} Humans={r.HumanMemberCount} IsLocalLeader={r.IsLocalLeader}");
            }
        }

        RawSnapshotCaptured?.Invoke(rawSnapshot, localContext);

        RawHuntSnapshot effectiveRaw = _snapshotMerger is { } merger
            ? merger(rawSnapshot, localContext)
            : rawSnapshot;

        OverlaySnapshot snapshot = _projector.Project(effectiveRaw, localContext);
        PublishSnapshot(snapshot, force: false);
    }

    private static List<RawMonsterState> BuildRawMonsters(
        MHWildsGame game,
        WeightedTargetDetectionService? targetService,
        out int lockedTargetKey,
        out int lockedMonsterId,
        out int inferredTargetKey,
        out int inferredMonsterId)
    {
        lockedTargetKey = 0;
        lockedMonsterId = 0;
        inferredTargetKey = 0;
        inferredMonsterId = 0;

        if (game.Monsters.Count == 0)
            return [];

        var result = new List<RawMonsterState>(game.Monsters.Count);
        foreach (IMonster m in game.Monsters)
        {
            if (m.MaxHealth <= 1f)
                continue;

            MHWildsMonster? wildsMonster = m as MHWildsMonster;
            int targetKey = wildsMonster?.TargetKey ?? 0;
            bool isDead = (wildsMonster?.IsDeadOrCaptured ?? false) || m.Health <= 0f;
            bool isQuestTarget = wildsMonster?.IsQuestTarget ?? false;

            if (!isDead)
            {
                bool isLockedOn = m.Target == Target.Self || m.ManualTarget == Target.Self;
                if (isLockedOn && lockedMonsterId == 0)
                {
                    lockedTargetKey = targetKey;
                    lockedMonsterId = m.Id;
                }

                if (inferredMonsterId == 0 && targetService is not null && targetService.Infer(m) == Target.Self)
                {
                    inferredTargetKey = targetKey;
                    inferredMonsterId = m.Id;
                }
            }

            result.Add(new RawMonsterState(
                TargetKey: targetKey,
                MonsterId: m.Id,
                Variant: m.Variant,
                Health: Math.Max(0f, m.Health),
                MaxHealth: m.MaxHealth,
                CaptureThreshold: m.CaptureThreshold,
                IsEnraged: m.IsEnraged,
                EnrageTimer: m.Enrage.Timer,
                EnrageMaxTimer: m.Enrage.MaxTimer,
                Crown: m.Crown,
                IsQuestTarget: isQuestTarget,
                IsDeadOrCaptured: isDead,
                Parts: BuildRawPartStates(m),
                Ailments: BuildRawAilmentStates(m),
                Weaknesses: m.Weaknesses,
                FallbackName: m.Name
            ));
        }

        return result;
    }

    private static List<RawPartState> BuildRawPartStates(IMonster monster)
    {
        IReadOnlyList<MHWildsMonsterPart>? fastParts = monster is MHWildsMonster wildsMonster
            ? wildsMonster.PartsList
            : null;

        int count = fastParts?.Count ?? monster.Parts.Count;
        if (count == 0)
            return [];

        var result = new List<RawPartState>(count);
        IEnumerable<IMonsterPart> source = fastParts is not null ? fastParts : monster.Parts;
        foreach (IMonsterPart part in source)
        {
            MHWildsMonsterPart? wildsPart = part as MHWildsMonsterPart;
            bool isSeverable = part.Type == PartType.Severable;
            float current = isSeverable ? part.Sever : part.Health;
            float max = isSeverable ? part.MaxSever : part.MaxHealth;
            int breaks = isSeverable ? (wildsPart?.SeverBreaks ?? part.Count) : part.Count;
            int maxBreaks = wildsPart?.MaxBreaks ?? 1;
            bool isFullyBroken = wildsPart?.IsFullyBroken ?? false;

            result.Add(new RawPartState(
                Id: part.Id,
                Type: part.Type,
                Current: Math.Max(0f, current),
                Max: max,
                Breaks: breaks,
                MaxBreaks: maxBreaks,
                IsFullyBroken: isFullyBroken
            ));
        }

        return result;
    }

    private static List<RawAilmentState> BuildRawAilmentStates(IMonster monster)
    {
        IReadOnlyList<MHWildsMonsterAilment>? fastAilments = monster is MHWildsMonster wildsMonster
            ? wildsMonster.AilmentsList
            : null;

        int count = fastAilments?.Count ?? monster.Ailments.Count;
        if (count == 0)
            return [];

        var result = new List<RawAilmentState>(Math.Min(count, 24));
        IEnumerable<IMonsterAilment> source = fastAilments is not null ? fastAilments : monster.Ailments;
        foreach (IMonsterAilment ailment in source)
        {
            if (ailment.Id.StartsWith("unk", StringComparison.OrdinalIgnoreCase)
                || ailment.Id == "AILMENT_ENRAGE"
                || ailment.Id == "AILMENT_DUNG")
            {
                continue;
            }

            MHWildsMonsterAilment? wildsAilment = ailment as MHWildsMonsterAilment;
            bool isActive = ailment.Timer > 0.05f || (wildsAilment?.IsActiveFlag ?? false);

            result.Add(new RawAilmentState(
                Id: ailment.Id,
                BuildUp: ailment.BuildUp,
                MaxBuildUp: ailment.MaxBuildUp,
                Timer: ailment.Timer,
                MaxTimer: ailment.MaxTimer,
                Counter: ailment.Counter,
                IsActive: isActive,
                LastHitDelta: wildsAilment?.LastHitDelta ?? 0f,
                InferredProcDelta: wildsAilment?.InferredProcDelta ?? 0f,
                IsAtResistanceCap: wildsAilment?.IsAtResistanceCap ?? false,
                LastActiveDuration: wildsAilment?.LastActiveDuration ?? 0f,
                InitialActiveDuration: wildsAilment?.InitialActiveDuration ?? 0f
            ));
        }

        return result;
    }

    private RawPartyState BuildRawPartyState(
        MHWildsGame game,
        bool isInQuest,
        bool isInHuntingZone,
        int questId,
        int stageId,
        out string localPlayerName,
        out int localPlayerSlot)
    {
        // Always capture ALL party members (humans + NPCs) in raw snapshots so every synced client
        // can apply its own ShowNpcMembers preference locally.
        var rawMembers = new List<IPartyMember>(4);
        foreach (IPartyMember m in game.Player.Party.Members)
            rawMembers.Add(m);

        localPlayerName = game.Player.Name?.Trim() ?? string.Empty;
        localPlayerSlot = -1;
        int rawTotalDamage = 0;

        for (int i = 0; i < rawMembers.Count; i++)
        {
            IPartyMember m = rawMembers[i];
            rawTotalDamage += Math.Max(0, m.Damage);

            if (m.IsMyself && localPlayerSlot < 0)
            {
                localPlayerSlot = m.Slot;
                if (string.IsNullOrEmpty(localPlayerName) && !string.IsNullOrWhiteSpace(m.Name))
                    localPlayerName = m.Name.Trim();
            }
        }

        double nowSec = _wallClock.Elapsed.TotalSeconds;

        // Track currently engaged living open-world monsters so Alma's seamless quest promotion preserves DPS timer
        if (!isInQuest)
        {
            lock (_stateLock)
            {
                foreach (IMonster m in game.Monsters)
                {
                    if (m is MHWildsMonster wm && !wm.IsDeadOrCaptured && wm.TargetKey != 0
                        && wm.MaxHealth > 1f && wm.Health > 0f && wm.Health < wm.MaxHealth - 1f)
                    {
                        _engagedOpenWorldKeys.Add(wm.TargetKey);
                    }
                }
            }
        }

        // Race-free handling between an ended quest/open-world hunt and hitting the next open-world monster
        if (!isInQuest && isInHuntingZone)
        {
            lock (_stateLock)
            {
                if (_awaitingNewOpenWorldFight)
                {
                    if (rawTotalDamage == 0)
                    {
                        // Memory has finished clearing old monster damage -> ready for next monster's first hit!
                        _frozenRawTotalDamage = 0;
                        _damageResetBaseline.Clear();
                        _lastRawTotalDamage = 0;
                        if (_postQuestRawParty is { } preserved && preserved.Members.Any(static m => m.Damage > 0))
                            return preserved;
                        return BuildEmptyRawPartyState(rawMembers, game, isInQuest, questId, stageId);
                    }

                    // Still seeing the exact stale raw total for 1 scan tick before GetPartyAsync drops old TargetKey
                    if (_frozenRawTotalDamage > 0 && rawTotalDamage == _frozenRawTotalDamage)
                    {
                        if (_postQuestRawParty is { } preserved && preserved.Members.Any(static m => m.Damage > 0))
                            return preserved;
                        return BuildEmptyRawPartyState(rawMembers, game, isInQuest, questId, stageId);
                    }

                    // Fresh damage on a NEW living open-world monster detected! Start a clean new fight at 00:00!
                    bool newHitDetected = _frozenRawTotalDamage == 0
                        || rawTotalDamage < _frozenRawTotalDamage
                        || rawTotalDamage > _frozenRawTotalDamage + 15;

                    if (newHitDetected)
                    {
                        _awaitingNewOpenWorldFight = false;
                        _questEndedFreeze = false;
                        _postQuestRawParty = null;
                        _frozenRawTotalDamage = 0;
                        _damageResetBaseline.Clear();
                        ResetCombatTimersUnsafe();
                    }
                }
                else if (rawTotalDamage == 0 && _postQuestRawParty is { } preserved && preserved.Members.Any(static m => m.Damage > 0))
                {
                    return preserved;
                }
            }
        }

        // Apply optional manual reset baseline cleanly (auto-clears if raw memory resets below baseline)
        int[] adjustedDamages = new int[rawMembers.Count];
        int totalDamage = 0;
        lock (_stateLock)
        {
            _lastRawTotalDamage = rawTotalDamage;
            for (int i = 0; i < rawMembers.Count; i++)
            {
                IPartyMember m = rawMembers[i];
                int rawDmg = Math.Max(0, m.Damage);
                string memberKey = $"{m.Slot}:{m.Name}:{m.Type}";
                if (_damageResetBaseline.TryGetValue(memberKey, out int baseDmg))
                {
                    if (rawDmg < baseDmg)
                    {
                        _damageResetBaseline.Remove(memberKey);
                        adjustedDamages[i] = rawDmg;
                    }
                    else
                    {
                        adjustedDamages[i] = rawDmg - baseDmg;
                    }
                }
                else
                {
                    adjustedDamages[i] = rawDmg;
                }
                totalDamage += adjustedDamages[i];
            }
        }

        double currentCombatElapsedSec;
        bool isFrozen;

        lock (_stateLock)
        {
            if (totalDamage == 0 && _lastTotalDamage > 0)
            {
                ResetCombatTimersUnsafe();
            }
            else if (totalDamage > 0)
            {
                if (totalDamage > _lastTotalDamage)
                    _lastDamageIncreaseClockSec = nowSec;

                if (_combatFirstHitClockSec is null)
                {
                    // Start fight timer on the VERY FIRST HIT to the monster (never while in camp before hitting!)
                    _combatFirstHitClockSec = nowSec;
                    _combatFrozenElapsedSec = null;
                    _lastDamageIncreaseClockSec = nowSec;
                }
                else if (_combatFrozenElapsedSec is { } frozen && !_questEndedFreeze && totalDamage > _lastTotalDamage + 15)
                {
                    // Multi-monster hunt or KeepUntilMapChange resume (ignore stray +1..15 ticks and never unfreeze after quest end!)
                    _combatFirstHitClockSec = nowSec - frozen;
                    _combatFrozenElapsedSec = null;
                }
            }

            _lastTotalDamage = totalDamage;
            isFrozen = _combatFrozenElapsedSec.HasValue || _questEndedFreeze;
            currentCombatElapsedSec = _combatFrozenElapsedSec
                ?? (_combatFirstHitClockSec is { } start ? Math.Max(0.0, nowSec - start) : 0.0);
        }

        var memberStates = new List<RawPartyMemberState>(rawMembers.Count);
        for (int i = 0; i < rawMembers.Count; i++)
        {
            IPartyMember m = rawMembers[i];
            int dmg = adjustedDamages[i];
            string memberKey = $"{m.Slot}:{m.Name}:{m.Type}";
            float firstHitOffsetSec = 0f;
            float activeCombatSec = 1f;

            if (dmg > 0)
            {
                lock (_stateLock)
                {
                    if (!_memberDpsStates.TryGetValue(memberKey, out MemberDpsState? state))
                    {
                        state = new MemberDpsState
                        {
                            FirstHitOffsetSec = currentCombatElapsedSec,
                            LastDamage = dmg,
                            LastHitClockSec = nowSec,
                            LastSampleClockSec = nowSec,
                            ActiveCombatSec = 1.0
                        };
                        _memberDpsStates[memberKey] = state;
                    }
                    else
                    {
                        double deltaClock = Math.Clamp(nowSec - state.LastSampleClockSec, 0.0, 2.0);
                        state.LastSampleClockSec = nowSec;

                        if (dmg > state.LastDamage)
                        {
                            state.LastDamage = dmg;
                            state.LastHitClockSec = nowSec;
                        }

                        if (!isFrozen && (nowSec - state.LastHitClockSec) <= ActiveCombatIdlePauseSec)
                            state.ActiveCombatSec += deltaClock;
                    }

                    firstHitOffsetSec = (float)state.FirstHitOffsetSec;
                    activeCombatSec = (float)state.ActiveCombatSec;
                }
            }
            else
            {
                lock (_stateLock)
                    _memberDpsStates.Remove(memberKey);
            }

            bool isNpc = m.Type == MemberType.Companion;
            int hunterRank = isNpc ? 0 : Math.Max(0, m.MasterRank > 0 ? m.MasterRank : (m.IsMyself ? game.Player.HighRank : 0));
            memberStates.Add(new RawPartyMemberState(
                Name: string.IsNullOrWhiteSpace(m.Name) ? $"Hunter {m.Slot + 1}" : m.Name,
                Weapon: m.Weapon,
                Damage: dmg,
                Slot: m.Slot,
                IsNpc: isNpc,
                IsQuestLeader: m.Slot == 0 && !isNpc,
                FirstHitOffsetSec: firstHitOffsetSec,
                ActiveCombatSec: activeCombatSec,
                HunterRank: hunterRank,
                Affinity: ExtractMemberAffinity(m, isNpc),
                Platform: isNpc ? PlayerPlatform.Unknown : m.Platform
            ));
        }

        int deaths = game.Quest?.Deaths ?? 0;
        int maxDeaths = game.Quest?.MaxDeaths ?? 0;

        var result = new RawPartyState(
            IsInQuest: isInQuest,
            QuestId: questId,
            StageId: stageId,
            CombatElapsedSec: (float)currentCombatElapsedSec,
            IsCombatFrozen: isFrozen,
            QuestDeaths: deaths,
            QuestMaxDeaths: maxDeaths,
            Members: memberStates
        );

        // Keep post-quest snapshot synced with frozen values when quest has just ended
        if (_questEndedFreeze && totalDamage > 0)
            _postQuestRawParty = result;

        return result;
    }

    private static int? ExtractMemberAffinity(IPartyMember member, bool isNpc)
    {
        if (isNpc || member.Status is not { } status)
            return null;

        double val = status.Affinity;
        if (!double.IsFinite(val) || val < -100.0 || val > 300.0)
            return null;

        return (int)Math.Round(val);
    }

    private static RawPartyState BuildEmptyRawPartyState(
        List<IPartyMember> rawMembers,
        MHWildsGame game,
        bool isInQuest,
        int questId,
        int stageId)
    {
        var members = new List<RawPartyMemberState>(rawMembers.Count);
        for (int i = 0; i < rawMembers.Count; i++)
        {
            IPartyMember m = rawMembers[i];
            bool isNpc = m.Type == MemberType.Companion;
            int hunterRank = isNpc ? 0 : Math.Max(0, m.MasterRank > 0 ? m.MasterRank : (m.IsMyself ? game.Player.HighRank : 0));
            members.Add(new RawPartyMemberState(
                Name: string.IsNullOrWhiteSpace(m.Name) ? $"Hunter {m.Slot + 1}" : m.Name,
                Weapon: m.Weapon,
                Damage: 0,
                Slot: m.Slot,
                IsNpc: isNpc,
                IsQuestLeader: m.Slot == 0 && !isNpc,
                FirstHitOffsetSec: 0f,
                ActiveCombatSec: 1f,
                HunterRank: hunterRank,
                Affinity: ExtractMemberAffinity(m, isNpc),
                Platform: isNpc ? PlayerPlatform.Unknown : m.Platform
            ));
        }

        int deaths = game.Quest?.Deaths ?? 0;
        int maxDeaths = game.Quest?.MaxDeaths ?? 0;
        return new RawPartyState(
            IsInQuest: isInQuest,
            QuestId: questId,
            StageId: stageId,
            CombatElapsedSec: 0f,
            IsCombatFrozen: false,
            QuestDeaths: deaths,
            QuestMaxDeaths: maxDeaths,
            Members: members
        );
    }

    private void PublishState(BackendConnectionState state, string detail)
    {
        _connectionState = state;
        _statusDetail = detail;
        ConnectionStateChanged?.Invoke(state, detail);

        if (state != BackendConnectionState.Attached && state != BackendConnectionState.Demo)
        {
            PublishSnapshot(new OverlaySnapshot(
                ConnectionState: state,
                StatusDetail: detail,
                GameWindowHandle: IntPtr.Zero,
                IsGameFocused: false,
                IsInHuntingZone: false,
                IsInQuest: false,
                IsGameUiOpen: false,
                Monsters: Array.Empty<MonsterSnapshot>(),
                Damage: new DamageSnapshot(0, 0f, 0, 0, Array.Empty<PartyMemberSnapshot>()),
                LastScanMicroseconds: 0,
                CacheHitPercent: 0f,
                SnapshotTimestampMs: Environment.TickCount64
            ), force: true);
        }
    }

    private void PublishSnapshot(OverlaySnapshot snapshot, bool force)
    {
        int digest = ComputeVisualDigest(snapshot);
        if (!force && digest == _lastSnapshotDigest)
            return;

        _lastSnapshotDigest = digest;
        _latestSnapshot = snapshot;
        SnapshotUpdated?.Invoke(snapshot);
    }

    private static int ComputeVisualDigest(OverlaySnapshot s)
    {
        var hc = new HashCode();
        hc.Add(s.ConnectionState);
        hc.Add(s.GameWindowHandle);
        hc.Add(s.IsGameFocused);
        hc.Add(s.IsInHuntingZone);
        hc.Add(s.IsInQuest);
        hc.Add(s.IsGameUiOpen);
        hc.Add(s.Damage.TotalDamage);
        hc.Add((int)s.Damage.ElapsedSeconds);
        hc.Add(s.Damage.QuestDeaths);
        hc.Add(s.Damage.QuestMaxDeaths);

        for (int i = 0; i < s.Damage.Members.Count; i++)
        {
            PartyMemberSnapshot m = s.Damage.Members[i];
            hc.Add(m.Name);
            hc.Add(m.Damage);
            hc.Add(m.Weapon);
            hc.Add(m.IsMyself);
            hc.Add(m.IsNpc);
            hc.Add(m.HunterRank);
            hc.Add(m.Affinity);
            hc.Add(m.Platform);
            hc.Add((int)(m.Dps * 10f));
        }

        for (int i = 0; i < s.Monsters.Count; i++)
        {
            MonsterSnapshot mon = s.Monsters[i];
            hc.Add(mon.Id);
            hc.Add(mon.Name);
            hc.Add((int)(mon.Health * 10f));
            hc.Add((int)(mon.MaxHealth * 10f));
            hc.Add((int)(mon.CaptureThreshold * 100f));
            hc.Add(mon.IsEnraged);
            hc.Add((int)mon.EnrageTimer);
            hc.Add(mon.IsTargeted);
            hc.Add(mon.IsQuestTarget);
            hc.Add(mon.Crown);

            for (int p = 0; p < mon.Parts.Count; p++)
            {
                PartSnapshot part = mon.Parts[p];
                hc.Add(part.Id);
                hc.Add(part.Type);
                hc.Add((int)part.Current);
                hc.Add(part.Breaks);
            }

            for (int a = 0; a < mon.Ailments.Count; a++)
            {
                AilmentSnapshot ail = mon.Ailments[a];
                hc.Add(ail.Id);
                hc.Add((int)ail.BuildUp);
                hc.Add((int)(ail.Timer * 10f));
                hc.Add(ail.Counter);
                hc.Add(ail.IsActive);
                hc.Add(ail.IsAlmostReady);
                hc.Add(ail.EstimatedHitsRemaining);
                hc.Add(ail.IsEstimatedHitCount);
                hc.Add(ail.IsAtResistanceCap);
                hc.Add((int)(ail.LastActiveDuration * 10f));
            }
        }

        return hc.ToHashCode();
    }

    private void DetachLiveGame()
    {
        lock (_stateLock)
            DetachLiveGameUnsafe();
    }

    private void DetachLiveGameUnsafe()
    {
        _scanService.Stop();
        _scanService.AttachMemory(null);

        if (_context is not null)
        {
            _context.Game.OnQuestStart -= OnQuestStart;
            _context.Game.OnQuestEnd -= OnQuestEnd;
            _context.Game.Player.OnStageUpdate -= OnStageUpdate;
            _context.Game.OnMonsterSpawn -= OnMonsterSpawn;
            _context.Game.OnMonsterDespawn -= OnMonsterDespawn;

            foreach (IMonster m in _context.Game.Monsters)
            {
                m.OnDeath -= OnMonsterKilledOrCaptured;
                m.OnCapture -= OnMonsterKilledOrCaptured;
            }
        }

        _targetDetectionService?.Dispose();
        _targetDetectionService = null;
        _targetKeyManager = null;

        if (_currentGameProcess is not null)
        {
            _currentGameProcess.Focus -= OnGameFocus;
            _currentGameProcess.Blur -= OnGameBlur;
            _currentGameProcess = null;
        }

        _currentMemory = null;
        _context?.Dispose();
        _context = null;
        _isGameFocused = false;
        ResetCombatTimersUnsafe();
        _damageResetBaseline.Clear();
        _engagedOpenWorldKeys.Clear();
        _awaitingNewOpenWorldFight = false;
        _frozenRawTotalDamage = 0;
        _lastRawTotalDamage = 0;
        _postQuestRawParty = null;
        _latestRawSnapshot = RawHuntSnapshot.Empty;
        _latestLocalContext = null;
        _lastLoggedAutoRoomKey = null;
        _projector.ClearTransientState();
    }

    private static void RegisterXmlMappers()
    {
        MapFactory.Add(new GameTypeToGameProcessMapper());
        MapFactory.Add(new GameProcessToGameTypeMapper());
        MapFactory.Add(new XmlNodeToAbnormalityDefinitionMapper(new MHRAbnormalityFlagTypeParser()));
        MapFactory.Add(new XmlNodeToMonsterDefinitionMapper());
        MapFactory.Add(new XmlNodeToMonsterPartDefinitionMapper());
        MapFactory.Add(new XmlNodeToMonsterSizeDefinitionMapper());
        MapFactory.Add(new XmlNodeToAilmentDefinitionMapper());
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopDemoLoop();
        _watcher.ProcessStart -= OnProcessStart;
        _watcher.ProcessExit -= OnProcessExit;
        _watcher.AttachFailed -= OnAttachFailed;
        _watcher.Dispose();
        DetachLiveGame();
        _scanService.Dispose();
    }
}
