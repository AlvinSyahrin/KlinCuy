using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class TasksServicesViewModel : PageViewModelBase
{
    private readonly ITasksAndServicesService _service;
    private readonly DialogService _dialogService;
    private List<TaskOrServiceEntry> _tasks = new();
    private List<TaskOrServiceEntry> _services = new();

    public TasksServicesViewModel(
        ISafetyGuard safetyGuard,
        ITasksAndServicesService service,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _service = service;
        _dialogService = dialogService;
    }

    public ObservableCollection<TaskOrServiceEntry> FilteredEntries { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsServicesTab))]
    private bool _isTasksTab = true;

    public bool IsServicesTab => !IsTasksTab;

    [ObservableProperty]
    private bool _includeMicrosoft;

    [ObservableProperty]
    private string _riskFilter = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    partial void OnIncludeMicrosoftChanged(bool value)
    {
        if (IsReady) _ = LoadAsync();
    }

    partial void OnRiskFilterChanged(string value) => ApplyFilter();
    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void SelectTasksTab()
    {
        bool changed = !IsTasksTab;
        IsTasksTab = true;
        OnPropertyChanged(nameof(IsTasksTab));
        if (changed)
        {
            ApplyFilter();
        }
    }

    [RelayCommand]
    private void SelectServicesTab()
    {
        bool changed = IsTasksTab;
        IsTasksTab = false;
        OnPropertyChanged(nameof(IsServicesTab));
        if (changed)
        {
            ApplyFilter();
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var ct = BeginOperation("Scanning Scheduled Tasks & Services...", "Reading Task Scheduler and Windows Service Control Manager...");
        try
        {
            StatusMessage = "Loading scheduled tasks...";
            var tasks = await _service.GetScheduledTasksAsync(IncludeMicrosoft, ct);

            StatusMessage = "Loading Windows services...";
            var services = await _service.GetServicesAsync(IncludeMicrosoft, ct);

            _tasks = tasks.ToList();
            _services = services.ToList();
            ApplyFilter();
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(_tasks.Count > 0 || _services.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Could not load tasks or services: {ex.Message}");
        }
    }

    public async Task SetEntryEnabledAsync(TaskOrServiceEntry entry, bool enabled)
    {
        if (entry.Risk == RiskLevel.Critical)
        {
            bool confirmed = await _dialogService.ConfirmCriticalItemsAsync(
                enabled ? "Enable item" : "Disable item",
                new[] { entry.DisplayName.Length > 0 ? entry.DisplayName : entry.Name },
                IsDryRun);
            if (!confirmed) return;
        }

        try
        {
            CleanResult result;
            if (entry.Kind == TaskOrServiceKind.Service && entry.Risk == RiskLevel.Critical)
            {
                result = await _service.SetServiceStartModeAsync(
                    entry,
                    enabled ? ServiceStartMode.Manual : ServiceStartMode.Disabled,
                    force: true);
            }
            else
            {
                result = await _service.SetEnabledAsync(entry, enabled);
            }

            if (result.Success && !result.WasDryRun)
            {
                RunOnUiThread(() => entry.IsEnabled = enabled);
            }
            ShowResultBanner(result, enabled ? "Enabled" : "Disabled", enabled ? "Would enable" : "Would disable");
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, ex.Message));
        }
    }

    [RelayCommand]
    private async Task DeleteTaskAsync(TaskOrServiceEntry? entry)
    {
        if (entry is null || !IsTasksTab || entry.Kind != TaskOrServiceKind.ScheduledTask) return;

        if (entry.IsMicrosoft)
        {
            await _dialogService.ShowMessageAsync("Protected task", "Microsoft system scheduled tasks cannot be deleted here.");
            return;
        }

        if (entry.Risk == RiskLevel.Critical)
        {
            if (!await _dialogService.ConfirmCriticalItemsAsync("Delete scheduled task", new[] { entry.Name }, IsDryRun))
            {
                return;
            }
        }
        else if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Delete scheduled task",
                $"Export XML backup and delete '{entry.Name}'?",
                "Delete task",
                "Cancel");
            if (!ok) return;
        }

        try
        {
            var result = await _service.DeleteTaskAsync(entry);
            if (result.Success && !result.WasDryRun)
            {
                _tasks.Remove(entry);
                ApplyFilter();
            }
            ShowResultBanner(result, "Deleted task", "Would delete task");
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, ex.Message));
        }
    }

    private void ApplyFilter()
    {
        FilteredEntries.Clear();
        IEnumerable<TaskOrServiceEntry> source = IsTasksTab ? _tasks : _services;

        if (!string.Equals(RiskFilter, "All", StringComparison.OrdinalIgnoreCase) &&
            Enum.TryParse<RiskLevel>(RiskFilter, ignoreCase: true, out var targetRisk))
        {
            source = source.Where(e => e.Risk == targetRisk);
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            source = source.Where(e =>
                e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                e.Description.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in source)
        {
            FilteredEntries.Add(item);
        }
    }
}
