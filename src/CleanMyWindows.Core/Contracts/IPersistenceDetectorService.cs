using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Finds suspicious persistence: Winlogon Shell/Userinit, IFEO debuggers, AppInit_DLLs, WMI subscriptions, unsigned autoruns.</summary>
public interface IPersistenceDetectorService
{
    Task<IReadOnlyList<PersistenceEntry>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Neutralizes entries: registry values restored to defaults or removed after backup,
    /// referenced files quarantined. Respects Dry-Run.
    /// </summary>
    Task<CleanResult> RemoveAsync(IEnumerable<PersistenceEntry> entries, CancellationToken cancellationToken = default);
}
