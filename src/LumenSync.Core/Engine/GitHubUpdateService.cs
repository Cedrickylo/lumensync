using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using LumenSync.Core.Models;

namespace LumenSync.Core.Engine;

/// <summary>
/// Pure-managed, reflection-free GitHub Releases update service for LumenSync.
/// Strictly checks stable releases at <c>cedrickylo/lumensync</c>, skips silently when offline,
/// supports HTTP ETag conditional checks (304 Not Modified), and enforces SHA-256 verification
/// against <c>SHA256SUMS.txt</c> on trusted GitHub HTTPS hosts before any downloaded asset is used.
/// </summary>
public sealed partial class GitHubUpdateService : IDisposable
{
    private static readonly string[] TrustedAssetHosts =
    [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    private readonly Func<bool> _isOnlineCheck;
    private readonly Func<HttpClient>? _httpClientFactory;
    private readonly SemVersion _currentVersion;
    private readonly string _updatesDirectory;
    private readonly global::System.Threading.Lock _clientLock = new();

    private HttpClient? _httpClient;
    private bool _ownsHttpClient;
    private bool _disposed;

    public GitHubUpdateService(
        Func<bool>? isOnlineCheck = null,
        Func<HttpClient>? httpClientFactory = null,
        string? currentVersionOverride = null,
        string? updatesDirectoryOverride = null)
    {
        _isOnlineCheck = isOnlineCheck ?? (() => true);
        _httpClientFactory = httpClientFactory;
        _currentVersion = !string.IsNullOrWhiteSpace(currentVersionOverride)
            && SemVersion.TryParse(currentVersionOverride, out var parsed)
                ? parsed
                : AppVersionInfo.CurrentSemVersion;
        _updatesDirectory = string.IsNullOrWhiteSpace(updatesDirectoryOverride)
            ? SettingsStore.UpdatesDirectory
            : updatesDirectoryOverride;
    }

    public SemVersion CurrentVersion => _currentVersion;

    public async Task<UpdateCheckOutcome> CheckForUpdateAsync(
        UpdateSettings settings,
        bool isManual,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!isManual && settings.Frequency == UpdateCheckFrequency.Off)
        {
            return new UpdateCheckOutcome
            {
                Status = UpdateCheckStatus.Disabled,
                Message = "Automatic update checks are turned off."
            };
        }

        if (!SafeIsOnline())
        {
            return new UpdateCheckOutcome
            {
                Status = UpdateCheckStatus.OfflineSkipped,
                Message = "You appear to be offline. Connect to the internet to check for updates."
            };
        }

        try
        {
            HttpClient client = GetOrCreateHttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, AppVersionInfo.LatestReleaseApiUrl);
            ApplyGitHubHeaders(req);

            if (!string.IsNullOrWhiteSpace(settings.CachedETag))
            {
                req.Headers.TryAddWithoutValidation("If-None-Match", settings.CachedETag);
            }

            using var metadataCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            metadataCts.CancelAfter(TimeSpan.FromSeconds(12));
            using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, metadataCts.Token).ConfigureAwait(false);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (resp.StatusCode == HttpStatusCode.NotModified)
            {
                AvailableUpdateInfo? cached = settings.CachedUpdate;
                if (cached is not null
                    && SemVersion.TryParse(cached.Version, out var cachedVer)
                    && !cachedVer.IsPrerelease
                    && cachedVer > _currentVersion)
                {
                    return new UpdateCheckOutcome
                    {
                        Status = UpdateCheckStatus.UpdateAvailable,
                        Update = cached.Clone(),
                        Message = $"LumenSync v{cached.Version} is available.",
                        CheckedAtUtc = now,
                        NotModified = true,
                        ETag = settings.CachedETag
                    };
                }

                return new UpdateCheckOutcome
                {
                    Status = UpdateCheckStatus.UpToDate,
                    Message = $"You're up to date (v{_currentVersion}).",
                    CheckedAtUtc = now,
                    NotModified = true,
                    ETag = settings.CachedETag
                };
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckOutcome
                {
                    Status = UpdateCheckStatus.UpToDate,
                    Message = $"You're up to date (v{_currentVersion}).",
                    CheckedAtUtc = now
                };
            }

