using HunterPie.Core.Observability.Logging;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace HunterPie.Lite.Update;

public static class FileUpdateApplier
{
    public const string JustUpdatedMarkerFileName = ".just-updated";
    public const string InnoUninstallRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{E8B4A73D-4F19-4C8B-9D21-7A6E2C51F0B8}_is1";
    public const string TempUpdateDirPrefix = "HunterPie.Lite-update-";

    private static readonly HashSet<string> PreservedRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "lite-config.json",
        "lite-config.json.tmp",
        "HunterPie.Lite.log",
        "sync-invite.txt",
        JustUpdatedMarkerFileName
    };

    public static bool IsDirectoryWritable(string dirPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
                return false;

            string probe = Path.Combine(dirPath, $".write-test-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static UpdateInstallVariant DetectInstallVariant(string appDir)
    {
        if (!IsDirectoryWritable(appDir))
            return UpdateInstallVariant.ReadOnlyFallback;

        bool hasCoreClr = File.Exists(Path.Combine(appDir, "coreclr.dll"));
        bool hasUninstaller = File.Exists(Path.Combine(appDir, "unins000.exe"));

        if (hasCoreClr)
            return hasUninstaller ? UpdateInstallVariant.InnoSetupWritable : UpdateInstallVariant.SelfContainedZip;

        return UpdateInstallVariant.SlimZip;
    }

    public static UpdatePackageAsset? SelectAssetForVariant(UpdateManifest manifest, UpdateInstallVariant variant) =>
        variant switch
        {
            UpdateInstallVariant.SelfContainedZip => manifest.Packages?.SelfContained,
            UpdateInstallVariant.InnoSetupWritable => manifest.Packages?.SelfContained,
            UpdateInstallVariant.SlimZip => manifest.Packages?.Slim ?? manifest.Packages?.SelfContained,
            UpdateInstallVariant.ReadOnlyFallback => manifest.Packages?.Installer,
            _ => null
        };

    public static string ComputeFileSha256(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256)
    {
        if (!UpdateManifest.IsValidSha256Hex(expectedSha256) || !File.Exists(filePath))
            return false;

        string actual = ComputeFileSha256(filePath);
        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        if (Directory.Exists(destinationDir))
            Directory.Delete(destinationDir, recursive: true);

        Directory.CreateDirectory(destinationDir);
        string root = Path.GetFullPath(destinationDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;

        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue;

                string combined = Path.GetFullPath(Path.Combine(root, entry.FullName));
                if (!combined.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Zip entry escapes destination directory: {entry.FullName}");

                string? entryDir = Path.GetDirectoryName(combined);
                if (!string.IsNullOrEmpty(entryDir))
                    Directory.CreateDirectory(entryDir);

                entry.ExtractToFile(combined, overwrite: true);
            }
        }

        string exePath = Path.Combine(destinationDir, "HunterPie.Lite.exe");
        if (!File.Exists(exePath))
            throw new InvalidDataException("Update package does not contain HunterPie.Lite.exe.");
    }

    public static int ApplyStagedUpdate(
        string stagedDir,
        string targetAppDir,
        string logDir,
        string newVersion,
        bool updateInnoRegistry,
        ILogger? logger = null)
    {
        var applied = new List<(string targetPath, string? oldPath)>();
        int changedCount = 0;

        try
        {
            foreach (string stagedFile in Directory.EnumerateFiles(stagedDir, "*", SearchOption.AllDirectories))
            {
                string relativePath = Path.GetRelativePath(stagedDir, stagedFile);
                bool isRootFile = relativePath.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0;
                if (isRootFile && PreservedRootFiles.Contains(relativePath))
                    continue;

                string targetPath = Path.Combine(targetAppDir, relativePath);
                if (File.Exists(targetPath))
                {
                    string existingHash = ComputeFileSha256(targetPath);
                    string stagedHash = ComputeFileSha256(stagedFile);
                    if (string.Equals(existingHash, stagedHash, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                string? parentDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                if (File.Exists(targetPath))
                {
                    string oldPath = targetPath + ".old";
                    TryDeleteFile(oldPath);

                    File.Move(targetPath, oldPath);
                    try
                    {
                        // Copy (never Move) because stagedDir in %TEMP% may be on a different drive than targetAppDir.
                        File.Copy(stagedFile, targetPath, overwrite: true);
                    }
                    catch
                    {
                        try
                        {
                            if (!File.Exists(targetPath) && File.Exists(oldPath))
                                File.Move(oldPath, targetPath);
                        }
                        catch { }
                        throw;
                    }

                    applied.Add((targetPath, oldPath));
                }
                else
                {
                    File.Copy(stagedFile, targetPath, overwrite: true);
                    applied.Add((targetPath, null));
                }

                changedCount++;
            }

            if (!string.IsNullOrWhiteSpace(logDir))
            {
                Directory.CreateDirectory(logDir);
                File.WriteAllText(Path.Combine(logDir, JustUpdatedMarkerFileName), newVersion.Trim());
            }

            if (updateInnoRegistry && OperatingSystem.IsWindows())
                TryUpdateInnoRegistryVersion(newVersion.Trim(), logger);

            return changedCount;
        }
        catch (Exception ex)
        {
            logger?.Error($"Update apply failed, rolling back {applied.Count} files: {ex.Message}");

            for (int i = applied.Count - 1; i >= 0; i--)
            {
                (string targetPath, string? oldPath) = applied[i];
                try
                {
                    TryDeleteFile(targetPath);
                    if (!string.IsNullOrEmpty(oldPath) && File.Exists(oldPath))
                        File.Move(oldPath, targetPath);
                }
                catch { }
            }

            throw;
        }
    }

    public static int CleanupOldFiles(string appDir, string? tempStagingRoot = null, ILogger? logger = null)
    {
        int deletedCount = 0;

        if (!string.IsNullOrWhiteSpace(appDir) && Directory.Exists(appDir))
        {
            try
            {
                foreach (string oldFile in Directory.EnumerateFiles(appDir, "*.old", SearchOption.AllDirectories))
                {
                    if (TryDeleteFile(oldFile))
                        deletedCount++;
                }
            }
            catch (Exception ex)
            {
                logger?.Warning($"Failed during .old cleanup in '{appDir}': {ex.Message}");
            }
        }

        string tempRoot = tempStagingRoot ?? Path.GetTempPath();
        if (Directory.Exists(tempRoot))
        {
            DateTime cutoffUtc = DateTime.UtcNow.AddHours(-1);
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(tempRoot, TempUpdateDirPrefix + "*"))
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(dir) < cutoffUtc)
                            Directory.Delete(dir, recursive: true);
                    }
                    catch { }
                }
            }
            catch { }
        }

        return deletedCount;
    }

    public static string? ConsumeJustUpdatedMarker(string logDir)
    {
        if (string.IsNullOrWhiteSpace(logDir))
            return null;

        string markerPath = Path.Combine(logDir, JustUpdatedMarkerFileName);
        if (!File.Exists(markerPath))
            return null;

        try
        {
            string version = File.ReadAllText(markerPath).Trim();
            TryDeleteFile(markerPath);
            return string.IsNullOrWhiteSpace(version) ? null : version;
        }
        catch
        {
            return null;
        }
    }

    public static bool TryLaunchUpdatedProcess(string exePath, int currentPid, string? customConfigPath = null)
    {
        try
        {
            if (!File.Exists(exePath))
                return false;

            string args = $"--wait-pid {currentPid}";
            if (!string.IsNullOrWhiteSpace(customConfigPath))
                args += $" --config \"{customConfigPath}\"";

            string workDir = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory;
            Process.Start(new ProcessStartInfo(exePath, args)
            {
                UseShellExecute = false,
                WorkingDirectory = workDir
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryUpdateInnoRegistryVersion(string newVersion, ILogger? logger)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(InnoUninstallRegistrySubKey, writable: true);
            if (key is null)
                return;

            key.SetValue("DisplayVersion", newVersion, RegistryValueKind.String);
            key.SetValue("DisplayName", $"HunterPie.Lite (Monster Hunter Wilds Overlay) {newVersion}", RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            logger?.Warning($"Could not update Inno Setup DisplayVersion registry entry: {ex.Message}");
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
