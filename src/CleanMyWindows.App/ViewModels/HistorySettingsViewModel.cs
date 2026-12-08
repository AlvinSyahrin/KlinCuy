using System.Collections.ObjectModel;
using System.Diagnostics;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class HistorySettingsViewModel : PageViewModelBase
{
    private const string CurrentReleaseSummary =
        "What's new in v1.2.0:\n" +
        "- Unified Ocean Dark & Frost Light frosted glass surfaces with Azure-Cyan primary buttons across all pages\n" +
        "- Custom 3D icons across all 12 navigation items and empty state hero cards\n" +
        "- Always-visible release notes right below Check for Updates\n" +
        "- Streamlined local Windows cleaning (Gmail Cleaner removed)";

    private readonly AppSettingsService _settingsService;
    private readonly ISecretStore _secretStore;
    private readonly DialogService _dialogService;
    private readonly IAppUpdateService _updateService;
    private readonly object _updateCtsLock = new();
    private CancellationTokenSource? _updateCts;
    private AppUpdateInfo? _latestUpdate;

    public HistorySettingsViewModel(
        ISafetyGuard safetyGuard,
        AppSettingsService settingsService,
        ISecretStore secretStore,
        DialogService dialogService,
        IAppUpdateService updateService)
        : base(safetyGuard)
    {
        _settingsService = settingsService;
        _secretStore = secretStore;
        _dialogService = dialogService;
        _updateService = updateService;

        _selectedThemeTag = ThemeToTag(_settingsService.CurrentTheme);
        _dryRunToggle = SafetyGuard.IsDryRun;
        _settingsService.ThemeChanged += OnSettingsThemeChanged;
    }

    private static string ThemeToTag(ElementTheme theme) => theme switch
    {
        ElementTheme.Light => "Light",
        ElementTheme.Dark => "Dark",
        _ => "System",
    };

    private void OnSettingsThemeChanged(object? sender, ElementTheme theme)
    {
        RunOnUiThread(() =>
        {
            string tag = ThemeToTag(theme);
            if (!string.Equals(SelectedThemeTag, tag, StringComparison.Ordinal))
            {
                SelectedThemeTag = tag;
            }
        });
    }

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        if (DryRunToggle != isDryRun)
        {
            DryRunToggle = isDryRun;
        }
    }

    public override void Dispose()
    {
        _settingsService.ThemeChanged -= OnSettingsThemeChanged;
        CancelAndDisposeUpdateCts();
        base.Dispose();
    }

    public ObservableCollection<BackupRecord> Backups { get; } = new();
    public ObservableCollection<QuarantineRecord> QuarantineItems { get; } = new();

    [ObservableProperty]
    private string _selectedThemeTag = "System";

    [ObservableProperty]
    private bool _dryRunToggle = true;

    [ObservableProperty]
    private string _virusTotalApiKey = string.Empty;

    [ObservableProperty]
    private string _virusTotalStatusText = "No VirusTotal API key saved.";

    public string CurrentVersionDisplay => $"Current version: v{_updateService.CurrentVersion.TrimStart('v', 'V')}";

    [ObservableProperty]
    private string _updateStatusMessage = "Click Check for Updates to check GitHub Releases for a newer version.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallUpdateCommand))]
    [NotifyPropertyChangedFor(nameof(ReleaseNotesDisplay))]
    [NotifyPropertyChangedFor(nameof(ReleaseNotesTitle))]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallUpdateCommand))]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallUpdateCommand))]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    private double _updateProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReleaseNotesDisplay))]
    private string _releaseNotesPreview = string.Empty;

    public string ReleaseNotesTitle =>
        IsUpdateAvailable && _latestUpdate is not null && !string.IsNullOrWhiteSpace(_latestUpdate.LatestVersion)
            ? $"Release notes (v{_latestUpdate.LatestVersion.TrimStart('v', 'V')})"
            : $"Release notes (v{_updateService.CurrentVersion.TrimStart('v', 'V')})";

    public string ReleaseNotesDisplay =>
        IsUpdateAvailable
            ? (string.IsNullOrWhiteSpace(ReleaseNotesPreview)
                ? "Release notes were not included for this release. Open GitHub Releases for full details."
                : ReleaseNotesPreview)
            : CurrentReleaseSummary;

    [ObservableProperty]
    private string _releasesPageUrl = AppUpdateService.FallbackReleasesUrl;

    private bool CanCheckForUpdates => !IsCheckingForUpdates && !IsDownloadingUpdate;

    private bool CanDownloadAndInstall => IsUpdateAvailable && !IsCheckingForUpdates && !IsDownloadingUpdate && _latestUpdate is not null;

    public bool HasNoBackups => Backups.Count == 0;
    public bool HasNoQuarantineItems => QuarantineItems.Count == 0;

    public void ApplyUpdateInfo(AppUpdateInfo info)
    {
        RunOnUiThread(() =>
        {
            _latestUpdate = info;
            if (!string.IsNullOrWhiteSpace(info.HtmlUrl))
            {
                ReleasesPageUrl = info.HtmlUrl;
            }

            if (!string.IsNullOrWhiteSpace(info.ErrorMessage))
            {
                IsUpdateAvailable = false;
                ReleaseNotesPreview = string.Empty;
                UpdateStatusMessage = info.ErrorMessage;
                return;
            }

            string latestDisplay = info.LatestVersion.TrimStart('v', 'V');
            string currentDisplay = _updateService.CurrentVersion.TrimStart('v', 'V');
            IsUpdateAvailable = info.IsUpdateAvailable;

            if (info.IsUpdateAvailable)
            {
                UpdateStatusMessage = string.IsNullOrWhiteSpace(info.ZipDownloadUrl)
                    ? $"Version v{latestDisplay} is available on GitHub Releases (portable zip asset not found)."
                    : $"Version v{latestDisplay} is available (installed: v{currentDisplay}).";
                ReleaseNotesPreview = FormatReleaseNotesPreview(info.ReleaseNotes);
            }
            else
            {
                UpdateStatusMessage = $"You are up to date (v{currentDisplay}).";
                ReleaseNotesPreview = string.Empty;
            }

            DownloadAndInstallUpdateCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ReleaseNotesTitle));
            OnPropertyChanged(nameof(ReleaseNotesDisplay));
        });
    }

    private static string FormatReleaseNotesPreview(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return string.Empty;
        }

        string trimmed = notes.Trim();
        return trimmed.Length > 1000 ? trimmed[..997] + "..." : trimmed;
    }

    private CancellationTokenSource BeginUpdateCts()
    {
        lock (_updateCtsLock)
        {
            CancelAndDisposeUpdateCtsLocked();
            var cts = new CancellationTokenSource();
            _updateCts = cts;
            return cts;
        }
    }

    private void CompleteUpdateCts(CancellationTokenSource cts)
    {
        lock (_updateCtsLock)
        {
            if (ReferenceEquals(_updateCts, cts))
            {
                _updateCts = null;
            }
            cts.Dispose();
        }
    }

    private void CancelAndDisposeUpdateCts()
    {
        lock (_updateCtsLock)
        {
            CancelAndDisposeUpdateCtsLocked();
        }
    }

    private void CancelAndDisposeUpdateCtsLocked()
    {
        if (_updateCts is not null)
        {
            try
            {
                if (!_updateCts.IsCancellationRequested)
                {
                    _updateCts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            _updateCts.Dispose();
            _updateCts = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        var cts = BeginUpdateCts();
        IsCheckingForUpdates = true;
        UpdateStatusMessage = "Checking GitHub Releases for updates...";

        try
        {
            AppUpdateInfo info = await _updateService.CheckForUpdatesAsync(cts.Token);
            ApplyUpdateInfo(info);
        }
        catch (OperationCanceledException)
        {
            UpdateStatusMessage = "Update check was canceled.";
        }
        catch (Exception ex)
        {
            IsUpdateAvailable = false;
            UpdateStatusMessage = $"Could not check for updates: {ex.Message}";
        }
        finally
        {
            CompleteUpdateCts(cts);
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall))]
    private async Task DownloadAndInstallUpdateAsync()
    {
        if (_latestUpdate is null || !_latestUpdate.IsUpdateAvailable)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_latestUpdate.ZipDownloadUrl))
        {
            UpdateStatusMessage = "No downloadable zip package found for this release. Open GitHub Releases to download manually.";
            return;
        }

        var cts = BeginUpdateCts();
        IsDownloadingUpdate = true;
        UpdateProgress = 0;
        string targetVersion = _latestUpdate.LatestVersion.TrimStart('v', 'V');
        UpdateStatusMessage = $"Downloading KlinCuy v{targetVersion}...";

        try
        {
            var progress = new Progress<double>(pct =>
            {
                RunOnUiThread(() =>
                {
                    double clamped = Math.Clamp(pct, 0, 100);
                    UpdateProgress = clamped;
                    if (clamped < 90)
                    {
                        UpdateStatusMessage = $"Downloading KlinCuy v{targetVersion}... {clamped:0}%";
                    }
                    else if (clamped < 97)
                    {
                        UpdateStatusMessage = "Verifying SHA-256 checksum and extracting update...";
                    }
                    else
                    {
                        UpdateStatusMessage = "Launching updater and restarting KlinCuy...";
                    }
                });
            });

            var (success, message) = await _updateService.DownloadAndLaunchUpdaterAsync(_latestUpdate, progress, cts.Token);
            UpdateStatusMessage = message;

            if (success)
            {
                UpdateProgress = 100;
                RunOnUiThread(() => Application.Current.Exit());
            }
            else
            {
                HasResultBanner = true;
                ResultBannerTitle = "Update failed";
                ResultBannerMessage = message;
                IsResultError = true;
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatusMessage = "Update download was canceled.";
        }
        catch (Exception ex)
        {
            UpdateStatusMessage = $"Update failed: {ex.Message}";
            HasResultBanner = true;
            ResultBannerTitle = "Update failed";
            ResultBannerMessage = ex.Message;
            IsResultError = true;
        }
        finally
        {
            CompleteUpdateCts(cts);
            IsDownloadingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenGitHubReleases()
    {
        string targetUrl = string.IsNullOrWhiteSpace(ReleasesPageUrl)
            ? AppUpdateService.FallbackReleasesUrl
            : ReleasesPageUrl;

        if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = AppUpdateService.FallbackReleasesUrl;
        }

        try
        {
            using var proc = Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogWarning($"Could not open GitHub Releases URL: {ex.Message}");
            HasResultBanner = true;
            ResultBannerTitle = "Could not open browser";
            ResultBannerMessage = $"Open {targetUrl} manually in your browser.";
            IsResultError = true;
        }
    }

    partial void OnDryRunToggleChanged(bool value)
    {
        if (SafetyGuard.IsDryRun != value)
        {
            SafetyGuard.IsDryRun = value;
        }
    }

    public void SetThemeTag(string tag)
    {
        SelectedThemeTag = tag;
        var theme = tag switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        _settingsService.SetTheme(theme);
    }

    [RelayCommand]
    public async Task LoadAllAsync()
    {
        var ct = BeginOperation("Loading backups and quarantine vault...", "Reading local history records...");
        try
        {
            var vtKey = await _secretStore.LoadAsync(SecretNames.VirusTotalApiKey, ct);
            VirusTotalApiKey = vtKey ?? string.Empty;
            VirusTotalStatusText = string.IsNullOrWhiteSpace(vtKey)
                ? "No VirusTotal API key saved."
                : "VirusTotal API key is saved and encrypted with Windows DPAPI.";

            var backups = await SafetyGuard.GetBackupRecordsAsync(ct);
            Backups.Clear();
            foreach (var b in backups.OrderByDescending(x => x.CreatedAt))
            {
                Backups.Add(b);
            }

            var quarantine = await SafetyGuard.GetQuarantineRecordsAsync(ct);
            QuarantineItems.Clear();
            foreach (var q in quarantine.OrderByDescending(x => x.QuarantinedAt))
            {
                QuarantineItems.Add(q);
            }

            OnPropertyChanged(nameof(HasNoBackups));
            OnPropertyChanged(nameof(HasNoQuarantineItems));
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Failed to load settings data: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SaveVirusTotalKeyAsync()
    {
        if (string.IsNullOrWhiteSpace(VirusTotalApiKey))
        {
            VirusTotalStatusText = "Enter a VirusTotal API key before saving.";
            return;
        }

        await _secretStore.SaveAsync(SecretNames.VirusTotalApiKey, VirusTotalApiKey.Trim());
        VirusTotalStatusText = "VirusTotal API key saved and encrypted with Windows DPAPI.";
    }

    [RelayCommand]
    private void ClearVirusTotalKey()
    {
        _secretStore.Delete(SecretNames.VirusTotalApiKey);
        VirusTotalApiKey = string.Empty;
        VirusTotalStatusText = "VirusTotal API key removed.";
    }

    [RelayCommand]
    private async Task CreateRestorePointAsync()
    {
        bool ok = await SafetyGuard.CreateRestorePointAsync("KlinCuy manual checkpoint");
        HasResultBanner = true;
        ResultBannerTitle = ok ? "Restore point status" : "Restore point unavailable";
        ResultBannerMessage = ok
            ? (IsDryRun ? "Dry-Run simulated System Restore point creation." : "System Restore point created.")
            : "Could not create a System Restore point (requires Administrator privileges and System Protection enabled).";
        IsResultError = !ok;
    }

    [RelayCommand]
    private async Task RestoreBackupAsync(BackupRecord? record)
    {
        if (record is null) return;

        if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Restore registry backup",
                $"Import '{record.BackupFilePath}' back into the Windows Registry ({record.Source})?",
                "Restore backup",
                "Cancel");
            if (!ok) return;
        }

        bool restored = await SafetyGuard.RestoreRegistryBackupAsync(record);
        HasResultBanner = true;
        ResultBannerTitle = restored ? "Registry backup restored" : "Restore failed";
        ResultBannerMessage = restored
            ? (IsDryRun ? $"Dry-Run verified backup exists for {record.Source}." : $"Imported {record.Source} from backup.")
            : $"Could not import backup '{record.BackupFilePath}'.";
        IsResultError = !restored;
    }

    [RelayCommand]
    private async Task RestoreQuarantinedAsync(QuarantineRecord? record)
    {
        if (record is null) return;

        if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Restore quarantined file",
                $"Move '{record.OriginalPath}' out of quarantine back to its original folder?",
                "Restore file",
                "Cancel");
            if (!ok) return;
        }

        bool restored = await SafetyGuard.RestoreQuarantinedFileAsync(record);
        if (restored && !IsDryRun)
        {
            QuarantineItems.Remove(record);
            OnPropertyChanged(nameof(HasNoQuarantineItems));
        }

        HasResultBanner = true;
        ResultBannerTitle = restored ? "File restored" : "Restore failed";
        ResultBannerMessage = restored
            ? $"Restored {record.OriginalPath}."
            : $"Could not restore {record.OriginalPath} (check if a file already exists there).";
        IsResultError = !restored;
    }

    [RelayCommand]
    private async Task DeleteQuarantinedAsync(QuarantineRecord? record)
    {
        if (record is null) return;

        if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Delete quarantined file permanently",
                $"Permanently delete '{record.OriginalPath}' from quarantine? This cannot be undone.",
                "Delete permanently",
                "Cancel");
            if (!ok) return;
        }

        bool deleted = await SafetyGuard.DeleteQuarantinedFileAsync(record);
        if (deleted && !IsDryRun)
        {
            QuarantineItems.Remove(record);
            OnPropertyChanged(nameof(HasNoQuarantineItems));
        }

        HasResultBanner = true;
        ResultBannerTitle = deleted ? "Quarantined item deleted" : "Delete failed";
        ResultBannerMessage = deleted
            ? $"Deleted quarantined copy of {record.OriginalPath}."
            : "Could not delete quarantined item.";
        IsResultError = !deleted;
    }
}
