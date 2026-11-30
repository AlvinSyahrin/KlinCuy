using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Lists and uninstalls Win32 and Store apps, then finds leftovers.</summary>
public interface IAppUninstallerService
{
    /// <summary>Reads HKLM/HKCU (64 and 32 bit) Uninstall keys plus Store packages for the current user.</summary>
    Task<IReadOnlyList<AppEntry>> GetInstalledAppsAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs the app's uninstaller (quiet string when <paramref name="quiet"/> and available). Respects Dry-Run.</summary>
    Task<CleanResult> UninstallAsync(AppEntry app, bool quiet = false, CancellationToken cancellationToken = default);

    /// <summary>Finds leftover folders and registry keys after uninstall. Registry items have <see cref="ScanItem.IsRegistry"/> set.</summary>
    Task<IReadOnlyList<ScanItem>> ScanLeftoversAsync(AppEntry app, CancellationToken cancellationToken = default);

    /// <summary>Removes leftovers: files via Recycle Bin, registry keys after a .reg backup. Respects Dry-Run.</summary>
    Task<CleanResult> CleanLeftoversAsync(IEnumerable<ScanItem> leftovers, CancellationToken cancellationToken = default);
}
