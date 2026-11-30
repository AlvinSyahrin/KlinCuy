using System.ComponentModel;
using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Safety;

/// <summary>
/// The one gate every destructive operation must pass through.
/// Rules for module authors:
/// 1. Never call File.Delete / Directory.Delete directly. Use <see cref="DeleteFileSafelyAsync"/>.
/// 2. Before changing a registry key, call <see cref="BackupRegistryKeyAsync"/>.
/// 3. For any other mutation (service start mode, task enable, uninstall, Gmail trash) check
///    <see cref="IsDryRun"/> first and return a simulated <see cref="CleanResult"/> when it is true.
/// </summary>
public interface ISafetyGuard : INotifyPropertyChanged
{
    /// <summary>Global Dry-Run switch. When true nothing on disk, registry, services, or Gmail is changed.</summary>
    bool IsDryRun { get; set; }

    /// <summary>Raised when <see cref="IsDryRun"/> changes. Argument is the new value.</summary>
    event EventHandler<bool>? DryRunChanged;

    string QuarantineDirectory { get; }

    string BackupDirectory { get; }

    /// <summary>True for paths that must never be deleted (drive roots, Windows, System32, Program Files roots, user profile roots, ...).</summary>
    bool IsProtectedPath(string path);

    /// <summary>Deletes a file or directory. Default is Recycle Bin. In Dry-Run only measures the size.</summary>
    Task<CleanResult> DeleteFileSafelyAsync(string path, DeleteMode mode = DeleteMode.RecycleBin, CancellationToken cancellationToken = default);

    /// <summary>Batch version of <see cref="DeleteFileSafelyAsync"/>. Continues past individual failures.</summary>
    Task<CleanResult> DeleteFilesSafelyAsync(IEnumerable<string> paths, DeleteMode mode = DeleteMode.RecycleBin, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Moves a file into quarantine with JSON metadata. Returns a simulated record in Dry-Run, null on failure.</summary>
    Task<QuarantineRecord?> QuarantineFileAsync(string path, string reason, CancellationToken cancellationToken = default);

    /// <summary>Moves a quarantined file back to its original path. Fails if a file already exists there.</summary>
    Task<bool> RestoreQuarantinedFileAsync(QuarantineRecord record, CancellationToken cancellationToken = default);

    /// <summary>Permanently deletes a quarantined file and its metadata.</summary>
    Task<bool> DeleteQuarantinedFileAsync(QuarantineRecord record, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QuarantineRecord>> GetQuarantineRecordsAsync(CancellationToken cancellationToken = default);

    /// <summary>Exports a registry key (e.g. <c>HKCU\Software\X</c>) with reg.exe. Returns a simulated record in Dry-Run, null on failure.</summary>
    Task<BackupRecord?> BackupRegistryKeyAsync(string keyPath, string description, CancellationToken cancellationToken = default);

    /// <summary>Imports a .reg backup with reg.exe.</summary>
    Task<bool> RestoreRegistryBackupAsync(BackupRecord record, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BackupRecord>> GetBackupRecordsAsync(CancellationToken cancellationToken = default);

    /// <summary>Best-effort System Restore point via WMI (needs admin; Windows may throttle to one per 24h). True in Dry-Run.</summary>
    Task<bool> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default);
}
