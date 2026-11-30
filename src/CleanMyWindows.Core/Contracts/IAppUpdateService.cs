namespace CleanMyWindows.Core.Contracts;

/// <summary>Metadata describing the latest available KlinCuy release from GitHub.</summary>
public sealed record AppUpdateInfo
{
    public string CurrentVersion { get; init; } = string.Empty;
    public string LatestVersion { get; init; } = string.Empty;
    public bool IsUpdateAvailable { get; init; }
    public string ReleaseNotes { get; init; } = string.Empty;
    public string? ZipDownloadUrl { get; init; }
    public string? Sha256DownloadUrl { get; init; }
    public string? HtmlUrl { get; init; }
    public string? ErrorMessage { get; init; }
}

/// <summary>Checks GitHub Releases for new KlinCuy versions and orchestrates in-place self-updates.</summary>
public interface IAppUpdateService
{
    /// <summary>Current running application version (e.g. "1.0.1").</summary>
    string CurrentVersion { get; }

    /// <summary>Queries GitHub Releases for the latest release and compares it with <see cref="CurrentVersion"/>.</summary>
    Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken ct = default);

    /// <summary>
    /// Downloads the release zip, verifies SHA-256 if available, extracts files, and launches the updater script.
    /// Reports progress from 0 to 100.
    /// </summary>
    Task<(bool Success, string Message)> DownloadAndLaunchUpdaterAsync(
        AppUpdateInfo update,
        IProgress<double>? progress = null,
        CancellationToken ct = default);
}
