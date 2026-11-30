using System.Runtime.InteropServices;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;

namespace CleanMyWindows.Platform.Cleaners;

/// <summary>Scans and cleans Windows and application cache/temp targets via <see cref="ISafetyGuard"/>.</summary>
public sealed class JunkCleanerService : IJunkCleanerService
{
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private static readonly EnumerationOptions TopDirOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private readonly ISafetyGuard _safetyGuard;
    private readonly IReadOnlyList<JunkTarget> _targets;

    public JunkCleanerService(ISafetyGuard safetyGuard)
        : this(safetyGuard, CreateDefaultTargets())
    {
    }

    internal JunkCleanerService(ISafetyGuard safetyGuard, IReadOnlyList<JunkTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(safetyGuard);
        ArgumentNullException.ThrowIfNull(targets);
        _safetyGuard = safetyGuard;
        _targets = targets;
    }

    internal IReadOnlyList<JunkTarget> Targets => _targets;

    public async Task<IReadOnlyList<ScanItem>> ScanAsync(
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<ScanItem>();
        int total = _targets.Count;

        for (int i = 0; i < total; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = _targets[i];
            progress?.Report(new ScanProgress(total == 0 ? 100 : i * 100d / total, $"Scanning {target.Name}...", results.Count));

            var item = await Task.Run(() => ScanTarget(target, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (item is not null)
            {
                results.Add(item);
            }
        }

        progress?.Report(new ScanProgress(100, $"Found {results.Count} cleanable categories.", results.Count));
        return results;
    }

    public async Task<CleanResult> CleanAsync(
        IEnumerable<ScanItem> items,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        var selected = items.ToList();
        var total = CleanResult.Empty(_safetyGuard.IsDryRun);
        if (selected.Count == 0)
        {
            progress?.Report(new ScanProgress(100, "Nothing selected to clean.", 0));
            return total;
        }

        for (int i = 0; i < selected.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = selected[i];
            progress?.Report(new ScanProgress(i * 100d / selected.Count, $"Cleaning {item.Name}...", total.ItemsProcessed));

            var mode = ResolveDeleteMode(item);
            if (item.Tag is JunkCleanTag tag)
            {
                await CleanTaggedItemAsync(tag, mode, total, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await CleanSinglePathAsync(item.Path, mode, total, cancellationToken).ConfigureAwait(false);
            }
        }

        progress?.Report(new ScanProgress(100, "Clean complete.", total.ItemsProcessed));
        return total;
    }

    private ScanItem? ScanTarget(JunkTarget target, CancellationToken ct)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();
        long totalBytes = 0;
        DateTimeOffset? latestModified = null;

        IEnumerable<string> resolvedPaths;
        try
        {
            resolvedPaths = target.ResolvePaths();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        foreach (var rawPath in resolvedPaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawPath)) continue;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (File.Exists(fullPath))
            {
                if (_safetyGuard.IsProtectedPath(fullPath)) continue;
                try
                {
                    var fi = new FileInfo(fullPath);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (seen.Add(fi.FullName))
                    {
                        files.Add(fi.FullName);
                        totalBytes += fi.Length;
                        var modified = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
                        if (latestModified is null || modified > latestModified) latestModified = modified;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip inaccessible file.
                }
                continue;
            }

            if (!Directory.Exists(fullPath)) continue;
            if (IsReparsePointDirectory(fullPath)) continue;

            roots.Add(fullPath);
            foreach (var file in EnumerateMatchingFiles(fullPath, target.FilePatterns))
            {
                ct.ThrowIfCancellationRequested();
                if (IsRecycleBinSidDesktopIni(target.Id, fullPath, file)) continue;
                if (_safetyGuard.IsProtectedPath(file.FullName)) continue;
                try
                {
                    if (seen.Add(file.FullName))
                    {
                        files.Add(file.FullName);
                        totalBytes += file.Length;
                        var modified = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
                        if (latestModified is null || modified > latestModified) latestModified = modified;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip inaccessible or disappearing file.
                }
            }
        }

        if (files.Count == 0) return null;

        string displayPath = roots.Count > 0 ? roots[0] : files[0];
        return new ScanItem
        {
            Category = target.Category,
            Name = target.Name,
            Path = displayPath,
            Description = $"{target.Description} ({files.Count:N0} {(files.Count == 1 ? "file" : "files")})",
            SizeBytes = totalBytes,
            Risk = target.Risk,
            IsDirectory = roots.Count > 0,
            LastModified = latestModified,
            IsSelected = target.Risk == RiskLevel.Safe,
            Tag = new JunkCleanTag(files, roots, target.ForcePermanent),
        };
    }

    private static IEnumerable<FileInfo> EnumerateMatchingFiles(string root, string[]? patterns)
    {
        var dir = new DirectoryInfo(root);
        if (patterns is null || patterns.Length == 0)
        {
            IEnumerable<FileInfo> all;
            try
            {
                all = dir.EnumerateFiles("*", SafeEnumOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                yield break;
            }

            foreach (var f in all)
            {
                yield return f;
            }
            yield break;
        }

        foreach (var pattern in patterns)
        {
            IEnumerable<FileInfo> matched;
            try
            {
                matched = dir.EnumerateFiles(pattern, SafeEnumOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var f in matched)
            {
                yield return f;
            }
        }
    }

    private async Task CleanTaggedItemAsync(
        JunkCleanTag tag,
        DeleteMode mode,
        CleanResult total,
        CancellationToken ct)
    {
        foreach (var file in tag.Files)
        {
            ct.ThrowIfCancellationRequested();
            await CleanSinglePathAsync(file, mode, total, ct).ConfigureAwait(false);
        }

        // Prune empty non-protected subdirectories below the scanned roots when live.
        if (!_safetyGuard.IsDryRun)
        {
            foreach (var root in tag.Roots)
            {
                ct.ThrowIfCancellationRequested();
                await PruneEmptySubdirectoriesAsync(root, mode, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task CleanSinglePathAsync(
        string path,
        DeleteMode mode,
        CleanResult total,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var res = await _safetyGuard.DeleteFileSafelyAsync(path, mode, ct).ConfigureAwait(false);
        if (res.ItemsFailed > 0 && File.Exists(path) && IsLikelyLockedOrInUse(path, res.Errors))
        {
            total.ItemsSkipped++;
            total.Messages.Add($"Skipped locked file: {path}");
            return;
        }

        total.Merge(res);
    }

    private async Task PruneEmptySubdirectoriesAsync(string root, DeleteMode mode, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return;

        List<string> subDirs;
        try
        {
            subDirs = new DirectoryInfo(root)
                .EnumerateDirectories("*", SafeEnumOptions)
                .Select(d => d.FullName)
                .OrderByDescending(p => p.Length)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var dir in subDirs)
        {
            ct.ThrowIfCancellationRequested();
            if (_safetyGuard.IsProtectedPath(dir)) continue;

            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir, "*", TopDirOptions).Any())
                {
                    await _safetyGuard.DeleteFileSafelyAsync(dir, mode, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip locked or inaccessible directory.
            }
        }
    }

    private static DeleteMode ResolveDeleteMode(ScanItem item)
    {
        if (item.Tag is JunkCleanTag { ForcePermanent: true }) return DeleteMode.Permanent;
        return item.Risk == RiskLevel.Safe ? DeleteMode.Permanent : DeleteMode.RecycleBin;
    }

    private static bool IsLikelyLockedOrInUse(string filePath, IReadOnlyList<string> errors)
    {
        try
        {
            var attrs = File.GetAttributes(filePath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                // Read-only failure is a permission issue rather than an active lock unless sharing check fails.
            }

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException ex)
        {
            return ex.HResult is ErrorSharingViolation or ErrorLockViolation || File.Exists(filePath);
        }
        catch (UnauthorizedAccessException)
        {
            // System/in-use/protected-by-ACL files in shared temp/cache folders should be skipped gracefully.
            return errors.Any(e => e.Contains("used by another process", StringComparison.OrdinalIgnoreCase)
                                || e.Contains("Access to the path", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static bool IsRecycleBinSidDesktopIni(string targetId, string rootFullPath, FileInfo file)
    {
        if (!string.Equals(targetId, "recycle-bin", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(file.Name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) return false;

        string parent = Path.TrimEndingDirectorySeparator(file.DirectoryName ?? string.Empty);
        string root = Path.TrimEndingDirectorySeparator(rootFullPath);
        if (string.Equals(parent, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string parentName = Path.GetFileName(parent);
        return parentName.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReparsePointDirectory(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // ---------------------------------------------------------------- default 32 targets

    internal static IReadOnlyList<JunkTarget> CreateDefaultTargets()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppDataLow = string.IsNullOrEmpty(userProfile) ? string.Empty : Path.Combine(userProfile, "AppData", "LocalLow");

        static IEnumerable<string> Existing(params string[] paths) =>
            paths.Where(p => !string.IsNullOrWhiteSpace(p));

        static IEnumerable<string> ProfileSubfolders(string baseDir, params string[] childDirs)
        {
            if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir)) yield break;
            IEnumerable<string> profiles;
            try
            {
                profiles = Directory.EnumerateDirectories(baseDir, "*", TopDirOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                yield break;
            }

            foreach (var profile in profiles)
            {
                foreach (var child in childDirs)
                {
                    yield return Path.Combine(profile, child);
                }
            }
        }

        static IEnumerable<string> WildcardSubfolders(string baseDir, string pattern)
        {
            if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir)) yield break;
            IEnumerable<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(baseDir, pattern, TopDirOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                yield break;
            }

            foreach (var dir in dirs)
            {
                yield return dir;
            }
        }

        static IEnumerable<string> RecycleBinSidFolders()
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                bool ready = false;
                try { ready = drive.IsReady && drive.DriveType == DriveType.Fixed; }
                catch (IOException) { }
                if (!ready) continue;

                var bin = Path.Combine(drive.Name, "$Recycle.Bin");
                if (!Directory.Exists(bin)) continue;

                IEnumerable<string> sids;
                try { sids = Directory.EnumerateDirectories(bin, "*", TopDirOptions); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

                foreach (var sid in sids)
                {
                    yield return sid;
                }
            }
        }

        return new List<JunkTarget>
        {
            // 1-8: Windows System & Maintenance
            new("windows-temp", "Windows System", "Windows Temp", "Temporary files in C:\\Windows\\Temp.", RiskLevel.Safe,
                () => Existing(Path.Combine(windows, "Temp"))),

            new("user-temp", "Windows System", "User Temp", "Temporary files in user %TEMP%.", RiskLevel.Safe,
                () => Existing(Path.GetTempPath())),

            new("windows-update-download", "Windows Update", "Windows Update Download Cache", "Downloaded Windows Update installer payloads.", RiskLevel.Safe,
                () => Existing(Path.Combine(windows, "SoftwareDistribution", "Download"))),

            new("delivery-optimization", "Windows Update", "Delivery Optimization Cache", "Peer-to-peer Windows Update delivery cache.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(windows, "SoftwareDistribution", "DeliveryOptimization"),
                    Path.Combine(programData, "Microsoft", "Windows", "DeliveryOptimization", "Cache"))),

            new("prefetch", "Windows System", "Windows Prefetch", "Application launch trace cache (.pf files).", RiskLevel.Caution,
                () => Existing(Path.Combine(windows, "Prefetch")),
                FilePatterns: new[] { "*.pf", "*.db" }),

            new("thumbnail-cache", "Windows System", "Thumbnail & Icon Cache", "Explorer thumbnail and icon cache databases.", RiskLevel.Safe,
                () => Existing(Path.Combine(localAppData, "Microsoft", "Windows", "Explorer")),
                FilePatterns: new[] { "thumbcache_*.db", "iconcache_*.db" }),

            new("crash-dumps", "Windows System", "Crash Dumps", "User-mode and kernel crash dump files.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "CrashDumps"),
                    Path.Combine(windows, "Minidump"),
                    Path.Combine(windows, "MEMORY.DMP"))),

            new("recycle-bin", "Windows System", "Recycle Bin", "Deleted files waiting in the Recycle Bin.", RiskLevel.Caution,
                RecycleBinSidFolders,
                ForcePermanent: true),

            new("wer-reports", "Windows System", "Windows Error Reporting", "Archived and queued Windows crash reports.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportQueue"),
                    Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"))),

            new("inet-cache", "Windows System", "Windows INetCache", "Legacy WinINet and IE temporary cache.", RiskLevel.Safe,
                () => Existing(Path.Combine(localAppData, "Microsoft", "Windows", "INetCache", "IE"))),

            // 9-11: GPU & Graphics Shader Caches
            new("directx-shader-cache", "GPU Shader Caches", "DirectX Shader Cache", "Compiled Direct3D shader caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "D3DSCache"),
                    Path.Combine(localAppData, "Microsoft", "DirectX Shader Cache"),
                    Path.Combine(localAppDataLow, "Microsoft", "DXCache"))),

            new("nvidia-shader-cache", "GPU Shader Caches", "NVIDIA Shader Cache", "NVIDIA DXCache, GLCache, and NV_Cache.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "NVIDIA", "DXCache"),
                    Path.Combine(localAppData, "NVIDIA", "GLCache"),
                    Path.Combine(programData, "NVIDIA Corporation", "NV_Cache"))),

            new("amd-shader-cache", "GPU Shader Caches", "AMD Shader Cache", "AMD DirectX, OpenGL, and Vulkan shader caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "AMD", "DxCache"),
                    Path.Combine(localAppData, "AMD", "GLCache"),
                    Path.Combine(localAppData, "AMD", "VkCache"))),

            // 12-16: Browsers (strictly caches only; never cookies, logins, or history)
            new("chrome-cache", "Browsers", "Google Chrome Cache", "Cached web assets, code cache, and GPU cache for Chrome profiles.", RiskLevel.Safe,
                () => ProfileSubfolders(Path.Combine(localAppData, "Google", "Chrome", "User Data"), "Cache", "Code Cache", "GPUCache")),

            new("edge-cache", "Browsers", "Microsoft Edge Cache", "Cached web assets, code cache, and GPU cache for Edge profiles.", RiskLevel.Safe,
                () => ProfileSubfolders(Path.Combine(localAppData, "Microsoft", "Edge", "User Data"), "Cache", "Code Cache", "GPUCache")),

            new("firefox-cache", "Browsers", "Mozilla Firefox Cache", "Mozilla Firefox disk, startup, and jump list caches.", RiskLevel.Safe,
                () => ProfileSubfolders(Path.Combine(localAppData, "Mozilla", "Firefox", "Profiles"), "cache2", "startupCache", "jumpListCache")),

            new("brave-cache", "Browsers", "Brave Browser Cache", "Cached web assets, code cache, and GPU cache for Brave profiles.", RiskLevel.Safe,
                () => ProfileSubfolders(Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"), "Cache", "Code Cache", "GPUCache")),

            new("opera-cache", "Browsers", "Opera Cache", "Opera and Opera GX web, code, and GPU caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "Opera Software", "Opera Stable", "Cache"),
                    Path.Combine(localAppData, "Opera Software", "Opera Stable", "Code Cache"),
                    Path.Combine(localAppData, "Opera Software", "Opera Stable", "GPUCache"),
                    Path.Combine(localAppData, "Opera Software", "Opera GX Stable", "Cache"),
                    Path.Combine(localAppData, "Opera Software", "Opera GX Stable", "Code Cache"),
                    Path.Combine(localAppData, "Opera Software", "Opera GX Stable", "GPUCache"),
                    Path.Combine(appData, "Opera Software", "Opera Stable", "Cache"),
                    Path.Combine(appData, "Opera Software", "Opera GX Stable", "Cache"))),

            // 17-21: Communication & Media Apps
            new("discord-cache", "Applications", "Discord Cache", "Discord media, code, and GPU caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(appData, "discord", "Cache"),
                    Path.Combine(appData, "discord", "Code Cache"),
                    Path.Combine(appData, "discord", "GPUCache"))),

            new("slack-cache", "Applications", "Slack Cache", "Slack workspace media, code, GPU, and Service Worker caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(appData, "Slack", "Cache"),
                    Path.Combine(appData, "Slack", "Code Cache"),
                    Path.Combine(appData, "Slack", "GPUCache"),
                    Path.Combine(appData, "Slack", "Service Worker", "CacheStorage"))),

            new("teams-cache", "Applications", "Microsoft Teams Cache", "Classic and New Microsoft Teams caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(appData, "Microsoft", "Teams", "Cache"),
                    Path.Combine(appData, "Microsoft", "Teams", "Code Cache"),
                    Path.Combine(appData, "Microsoft", "Teams", "GPUCache"),
                    Path.Combine(appData, "Microsoft", "Teams", "blob_storage"),
                    Path.Combine(localAppData, "Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView", "Default", "Cache"),
                    Path.Combine(localAppData, "Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView", "Default", "Code Cache"),
                    Path.Combine(localAppData, "Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView", "Default", "GPUCache"))),

            new("zoom-cache", "Applications", "Zoom Cache", "Zoom temporary WebView cache and log files.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(appData, "Zoom", "logs"),
                    Path.Combine(appData, "Zoom", "data", "WebViewCache"),
                    Path.Combine(localAppData, "Zoom", "logs"))),

            new("spotify-cache", "Applications", "Spotify Cache", "Spotify offline audio/album art cache.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "Spotify", "Data"),
                    Path.Combine(localAppData, "Spotify", "Storage"))),

            // 22-26: Creative, Gaming & IDEs
            new("vscode-cache", "Developer Tools", "VS Code Cache", "Visual Studio Code cache, VSIX cache, GPU cache, and logs.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(appData, "Code", "Cache"),
                    Path.Combine(appData, "Code", "CachedData"),
                    Path.Combine(appData, "Code", "CachedExtensionVSIXs"),
                    Path.Combine(appData, "Code", "Code Cache"),
                    Path.Combine(appData, "Code", "GPUCache"),
                    Path.Combine(appData, "Code", "logs"))),

            new("jetbrains-cache", "Developer Tools", "JetBrains Cache", "JetBrains IDE caches, logs, and temp directories.", RiskLevel.Safe,
                () => ProfileSubfolders(Path.Combine(localAppData, "JetBrains"), "caches", "log", "tmp")),

            new("steam-cache", "Gaming", "Steam Cache", "Steam HTTP, HTML, depot caches and logs.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(programFilesX86, "Steam", "appcache", "httpcache"),
                    Path.Combine(programFilesX86, "Steam", "depotcache"),
                    Path.Combine(programFilesX86, "Steam", "logs"),
                    Path.Combine(localAppData, "Steam", "htmlcache"))),

            new("epic-games-cache", "Gaming", "Epic Games Cache", "Epic Games Launcher webcache and logs.", RiskLevel.Safe,
                () => WildcardSubfolders(Path.Combine(localAppData, "EpicGamesLauncher", "Saved"), "webcache*")
                    .Concat(Existing(Path.Combine(localAppData, "EpicGamesLauncher", "Saved", "Logs")))),

            new("adobe-media-cache", "Applications", "Adobe Common Media Cache", "Adobe Premiere/After Effects media and peak caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(appData, "Adobe", "Common", "Media Cache"),
                    Path.Combine(appData, "Adobe", "Common", "Media Cache Files"),
                    Path.Combine(appData, "Adobe", "Common", "Peak Files"))),

            // 27-32: Package Managers
            new("npm-cache", "Developer Tools", "npm Cache", "Node Package Manager local cache.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "npm-cache"),
                    Path.Combine(appData, "npm-cache", "_cacache"))),

            new("pip-cache", "Developer Tools", "pip Cache", "Python pip wheel and HTTP download cache.", RiskLevel.Safe,
                () => Existing(Path.Combine(localAppData, "pip", "Cache"))),

            new("nuget-cache", "Developer Tools", "NuGet http-cache", ".NET NuGet v3 HTTP and plugin caches.", RiskLevel.Safe,
                () => Existing(
                    Path.Combine(localAppData, "NuGet", "v3-cache"),
                    Path.Combine(localAppData, "NuGet", "plugins-cache"))),

            new("yarn-cache", "Developer Tools", "Yarn Cache", "Yarn package cache.", RiskLevel.Safe,
                () => Existing(Path.Combine(localAppData, "Yarn", "Cache"))),
        };
    }

    internal sealed record JunkTarget(
        string Id,
        string Category,
        string Name,
        string Description,
        RiskLevel Risk,
        Func<IEnumerable<string>> ResolvePaths,
        string[]? FilePatterns = null,
        bool ForcePermanent = false);

    private sealed record JunkCleanTag(
        IReadOnlyList<string> Files,
        IReadOnlyList<string> Roots,
        bool ForcePermanent);
}
