using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace LaunchBoxMonitorPicker.Core.Updates;

/// <summary>A published release and the files the updater needs from it.</summary>
public sealed record ReleaseInfo(
    SemanticVersion Version,
    string TagName,
    string Name,
    string Notes,
    string PageUrl,
    bool IsPreRelease,
    string? InstallerUrl,
    string? InstallerFileName,
    string? ChecksumsUrl,
    string? PortableUrl);

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,

    /// <summary>The release list could not be read (repository private, renamed, or GitHub refused).</summary>
    Unavailable,

    /// <summary>Network or other error.</summary>
    Failed,
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, ReleaseInfo? Latest, string Message);

public sealed record UpdateDownloadResult(bool Success, string? InstallerPath, string Message);

/// <summary>Where releases are published.</summary>
public sealed record UpdateSource(string Owner, string Repository)
{
    public static UpdateSource Default { get; } = new("Drakey83", "launchbox-monitor-picker");

    public string ReleasesApiUrl => $"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page=20";

    public string ReleasesPageUrl => $"https://github.com/{Owner}/{Repository}/releases";
}

/// <summary>
/// Checks GitHub Releases for a newer version and downloads its installer. Only ever runs when the
/// user clicks "Check for updates" — the app makes no other network connections. Downloads are
/// verified against the release's SHA256SUMS.txt before they can be run.
/// </summary>
public sealed class UpdateService
{
    public const string ChecksumsFileName = "SHA256SUMS.txt";

    private readonly HttpClient _http;
    private readonly UpdateSource _source;
    private readonly SemanticVersion _current;
    private readonly ILogger<UpdateService> _logger;

    public UpdateService(HttpClient http, UpdateSource source, SemanticVersion current, ILogger<UpdateService> logger)
    {
        _http = http;
        _source = source;
        _current = current;
        _logger = logger;
    }

    public SemanticVersion CurrentVersion => _current;

    public UpdateSource Source => _source;

    public async Task<UpdateCheckResult> CheckAsync(bool includePreReleases, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.GetAsync(_source.ReleasesApiUrl, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("Release list unavailable ({Status})", (int)response.StatusCode);
                return new UpdateCheckResult(
                    UpdateCheckStatus.Unavailable,
                    null,
                    "The release list could not be read. The project's GitHub repository may be private or renamed.");
            }

            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var latest = SelectLatest(ParseReleases(json), includePreReleases);
            if (latest is null || latest.Version <= _current)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, latest, $"You have the latest version ({_current}).");
            }

            _logger.LogInformation("Update available: {Current} -> {Latest}", _current, latest.Version);
            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, latest, $"Version {latest.Version} is available (you have {_current}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "Update check failed");
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "Could not check for updates. Check your internet connection and try again.");
        }
    }

    /// <summary>Downloads the release installer into <paramref name="directory"/> and verifies its SHA-256 checksum.</summary>
    public async Task<UpdateDownloadResult> DownloadInstallerAsync(ReleaseInfo release, string directory, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (release.InstallerUrl is null || release.InstallerFileName is null)
        {
            return new UpdateDownloadResult(false, null, "This release has no installer.");
        }

        if (release.ChecksumsUrl is null)
        {
            return new UpdateDownloadResult(false, null, "This release has no checksum file, so its installer cannot be verified.");
        }

        try
        {
            var checksums = await _http.GetStringAsync(release.ChecksumsUrl, cancellationToken).ConfigureAwait(false);
            var expected = FindChecksum(checksums, release.InstallerFileName);
            if (expected is null)
            {
                return new UpdateDownloadResult(false, null, "The checksum file does not list the installer.");
            }

            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, release.InstallerFileName);
            using (var response = await _http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var target = File.Create(path);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (total > 0)
                    {
                        progress?.Report((double)received / total.Value);
                    }
                }
            }

            var actual = await ComputeSha256Async(path, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError("Installer checksum mismatch: expected {Expected}, got {Actual}", expected, actual);
                File.Delete(path);
                return new UpdateDownloadResult(false, null, "The downloaded installer did not match its checksum and was deleted. Try again later.");
            }

            _logger.LogInformation("Downloaded and verified {File}", path);
            return new UpdateDownloadResult(true, path, $"Version {release.Version} downloaded and verified.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Update download failed");
            return new UpdateDownloadResult(false, null, "The download failed. Check your internet connection and try again.");
        }
    }

    /// <summary>Parses the GitHub "list releases" response. Drafts and unparseable tags are skipped.</summary>
    public static IReadOnlyList<ReleaseInfo> ParseReleases(string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = new List<ReleaseInfo>();
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (GetBool(release, "draft"))
            {
                continue;
            }

            var tag = GetString(release, "tag_name");
            var version = SemanticVersion.TryParse(tag);
            if (version is null)
            {
                continue;
            }

            string? installerUrl = null, installerName = null, checksumsUrl = null, portableUrl = null;
            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = GetString(asset, "name");
                    var url = GetString(asset, "browser_download_url");
                    if (name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        installerUrl = url;
                        installerName = name;
                    }
                    else if (name.Equals(ChecksumsFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        checksumsUrl = url;
                    }
                    else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        portableUrl = url;
                    }
                }
            }

            result.Add(new ReleaseInfo(
                version,
                tag,
                GetString(release, "name"),
                GetString(release, "body"),
                GetString(release, "html_url"),
                GetBool(release, "prerelease") || version.IsPreRelease,
                installerUrl,
                installerName,
                checksumsUrl,
                portableUrl));
        }

        return result;
    }

    /// <summary>The newest release, optionally ignoring pre-releases.</summary>
    public static ReleaseInfo? SelectLatest(IEnumerable<ReleaseInfo> releases, bool includePreReleases) =>
        releases.Where(r => includePreReleases || !r.IsPreRelease).OrderByDescending(r => r.Version).FirstOrDefault();

    /// <summary>Finds a file's hash in sha256sum format ("&lt;hex&gt;  &lt;name&gt;" or "&lt;hex&gt; *&lt;name&gt;").</summary>
    public static string? FindChecksum(string checksums, string fileName)
    {
        ArgumentNullException.ThrowIfNull(checksums);
        foreach (var line in checksums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0].Length == 64 &&
                string.Equals(parts[1].TrimStart('*'), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }

        return null;
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    /// <summary>True when the app was installed by the installer (it can update itself), false for the portable zip.</summary>
    public static bool IsInstalledCopy(string appDirectory) => File.Exists(Path.Combine(appDirectory, "unins000.exe"));

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
