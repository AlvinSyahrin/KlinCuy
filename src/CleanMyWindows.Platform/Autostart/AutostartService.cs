using System.Reflection;
using System.Runtime.InteropServices;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Platform.Infrastructure;
using CleanMyWindows.Platform.Security;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;

namespace CleanMyWindows.Platform.Autostart;

/// <summary>
/// Enumerates Windows autostart entries (Run/RunOnce, Startup folders, logon/boot scheduled tasks)
/// with Task Manager StartupApproved status, Authenticode signature checks, and safe .reg backups.
/// </summary>
public sealed class AutostartService : IAutostartService
{
    private const string HkcuRun = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string HkcuRunOnce = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string HklmRun = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string HklmRunOnce = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string HklmRun32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

    private const string HkcuApprovedRun = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string HkcuApprovedStartupFolder = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    private const string HklmApprovedRun = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string HklmApprovedRun32 = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string HklmApprovedStartupFolder = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private readonly ISafetyGuard _safetyGuard;

    public AutostartService(ISafetyGuard safetyGuard)
    {
        _safetyGuard = safetyGuard ?? throw new ArgumentNullException(nameof(safetyGuard));
    }

    public System.Threading.Tasks.Task<IReadOnlyList<StartupEntry>> GetEntriesAsync(CancellationToken cancellationToken = default)
    {
        return System.Threading.Tasks.Task.Run<IReadOnlyList<StartupEntry>>(() =>
        {
            var entries = new List<StartupEntry>();

            ReadRegistryRunKey(HkcuRun, HkcuApprovedRun, StartupLocation.RegistryCurrentUserRun, RegistryView.Default, entries, cancellationToken);
            ReadRegistryRunKey(HkcuRunOnce, HkcuApprovedRun, StartupLocation.RegistryCurrentUserRunOnce, RegistryView.Default, entries, cancellationToken);
            ReadRegistryRunKey(HklmRun, HklmApprovedRun, StartupLocation.RegistryLocalMachineRun, RegistryView.Registry64, entries, cancellationToken);
            ReadRegistryRunKey(HklmRunOnce, HklmApprovedRun, StartupLocation.RegistryLocalMachineRunOnce, RegistryView.Registry64, entries, cancellationToken);
            ReadRegistryRunKey(HklmRun32, HklmApprovedRun32, StartupLocation.RegistryLocalMachineRun32, RegistryView.Registry64, entries, cancellationToken);

            ReadStartupFolder(
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                HkcuApprovedStartupFolder,
                StartupLocation.StartupFolderUser,
                entries,
                cancellationToken);

            ReadStartupFolder(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                HklmApprovedStartupFolder,
                StartupLocation.StartupFolderCommon,
                entries,
                cancellationToken);

            ReadScheduledStartupTasks(entries, cancellationToken);

            return entries;
        }, cancellationToken);
    }

