using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Startup programs: Run keys, startup folders, and logon scheduled tasks.</summary>
public interface IAutostartService
{
    Task<IReadOnlyList<StartupEntry>> GetEntriesAsync(CancellationToken cancellationToken = default);

    /// <summary>Enables or disables an entry the same way Task Manager does (StartupApproved). Backs up the key first. Respects Dry-Run.</summary>
    Task<CleanResult> SetEnabledAsync(StartupEntry entry, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Removes the entry (registry value after backup, or .lnk to Recycle Bin). Respects Dry-Run.</summary>
    Task<CleanResult> RemoveAsync(StartupEntry entry, CancellationToken cancellationToken = default);
}
