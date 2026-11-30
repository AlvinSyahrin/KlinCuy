using System.Collections.ObjectModel;
using System.Diagnostics;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class ProcessItemViewModel : ObservableObject
{
    public ProcessItemViewModel(ProcessResourceEntry entry)
    {
        Pid = entry.Pid;
        Name = entry.Name;
        ExecutablePath = entry.ExecutablePath ?? string.Empty;
        Publisher = entry.Publisher;
        CpuPercent = entry.CpuPercent;
        MemoryMb = entry.MemoryMb;
        DiskBytesPerSec = entry.DiskBytesPerSec;
        IsNotResponding = entry.IsNotResponding;
        _isEfficiencyMode = entry.IsEfficiencyMode;
        IsProtectedSystem = entry.IsProtectedSystem;
        Risk = entry.Risk;
    }

    public int Pid { get; }
    public string Name { get; }
    public string ExecutablePath { get; }
    public string Publisher { get; }
    public double CpuPercent { get; }
    public double MemoryMb { get; }
    public long DiskBytesPerSec { get; }
    public bool IsNotResponding { get; }
    public bool IsProtectedSystem { get; }
    public RiskLevel Risk { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EfficiencyModeLabel))]
    private bool _isEfficiencyMode;

    public bool CanOptimize => !IsProtectedSystem;

    public string PidText => $"PID {Pid}";

    public string CpuText => $"{CpuPercent:0.0}%";

    public string MemoryText => $"{MemoryMb:0.0} MB";

    public string DiskIoText => $"{ByteSize.Format(Math.Max(0L, DiskBytesPerSec))}/s";

    public string EfficiencyModeLabel => IsEfficiencyMode ? "EcoQoS: On" : "Efficiency Mode";

    public string ProcessMetaLine => string.IsNullOrWhiteSpace(Publisher)
        ? $"PID {Pid}"
        : $"PID {Pid} | {Publisher}";

    public string EfficiencyAutomationName => $"Toggle Efficiency Mode for {Name} (PID {Pid})";

    public string TrimRamAutomationName => $"Trim RAM for {Name} (PID {Pid})";

    public string CloseAppAutomationName => $"Close {Name} (PID {Pid})";
}

public sealed partial class PerformanceViewModel : PageViewModelBase
{
    private readonly IPerformanceOptimizerService _service;
    private readonly DialogService _dialogService;

    private List<ProcessItemViewModel> _allProcesses = new();
    private CancellationTokenSource? _liveRefreshCts;
    private bool _isPageActive;
    private bool _isLiveRefreshInFlight;
    private bool _hasSnapshot;

    public PerformanceViewModel(
        ISafetyGuard safetyGuard,
        IPerformanceOptimizerService service,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _service = service;
        _dialogService = dialogService;
    }

    public ObservableCollection<ProcessItemViewModel> FilteredProcesses { get; } = new();

    // Top health strip properties
    [ObservableProperty]
    private double _totalCpuPercent;

    [ObservableProperty]
    private string _cpuSummaryText = "0.0%";

    [ObservableProperty]
    private double _usedRamGb;

    [ObservableProperty]
    private double _totalRamGb;

    [ObservableProperty]
    private double _ramUsagePercent;

    [ObservableProperty]
    private string _ramSummaryText = "0.0 / 0.0 GB";

    [ObservableProperty]
    private double _systemDriveFreeGb;

    [ObservableProperty]
    private double _systemDriveTotalGb;

    [ObservableProperty]
    private double _systemDriveFreePercent;

    [ObservableProperty]
    private double _systemDriveUsedPercent;

    [ObservableProperty]
    private string _diskSummaryText = "0.0 GB free";

    [ObservableProperty]
    private string _diskDetailText = "Not scanned yet";

    [ObservableProperty]
    private bool _isLowDiskSpaceWarning;

