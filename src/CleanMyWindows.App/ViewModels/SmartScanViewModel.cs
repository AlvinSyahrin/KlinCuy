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
    private readonly ILargeAndDuplicatesService _largeAndDuplicatesService;
    private readonly IGmailCleanerService _gmailCleanerService;
    private readonly NavigationService _navigationService;
    private readonly DialogService _dialogService;

    private List<ScanItem> _junkItems = new();
    private List<ScanItem> _threatItems = new();
    private List<StartupEntry> _startupEntries = new();
    private List<ScanItem> _clutterItems = new();
    private SystemHealthSnapshot? _healthSnapshot;

    public SmartScanViewModel(
        ISafetyGuard safetyGuard,
        IJunkCleanerService junkService,
        IMalwareScannerService malwareService,
        IAutostartService autostartService,
        IPerformanceOptimizerService performanceService,
        ILargeAndDuplicatesService largeAndDuplicatesService,
        IGmailCleanerService gmailCleanerService,
        NavigationService navigationService,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _junkService = junkService;
        _malwareService = malwareService;
        _autostartService = autostartService;
        _performanceService = performanceService;
        _largeAndDuplicatesService = largeAndDuplicatesService;
        _gmailCleanerService = gmailCleanerService;
        _navigationService = navigationService;
        _dialogService = dialogService;
    }

    // 5 Smart Care Module Selection Checkboxes
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCleanableItems))]
    [NotifyPropertyChangedFor(nameof(CanRunSmartCare))]
    private bool _includeJunk = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCleanableItems))]
    [NotifyPropertyChangedFor(nameof(CanRunSmartCare))]
    private bool _includeMalware = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCleanableItems))]
    [NotifyPropertyChangedFor(nameof(CanRunSmartCare))]
    private bool _includePerformance = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCleanableItems))]
    [NotifyPropertyChangedFor(nameof(CanRunSmartCare))]
    private bool _includeStartup = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyCleanableItems))]
    [NotifyPropertyChangedFor(nameof(CanRunSmartCare))]
    private bool _includeClutter = true;

    // Live Active Scanning Progress Properties
    [ObservableProperty]
    private string _activeScanStageTitle = "Checking system health & caches...";

    [ObservableProperty]
    private string _cleanupScanStatus = "Waiting...";

    [ObservableProperty]
    private string _protectionScanStatus = "Waiting...";

    [ObservableProperty]
    private string _performanceScanStatus = "Waiting...";

    [ObservableProperty]
    private string _startupScanStatus = "Waiting...";

    [ObservableProperty]
    private string _clutterScanStatus = "Waiting...";

    // Cleanup Card Properties
    [ObservableProperty]
    private int _junkCount;

    [ObservableProperty]
    private long _junkBytes;

    [ObservableProperty]
    private string _junkFormattedSize = "0 B";

    [ObservableProperty]
    private string _junkHeadline = "0 B of junk";

    [ObservableProperty]
    private string _junkSubLabel = "to clean";

    // Protection Card Properties
    [ObservableProperty]
    private int _threatCount;

    [ObservableProperty]
    private bool _isDefenderAvailable = true;

    [ObservableProperty]
    private string _protectionHeadline = "0 threats";

    [ObservableProperty]
    private RiskLevel _malwareSummaryRisk = RiskLevel.Safe;

    [ObservableProperty]
    private string _malwareSummaryDetail = "No threats detected";

    // Performance Card Properties
    [ObservableProperty]
    private string _performanceHeadline = "0.0 GB free";

    [ObservableProperty]
    private RiskLevel _performanceSummaryRisk = RiskLevel.Safe;

    [ObservableProperty]
    private string _performanceSummaryDetail = "No hung apps or low C: drive warnings";

    [ObservableProperty]
    private string _performanceMetricsCaption = "EcoQoS, DNS flush & RAM check";

    // Applications & Startup Card Properties
    [ObservableProperty]
    private int _startupEnabledCount;

    [ObservableProperty]
    private int _startupHighImpactCount;

    [ObservableProperty]
    private string _startupHeadline = "0 startup apps";

    [ObservableProperty]
    private string _startupSubLabel = "to optimize";

    // My Clutter & Gmail Card Properties
    [ObservableProperty]
    private int _clutterCount;

    [ObservableProperty]
    private long _clutterBytes;

    [ObservableProperty]
    private string _clutterFormattedSize = "0 B";

    [ObservableProperty]
    private string _clutterHeadline = "0 large files";

    [ObservableProperty]
    private string _clutterSubLabel = "duplicates & promo mail";

    public string CleanAndReviewLabel => IsDryRun ? "Simulate Run (Dry-Run)" : "Run Selected Tasks";

    public bool HasAnyCleanableItems =>
        (IncludeJunk && _junkItems.Any(i => i.IsSelected)) ||
        (IncludeMalware && _threatItems.Any(i => i.IsSelected)) ||
        IncludePerformance;

    public bool CanRunSmartCare =>
        IncludeJunk || IncludeMalware || IncludePerformance || IncludeStartup || IncludeClutter;

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        OnPropertyChanged(nameof(CleanAndReviewLabel));
    }

    [RelayCommand]
    private void StartOver()
    {
        HasResultBanner = false;
        VisualState = PageVisualState.Empty;
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        var ct = BeginOperation("Running Smart Care...", "Preparing all 5 system checks...");
        CleanupScanStatus = "Waiting...";
        ProtectionScanStatus = "Waiting...";
        PerformanceScanStatus = "Waiting...";
        StartupScanStatus = "Waiting...";
        ClutterScanStatus = "Waiting...";

        try
        {
            var progress = CreateProgressReporter();

            // Stage 1: Cleanup
            ActiveScanStageTitle = "Scanning junk & cache folders...";
            StatusMessage = "Checking Windows temp files, crash dumps, and browser caches...";
            CleanupScanStatus = "Scanning...";
            ProgressPercent = 10;
            IsProgressIndeterminate = false;
            var junk = await _junkService.ScanAsync(progress, ct);
            _junkItems = junk.ToList();
            JunkCount = _junkItems.Count;
            JunkBytes = _junkItems.Sum(i => i.SizeBytes);
            JunkFormattedSize = ByteSize.Format(JunkBytes);
            CleanupScanStatus = JunkBytes > 0 ? JunkFormattedSize : "Clean";

            // Stage 2: Protection
            ct.ThrowIfCancellationRequested();
            ActiveScanStageTitle = "Checking threats & persistence...";
            StatusMessage = "Checking Microsoft Defender and running quick scan...";
            ProtectionScanStatus = "Scanning...";
            ProgressPercent = 35;
            bool defenderOk = await _malwareService.IsDefenderAvailableAsync(ct);
            IReadOnlyList<ScanItem> threats = Array.Empty<ScanItem>();
            if (defenderOk)
            {
                threats = await _malwareService.ScanAsync(MalwareScanMode.Quick, null, progress, ct);
            }
            _threatItems = threats.ToList();
            ProtectionScanStatus = !defenderOk
                ? "Defender N/A"
                : (_threatItems.Count == 0 ? "Clean" : $"{_threatItems.Count} found");

            // Stage 3: Performance
            ct.ThrowIfCancellationRequested();
            ActiveScanStageTitle = "Analyzing performance & disk health...";
            StatusMessage = "Checking CPU, RAM, C: drive space, and hung apps...";
            PerformanceScanStatus = "Scanning...";
            ProgressPercent = 60;
            var health = await _performanceService.GetSystemHealthSnapshotAsync(ct);
            _healthSnapshot = health;
            PerformanceHeadline = $"{health.SystemDriveFreeGb:0.1} GB free";
            PerformanceScanStatus = health.HungProcessCount > 0 || health.IsLowDiskSpaceWarning
                ? "Attention"
                : "Healthy";

            // Stage 4: Applications & Startup
            ct.ThrowIfCancellationRequested();
            ActiveScanStageTitle = "Auditing applications & startup...";
            StatusMessage = "Checking enabled sign-in programs and startup impact...";
            StartupScanStatus = "Scanning...";
            ProgressPercent = 78;
            var startups = await _autostartService.GetEntriesAsync(ct);
            _startupEntries = startups.ToList();
            int enabledStartups = _startupEntries.Count(e => e.IsEnabled);
            StartupHeadline = enabledStartups == 1 ? "1 startup app" : $"{enabledStartups} startup apps";
            StartupScanStatus = $"{enabledStartups} enabled";

            // Stage 5: My Clutter & Gmail (fast Downloads large-file check + Gmail sign-in status)
            ct.ThrowIfCancellationRequested();
            ActiveScanStageTitle = "Checking Downloads clutter & Gmail...";
            StatusMessage = "Scanning Downloads for large files (>= 50 MB) and checking Gmail status...";
            ClutterScanStatus = "Scanning...";
            ProgressPercent = 90;
            var clutter = await ScanQuickClutterAsync(ct);
            _clutterItems = clutter;
            ClutterCount = _clutterItems.Count;
            ClutterBytes = _clutterItems.Sum(i => i.SizeBytes);
            ClutterFormattedSize = ByteSize.Format(ClutterBytes);
            ClutterScanStatus = ClutterCount > 0 ? $"{ClutterCount} large" : "Clean";

            ProgressPercent = 100;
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
            FinishError($"Smart Care scan could not finish: {ex.Message}");
        }
    }

    private async Task<List<ScanItem>> ScanQuickClutterAsync(CancellationToken ct)
    {
        try
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string downloads = Path.Combine(profile, "Downloads");
            if (!Directory.Exists(downloads))
            {
                return new List<ScanItem>();
            }

            var large = await _largeAndDuplicatesService.FindLargeFilesAsync(
                new[] { downloads },
                minSizeBytes: 50L * 1024 * 1024,
                maxResults: 50,
                progress: null,
                cancellationToken: ct);
            return large.ToList();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogWarning($"Smart Care quick clutter scan skipped: {ex.Message}");
            return new List<ScanItem>();
        }
    }

    [RelayCommand]
    private async Task CleanAndReviewAsync()
    {
        var selectedJunk = IncludeJunk ? _junkItems.Where(i => i.IsSelected).ToList() : new List<ScanItem>();
        var selectedThreats = IncludeMalware ? _threatItems.Where(i => i.IsSelected).ToList() : new List<ScanItem>();
        bool runPerformance = IncludePerformance;

        if (selectedJunk.Count == 0 && selectedThreats.Count == 0 && !runPerformance)
        {
            HasResultBanner = true;
            ResultBannerTitle = "Review modules ready";
            ResultBannerMessage = "No automatic junk cleanup or threat quarantine tasks are pending. Use Review on Startup or Clutter cards to inspect items individually.";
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
            string perfNote = runPerformance ? " and flush the DNS cache" : string.Empty;
            bool ok = await _dialogService.ConfirmAsync(
                "Confirm Smart Care run",
                $"This will move {selectedJunk.Count} junk item(s) ({ByteSize.Format(totalBytes)}) to the Recycle Bin or clean caches, quarantine {selectedThreats.Count} threat(s){perfNote}.",
                "Run now",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(
            IsDryRun ? "Simulating Smart Care run..." : "Running Smart Care tasks...",
            "Processing selected tasks safely...");
        ActiveScanStageTitle = IsDryRun ? "Simulating Smart Care tasks..." : "Applying safe cleanup & optimizations...";
        CleanupScanStatus = IncludeJunk ? "Running..." : "Skipped";
        ProtectionScanStatus = IncludeMalware ? "Running..." : "Skipped";
        PerformanceScanStatus = IncludePerformance ? "Running..." : "Skipped";
        StartupScanStatus = IncludeStartup ? "Review ready" : "Skipped";
        ClutterScanStatus = IncludeClutter ? "Review ready" : "Skipped";

        try
        {
            var combined = CleanResult.Empty(IsDryRun);
            IsProgressIndeterminate = false;

            if (selectedJunk.Count > 0)
            {
                ProgressPercent = 25;
                var junkRes = await _junkService.CleanAsync(selectedJunk, CreateProgressReporter(), ct);
                combined.Merge(junkRes);
                if (!IsDryRun)
                {
                    _junkItems.RemoveAll(i => i.IsSelected);
                }
                CleanupScanStatus = IsDryRun ? "Simulated" : "Cleaned";
            }
            else if (IncludeJunk)
            {
                CleanupScanStatus = "Nothing to clean";
            }

            if (selectedThreats.Count > 0)
            {
                ProgressPercent = 60;
                var threatRes = await _malwareService.QuarantineAsync(selectedThreats, ct);
                combined.Merge(threatRes);
                if (!IsDryRun)
                {
                    _threatItems.RemoveAll(i => i.IsSelected);
                }
                ProtectionScanStatus = IsDryRun ? "Simulated" : "Quarantined";
            }
            else if (IncludeMalware)
            {
                ProtectionScanStatus = "Clean";
            }

            if (runPerformance)
            {
                ProgressPercent = 85;
                StatusMessage = "Flushing DNS resolver cache...";
                var perfRes = await _performanceService.FlushDnsCacheAsync(ct);
                combined.Merge(perfRes);
                PerformanceScanStatus = IsDryRun ? "Simulated" : "Optimized";
            }

            ProgressPercent = 100;
            UpdateSummaries(IsDefenderAvailable);
            FinishReady();
            ShowResultBanner(combined, "Smart Care", "Would process");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Smart Care run failed: {ex.Message}");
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

    [RelayCommand]
    private void ReviewClutter() => _navigationService.NavigateTo("large-duplicates", drillIn: true);

    private void UpdateSummaries(bool defenderAvailable)
    {
        JunkCount = _junkItems.Count;
        JunkBytes = _junkItems.Sum(i => i.SizeBytes);
        JunkFormattedSize = ByteSize.Format(JunkBytes);
        JunkHeadline = JunkBytes > 0 ? $"{JunkFormattedSize} of junk" : "0 B of junk";
        JunkSubLabel = JunkCount > 0
            ? $"{JunkCount} item(s) to clean"
            : "System caches look clean";

        IsDefenderAvailable = defenderAvailable;
        ThreatCount = _threatItems.Count;
        if (!defenderAvailable)
        {
            ProtectionHeadline = "Check Defender";
            MalwareSummaryRisk = RiskLevel.Caution;
            MalwareSummaryDetail = "Microsoft Defender CLI was not detected";
        }
        else if (ThreatCount > 0)
        {
            ProtectionHeadline = ThreatCount == 1 ? "1 threat" : $"{ThreatCount} threats";
            MalwareSummaryRisk = RiskLevel.Critical;
            MalwareSummaryDetail = $"{ThreatCount} threat(s) to quarantine";
        }
        else
        {
            ProtectionHeadline = "0 threats";
            MalwareSummaryRisk = RiskLevel.Safe;
            MalwareSummaryDetail = "No threats detected in Quick Scan";
        }

        StartupEnabledCount = _startupEntries.Count(e => e.IsEnabled);
        StartupHighImpactCount = _startupEntries.Count(e => e.IsEnabled && e.Impact == StartupImpact.High);
        StartupHeadline = StartupEnabledCount == 1 ? "1 startup app" : $"{StartupEnabledCount} startup apps";
        StartupSubLabel = StartupHighImpactCount > 0
            ? $"{StartupHighImpactCount} high-impact to optimize"
            : "Enabled entries at Windows sign-in";

        ClutterCount = _clutterItems.Count;
        ClutterBytes = _clutterItems.Sum(i => i.SizeBytes);
        ClutterFormattedSize = ByteSize.Format(ClutterBytes);
        ClutterHeadline = ClutterCount == 1 ? "1 large file" : $"{ClutterCount} large files";
        string gmailNote = _gmailCleanerService.IsSignedIn
            ? $"Gmail ready ({_gmailCleanerService.AccountEmail})"
            : "duplicates & promo mail";
        ClutterSubLabel = ClutterCount > 0
            ? $"{ClutterFormattedSize} in Downloads | {gmailNote}"
            : gmailNote;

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
                    $"Low C: drive space ({_healthSnapshot.SystemDriveFreePercent:0.1}% free) and {_healthSnapshot.HungProcessCount} hung app(s)";
            }
            else if (_healthSnapshot.IsLowDiskSpaceWarning)
            {
                PerformanceSummaryRisk = _healthSnapshot.SystemDriveFreePercent < 5.0 || _healthSnapshot.SystemDriveFreeGb < 5.0
                    ? RiskLevel.Critical
                    : RiskLevel.Caution;
                PerformanceSummaryDetail =
                    $"Low C: space: {_healthSnapshot.SystemDriveFreeGb:0.1} GB ({_healthSnapshot.SystemDriveFreePercent:0.1}%) free";
            }
            else if (_healthSnapshot.HungProcessCount > 0)
            {
                PerformanceSummaryRisk = RiskLevel.Caution;
                PerformanceSummaryDetail = $"{_healthSnapshot.HungProcessCount} not responding app(s) detected";
            }
            else
            {
                PerformanceSummaryRisk = RiskLevel.Safe;
                PerformanceSummaryDetail = $"C: healthy ({_healthSnapshot.SystemDriveFreePercent:0.1}% free) & DNS flush ready";
            }
        }

        OnPropertyChanged(nameof(HasAnyCleanableItems));
        OnPropertyChanged(nameof(CanRunSmartCare));
    }
}
