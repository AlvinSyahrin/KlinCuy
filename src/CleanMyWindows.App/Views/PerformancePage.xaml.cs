using System.ComponentModel;
using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace CleanMyWindows.App.Views;

public sealed partial class PerformancePage : Page
{
    private readonly DispatcherQueueTimer _liveRefreshTimer;
    private bool _isSyncingPowerPlan;
    private bool _isPageActive;

    public PerformancePage()
    {
        ViewModel = App.Services.GetRequiredService<PerformanceViewModel>();
        InitializeComponent();

        _liveRefreshTimer = DispatcherQueue.CreateTimer();
        _liveRefreshTimer.Interval = TimeSpan.FromSeconds(2);
        _liveRefreshTimer.IsRepeating = true;

        Unloaded += OnPageUnloaded;
    }

    public PerformanceViewModel ViewModel { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _isPageActive = true;
        ViewModel.OnPageActivated();
        SyncPowerPlanCombo(ViewModel.SelectedPowerPlan);
        _liveRefreshTimer.Tick -= OnLiveRefreshTick;
        _liveRefreshTimer.Tick += OnLiveRefreshTick;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;

        if (ViewModel.IsLiveRefreshEnabled)
        {
            _liveRefreshTimer.Start();
            _ = ViewModel.RefreshLiveTickAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        StopMonitoring();
        base.OnNavigatedFrom(e);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        StopMonitoring();
        Unloaded -= OnPageUnloaded;
    }

    private void StopMonitoring()
    {
        _isPageActive = false;
        _liveRefreshTimer.Stop();
        _liveRefreshTimer.Tick -= OnLiveRefreshTick;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.OnPageDeactivated();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(PerformanceViewModel.IsLiveRefreshEnabled), StringComparison.Ordinal))
        {
            if (ViewModel.IsLiveRefreshEnabled && _isPageActive)
            {
                _liveRefreshTimer.Start();
                _ = ViewModel.RefreshLiveTickAsync();
            }
            else
            {
                _liveRefreshTimer.Stop();
                ViewModel.CancelLiveRefresh();
            }
        }
        else if (string.Equals(e.PropertyName, nameof(PerformanceViewModel.SelectedPowerPlan), StringComparison.Ordinal))
        {
            SyncPowerPlanCombo(ViewModel.SelectedPowerPlan);
        }
    }

    private async void OnLiveRefreshTick(DispatcherQueueTimer sender, object args)
    {
        if (!_isPageActive || !ViewModel.IsLiveRefreshEnabled)
        {
            _liveRefreshTimer.Stop();
            return;
        }

        await ViewModel.RefreshLiveTickAsync();
    }

    private void SyncPowerPlanCombo(string planTag)
    {
        _isSyncingPowerPlan = true;
        try
        {
            foreach (ComboBoxItem item in PowerPlanCombo.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag as string, planTag, StringComparison.OrdinalIgnoreCase))
                {
                    PowerPlanCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isSyncingPowerPlan = false;
        }
    }

    private async void OnPowerPlanSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingPowerPlan) return;
        if (PowerPlanCombo.SelectedItem is ComboBoxItem item && item.Tag is string planName)
        {
            await ViewModel.ApplyPowerPlanAsync(planName);
        }
    }

    private void OnAllHeavyTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SelectAllHeavyTabCommand.Execute(null);
    }

    private void OnNotRespondingTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SelectNotRespondingTabCommand.Execute(null);
    }

    private void OnSafeToOptimizeTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SelectSafeToOptimizeTabCommand.Execute(null);
    }

    private async void OnEfficiencyToggleClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle && toggle.Tag is ProcessItemViewModel item)
        {
            bool target = toggle.IsChecked == true;
            await ViewModel.ToggleEfficiencyModeAsync(item, target);
            toggle.IsChecked = item.IsEfficiencyMode;
        }
    }

    private async void OnTrimRamClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ProcessItemViewModel item)
        {
            await ViewModel.TrimRamAsync(item);
        }
    }

    private async void OnCloseAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ProcessItemViewModel item)
        {
            await ViewModel.CloseAppAsync(item);
        }
    }
}
