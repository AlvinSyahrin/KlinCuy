using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CleanMyWindows.Core.Models;

/// <summary>Risk of acting on an item. UI always shows it as icon + text, never color alone (see DESIGN.md).</summary>
public enum RiskLevel
{
    Safe = 0,
    Caution = 1,
    Critical = 2,
}

/// <summary>Progress report for long-running scans and cleans.</summary>
/// <param name="Percent">0 to 100, or null when indeterminate.</param>
/// <param name="Message">Short status line, e.g. the folder being scanned.</param>
/// <param name="ItemsFound">Running count of items found so far.</param>
public sealed record ScanProgress(double? Percent, string Message, int ItemsFound = 0);

/// <summary>How a file should be removed. Both modes respect Dry-Run and protected paths.</summary>
public enum DeleteMode
{
    /// <summary>Send to the Recycle Bin (default, undoable).</summary>
    RecycleBin = 0,

    /// <summary>Delete permanently. Only for Safe, regenerable data such as temp files and caches.</summary>
    Permanent = 1,
}

/// <summary>A generic selectable result row (junk file, large file, leftover, malware hit, ...).</summary>
public partial class ScanItem : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Group heading, e.g. "Windows Temp", "Chrome cache", "Trojan".</summary>
    public string Category { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary>File system path, or registry path like <c>HKCU\Software\Vendor</c>.</summary>
    public string Path { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;

    public long SizeBytes { get; init; }

    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    public bool IsDirectory { get; init; }

    public bool IsRegistry { get; init; }

    public DateTimeOffset? LastModified { get; init; }

    /// <summary>Module specific payload (e.g. Defender threat id). Not shown in UI.</summary>
    public object? Tag { get; init; }

    /// <summary>Selection state. Modules should pre-select Safe items only; Critical items never.</summary>
    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>Outcome of a clean / remove / disable operation.</summary>
public sealed class CleanResult
{
    public bool WasDryRun { get; init; }

    public int ItemsProcessed { get; set; }

    public int ItemsFailed { get; set; }

    public int ItemsSkipped { get; set; }

    /// <summary>Bytes freed, or that would be freed in Dry-Run.</summary>
    public long BytesFreed { get; set; }

    public List<string> Errors { get; } = new();

    public List<string> Messages { get; } = new();

    public bool Success => ItemsFailed == 0 && Errors.Count == 0;

    public static CleanResult Empty(bool dryRun) => new() { WasDryRun = dryRun };

    public static CleanResult Failed(bool dryRun, string error)
    {
        var r = new CleanResult { WasDryRun = dryRun, ItemsFailed = 1 };
        r.Errors.Add(error);
        return r;
    }

    /// <summary>Adds the counters and messages of <paramref name="other"/> into this result.</summary>
    public CleanResult Merge(CleanResult other)
    {
        ItemsProcessed += other.ItemsProcessed;
        ItemsFailed += other.ItemsFailed;
        ItemsSkipped += other.ItemsSkipped;
        BytesFreed += other.BytesFreed;
        Errors.AddRange(other.Errors);
        Messages.AddRange(other.Messages);
        return this;
    }
}

public enum AppSource
{
    Win32 = 0,
    Store = 1,
}

/// <summary>An installed application.</summary>
public partial class AppEntry : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public AppSource Source { get; init; }
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }

    /// <summary>Full uninstall key, e.g. <c>HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{GUID}</c>.</summary>
    public string? RegistryKeyPath { get; init; }

    /// <summary>Store apps only.</summary>
    public string? PackageFullName { get; init; }

    public long EstimatedSizeBytes { get; init; }
    public DateTimeOffset? InstallDate { get; init; }
    public string? IconPath { get; init; }
    public bool IsSystemComponent { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Caution;

    [ObservableProperty]
    private bool _isSelected;
}

public enum StartupLocation
{
    RegistryCurrentUserRun = 0,
    RegistryCurrentUserRunOnce = 1,
    RegistryLocalMachineRun = 2,
    RegistryLocalMachineRunOnce = 3,
    RegistryLocalMachineRun32 = 4,
    StartupFolderUser = 5,
    StartupFolderCommon = 6,
    ScheduledTask = 7,
}

public enum StartupImpact
{
    Unknown = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

/// <summary>A program that runs at sign-in.</summary>
public partial class StartupEntry : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public StartupLocation Location { get; init; }

    /// <summary>Registry key path (for Run keys) holding the value <see cref="Name"/>.</summary>
    public string? RegistryPath { get; init; }

    /// <summary>Resolved executable or .lnk path.</summary>
    public string? FilePath { get; init; }

    public string Publisher { get; init; } = string.Empty;
    public bool IsSigned { get; init; }
    public StartupImpact Impact { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private bool _isSelected;
}

public enum TaskOrServiceKind
{
    ScheduledTask = 0,
    Service = 1,
}

public enum ServiceStartMode
{
    Unknown = 0,
    Automatic = 1,
    AutomaticDelayed = 2,
    Manual = 3,
    Disabled = 4,
    Boot = 5,
    System = 6,
}

/// <summary>A scheduled task or a Windows service.</summary>
public partial class TaskOrServiceEntry : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public TaskOrServiceKind Kind { get; init; }

    /// <summary>Service name or full task path (e.g. <c>\Microsoft\Windows\Defrag\ScheduledDefrag</c>).</summary>
    public string Name { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    /// <summary>Executable / action command line.</summary>
    public string? ImagePath { get; init; }

    public string Publisher { get; init; } = string.Empty;
    public bool IsMicrosoft { get; init; }

    /// <summary>Running / Stopped / Ready / Disabled etc, as shown to the user.</summary>
    public string Status { get; init; } = string.Empty;

    public ServiceStartMode StartMode { get; init; }
    public DateTimeOffset? LastRun { get; init; }
    public DateTimeOffset? NextRun { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Caution;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private bool _isSelected;
}

public enum ContextMenuScope
{
    AllFiles = 0,
    Directory = 1,
    DirectoryBackground = 2,
    Desktop = 3,
    Drive = 4,
    FileType = 5,
}

/// <summary>A right-click (shell) menu entry.</summary>
public partial class ContextMenuEntry : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = string.Empty;
    public string? Command { get; init; }
    public ContextMenuScope Scope { get; init; }

    /// <summary>Full key path, e.g. <c>HKCR\*\shell\Open with Code</c>.</summary>
    public string RegistryPath { get; init; } = string.Empty;

    /// <summary>True for shellex ContextMenuHandlers (COM CLSID), false for static shell verbs.</summary>
    public bool IsShellExtension { get; init; }

    public string? Clsid { get; init; }
    public string? DllPath { get; init; }
    public string Publisher { get; init; } = string.Empty;
    public RiskLevel Risk { get; init; } = RiskLevel.Caution;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private bool _isSelected;
}

public enum PersistenceMechanism
{
    RunKey = 0,
    RunOnceKey = 1,
    StartupFolder = 2,
    ScheduledTask = 3,
    Service = 4,
    WinlogonShell = 5,
    WinlogonUserinit = 6,
    ImageFileExecutionOptions = 7,
    AppInitDlls = 8,
    WmiEventSubscription = 9,
    ShellExtension = 10,
    BrowserExtension = 11,
    ActiveSetup = 12,
    Other = 99,
}

/// <summary>An autorun / persistence location that may be abused by malware.</summary>
public partial class PersistenceEntry : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public PersistenceMechanism Mechanism { get; init; }
    public string Name { get; init; } = string.Empty;

    /// <summary>Where it lives: registry path, task path, WMI namespace, or folder.</summary>
    public string Location { get; init; } = string.Empty;

    /// <summary>Raw value / command.</summary>
    public string Value { get; init; } = string.Empty;

    public string? FilePath { get; init; }
    public bool FileExists { get; init; }
    public bool IsSigned { get; init; }
    public string? Signer { get; init; }

    /// <summary>Why it was flagged, in plain language.</summary>
    public string Reason { get; init; } = string.Empty;

    public RiskLevel Risk { get; init; } = RiskLevel.Caution;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>A set of files with identical content.</summary>
public sealed class DuplicateGroup
{
    public string Hash { get; init; } = string.Empty;

    /// <summary>Size of one copy.</summary>
    public long SizeBytes { get; init; }

    /// <summary>All copies. Modules should leave the first (oldest) copy unselected.</summary>
    public List<ScanItem> Files { get; init; } = new();

    public long WastedBytes => Files.Count > 1 ? SizeBytes * (Files.Count - 1) : 0;
}

/// <summary>Node in the storage analyzer tree.</summary>
public sealed class StorageNode
{
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public long DirectoryCount { get; set; }
    public DateTimeOffset? LastModified { get; init; }

    /// <summary>True when part of the subtree could not be read (access denied).</summary>
    public bool IsPartial { get; set; }

    public StorageNode? Parent { get; set; }
    public List<StorageNode> Children { get; } = new();

    /// <summary>Share of the parent's size, 0 to 1.</summary>
    public double FractionOfParent => Parent is { SizeBytes: > 0 } p ? (double)SizeBytes / p.SizeBytes : 1d;
}

public enum GmailCategoryType
{
    Promotions = 0,
    Social = 1,
    Updates = 2,
    Forums = 3,
    Spam = 4,
    LargeAttachments = 5,
}

/// <summary>Per-category summary for the Gmail cleaner.</summary>
public partial class GmailCategorySummary : ObservableObject
{
    public GmailCategoryType Category { get; init; }

    /// <summary>Gmail search query used, e.g. <c>category:promotions older_than:30d</c>.</summary>
    public string Query { get; init; } = string.Empty;

    public int MessageCount { get; init; }

    /// <summary>True when <see cref="MessageCount"/> hit the API cap and is a lower bound.</summary>
    public bool IsEstimate { get; init; }

    public long EstimatedSizeBytes { get; init; }
    public IReadOnlyList<string> TopSenders { get; init; } = Array.Empty<string>();
    public RiskLevel Risk { get; init; } = RiskLevel.Safe;

    [ObservableProperty]
    private bool _isSelected;
}

public enum BackupKind
{
    Registry = 0,
    File = 1,
}

/// <summary>A backup created before a change (registry .reg export).</summary>
public sealed class BackupRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public BackupKind Kind { get; init; } = BackupKind.Registry;

    /// <summary>What was backed up, e.g. <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>.</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>Full path of the backup file (.reg).</summary>
    public string BackupFilePath { get; init; } = string.Empty;

    public string Description { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>True when created in Dry-Run (nothing written to disk).</summary>
    public bool IsSimulated { get; init; }
}

/// <summary>A file moved into quarantine.</summary>
public sealed class QuarantineRecord
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string OriginalPath { get; init; } = string.Empty;
    public string QuarantinePath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public DateTimeOffset QuarantinedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>True when created in Dry-Run (file was not moved).</summary>
    public bool IsSimulated { get; init; }
}

/// <summary>A running process with CPU, memory, disk I/O, responsiveness, and EcoQoS status.</summary>
public partial class ProcessResourceEntry : ObservableObject
{
    public int Pid { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? ExecutablePath { get; init; }
    public string Publisher { get; init; } = string.Empty;
    public double CpuPercent { get; init; }
    public double MemoryMb { get; init; }
    public long DiskBytesPerSec { get; init; }
    public bool IsNotResponding { get; init; }
    public bool IsEfficiencyMode { get; init; }
    public bool IsProtectedSystem { get; init; }
    public RiskLevel Risk { get; init; } = RiskLevel.Caution;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>Point-in-time summary of CPU, memory, system drive space, power plan, and hung windows.</summary>
public sealed class SystemHealthSnapshot
{
    public double TotalCpuPercent { get; init; }
    public double UsedRamGb { get; init; }
    public double TotalRamGb { get; init; }
    public double SystemDriveFreeGb { get; init; }
    public double SystemDriveTotalGb { get; init; }
    public double SystemDriveFreePercent { get; init; }
    public bool IsLowDiskSpaceWarning { get; init; }
    public string ActivePowerPlan { get; init; } = string.Empty;
    public int HungProcessCount { get; init; }
}

/// <summary>Helper for observable result lists bound to the UI.</summary>
public static class CollectionExtensions
{
    public static ObservableCollection<T> ToObservable<T>(this IEnumerable<T> source) => new(source);
}
