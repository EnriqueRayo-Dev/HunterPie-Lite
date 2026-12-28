using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using HunterPie.Lite.Localization;
using HunterPie.Lite.Update;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class AutoUpdateTests
{
    private static string GetLanguagesDir()
    {
        string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Languages");
        if (Directory.Exists(local))
            return local;

        return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Localization", "localization"));
    }

    private static string GetValidWildsMapPath()
    {
        string localDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Address");
        if (Directory.Exists(localDir))
        {
            string? found = Directory.GetFiles(localDir, "MonsterHunterWilds.*.map").OrderByDescending(p => p).FirstOrDefault();
            if (found is not null)
                return found;
        }

        string repoDir = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "HunterPie", "Address"));
        return Directory.GetFiles(repoDir, "MonsterHunterWilds.*.map").OrderByDescending(p => p).First();
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"hplite-upd-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    private static (byte[] zipBytes, string sha256) BuildUpdateZip(IDictionary<string, string> entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string entryName, string content) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(entryName);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        byte[] bytes = ms.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return (bytes, hash);
    }

    private static UpdateManifest CreateManifest(string version, string sha256, long sizeBytes, string urlPrefix = "https://github.com/EnriqueRayo-Dev/HunterPie-Lite/releases/download") =>
        new()
        {
            SchemaVersion = 1,
            Version = version,
            Tag = $"v{version}",
            ReleaseUrl = $"https://github.com/EnriqueRayo-Dev/HunterPie-Lite/releases/tag/v{version}",
            Packages = new UpdatePackages
            {
                SelfContained = new UpdatePackageAsset
                {
                    FileName = $"HunterPie.Lite-v{version}-win-x64-self-contained.zip",
                    Url = $"{urlPrefix}/v{version}/HunterPie.Lite-v{version}-win-x64-self-contained.zip",
                    Sha256 = sha256,
                    SizeBytes = sizeBytes
                },
                Slim = new UpdatePackageAsset
                {
                    FileName = $"HunterPie.Lite-v{version}-win-x64-slim.zip",
                    Url = $"{urlPrefix}/v{version}/HunterPie.Lite-v{version}-win-x64-slim.zip",
                    Sha256 = sha256,
                    SizeBytes = sizeBytes
                },
                Installer = new UpdatePackageAsset
                {
                    FileName = $"HunterPie.Lite-Setup-v{version}.exe",
                    Url = $"{urlPrefix}/v{version}/HunterPie.Lite-Setup-v{version}.exe",
                    Sha256 = sha256,
                    SizeBytes = sizeBytes
                }
            }
        };

    [TestMethod]
    public void UpdateManifest_VersionComparison_AndUrlAllowlist()
    {
        Assert.AreEqual(0, UpdateManifest.CompareVersions("2.0.0", "2.0.0.0"));
        Assert.AreEqual(0, UpdateManifest.CompareVersions("v2.1.0", "2.1.0"));
        Assert.IsTrue(UpdateManifest.IsNewerVersion("2.0.0", "2.0.1"));
        Assert.IsTrue(UpdateManifest.IsNewerVersion("2.0.0", "v2.1.0"));
        Assert.IsTrue(UpdateManifest.IsNewerVersion("2.1.0-beta.1", "2.1.0"));
        Assert.IsFalse(UpdateManifest.IsNewerVersion("2.1.0", "2.1.0-beta.1"));
        Assert.IsFalse(UpdateManifest.IsNewerVersion("2.1.0", "2.0.9"));
        Assert.IsFalse(UpdateManifest.IsNewerVersion("2.0.0", "not-a-version"));
        Assert.IsFalse(UpdateManifest.IsNewerVersion("2.0.0", null));

        // URL allowlist
        Assert.IsTrue(UpdateManifest.IsAllowedDownloadUrl("https://github.com/EnriqueRayo-Dev/HunterPie-Lite/releases/download/v2.1.0/pkg.zip"));
        Assert.IsTrue(UpdateManifest.IsAllowedDownloadUrl("https://objects.githubusercontent.com/some/asset.zip"));
        Assert.IsTrue(UpdateManifest.IsAllowedDownloadUrl("https://raw.githubusercontent.com/HunterPie/HunterPie/main/HunterPie/Address/MonsterHunterWilds.1.43.0.0.map"));
        Assert.IsTrue(UpdateManifest.IsAllowedDownloadUrl("https://updates.example.com/pkg.zip", "https://updates.example.com/manifest.json"));
        Assert.IsFalse(UpdateManifest.IsAllowedDownloadUrl("http://github.com/EnriqueRayo-Dev/HunterPie-Lite/releases/download/v2.1.0/pkg.zip"));
        Assert.IsFalse(UpdateManifest.IsAllowedDownloadUrl("https://evil.example.com/pkg.zip"));
        Assert.IsFalse(UpdateManifest.IsAllowedDownloadUrl("https://evil.example.com/pkg.zip", "https://updates.example.com/manifest.json"));

        // SHA-256 hex validation
        Assert.IsTrue(UpdateManifest.IsValidSha256Hex(new string('a', 64)));
        Assert.IsFalse(UpdateManifest.IsValidSha256Hex(new string('a', 63)));
        Assert.IsFalse(UpdateManifest.IsValidSha256Hex(new string('g', 64)));
    }

    [TestMethod]
    public void FileUpdateApplier_DetectsVariants_VerifiesSha256_AndBlocksZipSlip()
    {
        string root = CreateTempDir();
        try
        {
            // Slim (no coreclr.dll)
            string slimDir = Path.Combine(root, "slim");
            Directory.CreateDirectory(slimDir);
            Assert.AreEqual(UpdateInstallVariant.SlimZip, FileUpdateApplier.DetectInstallVariant(slimDir));

            // Self-contained (coreclr.dll present)
            string scDir = Path.Combine(root, "sc");
            Directory.CreateDirectory(scDir);
            File.WriteAllText(Path.Combine(scDir, "coreclr.dll"), "runtime");
            Assert.AreEqual(UpdateInstallVariant.SelfContainedZip, FileUpdateApplier.DetectInstallVariant(scDir));

            // Inno Setup writable (coreclr.dll + unins000.exe)
            string innoDir = Path.Combine(root, "inno");
            Directory.CreateDirectory(innoDir);
            File.WriteAllText(Path.Combine(innoDir, "coreclr.dll"), "runtime");
            File.WriteAllText(Path.Combine(innoDir, "unins000.exe"), "unins");
            Assert.AreEqual(UpdateInstallVariant.InnoSetupWritable, FileUpdateApplier.DetectInstallVariant(innoDir));

            // SHA-256 verification
            (byte[] validZip, string validHash) = BuildUpdateZip(new Dictionary<string, string>
            {
                ["HunterPie.Lite.exe"] = "exe-v2",
                ["HunterPie.Lite.dll"] = "dll-v2"
            });
            string validZipPath = Path.Combine(root, "valid.zip");
            File.WriteAllBytes(validZipPath, validZip);
            Assert.IsTrue(FileUpdateApplier.VerifyFileSha256(validZipPath, validHash));
            Assert.IsFalse(FileUpdateApplier.VerifyFileSha256(validZipPath, new string('0', 64)));

            // Zip Slip rejection
            (byte[] slipZip, _) = BuildUpdateZip(new Dictionary<string, string>
            {
                ["../escape.txt"] = "boom",
                ["HunterPie.Lite.exe"] = "exe"
            });
            string slipZipPath = Path.Combine(root, "slip.zip");
            File.WriteAllBytes(slipZipPath, slipZip);
            Assert.ThrowsException<InvalidDataException>(() =>
                FileUpdateApplier.ExtractZipSafely(slipZipPath, Path.Combine(root, "extract-slip")));

            // Missing HunterPie.Lite.exe rejection
            (byte[] noExeZip, _) = BuildUpdateZip(new Dictionary<string, string>
            {
                ["README.md"] = "hello"
            });
            string noExeZipPath = Path.Combine(root, "noexe.zip");
            File.WriteAllBytes(noExeZipPath, noExeZip);
            Assert.ThrowsException<InvalidDataException>(() =>
                FileUpdateApplier.ExtractZipSafely(noExeZipPath, Path.Combine(root, "extract-noexe")));
        }
        finally
        {
            DeleteTempDir(root);
        }
    }

    [TestMethod]
    public void FileUpdateApplier_SwapsChangedFiles_PreservesUserData_AndCleansUpOld()
    {
        string root = CreateTempDir();
        try
        {
            string appDir = Path.Combine(root, "app");
            string stagedDir = Path.Combine(root, "staged");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(Path.Combine(appDir, "Address"));
            Directory.CreateDirectory(stagedDir);

            // Existing files
            File.WriteAllText(Path.Combine(appDir, "HunterPie.Lite.exe"), "exe-v1");
            File.WriteAllText(Path.Combine(appDir, "unchanged.dll"), "same-bytes");
            File.WriteAllText(Path.Combine(appDir, "lite-config.json"), "{\"keep\":true}");
            File.WriteAllText(Path.Combine(appDir, "HunterPie.Lite.log"), "existing-log");
            File.WriteAllText(Path.Combine(appDir, "Address", "MonsterHunterWilds.custom.map"), "user-map");

            // Staged update files (includes a rogue lite-config.json that MUST be ignored)
            File.WriteAllText(Path.Combine(stagedDir, "HunterPie.Lite.exe"), "exe-v2");
            File.WriteAllText(Path.Combine(stagedDir, "unchanged.dll"), "same-bytes");
            File.WriteAllText(Path.Combine(stagedDir, "new-feature.dll"), "new-bytes");
            File.WriteAllText(Path.Combine(stagedDir, "lite-config.json"), "{\"overwrite\":true}");

            int swapped = FileUpdateApplier.ApplyStagedUpdate(stagedDir, appDir, appDir, "2.1.0", updateInnoRegistry: false);
            Assert.AreEqual(2, swapped, "Only changed exe + new dll should be applied (unchanged.dll & preserved files skipped).");

            Assert.AreEqual("exe-v2", File.ReadAllText(Path.Combine(appDir, "HunterPie.Lite.exe")));
            Assert.AreEqual("exe-v1", File.ReadAllText(Path.Combine(appDir, "HunterPie.Lite.exe.old")));
            Assert.IsFalse(File.Exists(Path.Combine(appDir, "unchanged.dll.old")), "Unchanged DLL must not be renamed to .old.");
            Assert.AreEqual("new-bytes", File.ReadAllText(Path.Combine(appDir, "new-feature.dll")));
            Assert.AreEqual("{\"keep\":true}", File.ReadAllText(Path.Combine(appDir, "lite-config.json")));
            Assert.AreEqual("existing-log", File.ReadAllText(Path.Combine(appDir, "HunterPie.Lite.log")));
            Assert.AreEqual("user-map", File.ReadAllText(Path.Combine(appDir, "Address", "MonsterHunterWilds.custom.map")));

            // Just-updated marker
            Assert.AreEqual("2.1.0", FileUpdateApplier.ConsumeJustUpdatedMarker(appDir));
            Assert.IsNull(FileUpdateApplier.ConsumeJustUpdatedMarker(appDir));

            // Cleanup .old files
            int cleaned = FileUpdateApplier.CleanupOldFiles(appDir);
            Assert.AreEqual(1, cleaned);
            Assert.IsFalse(File.Exists(Path.Combine(appDir, "HunterPie.Lite.exe.old")));
        }
        finally
        {
            DeleteTempDir(root);
        }
    }

    [TestMethod]
    public async Task MapUpdateService_DownloadsValidMapFromUpstreamFallback_AndRejectsInvalidContent()
    {
        string root = CreateTempDir();
        try
        {
            string addressDir = Path.Combine(root, "Address");
            byte[] validMapBytes = File.ReadAllBytes(GetValidWildsMapPath());
            Assert.IsTrue(MapUpdateService.IsValidWildsMapContent(validMapBytes));
            Assert.IsFalse(MapUpdateService.IsValidWildsMapContent(Encoding.UTF8.GetBytes("<html>404 not found</html>")));

            var handler = new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.Contains("EnriqueRayo-Dev/HunterPie-Lite") && url.EndsWith("1.99.0.0.map"))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (url.Contains("HunterPie/HunterPie") && url.EndsWith("1.99.0.0.map"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validMapBytes) };
                if (url.EndsWith("1.99.1.0.map"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>bad</html>") };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var http = new HttpClient(handler);
            var svc = new MapUpdateService(http);

            Assert.AreEqual(MapDownloadOutcome.InvalidVersion, await svc.TryDownloadMapForVersionAsync("../evil", addressDir, CancellationToken.None));
            Assert.AreEqual(MapDownloadOutcome.InvalidContent, await svc.TryDownloadMapForVersionAsync("1.99.1.0", addressDir, CancellationToken.None));
            Assert.IsFalse(File.Exists(Path.Combine(addressDir, "MonsterHunterWilds.1.99.1.0.map")));

            Assert.AreEqual(MapDownloadOutcome.Downloaded, await svc.TryDownloadMapForVersionAsync("1.99.0.0", addressDir, CancellationToken.None));
            Assert.IsTrue(File.Exists(Path.Combine(addressDir, "MonsterHunterWilds.1.99.0.0.map")));

            // Calling again short-circuits with AlreadyExists
            Assert.AreEqual(MapDownloadOutcome.AlreadyExists, await svc.TryDownloadMapForVersionAsync("1.99.0.0", addressDir, CancellationToken.None));
        }
        finally
        {
            DeleteTempDir(root);
        }
    }

    [TestMethod]
    public async Task UpdateCoordinator_IdleAppliesSilently_BusyStagesAndNotifies_ExitAppliesCleanly()
    {
        var loc = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
        (byte[] zipBytes, string zipSha) = BuildUpdateZip(new Dictionary<string, string>
        {
            ["HunterPie.Lite.exe"] = "exe-v2.1.0",
            ["HunterPie.Lite.dll"] = "dll-v2.1.0"
        });
        string manifestJson = JsonConvert.SerializeObject(CreateManifest("2.1.0", zipSha, zipBytes.Length));
        byte[] validMapBytes = File.ReadAllBytes(GetValidWildsMapPath());

        // Case 1: Idle auto-check downloads, applies silently, relaunches, and requests exit
        string idleDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(idleDir, "HunterPie.Lite.exe"), "exe-v2.0.0");
            int launchCalls = 0;
            int exitCalls = 0;

            using var http = new HttpClient(new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.EndsWith("manifest.json"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifestJson, Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            }));

            using var coord = new UpdateCoordinator(
                config: new LiteConfig(),
                currentVersion: "2.0.0",
                appDir: idleDir,
                logDir: idleDir,
                addressDir: Path.Combine(idleDir, "Address"),
                localization: loc,
                isBusyForAutoRestart: () => false,
                requestAppExit: () => exitCalls++,
                retryGameAttach: static () => { },
                httpClient: http,
                launchProcess: (_, _, _) => { launchCalls++; return true; });

            await coord.CheckNowAsync(userInitiated: false);
            Assert.AreEqual(1, launchCalls);
            Assert.AreEqual(1, exitCalls);
            Assert.AreEqual(UpdateState.UpdatedRestarting, coord.Status.State);
            Assert.AreEqual("exe-v2.1.0", File.ReadAllText(Path.Combine(idleDir, "HunterPie.Lite.exe")));
            Assert.AreEqual("2.1.0", FileUpdateApplier.ConsumeJustUpdatedMarker(idleDir));
        }
        finally
        {
            DeleteTempDir(idleDir);
        }

        // Case 2: Busy (game attached) stages & notifies without restarting, then applies when exiting cleanly
        string busyDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(busyDir, "HunterPie.Lite.exe"), "exe-v2.0.0");
            bool isBusy = true;
            int launchCalls = 0;
            int exitCalls = 0;
            int notifications = 0;
            int retryAttachCalls = 0;

            using var http = new HttpClient(new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.EndsWith("manifest.json"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifestJson, Encoding.UTF8, "application/json") };
                if (url.EndsWith("1.98.0.0.map"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validMapBytes) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            }));

            using var coord = new UpdateCoordinator(
                config: new LiteConfig(),
                currentVersion: "2.0.0",
                appDir: busyDir,
                logDir: busyDir,
                addressDir: Path.Combine(busyDir, "Address"),
                localization: loc,
                isBusyForAutoRestart: () => isBusy,
                requestAppExit: () => exitCalls++,
                retryGameAttach: () => retryAttachCalls++,
                httpClient: http,
                launchProcess: (_, _, _) => { launchCalls++; return true; },
                idleApplyGrace: TimeSpan.FromMilliseconds(100));

            coord.NotificationRequested += (_, _, _) => notifications++;

            await coord.CheckNowAsync(userInitiated: false);
            Assert.AreEqual(UpdateState.ReadyToApply, coord.Status.State);
            Assert.IsTrue(coord.HasStagedUpdateReady);
            Assert.AreEqual(0, launchCalls);
            Assert.AreEqual(0, exitCalls);
            Assert.AreEqual(1, notifications);
            Assert.AreEqual("exe-v2.0.0", File.ReadAllText(Path.Combine(busyDir, "HunterPie.Lite.exe")));

            // UnsupportedPatch auto-downloads map & triggers RetryAttach
            MapDownloadOutcome mapOutcome = await coord.TryAutoDownloadMapAsync("1.98.0.0", forceRetry: false);
            Assert.AreEqual(MapDownloadOutcome.Downloaded, mapOutcome);
            Assert.AreEqual(1, retryAttachCalls);

            // Clean exit applies pending update WITHOUT relaunching
            Assert.IsTrue(coord.ApplyPendingOnCleanExit());
            Assert.AreEqual("exe-v2.1.0", File.ReadAllText(Path.Combine(busyDir, "HunterPie.Lite.exe")));
            Assert.AreEqual(0, launchCalls, "Clean exit apply must not relaunch.");
        }
        finally
        {
            DeleteTempDir(busyDir);
        }

        // Case 3: Transition from Attached -> Waiting triggers idle auto-apply after grace period
        string waitDir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(waitDir, "HunterPie.Lite.exe"), "exe-v2.0.0");
            bool isBusy = true;
            var exited = new ManualResetEventSlim(false);
            int launchCalls = 0;

            using var http = new HttpClient(new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.ToString();
                if (url.EndsWith("manifest.json"))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifestJson, Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
            }));

            using var coord = new UpdateCoordinator(
                config: new LiteConfig(),
                currentVersion: "2.0.0",
                appDir: waitDir,
                logDir: waitDir,
                addressDir: Path.Combine(waitDir, "Address"),
                localization: loc,
                isBusyForAutoRestart: () => isBusy,
                requestAppExit: () => exited.Set(),
                retryGameAttach: static () => { },
                httpClient: http,
                launchProcess: (_, _, _) => { Interlocked.Increment(ref launchCalls); return true; },
                idleApplyGrace: TimeSpan.FromMilliseconds(80));

            await coord.CheckNowAsync(userInitiated: false);
            Assert.AreEqual(UpdateState.ReadyToApply, coord.Status.State);

            isBusy = false;
            coord.OnGameConnectionStateChanged(BackendConnectionState.Waiting, string.Empty);
            Assert.IsTrue(exited.Wait(TimeSpan.FromSeconds(5)), "Idle transition should apply staged update and request exit.");
            Assert.AreEqual(1, launchCalls);
            Assert.AreEqual("exe-v2.1.0", File.ReadAllText(Path.Combine(waitDir, "HunterPie.Lite.exe")));
        }
        finally
        {
            DeleteTempDir(waitDir);
        }
    }

    [TestMethod]
    public void LiteConfig_UpdatesDefaultsAndSanitization_AndLocalizedUpdateStrings()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"hplite-upd-cfg-{Guid.NewGuid():N}.json");
        try
        {
            var cfg = new LiteConfig();
            Assert.IsTrue(cfg.Updates.AutoUpdateEnabled);
            Assert.IsTrue(cfg.Updates.AutoInstallWhenIdle);
            Assert.IsTrue(cfg.Updates.AutoUpdateMaps);
            Assert.AreEqual(UpdateOptions.DefaultManifestUrl, cfg.Updates.GetEffectiveManifestUrl());

            // Insecure http:// URL is cleared back to default
            cfg.Updates.ManifestUrl = "http://insecure.example.com/manifest.json";
            cfg.Updates.AutoUpdateMaps = false;
            cfg.Save(tempFile);

            LiteConfig reloaded = LiteConfig.Load(tempFile);
            Assert.AreEqual(string.Empty, reloaded.Updates.ManifestUrl);
            Assert.AreEqual(UpdateOptions.DefaultManifestUrl, reloaded.Updates.GetEffectiveManifestUrl());
            Assert.IsFalse(reloaded.Updates.AutoUpdateMaps);

            // Localization check (ES-MX and EN-US)
            string[] keys =
            [
                "SETTINGS_SEC_UPDATES", "SETTINGS_UPD_AUTO", "SETTINGS_UPD_MAPS",
                "SETTINGS_UPD_IDLE", "SETTINGS_UPD_CHECKING", "SETTINGS_UPD_UPTODATE",
                "SETTINGS_UPD_DOWNLOADING", "SETTINGS_UPD_READY", "SETTINGS_UPD_MANUAL",
                "SETTINGS_UPD_APPLYING", "SETTINGS_UPD_RESTARTING", "SETTINGS_UPD_ERROR",
                "SETTINGS_UPD_BTN_CHECK", "SETTINGS_UPD_BTN_CHECKING", "SETTINGS_UPD_BTN_APPLY",
                "SETTINGS_UPD_BTN_DOWNLOAD", "TRAY_UPD_CHECK", "TRAY_UPD_CHECKING",
                "TRAY_UPD_DOWNLOADING", "TRAY_UPD_APPLY", "TRAY_UPD_MANUAL", "TRAY_UPD_SHORT",
                "UPD_BALLOON_READY_TITLE", "UPD_BALLOON_READY_BODY", "UPD_BALLOON_MANUAL_BODY",
                "UPD_BALLOON_UPDATED_BODY", "UPD_BALLOON_UPTODATE_BODY", "UPD_BALLOON_ERROR_BODY",
                "UPD_BALLOON_MAP_BODY", "TIP_UPD_AUTO_T", "TIP_UPD_AUTO_B",
                "TIP_UPD_MAPS_T", "TIP_UPD_MAPS_B", "TIP_UPD_ACT_T", "TIP_UPD_ACT_B"
            ];

            var repo = new LiteLocalizationRepository("es-mx.xml", GetLanguagesDir());
            foreach (string key in keys)
                Assert.AreNotEqual(key, repo.UiText(key), $"Missing ES-MX key: {key}");

            repo.Reload("en-us.xml");
            foreach (string key in keys)
                Assert.AreNotEqual(key, repo.UiText(key), $"Missing EN-US key: {key}");
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
