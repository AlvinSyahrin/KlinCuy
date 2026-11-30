using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using EnumerationOptions = System.IO.EnumerationOptions;

namespace CleanMyWindows.Core.Safety;

/// <inheritdoc cref="ISafetyGuard"/>
public sealed partial class SafetyGuard : ObservableObject, ISafetyGuard
{
    private const string QuarantineDataExtension = ".quarantine";
    private const string MetadataExtension = ".json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly string[] RegistryRoots =
    {
        "HKLM", "HKEY_LOCAL_MACHINE", "HKCU", "HKEY_CURRENT_USER", "HKCR", "HKEY_CLASSES_ROOT",
        "HKU", "HKEY_USERS", "HKCC", "HKEY_CURRENT_CONFIG",
    };

    private readonly AppPaths _paths;
    private readonly string _windowsRoot;
    private readonly HashSet<string> _protectedExact;
    private readonly List<string> _protectedTrees;
    private readonly List<string> _allowedWindowsSubtrees;

    /// <summary>Dry-Run is on by default so a first launch can never delete anything.</summary>
    [ObservableProperty]
    private bool _isDryRun = true;

    public SafetyGuard()
        : this(AppPaths.Default)
    {
    }

    /// <param name="paths">App data root. Tests pass a temp folder.</param>
    public SafetyGuard(AppPaths paths)
    {
        _paths = paths;
        (_windowsRoot, _protectedExact, _protectedTrees, _allowedWindowsSubtrees) = BuildProtectedPaths(paths);
    }

    public event EventHandler<bool>? DryRunChanged;

    public string QuarantineDirectory => _paths.Quarantine;

    public string BackupDirectory => _paths.Backups;

    partial void OnIsDryRunChanged(bool value) => DryRunChanged?.Invoke(this, value);

    // ---------------------------------------------------------------- protected paths

    public bool IsProtectedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        string stripped = StripDevicePrefix(path);
        if (string.IsNullOrWhiteSpace(stripped)) return true;
        if (stripped.IndexOfAny(new[] { '*', '?' }) >= 0) return true;
        if (!Path.IsPathFullyQualified(stripped)) return true;

        string full;
        try
        {
            full = Normalize(stripped);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }

        var root = Path.GetPathRoot(full);
        if (root is not null && string.Equals(Normalize(root), full, StringComparison.OrdinalIgnoreCase)) return true;
        if (_protectedExact.Contains(full)) return true;

