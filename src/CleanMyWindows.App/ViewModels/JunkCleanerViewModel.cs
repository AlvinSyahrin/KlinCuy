using System.Collections.ObjectModel;
using System.ComponentModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class JunkCategoryGroup : ObservableObject, IDisposable
{
    private readonly Action _selectionChangedCallback;

    public JunkCategoryGroup(string category, IEnumerable<ScanItem> items, Action selectionChangedCallback)
    {
        Category = category;
        _selectionChangedCallback = selectionChangedCallback;
        Items = new ObservableCollection<ScanItem>(items);
        foreach (var item in Items)
        {
            item.PropertyChanged += OnItemPropertyChanged;
        }
        RefreshCounts();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ScanItem.IsSelected))
        {
            RefreshCounts();
            _selectionChangedCallback();
        }
    }

    public void Dispose()
    {
        foreach (var item in Items)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    public string Category { get; }
    public ObservableCollection<ScanItem> Items { get; }

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private long _selectedBytes;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    public bool IsAllSelected
    {
        get => Items.Count > 0 && Items.All(i => i.IsSelected);
        set
        {
            foreach (var item in Items)
            {
                if (item.Risk == RiskLevel.Critical && value) continue;
                item.IsSelected = value;
            }
            RefreshCounts();
        }
    }

    public void RefreshCounts()
    {
        SelectedCount = Items.Count(i => i.IsSelected);
        SelectedBytes = Items.Where(i => i.IsSelected).Sum(i => i.SizeBytes);
        long totalBytes = Items.Sum(i => i.SizeBytes);
        SummaryText = $"{SelectedCount}/{Items.Count} selected, {ByteSize.Format(SelectedBytes)} of {ByteSize.Format(totalBytes)}";
        OnPropertyChanged(nameof(IsAllSelected));
    }
}

public sealed partial class JunkCleanerViewModel : PageViewModelBase
{
    private readonly IJunkCleanerService _junkService;
    private readonly DialogService _dialogService;
    private List<ScanItem> _allItems = new();

    public JunkCleanerViewModel(
        ISafetyGuard safetyGuard,
        IJunkCleanerService junkService,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _junkService = junkService;
        _dialogService = dialogService;
    }

    public ObservableCollection<JunkCategoryGroup> Groups { get; } = new();

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private int _totalItemsCount;

    [ObservableProperty]
    private string _totalSizeText = "0 B";

    [ObservableProperty]
    private int _selectedItemsCount;

    [ObservableProperty]
    private string _selectedSizeText = "0 B";

    [ObservableProperty]
    private int _categoryCount;

    public bool HasSelection => SelectedItemsCount > 0;

    partial void OnSearchQueryChanged(string value) => RebuildGroups();

    [RelayCommand]
    public async Task ScanAsync()
    {
        var ct = BeginOperation("Scanning junk and caches...", "Inspecting Windows temp folders, browser caches, and app leftovers...");
        try
        {
            var items = await _junkService.ScanAsync(CreateProgressReporter(), ct);
            _allItems = items.ToList();
            RebuildGroups();
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(_allItems.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Failed to scan junk locations: {ex.Message}");
        }
    }

    [RelayCommand]
    private void SelectSafeOnly()
    {
        foreach (var item in _allItems)
        {
            item.IsSelected = item.Risk == RiskLevel.Safe;
        }
        UpdateTotals();
    }

    [RelayCommand]
    private void DeselectAll()
    {
        foreach (var item in _allItems)
        {
            item.IsSelected = false;
        }
        UpdateTotals();
    }

    [RelayCommand]
    private async Task CleanAsync()
    {
        var selected = _allItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) return;

        var criticalNames = selected
            .Where(i => i.Risk == RiskLevel.Critical)
            .Select(i => i.Name)
            .ToList();

        if (!await _dialogService.ConfirmCriticalItemsAsync(CleanActionLabel, criticalNames, IsDryRun))
        {
            return;
        }

        if (!IsDryRun)
        {
            long bytes = selected.Sum(i => i.SizeBytes);
            bool ok = await _dialogService.ConfirmAsync(
                "Confirm junk cleanup",
                $"Clean {selected.Count} item(s) totaling {ByteSize.Format(bytes)}?",
                "Clean now",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating junk cleanup..." : "Cleaning junk...", "Removing selected items safely...");
        try
        {
            var result = await _junkService.CleanAsync(selected, CreateProgressReporter(), ct);
            if (!IsDryRun)
            {
                _allItems.RemoveAll(i => i.IsSelected);
                RebuildGroups();
            }
            FinishReady();
            ShowResultBanner(result, "Junk cleaned", "Would clean");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Junk cleanup failed: {ex.Message}");
        }
    }

    private void RebuildGroups()
    {
        ClearGroups();
        IEnumerable<ScanItem> filtered = _allItems;
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            filtered = filtered.Where(i =>
                i.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Path.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var grouped = filtered
            .GroupBy(i => string.IsNullOrWhiteSpace(i.Category) ? "Other" : i.Category)
            .OrderByDescending(g => g.Sum(x => x.SizeBytes));

        foreach (var g in grouped)
        {
            Groups.Add(new JunkCategoryGroup(g.Key, g.OrderByDescending(x => x.SizeBytes), UpdateTotals));
        }

        CategoryCount = Groups.Count;
        UpdateTotals();
    }

    private void ClearGroups()
    {
        foreach (var group in Groups)
        {
            group.Dispose();
        }
        Groups.Clear();
    }

    public override void Dispose()
    {
        ClearGroups();
        base.Dispose();
    }

    private void UpdateTotals()
    {
        TotalItemsCount = _allItems.Count;
        TotalSizeText = ByteSize.Format(_allItems.Sum(i => i.SizeBytes));
        SelectedItemsCount = _allItems.Count(i => i.IsSelected);
        SelectedSizeText = ByteSize.Format(_allItems.Where(i => i.IsSelected).Sum(i => i.SizeBytes));
        OnPropertyChanged(nameof(HasSelection));
    }
}