    public async System.Threading.Tasks.Task<CleanResult> SetEnabledAsync(
        StartupEntry entry,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool dryRun = _safetyGuard.IsDryRun;

        if (entry.Location == StartupLocation.ScheduledTask)
        {
            return await SetScheduledTaskEnabledAsync(entry, enabled, dryRun, cancellationToken).ConfigureAwait(false);
        }

        string approvedKeyPath = GetStartupApprovedKeyPath(entry.Location);
        string backupTarget = RegistryHelper.KeyExists(approvedKeyPath)
            ? approvedKeyPath
            : (entry.RegistryPath ?? approvedKeyPath);

        if (RegistryHelper.KeyExists(backupTarget))
        {
            var backup = await _safetyGuard.BackupRegistryKeyAsync(
                backupTarget,
                $"Backup before {(enabled ? "enabling" : "disabling")} startup entry '{entry.Name}'",
                cancellationToken).ConfigureAwait(false);

            if (backup is null && !dryRun)
            {
                return CleanResult.Failed(dryRun, $"Failed to create registry backup for '{backupTarget}'.");
            }
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would {(enabled ? "enable" : "disable")} startup entry '{entry.Name}'.");
            return sim;
        }

        try
        {
            string valueName = GetApprovedValueName(entry);
            using var key = OpenOrCreateWritableKey(approvedKeyPath, GetRegistryView(entry.Location));
            if (key is null)
            {
                return CleanResult.Failed(false, $"Access denied opening '{approvedKeyPath}'.");
            }

            key.SetValue(valueName, BuildStartupApprovedBytes(enabled), RegistryValueKind.Binary);

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"{(enabled ? "Enabled" : "Disabled")} startup entry '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to update '{entry.Name}': {ex.Message}");
        }
    }

    public async System.Threading.Tasks.Task<CleanResult> RemoveAsync(
        StartupEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool dryRun = _safetyGuard.IsDryRun;

        if (entry.Location is StartupLocation.StartupFolderUser or StartupLocation.StartupFolderCommon)
        {
            string? path = entry.FilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                return CleanResult.Failed(dryRun, $"Startup file path is missing for '{entry.Name}'.");
            }
            return await _safetyGuard.DeleteFileSafelyAsync(path, DeleteMode.RecycleBin, cancellationToken).ConfigureAwait(false);
        }

        if (entry.Location == StartupLocation.ScheduledTask)
        {
            return await DeleteScheduledTaskAsync(entry, dryRun, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(entry.RegistryPath))
        {
            return CleanResult.Failed(dryRun, $"Registry path is missing for '{entry.Name}'.");
        }

        var backup = await _safetyGuard.BackupRegistryKeyAsync(
            entry.RegistryPath,
            $"Backup before removing startup entry '{entry.Name}'",
            cancellationToken).ConfigureAwait(false);

        if (backup is null && !dryRun)
        {
            return CleanResult.Failed(dryRun, $"Failed to back up registry key '{entry.RegistryPath}'.");
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would remove startup entry '{entry.Name}' from '{entry.RegistryPath}'.");
            return sim;
        }

        try
        {
            var view = GetRegistryView(entry.Location);
            using var runKey = RegistryHelper.OpenKey(entry.RegistryPath, writable: true, view);
            if (runKey is null)
            {
                return CleanResult.Failed(false, $"Could not open '{entry.RegistryPath}' for writing.");
            }

            runKey.DeleteValue(entry.Name, throwOnMissingValue: false);

            // Clean up any StartupApproved status value if present.
            using var approvedKey = RegistryHelper.OpenKey(GetStartupApprovedKeyPath(entry.Location), writable: true, view);
            approvedKey?.DeleteValue(entry.Name, throwOnMissingValue: false);

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"Removed startup entry '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to remove '{entry.Name}': {ex.Message}");
        }
    }

    internal static bool IsStartupApprovedEnabled(byte[]? data)
    {
        if (data is null || data.Length == 0) return true;
        return (data[0] & 0x01) == 0;
    }

    internal static byte[] BuildStartupApprovedBytes(bool enabled)
    {
        var bytes = new byte[12];
        bytes[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
        }
        return bytes;
    }

    internal static string GetStartupApprovedKeyPath(StartupLocation location) => location switch
    {
        StartupLocation.RegistryCurrentUserRun or StartupLocation.RegistryCurrentUserRunOnce => HkcuApprovedRun,
        StartupLocation.RegistryLocalMachineRun or StartupLocation.RegistryLocalMachineRunOnce => HklmApprovedRun,
        StartupLocation.RegistryLocalMachineRun32 => HklmApprovedRun32,
        StartupLocation.StartupFolderUser => HkcuApprovedStartupFolder,
        StartupLocation.StartupFolderCommon => HklmApprovedStartupFolder,
        _ => HkcuApprovedRun,
    };

    private static RegistryView GetRegistryView(StartupLocation location) => location switch
    {
        StartupLocation.RegistryLocalMachineRun or
        StartupLocation.RegistryLocalMachineRunOnce or
        StartupLocation.RegistryLocalMachineRun32 => RegistryView.Registry64,
        _ => RegistryView.Default,
    };

    private static string GetApprovedValueName(StartupEntry entry)
    {
        if (entry.Location is StartupLocation.StartupFolderUser or StartupLocation.StartupFolderCommon &&
            !string.IsNullOrWhiteSpace(entry.FilePath))
        {
            return Path.GetFileName(entry.FilePath);
        }
        return entry.Name;
    }

    private static RegistryKey? OpenOrCreateWritableKey(string fullPath, RegistryView view)
    {
        if (!RegistryHelper.TryParse(fullPath, out var hive, out var subKey)) return null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            return baseKey.CreateSubKey(subKey, writable: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private static void ReadRegistryRunKey(
        string runKeyPath,
        string approvedKeyPath,
        StartupLocation location,
        RegistryView view,
        List<StartupEntry> entries,
        CancellationToken ct)
    {
        using var runKey = RegistryHelper.OpenKey(runKeyPath, writable: false, view);
        if (runKey is null) return;

        using var approvedKey = RegistryHelper.OpenKey(approvedKeyPath, writable: false, view);

        foreach (var valueName in runKey.GetValueNames())
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(valueName)) continue;

            string? command = RegistryHelper.GetString(runKey, valueName);
            if (string.IsNullOrWhiteSpace(command)) continue;

            string? exePath = CommandLineHelper.ExtractExecutablePath(command);
            (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(exePath);
            string publisher = AuthenticodeHelper.GetPublisher(exePath, signer);
            bool enabled = IsStartupApprovedEnabled(approvedKey?.GetValue(valueName) as byte[]);

            entries.Add(new StartupEntry
            {
                Name = valueName,
                Command = command,
                Location = location,
                RegistryPath = runKeyPath,
                FilePath = exePath,
                Publisher = publisher,
                IsSigned = isSigned,
                Impact = EstimateImpact(exePath),
                Risk = ClassifyRisk(exePath, isSigned),
                IsEnabled = enabled,
            });
        }
    }

    private static void ReadStartupFolder(
        string folderPath,
        string approvedKeyPath,
        StartupLocation location,
        List<StartupEntry> entries,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;

        using var approvedKey = RegistryHelper.OpenKey(approvedKeyPath, writable: false);

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(folderPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

            string command = file;
            string? targetPath = file;

            if (string.Equals(Path.GetExtension(file), ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var (resolvedTarget, args) = ResolveShortcut(file);
                if (!string.IsNullOrWhiteSpace(resolvedTarget))
                {
                    targetPath = resolvedTarget;
                    command = string.IsNullOrWhiteSpace(args) ? resolvedTarget : $"\"{resolvedTarget}\" {args}";
                }
            }

            (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(targetPath);
            string publisher = AuthenticodeHelper.GetPublisher(targetPath, signer);
            bool enabled = IsStartupApprovedEnabled(approvedKey?.GetValue(name) as byte[]);

            entries.Add(new StartupEntry
            {
                Name = Path.GetFileNameWithoutExtension(name),
                Command = command,
                Location = location,
                FilePath = file,
                Publisher = publisher,
                IsSigned = isSigned,
                Impact = EstimateImpact(targetPath),
                Risk = ClassifyRisk(targetPath, isSigned),
                IsEnabled = enabled,
            });
        }
    }

    private static void ReadScheduledStartupTasks(List<StartupEntry> entries, CancellationToken ct)
    {
        try
        {
            using var ts = new TaskService();
            foreach (var task in ts.AllTasks)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (task.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                    var definition = task.Definition;
                    if (definition is null) continue;

                    bool hasStartupTrigger = definition.Triggers.Any(t =>
                        t.TriggerType is TaskTriggerType.Logon or TaskTriggerType.Boot);
                    if (!hasStartupTrigger) continue;

                    var exec = definition.Actions.OfType<ExecAction>().FirstOrDefault();
                    string rawCmd = exec is null
                        ? string.Empty
                        : string.IsNullOrWhiteSpace(exec.Arguments) ? exec.Path : $"{exec.Path} {exec.Arguments}";
                    string? exePath = CommandLineHelper.ExtractExecutablePath(exec?.Path ?? rawCmd);
                    (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(exePath);
                    string publisher = AuthenticodeHelper.GetPublisher(exePath, signer);
                    if (string.IsNullOrWhiteSpace(publisher))
                    {
                        publisher = definition.RegistrationInfo?.Author ?? string.Empty;
                    }

                    entries.Add(new StartupEntry
                    {
                        Name = task.Path,
                        Command = rawCmd,
                        Location = StartupLocation.ScheduledTask,
                        FilePath = exePath,
                        Publisher = publisher,
                        IsSigned = isSigned,
                        Impact = EstimateImpact(exePath),
                        Risk = ClassifyRisk(exePath, isSigned),
                        IsEnabled = task.Enabled,
                    });
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException or InvalidOperationException)
                {
                    // Skip individual inaccessible or corrupted task
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            // Task Scheduler service unavailable or access denied
        }
    }

    private async System.Threading.Tasks.Task<CleanResult> SetScheduledTaskEnabledAsync(
        StartupEntry entry,
        bool enabled,
        bool dryRun,
        CancellationToken ct)
    {
        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would {(enabled ? "enable" : "disable")} scheduled startup task '{entry.Name}'.");
            return sim;
        }

        try
        {
            using var ts = new TaskService();
            using var task = ts.GetTask(entry.Name);
            if (task is null || task.Definition?.Settings is null)
            {
                return CleanResult.Failed(false, $"Scheduled task '{entry.Name}' was not found or cannot be modified.");
            }

            await ExportTaskBackupAsync(task.Xml, entry.Name, ct).ConfigureAwait(false);
            task.Definition.Settings.Enabled = enabled;
            task.RegisterChanges();

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"{(enabled ? "Enabled" : "Disabled")} scheduled task '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to update task '{entry.Name}': {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task<CleanResult> DeleteScheduledTaskAsync(
        StartupEntry entry,
        bool dryRun,
        CancellationToken ct)
    {
        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would delete scheduled startup task '{entry.Name}'.");
            return sim;
        }

        try
        {
            using var ts = new TaskService();
            using var task = ts.GetTask(entry.Name);
            if (task is null)
            {
                var skipped = CleanResult.Empty(false);
                skipped.ItemsSkipped = 1;
                return skipped;
            }

            await ExportTaskBackupAsync(task.Xml, entry.Name, ct).ConfigureAwait(false);
            task.Folder.DeleteTask(task.Name, exceptionOnNotExists: false);

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"Deleted scheduled task '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to delete task '{entry.Name}': {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task ExportTaskBackupAsync(string xml, string taskName, CancellationToken ct)
    {
        Directory.CreateDirectory(_safetyGuard.BackupDirectory);
        string safeName = string.Join("_", taskName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        string file = Path.Combine(_safetyGuard.BackupDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}_task_{safeName}.xml");
        await File.WriteAllTextAsync(file, xml, ct).ConfigureAwait(false);
    }

    private static (string? TargetPath, string? Arguments) ResolveShortcut(string lnkPath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return (null, null);

            shell = Activator.CreateInstance(shellType);
            if (shell is null) return (null, null);

            shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            if (shortcut is null) return (null, null);

            var scType = shortcut.GetType();
            string? target = scType.InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
            string? args = scType.InvokeMember("Arguments", BindingFlags.GetProperty, null, shortcut, null) as string;
            return (string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target), args);
        }
        catch (Exception)
        {
            return (null, null);
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
            {
                Marshal.ReleaseComObject(shortcut);
            }

            if (shell is not null && Marshal.IsComObject(shell))
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }

    private static StartupImpact EstimateImpact(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return StartupImpact.Unknown;
        try
        {
            long len = new FileInfo(exePath).Length;
            return len switch
            {
                >= 25L * 1024 * 1024 => StartupImpact.High,
                >= 5L * 1024 * 1024 => StartupImpact.Medium,
                _ => StartupImpact.Low,
            };
        }
        catch (IOException)
        {
            return StartupImpact.Unknown;
        }
    }

    private static RiskLevel ClassifyRisk(string? exePath, bool isSigned)
    {
        if (!string.IsNullOrWhiteSpace(exePath) && MalwareScannerService.IsSuspiciousLocation(exePath) && !isSigned)
        {
            return RiskLevel.Critical;
        }
        return isSigned ? RiskLevel.Safe : RiskLevel.Caution;
    }
}
