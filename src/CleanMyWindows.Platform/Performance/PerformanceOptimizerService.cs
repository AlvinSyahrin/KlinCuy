using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Security;

namespace CleanMyWindows.Platform.Performance;

/// <summary>
/// Monitors system health, inspects heavy and hung processes, applies Windows 11 Efficiency Mode (EcoQoS),
/// safely trims working sets, manages power plans, flushes DNS, and runs DISM /CheckHealth.
/// </summary>
public sealed partial class PerformanceOptimizerService : IPerformanceOptimizerService
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_SET_INFORMATION = 0x0200;

    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint WM_NULL = 0x0000;
    private const int ErrorTimeout = 1460;

    private const double BytesPerMb = 1024d * 1024d;
    private const double BytesPerGb = 1024d * 1024d * 1024d;
    private const double LowDiskSpaceThresholdPercent = 10.0;
    private const double LowDiskSpaceThresholdGb = 10.0;

    /// <summary>Core Windows and self-protection process names that must never be throttled, trimmed, or terminated.</summary>
    internal static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Idle",
        "Registry",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "LsaIso",
        "MemCompression",
        "svchost",
        "dwm",
        "fontdrvhost",
        "sihost",
        "taskhostw",
        "ctfmon",
        "explorer",
        "MsMpEng",
        "NisSrv",
        "MpDefenderCoreService",
        "SecurityHealthService",
        "WmiPrvSE",
        "KlinCuy",
    };

    private static readonly Dictionary<string, string> WellKnownPowerPlans = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Balanced"] = "381b4222-f694-41f0-9685-ff5bb260df2e",
        ["High performance"] = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
        ["HighPerformance"] = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
        ["Power saver"] = "a1841308-3541-4fab-bc81-f71556f20b4a",
        ["PowerSaver"] = "a1841308-3541-4fab-bc81-f71556f20b4a",
        ["Ultimate Performance"] = "e9a42b02-d5df-448d-aa00-03f14749eb61",
        ["UltimatePerformance"] = "e9a42b02-d5df-448d-aa00-03f14749eb61",
    };

    private readonly ISafetyGuard _safetyGuard;

    public PerformanceOptimizerService(ISafetyGuard safetyGuard)
    {
        _safetyGuard = safetyGuard ?? throw new ArgumentNullException(nameof(safetyGuard));
    }

    public bool IsProtectedProcess(string processName, int pid)
    {
        if (pid <= 4 || pid == Environment.ProcessId) return true;
        if (string.IsNullOrWhiteSpace(processName)) return true;

        string normalized = NormalizeProcessName(processName);
        return string.IsNullOrWhiteSpace(normalized) ||
               ProtectedSystemProcesses.Contains(normalized) ||
               ProtectedSystemProcesses.Contains(processName.Trim());
    }

    public async Task<SystemHealthSnapshot> GetSystemHealthSnapshotAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        Task<double> cpuTask = SampleSystemCpuPercentAsync(ct);
        Task<string> powerPlanTask = GetActivePowerPlanNameAsync(ct);
        Task<int> hungCountTask = Task.Run(() => CountHungProcesses(ct), ct);

        await Task.WhenAll(cpuTask, powerPlanTask, hungCountTask).ConfigureAwait(false);

        (double totalRamGb, double usedRamGb) = ReadMemoryUsageGb();
        (double driveFreeGb, double driveTotalGb, double driveFreePercent, bool lowDisk) = ReadSystemDriveUsage();

        return new SystemHealthSnapshot
        {
            TotalCpuPercent = await cpuTask.ConfigureAwait(false),
            UsedRamGb = usedRamGb,
            TotalRamGb = totalRamGb,
            SystemDriveFreeGb = driveFreeGb,
            SystemDriveTotalGb = driveTotalGb,
            SystemDriveFreePercent = driveFreePercent,
            IsLowDiskSpaceWarning = lowDisk,
            ActivePowerPlan = await powerPlanTask.ConfigureAwait(false),
            HungProcessCount = await hungCountTask.ConfigureAwait(false),
        };
    }

    public async Task<IReadOnlyList<ProcessResourceEntry>> GetHeavyAndHungProcessesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var firstSample = CaptureProcessCounters();
        var startTime = Stopwatch.GetTimestamp();

        await Task.Delay(350, ct).ConfigureAwait(false);

        double elapsedSeconds = Math.Max(0.05, Stopwatch.GetElapsedTime(startTime).TotalSeconds);
        int processorCount = Math.Max(1, Environment.ProcessorCount);

        return await Task.Run<IReadOnlyList<ProcessResourceEntry>>(() =>
        {
            var entries = new List<ProcessResourceEntry>();
            var publisherCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            Process[] processes = Process.GetProcesses();
            try
            {
                foreach (Process process in processes)
                {
                    ct.ThrowIfCancellationRequested();

                    int pid;
                    string name;
                    try
                    {
                        pid = process.Id;
                        name = process.ProcessName;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                        continue;
                    }

                    if (pid == 0) continue;

                    double memoryMb = 0;
                    try
                    {
                        memoryMb = Math.Round(process.WorkingSet64 / BytesPerMb, 1);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                    {
                        // Ignore exited or inaccessible process
                    }

                    double cpuPercent = 0;
                    long diskBytesPerSec = 0;
                    IntPtr queryHandle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    try
                    {
                        double currentCpuMs = TryGetTotalProcessorTimeMs(process);
                        ulong currentIoBytes = queryHandle != IntPtr.Zero ? TryGetIoTransferBytes(queryHandle) : 0;

                        if (firstSample.TryGetValue(pid, out ProcessCounterSample prev) &&
                            string.Equals(prev.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            double cpuDeltaMs = Math.Max(0, currentCpuMs - prev.CpuMs);
                            cpuPercent = Math.Round(Math.Clamp(cpuDeltaMs / (elapsedSeconds * 1000.0 * processorCount) * 100.0, 0.0, 100.0), 1);

                            if (currentIoBytes >= prev.IoBytes)
                            {
                                diskBytesPerSec = (long)((currentIoBytes - prev.IoBytes) / elapsedSeconds);
                            }
                        }

                        bool isNotResponding = IsProcessNotResponding(process);
                        bool isProtected = IsProtectedProcess(name, pid);
                        bool isEco = queryHandle != IntPtr.Zero && TryGetEfficiencyMode(queryHandle);
                        string? exePath = queryHandle != IntPtr.Zero ? TryQueryExecutablePath(queryHandle) : TryGetMainModulePath(process);
                        string publisher = ResolvePublisher(exePath, publisherCache);

                        entries.Add(new ProcessResourceEntry
                        {
                            Pid = pid,
                            Name = name,
                            ExecutablePath = exePath,
                            Publisher = publisher,
                            CpuPercent = cpuPercent,
                            MemoryMb = memoryMb,
                            DiskBytesPerSec = diskBytesPerSec,
                            IsNotResponding = isNotResponding,
                            IsEfficiencyMode = isEco,
                            IsProtectedSystem = isProtected,
                            Risk = isProtected ? RiskLevel.Critical : RiskLevel.Caution,
                        });
                    }
                    finally
                    {
                        if (queryHandle != IntPtr.Zero) CloseHandle(queryHandle);
                    }
                }
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }

            List<ProcessResourceEntry> filtered = entries
                .Where(e => e.IsNotResponding || e.CpuPercent >= 1.0 || e.MemoryMb >= 50.0 || e.DiskBytesPerSec >= 65_536)
                .OrderByDescending(e => e.IsNotResponding)
                .ThenByDescending(e => e.CpuPercent)
                .ThenByDescending(e => e.MemoryMb)
                .ToList();

            if (filtered.Count < 25)
            {
                var seen = filtered.Select(e => e.Pid).ToHashSet();
                foreach (ProcessResourceEntry extra in entries
                    .Where(e => !seen.Contains(e.Pid))
                    .OrderByDescending(e => e.MemoryMb)
                    .Take(25 - filtered.Count))
                {
                    filtered.Add(extra);
                }
            }

            return filtered;
        }, ct).ConfigureAwait(false);
    }

    public Task<CleanResult> SetEfficiencyModeAsync(int pid, bool enable, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bool dryRun = _safetyGuard.IsDryRun;

            if (!TryGetProcessAndCheckProtection(pid, dryRun, out Process? process, out string processName, out CleanResult? failure))
            {
                return failure!;
            }

            using (process!)
            {
                if (dryRun)
                {
                    string action = enable ? "enable" : "disable";
                    string msg = $"[Dry-Run] Would {action} Windows Efficiency Mode (EcoQoS) for '{processName}' (PID {pid}).";
                    DiagnosticLogger.LogInfo(msg);
                    return new CleanResult
                    {
                        WasDryRun = true,
                        ItemsProcessed = 1,
                        Messages = { msg },
                    };
                }

                try
                {
                    process.PriorityClass = enable ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    DiagnosticLogger.LogError($"SetEfficiencyModeAsync priority failed for PID {pid}", ex);
                    return CleanResult.Failed(false, $"Failed to set priority for '{processName}' (PID {pid}): {ex.Message}");
                }

                IntPtr handle = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                try
                {
                    if (handle == IntPtr.Zero)
                    {
                        int err = Marshal.GetLastWin32Error();
                        string msg = new Win32Exception(err).Message;
                        DiagnosticLogger.LogWarning($"OpenProcess failed for EcoQoS on '{processName}' (PID {pid}): {msg}");
                        return CleanResult.Failed(false, $"Failed to open '{processName}' (PID {pid}) for Efficiency Mode: {msg}");
                    }

                    var state = new PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                        ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                        StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
                    };

                    if (!SetProcessInformation(handle, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>()))
                    {
                        int err = Marshal.GetLastWin32Error();
                        string msg = new Win32Exception(err).Message;
                        DiagnosticLogger.LogWarning($"SetProcessInformation failed for '{processName}' (PID {pid}): {msg}");
                        return CleanResult.Failed(false, $"Failed to {(enable ? "enable" : "disable")} Efficiency Mode for '{processName}' (PID {pid}): {msg}");
                    }

                    string successMsg = $"{(enable ? "Enabled" : "Disabled")} Efficiency Mode (EcoQoS) for '{processName}' (PID {pid}).";
                    DiagnosticLogger.LogInfo(successMsg);
                    return new CleanResult
                    {
                        WasDryRun = false,
                        ItemsProcessed = 1,
                        Messages = { successMsg },
                    };
                }
                finally
                {
                    if (handle != IntPtr.Zero) CloseHandle(handle);
                }
            }
        }, ct);
    }

    public Task<CleanResult> TrimProcessWorkingSetAsync(int pid, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bool dryRun = _safetyGuard.IsDryRun;

            if (!TryGetProcessAndCheckProtection(pid, dryRun, out Process? process, out string processName, out CleanResult? failure))
            {
                return failure!;
            }

            using (process!)
            {
                long beforeBytes = 0;
                try { beforeBytes = process.WorkingSet64; } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }

                if (dryRun)
                {
                    string msg = $"[Dry-Run] Would trim working set RAM for '{processName}' (PID {pid}, current working set {ByteSize.Format(beforeBytes)}).";
                    DiagnosticLogger.LogInfo(msg);
                    return new CleanResult
                    {
                        WasDryRun = true,
                        ItemsProcessed = 1,
                        Messages = { msg },
                    };
                }

                IntPtr handle = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                try
                {
                    if (handle == IntPtr.Zero)
                    {
                        int err = Marshal.GetLastWin32Error();
                        string msg = new Win32Exception(err).Message;
                        DiagnosticLogger.LogWarning($"OpenProcess failed for RAM trim on '{processName}' (PID {pid}): {msg}");
                        return CleanResult.Failed(false, $"Failed to open '{processName}' (PID {pid}) for memory trim: {msg}");
                    }

                    if (!SetProcessWorkingSetSizeEx(handle, new IntPtr(-1), new IntPtr(-1), 0))
                    {
                        int err = Marshal.GetLastWin32Error();
                        string msg = new Win32Exception(err).Message;
                        DiagnosticLogger.LogWarning($"SetProcessWorkingSetSizeEx failed for '{processName}' (PID {pid}): {msg}");
                        return CleanResult.Failed(false, $"Failed to trim working set for '{processName}' (PID {pid}): {msg}");
                    }
                }
                finally
                {
                    if (handle != IntPtr.Zero) CloseHandle(handle);
                }

                long freedBytes = 0;
                try
                {
                    process.Refresh();
                    freedBytes = Math.Max(0, beforeBytes - process.WorkingSet64);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // Process may have exited right after trim
                }

                string successMsg = $"Trimmed working set for '{processName}' (PID {pid}), freed {ByteSize.Format(freedBytes)}.";
                DiagnosticLogger.LogInfo(successMsg);
                return new CleanResult
                {
                    WasDryRun = false,
                    ItemsProcessed = 1,
                    BytesFreed = freedBytes,
                    Messages = { successMsg },
                };
            }
        }, ct);
    }

    public Task<CleanResult> EndNonCriticalProcessAsync(int pid, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bool dryRun = _safetyGuard.IsDryRun;

            if (!TryGetProcessAndCheckProtection(pid, dryRun, out Process? process, out string processName, out CleanResult? failure))
            {
                return failure!;
            }

            using (process!)
            {
                if (dryRun)
                {
                    string msg = $"[Dry-Run] Would end non-critical process '{processName}' (PID {pid}).";
                    DiagnosticLogger.LogInfo(msg);
                    return new CleanResult
                    {
                        WasDryRun = true,
                        ItemsProcessed = 1,
                        Messages = { msg },
                    };
                }

                try
                {
                    process.Kill(entireProcessTree: false);
                    process.WaitForExit(3000);
                    string msg = $"Ended process '{processName}' (PID {pid}).";
                    DiagnosticLogger.LogInfo(msg);
                    return new CleanResult
                    {
                        WasDryRun = false,
                        ItemsProcessed = 1,
                        Messages = { msg },
                    };
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    DiagnosticLogger.LogError($"EndNonCriticalProcessAsync failed for '{processName}' (PID {pid})", ex);
                    return CleanResult.Failed(false, $"Failed to end '{processName}' (PID {pid}): {ex.Message}");
                }
            }
        }, ct);
    }

    public async Task<CleanResult> FlushDnsCacheAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (_safetyGuard.IsDryRun)
        {
            string msg = "[Dry-Run] Would flush Windows DNS resolver cache (ipconfig /flushdns).";
            DiagnosticLogger.LogInfo(msg);
            return new CleanResult
            {
                WasDryRun = true,
                ItemsProcessed = 1,
                Messages = { msg },
            };
        }

        ProcessResult res = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("ipconfig.exe"),
            new[] { "/flushdns" },
            TimeSpan.FromSeconds(15),
            ct).ConfigureAwait(false);

        if (!res.Succeeded)
        {
            string err = string.IsNullOrWhiteSpace(res.StandardError) ? res.StandardOutput.Trim() : res.StandardError.Trim();
            DiagnosticLogger.LogWarning($"FlushDnsCacheAsync failed (exit {res.ExitCode}): {err}");
            return CleanResult.Failed(false, $"ipconfig /flushdns failed (exit {res.ExitCode}): {err}");
        }

        string okMsg = string.IsNullOrWhiteSpace(res.StandardOutput)
            ? "Successfully flushed DNS resolver cache."
            : res.StandardOutput.Trim();
        DiagnosticLogger.LogInfo("Flushed Windows DNS resolver cache.");
        return new CleanResult
        {
            WasDryRun = false,
            ItemsProcessed = 1,
            Messages = { okMsg },
        };
    }

    public async Task<CleanResult> SetPowerPlanAsync(string planNameOrGuid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool dryRun = _safetyGuard.IsDryRun;

        if (string.IsNullOrWhiteSpace(planNameOrGuid))
        {
            return CleanResult.Failed(dryRun, "Power plan name or GUID cannot be empty.");
        }

        string trimmed = planNameOrGuid.Trim();

        if (dryRun)
        {
            string msg = $"[Dry-Run] Would switch Windows power plan to '{trimmed}'.";
            DiagnosticLogger.LogInfo(msg);
            return new CleanResult
            {
                WasDryRun = true,
                ItemsProcessed = 1,
                Messages = { msg },
            };
        }

        string? guid = await ResolvePowerPlanGuidAsync(trimmed, ct).ConfigureAwait(false);
        if (guid is null)
        {
            DiagnosticLogger.LogWarning($"SetPowerPlanAsync could not resolve power plan '{trimmed}'.");
            return CleanResult.Failed(false, $"Power plan '{trimmed}' was not found.");
        }

        ProcessResult res = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("powercfg.exe"),
            new[] { "/setactive", guid },
            TimeSpan.FromSeconds(15),
            ct).ConfigureAwait(false);

        if (!res.Succeeded)
        {
            string err = string.IsNullOrWhiteSpace(res.StandardError) ? res.StandardOutput.Trim() : res.StandardError.Trim();
            DiagnosticLogger.LogWarning($"SetPowerPlanAsync failed for '{trimmed}' ({guid}): {err}");
            return CleanResult.Failed(false, $"powercfg /setactive {guid} failed (exit {res.ExitCode}): {err}");
        }

        string okMsg = $"Activated power plan '{trimmed}' ({guid}).";
        DiagnosticLogger.LogInfo(okMsg);
        return new CleanResult
        {
            WasDryRun = false,
            ItemsProcessed = 1,
            Messages = { okMsg },
        };
    }

    public async Task<string> RunDismCheckHealthAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DiagnosticLogger.LogInfo("Running DISM /Online /Cleanup-Image /CheckHealth.");

        ProcessResult res = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("dism.exe"),
            new[] { "/Online", "/Cleanup-Image", "/CheckHealth" },
            TimeSpan.FromMinutes(3),
            ct).ConfigureAwait(false);

        string combined = string.Join(
            Environment.NewLine,
            new[] { res.StandardOutput.Trim(), res.StandardError.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));

        if (res.ExitCode == 740)
        {
            string msg = "DISM /CheckHealth requires Administrator privileges (exit code 740). " +
                         "Restart KlinCuy as Administrator to run component store health checks.";
            DiagnosticLogger.LogWarning(msg);
            return string.IsNullOrWhiteSpace(combined) ? msg : $"{msg}{Environment.NewLine}{combined}";
        }

        if (!res.Succeeded)
        {
            DiagnosticLogger.LogWarning($"DISM /CheckHealth exited with code {res.ExitCode}: {combined}");
        }
        else
        {
            DiagnosticLogger.LogInfo("DISM /CheckHealth completed successfully.");
        }

        return string.IsNullOrWhiteSpace(combined)
            ? $"DISM exited with code {res.ExitCode}."
            : combined;
    }

    // ------------------------------------------------------------------ Helpers

    private bool TryGetProcessAndCheckProtection(
        int pid,
        bool dryRun,
        [NotNullWhen(true)] out Process? process,
        out string processName,
        [NotNullWhen(false)] out CleanResult? failure)
    {
        process = null;
        processName = string.Empty;
        failure = null;

        if (pid <= 0 || pid <= 4 || pid == Environment.ProcessId)
        {
            string reason = $"Refused to modify protected system or self process (PID {pid}).";
            DiagnosticLogger.LogWarning(reason);
            failure = CleanResult.Failed(dryRun, reason);
            return false;
        }

        try
        {
            process = Process.GetProcessById(pid);
            processName = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            process?.Dispose();
            process = null;
            failure = CleanResult.Failed(dryRun, $"Process {pid} was not found or has already exited.");
            return false;
        }

        if (IsProtectedProcess(processName, pid))
        {
            process.Dispose();
            process = null;
            string reason = $"Refused to modify protected system process '{processName}' (PID {pid}).";
            DiagnosticLogger.LogWarning(reason);
            failure = CleanResult.Failed(dryRun, reason);
            return false;
        }

        return true;
    }

    private static string NormalizeProcessName(string processName)
    {
        string trimmed = processName.Trim();
        if (trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            trimmed = Path.GetFileName(trimmed);
        }

        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed;
    }

    private static async Task<double> SampleSystemCpuPercentAsync(CancellationToken ct)
    {
        if (!GetSystemTimes(out FILETIME idle1, out FILETIME kernel1, out FILETIME user1))
        {
            return 0.0;
        }

        await Task.Delay(250, ct).ConfigureAwait(false);

        if (!GetSystemTimes(out FILETIME idle2, out FILETIME kernel2, out FILETIME user2))
        {
            return 0.0;
        }

        ulong idleDelta = ToUInt64(idle2) - ToUInt64(idle1);
        ulong kernelDelta = ToUInt64(kernel2) - ToUInt64(kernel1);
        ulong userDelta = ToUInt64(user2) - ToUInt64(user1);
        ulong total = kernelDelta + userDelta;
        if (total == 0) return 0.0;

        ulong busy = total >= idleDelta ? total - idleDelta : 0;
        return Math.Round(Math.Clamp(busy * 100.0 / total, 0.0, 100.0), 1);
    }

    private static (double TotalGb, double UsedGb) ReadMemoryUsageGb()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return (0, 0);
        }

        double totalGb = Math.Round(mem.ullTotalPhys / BytesPerGb, 2);
        double usedGb = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / BytesPerGb, 2);
        return (totalGb, usedGb);
    }

    private static (double FreeGb, double TotalGb, double FreePercent, bool LowDiskWarning) ReadSystemDriveUsage()
    {
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return (0, 0, 0, false);
            }

            double freeGb = Math.Round(drive.AvailableFreeSpace / BytesPerGb, 2);
            double totalGb = Math.Round(drive.TotalSize / BytesPerGb, 2);
            double freePercent = Math.Round(drive.AvailableFreeSpace * 100.0 / drive.TotalSize, 1);
            bool lowDisk = freePercent < LowDiskSpaceThresholdPercent || freeGb < LowDiskSpaceThresholdGb;
            return (freeGb, totalGb, freePercent, lowDisk);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (0, 0, 0, false);
        }
    }

    private static async Task<string> GetActivePowerPlanNameAsync(CancellationToken ct)
    {
        try
        {
            ProcessResult res = await ProcessRunner.RunAsync(
                ProcessRunner.SystemTool("powercfg.exe"),
                new[] { "/getactivescheme" },
                TimeSpan.FromSeconds(10),
                ct).ConfigureAwait(false);

            if (!res.Succeeded || string.IsNullOrWhiteSpace(res.StandardOutput))
            {
                return "Unknown";
            }

            Match nameMatch = PowerPlanParenRegex().Match(res.StandardOutput);
            if (nameMatch.Success)
            {
                return nameMatch.Groups[1].Value.Trim();
            }

            Match guidMatch = GuidRegex().Match(res.StandardOutput);
            return guidMatch.Success ? guidMatch.Value : res.StandardOutput.Trim();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return "Unknown";
        }
    }

    private static async Task<string?> ResolvePowerPlanGuidAsync(string planNameOrGuid, CancellationToken ct)
    {
        if (Guid.TryParse(planNameOrGuid, out Guid parsed))
        {
            return parsed.ToString("D");
        }

        try
        {
            ProcessResult listResult = await ProcessRunner.RunAsync(
                ProcessRunner.SystemTool("powercfg.exe"),
                new[] { "/list" },
                TimeSpan.FromSeconds(10),
                ct).ConfigureAwait(false);

            if (listResult.Succeeded && !string.IsNullOrWhiteSpace(listResult.StandardOutput))
            {
                foreach (string line in listResult.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    Match guidMatch = GuidRegex().Match(line);
                    Match nameMatch = PowerPlanParenRegex().Match(line);
                    if (guidMatch.Success && nameMatch.Success &&
                        string.Equals(nameMatch.Groups[1].Value.Trim(), planNameOrGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        return guidMatch.Value;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            // Fall back to well-known GUID map
        }

        return WellKnownPowerPlans.TryGetValue(planNameOrGuid, out string? knownGuid) ? knownGuid : null;
    }

    private static int CountHungProcesses(CancellationToken ct)
    {
        int hungCount = 0;
        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process process in processes)
            {
                ct.ThrowIfCancellationRequested();
                if (IsProcessNotResponding(process))
                {
                    hungCount++;
                }
            }
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        return hungCount;
    }

    private static bool IsProcessNotResponding(Process process)
    {
        try
        {
            IntPtr hwnd = process.MainWindowHandle;
            if (hwnd == IntPtr.Zero) return false;

            if (!process.Responding) return true;

            IntPtr result = SendMessageTimeoutW(hwnd, WM_NULL, UIntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 300, out _);
            if (result == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ErrorTimeout || err == 0)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    private static Dictionary<int, ProcessCounterSample> CaptureProcessCounters()
    {
        var samples = new Dictionary<int, ProcessCounterSample>();
        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process process in processes)
            {
                try
                {
                    int pid = process.Id;
                    if (pid == 0) continue;

                    double cpuMs = TryGetTotalProcessorTimeMs(process);
                    ulong ioBytes = 0;
                    IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    if (handle != IntPtr.Zero)
                    {
                        try { ioBytes = TryGetIoTransferBytes(handle); }
                        finally { CloseHandle(handle); }
                    }

                    samples[pid] = new ProcessCounterSample(process.ProcessName, cpuMs, ioBytes);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // Skip processes that exited or deny access
                }
            }
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }

        return samples;
    }

    private static double TryGetTotalProcessorTimeMs(Process process)
    {
        try
        {
            return process.TotalProcessorTime.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return 0;
        }
    }

    private static ulong TryGetIoTransferBytes(IntPtr processHandle)
    {
        return GetProcessIoCounters(processHandle, out IO_COUNTERS counters)
            ? counters.ReadTransferCount + counters.WriteTransferCount
            : 0;
    }

    private static bool TryGetEfficiencyMode(IntPtr processHandle)
    {
        return GetProcessInformation(
                   processHandle,
                   ProcessPowerThrottling,
                   out PROCESS_POWER_THROTTLING_STATE state,
                   (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>()) &&
               (state.StateMask & PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0;
    }

    private static string? TryQueryExecutablePath(IntPtr processHandle)
    {
        char[] buffer = new char[1024];
        uint size = (uint)buffer.Length;
        return QueryFullProcessImageNameW(processHandle, 0, buffer, ref size) && size > 0
            ? new string(buffer, 0, (int)size)
            : null;
    }

    private static string? TryGetMainModulePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static string ResolvePublisher(string? executablePath, Dictionary<string, string> cache)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return string.Empty;
        if (cache.TryGetValue(executablePath, out string? cached)) return cached;

        string publisher = AuthenticodeHelper.GetPublisher(executablePath);
        cache[executablePath] = publisher;
        return publisher;
    }

    private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    [GeneratedRegex(@"\(([^)]+)\)\s*\*?\s*$")]
    private static partial Regex PowerPlanParenRegex();

    [GeneratedRegex(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();

    private readonly record struct ProcessCounterSample(string Name, double CpuMs, ulong IoBytes);

    // ------------------------------------------------------------------ Win32 P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        out PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess,
        IntPtr dwMinimumWorkingSetSize,
        IntPtr dwMaximumWorkingSetSize,
        uint Flags);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint Msg,
        UIntPtr wParam,
        IntPtr lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);
}
