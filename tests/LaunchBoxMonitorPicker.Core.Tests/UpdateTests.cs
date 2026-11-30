using System.Net;
using System.Security.Cryptography;
using System.Text;
using LaunchBoxMonitorPicker.Core.Tests.Fakes;
using LaunchBoxMonitorPicker.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace LaunchBoxMonitorPicker.Core.Tests;

public class SemanticVersionTests
{
    [Theory]
    [InlineData("0.1.0", 0, 1, 0, "")]
    [InlineData("v1.2.3", 1, 2, 3, "")]
    [InlineData("V10.20.30-beta.2", 10, 20, 30, "beta.2")]
    [InlineData("1.0.0+046bb5b", 1, 0, 0, "")]
    [InlineData("1.0.0-rc.1+build.5", 1, 0, 0, "rc.1")]
    public void Parses(string text, int major, int minor, int patch, string pre) =>
        Assert.Equal(new SemanticVersion(major, minor, patch, pre), SemanticVersion.TryParse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("a.b.c")]
    [InlineData("1.2.3-")]
    [InlineData("-1.2.3")]
    public void Rejects(string? text) => Assert.Null(SemanticVersion.TryParse(text));

    [Theory]
    [InlineData("0.2.0", "0.1.0")]
    [InlineData("1.0.0", "0.99.99")]
    [InlineData("0.1.10", "0.1.9")]
    [InlineData("1.0.0", "1.0.0-rc.1")]
    [InlineData("1.0.0-rc.2", "1.0.0-rc.1")]
    [InlineData("1.0.0-rc.10", "1.0.0-rc.9")]
    [InlineData("1.0.0-beta", "1.0.0-alpha")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha")]
    [InlineData("1.0.0-alpha.beta", "1.0.0-alpha.1")]
    public void Orders_by_semver_rules(string higher, string lower)
    {
        var h = SemanticVersion.TryParse(higher)!;
        var l = SemanticVersion.TryParse(lower)!;
        Assert.True(h > l);
        Assert.True(l < h);
        Assert.True(h >= l && l <= h);
    }

    [Fact]
    public void Equal_versions_compare_equal_and_print()
    {
        Assert.Equal(0, SemanticVersion.TryParse("1.2.3")!.CompareTo(SemanticVersion.TryParse("v1.2.3+x")));
        Assert.Equal("1.2.3-rc.1", SemanticVersion.TryParse("1.2.3-rc.1")!.ToString());
        Assert.Equal(1, new SemanticVersion(1, 0, 0).CompareTo(null));
    }
}

public sealed class UpdateServiceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static readonly byte[] InstallerBytes = Encoding.UTF8.GetBytes("pretend installer");

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static string ReleasesJson(string checksumHash) => $$"""
        [
          { "tag_name": "v0.3.0", "name": "Draft", "draft": true, "prerelease": false, "assets": [] },
          { "tag_name": "v0.2.0", "name": "0.2.0", "draft": false, "prerelease": true, "body": "New stuff", "html_url": "https://example.test/r/0.2.0",
            "assets": [
              { "name": "LaunchBoxMonitorPicker-0.2.0-setup.exe", "browser_download_url": "https://example.test/setup.exe" },
              { "name": "LaunchBoxMonitorPicker-0.2.0-portable-win-x64.zip", "browser_download_url": "https://example.test/portable.zip" },
              { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/sums" }
            ] },
          { "tag_name": "v0.1.5", "name": "stable", "draft": false, "prerelease": false, "assets": [] },
          { "tag_name": "not-a-version", "draft": false, "assets": [] }
        ]
        """;

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static UpdateService Service(FakeHandler handler, string current = "0.1.0") =>
        new(new HttpClient(handler), UpdateSource.Default, SemanticVersion.TryParse(current)!, NullLogger<UpdateService>.Instance);

    private static FakeHandler GoodServer(string? sumsOverride = null) => new(req => req.RequestUri!.ToString() switch
    {
        var u when u.StartsWith("https://api.github.com/repos/Drakey83/launchbox-monitor-picker/releases", StringComparison.Ordinal) => Ok(ReleasesJson(Hash(InstallerBytes))),
        "https://example.test/sums" => Ok(sumsOverride ?? $"{Hash(InstallerBytes)}  LaunchBoxMonitorPicker-0.2.0-setup.exe\n{new string('0', 64)}  other.zip\n"),
        "https://example.test/setup.exe" => Ok(InstallerBytes),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    });

    [Fact]
    public void Parses_releases_skipping_drafts_and_bad_tags()
    {
        var releases = UpdateService.ParseReleases(ReleasesJson("x"));
        Assert.Equal(2, releases.Count);
        var r = releases[0];
        Assert.Equal("0.2.0", r.Version.ToString());
        Assert.True(r.IsPreRelease);
        Assert.Equal("LaunchBoxMonitorPicker-0.2.0-setup.exe", r.InstallerFileName);
        Assert.Equal("https://example.test/sums", r.ChecksumsUrl);
        Assert.Equal("https://example.test/portable.zip", r.PortableUrl);
        Assert.Equal("New stuff", r.Notes);
    }