            if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                bool rateLimited = resp.StatusCode == HttpStatusCode.TooManyRequests
                    || (resp.Headers.TryGetValues("X-RateLimit-Remaining", out var rem) && rem.Contains("0"));
                return new UpdateCheckOutcome
                {
                    Status = rateLimited ? UpdateCheckStatus.RateLimited : UpdateCheckStatus.Failed,
                    Message = rateLimited
                        ? "GitHub API rate limit reached. Please try again later."
                        : $"Could not check GitHub Releases (HTTP {(int)resp.StatusCode})."
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckOutcome
                {
                    Status = UpdateCheckStatus.Failed,
                    Message = $"Could not reach GitHub Releases (HTTP {(int)resp.StatusCode}). Try again later."
                };
            }

            string? etag = resp.Headers.ETag?.ToString();
            if (string.IsNullOrWhiteSpace(etag) && resp.Headers.TryGetValues("ETag", out var rawEtag))
            {
                etag = rawEtag.FirstOrDefault();
            }

            await using Stream bodyStream = await resp.Content.ReadAsStreamAsync(metadataCts.Token).ConfigureAwait(false);
            var dto = await JsonSerializer.DeserializeAsync(bodyStream, LumenSyncJsonContext.Default.GitHubReleaseDto, metadataCts.Token).ConfigureAwait(false);
            if (dto is null)
            {
                return new UpdateCheckOutcome
                {
                    Status = UpdateCheckStatus.Failed,
                    Message = "Received an empty response from GitHub Releases."
                };
            }

            // Strictly stable releases only: ignore drafts and pre-releases
            if (dto.Draft || dto.Prerelease || !SemVersion.TryParse(dto.TagName, out var latestVersion) || latestVersion.IsPrerelease)
            {
                return new UpdateCheckOutcome
                {
                    Status = UpdateCheckStatus.UpToDate,
                    Message = $"You're up to date (v{_currentVersion}).",
                    CheckedAtUtc = now,
                    ETag = etag
                };
            }

            if (latestVersion <= _currentVersion)
            {
                return new UpdateCheckOutcome
                {
                    Status = UpdateCheckStatus.UpToDate,
                    Message = $"You're up to date (v{_currentVersion}).",
                    CheckedAtUtc = now,
                    ETag = etag
                };
            }