        foreach (var tree in _protectedTrees)
        {
            if (full.Equals(tree, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(tree + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrEmpty(_windowsRoot) &&
            (full.Equals(_windowsRoot, StringComparison.OrdinalIgnoreCase) ||
             full.StartsWith(_windowsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            bool insideAllowed = false;
            foreach (var allowed in _allowedWindowsSubtrees)
            {
                if (full.StartsWith(allowed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    insideAllowed = true;
                    break;
                }
            }

            if (!insideAllowed)
            {
                return true;
            }
        }

        return false;
    }

    private static (string WindowsRoot, HashSet<string> Exact, List<string> Trees, List<string> AllowedWindowsSubtrees) BuildProtectedPaths(AppPaths paths)
    {
        var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var trees = new List<string>();
        var allowedWindows = new List<string>();

        void AddExact(string? p)
        {
            if (!string.IsNullOrEmpty(p)) exact.Add(Normalize(p));
        }

        void AddTree(string? p)
        {
            if (!string.IsNullOrEmpty(p)) trees.Add(Normalize(p));
        }

        void AddAllowedWindowsSubtree(string? p)
        {
            if (!string.IsNullOrEmpty(p))
            {
                string norm = Normalize(p);
                exact.Add(norm);
                allowedWindows.Add(norm);
            }
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string windowsNorm = string.IsNullOrEmpty(windows) ? string.Empty : Normalize(windows);
        AddExact(windows);
        if (!string.IsNullOrEmpty(windows))
        {
            foreach (var sub in new[]
            {
                "System32", "SysWOW64", "WinSxS", "Boot", "servicing", "System", "Fonts",
                "SystemApps", "assembly", "Microsoft.NET", "SystemResources", "INF",
                "Drivers", "DriverStore", "Installer",
            })
            {
                AddTree(Path.Combine(windows, sub));
            }

            foreach (var sub in new[] { "SoftwareDistribution", "Logs" })
            {
                AddExact(Path.Combine(windows, sub));
            }

            AddAllowedWindowsSubtree(Path.Combine(windows, "Temp"));
            AddAllowedWindowsSubtree(Path.Combine(windows, "Prefetch"));
            AddAllowedWindowsSubtree(Path.Combine(windows, "Minidump"));
            AddAllowedWindowsSubtree(Path.Combine(windows, "SoftwareDistribution", "Download"));
            AddAllowedWindowsSubtree(Path.Combine(windows, "SoftwareDistribution", "DeliveryOptimization"));
        }

        foreach (var folder in new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.Startup,
            Environment.SpecialFolder.CommonStartup,
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.CommonStartMenu,
        })
        {
            AddExact(Environment.GetFolderPath(folder));
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            AddExact(Path.GetDirectoryName(profile));            // C:\Users
            AddExact(Path.Combine(profile, "Downloads"));
            AddExact(Path.Combine(profile, "OneDrive"));
            AddExact(Path.Combine(profile, "AppData"));
        }

        // Our own data: quarantine/backups/secrets are managed only through this class.
        AddTree(paths.Root);
        return (windowsNorm, exact, trees, allowedWindows);
    }

    private static string StripDevicePrefix(string path)
    {
        string current = path.Trim();
        while (true)
        {
            if (current.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
                current.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                current = @"\\" + current[8..];
            }
            else if (current.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) ||
                     current.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase) ||
                     current.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase))
            {
                current = current[4..];
            }
            else
            {
                break;
            }
        }

        return current;
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(StripDevicePrefix(path)));

    // ---------------------------------------------------------------- delete

    public async Task<CleanResult> DeleteFileSafelyAsync(string path, DeleteMode mode = DeleteMode.RecycleBin, CancellationToken cancellationToken = default)
    {
        bool dryRun = IsDryRun;
        var result = CleanResult.Empty(dryRun);

        if (IsProtectedPath(path))
        {
            result.ItemsSkipped++;
            result.Errors.Add($"Refused to delete protected path: {path}");
            return result;
        }

        string normalizedPath = Normalize(path);
        bool isFile = File.Exists(normalizedPath);
        bool isDir = !isFile && Directory.Exists(normalizedPath);
        if (!isFile && !isDir)
        {
            result.ItemsSkipped++;
            result.Messages.Add($"Already gone: {path}");
            return result;
        }

        cancellationToken.ThrowIfCancellationRequested();
        long size = await Task.Run(() => MeasureSize(normalizedPath, isDir, cancellationToken), cancellationToken).ConfigureAwait(false);

        if (dryRun)
        {
            result.ItemsProcessed++;
            result.BytesFreed += size;
            result.Messages.Add($"[Dry-Run] Would {(mode == DeleteMode.RecycleBin ? "move to Recycle Bin" : "delete")}: {normalizedPath}");
            return result;
        }

        try
        {
            await Task.Run(() =>
            {
                if (mode == DeleteMode.RecycleBin)
                {
                    SendToRecycleBin(normalizedPath);
                }
                else if (isDir)
                {
                    ClearReadOnly(new DirectoryInfo(normalizedPath));
                    Directory.Delete(normalizedPath, recursive: true);
                }
                else
                {
                    File.SetAttributes(normalizedPath, FileAttributes.Normal);
                    File.Delete(normalizedPath);
                }
            }, cancellationToken).ConfigureAwait(false);

            result.ItemsProcessed++;
            result.BytesFreed += size;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            result.ItemsFailed++;
            result.Errors.Add($"{path}: {ex.Message}");
        }

        return result;
    }

    public async Task<CleanResult> DeleteFilesSafelyAsync(IEnumerable<string> paths, DeleteMode mode = DeleteMode.RecycleBin, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var list = paths.ToList();
        var total = CleanResult.Empty(IsDryRun);
        for (int i = 0; i < list.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress(list.Count == 0 ? 100 : i * 100d / list.Count, list[i], i));
            total.Merge(await DeleteFileSafelyAsync(list[i], mode, cancellationToken).ConfigureAwait(false));
        }
        progress?.Report(new ScanProgress(100, "Done", list.Count));
        return total;
    }

    private static long MeasureSize(string path, bool isDir, CancellationToken ct)
    {
        try
        {
            if (!isDir) return new FileInfo(path).Length;
            long sum = 0;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                ct.ThrowIfCancellationRequested();
                sum += f.Length;
            }
            return sum;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void ClearReadOnly(DirectoryInfo dir)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in dir.EnumerateFiles("*", options))
        {
            if (f.IsReadOnly) f.IsReadOnly = false;
        }
    }

