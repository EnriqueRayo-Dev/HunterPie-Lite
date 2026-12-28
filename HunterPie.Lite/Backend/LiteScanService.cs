using HunterPie.Core.Architecture;
using HunterPie.Core.Domain;
using HunterPie.Core.Observability.Logging;
using HunterPie.Core.Scan.Service;
using HunterPie.Platforms.Windows.Memory;
using System.Diagnostics;

namespace HunterPie.Lite.Backend;

/// <summary>
/// High-efficiency scan scheduler for Monster Hunter Wilds:
/// - Invalidates WindowsMemory's 4 KB page cache once per tick (O(1)).
/// - Filters out unused heavy scannable methods (activities, specialized tools, abnormalities, moon, world time).
/// - Invokes an onTickCompleted callback so snapshots are built right after fresh data arrives.
/// </summary>
internal sealed class LiteScanService : IScanService, IDisposable
{
    private static readonly HashSet<string> DisabledScanners = new(StringComparer.Ordinal)
    {
        // Unused in MVP (saves hundreds of ReadProcessMemory calls per tick)
        "GetActivitiesAsync",
        "GetSpecializedToolsAsync",
        "GetConsumableAbnormalitiesAsync",
        "GetSongAbnormalitiesAsync",
        "GetPalicoSongAbnormalitiesAsync",
        "GetDebuffAbnormalitiesAsync",
        "GetSkillAbnormalitiesAsync",
        "GetAbnormalitiesCleanUpAsync",
        "GetStatusAsync",
        "GetMoonAsync",
        "GetWorldTimeAsync"
    };

    private readonly ILogger _logger = LoggerFactory.Create();
    private readonly Func<int> _getPollingRateMs;
    private readonly Action<long> _onTickCompleted;
    private readonly HashSet<Scannable> _scannables = new();
    private readonly List<Scannable> _scratch = new(16);
    private readonly object _lock = new();
    private readonly Stopwatch _stopwatch = new();

    private WindowsMemory? _activeMemory;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public Observable<long> ElapsedTime { get; } = 0;

    public LiteScanService(Func<int> getPollingRateMs, Action<long> onTickCompleted)
    {
        _getPollingRateMs = getPollingRateMs;
        _onTickCompleted = onTickCompleted;
    }

    public void AttachMemory(WindowsMemory? memory) => _activeMemory = memory;

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _loopTask = Task.Factory.StartNew(
            () => RunLoopAsync(token),
            token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        ).Unwrap();
    }

    public void Stop()
    {
        if (_cts is null)
            return;

        try
        {
            _cts.Cancel();
            _loopTask?.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch { }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _loopTask = null;
            lock (_lock)
                _scannables.Clear();
        }
    }

    public void Add(Scannable scannable)
    {
        scannable.FilterScanners(methodName => !DisabledScanners.Contains(methodName));

        lock (_lock)
            _scannables.Add(scannable);
    }

    public void Remove(Scannable scannable)
    {
        lock (_lock)
            _scannables.Remove(scannable);
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                _stopwatch.Restart();

                // Reset 4 KB page cache once at tick start so sibling reads hit RAM cache
                _activeMemory?.InvalidateCache();

                lock (_lock)
                {
                    _scratch.Clear();
                    _scratch.AddRange(_scannables);
                }

                for (int i = 0; i < _scratch.Count; i++)
                {
                    if (token.IsCancellationRequested)
                        break;

                    await _scratch[i].ScanAsync().ConfigureAwait(false);
                }

                _stopwatch.Stop();
                long elapsedUs = _stopwatch.ElapsedTicks / TimeSpan.TicksPerMicrosecond;
                ElapsedTime.Value = elapsedUs;

                _onTickCompleted(elapsedUs);

                int delayMs = Math.Clamp(_getPollingRateMs(), 50, 500);
                await Task.Delay(delayMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.Error($"Scan loop error: {ex.Message}");
                try { await Task.Delay(250, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    public void Dispose() => Stop();
}
