using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Right-click menu entries (shell verbs and shellex handlers).</summary>
public interface IContextMenuService
{
    Task<IReadOnlyList<ContextMenuEntry>> GetEntriesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Disables via the <c>LegacyDisable</c> value (verbs) or the Shell Extensions\Blocked list (handlers).
    /// Backs up the key first. Respects Dry-Run.
    /// </summary>
    Task<CleanResult> SetEnabledAsync(ContextMenuEntry entry, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Deletes the key after a .reg backup. Respects Dry-Run.</summary>
    Task<CleanResult> RemoveAsync(ContextMenuEntry entry, CancellationToken cancellationToken = default);
}
