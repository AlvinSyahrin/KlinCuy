using System.Runtime.InteropServices;
using System.ServiceProcess;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Infrastructure;
using CleanMyWindows.Platform.Security;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
using CoreServiceStartMode = CleanMyWindows.Core.Models.ServiceStartMode;

namespace CleanMyWindows.Platform.TasksServices;

/// <summary>
/// Enumerates and safely manages Scheduled Tasks and Windows Services with RiskLevel classification,
/// core Microsoft service protection, and XML/.reg backups via ISafetyGuard.
/// </summary>
public sealed class TasksAndServicesService : ITasksAndServicesService
{
    private static readonly HashSet<string> CoreProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "Appinfo", "AppXSvc", "AudioEndpointBuilder", "AudioSrv", "BFE", "BITS",
        "BrokerInfrastructure", "ClipSVC", "CoreMessagingRegistrar", "CryptSvc",
        "DcomLaunch", "Dhcp", "Dnscache", "DoSvc", "EventLog", "FontCache",
        "gpsvc", "KeyIso", "LanmanServer", "LanmanWorkstation", "LSM", "mpssvc",
        "Netlogon", "netprofm", "NlaSvc", "nsi", "PlugPlay", "Power", "ProfSvc",
        "RpcEptMapper", "RpcSs", "SamSs", "Schedule", "SecurityHealthService",
        "SENS", "Sense", "ShellHWDetection", "sppsvc", "StateRepository",
        "SystemEventsBroker", "TermService", "Themes", "TrustedInstaller",
        "UserManager", "UsoSvc", "VaultSvc", "W32Time", "Wcmsvc", "WdNisSvc",
        "WinDefend", "WinHttpAutoProxySvc", "Winmgmt", "WlanSvc", "wuauserv",
    };

    private static readonly string[] CoreTaskPrefixes =
    {
        @"\Microsoft\Windows\Defender\",
        @"\Microsoft\Windows\Windows Defender\",
        @"\Microsoft\Windows\WindowsUpdate\",
        @"\Microsoft\Windows\UpdateOrchestrator\",
        @"\Microsoft\Windows\TaskScheduler\",
        @"\Microsoft\Windows\Plug and Play\",
        @"\Microsoft\Windows\Time Synchronization\",
        @"\Microsoft\Windows\Registry\",
        @"\Microsoft\Windows\MemoryDiagnostic\",
        @"\Microsoft\Windows\SystemRestore\",
    };

    private readonly ISafetyGuard _safetyGuard;

    public TasksAndServicesService(ISafetyGuard safetyGuard)
    {
        _safetyGuard = safetyGuard ?? throw new ArgumentNullException(nameof(safetyGuard));
    }

    public System.Threading.Tasks.Task<IReadOnlyList<TaskOrServiceEntry>> GetScheduledTasksAsync(
        bool includeMicrosoft = false,
        CancellationToken cancellationToken = default)
    {
        return System.Threading.Tasks.Task.Run<IReadOnlyList<TaskOrServiceEntry>>(() =>
        {
            var list = new List<TaskOrServiceEntry>();
            try
            {
                using var ts = new TaskService();
                foreach (var task in ts.AllTasks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var definition = task.Definition;
                        if (definition is null) continue;

                        string path = task.Path;
                        string author = definition.RegistrationInfo?.Author ?? string.Empty;
                        bool isMicrosoft = path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                                           author.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

                        if (!includeMicrosoft && isMicrosoft) continue;

                        var exec = definition.Actions.OfType<ExecAction>().FirstOrDefault();
                        string? imagePath = exec is null
                            ? null
                            : string.IsNullOrWhiteSpace(exec.Arguments) ? exec.Path : $"{exec.Path} {exec.Arguments}";
                        string? exeFile = CommandLineHelper.ExtractExecutablePath(exec?.Path ?? imagePath);
                        (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(exeFile);

                        string publisher = !string.IsNullOrWhiteSpace(author)
                            ? author
                            : AuthenticodeHelper.GetPublisher(exeFile, signer);

                        DateTimeOffset? lastRun = task.LastRunTime > new DateTime(1990, 1, 1)
                            ? new DateTimeOffset(task.LastRunTime)
                            : null;
                        DateTimeOffset? nextRun = task.NextRunTime > new DateTime(1990, 1, 1)
                            ? new DateTimeOffset(task.NextRunTime)
                            : null;

                        list.Add(new TaskOrServiceEntry
                        {
                            Kind = TaskOrServiceKind.ScheduledTask,
                            Name = path,
                            DisplayName = task.Name,
                            Description = definition.RegistrationInfo?.Description ?? string.Empty,
                            ImagePath = imagePath,
                            Publisher = publisher,
                            IsMicrosoft = isMicrosoft,
                            Status = task.State.ToString(),
                            StartMode = CoreServiceStartMode.Unknown,
                            LastRun = lastRun,
                            NextRun = nextRun,
                            Risk = ClassifyTaskRisk(path, isMicrosoft, isSigned, exeFile),
                            IsEnabled = task.Enabled,
                        });
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException or InvalidOperationException)
                    {
                        // Skip inaccessible or corrupted individual task
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
            {
                // Task Scheduler unavailable or access denied
            }

            return list;
        }, cancellationToken);
    }

    public System.Threading.Tasks.Task<IReadOnlyList<TaskOrServiceEntry>> GetServicesAsync(
        bool includeMicrosoft = false,
        CancellationToken cancellationToken = default)
    {
        return System.Threading.Tasks.Task.Run<IReadOnlyList<TaskOrServiceEntry>>(() =>
        {
            var list = new List<TaskOrServiceEntry>();
            ServiceController[] services;
            try
            {
                services = ServiceController.GetServices();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return list;
            }

            try
            {
                foreach (var svc in services)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string serviceName;
                    string displayName;
                    try
                    {
                        serviceName = svc.ServiceName;
                        displayName = svc.DisplayName;
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                    {
                        continue;
                    }

                    string status;
                    try
                    {
                        status = svc.Status.ToString();
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                    {
                        status = "Unknown";
                    }

                    string regPath = $@"HKLM\SYSTEM\CurrentControlSet\Services\{serviceName}";
                    using var regKey = RegistryHelper.OpenKey(regPath, writable: false, RegistryView.Registry64);
                    string? rawImagePath = regKey is not null ? RegistryHelper.GetString(regKey, "ImagePath") : null;
                    string description = (regKey is not null ? RegistryHelper.GetString(regKey, "Description") : null) ?? string.Empty;
                    var startMode = ReadServiceStartMode(regKey);

                    string? exeFile = CommandLineHelper.ExtractExecutablePath(rawImagePath);
                    (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(exeFile);
                    string publisher = AuthenticodeHelper.GetPublisher(exeFile, signer);

                    bool isMicrosoft = IsMicrosoftService(serviceName, exeFile, publisher);
                    if (!includeMicrosoft && isMicrosoft) continue;

                    list.Add(new TaskOrServiceEntry
                    {
                        Kind = TaskOrServiceKind.Service,
                        Name = serviceName,
                        DisplayName = displayName,
                        Description = description,
                        ImagePath = rawImagePath,
                        Publisher = publisher,
                        IsMicrosoft = isMicrosoft,
                        Status = status,
                        StartMode = startMode,
                        Risk = ClassifyServiceRisk(serviceName, isMicrosoft, startMode, isSigned, exeFile),
                        IsEnabled = startMode != CoreServiceStartMode.Disabled,
                    });
                }
            }
            finally
            {
                foreach (var svc in services)
                {
                    svc.Dispose();
                }
            }

            return list;
        }, cancellationToken);
    }

    public System.Threading.Tasks.Task<CleanResult> SetEnabledAsync(
        TaskOrServiceEntry entry,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Kind == TaskOrServiceKind.Service)
        {
            return SetServiceStartModeAsync(
                entry,
                enabled ? CoreServiceStartMode.Manual : CoreServiceStartMode.Disabled,
                force: false,
                cancellationToken);
        }

        return SetScheduledTaskEnabledAsync(entry, enabled, cancellationToken);
    }

    public async System.Threading.Tasks.Task<CleanResult> SetServiceStartModeAsync(
        TaskOrServiceEntry service,
        CoreServiceStartMode mode,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        bool dryRun = _safetyGuard.IsDryRun;

        if ((service.Risk == RiskLevel.Critical || IsProtectedCoreService(service.Name)) && !force)
        {
            return CleanResult.Failed(
                dryRun,
                $"Refused to change start mode of critical service '{service.Name}' without force=true.");
        }

        string? scStartValue = MapScStartMode(mode);
        if (scStartValue is null)
        {
            return CleanResult.Failed(dryRun, $"Unsupported service start mode: {mode}.");
        }

        string serviceKeyPath = $@"HKLM\SYSTEM\CurrentControlSet\Services\{service.Name}";
        if (RegistryHelper.KeyExists(serviceKeyPath, RegistryView.Registry64))
        {
            var backup = await _safetyGuard.BackupRegistryKeyAsync(
                serviceKeyPath,
                $"Backup service '{service.Name}' before changing start mode to {mode}",
                cancellationToken).ConfigureAwait(false);

            if (backup is null && !dryRun)
            {
                return CleanResult.Failed(dryRun, $"Failed to back up registry key '{serviceKeyPath}'.");
            }
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would configure service '{service.Name}' start mode to {mode}.");
            return sim;
        }

        var run = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("sc.exe"),
            new[] { "config", service.Name, "start=", scStartValue },
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        if (!run.Succeeded)
        {
            string msg = string.IsNullOrWhiteSpace(run.StandardError) ? run.StandardOutput : run.StandardError;
            return CleanResult.Failed(false, $"sc.exe failed for '{service.Name}': {msg.Trim()}");
        }

        var result = CleanResult.Empty(false);
        result.ItemsProcessed = 1;
        result.Messages.Add($"Configured service '{service.Name}' start mode to {mode}.");
        return result;
    }

    public async System.Threading.Tasks.Task<CleanResult> DeleteTaskAsync(
        TaskOrServiceEntry task,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        bool dryRun = _safetyGuard.IsDryRun;

        if (task.Kind != TaskOrServiceKind.ScheduledTask)
        {
            return CleanResult.Failed(dryRun, $"'{task.Name}' is not a scheduled task.");
        }

        if (task.IsMicrosoft || task.Name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
        {
            return CleanResult.Failed(dryRun, $"Refused to delete protected Microsoft task '{task.Name}'.");
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would export XML backup and delete scheduled task '{task.Name}'.");
            return sim;
        }

        try
        {
            using var ts = new TaskService();
            using var found = ts.GetTask(task.Name);
            if (found is null)
            {
                var skipped = CleanResult.Empty(false);
                skipped.ItemsSkipped = 1;
                skipped.Messages.Add($"Task not found: {task.Name}");
                return skipped;
            }

            await ExportTaskXmlBackupAsync(found.Xml, task.Name, cancellationToken).ConfigureAwait(false);
            found.Folder.DeleteTask(found.Name, exceptionOnNotExists: false);

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"Deleted scheduled task '{task.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to delete scheduled task '{task.Name}': {ex.Message}");
        }
    }

    internal static bool IsProtectedCoreService(string serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) && CoreProtectedServices.Contains(serviceName);

    internal static RiskLevel ClassifyServiceRisk(
        string serviceName,
        bool isMicrosoft,
        CoreServiceStartMode startMode,
        bool isSigned,
        string? exeFile)
    {
        if (IsProtectedCoreService(serviceName) || startMode is CoreServiceStartMode.Boot or CoreServiceStartMode.System)
        {
            return RiskLevel.Critical;
        }

        if (!string.IsNullOrWhiteSpace(exeFile) && MalwareScannerService.IsSuspiciousLocation(exeFile) && !isSigned)
        {
            return RiskLevel.Caution;
        }

        if (isMicrosoft)
        {
            return RiskLevel.Caution;
        }

        return isSigned ? RiskLevel.Safe : RiskLevel.Caution;
    }

    internal static RiskLevel ClassifyTaskRisk(
        string taskPath,
        bool isMicrosoft,
        bool isSigned,
        string? exeFile)
    {
        if (CoreTaskPrefixes.Any(p => taskPath.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return RiskLevel.Critical;
        }

        if (isMicrosoft)
        {
            return RiskLevel.Caution;
        }

        if (!string.IsNullOrWhiteSpace(exeFile) && MalwareScannerService.IsSuspiciousLocation(exeFile) && !isSigned)
        {
            return RiskLevel.Caution;
        }

        return isSigned ? RiskLevel.Safe : RiskLevel.Caution;
    }

    private async System.Threading.Tasks.Task<CleanResult> SetScheduledTaskEnabledAsync(
        TaskOrServiceEntry entry,
        bool enabled,
        CancellationToken ct)
    {
        bool dryRun = _safetyGuard.IsDryRun;
        if (entry.Risk == RiskLevel.Critical && !enabled)
        {
            return CleanResult.Failed(dryRun, $"Refused to disable critical scheduled task '{entry.Name}'.");
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would {(enabled ? "enable" : "disable")} scheduled task '{entry.Name}'.");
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

            await ExportTaskXmlBackupAsync(task.Xml, entry.Name, ct).ConfigureAwait(false);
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

    private async System.Threading.Tasks.Task ExportTaskXmlBackupAsync(string xml, string taskName, CancellationToken ct)
    {
        Directory.CreateDirectory(_safetyGuard.BackupDirectory);
        string safeName = string.Join("_", taskName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        string file = Path.Combine(_safetyGuard.BackupDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}_task_{safeName}.xml");
        await File.WriteAllTextAsync(file, xml, ct).ConfigureAwait(false);
    }

    private static CoreServiceStartMode ReadServiceStartMode(RegistryKey? serviceKey)
    {
        if (serviceKey is null) return CoreServiceStartMode.Unknown;
        try
        {
            int start = serviceKey.GetValue("Start") is int s ? s : -1;
            int delayed = serviceKey.GetValue("DelayedAutostart") is int d ? d : 0;
            return start switch
            {
                0 => CoreServiceStartMode.Boot,
                1 => CoreServiceStartMode.System,
                2 => delayed == 1 ? CoreServiceStartMode.AutomaticDelayed : CoreServiceStartMode.Automatic,
                3 => CoreServiceStartMode.Manual,
                4 => CoreServiceStartMode.Disabled,
                _ => CoreServiceStartMode.Unknown,
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return CoreServiceStartMode.Unknown;
        }
    }

    private static bool IsMicrosoftService(string serviceName, string? exeFile, string publisher)
    {
        if (IsProtectedCoreService(serviceName)) return true;
        if (publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return true;

        if (!string.IsNullOrWhiteSpace(exeFile))
        {
            string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string sysWow = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            try
            {
                string fileName = Path.GetFileName(exeFile);
                if (string.Equals(fileName, "svchost.exe", StringComparison.OrdinalIgnoreCase)) return true;

                string full = Path.GetFullPath(exeFile);
                if ((!string.IsNullOrEmpty(sys32) && full.StartsWith(sys32 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(sysWow) && full.StartsWith(sysWow + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    return string.IsNullOrEmpty(publisher) || publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        return false;
    }

    private static string? MapScStartMode(CoreServiceStartMode mode) => mode switch
    {
        CoreServiceStartMode.Automatic => "auto",
        CoreServiceStartMode.AutomaticDelayed => "delayed-auto",
        CoreServiceStartMode.Manual => "demand",
        CoreServiceStartMode.Disabled => "disabled",
        CoreServiceStartMode.Boot => "boot",
        CoreServiceStartMode.System => "system",
        _ => null,
    };
}
