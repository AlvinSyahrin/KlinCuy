using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>System health monitoring, heavy/hung process inspection, EcoQoS, RAM trim, DNS flush, power plans, and DISM health checks.</summary>
public interface IPerformanceOptimizerService
{
    Task<SystemHealthSnapshot> GetSystemHealthSnapshotAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProcessResourceEntry>> GetHeavyAndHungProcessesAsync(CancellationToken ct = default);
    Task<CleanResult> SetEfficiencyModeAsync(int pid, bool enable, CancellationToken ct = default);
    Task<CleanResult> TrimProcessWorkingSetAsync(int pid, CancellationToken ct = default);
    Task<CleanResult> EndNonCriticalProcessAsync(int pid, CancellationToken ct = default);
    Task<CleanResult> FlushDnsCacheAsync(CancellationToken ct = default);
    Task<CleanResult> SetPowerPlanAsync(string planNameOrGuid, CancellationToken ct = default);
    Task<string> RunDismCheckHealthAsync(CancellationToken ct = default);
    bool IsProtectedProcess(string processName, int pid);
}
