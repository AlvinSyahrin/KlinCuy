using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class HistorySettingsViewModel : PageViewModelBase
{
    private readonly AppSettingsService _settingsService;
    private readonly ISecretStore _secretStore;
    private readonly DialogService _dialogService;

    public HistorySettingsViewModel(
        ISafetyGuard safetyGuard,
        AppSettingsService settingsService,
        ISecretStore secretStore,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _settingsService = settingsService;
        _secretStore = secretStore;
        _dialogService = dialogService;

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

    public bool HasNoBackups => Backups.Count == 0;
    public bool HasNoQuarantineItems => QuarantineItems.Count == 0;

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
