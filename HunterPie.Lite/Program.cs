using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Logging;
using HunterPie.Lite.Native;
using HunterPie.Lite.Overlay;
using HunterPie.Lite.Sync;
using HunterPie.Lite.Tray;
using HunterPie.Lite.Update;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace HunterPie.Lite;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\HunterPie.Lite.SingleInstance.v1";

    internal static string AppVersion { get; } = ResolveAppVersion();

    private static string ResolveAppVersion()
    {
        string? info = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }

        Version? v = typeof(Program).Assembly.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.1";
    }

    [STAThread]
    private static int Main(string[] args)
    {
        bool demoMode = args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
        bool startInDesignMode = args.Any(a => a.Equals("--design", StringComparison.OrdinalIgnoreCase));
        bool allowMultiInstance = args.Any(a => a.Equals("--allow-multi-instance", StringComparison.OrdinalIgnoreCase));
        bool noUpdate = args.Any(a => a.Equals("--no-update", StringComparison.OrdinalIgnoreCase));
        string? customConfigPath = ParseStringArg(args, "--config");
        string? mpoExpArg = ParseStringArg(args, "--mpo-exp");
        bool mpoExpValid = OverlayMpoExperimentModeExtensions.TryParse(mpoExpArg, out OverlayMpoExperimentMode mpoExpMode);
        int autoExitMs = ParseAutoExitMs(args);
        int waitPid = ParsePositiveIntArg(args, "--wait-pid");

        // Enforce Per-Monitor DPI v2 before creating any Win32 window or DXGI surface
        Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        if (waitPid > 0 && waitPid != Environment.ProcessId)
            WaitForPreviousProcessExit(waitPid, TimeSpan.FromSeconds(8));

        bool isFirstInstance = true;
        using var instanceMutex = allowMultiInstance
            ? null
            : new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, createdNew: out isFirstInstance);
        if (!allowMultiInstance && !isFirstInstance)
        {
            if (waitPid > 0 && instanceMutex is not null)
            {
                bool acquired = false;
                try
                {
                    acquired = instanceMutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired && autoExitMs <= 0)
                    return 0;
            }
            else if (autoExitMs <= 0)
            {
                return 0;
            }
        }

        string configPath = !string.IsNullOrWhiteSpace(customConfigPath)
            ? Path.GetFullPath(customConfigPath)
            : LiteConfig.GetConfigPath();
        string logDir = Path.GetDirectoryName(configPath) ?? AppDomain.CurrentDomain.BaseDirectory;
        string logPath = Path.Combine(logDir, "HunterPie.Lite.log");

        using var logWriter = new LiteLogWriter(logPath);
        LoggerFactory.Add(logWriter);
        ILogger logger = LoggerFactory.Create();

        try
        {
            logger.Info($"Starting HunterPie.Lite v{AppVersion} (strictly read-only DirectComposition + Direct2D overlay for MH Wilds)");
            if (!mpoExpValid)
                logger.Warning($"Unknown --mpo-exp value '{mpoExpArg}', falling back to '{mpoExpMode.ToCliName()}'.");
            if (mpoExpMode != OverlayMpoExperimentMode.Default)
                logger.Info($"Experimental MPO mode active: {mpoExpMode.ToCliName()}");

            LiteConfig config = LiteConfig.Load(configPath);
            if (SyncProtocol.TryImportBootstrapInvite(logDir, config, configPath, out SyncMode importedMode, out bool hasToken))
                logger.Info($"Imported Sync invite from {SyncProtocol.BootstrapInviteFileName} (mode={importedMode}, token={(hasToken ? "configured" : "none")}).");
            var localization = new LiteLocalizationRepository(config.Language);
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            string addressDir = Path.Combine(appDir, "Address");
            UpdateCoordinator? updaterForExit = null;

            try
            {
                using var backend = new WildsBackendHost(config, localization, startInDemoMode: demoMode);
                using var sync = new SyncSessionManager(config);
                using var overlay = new OverlayWindow(config, localization, mpoExpMode);
                using var tray = new SystemTrayHost(overlay, backend, config, localization, logPath);
                var updater = new UpdateCoordinator(
                    config: config,
                    currentVersion: AppVersion,
                    appDir: appDir,
                    logDir: logDir,
                    addressDir: addressDir,
                    localization: localization,
                    isBusyForAutoRestart: () =>
                        backend.ConnectionState == BackendConnectionState.Attached
                        || overlay.IsDesignMode
                        || backend.IsDemoMode
                        || sync.Status.State == SyncConnectionState.Hosting,
                    requestAppExit: overlay.RequestExit,
                    retryGameAttach: backend.RetryAttachAfterMapUpdate,
                    saveConfigBeforeApply: () => config.Save(configPath),
                    customConfigPath: customConfigPath);
                updaterForExit = updater;

                void RunSyncAction(string label, Func<Task> action)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await action().ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            logger.Warning($"Sync action '{label}' failed: {ex.Message}");
                        }
                    });
                }

                void OnSyncStatusChanged(SyncStatusSnapshot status)
                {
                    overlay.UpdateSyncStatus(status);
                    tray.UpdateSyncStatus(status);
                }

                void OnUpdateStatusChanged(UpdateStatusSnapshot status)
                {
                    overlay.UpdateAppUpdateStatus(status);
                    tray.UpdateAppUpdateStatus(status);
                }

                void OnUpdateNotificationRequested(string title, string body, bool isWarning) =>
                    tray.ShowBalloonNotification(title, body, isWarning);

                tray.ConfigureSyncActions(
                    copyRoomCode: () =>
                    {
                        string code = !string.IsNullOrEmpty(sync.Status.ActiveRoomId)
                            ? sync.Status.ActiveRoomId
                            : config.Sync.RoomCode;
                        if (!string.IsNullOrWhiteSpace(code))
                            Win32.TrySetClipboardText(code);
                    },
                    disconnectSync: () =>
                    {
                        config.Sync.Mode = SyncMode.Off;
                        config.Save(configPath);
                        RunSyncAction("Disconnect", async () =>
                        {
                            await sync.ApplyConfigAsync().ConfigureAwait(false);
                            backend.ForceRefreshSnapshot();
                        });
                    });

                tray.ConfigureUpdateActions(
                    checkNow: () => _ = Task.Run(() => updater.CheckNowAsync(userInitiated: true)),
                    applyNow: () => _ = Task.Run(() => updater.ApplyNowAndRestart()));

                overlay.SettingsPanel.ConfigureSync(
                    getStatus: () => sync.Status,
                    applyConfig: () => RunSyncAction("ApplyConfig", async () =>
                    {
                        await sync.ApplyConfigAsync().ConfigureAwait(false);
                        backend.ForceRefreshSnapshot();
                    }),
                    claimHost: () => RunSyncAction("ClaimHost", sync.ClaimHostAsync),
                    releaseHost: () => RunSyncAction("ReleaseHost", sync.ReleaseHostAsync),
                    disconnect: () => RunSyncAction("Disconnect", async () =>
                    {
                        await sync.ApplyConfigAsync().ConfigureAwait(false);
                        backend.ForceRefreshSnapshot();
                    }));

                overlay.SettingsPanel.ConfigureUpdates(
                    getStatus: () => updater.Status,
                    checkNow: () => _ = Task.Run(() => updater.CheckNowAsync(userInitiated: true)),
                    applyNow: () => _ = Task.Run(() => updater.ApplyNowAndRestart()));

                overlay.SettingsPanel.ConfigureActions(
                    getIsDemoMode: () => backend.IsDemoMode,
                    setDemoMode: enabled =>
                    {
                        backend.SetDemoMode(enabled);
                        overlay.RequestRedraw();
                    },
                    refreshSnapshot: backend.ForceRefreshSnapshot,
                    refreshLocalization: () =>
                    {
                        backend.RefreshLocalization();
                        tray.RefreshStatusTooltip();
                        overlay.RequestRedraw();
                    },
                    resetLayout: overlay.ResetLayout,
                    openConfig: () => SystemTrayHost.OpenShellFile(configPath),
                    openLog: () => SystemTrayHost.OpenShellFile(logPath),
                    displayTargetChanged: overlay.ApplyDisplayTargetChange,
                    resetDamage: backend.ResetDamageMeter,
                    openWorldResetModeChanged: backend.OnOpenWorldResetModeChanged
                );

                backend.RawSnapshotCaptured += sync.OnLocalRawSnapshotCaptured;
                backend.SetSnapshotMerger(sync.MergeSnapshot);
                sync.RemoteStateUpdated += backend.ReprojectFromRemoteUpdate;
                sync.StatusChanged += OnSyncStatusChanged;
                OnSyncStatusChanged(sync.Status);

                updater.StatusChanged += OnUpdateStatusChanged;
                updater.NotificationRequested += OnUpdateNotificationRequested;
                backend.ConnectionStateChanged += updater.OnGameConnectionStateChanged;
                OnUpdateStatusChanged(updater.Status);

                backend.SnapshotUpdated += overlay.UpdateSnapshot;
                backend.Start();
                updater.Start(enableBackgroundTimer: !noUpdate && autoExitMs <= 0);

                if (config.Sync.Mode != SyncMode.Off)
                    RunSyncAction("Startup", sync.ApplyConfigAsync);

                if (startInDesignMode)
                    overlay.SetDesignMode(true);

                Timer? autoExitTimer = null;
                if (autoExitMs > 0)
                {
                    autoExitTimer = new Timer(_ => overlay.RequestExit(), null, autoExitMs, Timeout.Infinite);
                }

                try
                {
                    overlay.RunMessageLoop();
                }
                finally
                {
                    autoExitTimer?.Dispose();
                    backend.SnapshotUpdated -= overlay.UpdateSnapshot;
                    backend.RawSnapshotCaptured -= sync.OnLocalRawSnapshotCaptured;
                    backend.SetSnapshotMerger(null);
                    sync.RemoteStateUpdated -= backend.ReprojectFromRemoteUpdate;
                    sync.StatusChanged -= OnSyncStatusChanged;
                    updater.StatusChanged -= OnUpdateStatusChanged;
                    updater.NotificationRequested -= OnUpdateNotificationRequested;
                    backend.ConnectionStateChanged -= updater.OnGameConnectionStateChanged;
                    try { sync.DisconnectAsync().Wait(TimeSpan.FromSeconds(2)); } catch { }
                    config.Save(configPath);
                }
            }
            finally
            {
                if (updaterForExit is not null)
                {
                    try
                    {
                        updaterForExit.ApplyPendingOnCleanExit();
                    }
                    finally
                    {
                        updaterForExit.Dispose();
                    }
                }
            }

            logger.Info("HunterPie.Lite exited cleanly.");
            return 0;
        }
        catch (Exception ex)
        {
            logger.Error($"Fatal error in HunterPie.Lite: {ex}");
            return 1;
        }
    }

    private static string? ParseStringArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
                return args[i + 1];
        }
        return null;
    }

    private static int ParseAutoExitMs(string[] args) => ParsePositiveIntArg(args, "--auto-exit-ms");

    private static int ParsePositiveIntArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out int parsed) && parsed > 0)
            {
                return parsed;
            }
        }
        return 0;
    }

    private static void WaitForPreviousProcessExit(int pid, TimeSpan timeout)
    {
        try
        {
            using Process prev = Process.GetProcessById(pid);
            prev.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }
}
