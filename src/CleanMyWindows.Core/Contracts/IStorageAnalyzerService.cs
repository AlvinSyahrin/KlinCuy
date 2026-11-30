using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Folder size tree for a drive or folder. Read-only.</summary>
public interface IStorageAnalyzerService
{
    /// <summary>Ready fixed and removable drives, e.g. "C:\".</summary>
    IReadOnlyList<DriveInfo> GetDrives();

    /// <summary>Builds the size tree under <paramref name="rootPath"/>. Children are sorted by size, largest first.</summary>
    /// <param name="maxDepth">Depth of nodes kept in the tree (sizes still include everything below).</param>
    Task<StorageNode> AnalyzeAsync(string rootPath, int maxDepth = 4, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);
}
