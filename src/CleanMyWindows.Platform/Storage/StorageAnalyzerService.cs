using System.Collections.Concurrent;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Platform.Storage;

/// <summary>Fast parallel directory tree scanner that skips reparse points to prevent loops and double-counting.</summary>
public sealed class StorageAnalyzerService : IStorageAnalyzerService
{
    private static readonly EnumerationOptions SafeSingleLevelOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public IReadOnlyList<DriveInfo> GetDrives()
    {
        var drives = new List<DriveInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.IsReady && (drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable))
                {
                    drives.Add(drive);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip drives that fail readiness probe.
            }
        }
        return drives;
    }

    public Task<StorageNode> AnalyzeAsync(
        string rootPath,
        int maxDepth = 4,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            throw new ArgumentException("Root path cannot be empty.", nameof(rootPath));
        }

        string fullRoot = Path.GetFullPath(rootPath);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Directory not found: {fullRoot}");
        }

        int clampedMaxDepth = Math.Max(0, maxDepth);

        return Task.Run(() =>
        {
            var tracker = new ProgressTracker(progress);
            var rootInfo = new DirectoryInfo(fullRoot);
            var rootNode = ScanDirectory(rootInfo, parent: null, depth: 0, clampedMaxDepth, tracker, cancellationToken);
            progress?.Report(new ScanProgress(100, $"Analyzed {rootNode.FullPath}", (int)Math.Min(int.MaxValue, rootNode.FileCount)));
            return rootNode;
        }, cancellationToken);
    }

    private static StorageNode ScanDirectory(
        DirectoryInfo dirInfo,
        StorageNode? parent,
        int depth,
        int maxDepth,
        ProgressTracker tracker,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string displayName = string.IsNullOrEmpty(dirInfo.Name) ? dirInfo.FullName : dirInfo.Name;
        var node = new StorageNode
        {
            Name = displayName,
            FullPath = dirInfo.FullName,
            IsDirectory = true,
            LastModified = TryGetLastModified(dirInfo),
            Parent = parent,
        };

        // Guard against reparse points (symlinks/junctions) even when entered as rootPath.
        if (depth > 0 && IsReparsePoint(dirInfo))
        {
            return node;
        }

        tracker.ReportIfDue(dirInfo.FullName);

        var subDirs = new List<DirectoryInfo>();
        long directFileBytes = 0;
        long directFileCount = 0;
        var fileNodes = depth < maxDepth ? new List<StorageNode>() : null;

        try
        {
            foreach (var entry in dirInfo.EnumerateFileSystemInfos("*", SafeSingleLevelOptions))
            {
                ct.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                if (entry is DirectoryInfo subDir)
                {
                    if (subDir.LinkTarget is not null) continue;
                    subDirs.Add(subDir);
                }
                else if (entry is FileInfo file)
                {
                    long len = TryGetLength(file);
                    directFileBytes += len;
                    directFileCount++;
                    tracker.IncrementFiles();

                    if (fileNodes is not null)
                    {
                        fileNodes.Add(new StorageNode
                        {
                            Name = file.Name,
                            FullPath = file.FullName,
                            IsDirectory = false,
                            SizeBytes = len,
                            FileCount = 1,
                            DirectoryCount = 0,
                            LastModified = TryGetLastModified(file),
                            Parent = node,
                        });
                    }
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            node.IsPartial = true;
        }

        long totalBytes = directFileBytes;
        long totalFiles = directFileCount;
        long totalDirs = subDirs.Count;
        bool anyPartial = node.IsPartial;

        if (subDirs.Count > 0)
        {
            if (depth < 2 && subDirs.Count > 1)
            {
                var childNodes = new ConcurrentBag<StorageNode>();
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 16),
                    CancellationToken = ct,
                };

                Parallel.ForEach(subDirs, parallelOptions, subDir =>
                {
                    var child = ScanDirectory(
                        subDir,
                        parent: depth < maxDepth ? node : null,
                        depth + 1,
                        maxDepth,
                        tracker,
                        ct);
                    childNodes.Add(child);
                });

                foreach (var child in childNodes)
                {
                    totalBytes += child.SizeBytes;
                    totalFiles += child.FileCount;
                    totalDirs += child.DirectoryCount;
                    if (child.IsPartial) anyPartial = true;

                    if (depth < maxDepth)
                    {
                        node.Children.Add(child);
                    }
                }
            }
            else
            {
                foreach (var subDir in subDirs)
                {
                    var child = ScanDirectory(
                        subDir,
                        parent: depth < maxDepth ? node : null,
                        depth + 1,
                        maxDepth,
                        tracker,
                        ct);

                    totalBytes += child.SizeBytes;
                    totalFiles += child.FileCount;
                    totalDirs += child.DirectoryCount;
                    if (child.IsPartial) anyPartial = true;

                    if (depth < maxDepth)
                    {
                        node.Children.Add(child);
                    }
                }
            }
        }

        if (fileNodes is not null && fileNodes.Count > 0)
        {
            node.Children.AddRange(fileNodes);
        }

        if (node.Children.Count > 1)
        {
            node.Children.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
        }

        node.SizeBytes = totalBytes;
        node.FileCount = totalFiles;
        node.DirectoryCount = totalDirs;
        node.IsPartial = anyPartial;
        return node;
    }

    private static bool IsReparsePoint(FileSystemInfo info)
    {
        try
        {
            return (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static long TryGetLength(FileInfo file)
    {
        try { return file.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static DateTimeOffset? TryGetLastModified(FileSystemInfo info)
    {
        try { return new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private sealed class ProgressTracker
    {
        private readonly IProgress<ScanProgress>? _progress;
        private long _lastReportTicks;
        private int _filesCount;

        public ProgressTracker(IProgress<ScanProgress>? progress)
        {
            _progress = progress;
            _lastReportTicks = Environment.TickCount64;
        }

        public void IncrementFiles() => Interlocked.Increment(ref _filesCount);

        public void ReportIfDue(string currentPath)
        {
            if (_progress is null) return;
            long now = Environment.TickCount64;
            long prev = Volatile.Read(ref _lastReportTicks);
            if (now - prev < 75) return;
            if (Interlocked.CompareExchange(ref _lastReportTicks, now, prev) == prev)
            {
                _progress.Report(new ScanProgress(null, currentPath, Volatile.Read(ref _filesCount)));
            }
        }
    }
}
