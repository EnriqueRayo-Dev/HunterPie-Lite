using HunterPie.Core.Address.Map.Internal;
using HunterPie.Core.Observability.Logging;
using HunterPie.Lite.Config;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace HunterPie.Lite.Update;

public enum MapDownloadOutcome
{
    Downloaded,
    AlreadyExists,
    InvalidVersion,
    ReadOnlyDirectory,
    NotPublishedYet,
    InvalidContent,
    NetworkError
}

public sealed partial class MapUpdateService
{
    private const int MinMapSizeBytes = 100;
    private const int MaxMapSizeBytes = 256 * 1024;

    private readonly HttpClient _httpClient;
    private readonly ILogger? _logger;

    public MapUpdateService(HttpClient httpClient, ILogger? logger = null)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    [GeneratedRegex(@"^\d+(\.\d+){1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex WildsVersionRegex();

    public static bool IsValidGameVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version) && WildsVersionRegex().IsMatch(version.Trim());

    public static bool IsValidWildsMapContent(byte[] bytes)
    {
        if (bytes.Length is < MinMapSizeBytes or > MaxMapSizeBytes)
            return false;

        if (bytes.AsSpan().IndexOf((byte)0) >= 0)
            return false;

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var reader = new StreamReader(ms);
            var parser = new LegacyAddressMapParser(reader);

            nint envMgr = parser.Get<nint>("Game::EnvironmentManager");
            nint enemyMgr = parser.Get<nint>("Game::EnemyManager");
            int[] healthOffsets = parser.Get<int[]>("Monster::Health");

            return envMgr != 0 && enemyMgr != 0 && healthOffsets.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task<MapDownloadOutcome> TryDownloadMapForVersionAsync(
        string gameVersion,
        string addressDir,
        CancellationToken ct,
        string[]? candidateBaseUrls = null)
    {
        if (!IsValidGameVersion(gameVersion))
            return MapDownloadOutcome.InvalidVersion;

        string cleanVersion = gameVersion.Trim();
        string fileName = $"MonsterHunterWilds.{cleanVersion}.map";
        string targetPath = Path.Combine(addressDir, fileName);

        if (File.Exists(targetPath))
            return MapDownloadOutcome.AlreadyExists;

        try
        {
            Directory.CreateDirectory(addressDir);
        }
        catch
        {
            return MapDownloadOutcome.ReadOnlyDirectory;
        }

        if (!FileUpdateApplier.IsDirectoryWritable(addressDir))
            return MapDownloadOutcome.ReadOnlyDirectory;

        string[] sources = candidateBaseUrls is { Length: > 0 }
            ? candidateBaseUrls
            : [UpdateOptions.DefaultOriginMapBaseUrl, UpdateOptions.DefaultUpstreamMapBaseUrl];

        bool sawInvalidContent = false;
        bool sawNetworkError = false;
        bool sawNotFound = false;

        foreach (string rawBase in sources)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(rawBase))
                continue;

            string baseUrl = rawBase.TrimEnd('/') + "/";
            string fullUrl = baseUrl + fileName;

            if (!UpdateManifest.IsAllowedDownloadUrl(fullUrl))
            {
                _logger?.Warning($"Skipping non-allowed map source URL: {fullUrl}");
                continue;
            }

            try
            {
                using HttpResponseMessage response = await _httpClient
                    .GetAsync(fullUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    sawNotFound = true;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    sawNetworkError = true;
                    continue;
                }

                long? contentLen = response.Content.Headers.ContentLength;
                if (contentLen is > MaxMapSizeBytes)
                {
                    sawInvalidContent = true;
                    _logger?.Warning($"Rejected oversized map file from {fullUrl} ({contentLen} bytes).");
                    continue;
                }

                byte[]? bytes = await ReadBoundedBytesAsync(response.Content, MaxMapSizeBytes, ct).ConfigureAwait(false);
                if (bytes is null || !IsValidWildsMapContent(bytes))
                {
                    sawInvalidContent = true;
                    _logger?.Warning($"Rejected invalid Wilds map content from {fullUrl}.");
                    continue;
                }

                string tempPath = targetPath + ".tmp";
                await File.WriteAllBytesAsync(tempPath, bytes, ct).ConfigureAwait(false);
                File.Move(tempPath, targetPath, overwrite: true);
                _logger?.Info($"Downloaded and validated MH Wilds address map: {fileName} from {fullUrl}");
                return MapDownloadOutcome.Downloaded;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                sawNetworkError = true;
                _logger?.Warning($"Failed downloading map '{fileName}' from {fullUrl}: {ex.Message}");
            }
        }

        if (sawInvalidContent)
            return MapDownloadOutcome.InvalidContent;
        if (sawNetworkError)
            return MapDownloadOutcome.NetworkError;
        if (sawNotFound)
            return MapDownloadOutcome.NotPublishedYet;

        return MapDownloadOutcome.NotPublishedYet;
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;

        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
                return ms.ToArray();

            total += read;
            if (total > maxBytes)
                return null;

            ms.Write(buffer, 0, read);
        }
    }
}
