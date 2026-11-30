using System.Diagnostics;
using System.Globalization;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Performance;

namespace CleanMyWindows.Core.Tests;

public sealed class PerformanceTests : IDisposable
{
    private readonly string _sandbox;
    private readonly string _logsDir;
    private readonly AppPaths _paths;

    public PerformanceTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "cmw-perf-tests-" + Guid.NewGuid().ToString("N"));
        _logsDir = Path.Combine(_sandbox, "logs");
        Directory.CreateDirectory(_sandbox);
        _paths = new AppPaths(Path.Combine(_sandbox, "appdata"));
        DiagnosticLogger.SetLogsDirectory(_logsDir);
    }

    public void Dispose()
    {
        DiagnosticLogger.SetLogsDirectory(null);
        try { Directory.Delete(_sandbox, recursive: true); } catch (IOException) { }
    }

    // =========================================================================
    // Protected Process Blocklist Tests
    // =========================================================================

    [Theory]
    [InlineData("System")]
    [InlineData("Idle")]
    [InlineData("Registry")]
    [InlineData("smss")]
    [InlineData("csrss")]
    [InlineData("wininit")]
    [InlineData("winlogon")]
    [InlineData("winlogon.exe")]
    [InlineData("services")]
    [InlineData("lsass")]
    [InlineData("LsaIso")]
    [InlineData("MemCompression")]
    [InlineData("svchost")]
    [InlineData("svchost.exe")]
    [InlineData("dwm")]
    [InlineData("fontdrvhost")]
    [InlineData("sihost")]
    [InlineData("taskhostw")]
    [InlineData("ctfmon")]
    [InlineData("explorer")]
    [InlineData("EXPLORER.EXE")]
    [InlineData("MsMpEng")]
    [InlineData("NisSrv")]
    [InlineData("MpDefenderCoreService")]
    [InlineData("SecurityHealthService")]
    [InlineData("WmiPrvSE")]
    [InlineData("KlinCuy")]
    [InlineData("KlinCuy.exe")]
    public void IsProtectedProcess_BlocksCriticalSystemAndSelfProcesses(string processName)
    {
        var service = new PerformanceOptimizerService(new SafetyGuard(_paths));

        Assert.True(service.IsProtectedProcess(processName, 12345));
    }

    [Fact]
    public void IsProtectedProcess_BlocksCurrentPidAndKernelPids_AllowsNormalApp()
    {
        var service = new PerformanceOptimizerService(new SafetyGuard(_paths));

        Assert.True(service.IsProtectedProcess("customapp", Environment.ProcessId));
        Assert.True(service.IsProtectedProcess("customapp", 0));
        Assert.True(service.IsProtectedProcess("customapp", 4));
        Assert.True(service.IsProtectedProcess(string.Empty, 25000));

        Assert.False(service.IsProtectedProcess("notepad", 25000));
        Assert.False(service.IsProtectedProcess("notepad.exe", 25000));
    }

    [Fact]
    public async Task MutatingActions_RefuseProtectedProcesses_EvenWhenNotDryRun()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var service = new PerformanceOptimizerService(guard);

        CleanResult ecoSelf = await service.SetEfficiencyModeAsync(Environment.ProcessId, true);
        CleanResult trimSelf = await service.TrimProcessWorkingSetAsync(Environment.ProcessId);
        CleanResult killSelf = await service.EndNonCriticalProcessAsync(Environment.ProcessId);

        Assert.False(ecoSelf.Success);
        Assert.False(trimSelf.Success);
        Assert.False(killSelf.Success);

        Process[] explorers = Process.GetProcessesByName("explorer");
        try
        {
            if (explorers.Length > 0)
            {
                int explorerPid = explorers[0].Id;
                CleanResult ecoExplorer = await service.SetEfficiencyModeAsync(explorerPid, true);
                CleanResult trimExplorer = await service.TrimProcessWorkingSetAsync(explorerPid);
                CleanResult killExplorer = await service.EndNonCriticalProcessAsync(explorerPid);

                Assert.False(ecoExplorer.Success);
                Assert.False(trimExplorer.Success);
                Assert.False(killExplorer.Success);
            }
        }
        finally
        {
            foreach (Process p in explorers) p.Dispose();
        }
    }

    // =========================================================================
    // Dry-Run Simulation Tests
    // =========================================================================

    [Fact]
    public async Task ProcessActions_InDryRun_SimulateWithoutModifyingOrKillingProcess()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var service = new PerformanceOptimizerService(guard);

        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = ProcessRunner.SystemTool("cmd.exe"),
            Arguments = "/c ping -n 30 127.0.0.1 >nul",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        Assert.NotNull(child);

        try
        {
            CleanResult ecoResult = await service.SetEfficiencyModeAsync(child!.Id, true);
            CleanResult trimResult = await service.TrimProcessWorkingSetAsync(child.Id);
            CleanResult endResult = await service.EndNonCriticalProcessAsync(child.Id);

            Assert.True(ecoResult.WasDryRun);
            Assert.True(ecoResult.Success);
            Assert.Equal(1, ecoResult.ItemsProcessed);

            Assert.True(trimResult.WasDryRun);
            Assert.True(trimResult.Success);
            Assert.Equal(1, trimResult.ItemsProcessed);

            Assert.True(endResult.WasDryRun);
            Assert.True(endResult.Success);
            Assert.Equal(1, endResult.ItemsProcessed);

            child.Refresh();
            Assert.False(child.HasExited);
        }
        finally
        {
            try
            {
                if (!child!.HasExited) child.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        }
    }

    [Fact]
    public async Task SystemActions_InDryRun_SimulateFlushDnsAndPowerPlan()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var service = new PerformanceOptimizerService(guard);

        CleanResult dns = await service.FlushDnsCacheAsync();
        CleanResult plan = await service.SetPowerPlanAsync("Balanced");
        CleanResult emptyPlan = await service.SetPowerPlanAsync("   ");

        Assert.True(dns.WasDryRun);
        Assert.True(dns.Success);
        Assert.Equal(1, dns.ItemsProcessed);

        Assert.True(plan.WasDryRun);
        Assert.True(plan.Success);
        Assert.Equal(1, plan.ItemsProcessed);

        Assert.True(emptyPlan.WasDryRun);
        Assert.False(emptyPlan.Success);
    }

    // =========================================================================
    // DiagnosticLogger Write & 7-Day Cleanup Tests
    // =========================================================================

    [Fact]
    public void DiagnosticLogger_DefaultLogsDirectory_PointsUnderLocalAppData()
    {
        DiagnosticLogger.SetLogsDirectory(null);
        string expected = AppPaths.Default.Logs;
        Assert.Equal(expected, DiagnosticLogger.LogsDirectory);
        DiagnosticLogger.SetLogsDirectory(_logsDir);
    }

    [Fact]
    public void DiagnosticLogger_WritesInfoWarningAndError_ThreadSafely()
    {
        DiagnosticLogger.LogInfo("Service initialized");
        DiagnosticLogger.LogWarning("High memory usage detected");
        DiagnosticLogger.LogError("PowerPlanCheck", new InvalidOperationException("Test error"));

        Parallel.For(0, 40, i => DiagnosticLogger.LogInfo($"Parallel entry {i}"));

        string expectedFile = DiagnosticLogger.GetLogFilePath(_logsDir, DateTimeOffset.Now);
        Assert.True(File.Exists(expectedFile));

        string content = File.ReadAllText(expectedFile);
        Assert.Contains("[INFO] Service initialized", content);
        Assert.Contains("[WARN] High memory usage detected", content);
        Assert.Contains("[ERROR] PowerPlanCheck: InvalidOperationException: Test error", content);

        for (int i = 0; i < 40; i++)
        {
            Assert.Contains($"Parallel entry {i}", content);
        }
    }

    [Fact]
    public void DiagnosticLogger_CleanupOldLogs_KeepsLast7DaysAndDeletesOlder()
    {
        Directory.CreateDirectory(_logsDir);
        DateTime today = new(2026, 11, 29);

        string CreateDatedLog(int daysAgo)
        {
            string name = $"cmw-{today.AddDays(-daysAgo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.log";
            string path = Path.Combine(_logsDir, name);
            File.WriteAllText(path, "log");
            return path;
        }

        string log10Days = CreateDatedLog(10);
        string log8Days = CreateDatedLog(8);
        string log7Days = CreateDatedLog(7);
        string log6Days = CreateDatedLog(6);
        string log1Day = CreateDatedLog(1);
        string logToday = CreateDatedLog(0);
        string unrelated = Path.Combine(_logsDir, "keep-me.txt");
        File.WriteAllText(unrelated, "unrelated");

        DiagnosticLogger.CleanupOldLogs(_logsDir, today);

        Assert.False(File.Exists(log10Days));
        Assert.False(File.Exists(log8Days));
        Assert.False(File.Exists(log7Days));
        Assert.True(File.Exists(log6Days));
        Assert.True(File.Exists(log1Day));
        Assert.True(File.Exists(logToday));
        Assert.True(File.Exists(unrelated));
    }

    // =========================================================================
    // Model & Snapshot Sanity Tests
    // =========================================================================

    [Fact]
    public void ProcessResourceEntry_ObservableSelection_RaisesPropertyChanged()
    {
        var entry = new ProcessResourceEntry
        {
            Pid = 4242,
            Name = "testproc",
            MemoryMb = 128.5,
            CpuPercent = 12.3,
            Risk = RiskLevel.Caution,
        };

        string? changedProp = null;
        entry.PropertyChanged += (_, e) => changedProp = e.PropertyName;

        entry.IsSelected = true;

        Assert.True(entry.IsSelected);
        Assert.Equal(nameof(ProcessResourceEntry.IsSelected), changedProp);
    }

    [Fact]
    public async Task GetSystemHealthSnapshotAsync_ReturnsValidHostMetrics()
    {
        var service = new PerformanceOptimizerService(new SafetyGuard(_paths));

        SystemHealthSnapshot snapshot = await service.GetSystemHealthSnapshotAsync();

        Assert.InRange(snapshot.TotalCpuPercent, 0.0, 100.0);
        Assert.True(snapshot.TotalRamGb > 0);
        Assert.True(snapshot.UsedRamGb >= 0 && snapshot.UsedRamGb <= snapshot.TotalRamGb);
        Assert.True(snapshot.SystemDriveTotalGb > 0);
        Assert.InRange(snapshot.SystemDriveFreePercent, 0.0, 100.0);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ActivePowerPlan));
    }
}
