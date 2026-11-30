using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class SmartScanViewModel : PageViewModelBase
{
    private readonly IJunkCleanerService _junkService;
    private readonly IMalwareScannerService _malwareService;
    private readonly IAutostartService _autostartService;
    private readonly IPerformanceOptimizerService _performanceService;
    private readonly NavigationService _navigationService;
    private readonly DialogService _dialogService;

    private List<ScanItem> _junkItems = new();
    private List<ScanItem> _threatItems = new();
    private List<StartupEntry> _startupEntries = new();
    private SystemHealthSnapshot? _healthSnapshot;

    public SmartScanViewModel(
        ISafetyGuard safetyGuard,
        IJunkCleanerService junkService,
        IMalwareScannerService malwareService,
        IAutostartService autostartService,
        IPerformanceOptimizerService performanceService,
        NavigationService navigationService,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _junkService = junkService;
        _malwareService = malwareService;
        _autostartService = autostartService;
        _performanceService = performanceService;
        _navigationService = navigationService;
        _dialogService = dialogService;
    }

    [ObservableProperty]
    private int _junkCount;

    [ObservableProperty]
    private long _junkBytes;

    [ObservableProperty]
    private string _junkFormattedSize = "0 B";

    [ObservableProperty]
    private int _threatCount;

    [ObservableProperty]
    private bool _isDefenderAvailable = true;

    [ObservableProperty]
    private RiskLevel _malwareSummaryRisk = RiskLevel.Safe;

    [ObservableProperty]
    private string _malwareSummaryDetail = "No threats detected";

    [ObservableProperty]
    private int _startupEnabledCount;

    [ObservableProperty]
    private int _startupHighImpactCount;

    [ObservableProperty]
    private string _performanceHeadline = "0.0 GB free";

    [ObservableProperty]
    private RiskLevel _performanceSummaryRisk = RiskLevel.Safe;

    [ObservableProperty]
    private string _performanceSummaryDetail = "No hung apps or low C: drive warnings";

    [ObservableProperty]
    private string _performanceMetricsCaption = "Checks CPU, RAM, C: free space, and hung apps";

    public string CleanAndReviewLabel => IsDryRun ? "Simulate Clean & Review" : "Clean & Review";

    public bool HasAnyCleanableItems =>
        _junkItems.Any(i => i.IsSelected) || _threatItems.Any(i => i.IsSelected);

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        OnPropertyChanged(nameof(CleanAndReviewLabel));
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        var ct = BeginOperation("Running Smart Scan...", "Checking junk locations, Defender status, startup apps, and system health...");
        try
        {
            var progress = CreateProgressReporter();

            StatusMessage = "Scanning junk and cache folders...";
            ProgressPercent = 10;
            IsProgressIndeterminate = false;
            var junk = await _junkService.ScanAsync(progress, ct);

            ct.ThrowIfCancellationRequested();
            StatusMessage = "Checking Microsoft Defender and running quick scan...";
            ProgressPercent = 40;
            bool defenderOk = await _malwareService.IsDefenderAvailableAsync(ct);
            IReadOnlyList<ScanItem> threats = Array.Empty<ScanItem>();
            if (defenderOk)
            {
                threats = await _malwareService.ScanAsync(MalwareScanMode.Quick, null, progress, ct);
            }

            ct.ThrowIfCancellationRequested();
            StatusMessage = "Auditing startup programs...";
            ProgressPercent = 70;
            var startups = await _autostartService.GetEntriesAsync(ct);

            ct.ThrowIfCancellationRequested();
            StatusMessage = "Checking CPU, RAM, C: drive space, and hung apps...";
            ProgressPercent = 88;
            var health = await _performanceService.GetSystemHealthSnapshotAsync(ct);

            _junkItems = junk.ToList();
            _threatItems = threats.ToList();
            _startupEntries = startups.ToList();
            _healthSnapshot = health;

            UpdateSummaries(defenderOk);
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(_junkItems.Count > 0 || _startupEntries.Count > 0 || _healthSnapshot is not null);
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogError("Smart Scan failed", ex);
            FinishError($"Smart Scan could not finish: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task CleanAndReviewAsync()
    {
        var selectedJunk = _junkItems.Where(i => i.IsSelected).ToList();
        var selectedThreats = _threatItems.Where(i => i.IsSelected).ToList();

        if (selectedJunk.Count == 0 && selectedThreats.Count == 0)
        {
            HasResultBanner = true;
            ResultBannerTitle = "Nothing selected to clean";
            ResultBannerMessage = "All safe junk items are already clean and no threats require quarantine.";
            IsResultError = false;
            return;
        }

        var criticalNames = selectedJunk
            .Concat(selectedThreats)
            .Where(i => i.Risk == RiskLevel.Critical)
            .Select(i => i.Name)
            .ToList();

        if (!await _dialogService.ConfirmCriticalItemsAsync(CleanAndReviewLabel, criticalNames, IsDryRun))
        {
            return;
        }

        if (!IsDryRun)
        {
            long totalBytes = selectedJunk.Sum(i => i.SizeBytes);
            bool ok = await _dialogService.ConfirmAsync(
                "Confirm cleanup",
                $"This will move {selectedJunk.Count} junk item(s) ({ByteSize.Format(totalBytes)}) to the Recycle Bin or clean caches, and quarantine {selectedThreats.Count} threat(s).",
                "Clean now",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating Smart Clean..." : "Cleaning selected items...", "Processing items safely...");
        try
        {
            var combined = CleanResult.Empty(IsDryRun);
            if (selectedJunk.Count > 0)
            {
                var junkRes = await _junkService.CleanAsync(selectedJunk, CreateProgressReporter(), ct);
                combined.Merge(junkRes);
                if (!IsDryRun)
                {
                    _junkItems.RemoveAll(i => i.IsSelected);
                }
            }

            if (selectedThreats.Count > 0)
            {
                var threatRes = await _malwareService.QuarantineAsync(selectedThreats, ct);
                combined.Merge(threatRes);
                if (!IsDryRun)
                {
                    _threatItems.RemoveAll(i => i.IsSelected);
                }
            }

            UpdateSummaries(IsDefenderAvailable);
            FinishReady();
            ShowResultBanner(combined, "Smart Clean", "Would clean");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Cleanup failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ReviewJunk() => _navigationService.NavigateTo("junk-cleaner", drillIn: true);

    [RelayCommand]
    private void ReviewMalware() => _navigationService.NavigateTo("malware-scanner", drillIn: true);

    [RelayCommand]
    private void ReviewAutostart() => _navigationService.NavigateTo("autostart", drillIn: true);

    [RelayCommand]
    private void ReviewPerformance() => _navigationService.NavigateTo("Performance", drillIn: true);

    private void UpdateSummaries(bool defenderAvailable)
    {
        JunkCount = _junkItems.Count;
        JunkBytes = _junkItems.Sum(i => i.SizeBytes);
        JunkFormattedSize = ByteSize.Format(JunkBytes);

        IsDefenderAvailable = defenderAvailable;
        ThreatCount = _threatItems.Count;
        if (!defenderAvailable)
        {
            MalwareSummaryRisk = RiskLevel.Caution;
            MalwareSummaryDetail = "Microsoft Defender CLI was not detected";
        }
        else if (ThreatCount > 0)
        {
            MalwareSummaryRisk = RiskLevel.Critical;
            MalwareSummaryDetail = $"{ThreatCount} threat(s) found";
        }
        else
        {
            MalwareSummaryRisk = RiskLevel.Safe;
            MalwareSummaryDetail = "No threats detected in Quick Scan";
        }

        StartupEnabledCount = _startupEntries.Count(e => e.IsEnabled);
        StartupHighImpactCount = _startupEntries.Count(e => e.IsEnabled && e.Impact == StartupImpact.High);

        if (_healthSnapshot is not null)
        {
            PerformanceHeadline = $"{_healthSnapshot.SystemDriveFreeGb:0.1} GB free";
            string plan = string.IsNullOrWhiteSpace(_healthSnapshot.ActivePowerPlan) ? "Unknown" : _healthSnapshot.ActivePowerPlan;
            PerformanceMetricsCaption =
                $"CPU {_healthSnapshot.TotalCpuPercent:0.0}%, RAM {_healthSnapshot.UsedRamGb:0.1}/{_healthSnapshot.TotalRamGb:0.1} GB, Plan: {plan}";

            if (_healthSnapshot.IsLowDiskSpaceWarning && _healthSnapshot.HungProcessCount > 0)
            {
                PerformanceSummaryRisk = RiskLevel.Critical;
                PerformanceSummaryDetail =
                    $"Low C: drive space ({_healthSnapshot.SystemDriveFreePercent:0.1}% free) and {_healthSnapshot.HungProcessCount} hung app(s) detected";
            }
            else if (_healthSnapshot.IsLowDiskSpaceWarning)
            {
                PerformanceSummaryRisk = _healthSnapshot.SystemDriveFreePercent < 5.0 || _healthSnapshot.SystemDriveFreeGb < 5.0
                    ? RiskLevel.Critical
                    : RiskLevel.Caution;
                PerformanceSummaryDetail =
                    $"Low C: drive space: {_healthSnapshot.SystemDriveFreeGb:0.1} GB ({_healthSnapshot.SystemDriveFreePercent:0.1}%) free";
            }
            else if (_healthSnapshot.HungProcessCount > 0)
            {
                PerformanceSummaryRisk = RiskLevel.Caution;
                PerformanceSummaryDetail = $"{_healthSnapshot.HungProcessCount} not responding app(s) detected";
            }
            else
            {
                PerformanceSummaryRisk = RiskLevel.Safe;
                PerformanceSummaryDetail = $"C: drive healthy ({_healthSnapshot.SystemDriveFreePercent:0.1}% free) and 0 hung apps";
            }
        }

        OnPropertyChanged(nameof(HasAnyCleanableItems));
    }
}
