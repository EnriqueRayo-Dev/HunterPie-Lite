using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using Newtonsoft.Json;
using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace HunterPie.Lite.Update;

public sealed class UpdateCoordinator : IDisposable
{
    private static readonly TimeSpan MapRetryCooldown = TimeSpan.FromMinutes(5);

    private readonly LiteConfig _config;
    private readonly string _currentVersion;
    private readonly string _appDir;
    private readonly string _logDir;
    private readonly string _addressDir;
    private readonly LiteLocalizationRepository _localization;
    private readonly Func<bool> _isBusyForAutoRestart;
    private readonly Action _requestAppExit;
    private readonly Action _retryGameAttach;
    private readonly Action? _saveConfigBeforeApply;
    private readonly string? _customConfigPath;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly MapUpdateService _mapUpdateService;
    private readonly Func<string, int, string?, bool> _launchProcess;
    private readonly TimeSpan _startupDelay;
    private readonly TimeSpan _periodicInterval;
    private readonly TimeSpan _idleApplyGrace;
    private readonly ILogger _logger = LoggerFactory.Create();

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, DateTime> _mapAttemptCooldownUtc = new(StringComparer.OrdinalIgnoreCase);

    private Timer? _periodicTimer;
    private Timer? _idleApplyTimer;

    private UpdateStatusSnapshot _status;
    private string? _stagedTempRoot;
    private string? _stagedDir;
    private string? _stagedVersion;
    private UpdateInstallVariant _stagedVariant;
    private UpdateManifest? _manualManifest;
    private UpdatePackageAsset? _manualAsset;
    private string? _lastNotifiedVersion;
    private string? _unsupportedPatchVersion;
    private bool _applied;
    private bool _disposed;

    public UpdateStatusSnapshot Status
    {
        get
        {
            lock (_stateLock)
                return _status;
        }
    }

    public bool HasStagedUpdateReady
    {
        get
        {
            lock (_stateLock)
                return !_applied && !string.IsNullOrEmpty(_stagedDir) && !string.IsNullOrEmpty(_stagedVersion) && Directory.Exists(_stagedDir);
        }
    }

    public event Action<UpdateStatusSnapshot>? StatusChanged;
    public event Action<string, string, bool>? NotificationRequested;