    private static void SendToRecycleBin(string path)
    {
        var op = new NativeMethods.SHFILEOPSTRUCT
        {
            wFunc = NativeMethods.FO_DELETE,
            pFrom = path + '\0', // marshaller adds the second terminating null
            fFlags = NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_SILENT | NativeMethods.FOF_NOERRORUI,
        };
        int rc = NativeMethods.SHFileOperation(ref op);
        if (rc != 0) throw new IOException($"Recycle Bin operation failed (code 0x{rc:X}).");
        if (op.fAnyOperationsAborted) throw new IOException("Recycle Bin operation was aborted.");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Item is still present after Recycle Bin operation (in use?).");
    }

    // ---------------------------------------------------------------- quarantine

    public async Task<QuarantineRecord?> QuarantineFileAsync(string path, string reason, CancellationToken cancellationToken = default)
    {
        bool dryRun = IsDryRun;
        if (IsProtectedPath(path) || !File.Exists(path)) return null;

        try
        {
            var info = new FileInfo(path);
            string sha = await ComputeSha256Async(path, cancellationToken).ConfigureAwait(false);
            string id = Guid.NewGuid().ToString("N");

            if (dryRun)
            {
                return new QuarantineRecord
                {
                    Id = id,
                    OriginalPath = info.FullName,
                    SizeBytes = info.Length,
                    Sha256 = sha,
                    Reason = reason,
                    IsSimulated = true,
                };
            }

            Directory.CreateDirectory(QuarantineDirectory);
            string dest = Path.Combine(QuarantineDirectory, id + QuarantineDataExtension);
            var record = new QuarantineRecord
            {
                Id = id,
                OriginalPath = info.FullName,
                QuarantinePath = dest,
                SizeBytes = info.Length,
                Sha256 = sha,
                Reason = reason,
            };

            File.SetAttributes(path, FileAttributes.Normal);
            await Task.Run(() => File.Move(path, dest), cancellationToken).ConfigureAwait(false);
            await WriteJsonAsync(Path.Combine(QuarantineDirectory, id + MetadataExtension), record, cancellationToken).ConfigureAwait(false);
            return record;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<bool> RestoreQuarantinedFileAsync(QuarantineRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.IsSimulated) return true;
        if (IsProtectedPath(record.OriginalPath)) return false;

        try
        {
            string originalFull = Normalize(record.OriginalPath);
            string quarantineFull = Normalize(record.QuarantinePath);
            if (!IsInside(quarantineFull, QuarantineDirectory)) return false;
            if (IsDryRun) return File.Exists(quarantineFull) && !File.Exists(originalFull);
            if (!File.Exists(quarantineFull) || File.Exists(originalFull)) return false;

            var dir = Path.GetDirectoryName(originalFull);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await Task.Run(() => File.Move(quarantineFull, originalFull), cancellationToken).ConfigureAwait(false);

            string metadataPath = Path.Combine(QuarantineDirectory, record.Id + MetadataExtension);
            if (IsInside(metadataPath, QuarantineDirectory))
            {
                DeleteIfExists(metadataPath);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public Task<bool> DeleteQuarantinedFileAsync(QuarantineRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.IsSimulated) return Task.FromResult(true);

        try
        {
            string quarantineFull = Normalize(record.QuarantinePath);
            if (!IsInside(quarantineFull, QuarantineDirectory)) return Task.FromResult(false);
            if (IsDryRun) return Task.FromResult(File.Exists(quarantineFull));

            DeleteIfExists(quarantineFull);
            string metadataPath = Path.Combine(QuarantineDirectory, record.Id + MetadataExtension);
            if (IsInside(metadataPath, QuarantineDirectory))
            {
                DeleteIfExists(metadataPath);
            }
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.FromResult(false);
        }
    }

    public Task<IReadOnlyList<QuarantineRecord>> GetQuarantineRecordsAsync(CancellationToken cancellationToken = default) =>
        ReadRecordsAsync<QuarantineRecord>(QuarantineDirectory, cancellationToken);

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    // ---------------------------------------------------------------- registry backup

    public async Task<BackupRecord?> BackupRegistryKeyAsync(string keyPath, string description, CancellationToken cancellationToken = default)
    {
        bool dryRun = IsDryRun;
        if (!IsValidRegistryKeyPath(keyPath)) return null;

        string id = Guid.NewGuid().ToString("N");
        if (dryRun)
        {
            return new BackupRecord { Id = id, Kind = BackupKind.Registry, Source = keyPath, Description = description, IsSimulated = true };
        }

        Directory.CreateDirectory(BackupDirectory);
        string file = Path.Combine(BackupDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}_{id}.reg");
        var run = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("reg.exe"),
            new[] { "export", keyPath, file, "/y" },
            TimeSpan.FromMinutes(2),
            cancellationToken).ConfigureAwait(false);

        if (!run.Succeeded || !File.Exists(file)) return null;

        var record = new BackupRecord
        {
            Id = id,
            Kind = BackupKind.Registry,
            Source = keyPath,
            BackupFilePath = file,
            Description = description,
        };
        await WriteJsonAsync(Path.Combine(BackupDirectory, id + MetadataExtension), record, cancellationToken).ConfigureAwait(false);
        return record;
    }

    public async Task<bool> RestoreRegistryBackupAsync(BackupRecord record, CancellationToken cancellationToken = default)
    {
        if (record.IsSimulated) return true;
        if (!File.Exists(record.BackupFilePath)) return false;
        if (IsDryRun) return true;

        var run = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("reg.exe"),
            new[] { "import", record.BackupFilePath },
            TimeSpan.FromMinutes(2),
            cancellationToken).ConfigureAwait(false);
        return run.Succeeded;
    }

    public Task<IReadOnlyList<BackupRecord>> GetBackupRecordsAsync(CancellationToken cancellationToken = default) =>
        ReadRecordsAsync<BackupRecord>(BackupDirectory, cancellationToken);

    internal static bool IsValidRegistryKeyPath(string keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath) || keyPath.Contains('"')) return false;
        int slash = keyPath.IndexOf('\\');
        string root = slash < 0 ? keyPath : keyPath[..slash];
        return RegistryRoots.Contains(root, StringComparer.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- restore point

    public Task<bool> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default)
    {
        if (IsDryRun) return Task.FromResult(true);

        return Task.Run(() =>
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\default");
                using var restore = new ManagementClass(scope, new ManagementPath("SystemRestore"), null);
                using var input = restore.GetMethodParameters("CreateRestorePoint");
                input["Description"] = description.Length > 64 ? description[..64] : description;
                input["RestorePointType"] = 12; // MODIFY_SETTINGS
                input["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
                using var output = restore.InvokeMethod("CreateRestorePoint", input, null);
                return output is not null && Convert.ToUInt32(output["ReturnValue"]) == 0;
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or COMException or InvalidCastException)
            {
                return false;
            }
        }, cancellationToken);
    }

    // ---------------------------------------------------------------- helpers

    private static bool IsInside(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            var full = Normalize(path);
            var dir = Normalize(directory);
            return full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    private static async Task WriteJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, value, JsonOptions, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<T>> ReadRecordsAsync<T>(string directory, CancellationToken ct)
    {
        var list = new List<T>();
        if (!Directory.Exists(directory)) return list;
        foreach (var file in Directory.EnumerateFiles(directory, "*" + MetadataExtension))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var stream = File.OpenRead(file);
                var item = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct).ConfigureAwait(false);
                if (item is not null) list.Add(item);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // Skip unreadable metadata; the data file stays on disk for manual recovery.
            }
        }
        return list;
    }

    private static class NativeMethods
    {
        public const uint FO_DELETE = 0x0003;
        public const ushort FOF_SILENT = 0x0004;
        public const ushort FOF_NOCONFIRMATION = 0x0010;
        public const ushort FOF_ALLOWUNDO = 0x0040;
        public const ushort FOF_NOERRORUI = 0x0400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
    }
}
