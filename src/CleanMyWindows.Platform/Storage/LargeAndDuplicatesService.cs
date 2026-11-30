using System.Collections.Concurrent;
using System.Security.Cryptography;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;

namespace CleanMyWindows.Platform.Storage;

/// <summary>Finds large files and exact duplicates (size -> 4KB head+tail hash -> full SHA-256).</summary>
public sealed class LargeAndDuplicatesService : ILargeAndDuplicatesService
{
    internal const int PartialHashWindowBytes = 4096;

    private static readonly EnumerationOptions SafeRecurseOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private readonly ISafetyGuard _safetyGuard;

    public LargeAndDuplicatesService(ISafetyGuard safetyGuard)
    {
        ArgumentNullException.ThrowIfNull(safetyGuard);
        _safetyGuard = safetyGuard;
    }

    public Task<IReadOnlyList<ScanItem>> FindLargeFilesAsync(
        IEnumerable<string> roots,
        long minSizeBytes = 100L * 1024 * 1024,
        int maxResults = 500,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);

        long threshold = Math.Max(0, minSizeBytes);
        var rootList = NormalizeExistingRoots(roots);

        return Task.Run<IReadOnlyList<ScanItem>>(() =>
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matches = new List<FileCandidate>();
            int rootIndex = 0;

            foreach (var root in rootList)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ScanProgress(
                    rootList.Count == 0 ? 100 : rootIndex * 100d / rootList.Count,
                    $"Scanning {root}...",
                    matches.Count));
                rootIndex++;

                foreach (var file in EnumerateFilesSafely(root, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!seen.Add(file.FullName)) continue;

                    long length;
                    DateTime modifiedUtc;
                    try
                    {
                        length = file.Length;
                        modifiedUtc = file.LastWriteTimeUtc;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (length >= threshold)
                    {
                        matches.Add(new FileCandidate(file.FullName, file.Name, file.DirectoryName ?? string.Empty, length, modifiedUtc));
                    }
                }
            }

            var ordered = matches
                .OrderByDescending(m => m.SizeBytes)
                .ThenBy(m => m.FullPath, StringComparer.OrdinalIgnoreCase);

            IEnumerable<FileCandidate> capped = maxResults > 0 ? ordered.Take(maxResults) : ordered;

            var results = capped.Select(m => new ScanItem
            {
                Category = "Large Files",
                Name = m.Name,
                Path = m.FullPath,
                Description = $"{ByteSize.Format(m.SizeBytes)} in {m.Directory}",
                SizeBytes = m.SizeBytes,
                Risk = RiskLevel.Caution,
                IsDirectory = false,
                LastModified = new DateTimeOffset(m.LastWriteTimeUtc, TimeSpan.Zero),
                IsSelected = false,
            }).ToList();

            progress?.Report(new ScanProgress(100, $"Found {results.Count} large files.", results.Count));
            return results;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(
        IEnumerable<string> roots,
        long minSizeBytes = 1024 * 1024,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roots);

        long threshold = Math.Max(1, minSizeBytes);
        var rootList = NormalizeExistingRoots(roots);

        // Stage 1: Group files by exact byte size
        progress?.Report(new ScanProgress(5, "Stage 1/3: Grouping files by exact size...", 0));
        var sizeGroups = await Task.Run(() => CollectSizeCandidates(rootList, threshold, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        if (sizeGroups.Count == 0)
        {
            progress?.Report(new ScanProgress(100, "No duplicate files found.", 0));
            return Array.Empty<DuplicateGroup>();
        }

        // Stage 2: 4KB head + tail partial hash
        progress?.Report(new ScanProgress(35, $"Stage 2/3: Partial hashing {sizeGroups.Sum(g => g.Count)} size-matched files...", 0));
        var partialGroups = await GroupByPartialHashAsync(sizeGroups, cancellationToken).ConfigureAwait(false);

        if (partialGroups.Count == 0)
        {
            progress?.Report(new ScanProgress(100, "No duplicate files found.", 0));
            return Array.Empty<DuplicateGroup>();
        }

        // Stage 3: Full SHA-256 verification
        progress?.Report(new ScanProgress(70, $"Stage 3/3: Full SHA-256 hashing {partialGroups.Sum(g => g.Count)} candidates...", 0));
        var duplicateGroups = await GroupByFullSha256Async(partialGroups, cancellationToken).ConfigureAwait(false);

        var sorted = duplicateGroups
            .OrderByDescending(g => g.WastedBytes)
            .ThenByDescending(g => g.SizeBytes)
            .ToList();

        progress?.Report(new ScanProgress(100, $"Found {sorted.Count} duplicate groups.", sorted.Count));
        return sorted;
    }

    public Task<CleanResult> DeleteAsync(
        IEnumerable<ScanItem> files,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);

        var paths = files
            .Where(f => !f.IsDirectory && !string.IsNullOrWhiteSpace(f.Path))
            .Select(f => f.Path);

        return _safetyGuard.DeleteFilesSafelyAsync(paths, DeleteMode.RecycleBin, progress, cancellationToken);
    }

    // ---------------------------------------------------------------- stage helpers

    private static List<List<FileCandidate>> CollectSizeCandidates(
        List<string> roots,
        long minSizeBytes,
        CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bySize = new Dictionary<long, List<FileCandidate>>();

        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var file in EnumerateFilesSafely(root, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(file.FullName)) continue;

                long length;
                DateTime modifiedUtc;
                try
                {
                    length = file.Length;
                    modifiedUtc = file.LastWriteTimeUtc;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (length < minSizeBytes) continue;

                if (!bySize.TryGetValue(length, out var list))
                {
                    list = new List<FileCandidate>();
                    bySize[length] = list;
                }

                list.Add(new FileCandidate(file.FullName, file.Name, file.DirectoryName ?? string.Empty, length, modifiedUtc));
            }
        }

