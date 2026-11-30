using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class ContextMenuViewModel : PageViewModelBase
{
    private readonly IContextMenuService _service;
    private readonly DialogService _dialogService;
    private List<ContextMenuEntry> _allEntries = new();

    public ContextMenuViewModel(
        ISafetyGuard safetyGuard,
        IContextMenuService service,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _service = service;
        _dialogService = dialogService;
    }

    public ObservableCollection<ContextMenuEntry> FilteredEntries { get; } = new();

    [ObservableProperty]
    private string _scopeFilter = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private int _totalCount;

    partial void OnScopeFilterChanged(string value) => ApplyFilter();
    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var ct = BeginOperation("Scanning Context Menu handlers...", "Reading shell verbs and shellex COM handlers from registry...");
        try
        {
            var entries = await _service.GetEntriesAsync(ct);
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
            FinishError($"Failed to read context menu entries: {ex.Message}");
        }
    }

    public async Task SetEntryEnabledAsync(ContextMenuEntry entry, bool enabled)
    {
        if (entry.Risk == RiskLevel.Critical)
        {
            if (!await _dialogService.ConfirmCriticalItemsAsync(
                enabled ? "Enable context menu entry" : "Disable context menu entry",
                new[] { entry.Name },
                IsDryRun))
            {
                return;
            }
        }

        try
        {
            var result = await _service.SetEnabledAsync(entry, enabled);
            if (result.Success && !result.WasDryRun)
            {
                RunOnUiThread(() => entry.IsEnabled = enabled);
            }
            ShowResultBanner(result, enabled ? "Enabled entry" : "Disabled entry", enabled ? "Would enable entry" : "Would disable entry");
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, ex.Message));
        }
    }

    [RelayCommand]
    private async Task RemoveEntryAsync(ContextMenuEntry? entry)
    {
        if (entry is null) return;

        if (entry.Risk == RiskLevel.Critical)
        {
            if (!await _dialogService.ConfirmCriticalItemsAsync("Delete context menu key", new[] { entry.Name }, IsDryRun))
            {
                return;
            }
        }
        else if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Delete context menu entry",
                $"Export a .reg backup and delete '{entry.Name}' ({entry.RegistryPath})?",
                "Backup and delete",
                "Cancel");
            if (!ok) return;
        }

        try
        {
            var result = await _service.RemoveAsync(entry);
            if (result.Success && !result.WasDryRun)
            {
                _allEntries.Remove(entry);
                ApplyFilter();
            }
            ShowResultBanner(result, "Deleted with .reg backup", "Would backup and delete");
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, ex.Message));
        }
    }

    private void ApplyFilter()
    {
        FilteredEntries.Clear();
        IEnumerable<ContextMenuEntry> query = _allEntries;

        if (!string.Equals(ScopeFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => string.Equals(e.Scope.ToString(), ScopeFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            query = query.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.RegistryPath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (e.DllPath?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        foreach (var item in query)
        {
            FilteredEntries.Add(item);
        }

        TotalCount = FilteredEntries.Count;
    }
}
