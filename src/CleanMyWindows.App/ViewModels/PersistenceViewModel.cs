using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class PersistenceViewModel : PageViewModelBase
{
    private readonly IPersistenceDetectorService _service;
    private readonly DialogService _dialogService;

    public PersistenceViewModel(
        ISafetyGuard safetyGuard,
        IPersistenceDetectorService service,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _service = service;
        _dialogService = dialogService;
    }

    public ObservableCollection<PersistenceEntry> Entries { get; } = new();

    [ObservableProperty]
    private int _selectedCount;

    public bool HasSelection => SelectedCount > 0;

    public bool HasNoEntries => Entries.Count == 0;

    public string RemoveButtonLabel => IsDryRun ? "Simulate removal (.reg backup)" : "Remove selected (.reg backup)";

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        OnPropertyChanged(nameof(RemoveButtonLabel));
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        var ct = BeginOperation("Auditing Windows persistence locations...", "Checking Winlogon, IFEO, AppInit_DLLs, WMI, and unsigned autoruns...");
        try
        {
            var findings = await _service.ScanAsync(CreateProgressReporter(), ct);
            Entries.Clear();
            foreach (var entry in findings)
            {
                entry.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PersistenceEntry.IsSelected)) RefreshSelectionCount();
                };
                Entries.Add(entry);
            }
            RefreshSelectionCount();
            OnPropertyChanged(nameof(HasNoEntries));
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(Entries.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Persistence audit failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task RemoveSelectedAsync()
    {
        var selected = Entries.Where(e => e.IsSelected).ToList();
        if (selected.Count == 0) return;

        var criticalNames = selected.Where(s => s.Risk == RiskLevel.Critical).Select(s => s.Name).ToList();
        if (!await _dialogService.ConfirmCriticalItemsAsync(RemoveButtonLabel, criticalNames, IsDryRun))
        {
            return;
        }

        if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Neutralize persistence entries",
                $"This creates a .reg backup and neutralizes {selected.Count} selected persistence entry/entries (and quarantines referenced files where applicable).",
                "Backup and remove",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating persistence removal..." : "Neutralizing persistence entries...", "Backing up registry keys...");
        try
        {
            var result = await _service.RemoveAsync(selected, ct);
            if (!IsDryRun)
            {
                foreach (var item in selected) Entries.Remove(item);
            }
            RefreshSelectionCount();
            OnPropertyChanged(nameof(HasNoEntries));
            FinishReady();
            ShowResultBanner(result, "Removed with backup", "Would backup and remove");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Persistence removal failed: {ex.Message}");
        }
    }

    private void RefreshSelectionCount()
    {
        SelectedCount = Entries.Count(e => e.IsSelected);
        OnPropertyChanged(nameof(HasSelection));
    }
}
