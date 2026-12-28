using HunterPie.Core.Domain.Interfaces;
using HunterPie.Core.Extensions;
using HunterPie.Core.Game.Data.Definitions;
using HunterPie.Integrations.Datasources.Common.Entity.Enemy;
using HunterPie.Integrations.Datasources.MonsterHunterWilds.Definitions.Monster;

namespace HunterPie.Integrations.Datasources.MonsterHunterWilds.Entity.Enemy;

public sealed class MHWildsMonsterAilment(AilmentDefinition definition) : CommonAilment(definition), IUpdatable<MHWildsAilment>, IUpdatable<MHWildsBuildUp>
{
    private bool _isActive;
    private bool _countedCurrentActiveCycle;
    private bool _hasInitializedBuildUp;
    private bool _hasEverBumpedMax;
    private bool _pendingCapCheck;
    private float _maxBuildUpAtProcStart;
    private float _lastBuildUp;
    private float _lastMaxBuildUp;
    private readonly float[] _recentHitDeltas = new float[4];
    private int _recentHitDeltaCount;
    private int _recentHitDeltaWriteIndex;
    private long _lastUpdateMs;
    private long _lastCounterIncrementMs = long.MinValue / 2;

    /// <summary>Raw active state flag from game memory (covers active mechanics even when Timer.Max == 0).</summary>
    internal bool IsActiveFlag => _isActive;

    /// <summary>True once a rising buildup ailment triggers a proc and its MaxBuildUp stops increasing (actual game resistance cap).</summary>
    internal bool IsAtResistanceCap { get; private set; }

    /// <summary>Duration (MaxTimer) observed on the first activation of this status/trap.</summary>
    internal float InitialActiveDuration { get; private set; }

    /// <summary>Duration (MaxTimer) observed on the most recent activation of this status/trap.</summary>
    internal float LastActiveDuration { get; private set; }

    /// <summary>Most recent positive buildup jump caused by a hit (used to estimate hits remaining for Parry/Mount/PowerClash).</summary>
    internal float LastHitDelta { get; private set; }

    /// <summary>Fallback single-hit delta inferred if a 1-hit proc happened before any partial buildup jump was observed.</summary>
    internal float InferredProcDelta { get; private set; }

    public override string Id { get; protected set; } = definition.String;


    private int _counter;
    public override int Counter
    {
        get => _counter;
        protected set
        {
            if (_counter == value)
                return;

            _counter = value;
            this.Dispatch(
                toDispatch: _onCounterUpdate,
                data: this
            );
        }
    }

    private float _timer;
    public override float Timer
    {
        get => _timer;
        protected set
        {
            if (_timer.Equals(value))
                return;

            _timer = value;
            this.Dispatch(
                toDispatch: _onTimerUpdate,
                data: this
            );
        }
    }

    public override float MaxTimer { get; protected set; }

    private float _buildUp;
    public override float BuildUp
    {
        get => _buildUp;
        protected set
        {
            if (_buildUp.Equals(value))
                return;

            _buildUp = value;
            this.Dispatch(
                toDispatch: _onBuildUpUpdate,
                data: this
            );
        }
    }

    public override float MaxBuildUp { get; protected set; }

    private long _lastActiveEndMs = long.MinValue / 2;

    public void Update(MHWildsAilment data)
    {
        bool isActive = data.IsActive == 1 || (data.Timer.Max > 0.1f && data.Timer.Current > 0.05f && data.Timer.Current < data.Timer.Max);
        long nowMs = Environment.TickCount64;

        if (isActive && !_isActive)
        {
            if (nowMs - _lastCounterIncrementMs > 1500)
            {
                Counter++;
                _lastCounterIncrementMs = nowMs;
            }
            _countedCurrentActiveCycle = true;

            if (MaxBuildUp > 0.1f)
            {
                _maxBuildUpAtProcStart = MaxBuildUp;
                _pendingCapCheck = true;
            }
        }
        else if (!isActive && _isActive)
        {
            _lastActiveEndMs = nowMs;
        }

        if (isActive && data.Timer.Max > 0.5f)
        {
            LastActiveDuration = data.Timer.Max;
            if (InitialActiveDuration <= 0.5f)
                InitialActiveDuration = data.Timer.Max;
        }

        MaxTimer = data.Timer.Max;
        Timer = isActive
            ? Math.Max(0f, MaxTimer - data.Timer.Current)
            : 0f;

        _isActive = isActive;
    }

