using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using Xunit;

namespace LumenSync.Tests;

public sealed class UpdateServiceTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public int RequestCount { get; private set; }
        public HttpRequestMessage? LastRequest { get; private set; }

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastRequest = request;
            return Task.FromResult(_responder(request));
        }
    }

    [Fact]
    public void SemVersion_ParsesAndOrdersPerSemVer2()
    {
        Assert.True(SemVersion.TryParse("v1.0.0", out var v100));
        Assert.True(SemVersion.TryParse("1.0.1", out var v101));
        Assert.True(SemVersion.TryParse("1.1.0-rc.1", out var v110rc1));
        Assert.True(SemVersion.TryParse("1.1.0-rc.2", out var v110rc2));
        Assert.True(SemVersion.TryParse("v1.1.0+abc123", out var v110));
        Assert.True(SemVersion.TryParse("1.1.0", out var v110Plain));

        Assert.True(v100 < v101);
        Assert.True(v101 < v110rc1);
        Assert.True(v110rc1 < v110rc2);
        Assert.True(v110rc2 < v110);
        Assert.Equal(v110, v110Plain);
        Assert.True(v110rc1.IsPrerelease);
        Assert.False(v110.IsPrerelease);
        Assert.False(SemVersion.TryParse("not-a-version", out _));
    }

    [Fact]
    public void UpdateSettings_IntervalEvaluationRespectsOffPresetsAndCustomDays()
    {
        DateTimeOffset now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

        var off = new UpdateSettings { Frequency = UpdateCheckFrequency.Off, LastCheckedUtc = null };
        Assert.Equal(0, off.GetEffectiveIntervalDays());
        Assert.False(off.IsBackgroundCheckDue(now));

        var weekly = new UpdateSettings { Frequency = UpdateCheckFrequency.Weekly, LastCheckedUtc = now.AddDays(-6) };
        Assert.Equal(7, weekly.GetEffectiveIntervalDays());
        Assert.False(weekly.IsBackgroundCheckDue(now));
        weekly.LastCheckedUtc = now.AddDays(-7);
        Assert.True(weekly.IsBackgroundCheckDue(now));

        var custom = new UpdateSettings { Frequency = UpdateCheckFrequency.Custom, CustomIntervalDays = 10, LastCheckedUtc = now.AddDays(-9) };
        Assert.Equal(10, custom.GetEffectiveIntervalDays());
        Assert.False(custom.IsBackgroundCheckDue(now));
        custom.LastCheckedUtc = now.AddDays(-10);
        Assert.True(custom.IsBackgroundCheckDue(now));

        var neverChecked = new UpdateSettings { Frequency = UpdateCheckFrequency.Daily, LastCheckedUtc = null };
        Assert.True(neverChecked.IsBackgroundCheckDue(now));
    }

    [Fact]
    public async Task CheckForUpdateAsync_WhenOffline_SkipsWithZeroHttpRequests()
    {
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("HTTP should never be invoked when offline"));
        using var http = new HttpClient(handler);
        using var svc = new GitHubUpdateService(
            isOnlineCheck: () => false,
            httpClientFactory: () => http,
            currentVersionOverride: "1.0.0");

        var outcome = await svc.CheckForUpdateAsync(new UpdateSettings(), isManual: false);
        Assert.Equal(UpdateCheckStatus.OfflineSkipped, outcome.Status);
        Assert.Equal(0, handler.RequestCount);

        var manualOutcome = await svc.CheckForUpdateAsync(new UpdateSettings(), isManual: true);
        Assert.Equal(UpdateCheckStatus.OfflineSkipped, manualOutcome.Status);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task CheckForUpdateAsync_WhenDisabled_SkipsBackgroundCheckWithoutHttp()
    {
        var handler = new StubHttpMessageHandler(_ => throw new InvalidOperationException("HTTP should never be invoked when disabled"));
        using var http = new HttpClient(handler);
        using var svc = new GitHubUpdateService(
            isOnlineCheck: () => true,
            httpClientFactory: () => http,
            currentVersionOverride: "1.0.0");

        var outcome = await svc.CheckForUpdateAsync(new UpdateSettings { Frequency = UpdateCheckFrequency.Off }, isManual: false);
        Assert.Equal(UpdateCheckStatus.Disabled, outcome.Status);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ParsesStableReleaseMatchesAssetsAndRejectsUntrustedUrls()
    {
        string json = """
        {
          "tag_name": "v1.2.0",
          "name": "LumenSync v1.2.0",
          "body": "### Added\n- Great feature\n\n---\n\n### Downloads\n| File | Size |\n",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-31T08:00:00Z",
          "html_url": "https://github.com/cedrickylo/lumensync/releases/tag/v1.2.0",
          "assets": [
            {
              "name": "LumenSync-Setup-1.2.0-x64.exe",
              "browser_download_url": "https://github.com/cedrickylo/lumensync/releases/download/v1.2.0/LumenSync-Setup-1.2.0-x64.exe",
              "size": 8400000
            },
            {
              "name": "LumenSync-Setup-Offline-1.2.0-x64.exe",
              "browser_download_url": "https://github.com/cedrickylo/lumensync/releases/download/v1.2.0/LumenSync-Setup-Offline-1.2.0-x64.exe",
              "size": 162000000
            },
            {
              "name": "LumenSync-Portable-1.2.0-x64.zip",
              "browser_download_url": "https://evil.example.com/LumenSync-Portable-1.2.0-x64.zip",
              "size": 9100000
            },
            {
              "name": "SHA256SUMS.txt",
              "browser_download_url": "https://github.com/cedrickylo/lumensync/releases/download/v1.2.0/SHA256SUMS.txt",
              "size": 190
            }
          ]
        }
        """;

        var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            resp.Headers.ETag = new EntityTagHeaderValue("\"etag-120\"");
            return resp;
        });

        using var http = new HttpClient(handler);
        using var svc = new GitHubUpdateService(
            isOnlineCheck: () => true,
            httpClientFactory: () => http,
            currentVersionOverride: "1.1.0");

        var outcome = await svc.CheckForUpdateAsync(new UpdateSettings(), isManual: true);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, outcome.Status);
        Assert.NotNull(outcome.Update);
        Assert.Equal("1.2.0", outcome.Update!.Version);
        Assert.Equal("LumenSync-Setup-1.2.0-x64.exe", outcome.Update.InstallerAssetName);
        Assert.NotNull(outcome.Update.InstallerAssetUrl);
        Assert.Null(outcome.Update.PortableAssetUrl); // Untrusted host rejected!
        Assert.NotNull(outcome.Update.ChecksumsAssetUrl);
        Assert.Equal("\"etag-120\"", outcome.ETag);
        Assert.DoesNotContain("### Downloads", outcome.Update.ReleaseNotesMarkdown);
        Assert.Contains("Great feature", outcome.Update.ReleaseNotesMarkdown);
    }

    [Fact]
    public async Task CheckForUpdateAsync_IgnoresPrereleaseAndDraftReleases()
    {
        string prereleaseJson = """
        {
          "tag_name": "v2.0.0-rc.1",
          "name": "LumenSync v2.0.0-rc.1",
          "body": "RC notes",
          "draft": false,
          "prerelease": true,
          "html_url": "https://github.com/cedrickylo/lumensync/releases/tag/v2.0.0-rc.1",
          "assets": []
        }
        """;

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(prereleaseJson, Encoding.UTF8, "application/json")
        });

        using var http = new HttpClient(handler);
        using var svc = new GitHubUpdateService(
            isOnlineCheck: () => true,
            httpClientFactory: () => http,
            currentVersionOverride: "1.1.0");

        var outcome = await svc.CheckForUpdateAsync(new UpdateSettings(), isManual: true);
        Assert.Equal(UpdateCheckStatus.UpToDate, outcome.Status);
        Assert.Null(outcome.Update);
    }

    [Fact]
    public async Task CheckForUpdateAsync_Handles304NotModifiedUsingCachedUpdate()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        using var http = new HttpClient(handler);
        using var svc = new GitHubUpdateService(
            isOnlineCheck: () => true,
            httpClientFactory: () => http,
            currentVersionOverride: "1.1.0");

        var settings = new UpdateSettings
        {
            CachedETag = "\"etag-120\"",
            CachedUpdate = new AvailableUpdateInfo { Version = "1.2.0", TagName = "v1.2.0", Title = "LumenSync v1.2.0" }
        };

        var outcome = await svc.CheckForUpdateAsync(settings, isManual: false);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, outcome.Status);
        Assert.True(outcome.NotModified);
        Assert.Equal("1.2.0", outcome.Update?.Version);
        Assert.True(handler.LastRequest?.Headers.Contains("If-None-Match") == true);
    }

    [Fact]
    public async Task CheckForUpdateAsync_HandlesNetworkFailureGracefully()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("DNS failure"));
        using var http = new HttpClient(handler);
        using var svc = new GitHubUpdateService(
            isOnlineCheck: () => true,
            httpClientFactory: () => http,
            currentVersionOverride: "1.1.0");

        var outcome = await svc.CheckForUpdateAsync(new UpdateSettings(), isManual: true);
        Assert.Equal(UpdateCheckStatus.Failed, outcome.Status);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Message));
    }

    [Fact]
    public async Task DownloadAndVerifyAssetAsync_VerifiesSha256AndRejectsTamperedPayload()
    {
        byte[] payload = Encoding.UTF8.GetBytes("fake-installer-binary-content-1234567890");
        string validHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string checksumsTxt = $"\uFEFF{validHash}  LumenSync-Setup-1.2.0-x64.exe\n";

        string tempDir = Path.Combine(Path.GetTempPath(), $"lumensync-upd-test-{Guid.NewGuid():N}");
        try
        {
            var update = new AvailableUpdateInfo
            {
                Version = "1.2.0",
                InstallerAssetName = "LumenSync-Setup-1.2.0-x64.exe",
                InstallerAssetUrl = "https://github.com/cedrickylo/lumensync/releases/download/v1.2.0/LumenSync-Setup-1.2.0-x64.exe",
                InstallerSizeBytes = payload.Length,
                ChecksumsAssetUrl = "https://github.com/cedrickylo/lumensync/releases/download/v1.2.0/SHA256SUMS.txt"
            };

            // 1. Valid SHA-256 succeeds
            var okHandler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksumsTxt) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            });

            using (var http = new HttpClient(okHandler))
            using (var svc = new GitHubUpdateService(() => true, () => http, "1.1.0", tempDir))
            {
                var (path, isPortable) = await svc.DownloadAndVerifyAssetAsync(update, preferPortable: false);
                Assert.False(isPortable);
                Assert.True(File.Exists(path));
                Assert.Equal(payload, await File.ReadAllBytesAsync(path));
            }

            // 2. Tampered bytes fail SHA-256 check and leave no .part file behind
            byte[] tampered = Encoding.UTF8.GetBytes("TAMPERED-binary-content");
            var badHandler = new StubHttpMessageHandler(req =>
            {
                if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksumsTxt) };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tampered) };
            });

            string badDir = Path.Combine(tempDir, "bad");
            using (var http = new HttpClient(badHandler))
            using (var svc = new GitHubUpdateService(() => true, () => http, "1.1.0", badDir))
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => svc.DownloadAndVerifyAssetAsync(update, preferPortable: false));
                Assert.False(File.Exists(Path.Combine(badDir, "LumenSync-Setup-1.2.0-x64.exe")));
                Assert.False(File.Exists(Path.Combine(badDir, "LumenSync-Setup-1.2.0-x64.exe.part")));
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ParseSha256Sums_AndTrustedHostValidation_WorkCorrectly()
    {
        string text = """
        aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  LumenSync-Setup-1.1.0-x64.exe
        cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc  LumenSync-Setup-Offline-1.1.0-x64.exe
        bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb *LumenSync-Portable-1.1.0-x64.zip
        """;

        Assert.Equal(new string('a', 64), GitHubUpdateService.ParseSha256Sums(text, "LumenSync-Setup-1.1.0-x64.exe"));
        Assert.Equal(new string('c', 64), GitHubUpdateService.ParseSha256Sums(text, "LumenSync-Setup-Offline-1.1.0-x64.exe"));
        Assert.Equal(new string('b', 64), GitHubUpdateService.ParseSha256Sums(text, "LumenSync-Portable-1.1.0-x64.zip"));
        Assert.Null(GitHubUpdateService.ParseSha256Sums(text, "other.exe"));

        Assert.True(GitHubUpdateService.IsTrustedGitHubUrl("https://github.com/cedrickylo/lumensync/releases/download/v1.1.0/LumenSync-Setup-1.1.0-x64.exe"));
        Assert.True(GitHubUpdateService.IsTrustedGitHubUrl("https://objects.githubusercontent.com/github-production-release-asset-123/file"));
        Assert.False(GitHubUpdateService.IsTrustedGitHubUrl("http://github.com/cedrickylo/lumensync/releases/download/v1.1.0/file.exe"));
        Assert.False(GitHubUpdateService.IsTrustedGitHubUrl("https://github.com/otheruser/lumensync/releases/download/v1.1.0/file.exe"));
        Assert.False(GitHubUpdateService.IsTrustedGitHubUrl("https://example.com/file.exe"));
    }
}