        return bySize.Values.Where(list => list.Count >= 2).ToList();
    }

    private static async Task<List<List<FileCandidate>>> GroupByPartialHashAsync(
        List<List<FileCandidate>> sizeGroups,
        CancellationToken ct)
    {
        var allCandidates = sizeGroups.SelectMany(g => g).ToList();
        var buckets = new ConcurrentDictionary<(long Size, string PartialHash), ConcurrentBag<FileCandidate>>();

        await Parallel.ForEachAsync(
            allCandidates,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct },
            async (candidate, token) =>
            {
                var partialHash = await ComputePartialHashAsync(candidate.FullPath, candidate.SizeBytes, token).ConfigureAwait(false);
                if (partialHash is null) return;

                var bag = buckets.GetOrAdd((candidate.SizeBytes, partialHash), _ => new ConcurrentBag<FileCandidate>());
                bag.Add(candidate);
            }).ConfigureAwait(false);

        return buckets.Values
            .Where(bag => bag.Count >= 2)
            .Select(bag => bag.ToList())
            .ToList();
    }

    private static async Task<List<DuplicateGroup>> GroupByFullSha256Async(
        List<List<FileCandidate>> partialGroups,
        CancellationToken ct)
    {
        var allCandidates = partialGroups.SelectMany(g => g).ToList();
        var buckets = new ConcurrentDictionary<(long Size, string FullHash), ConcurrentBag<FileCandidate>>();

        await Parallel.ForEachAsync(
            allCandidates,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = ct },
            async (candidate, token) =>
            {
                var fullHash = await ComputeFullSha256Async(candidate.FullPath, token).ConfigureAwait(false);
                if (fullHash is null) return;

                var bag = buckets.GetOrAdd((candidate.SizeBytes, fullHash), _ => new ConcurrentBag<FileCandidate>());
                bag.Add(candidate);
            }).ConfigureAwait(false);

        var groups = new List<DuplicateGroup>();
        foreach (var ((size, hash), bag) in buckets)
        {
            if (bag.Count < 2) continue;

            var ordered = bag
                .OrderBy(c => c.LastWriteTimeUtc)
                .ThenBy(c => c.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var group = new DuplicateGroup
            {
                Hash = hash,
                SizeBytes = size,
            };

            for (int i = 0; i < ordered.Count; i++)
            {
                var c = ordered[i];
                bool isOldest = i == 0;
                group.Files.Add(new ScanItem
                {
                    Category = "Duplicate Files",
                    Name = c.Name,
                    Path = c.FullPath,
                    Description = isOldest
                        ? $"Original (oldest copy) in {c.Directory}"
                        : $"Duplicate copy in {c.Directory}",
                    SizeBytes = c.SizeBytes,
                    Risk = isOldest ? RiskLevel.Caution : RiskLevel.Safe,
                    IsDirectory = false,
                    LastModified = new DateTimeOffset(c.LastWriteTimeUtc, TimeSpan.Zero),
                    IsSelected = !isOldest,
                });
            }

            groups.Add(group);
        }

        return groups;
    }

    internal static async Task<string?> ComputePartialHashAsync(string path, long expectedSize, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                PartialHashWindowBytes,
                useAsync: true);

            long length = stream.Length;
            if (length != expectedSize) return null;

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hasher.AppendData(BitConverter.GetBytes(length));

            var buffer = new byte[PartialHashWindowBytes];
            int headRead = await ReadExactUpToAsync(stream, buffer, PartialHashWindowBytes, ct).ConfigureAwait(false);
            hasher.AppendData(buffer.AsSpan(0, headRead));

            if (length > PartialHashWindowBytes)
            {
                long tailOffset = length - PartialHashWindowBytes;
                stream.Seek(tailOffset, SeekOrigin.Begin);
                int tailRead = await ReadExactUpToAsync(stream, buffer, PartialHashWindowBytes, ct).ConfigureAwait(false);
                hasher.AppendData(buffer.AsSpan(0, tailRead));
            }

            return Convert.ToHexString(hasher.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static async Task<string?> ComputeFullSha256Async(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                81920,
                useAsync: true);

            var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
            return Convert.ToHexString(hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<int> ReadExactUpToAsync(Stream stream, byte[] buffer, int count, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(totalRead, count - totalRead), ct).ConfigureAwait(false);
            if (read == 0) break;
            totalRead += read;
        }
        return totalRead;
    }

    private static List<string> NormalizeExistingRoots(IEnumerable<string> roots)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in roots)
        {
            if (string.IsNullOrWhiteSpace(r)) continue;
            string full;
            try { full = Path.GetFullPath(r); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }

            if (Directory.Exists(full) && seen.Add(Path.TrimEndingDirectorySeparator(full)))
            {
                result.Add(full);
            }
        }

        return result;
    }

    private static IEnumerable<FileInfo> EnumerateFilesSafely(string root, CancellationToken ct)
    {
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(root).EnumerateFiles("*", SafeRecurseOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            yield return file;
        }
    }

    private sealed record FileCandidate(
        string FullPath,
        string Name,
        string Directory,
        long SizeBytes,
        DateTime LastWriteTimeUtc);
}
