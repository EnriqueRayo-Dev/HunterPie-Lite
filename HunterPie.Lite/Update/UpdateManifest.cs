using Newtonsoft.Json;

namespace HunterPie.Lite.Update;

public sealed class UpdateManifest
{
    [JsonProperty("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("version")]
    public string Version { get; set; } = string.Empty;

    [JsonProperty("tag")]
    public string Tag { get; set; } = string.Empty;

    [JsonProperty("publishedAtUtc")]
    public string PublishedAtUtc { get; set; } = string.Empty;

    [JsonProperty("releaseUrl")]
    public string ReleaseUrl { get; set; } = string.Empty;

    [JsonProperty("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonProperty("packages")]
    public UpdatePackages? Packages { get; set; }

    private static readonly HashSet<string> AllowedDownloadHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
        "raw.githubusercontent.com"
    };

    public static int CompareVersions(string? left, string? right)
    {
        bool leftOk = TryParseVersion(left, out int[] leftNums, out string leftPre);
        bool rightOk = TryParseVersion(right, out int[] rightNums, out string rightPre);

        if (!leftOk && !rightOk)
            return 0;
        if (!leftOk)
            return -1;
        if (!rightOk)
            return 1;

        for (int i = 0; i < 4; i++)
        {
            int cmp = leftNums[i].CompareTo(rightNums[i]);
            if (cmp != 0)
                return cmp;
        }

        bool leftIsStable = string.IsNullOrEmpty(leftPre);
        bool rightIsStable = string.IsNullOrEmpty(rightPre);
        if (leftIsStable && rightIsStable)
            return 0;
        if (leftIsStable)
            return 1;
        if (rightIsStable)
            return -1;

        return string.Compare(leftPre, rightPre, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsNewerVersion(string currentVersion, string? candidateVersion)
    {
        if (!TryParseVersion(candidateVersion, out _, out _))
            return false;

        return CompareVersions(candidateVersion, currentVersion) > 0;
    }

    public static bool IsAllowedDownloadUrl(string? url, string? manifestUrl = null)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (AllowedDownloadHosts.Contains(uri.Host))
            return true;

        if (!string.IsNullOrWhiteSpace(manifestUrl)
            && Uri.TryCreate(manifestUrl.Trim(), UriKind.Absolute, out Uri? manifestUri)
            && string.Equals(manifestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(manifestUri.Host, uri.Host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public static bool IsValidSha256Hex(string? sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256))
            return false;

        string trimmed = sha256.Trim();
        if (trimmed.Length != 64)
            return false;

        for (int i = 0; i < 64; i++)
        {
            char c = trimmed[i];
            bool isHex = (c >= '0' && c <= '9')
                || (c >= 'a' && c <= 'f')
                || (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }

        return true;
    }

    private static bool TryParseVersion(string? raw, out int[] parts, out string prerelease)
    {
        parts = [0, 0, 0, 0];
        prerelease = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];

        int plusIdx = text.IndexOf('+');
        if (plusIdx >= 0)
            text = text[..plusIdx];

        int dashIdx = text.IndexOf('-');
        if (dashIdx >= 0)
        {
            prerelease = text[(dashIdx + 1)..];
            text = text[..dashIdx];
        }

        if (string.IsNullOrWhiteSpace(text))
            return false;

        string[] tokens = text.Split('.');
        if (tokens.Length is < 1 or > 4)
            return false;

        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Length == 0 || !int.TryParse(tokens[i], out int num) || num < 0)
                return false;
            parts[i] = num;
        }

        return true;
    }
}

public sealed class UpdatePackages
{
    [JsonProperty("selfContained")]
    public UpdatePackageAsset? SelfContained { get; set; }

    [JsonProperty("slim")]
    public UpdatePackageAsset? Slim { get; set; }

    [JsonProperty("installer")]
    public UpdatePackageAsset? Installer { get; set; }
}

public sealed class UpdatePackageAsset
{
    [JsonProperty("fileName")]
    public string FileName { get; set; } = string.Empty;

    [JsonProperty("url")]
    public string Url { get; set; } = string.Empty;

    [JsonProperty("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonProperty("sizeBytes")]
    public long SizeBytes { get; set; }
}

public enum UpdateInstallVariant
{
    SelfContainedZip,
    SlimZip,
    InnoSetupWritable,
    ReadOnlyFallback
}

public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    Downloading,
    ReadyToApply,
    ReadyManualDownload,
    Applying,
    UpdatedRestarting,
    Error
}

public sealed record UpdateStatusSnapshot(
    UpdateState State,
    string CurrentVersion,
    string? LatestVersion = null,
    string? ReleaseUrl = null,
    int DownloadPercent = 0,
    string? ErrorMessage = null,
    bool IsReadOnlyInstall = false)
{
    public static UpdateStatusSnapshot CreateIdle(string currentVersion) =>
        new(UpdateState.Idle, currentVersion);
}
