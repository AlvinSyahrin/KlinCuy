using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Temp files, browser caches, Windows Update leftovers, crash dumps, thumbnail cache.</summary>
public interface IJunkCleanerService
{
    /// <summary>Scans all known junk locations. Safe items come back pre-selected.</summary>
    Task<IReadOnlyList<ScanItem>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Removes the given items through <see cref="Safety.ISafetyGuard"/>. Respects Dry-Run.</summary>
    Task<CleanResult> CleanAsync(IEnumerable<ScanItem> items, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);
}
