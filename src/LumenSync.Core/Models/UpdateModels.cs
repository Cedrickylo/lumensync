using System.Reflection;
using System.Text.Json.Serialization;

namespace LumenSync.Core.Models;

public enum UpdateCheckFrequency
{
    Off = 0,
    Daily = 1,
    Every3Days = 3,
    Weekly = 7,
    Every14Days = 14,
    Monthly = 30,
    Custom = 99
}

public enum UpdateCheckStatus
{
    None = 0,
    UpToDate = 1,
    UpdateAvailable = 2,
    OfflineSkipped = 3,
    Disabled = 4,
    RateLimited = 5,
    Failed = 6
}

public enum UpdateDownloadStage
{
    Downloading = 0,
    VerifyingChecksum = 1,
    PreparingInstaller = 2,
    Completed = 3
}

public sealed class UpdateSettings
{
    public UpdateCheckFrequency Frequency { get; set; } = UpdateCheckFrequency.Weekly;
    public int CustomIntervalDays { get; set; } = 7;
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public string? SkippedVersion { get; set; }
    public string? LastNotifiedVersion { get; set; }
    public string? CachedETag { get; set; }
    public AvailableUpdateInfo? CachedUpdate { get; set; }

    public int GetEffectiveIntervalDays() => Frequency switch
    {
        UpdateCheckFrequency.Off => 0,
        UpdateCheckFrequency.Daily => 1,
        UpdateCheckFrequency.Every3Days => 3,
        UpdateCheckFrequency.Weekly => 7,
        UpdateCheckFrequency.Every14Days => 14,
        UpdateCheckFrequency.Monthly => 30,
        UpdateCheckFrequency.Custom => Math.Clamp(CustomIntervalDays, 1, 365),
        _ => 7
    };

    public bool IsBackgroundCheckDue(DateTimeOffset utcNow)
    {
        int intervalDays = GetEffectiveIntervalDays();
        if (intervalDays <= 0) return false;
        if (LastCheckedUtc is null) return true;
        return (utcNow - LastCheckedUtc.Value) >= TimeSpan.FromDays(intervalDays);
    }

    public UpdateSettings Clone() => new()
    {
        Frequency = Frequency,
        CustomIntervalDays = CustomIntervalDays,
        LastCheckedUtc = LastCheckedUtc,
        SkippedVersion = SkippedVersion,
        LastNotifiedVersion = LastNotifiedVersion,
        CachedETag = CachedETag,
        CachedUpdate = CachedUpdate?.Clone()
    };
}

public sealed class AvailableUpdateInfo
{
    public string Version { get; set; } = string.Empty;
    public string TagName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ReleaseNotesMarkdown { get; set; } = string.Empty;
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public string HtmlUrl { get; set; } = string.Empty;

    public string? InstallerAssetName { get; set; }
    public string? InstallerAssetUrl { get; set; }
    public long InstallerSizeBytes { get; set; }

    public string? PortableAssetName { get; set; }
    public string? PortableAssetUrl { get; set; }
    public long PortableSizeBytes { get; set; }

    public string? ChecksumsAssetUrl { get; set; }

    public bool HasDownloadableAsset =>
        !string.IsNullOrWhiteSpace(InstallerAssetUrl) || !string.IsNullOrWhiteSpace(PortableAssetUrl);

    public AvailableUpdateInfo Clone() => new()
    {
        Version = Version,
        TagName = TagName,
        Title = Title,
        ReleaseNotesMarkdown = ReleaseNotesMarkdown,
        PublishedAtUtc = PublishedAtUtc,
        HtmlUrl = HtmlUrl,
        InstallerAssetName = InstallerAssetName,
        InstallerAssetUrl = InstallerAssetUrl,
        InstallerSizeBytes = InstallerSizeBytes,
        PortableAssetName = PortableAssetName,
        PortableAssetUrl = PortableAssetUrl,
        PortableSizeBytes = PortableSizeBytes,
        ChecksumsAssetUrl = ChecksumsAssetUrl
    };
}

public sealed class UpdateCheckOutcome
{
    public UpdateCheckStatus Status { get; set; } = UpdateCheckStatus.None;
    public AvailableUpdateInfo? Update { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset? CheckedAtUtc { get; set; }
    public bool NotModified { get; set; }
    public string? ETag { get; set; }
}

public readonly record struct UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double BytesPerSecond,
    UpdateDownloadStage Stage)
{
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
        : null;
}

public sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto> Assets { get; set; } = new();
}

public sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>
/// Dependency-free Semantic Versioning 2.0 parser and comparator supporting optional leading 'v',
/// prerelease labels, and build metadata (ignored during precedence comparison per SemVer 2.0).
/// </summary>
public readonly struct SemVersion : IComparable<SemVersion>, IEquatable<SemVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string? Prerelease { get; }
    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    public SemVersion(int major, int minor, int patch, string? prerelease = null)
    {
        Major = Math.Max(0, major);
        Minor = Math.Max(0, minor);
        Patch = Math.Max(0, patch);
        Prerelease = string.IsNullOrWhiteSpace(prerelease) ? null : prerelease.Trim();
    }

    public static bool TryParse(string? input, out SemVersion result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string s = input.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        if (s.Length == 0) return false;

        // Strip +build metadata (ignored for version precedence)
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];

        string? pre = null;
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            pre = s[(dashIdx + 1)..];
            s = s[..dashIdx];
            if (string.IsNullOrWhiteSpace(pre)) return false;
        }

        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;
        if (!int.TryParse(parts[0], out int major) || major < 0) return false;
        if (!int.TryParse(parts[1], out int minor) || minor < 0) return false;

        int patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;
        if (parts.Length == 4 && (!int.TryParse(parts[3], out int rev) || rev < 0)) return false;

        result = new SemVersion(major, minor, patch, pre);
        return true;
    }

    public int CompareTo(SemVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // Stable release has higher precedence than any prerelease of the same version
        if (!IsPrerelease && !other.IsPrerelease) return 0;
        if (!IsPrerelease) return 1;
        if (!other.IsPrerelease) return -1;

        string[] left = Prerelease!.Split('.');
        string[] right = other.Prerelease!.Split('.');
        int count = Math.Min(left.Length, right.Length);
        for (int i = 0; i < count; i++)
        {
            bool lNum = long.TryParse(left[i], out long lVal);
            bool rNum = long.TryParse(right[i], out long rVal);
            if (lNum && rNum)
            {
                c = lVal.CompareTo(rVal);
                if (c != 0) return c;
            }
            else if (lNum != rNum)
            {
                // Numeric identifiers always have lower precedence than non-numeric identifiers
                return lNum ? -1 : 1;
            }
            else
            {
                c = string.CompareOrdinal(left[i], right[i]);
                if (c != 0) return c;
            }
        }
        return left.Length.CompareTo(right.Length);
    }

    public bool Equals(SemVersion other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is SemVersion v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, Prerelease ?? string.Empty);
    public override string ToString() => IsPrerelease ? $"{Major}.{Minor}.{Patch}-{Prerelease}" : $"{Major}.{Minor}.{Patch}";

    public static bool operator ==(SemVersion left, SemVersion right) => left.Equals(right);
    public static bool operator !=(SemVersion left, SemVersion right) => !left.Equals(right);
    public static bool operator <(SemVersion left, SemVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(SemVersion left, SemVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(SemVersion left, SemVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(SemVersion left, SemVersion right) => left.CompareTo(right) >= 0;
}

public static class AppVersionInfo
{
    public const string RepositoryOwner = "cedrickylo";
    public const string RepositoryName = "lumensync";
    public const string ReleasesPageUrl = "https://github.com/cedrickylo/lumensync/releases";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/cedrickylo/lumensync/releases/latest";

    private static readonly Lazy<SemVersion> s_currentSemVersion = new(ResolveCurrentSemVersion);

    public static SemVersion CurrentSemVersion => s_currentSemVersion.Value;
    public static string CurrentVersion => CurrentSemVersion.ToString();

    private static SemVersion ResolveCurrentSemVersion()
    {
        Assembly asm = Assembly.GetEntryAssembly() ?? typeof(AppVersionInfo).Assembly;
        string? infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (SemVersion.TryParse(infoVer, out var parsedInfo))
        {
            return parsedInfo;
        }

        Version? asmVer = asm.GetName().Version;
        if (asmVer is not null)
        {
            return new SemVersion(asmVer.Major, asmVer.Minor, Math.Max(0, asmVer.Build));
        }

        return new SemVersion(1, 0, 0);
    }
}
