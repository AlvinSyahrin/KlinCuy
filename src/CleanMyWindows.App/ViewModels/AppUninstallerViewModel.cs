using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class AppUninstallerViewModel : PageViewModelBase
{
    private readonly IAppUninstallerService _service;
    private readonly DialogService _dialogService;
    private List<AppEntry> _allApps = new();

    public AppUninstallerViewModel(
        ISafetyGuard safetyGuard,
        IAppUninstallerService service,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _service = service;
        _dialogService = dialogService;
    }

    public ObservableCollection<AppEntry> FilteredApps { get; } = new();
    public ObservableCollection<ScanItem> Leftovers { get; } = new();

    [ObservableProperty]
    private string _activeFilter = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _showSystemComponents;

    [ObservableProperty]
    private bool _quietUninstall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedApp))]
    private AppEntry? _selectedApp;

    [ObservableProperty]
    private bool _hasLeftovers;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLeftovers))]
    private int _selectedLeftoversCount;

    public bool HasSelectedLeftovers => SelectedLeftoversCount > 0;
    public bool HasSelectedApp => SelectedApp is not null;
    public bool IsAllTab => ActiveFilter == "All";
    public bool IsRegistryTab => ActiveFilter == "Registry";
    public bool IsSteamTab => ActiveFilter == "Steam";
    public bool IsEpicTab => ActiveFilter == "Epic";
    public bool IsStoreTab => ActiveFilter == "Store";

    public string UninstallButtonLabel => IsDryRun ? "Simulate uninstall" : "Uninstall";
    public string CleanLeftoversButtonLabel => IsDryRun ? "Simulate leftover cleanup" : "Clean leftovers";

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        OnPropertyChanged(nameof(UninstallButtonLabel));
        OnPropertyChanged(nameof(CleanLeftoversButtonLabel));
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnShowSystemComponentsChanged(bool value) => ApplyFilter();

    public void SetFilterTab(string tab)
    {
        ActiveFilter = tab;
        OnPropertyChanged(nameof(IsAllTab));
        OnPropertyChanged(nameof(IsRegistryTab));
        OnPropertyChanged(nameof(IsSteamTab));
        OnPropertyChanged(nameof(IsEpicTab));
        OnPropertyChanged(nameof(IsStoreTab));
        ApplyFilter();
    }

    [RelayCommand]
    public async Task LoadAppsAsync()
    {
        var ct = BeginOperation("Loading installed applications...", "Reading Registry Uninstall keys and Store packages...");
        try
        {
            var apps = await _service.GetInstalledAppsAsync(ct);
            _allApps = apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ApplyFilter();
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(_allApps.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Could not load installed apps: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task UninstallSelectedAsync()
    {
        if (SelectedApp is null) return;
        var app = SelectedApp;

        if (app.Risk == RiskLevel.Critical)
        {
            if (!await _dialogService.ConfirmCriticalItemsAsync(UninstallButtonLabel, new[] { app.Name }, IsDryRun))
            {
                return;
            }
        }
        else if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Uninstall application",
                $"Run the uninstaller for '{app.Name}' ({app.Publisher})?",
                "Uninstall",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating uninstall..." : $"Uninstalling {app.Name}...", "Running uninstaller...");
        try
        {
            var result = await _service.UninstallAsync(app, QuietUninstall, ct);
            if (result.Success && !IsDryRun)
            {
                _allApps.Remove(app);
                ApplyFilter();
            }
            FinishReady();
            ShowResultBanner(result, "Uninstalled", "Would uninstall");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Uninstall failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ScanLeftoversAsync()
    {
        if (SelectedApp is null) return;
        var app = SelectedApp;

        var ct = BeginOperation($"Scanning leftovers for {app.Name}...", "Checking AppData, ProgramData, and registry keys...");
        try
        {
            var items = await _service.ScanLeftoversAsync(app, ct);
            Leftovers.Clear();
            foreach (var item in items)
            {
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ScanItem.IsSelected)) RefreshLeftoversCount();
                };
                Leftovers.Add(item);
            }
            HasLeftovers = Leftovers.Count > 0;
            RefreshLeftoversCount();
            FinishReady();

            if (!HasLeftovers)
            {
                HasResultBanner = true;
                ResultBannerTitle = "No leftovers found";
                ResultBannerMessage = $"No leftover files or registry keys were detected for '{app.Name}'.";
                IsResultError = false;
            }
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Leftover scan failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task CleanLeftoversAsync()
    {
        var selected = Leftovers.Where(l => l.IsSelected).ToList();
        if (selected.Count == 0) return;

        var criticalNames = selected.Where(s => s.Risk == RiskLevel.Critical).Select(s => s.Name).ToList();
        if (!await _dialogService.ConfirmCriticalItemsAsync(CleanLeftoversButtonLabel, criticalNames, IsDryRun))
        {
            return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating leftover cleanup..." : "Removing leftovers...", "Sending files to Recycle Bin and backing up registry keys...");
        try
        {
            var result = await _service.CleanLeftoversAsync(selected, ct);
            if (!IsDryRun)
            {
                foreach (var item in selected) Leftovers.Remove(item);
                HasLeftovers = Leftovers.Count > 0;
            }
            RefreshLeftoversCount();
            FinishReady();
            ShowResultBanner(result, "Leftovers cleaned", "Would clean leftovers");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Leftover cleanup failed: {ex.Message}");
        }
    }

    private void ApplyFilter()
    {
        FilteredApps.Clear();
        IEnumerable<AppEntry> query = _allApps;

        if (!ShowSystemComponents)
        {
            query = query.Where(a => !a.IsSystemComponent);
        }

        query = ActiveFilter switch
        {
            "Registry" => query.Where(a => a.Source == AppSource.Win32),
            "Store" => query.Where(a => a.Source == AppSource.Store),
            "Steam" => query.Where(IsSteamApp),
            "Epic" => query.Where(IsEpicApp),
            _ => query,
        };

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            string q = SearchQuery.Trim();
            query = query.Where(a =>
                a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var app in query)
        {
            FilteredApps.Add(app);
        }
    }

    private static bool IsSteamApp(AppEntry app) =>
        (app.RegistryKeyPath?.Contains("Steam App", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (app.UninstallString?.Contains("steam://", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (app.InstallLocation?.Contains("steamapps", StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsEpicApp(AppEntry app) =>
        app.Publisher.Contains("Epic Games", StringComparison.OrdinalIgnoreCase) ||
        (app.InstallLocation?.Contains("Epic Games", StringComparison.OrdinalIgnoreCase) ?? false) ||
        (app.UninstallString?.Contains("com.epicgames.launcher", StringComparison.OrdinalIgnoreCase) ?? false);

    private void RefreshLeftoversCount()
    {
        SelectedLeftoversCount = Leftovers.Count(l => l.IsSelected);
    }
}
