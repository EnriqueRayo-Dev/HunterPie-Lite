using HunterPie.Core.Client.Configuration.Enums;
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
using HunterPie.Platforms.Windows.Memory;
using HunterPie.Platforms.Windows.Process;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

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
    private const float BreakableVisibleThreshold = (1f / 3f) + 0.002f;

    private sealed class MemberDpsState
    {
        public double FirstHitOffsetSec;
        public int LastDamage;
        public double LastHitClockSec;
        public double LastSampleClockSec;
        public double ActiveCombatSec;
    }

    /// <summary>
    /// Tracks first-seen pill slot order per monster instance so once an ailment or breakable part
    /// appears on screen it keeps its exact position instead of shifting around as others appear/decay.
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

    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly LiteConfig _config;
    private readonly LiteLocalizationRepository _localization;
    private readonly LiteScanService _scanService;
    private readonly MHWildsProcessAttachStrategy _attachStrategy;
    private readonly WindowsProcessWatcher _watcher;
    private readonly DemoDataGenerator _demoGenerator;

    private readonly ConcurrentDictionary<string, (float val, int count, long lastMs)> _activityTracker = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<IMonster, MonsterSlotMemory> _monsterSlotMemories = new();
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
    private DamageSnapshot? _postQuestDamageSnapshot;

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
    public bool IsDemoMode => _isDemoMode;

    public WildsBackendHost(LiteConfig config, LiteLocalizationRepository localization, bool startInDemoMode = false)
    {
        _config = config;
        _localization = localization;
        _isDemoMode = startInDemoMode;
        _demoGenerator = new DemoDataGenerator(localization);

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
            _postQuestDamageSnapshot = null;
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

    public void ForceRefreshSnapshot()
    {
        _lastSnapshotDigest = 0;
        if (_isDemoMode)
            PublishSnapshot(_demoGenerator.BuildSnapshot(), force: true);
        else
            OnScanTickCompleted(_scanService.ElapsedTime.Value);
    }

    private void StartDemoLoop()
    {
        StopDemoLoop();
        _connectionState = BackendConnectionState.Demo;
        _statusDetail = "DEMO";
        ConnectionStateChanged?.Invoke(_connectionState, _statusDetail);

        PublishSnapshot(_demoGenerator.BuildSnapshot(), force: true);
        _demoTimer = new Timer(_ =>
        {
            if (!_isDemoMode || _disposed)
                return;

            PublishSnapshot(_demoGenerator.BuildSnapshot(), force: false);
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
            _activityTracker.Clear();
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
            _postQuestDamageSnapshot = null;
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
            if (_latestSnapshot.Damage.TotalDamage > 0)
                _postQuestDamageSnapshot = _latestSnapshot.Damage;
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
                _postQuestDamageSnapshot = null;
                _awaitingNewOpenWorldFight = false;
                _frozenRawTotalDamage = 0;
                _engagedOpenWorldKeys.Clear();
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
            _postQuestDamageSnapshot = null;
            _damageResetBaseline.Clear();
            ResetCombatTimersUnsafe();
            _awaitingNewOpenWorldFight = true;
            _frozenRawTotalDamage = _lastRawTotalDamage;
            _engagedOpenWorldKeys.Clear();
            _logger.Info("Open-world monster defeated — damage meter cleared immediately.");
        }
        else // ResetOnNextMonster (Default)
        {
            if (_latestSnapshot.Damage.TotalDamage > 0)
                _postQuestDamageSnapshot = _latestSnapshot.Damage;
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
        try { gameHwnd = proc.SystemProcess.MainWindowHandle; } catch { }

        bool isInQuest = game.Quest is not null;
        bool isInHuntingZone = game.Player.InHuntingZone || isInQuest;

        if (!isInHuntingZone)
        {
            lock (_stateLock)
            {
                _postQuestDamageSnapshot = null;
                _awaitingNewOpenWorldFight = false;
                _frozenRawTotalDamage = 0;
                _damageResetBaseline.Clear();
                _engagedOpenWorldKeys.Clear();
                if (_questEndedFreeze)
                    ResetCombatTimersUnsafe();
            }
        }

        // --- 1. Select & filter living monsters according to TargetFilter ---
        List<MonsterSnapshot> monsterSnapshots = BuildFilteredMonsters(game, targetService, isInQuest, nowMs);

        // Detect transition from having living quest/engaged monster -> none left (backup freeze for kills/captures)
        bool hasLivingNow = HasLivingQuestOrEngagedMonster(game);
        lock (_stateLock)
        {
            if (_hadLivingTargetMonster && !hasLivingNow && _combatFirstHitClockSec is not null && _combatFrozenElapsedSec is null)
                FreezeCombatTimerUnsafe(useLastHitTimestamp: false);

            if (hasLivingNow)
                _hadLivingTargetMonster = true;
        }

        // --- 2. Build Party / Real First-Hit-to-Death/Capture DPS snapshot ---
        DamageSnapshot damageSnapshot = BuildDamageSnapshot(game, isInQuest, isInHuntingZone);

        float cacheHitPct = 0f;
        if (mem is not null)
        {
            long hits = mem.CacheHits;
            long totalReads = hits + mem.CacheMisses + mem.DirectReads;
            if (totalReads > 0)
                cacheHitPct = (hits * 100f) / totalReads;
        }

        var snapshot = new OverlaySnapshot(
            ConnectionState: BackendConnectionState.Attached,
            StatusDetail: _statusDetail,
            GameWindowHandle: gameHwnd,
            IsGameFocused: _isGameFocused,
            IsInHuntingZone: isInHuntingZone,
            IsInQuest: isInQuest,
            IsGameUiOpen: game.IsHudOpen,
            Monsters: monsterSnapshots,
            Damage: damageSnapshot,
            LastScanMicroseconds: elapsedMicroseconds,
            CacheHitPercent: cacheHitPct,
            SnapshotTimestampMs: nowMs
        );

        PublishSnapshot(snapshot, force: false);
    }

    private List<MonsterSnapshot> BuildFilteredMonsters(
        MHWildsGame game,
        WeightedTargetDetectionService? targetService,
        bool isInQuest,
        long nowMs)
    {
        var alive = new List<(IMonster monster, bool isLockedOn, bool isQuestTarget, bool isInferred)>(game.Monsters.Count);
        foreach (IMonster m in game.Monsters)
        {
            if (m.MaxHealth <= 1f || m.Health <= 0f)
                continue;

            bool isDead = m is MHWildsMonster wm && wm.IsDeadOrCaptured;
            if (isDead)
                continue;

            bool isLockedOn = m.Target == Target.Self || m.ManualTarget == Target.Self;
            bool isQuestTarget = m is MHWildsMonster wildsM && wildsM.IsQuestTarget;
            bool isInferred = targetService is not null && targetService.Infer(m) == Target.Self;

            alive.Add((m, isLockedOn, isQuestTarget, isInferred));
        }

        if (alive.Count == 0)
            return [];

        var selected = new List<(IMonster monster, bool isLockedOn, bool isQuestTarget)>(3);
        MonsterTargetFilter filter = _config.MonsterOptions.TargetFilter;

        switch (filter)
        {
            case MonsterTargetFilter.LockOnOnly:
                foreach (var entry in alive)
                {
                    if (entry.isLockedOn)
                        selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                }
                break;

            case MonsterTargetFilter.MarkedAndQuest:
                foreach (var entry in alive)
                {
                    if (entry.isLockedOn)
                        selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                }

                if (selected.Count == 0 && isInQuest)
                {
                    foreach (var entry in alive)
                    {
                        if (entry.isQuestTarget)
                            selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                    }
                }

                if (selected.Count == 0)
                {
                    foreach (var entry in alive)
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
                foreach (var entry in alive)
                {
                    if (entry.isLockedOn)
                        selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                }
                if (selected.Count == 0)
                {
                    foreach (var entry in alive)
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
                foreach (var entry in alive)
                    selected.Add((entry.monster, entry.isLockedOn, entry.isQuestTarget));
                break;
        }

        if (selected.Count == 0)
            return [];

        Weapon localWeapon = game.Player.Weapon.Id;
        var snapshots = new List<MonsterSnapshot>(selected.Count);
        foreach (var (monster, isLockedOn, isQuestTarget) in selected)
        {
            snapshots.Add(new MonsterSnapshot(
                Id: monster.Id,
                Name: monster.Name,
                Health: Math.Max(0f, monster.Health),
                MaxHealth: monster.MaxHealth,
                CaptureThreshold: monster.CaptureThreshold,
                IsEnraged: monster.IsEnraged,
                EnrageTimer: monster.Enrage.Timer,
                EnrageMaxTimer: monster.Enrage.MaxTimer,
                Crown: monster.Crown,
                IsTargeted: isLockedOn,
                IsQuestTarget: isQuestTarget,
                Parts: BuildPartSnapshots(monster, nowMs),
                Ailments: BuildAilmentSnapshots(monster, localWeapon, nowMs),
                Weaknesses: monster.Weaknesses
            ));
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

    private DamageSnapshot BuildDamageSnapshot(MHWildsGame game, bool isInQuest, bool isInHuntingZone)
    {
        var rawMembers = new List<IPartyMember>(4);
        foreach (IPartyMember m in game.Player.Party.Members)
        {
            if (!_config.DamageOptions.ShowNpcMembers && m.Type == MemberType.Companion)
                continue;
            rawMembers.Add(m);
        }

        int rawTotalDamage = 0;
        for (int i = 0; i < rawMembers.Count; i++)
            rawTotalDamage += Math.Max(0, rawMembers[i].Damage);

        double nowSec = _wallClock.Elapsed.TotalSeconds;
        DpsTimerMode timerMode = _config.DamageOptions.TimerMode;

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
                        if (_postQuestDamageSnapshot is { TotalDamage: > 0 } preserved)
                            return preserved;
                        return BuildEmptyPartyDamageSnapshot(rawMembers, game);
                    }

                    // Still seeing the exact stale raw total for 1 scan tick before GetPartyAsync drops old TargetKey
                    if (_frozenRawTotalDamage > 0 && rawTotalDamage == _frozenRawTotalDamage)
                    {
                        if (_postQuestDamageSnapshot is { TotalDamage: > 0 } preserved)
                            return preserved;
                        return BuildEmptyPartyDamageSnapshot(rawMembers, game);
                    }

                    // Fresh damage on a NEW living open-world monster detected! Start a clean new fight at 00:00!
                    bool newHitDetected = _frozenRawTotalDamage == 0
                        || rawTotalDamage < _frozenRawTotalDamage
                        || rawTotalDamage > _frozenRawTotalDamage + 15;

                    if (newHitDetected)
                    {
                        _awaitingNewOpenWorldFight = false;
                        _questEndedFreeze = false;
                        _postQuestDamageSnapshot = null;
                        _frozenRawTotalDamage = 0;
                        _damageResetBaseline.Clear();
                        ResetCombatTimersUnsafe();
                    }
                }
                else if (rawTotalDamage == 0 && _postQuestDamageSnapshot is { TotalDamage: > 0 } preserved)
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

        var memberSnapshots = new List<PartyMemberSnapshot>(rawMembers.Count);
        for (int i = 0; i < rawMembers.Count; i++)
        {
            IPartyMember m = rawMembers[i];
            int dmg = adjustedDamages[i];
            float pct = totalDamage > 0 ? (float)dmg / totalDamage : 0f;
            string memberKey = $"{m.Slot}:{m.Name}:{m.Type}";

            float dps = 0f;
            if (dmg > 0)
            {
                double denomSec;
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

                    denomSec = timerMode == DpsTimerMode.ActiveCombatOnly
                        ? Math.Max(1.0, state.ActiveCombatSec)
                        : Math.Max(1.0, currentCombatElapsedSec - state.FirstHitOffsetSec);
                }

                dps = (float)(dmg / denomSec);
            }
            else
            {
                lock (_stateLock)
                    _memberDpsStates.Remove(memberKey);
            }

            memberSnapshots.Add(new PartyMemberSnapshot(
                Name: string.IsNullOrWhiteSpace(m.Name) ? $"Hunter {m.Slot + 1}" : m.Name,
                Weapon: m.Weapon,
                WeaponName: _localization.LocalizeWeapon(m.Weapon),
                Damage: dmg,
                Dps: dps,
                Percentage: pct,
                Slot: m.Slot,
                IsMyself: m.IsMyself,
                IsNpc: m.Type == MemberType.Companion
            ));
        }

        memberSnapshots.Sort(static (a, b) =>
        {
            int dmgCmp = b.Damage.CompareTo(a.Damage);
            return dmgCmp != 0 ? dmgCmp : a.Slot.CompareTo(b.Slot);
        });

        int deaths = game.Quest?.Deaths ?? 0;
        int maxDeaths = game.Quest?.MaxDeaths ?? 0;

        var result = new DamageSnapshot(totalDamage, (float)currentCombatElapsedSec, deaths, maxDeaths, memberSnapshots);

        // Keep post-quest snapshot synced with frozen values when quest has just ended
        if (_questEndedFreeze && totalDamage > 0)
            _postQuestDamageSnapshot = result;

        return result;
    }

    private DamageSnapshot BuildEmptyPartyDamageSnapshot(List<IPartyMember> rawMembers, MHWildsGame game)
    {
        var members = new List<PartyMemberSnapshot>(rawMembers.Count);
        for (int i = 0; i < rawMembers.Count; i++)
        {
            IPartyMember m = rawMembers[i];
            members.Add(new PartyMemberSnapshot(
                Name: string.IsNullOrWhiteSpace(m.Name) ? $"Hunter {m.Slot + 1}" : m.Name,
                Weapon: m.Weapon,
                WeaponName: _localization.LocalizeWeapon(m.Weapon),
                Damage: 0,
                Dps: 0f,
                Percentage: 0f,
                Slot: m.Slot,
                IsMyself: m.IsMyself,
                IsNpc: m.Type == MemberType.Companion
            ));
        }

        int deaths = game.Quest?.Deaths ?? 0;
        int maxDeaths = game.Quest?.MaxDeaths ?? 0;
        return new DamageSnapshot(0, 0f, deaths, maxDeaths, members);
    }

    private List<PartSnapshot> BuildPartSnapshots(IMonster monster, long nowMs)
    {
        MonsterWidgetOptions opts = _config.MonsterOptions;
        if (!opts.ShowParts || (!opts.ShowSeverableParts && !opts.ShowBreakableParts))
            return [];

        IReadOnlyList<MHWildsMonsterPart>? fastParts = monster is MHWildsMonster wildsMonster
            ? wildsMonster.PartsList
            : null;

        MonsterSlotMemory slotMemory = _monsterSlotMemories.GetOrCreateValue(monster);
        int count = fastParts?.Count ?? monster.Parts.Count;
        var severables = new List<PartSnapshot>(4);
        var breakables = new List<(PartSnapshot snap, int slot)>(Math.Min(count, 16));

        int idx = 0;
        IEnumerable<IMonsterPart> source = fastParts is not null ? fastParts : monster.Parts;
        foreach (IMonsterPart part in source)
        {
            MHWildsMonsterPart? wildsPart = part as MHWildsMonsterPart;
            int maxBreaks = wildsPart?.MaxBreaks ?? 1;
            bool isFullyBroken = wildsPart?.IsFullyBroken ?? false;

            if (part.Type == PartType.Severable && opts.ShowSeverableParts)
            {
                float max = part.MaxSever;
                float current = part.Sever;
                bool severed = isFullyBroken || (max > 0.5f && current <= 0.1f && (wildsPart?.SeverBreaks ?? part.Count) > 0);
                if (max > 0.5f && (!severed || !opts.HideBrokenParts))
                {
                    float remainingRatio = severed ? 0f : Math.Clamp(current / max, 0f, 1f);
                    bool passesVisibility = severed || opts.SeverableVisibility switch
                    {
                        SeverableVisibilityMode.OnFirstDamage => remainingRatio < 0.999f,
                        SeverableVisibilityMode.BelowHalf => remainingRatio <= 0.502f,
                        SeverableVisibilityMode.BelowOneThird => remainingRatio <= BreakableVisibleThreshold,
                        _ => true // AlwaysShow
                    };

                    if (passesVisibility)
                    {
                        string trackKey = $"P:{monster.Id}:{idx}:{part.Id}";
                        long lastChanged = TrackActivity(trackKey, current, wildsPart?.SeverBreaks ?? part.Count, nowMs);
                        if (opts.AutoHideInactiveParts && !severed && (nowMs - lastChanged) > 20_000)
                        {
                            idx++;
                            continue;
                        }

                        severables.Add(new PartSnapshot(
                            Id: part.Id,
                            DisplayName: _localization.LocalizePart(part.Id),
                            Current: severed ? 0f : Math.Max(0f, current),
                            Max: max,
                            Breaks: wildsPart?.SeverBreaks ?? part.Count,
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
                float max = part.MaxHealth;
                float current = part.Health;
                bool broken = isFullyBroken || (max > 0.5f && current <= 0.1f && part.Count > 0);
                if (max > 0.5f && (!broken || !opts.HideBrokenParts))
                {
                    float remainingRatio = broken ? 0f : Math.Clamp(current / max, 0f, 1f);
                    bool passesVisibility = broken || opts.BreakableVisibility switch
                    {
                        BreakableVisibilityMode.BelowHalf => remainingRatio <= 0.502f,
                        BreakableVisibilityMode.OnFirstDamage => remainingRatio < 0.999f,
                        BreakableVisibilityMode.AlwaysShow => true,
                        _ => remainingRatio <= BreakableVisibleThreshold // BelowOneThird
                    };

                    if (passesVisibility)
                    {
                        string trackKey = $"P:{monster.Id}:{idx}:{part.Id}";
                        long lastChanged = TrackActivity(trackKey, current, part.Count, nowMs);
                        if (opts.AutoHideInactiveParts && !broken && (nowMs - lastChanged) > 20_000)
                        {
                            idx++;
                            continue;
                        }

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
                            Breaks: part.Count,
                            MaxBreaks: maxBreaks,
                            IsFullyBroken: broken,
                            Type: PartType.Breakable,
                            LastChangedMs: lastChanged
                        ), slot));
                    }
                }
            }

            idx++;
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

    private List<AilmentSnapshot> BuildAilmentSnapshots(IMonster monster, Weapon localWeapon, long nowMs)
    {
        if (!_config.MonsterOptions.ShowAilments)
            return [];

        IReadOnlyList<MHWildsMonsterAilment>? fastAilments = monster is MHWildsMonster wildsMonster
            ? wildsMonster.AilmentsList
            : null;

        IEnumerable<IMonsterAilment> source = fastAilments is not null ? fastAilments : monster.Ailments;
        AilmentVisibilityMode visMode = _config.MonsterOptions.AilmentVisibility;
        MonsterSlotMemory slotMemory = _monsterSlotMemories.GetOrCreateValue(monster);

        var deduped = new Dictionary<string, AilmentSnapshot>(StringComparer.Ordinal);

        int idx = 0;
        foreach (IMonsterAilment ailment in source)
        {
            if (ailment.Id.StartsWith("unk", StringComparison.OrdinalIgnoreCase)
                || ailment.Id == "AILMENT_ENRAGE"
                || ailment.Id == "AILMENT_DUNG"
                || !_config.MonsterOptions.IsAilmentEnabled(ailment.Id))
            {
                idx++;
                continue;
            }

            MHWildsMonsterAilment? wildsAilment = ailment as MHWildsMonsterAilment;
            bool isActive = ailment.Timer > 0.05f || (wildsAilment?.IsActiveFlag ?? false);
            bool hasBuildup = ailment.MaxBuildUp > 0.1f && ailment.BuildUp > 0.1f;
            bool hasProcs = ailment.Counter > 0;
            bool isCoreStatus = AilmentFixedOrder.ContainsKey(ailment.Id);
            bool hasAnyTouch = isActive || hasBuildup || hasProcs;

            string trackKey = $"A:{monster.Id}:{idx}:{ailment.Id}";
            float metric = isActive ? ailment.Timer : ailment.BuildUp;
            long lastChanged = TrackActivity(trackKey, metric, ailment.Counter, nowMs);

            // Pin first-seen order whenever an ailment becomes active/building/counted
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
                _ => alreadyPinned // StickyOnceTriggered (default)
            };

            if (shouldInclude && _config.MonsterOptions.AutoHideInactiveAilments && !isActive && (nowMs - lastChanged) > 20_000)
                shouldInclude = false;

            if (!shouldInclude)
            {
                idx++;
                continue;
            }

            float lastHitDelta = wildsAilment?.LastHitDelta ?? 0f;
            float fallbackHitDelta = ComputeFallbackHitDelta(ailment.Id, wildsAilment?.InferredProcDelta ?? 0f, localWeapon);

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
                LastHitDelta: lastHitDelta,
                FallbackHitDelta: fallbackHitDelta,
                IsAtResistanceCap: wildsAilment?.IsAtResistanceCap ?? false,
                LastActiveDuration: wildsAilment?.LastActiveDuration ?? 0f,
                InitialActiveDuration: wildsAilment?.InitialActiveDuration ?? 0f
            );

            if (!deduped.TryGetValue(ailment.Id, out AilmentSnapshot? existing))
            {
                deduped[ailment.Id] = candidate;
            }
            else
            {
                // Merge duplicate IDs safely: preserve combined proc counter, cap flag, durations, and best hit delta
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

            idx++;
        }

        var result = new List<AilmentSnapshot>(deduped.Values);
        // Preserve sticky first-seen slot order so pills NEVER shift when new statuses appear!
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

    /// <summary>
    /// Baseline single-hit buildup estimate used ONLY after a 1-hit proc (e.g. Parry 1 -> 201)
    /// before an intermediate partial hit calibrates LastHitDelta from real memory reads.
    /// </summary>
    private static float ComputeFallbackHitDelta(string ailmentId, float inferredProcDelta, Weapon localWeapon)
    {
        if (ailmentId == "AILMENT_OFFSET")
        {
            return localWeapon switch
            {
                Weapon.Hammer or Weapon.HuntingHorn => 150f,
                Weapon.SwitchAxe or Weapon.HeavyBowgun => 50f,
                Weapon.Greatsword or Weapon.InsectGlaive => 100f,
                _ => inferredProcDelta > 10f ? inferredProcDelta : 100f
            };
        }

        if (ailmentId is "AILMENT_POWERCLASH" or "AILMENT_MOUNT")
            return inferredProcDelta > 5f ? inferredProcDelta : 50f;

        return 0f;
    }

    private long TrackActivity(string key, float value, int count, long nowMs)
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

        for (int i = 0; i < s.Damage.Members.Count; i++)
        {
            PartyMemberSnapshot m = s.Damage.Members[i];
            hc.Add(m.Name);
            hc.Add(m.Damage);
            hc.Add(m.Weapon);
            hc.Add((int)(m.Dps * 10f));
        }

        for (int i = 0; i < s.Monsters.Count; i++)
        {
            MonsterSnapshot mon = s.Monsters[i];
            hc.Add(mon.Id);
            hc.Add(mon.Name);
            hc.Add((int)(mon.Health * 10f));
            hc.Add((int)(mon.MaxHealth * 10f));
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
        _postQuestDamageSnapshot = null;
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
