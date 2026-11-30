using CleanMyWindows.App.ViewModels;
using CleanMyWindows.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CleanMyWindows.App.Views;

public sealed partial class TasksServicesPage : Page
{
    public TasksServicesPage()
    {
        ViewModel = App.Services.GetRequiredService<TasksServicesViewModel>();
        InitializeComponent();
    }

    public TasksServicesViewModel ViewModel { get; }

    public static Visibility GetDeleteButtonVisibility(TaskOrServiceKind kind, bool isMicrosoft) =>
        kind == TaskOrServiceKind.ScheduledTask && !isMicrosoft
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void OnTasksTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SelectTasksTabCommand.Execute(null);
    }

    private void OnServicesTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SelectServicesTabCommand.Execute(null);
    }

    private void OnRiskFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (RiskFilterCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            ViewModel.RiskFilter = tag;
        }
    }

    private async void OnEntryToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && ts.Tag is TaskOrServiceEntry entry && ts.IsOn != entry.IsEnabled)
        {
            bool target = ts.IsOn;
            await ViewModel.SetEntryEnabledAsync(entry, target);
            if (ts.IsOn != entry.IsEnabled)
            {
                ts.IsOn = entry.IsEnabled;
            }
        }
    }

    private void OnDeleteTaskClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is TaskOrServiceEntry entry)
        {
            if (entry.Kind == TaskOrServiceKind.ScheduledTask)
            {
                ViewModel.DeleteTaskCommand.Execute(entry);
            }
        }
    }
}