    public void Update(MHWildsBuildUp data)
    {
        long nowMs = Environment.TickCount64;

        if (_hasInitializedBuildUp)
        {
            // Track positive hit buildup increment (ignore decay < 0, resets to 0, and clamped final-hit remainders).
            // Uses a conservative 4-sample lower-median window so multi-hit ticks or strong spikes never inflate LastHitDelta.
            // Threshold >= 0.25f handles both standard scales (50-200) and small numeric scales (1-5).
            float delta = data.Current - _lastBuildUp;
            bool isCappedAtMax = data.Max > 0.1f && data.Current >= data.Max - 0.1f;
            if (delta >= 0.25f && data.Max > 0.1f && data.Current <= data.Max + 0.5f)
            {
                if (!isCappedAtMax || _recentHitDeltaCount == 0 || delta > LastHitDelta)
                {
                    _recentHitDeltas[_recentHitDeltaWriteIndex] = delta;
                    _recentHitDeltaWriteIndex = (_recentHitDeltaWriteIndex + 1) % _recentHitDeltas.Length;
                    if (_recentHitDeltaCount < _recentHitDeltas.Length)
                        _recentHitDeltaCount++;

                    Span<float> sorted = stackalloc float[_recentHitDeltaCount];
                    _recentHitDeltas.AsSpan(0, _recentHitDeltaCount).CopyTo(sorted);
                    sorted.Sort();
                    LastHitDelta = sorted[(_recentHitDeltaCount - 1) / 2];
                }
            }

            // Catch instant/brief procs (e.g. Parry/Offset starting at Max=1 -> 101/151/201,
            // Power Clash, Blast, Flash) via:
            // 1) Resistance bump (MaxBuildUp increases after proc, including 1 -> N), OR
            // 2) Single-tick drop to near-0 from >= 45% buildup (resistance-cap reset; natural decay is tiny).
            bool resistanceBumped = _lastMaxBuildUp > 0.1f && data.Max > _lastMaxBuildUp + 0.1f;
            bool fullBarReset = _lastMaxBuildUp > 0.1f
                && _lastBuildUp >= Math.Max(0.5f, _lastMaxBuildUp * 0.45f)
                && data.Current <= (_lastMaxBuildUp * 0.05f)
                && (nowMs - _lastUpdateMs) <= 1000;

            if (resistanceBumped)
            {
                _hasEverBumpedMax = true;
                _pendingCapCheck = false;
                IsAtResistanceCap = false;
            }

            if (resistanceBumped || fullBarReset)
            {
                if (LastHitDelta <= 0.1f && InferredProcDelta <= 0.1f && _lastMaxBuildUp > 5f)
                    InferredProcDelta = Math.Max(1f, _lastMaxBuildUp - _lastBuildUp);

                if (_countedCurrentActiveCycle)
                {
                    // Already counted when IsActive transitioned 0 -> 1 for this cycle; avoid double-counting!
                    if (!_isActive)
                        _countedCurrentActiveCycle = false;
                }
                else if ((nowMs - _lastCounterIncrementMs) > 2000)
                {
                    Counter++;
                    _lastCounterIncrementMs = nowMs;
                }

                // Instant proc (bar reset to 0) where MaxBuildUp failed to rise after previously rising => real resistance cap!
                if (fullBarReset && !resistanceBumped && _hasEverBumpedMax && Counter >= 2)
                {
                    IsAtResistanceCap = true;
                    _pendingCapCheck = false;
                }
            }
            else if (!_isActive && _countedCurrentActiveCycle && (nowMs - _lastActiveEndMs) > 1000)
            {
                _countedCurrentActiveCycle = false;
            }

            // Deferred cap check for timed active statuses (e.g. Paralysis/Sleep) once active cycle ends
            if (_pendingCapCheck)
            {
                if (data.Max > _maxBuildUpAtProcStart + 0.1f)
                {
                    _hasEverBumpedMax = true;
                    _pendingCapCheck = false;
                    IsAtResistanceCap = false;
                }
                else if (!_isActive && (nowMs - _lastActiveEndMs) > 600)
                {
                    if (_hasEverBumpedMax && Counter >= 2 && data.Max <= _maxBuildUpAtProcStart + 0.1f)
                        IsAtResistanceCap = true;

                    _pendingCapCheck = false;
                }
            }
        }
        else
        {
            _hasInitializedBuildUp = true;
        }

        if (data.Max > 0.1f)
            _lastMaxBuildUp = data.Max;

        _lastBuildUp = data.Current;
        _lastUpdateMs = nowMs;
        MaxBuildUp = data.Max;
        BuildUp = data.Current;
    }
}