    public UpdateCoordinator(
        LiteConfig config,
        string currentVersion,
        string appDir,
        string logDir,
        string addressDir,
        LiteLocalizationRepository localization,
        Func<bool> isBusyForAutoRestart,
        Action requestAppExit,
        Action retryGameAttach,
        Action? saveConfigBeforeApply = null,
        string? customConfigPath = null,
        HttpClient? httpClient = null,
        Func<string, int, string?, bool>? launchProcess = null,
        TimeSpan? startupDelay = null,
        TimeSpan? periodicInterval = null,
        TimeSpan? idleApplyGrace = null)
    {
        _config = config;
        _currentVersion = currentVersion;
        _appDir = appDir;
        _logDir = logDir;
        _addressDir = addressDir;
        _localization = localization;
        _isBusyForAutoRestart = isBusyForAutoRestart;
        _requestAppExit = requestAppExit;
        _retryGameAttach = retryGameAttach;
        _saveConfigBeforeApply = saveConfigBeforeApply;
        _customConfigPath = customConfigPath;

        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = true };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"HunterPie.Lite/{currentVersion}");
            _ownsHttpClient = true;
        }

        _mapUpdateService = new MapUpdateService(_httpClient, _logger);
        _launchProcess = launchProcess ?? FileUpdateApplier.TryLaunchUpdatedProcess;
        _startupDelay = startupDelay ?? TimeSpan.FromSeconds(4);
        _periodicInterval = periodicInterval ?? TimeSpan.FromHours(4);
        _idleApplyGrace = idleApplyGrace ?? TimeSpan.FromSeconds(3);
        _status = UpdateStatusSnapshot.CreateIdle(currentVersion);
    }

    public void Start(bool enableBackgroundTimer = true)
    {
        if (_disposed)
            return;

        int cleaned = FileUpdateApplier.CleanupOldFiles(_appDir, logger: _logger);
        if (cleaned > 0)
            _logger.Info($"Cleaned up {cleaned} leftover .old file(s) from previous update.");

        string? justUpdatedVersion = FileUpdateApplier.ConsumeJustUpdatedMarker(_logDir);
        if (!string.IsNullOrEmpty(justUpdatedVersion))
        {
            string body = string.Format(_localization.UiText("UPD_BALLOON_UPDATED_BODY"), justUpdatedVersion);
            NotificationRequested?.Invoke("HunterPie.Lite", body, false);
        }

        if (enableBackgroundTimer)
        {
            _periodicTimer = new Timer(_ =>
            {
                if (_disposed || !_config.Updates.AutoUpdateEnabled || HasStagedUpdateReady)
                    return;

                _ = Task.Run(() => CheckNowAsync(userInitiated: false));
            }, null, _startupDelay, _periodicInterval);
        }
    }

    public async Task CheckNowAsync(bool userInitiated)
    {
        if (_disposed)
            return;

        if (!await _checkGate.WaitAsync(0).ConfigureAwait(false))
            return;

        string? tempRootToCleanOnFailure = null;
        try
        {
            CancellationToken ct = _cts.Token;

            string? patchVersion;
            lock (_stateLock)
                patchVersion = _unsupportedPatchVersion;

            if (userInitiated && !string.IsNullOrEmpty(patchVersion) && _config.Updates.AutoUpdateMaps)
                await TryAutoDownloadMapAsync(patchVersion, forceRetry: true).ConfigureAwait(false);

            string manifestUrl = _config.Updates.GetEffectiveManifestUrl();
            if (!UpdateManifest.IsAllowedDownloadUrl(manifestUrl, manifestUrl))
            {
                SetStatus(new UpdateStatusSnapshot(UpdateState.Error, _currentVersion, ErrorMessage: "Invalid manifest URL."));
                return;
            }

            SetStatus(new UpdateStatusSnapshot(UpdateState.Checking, _currentVersion));

            string json = await _httpClient.GetStringAsync(manifestUrl, ct).ConfigureAwait(false);
            UpdateManifest? manifest = JsonConvert.DeserializeObject<UpdateManifest>(json);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version))
            {
                SetStatus(new UpdateStatusSnapshot(UpdateState.Error, _currentVersion, ErrorMessage: "Invalid manifest payload."));
                return;
            }

            if (!UpdateManifest.IsNewerVersion(_currentVersion, manifest.Version))
            {
                SetStatus(new UpdateStatusSnapshot(UpdateState.UpToDate, _currentVersion, manifest.Version, manifest.ReleaseUrl));
                if (userInitiated)
                {
                    string body = string.Format(_localization.UiText("UPD_BALLOON_UPTODATE_BODY"), _currentVersion);
                    NotificationRequested?.Invoke("HunterPie.Lite", body, false);
                }
                return;
            }

            string latestVersion = manifest.Version.Trim();
            lock (_stateLock)
            {
                if (!_applied && string.Equals(_stagedVersion, latestVersion, StringComparison.OrdinalIgnoreCase) && _stagedDir is not null && Directory.Exists(_stagedDir))
                {
                    SetStatus(new UpdateStatusSnapshot(UpdateState.ReadyToApply, _currentVersion, latestVersion, manifest.ReleaseUrl, 100));
                    if (userInitiated)
                    {
                        string body = string.Format(_localization.UiText("UPD_BALLOON_READY_BODY"), latestVersion);
                        NotificationRequested?.Invoke(_localization.UiText("UPD_BALLOON_READY_TITLE"), body, false);
                    }
                    return;
                }
            }

            UpdateInstallVariant variant = FileUpdateApplier.DetectInstallVariant(_appDir);
            if (variant == UpdateInstallVariant.ReadOnlyFallback)
            {
                UpdatePackageAsset? installer = FileUpdateApplier.SelectAssetForVariant(manifest, variant);
                bool shouldNotify;
                lock (_stateLock)
                {
                    _manualManifest = manifest;
                    _manualAsset = installer;
                    shouldNotify = userInitiated || !string.Equals(_lastNotifiedVersion, latestVersion, StringComparison.OrdinalIgnoreCase);
                    if (shouldNotify)
                        _lastNotifiedVersion = latestVersion;
                }

                SetStatus(new UpdateStatusSnapshot(
                    UpdateState.ReadyManualDownload,
                    _currentVersion,
                    latestVersion,
                    manifest.ReleaseUrl,
                    0,
                    IsReadOnlyInstall: true));

                if (shouldNotify)
                {
                    string body = string.Format(_localization.UiText("UPD_BALLOON_MANUAL_BODY"), latestVersion);
                    NotificationRequested?.Invoke(_localization.UiText("UPD_BALLOON_READY_TITLE"), body, false);
                }
                return;
            }

            UpdatePackageAsset? asset = FileUpdateApplier.SelectAssetForVariant(manifest, variant);
            if (asset is null
                || !UpdateManifest.IsAllowedDownloadUrl(asset.Url, manifestUrl)
                || !UpdateManifest.IsValidSha256Hex(asset.Sha256))
            {
                _logger.Warning($"Update manifest v{latestVersion} missing valid package asset for variant {variant}.");
                SetStatus(new UpdateStatusSnapshot(UpdateState.Error, _currentVersion, latestVersion, manifest.ReleaseUrl, ErrorMessage: "Invalid package metadata."));
                return;
            }

            string tempRoot = Path.Combine(Path.GetTempPath(), FileUpdateApplier.TempUpdateDirPrefix + Guid.NewGuid().ToString("N"));
            tempRootToCleanOnFailure = tempRoot;
            Directory.CreateDirectory(tempRoot);
            string zipPath = Path.Combine(tempRoot, "package.zip");
            string extractDir = Path.Combine(tempRoot, "extracted");

            SetStatus(new UpdateStatusSnapshot(UpdateState.Downloading, _currentVersion, latestVersion, manifest.ReleaseUrl, 0));

            await DownloadFileWithProgressAsync(asset.Url, zipPath, asset.SizeBytes, latestVersion, manifest.ReleaseUrl, ct).ConfigureAwait(false);

            if (!FileUpdateApplier.VerifyFileSha256(zipPath, asset.Sha256))
            {
                _logger.Error($"SHA-256 verification failed for downloaded update v{latestVersion}.");
                TryDeleteDirectory(tempRoot);
                tempRootToCleanOnFailure = null;
                SetStatus(new UpdateStatusSnapshot(UpdateState.Error, _currentVersion, latestVersion, manifest.ReleaseUrl, ErrorMessage: "SHA-256 mismatch."));
                return;
            }

            FileUpdateApplier.ExtractZipSafely(zipPath, extractDir);
            try { File.Delete(zipPath); } catch { }

            string? previousTempRoot;
            bool shouldNotifyReady;
            lock (_stateLock)
            {
                previousTempRoot = _stagedTempRoot;
                _stagedTempRoot = tempRoot;
                _stagedDir = extractDir;
                _stagedVersion = latestVersion;
                _stagedVariant = variant;
                _manualManifest = null;
                _manualAsset = null;
                shouldNotifyReady = userInitiated || !string.Equals(_lastNotifiedVersion, latestVersion, StringComparison.OrdinalIgnoreCase);
                if (shouldNotifyReady)
                    _lastNotifiedVersion = latestVersion;
            }

            tempRootToCleanOnFailure = null;
            if (!string.IsNullOrEmpty(previousTempRoot) && !string.Equals(previousTempRoot, tempRoot, StringComparison.OrdinalIgnoreCase))
                TryDeleteDirectory(previousTempRoot);

            _logger.Info($"Update v{latestVersion} downloaded, verified, and staged (variant={variant}).");

            if (!userInitiated && _config.Updates.AutoInstallWhenIdle && !_isBusyForAutoRestart())
            {
                _logger.Info($"App is idle — applying update v{latestVersion} silently and restarting.");
                ApplyNowAndRestart();
                return;
            }

            SetStatus(new UpdateStatusSnapshot(UpdateState.ReadyToApply, _currentVersion, latestVersion, manifest.ReleaseUrl, 100));
            if (shouldNotifyReady)
            {
                string body = string.Format(_localization.UiText("UPD_BALLOON_READY_BODY"), latestVersion);
                NotificationRequested?.Invoke(_localization.UiText("UPD_BALLOON_READY_TITLE"), body, false);
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            if (tempRootToCleanOnFailure is not null)
                TryDeleteDirectory(tempRootToCleanOnFailure);
        }
        catch (Exception ex)
        {
            if (tempRootToCleanOnFailure is not null)
                TryDeleteDirectory(tempRootToCleanOnFailure);

            _logger.Warning($"Update check failed: {ex.Message}");
            SetStatus(new UpdateStatusSnapshot(UpdateState.Error, _currentVersion, ErrorMessage: ex.Message));
            if (userInitiated)
            {
                string body = string.Format(_localization.UiText("UPD_BALLOON_ERROR_BODY"), ex.Message);
                NotificationRequested?.Invoke("HunterPie.Lite", body, true);
            }
        }
        finally
        {
            _checkGate.Release();
        }
    }

    public void OnGameConnectionStateChanged(BackendConnectionState state, string detail)
    {
        if (_disposed)
            return;

        lock (_stateLock)
        {
            _unsupportedPatchVersion = state == BackendConnectionState.UnsupportedPatch && !string.IsNullOrWhiteSpace(detail)
                ? detail.Trim()
                : null;
        }

        if (state == BackendConnectionState.UnsupportedPatch && !string.IsNullOrWhiteSpace(detail) && _config.Updates.AutoUpdateMaps)
        {
            string version = detail.Trim();
            _ = Task.Run(() => TryAutoDownloadMapAsync(version, forceRetry: false));
            return;
        }

        if (state == BackendConnectionState.Waiting && HasStagedUpdateReady && _config.Updates.AutoInstallWhenIdle)
        {
            ScheduleIdleApplyTimer();
        }
        else if (state == BackendConnectionState.Attached)
        {
            CancelIdleApplyTimer();
        }
    }

    public bool ApplyNowAndRestart()
    {
        UpdateStatusSnapshot snapshot;
        string? stagedDir;
        string? stagedVersion;
        string? stagedTempRoot;
        UpdateInstallVariant variant;
        UpdateManifest? manualManifest;
        UpdatePackageAsset? manualAsset;

        lock (_stateLock)
        {
            if (_disposed || _applied)
                return false;

            snapshot = _status;
            stagedDir = _stagedDir;
            stagedVersion = _stagedVersion;
            stagedTempRoot = _stagedTempRoot;
            variant = _stagedVariant;
            manualManifest = _manualManifest;
            manualAsset = _manualAsset;

            if (snapshot.State == UpdateState.ReadyManualDownload)
            {
                // Handled outside lock without setting _applied.
            }
            else if (!string.IsNullOrEmpty(stagedDir) && !string.IsNullOrEmpty(stagedVersion) && Directory.Exists(stagedDir))
            {
                _applied = true;
            }
            else
            {
                return false;
            }
        }

        if (snapshot.State == UpdateState.ReadyManualDownload)
            return OpenManualDownloadOrRelease(manualManifest, manualAsset);

        try
        {
            SetStatus(new UpdateStatusSnapshot(UpdateState.Applying, _currentVersion, stagedVersion, snapshot.ReleaseUrl, 100));
            _saveConfigBeforeApply?.Invoke();

            int swapped = FileUpdateApplier.ApplyStagedUpdate(
                stagedDir!,
                _appDir,
                _logDir,
                stagedVersion!,
                updateInnoRegistry: variant == UpdateInstallVariant.InnoSetupWritable,
                logger: _logger);

            _logger.Info($"Applied update v{stagedVersion} ({swapped} file(s) updated).");

            if (!string.IsNullOrEmpty(stagedTempRoot))
                TryDeleteDirectory(stagedTempRoot);

            SetStatus(new UpdateStatusSnapshot(UpdateState.UpdatedRestarting, _currentVersion, stagedVersion, snapshot.ReleaseUrl, 100));

            string exePath = Path.Combine(_appDir, "HunterPie.Lite.exe");
            bool launched = _launchProcess(exePath, Environment.ProcessId, _customConfigPath);
            if (!launched)
                _logger.Warning($"Updated to v{stagedVersion}, but could not auto-relaunch '{exePath}'.");

            _requestAppExit();
            return true;
        }
        catch (Exception ex)
        {
            lock (_stateLock)
                _applied = false;

            _logger.Error($"Failed applying staged update v{stagedVersion}: {ex}");
            SetStatus(new UpdateStatusSnapshot(UpdateState.Error, _currentVersion, stagedVersion, snapshot.ReleaseUrl, ErrorMessage: ex.Message));
            return false;
        }
    }

    public bool ApplyPendingOnCleanExit()
    {
        string? stagedDir;
        string? stagedVersion;
        string? stagedTempRoot;
        UpdateInstallVariant variant;

        lock (_stateLock)
        {
            if (_applied || string.IsNullOrEmpty(_stagedDir) || string.IsNullOrEmpty(_stagedVersion) || !Directory.Exists(_stagedDir))
                return false;

            _applied = true;
            stagedDir = _stagedDir;
            stagedVersion = _stagedVersion;
            stagedTempRoot = _stagedTempRoot;
            variant = _stagedVariant;
        }

        try
        {
            int swapped = FileUpdateApplier.ApplyStagedUpdate(
                stagedDir,
                _appDir,
                _logDir,
                stagedVersion,
                updateInnoRegistry: variant == UpdateInstallVariant.InnoSetupWritable,
                logger: _logger);

            _logger.Info($"Applied pending update v{stagedVersion} on exit ({swapped} file(s) updated).");

            if (!string.IsNullOrEmpty(stagedTempRoot))
                TryDeleteDirectory(stagedTempRoot);

            return true;
        }
        catch (Exception ex)
        {
            lock (_stateLock)
                _applied = false;

            _logger.Error($"Failed applying pending update v{stagedVersion} on exit: {ex}");
            return false;
        }
    }

    internal async Task<MapDownloadOutcome> TryAutoDownloadMapAsync(
        string gameVersion,
        bool forceRetry,
        string[]? candidateBaseUrls = null)
    {
        if (_disposed || !MapUpdateService.IsValidGameVersion(gameVersion))
            return MapDownloadOutcome.InvalidVersion;

        string cleanVersion = gameVersion.Trim();
        lock (_stateLock)
        {
            if (!forceRetry
                && _mapAttemptCooldownUtc.TryGetValue(cleanVersion, out DateTime lastAttemptUtc)
                && (DateTime.UtcNow - lastAttemptUtc) < MapRetryCooldown)
            {
                return MapDownloadOutcome.NotPublishedYet;
            }
            _mapAttemptCooldownUtc[cleanVersion] = DateTime.UtcNow;
        }

        try
        {
            MapDownloadOutcome outcome = await _mapUpdateService
                .TryDownloadMapForVersionAsync(cleanVersion, _addressDir, _cts.Token, candidateBaseUrls)
                .ConfigureAwait(false);

            if (outcome is MapDownloadOutcome.Downloaded or MapDownloadOutcome.AlreadyExists)
            {
                if (outcome == MapDownloadOutcome.Downloaded)
                {
                    string body = string.Format(_localization.UiText("UPD_BALLOON_MAP_BODY"), cleanVersion);
                    NotificationRequested?.Invoke("HunterPie.Lite", body, false);
                }
                _retryGameAttach();
            }

            return outcome;
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            return MapDownloadOutcome.NetworkError;
        }
    }

    private async Task DownloadFileWithProgressAsync(
        string url,
        string outputPath,
        long expectedSizeBytes,
        string latestVersion,
        string releaseUrl,
        CancellationToken ct)
    {
        using HttpResponseMessage response = await _httpClient
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? expectedSizeBytes;
        await using Stream source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dest = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int lastReportedPct = 0;

        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
                break;

            await dest.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            downloaded += read;

            if (totalBytes > 0)
            {
                int pct = (int)Math.Clamp((downloaded * 100L) / totalBytes, 0, 100);
                if (pct >= lastReportedPct + 5 || pct == 100)
                {
                    lastReportedPct = pct;
                    SetStatus(new UpdateStatusSnapshot(UpdateState.Downloading, _currentVersion, latestVersion, releaseUrl, pct));
                }
            }
        }
    }

    private bool OpenManualDownloadOrRelease(UpdateManifest? manifest, UpdatePackageAsset? asset)
    {
        string? url = null;
        string manifestUrl = _config.Updates.GetEffectiveManifestUrl();

        if (asset is not null && UpdateManifest.IsAllowedDownloadUrl(asset.Url, manifestUrl))
            url = asset.Url;
        else if (manifest is not null && UpdateManifest.IsAllowedDownloadUrl(manifest.ReleaseUrl, manifestUrl))
            url = manifest.ReleaseUrl;

        if (string.IsNullOrEmpty(url))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warning($"Failed opening manual update URL '{url}': {ex.Message}");
            return false;
        }
    }

    private void ScheduleIdleApplyTimer()
    {
        lock (_stateLock)
        {
            _idleApplyTimer?.Dispose();
            _idleApplyTimer = new Timer(_ =>
            {
                if (_disposed || !HasStagedUpdateReady || !_config.Updates.AutoInstallWhenIdle)
                    return;

                if (_isBusyForAutoRestart())
                    return;

                _logger.Info($"Game closed and app is idle — applying staged update v{_stagedVersion}.");
                ApplyNowAndRestart();
            }, null, _idleApplyGrace, Timeout.InfiniteTimeSpan);
        }
    }

    private void CancelIdleApplyTimer()
    {
        lock (_stateLock)
        {
            _idleApplyTimer?.Dispose();
            _idleApplyTimer = null;
        }
    }

    private void SetStatus(UpdateStatusSnapshot next)
    {
        lock (_stateLock)
            _status = next;

        StatusChanged?.Invoke(next);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cts.Cancel();

        _periodicTimer?.Dispose();
        _periodicTimer = null;
        CancelIdleApplyTimer();

        if (_ownsHttpClient)
            _httpClient.Dispose();

        _checkGate.Dispose();
        _cts.Dispose();
    }
}
