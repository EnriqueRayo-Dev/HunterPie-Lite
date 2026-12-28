using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Logging;
using HunterPie.Lite.Native;
using HunterPie.Lite.Overlay;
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
        int autoExitMs = ParseAutoExitMs(args);

        // Enforce Per-Monitor DPI v2 before creating any Win32 window or DXGI surface
        Win32.SetProcessDpiAwarenessContext(Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        using var instanceMutex = new Mutex(initiallyOwned: true, name: SingleInstanceMutexName, createdNew: out bool isFirstInstance);
        if (!isFirstInstance && autoExitMs <= 0)
            return 0;

        string configPath = LiteConfig.GetConfigPath();
        string logDir = Path.GetDirectoryName(configPath) ?? AppDomain.CurrentDomain.BaseDirectory;
        string logPath = Path.Combine(logDir, "HunterPie.Lite.log");

        using var logWriter = new LiteLogWriter(logPath);
        LoggerFactory.Add(logWriter);
        ILogger logger = LoggerFactory.Create();

        try
        {
            logger.Info($"Starting HunterPie.Lite v{AppVersion} (strictly read-only DirectComposition + Direct2D overlay for MH Wilds)");

            LiteConfig config = LiteConfig.Load(configPath);
            var localization = new LiteLocalizationRepository(config.Language);

            using var backend = new WildsBackendHost(config, localization, startInDemoMode: demoMode);
            using var overlay = new OverlayWindow(config, localization);
            using var tray = new SystemTrayHost(overlay, backend, config, localization, logPath);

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

            backend.SnapshotUpdated += overlay.UpdateSnapshot;
            backend.Start();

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