            AvailableUpdateInfo info = BuildAvailableUpdateInfo(dto, latestVersion);
            return new UpdateCheckOutcome
            {
                Status = UpdateCheckStatus.UpdateAvailable,
                Update = info,
                Message = $"LumenSync v{info.Version} is available.",
                CheckedAtUtc = now,
                ETag = etag
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckOutcome
            {
                Status = UpdateCheckStatus.Failed,
                Message = "Update check timed out. Try again later."
            };
        }
        catch (HttpRequestException)
        {
            return new UpdateCheckOutcome
            {
                Status = SafeIsOnline() ? UpdateCheckStatus.Failed : UpdateCheckStatus.OfflineSkipped,
                Message = SafeIsOnline()
                    ? "Couldn't reach GitHub right now. Try again later."
                    : "You appear to be offline. Connect to the internet to check for updates."
            };
        }
        catch (JsonException)
        {
            return new UpdateCheckOutcome
            {
                Status = UpdateCheckStatus.Failed,
                Message = "Could not parse release metadata from GitHub."
            };
        }
    }

    /// <summary>
    /// Downloads the appropriate release asset (Setup installer or Portable ZIP) and verifies its
    /// SHA-256 hash against <c>SHA256SUMS.txt</c> before moving it to its final path.
    /// </summary>
    public async Task<(string FilePath, bool IsPortableZip)> DownloadAndVerifyAssetAsync(
        AvailableUpdateInfo update,
        bool preferPortable,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!SafeIsOnline())
        {
            throw new InvalidOperationException("You appear to be offline. Connect to the internet to download the update.");
        }

        string? assetUrl;
        string? assetName;
        long expectedSize;
        bool isPortable;

        if (preferPortable && !string.IsNullOrWhiteSpace(update.PortableAssetUrl))
        {
            assetUrl = update.PortableAssetUrl;
            assetName = update.PortableAssetName;
            expectedSize = update.PortableSizeBytes;
            isPortable = true;
        }
        else if (!string.IsNullOrWhiteSpace(update.InstallerAssetUrl))
        {
            assetUrl = update.InstallerAssetUrl;
            assetName = update.InstallerAssetName;
            expectedSize = update.InstallerSizeBytes;
            isPortable = false;
        }
        else if (!string.IsNullOrWhiteSpace(update.PortableAssetUrl))
        {
            assetUrl = update.PortableAssetUrl;
            assetName = update.PortableAssetName;
            expectedSize = update.PortableSizeBytes;
            isPortable = true;
        }
        else
        {
            throw new InvalidOperationException("This GitHub release does not contain a downloadable Windows x64 package.");
        }

        if (!IsTrustedGitHubUrl(assetUrl))
        {
            throw new InvalidOperationException("Refused to download update asset from an untrusted URL.");
        }

        if (string.IsNullOrWhiteSpace(update.ChecksumsAssetUrl) || !IsTrustedGitHubUrl(update.ChecksumsAssetUrl))
        {
            throw new InvalidOperationException("This release is missing a trusted SHA256SUMS.txt file for integrity verification.");
        }

        string safeFileName = Path.GetFileName(string.IsNullOrWhiteSpace(assetName)
            ? new Uri(assetUrl).Segments.LastOrDefault() ?? $"LumenSync-{update.Version}.bin"
            : assetName);

        HttpClient client = GetOrCreateHttpClient();

        // 1. Download SHA256SUMS.txt first so we fail fast if checksum metadata is missing
        string checksumsText;
        using (var sumReq = new HttpRequestMessage(HttpMethod.Get, update.ChecksumsAssetUrl))
        {
            ApplyDownloadHeaders(sumReq);
            using var sumCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sumCts.CancelAfter(TimeSpan.FromSeconds(15));
            using HttpResponseMessage sumResp = await client.SendAsync(sumReq, HttpCompletionOption.ResponseContentRead, sumCts.Token).ConfigureAwait(false);
            sumResp.EnsureSuccessStatusCode();
            checksumsText = await sumResp.Content.ReadAsStringAsync(sumCts.Token).ConfigureAwait(false);
        }

        string? expectedHash = ParseSha256Sums(checksumsText, safeFileName);
        if (string.IsNullOrWhiteSpace(expectedHash))
        {
            throw new InvalidDataException($"SHA256SUMS.txt does not contain a checksum entry for '{safeFileName}'.");
        }

        Directory.CreateDirectory(_updatesDirectory);
        string finalPath = Path.Combine(_updatesDirectory, safeFileName);
        string partPath = finalPath + ".part";

        try
        {
            // 2. Stream-download the release binary with progress reporting (longer timeout handled via CancellationToken)
            using (var req = new HttpRequestMessage(HttpMethod.Get, assetUrl))
            {
                ApplyDownloadHeaders(req);
                using var metadataCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            metadataCts.CancelAfter(TimeSpan.FromSeconds(12));
            using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, metadataCts.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                // Verify final redirected URI host as well
                if (resp.RequestMessage?.RequestUri is Uri finalUri && !IsTrustedGitHubUrl(finalUri.AbsoluteUri))
                {
                    throw new InvalidOperationException($"Update redirect led to an untrusted host: {finalUri.Host}");
                }

                long? totalBytes = resp.Content.Headers.ContentLength ?? (expectedSize > 0 ? expectedSize : null);
                await using Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 65536, useAsync: true))
                {
                    byte[] buffer = new byte[65536];
                    long totalRead = 0;
                    long startTicks = Stopwatch.GetTimestamp();
                    long lastReportTicks = startTicks;

                    progress?.Report(new UpdateDownloadProgress(0, totalBytes, 0, UpdateDownloadStage.Downloading));

                    int bytesRead;
                    while ((bytesRead = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                        totalRead += bytesRead;

                        if (Stopwatch.GetElapsedTime(lastReportTicks).TotalMilliseconds >= 80)
                        {
                            double elapsedSec = Math.Max(0.05, Stopwatch.GetElapsedTime(startTicks).TotalSeconds);
                            progress?.Report(new UpdateDownloadProgress(totalRead, totalBytes, totalRead / elapsedSec, UpdateDownloadStage.Downloading));
                            lastReportTicks = Stopwatch.GetTimestamp();
                        }
                    }

                    double finalElapsed = Math.Max(0.05, Stopwatch.GetElapsedTime(startTicks).TotalSeconds);
                    progress?.Report(new UpdateDownloadProgress(totalRead, totalBytes ?? totalRead, totalRead / finalElapsed, UpdateDownloadStage.VerifyingChecksum));
                }
            }

            // 3. Verify SHA-256 checksum on disk before touching or running the binary
            string actualHash;
            await using (var verifyStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 65536, useAsync: true))
            {
                byte[] hashBytes = await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false);
                actualHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
            }

            if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actualHash),
                System.Text.Encoding.ASCII.GetBytes(expectedHash.ToLowerInvariant())))
            {
                TryDeleteFile(partPath);
                throw new InvalidDataException("Downloaded update file failed SHA-256 integrity verification and was removed.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            progress?.Report(new UpdateDownloadProgress(expectedSize, expectedSize > 0 ? expectedSize : null, 0, UpdateDownloadStage.PreparingInstaller));
            return (finalPath, isPortable);
        }
        catch
        {
            TryDeleteFile(partPath);
            throw;
        }
    }

    public static bool IsTrustedGitHubUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

        string host = uri.Host;
        bool allowedHost = false;
        foreach (string trusted in TrustedAssetHosts)
        {
            if (host.Equals(trusted, StringComparison.OrdinalIgnoreCase))
            {
                allowedHost = true;
                break;
            }
        }
        if (!allowedHost) return false;

        if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            string expectedPrefix = $"/{AppVersionInfo.RepositoryOwner}/{AppVersionInfo.RepositoryName}/";
            return uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    /// <summary>
    /// Parses a standard <c>SHA256SUMS.txt</c> file (<c>&lt;64-hex&gt;  &lt;filename&gt;</c> or <c>&lt;64-hex&gt; *&lt;filename&gt;</c>)
    /// and returns the lowercase 64-character SHA-256 hex digest for <paramref name="targetFileName"/>.
    /// </summary>
    public static string? ParseSha256Sums(string content, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(targetFileName)) return null;

        string cleanTarget = Path.GetFileName(targetFileName.Trim());
        string cleaned = content.TrimStart('\uFEFF');

        foreach (string rawLine in cleaned.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length < 66) continue;

            var match = Sha256LineRegex().Match(line);
            if (!match.Success) continue;

            string hash = match.Groups[1].Value;
            string name = Path.GetFileName(match.Groups[2].Value.Trim().TrimStart('*'));
            if (name.Equals(cleanTarget, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>
    /// Strips CI-appended download tables, runtime requirement boilerplate, and raw checksum blocks
    /// from GitHub release notes so the in-app WinUI 3 dialog surfaces clean changelog highlights.
    /// </summary>
    public static string CleanReleaseNotesForDisplay(string? rawMarkdown)
    {
        if (string.IsNullOrWhiteSpace(rawMarkdown))
            return "No release notes were provided for this version.";

        string normalized = rawMarkdown.Replace("\r\n", "\n").Trim();

        // Cut at the CI-generated "### Downloads" section (and any horizontal rule right above it)
        var footerMatch = DownloadsFooterRegex().Match(normalized);
        if (footerMatch.Success)
        {
            normalized = normalized[..footerMatch.Index].TrimEnd();
            if (normalized.EndsWith("---", StringComparison.Ordinal))
            {
                normalized = normalized[..^3].TrimEnd();
            }
        }

        return string.IsNullOrWhiteSpace(normalized)
            ? "See the GitHub release page for full details."
            : normalized;
    }

    /// <summary>Best-effort cleanup of stale downloaded update installers and staging directories.</summary>
    public static void CleanupOldUpdateFiles(string? updatesDirectory = null)
    {
        string dir = string.IsNullOrWhiteSpace(updatesDirectory) ? SettingsStore.UpdatesDirectory : updatesDirectory;
        if (!Directory.Exists(dir)) return;

        try
        {
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                try { File.Delete(file); } catch { }
            }
            foreach (string subDir in Directory.EnumerateDirectories(dir))
            {
                try { Directory.Delete(subDir, recursive: true); } catch { }
            }
        }
        catch { }
    }

    private static AvailableUpdateInfo BuildAvailableUpdateInfo(GitHubReleaseDto dto, SemVersion version)
    {
        var info = new AvailableUpdateInfo
        {
            Version = version.ToString(),
            TagName = string.IsNullOrWhiteSpace(dto.TagName) ? $"v{version}" : dto.TagName.Trim(),
            Title = string.IsNullOrWhiteSpace(dto.Name) ? $"LumenSync v{version}" : dto.Name.Trim(),
            ReleaseNotesMarkdown = CleanReleaseNotesForDisplay(dto.Body),
            PublishedAtUtc = dto.PublishedAt,
            HtmlUrl = IsTrustedGitHubUrl(dto.HtmlUrl) ? dto.HtmlUrl! : AppVersionInfo.ReleasesPageUrl
        };

        foreach (GitHubAssetDto asset in dto.Assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Name) || !IsTrustedGitHubUrl(asset.BrowserDownloadUrl))
                continue;

            string name = asset.Name.Trim();
            if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                info.ChecksumsAssetUrl = asset.BrowserDownloadUrl;
            }
            else if (name.StartsWith("LumenSync-Setup-", StringComparison.OrdinalIgnoreCase)
                  && !name.StartsWith("LumenSync-Setup-Offline-", StringComparison.OrdinalIgnoreCase)
                  && !name.Contains("-Offline-", StringComparison.OrdinalIgnoreCase)
                  && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                info.InstallerAssetName = name;
                info.InstallerAssetUrl = asset.BrowserDownloadUrl;
                info.InstallerSizeBytes = asset.Size;
            }
            else if (name.StartsWith("LumenSync-Portable-", StringComparison.OrdinalIgnoreCase)
                  && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                info.PortableAssetName = name;
                info.PortableAssetUrl = asset.BrowserDownloadUrl;
                info.PortableSizeBytes = asset.Size;
            }
        }

        return info;
    }

    private bool SafeIsOnline()
    {
        try { return _isOnlineCheck(); }
        catch { return false; }
    }

    private HttpClient GetOrCreateHttpClient()
    {
        lock (_clientLock)
        {
            if (_httpClient is not null) return _httpClient;

            if (_httpClientFactory is not null)
            {
                _httpClient = _httpClientFactory();
                _ownsHttpClient = false;
            }
            else
            {
                var handler = new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                    ConnectTimeout = TimeSpan.FromSeconds(10),
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
                };
                _httpClient = new HttpClient(handler, disposeHandler: true)
                {
                    Timeout = TimeSpan.FromMinutes(5)
                };
                _ownsHttpClient = true;
            }
            return _httpClient;
        }
    }

    private void ApplyGitHubHeaders(HttpRequestMessage req)
    {
        req.Headers.UserAgent.Clear();
        req.Headers.TryAddWithoutValidation("User-Agent", $"LumenSync/{_currentVersion} (+https://github.com/{AppVersionInfo.RepositoryOwner}/{AppVersionInfo.RepositoryName})");
        req.Headers.Accept.Clear();
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    private void ApplyDownloadHeaders(HttpRequestMessage req)
    {
        req.Headers.UserAgent.Clear();
        req.Headers.TryAddWithoutValidation("User-Agent", $"LumenSync/{_currentVersion} (+https://github.com/{AppVersionInfo.RepositoryOwner}/{AppVersionInfo.RepositoryName})");
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_clientLock)
        {
            if (_ownsHttpClient)
            {
                _httpClient?.Dispose();
            }
            _httpClient = null;
        }
    }

    [GeneratedRegex(@"^([0-9a-fA-F]{64})\s+(.+)$")]
    private static partial Regex Sha256LineRegex();

    [GeneratedRegex(@"(?m)^(?:#{2,3}\s+Downloads\b)")]
    private static partial Regex DownloadsFooterRegex();
}