    [Fact]
    public void Latest_respects_the_pre_release_choice()
    {
        var releases = UpdateService.ParseReleases(ReleasesJson("x"));
        Assert.Equal("0.2.0", UpdateService.SelectLatest(releases, includePreReleases: true)!.Version.ToString());
        Assert.Equal("0.1.5", UpdateService.SelectLatest(releases, includePreReleases: false)!.Version.ToString());
        Assert.Null(UpdateService.SelectLatest([], true));
    }

    [Fact]
    public async Task Check_reports_an_available_update()
    {
        var result = await Service(GoodServer()).CheckAsync(includePreReleases: true);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.2.0", result.Latest!.Version.ToString());
    }

    [Fact]
    public async Task Check_reports_up_to_date_when_current_is_newest()
    {
        var result = await Service(GoodServer(), current: "0.2.0").CheckAsync(true);
        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Private_or_missing_repository_is_reported_clearly(HttpStatusCode status)
    {
        var result = await Service(new FakeHandler(_ => new HttpResponseMessage(status))).CheckAsync(true);
        Assert.Equal(UpdateCheckStatus.Unavailable, result.Status);
        Assert.Contains("private", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Network_failure_and_bad_json_are_reported_not_thrown()
    {
        var offline = await Service(new FakeHandler(_ => throw new HttpRequestException("offline"))).CheckAsync(true);
        Assert.Equal(UpdateCheckStatus.Failed, offline.Status);
        var garbage = await Service(new FakeHandler(_ => Ok("{not json"))).CheckAsync(true);
        Assert.Equal(UpdateCheckStatus.Failed, garbage.Status);
    }

    [Fact]
    public async Task Download_verifies_the_checksum_and_reports_progress()
    {
        var service = Service(GoodServer());
        var release = (await service.CheckAsync(true)).Latest!;
        var progress = new List<double>();

        var result = await service.DownloadInstallerAsync(release, _dir.Path, new Progress<double>(progress.Add));

        Assert.True(result.Success, result.Message);
        Assert.Equal(InstallerBytes, await File.ReadAllBytesAsync(result.InstallerPath!));
    }

    [Fact]
    public async Task Tampered_download_is_deleted_and_refused()
    {
        var service = Service(GoodServer(sumsOverride: $"{new string('a', 64)}  LaunchBoxMonitorPicker-0.2.0-setup.exe"));
        var release = (await service.CheckAsync(true)).Latest!;

        var result = await service.DownloadInstallerAsync(release, _dir.Path);

        Assert.False(result.Success);
        Assert.Contains("checksum", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_dir.Path, "LaunchBoxMonitorPicker-0.2.0-setup.exe")));
    }

    [Fact]
    public async Task Release_without_checksums_or_installer_is_refused()
    {
        var service = Service(GoodServer());
        var release = (await service.CheckAsync(true)).Latest!;
        Assert.False((await service.DownloadInstallerAsync(release with { ChecksumsUrl = null }, _dir.Path)).Success);
        Assert.False((await service.DownloadInstallerAsync(release with { InstallerUrl = null }, _dir.Path)).Success);
    }

    [Fact]
    public async Task Checksum_file_missing_the_installer_is_refused()
    {
        var service = Service(GoodServer(sumsOverride: $"{new string('0', 64)}  something-else.exe"));
        var release = (await service.CheckAsync(true)).Latest!;
        var result = await service.DownloadInstallerAsync(release, _dir.Path);
        Assert.False(result.Success);
    }

    [Theory]
    [InlineData("abc  file.exe", "file.exe", null)]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  file.exe", "FILE.EXE", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("1111111111111111111111111111111111111111111111111111111111111111 *file.exe\r\n", "file.exe", "1111111111111111111111111111111111111111111111111111111111111111")]
    public void Finds_checksums_in_sha256sum_format(string sums, string file, string? expected) =>
        Assert.Equal(expected, UpdateService.FindChecksum(sums, file));

    [Fact]
    public void Installed_copy_is_detected_by_its_uninstaller()
    {
        Assert.False(UpdateService.IsInstalledCopy(_dir.Path));
        _dir.CreateFile("unins000.exe");
        Assert.True(UpdateService.IsInstalledCopy(_dir.Path));
    }

    [Fact]
    public void Default_source_points_at_the_project_repository()
    {
        Assert.Equal("https://api.github.com/repos/Drakey83/launchbox-monitor-picker/releases?per_page=20", UpdateSource.Default.ReleasesApiUrl);
        Assert.Equal("https://github.com/Drakey83/launchbox-monitor-picker/releases", UpdateSource.Default.ReleasesPageUrl);
    }
}
