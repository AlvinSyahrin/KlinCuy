using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class AutostartViewModel : PageViewModelBase
{
    private readonly IAutostartService _autostartService;
    private readonly DialogService _dialogService;
    private List<StartupEntry> _allEntries = new();

    public AutostartViewModel(
        ISafetyGuard safetyGuard,
        IAutostartService autostartService,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _autostartService = autostartService;
        _dialogService = dialogService;
    }

    public ObservableCollection<StartupEntry> FilteredEntries { get; } = new();

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _impactFilter = "All";

    [ObservableProperty]
    private int _enabledCount;

    [ObservableProperty]
    private int _totalCount;

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnImpactFilterChanged(string value) => ApplyFilter();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var ct = BeginOperation("Loading startup programs...", "Reading Run keys, Startup folders, and logon tasks...");
        try
        {
            var entries = await _autostartService.GetEntriesAsync(ct);
            _allEntries = entries.ToList();
            ApplyFilter();
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(_allEntries.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Could not load startup entries: {ex.Message}");
        }
    }

    public async Task SetEntryEnabledAsync(StartupEntry entry, bool enabled)
    {
        if (entry.Risk == RiskLevel.Critical)
        {
            bool confirmed = await _dialogService.ConfirmCriticalItemsAsync(
                enabled ? "Enable startup entry" : "Disable startup entry",
                new[] { entry.Name },
                IsDryRun);
            if (!confirmed) return;
        }

        try
        {
            var result = await _autostartService.SetEnabledAsync(entry, enabled);
            if (result.Success && !result.WasDryRun)
            {
                RunOnUiThread(() => entry.IsEnabled = enabled);
            }
            UpdateCounts();
            ShowResultBanner(result, enabled ? "Enabled startup entry" : "Disabled startup entry", enabled ? "Would enable" : "Would disable");
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, ex.Message));
        }
    }

    [RelayCommand]
    private async Task RemoveEntryAsync(StartupEntry? entry)
    {
        if (entry is null) return;

        if (entry.Risk == RiskLevel.Critical)
        {
            if (!await _dialogService.ConfirmCriticalItemsAsync("Remove startup entry", new[] { entry.Name }, IsDryRun))
            {
                return;
            }
        }
        else if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Remove startup entry",
                $"Remove '{entry.Name}' from {entry.Location}? A registry backup will be created first if applicable.",
                "Remove entry",
                "Cancel");
            if (!ok) return;
        }

        try
        {
            var result = await _autostartService.RemoveAsync(entry);
            if (result.Success && !result.WasDryRun)
            {
                _allEntries.Remove(entry);
                ApplyFilter();
            }
            ShowResultBanner(result, "Removed startup entry", "Would remove startup entry");
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, ex.Message));
        }
    }

    private void ApplyFilter()
    {
        FilteredEntries.Clear();
        IEnumerable<StartupEntry> query = _allEntries;

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            query = query.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Command.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.Equals(ImpactFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => string.Equals(e.Impact.ToString(), ImpactFilter, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var entry in query)
        {
            FilteredEntries.Add(entry);
        }

        UpdateCounts();
    }

    private void UpdateCounts()
    {
        TotalCount = _allEntries.Count;
        EnabledCount = _allEntries.Count(e => e.IsEnabled);
    }
}
