using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Logging;
using HunterPie.Lite.Native;
using HunterPie.Lite.Overlay;
using HunterPie.Lite.Sync;
using HunterPie.Lite.Tray;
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
        string? customConfigPath = ParseStringArg(args, "--config");
        int autoExitMs = ParseAutoExitMs(args);

        // Enforce Per-Monitor DPI v2 before creating any Win32 window or DXGI surface
        Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        bool isFirstInstance = true;
        using var instanceMutex = allowMultiInstance
            ? null
            : new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, createdNew: out isFirstInstance);
        if (!allowMultiInstance && !isFirstInstance && autoExitMs <= 0)
            return 0;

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

            LiteConfig config = LiteConfig.Load(configPath);
            if (SyncProtocol.TryImportBootstrapInvite(logDir, config, configPath, out SyncMode importedMode, out bool hasToken))
                logger.Info($"Imported Sync invite from {SyncProtocol.BootstrapInviteFileName} (mode={importedMode}, token={(hasToken ? "configured" : "none")}).");
            var localization = new LiteLocalizationRepository(config.Language);

            using var backend = new WildsBackendHost(config, localization, startInDemoMode: demoMode);
            using var sync = new SyncSessionManager(config);
            using var overlay = new OverlayWindow(config, localization);
            using var tray = new SystemTrayHost(overlay, backend, config, localization, logPath);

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

            backend.SnapshotUpdated += overlay.UpdateSnapshot;
            backend.Start();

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
                try { sync.DisconnectAsync().Wait(TimeSpan.FromSeconds(2)); } catch { }
                config.Save(configPath);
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

    private static int ParseAutoExitMs(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--auto-exit-ms", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length
                && int.TryParse(args[i + 1], out int parsed) && parsed > 0)
            {
                return parsed;
            }
        }
        return 0;
    }
}