    [ObservableProperty]
    private string _lowDiskWarningMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHungProcesses))]
    [NotifyPropertyChangedFor(nameof(HasNoHungProcesses))]
    private int _hungProcessCount;

    [ObservableProperty]
    private string _hungSummaryText = "0 apps";

    public bool HasHungProcesses => HungProcessCount > 0;
    public bool HasNoHungProcesses => HungProcessCount == 0;

    [ObservableProperty]
    private string _activePowerPlan = "Unknown";

    [ObservableProperty]
    private string _selectedPowerPlan = "Balanced";

    [ObservableProperty]
    private bool _isLiveRefreshEnabled;

    [ObservableProperty]
    private string _lastUpdatedText = "Not scanned yet";

    // Filter state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllHeavyTab))]
    [NotifyPropertyChangedFor(nameof(IsNotRespondingTab))]
    [NotifyPropertyChangedFor(nameof(IsSafeToOptimizeTab))]
    private string _selectedFilter = "AllHeavy";

    public bool IsAllHeavyTab => string.Equals(SelectedFilter, "AllHeavy", StringComparison.Ordinal);
    public bool IsNotRespondingTab => string.Equals(SelectedFilter, "NotResponding", StringComparison.Ordinal);
    public bool IsSafeToOptimizeTab => string.Equals(SelectedFilter, "SafeToOptimize", StringComparison.Ordinal);

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _processCountSummary = "0 processes";

    [ObservableProperty]
    private bool _hasNoFilteredProcesses = true;

    [ObservableProperty]
    private string _emptyFilterMessage = "No processes match the current filter.";

    // Quick Maintenance state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMaintenanceIdle))]
    private bool _isMaintenanceBusy;

    public bool IsMaintenanceIdle => !IsMaintenanceBusy;

    [ObservableProperty]
    private string _maintenanceStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDismOutput))]
    private string _dismOutput = string.Empty;

    public bool HasDismOutput => !string.IsNullOrWhiteSpace(DismOutput);

    public string LogsDirectoryPath => DiagnosticLogger.LogsDirectory;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    public void OnPageActivated()
    {
        _isPageActive = true;
    }

    public void OnPageDeactivated()
    {
        _isPageActive = false;
        CancelLiveRefresh();
    }

    public void CancelLiveRefresh()
    {
        if (_liveRefreshCts is not null)
        {
            if (!_liveRefreshCts.IsCancellationRequested)
            {
                _liveRefreshCts.Cancel();
            }
            _liveRefreshCts.Dispose();
            _liveRefreshCts = null;
        }
    }

    [RelayCommand]
    private void SelectAllHeavyTab()
    {
        SelectedFilter = "AllHeavy";
        OnPropertyChanged(nameof(IsAllHeavyTab));
    }

    [RelayCommand]
    private void SelectNotRespondingTab()
    {
        SelectedFilter = "NotResponding";
        OnPropertyChanged(nameof(IsNotRespondingTab));
    }

    [RelayCommand]
    private void SelectSafeToOptimizeTab()
    {
        SelectedFilter = "SafeToOptimize";
        OnPropertyChanged(nameof(IsSafeToOptimizeTab));
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        CancelLiveRefresh();
        var ct = BeginOperation(
            "Inspecting system performance...",
            "Sampling CPU usage, RAM, C: drive space, active power plan, and heavy processes...");
        try
        {
            StatusMessage = "Measuring system health and running processes...";
            Task<SystemHealthSnapshot> snapshotTask = _service.GetSystemHealthSnapshotAsync(ct);
            Task<IReadOnlyList<ProcessResourceEntry>> processesTask = _service.GetHeavyAndHungProcessesAsync(ct);

            await Task.WhenAll(snapshotTask, processesTask);

            ApplySnapshot(await snapshotTask);
            ReplaceProcesses(await processesTask);
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(_hasSnapshot || _allProcesses.Count > 0);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("Performance scan failed", ex);
            FinishError($"Could not inspect system performance: {ex.Message}");
        }
    }

    public async Task RefreshLiveTickAsync()
    {
        if (!_isPageActive || !IsLiveRefreshEnabled || IsLoading || _isLiveRefreshInFlight)
        {
            return;
        }

        _isLiveRefreshInFlight = true;
        CancelLiveRefresh();
        var cts = new CancellationTokenSource();
        _liveRefreshCts = cts;

        try
        {
            Task<SystemHealthSnapshot> snapshotTask = _service.GetSystemHealthSnapshotAsync(cts.Token);
            Task<IReadOnlyList<ProcessResourceEntry>> processesTask = _service.GetHeavyAndHungProcessesAsync(cts.Token);

            await Task.WhenAll(snapshotTask, processesTask);

            if (!_isPageActive || cts.IsCancellationRequested)
            {
                return;
            }

            ApplySnapshot(await snapshotTask);
            ReplaceProcesses(await processesTask);
            if (!IsReady)
            {
                FinishReady();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when navigating away or disabling live refresh.
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("Performance live refresh tick failed", ex);
        }
        finally
        {
            if (ReferenceEquals(_liveRefreshCts, cts))
            {
                _liveRefreshCts = null;
            }
            cts.Dispose();
            _isLiveRefreshInFlight = false;
        }
    }

    public async Task ApplyPowerPlanAsync(string planName)
    {
        if (string.IsNullOrWhiteSpace(planName)) return;

        try
        {
            CleanResult result = await _service.SetPowerPlanAsync(planName);
            if (result.Success && !result.WasDryRun)
            {
                ActivePowerPlan = planName;
                SelectedPowerPlan = planName;
            }
            ShowOperationBanner(result, "Power plan updated", "Would switch power plan");
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError($"Failed to switch power plan to '{planName}'", ex);
            ShowOperationBanner(CleanResult.Failed(IsDryRun, ex.Message), "Power plan update failed", "Would switch power plan");
        }
    }

    public async Task ToggleEfficiencyModeAsync(ProcessItemViewModel item, bool enable)
    {
        if (item.IsProtectedSystem)
        {
            ShowCustomBanner(
                "Protected system process",
                $"'{item.Name}' (PID {item.Pid}) is protected and cannot be modified.",
                isError: true);
            return;
        }

        try
        {
            CleanResult result = await _service.SetEfficiencyModeAsync(item.Pid, enable);
            if (result.Success && !result.WasDryRun)
            {
                item.IsEfficiencyMode = enable;
            }

            string verb = enable ? "Enabled Efficiency Mode" : "Disabled Efficiency Mode";
            string dryVerb = enable ? "Would enable Efficiency Mode" : "Would disable Efficiency Mode";
            ShowOperationBanner(result, verb, dryVerb);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError($"Failed to set Efficiency Mode on PID {item.Pid}", ex);
            ShowOperationBanner(CleanResult.Failed(IsDryRun, ex.Message), "Efficiency Mode failed", "Would change Efficiency Mode");
        }
    }

    public async Task TrimRamAsync(ProcessItemViewModel item)
    {
        if (item.IsProtectedSystem)
        {
            ShowCustomBanner(
                "Protected system process",
                $"'{item.Name}' (PID {item.Pid}) is protected and cannot be trimmed.",
                isError: true);
            return;
        }

        try
        {
            CleanResult result = await _service.TrimProcessWorkingSetAsync(item.Pid);
            ShowOperationBanner(result, "Trimmed RAM", "Would trim RAM");

            if (result.Success && !result.WasDryRun && _isPageActive)
            {
                await RefreshSnapshotAndProcessesQuietlyAsync();
            }
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError($"Failed to trim working set on PID {item.Pid}", ex);
            ShowOperationBanner(CleanResult.Failed(IsDryRun, ex.Message), "Trim RAM failed", "Would trim RAM");
        }
    }

    public async Task CloseAppAsync(ProcessItemViewModel item)
    {
        if (item.IsProtectedSystem)
        {
            ShowCustomBanner(
                "Protected system process",
                $"'{item.Name}' (PID {item.Pid}) is protected and cannot be closed.",
                isError: true);
            return;
        }

        string confirmMessage = IsDryRun
            ? $"Dry-Run is active. This will simulate closing '{item.Name}' (PID {item.Pid}) without terminating it."
            : $"Closing '{item.Name}' (PID {item.Pid}) ends the process immediately. Any unsaved work in this application will be lost.";

        bool confirmed = await _dialogService.ConfirmAsync(
            $"Close {item.Name}?",
            confirmMessage,
            IsDryRun ? "Simulate close app" : "Close app",
            "Cancel",
            defaultToCancel: true);

        if (!confirmed)
        {
            return;
        }

        try
        {
            CleanResult result = await _service.EndNonCriticalProcessAsync(item.Pid);
            if (result.Success && !result.WasDryRun)
            {
                _allProcesses.RemoveAll(p => p.Pid == item.Pid);
                ApplyFilter();
            }
            ShowOperationBanner(result, "Closed application", "Would close application");
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError($"Failed to close process '{item.Name}' (PID {item.Pid})", ex);
            ShowOperationBanner(CleanResult.Failed(IsDryRun, ex.Message), "Close app failed", "Would close application");
        }
    }

    [RelayCommand]
    private async Task FlushDnsAsync()
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceStatusText = "Flushing Windows DNS resolver cache...";
        try
        {
            CleanResult result = await _service.FlushDnsCacheAsync();
            ShowOperationBanner(result, "DNS cache flushed", "Would flush DNS cache");
            MaintenanceStatusText = result.Success
                ? (result.Messages.FirstOrDefault() ?? "DNS cache flushed.")
                : (result.Errors.FirstOrDefault() ?? "DNS flush failed.");
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("Flush DNS command failed", ex);
            MaintenanceStatusText = $"DNS flush failed: {ex.Message}";
            ShowCustomBanner("DNS flush failed", ex.Message, isError: true);
        }
        finally
        {
            IsMaintenanceBusy = false;
        }
    }

    [RelayCommand]
    private async Task RunDismCheckHealthAsync()
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceStatusText = "Running DISM /Online /Cleanup-Image /CheckHealth...";
        try
        {
            string output = await _service.RunDismCheckHealthAsync();
            DismOutput = output;
            MaintenanceStatusText = "DISM CheckHealth finished.";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("DISM CheckHealth failed", ex);
            DismOutput = $"DISM CheckHealth failed: {ex.Message}";
            MaintenanceStatusText = "DISM CheckHealth stopped with an error.";
        }
        finally
        {
            IsMaintenanceBusy = false;
        }
    }

    [RelayCommand]
    private void OpenDiagnosticLogs()
    {
        try
        {
            string logsDir = DiagnosticLogger.LogsDirectory;
            Directory.CreateDirectory(logsDir);
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe", logsDir)
            {
                UseShellExecute = true,
            });
            MaintenanceStatusText = $"Opened diagnostic logs folder: {logsDir}";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("Failed to open diagnostic logs folder", ex);
            ShowCustomBanner("Could not open logs folder", ex.Message, isError: true);
        }
    }

    private async Task RefreshSnapshotAndProcessesQuietlyAsync()
    {
        try
        {
            Task<SystemHealthSnapshot> snapshotTask = _service.GetSystemHealthSnapshotAsync();
            Task<IReadOnlyList<ProcessResourceEntry>> processesTask = _service.GetHeavyAndHungProcessesAsync();
            await Task.WhenAll(snapshotTask, processesTask);
            ApplySnapshot(await snapshotTask);
            ReplaceProcesses(await processesTask);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("Quiet performance refresh failed", ex);
        }
    }

    private void ApplySnapshot(SystemHealthSnapshot snapshot)
    {
        _hasSnapshot = true;

        TotalCpuPercent = Math.Clamp(snapshot.TotalCpuPercent, 0, 100);
        CpuSummaryText = $"{snapshot.TotalCpuPercent:0.0}%";

        UsedRamGb = snapshot.UsedRamGb;
        TotalRamGb = snapshot.TotalRamGb;
        RamUsagePercent = snapshot.TotalRamGb > 0
            ? Math.Clamp(snapshot.UsedRamGb * 100.0 / snapshot.TotalRamGb, 0, 100)
            : 0;
        RamSummaryText = $"{snapshot.UsedRamGb:0.1} / {snapshot.TotalRamGb:0.1} GB";

        SystemDriveFreeGb = snapshot.SystemDriveFreeGb;
        SystemDriveTotalGb = snapshot.SystemDriveTotalGb;
        SystemDriveFreePercent = snapshot.SystemDriveFreePercent;
        SystemDriveUsedPercent = Math.Clamp(100.0 - snapshot.SystemDriveFreePercent, 0, 100);
        DiskSummaryText = $"{snapshot.SystemDriveFreeGb:0.1} GB free";
        DiskDetailText = $"{snapshot.SystemDriveFreeGb:0.1} of {snapshot.SystemDriveTotalGb:0.1} GB free ({snapshot.SystemDriveFreePercent:0.1}%)";

        IsLowDiskSpaceWarning = snapshot.IsLowDiskSpaceWarning;
        LowDiskWarningMessage = snapshot.IsLowDiskSpaceWarning
            ? $"C: drive is running low on free space ({snapshot.SystemDriveFreeGb:0.1} GB / {snapshot.SystemDriveFreePercent:0.1}% free). Low system drive space can slow down Windows paging and updates."
            : string.Empty;

        HungProcessCount = snapshot.HungProcessCount;
        HungSummaryText = snapshot.HungProcessCount == 1
            ? "1 app not responding"
            : $"{snapshot.HungProcessCount} apps not responding";

        ActivePowerPlan = string.IsNullOrWhiteSpace(snapshot.ActivePowerPlan) ? "Unknown" : snapshot.ActivePowerPlan;
        if (ActivePowerPlan.Contains("High", StringComparison.OrdinalIgnoreCase))
        {
            SelectedPowerPlan = "High Performance";
        }
        else if (ActivePowerPlan.Contains("Balanced", StringComparison.OrdinalIgnoreCase))
        {
            SelectedPowerPlan = "Balanced";
        }

        LastUpdatedText = $"Updated at {DateTime.Now:HH:mm:ss}";
    }

    private void ReplaceProcesses(IReadOnlyList<ProcessResourceEntry> entries)
    {
        _allProcesses = entries.Select(e => new ProcessItemViewModel(e)).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        IEnumerable<ProcessItemViewModel> source = SelectedFilter switch
        {
            "NotResponding" => _allProcesses.Where(p => p.IsNotResponding),
            "SafeToOptimize" => _allProcesses.Where(p => !p.IsProtectedSystem && p.Risk != RiskLevel.Critical),
            _ => _allProcesses,
        };

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string query = SearchQuery.Trim();
            source = source.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(query, StringComparison.Ordinal));
        }

        List<ProcessItemViewModel> filtered = source.ToList();

        FilteredProcesses.Clear();
        foreach (ProcessItemViewModel item in filtered)
        {
            FilteredProcesses.Add(item);
        }

        HasNoFilteredProcesses = FilteredProcesses.Count == 0;
        ProcessCountSummary = $"Showing {FilteredProcesses.Count} of {_allProcesses.Count} heavy processes";
        EmptyFilterMessage = SelectedFilter switch
        {
            "NotResponding" => "No hung or not responding applications detected.",
            "SafeToOptimize" => "No non-protected processes match your search.",
            _ => "No heavy processes match the current filter.",
        };
    }

    private void ShowOperationBanner(CleanResult result, string pastVerb, string dryRunVerb)
    {
        if (result.Messages.Count > 0 && result.Success)
        {
            ShowCustomBanner(
                result.WasDryRun ? "Dry-Run simulation complete" : pastVerb,
                result.Messages[0],
                isError: false);
            return;
        }

        ShowResultBanner(result, pastVerb, dryRunVerb);
        OnPropertyChanged(nameof(ResultBannerSeverity));
    }

    private void ShowCustomBanner(string title, string message, bool isError)
    {
        ResultBannerTitle = title;
        ResultBannerMessage = message;
        IsResultError = isError;
        HasResultBanner = true;
        OnPropertyChanged(nameof(ResultBannerSeverity));
    }

    public override void Dispose()
    {
        CancelLiveRefresh();
        base.Dispose();
    }
}
