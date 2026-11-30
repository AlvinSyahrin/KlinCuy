using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>Scheduled tasks and Windows services with risk labels.</summary>
public interface ITasksAndServicesService
{
    /// <param name="includeMicrosoft">When false, tasks under \Microsoft\ are omitted.</param>
    Task<IReadOnlyList<TaskOrServiceEntry>> GetScheduledTasksAsync(bool includeMicrosoft = false, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TaskOrServiceEntry>> GetServicesAsync(bool includeMicrosoft = false, CancellationToken cancellationToken = default);

    /// <summary>Enables/disables a task, or sets a service to Manual/Disabled. Backs up service config first. Respects Dry-Run.</summary>
    Task<CleanResult> SetEnabledAsync(TaskOrServiceEntry entry, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Changes a service start mode. Respects Dry-Run. Fails for <see cref="RiskLevel.Critical"/> services unless <paramref name="force"/>.</summary>
    Task<CleanResult> SetServiceStartModeAsync(TaskOrServiceEntry service, ServiceStartMode mode, bool force = false, CancellationToken cancellationToken = default);

    /// <summary>Deletes a non-Microsoft scheduled task (XML exported to the backup folder first). Respects Dry-Run.</summary>
    Task<CleanResult> DeleteTaskAsync(TaskOrServiceEntry task, CancellationToken cancellationToken = default);
}
