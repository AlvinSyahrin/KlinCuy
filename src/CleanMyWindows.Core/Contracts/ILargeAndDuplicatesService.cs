using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Large file finder and exact duplicate finder (size, then partial hash, then SHA-256).</summary>
public interface ILargeAndDuplicatesService
{
    /// <summary>Files at least <paramref name="minSizeBytes"/> under the roots, largest first.</summary>
    Task<IReadOnlyList<ScanItem>> FindLargeFilesAsync(
        IEnumerable<string> roots,
        long minSizeBytes = 100L * 1024 * 1024,
        int maxResults = 500,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Duplicate groups sorted by wasted bytes. In each group every copy except the oldest is pre-selected.</summary>
    Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(
        IEnumerable<string> roots,
        long minSizeBytes = 1024 * 1024,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Sends files to the Recycle Bin via the safety guard. Respects Dry-Run.</summary>
    Task<CleanResult> DeleteAsync(IEnumerable<ScanItem> files, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);
}
