using CleanMyWindows.App.ViewModels;
using CleanMyWindows.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Views;

public sealed partial class AutostartPage : Page
{
    public AutostartPage()
    {
        ViewModel = App.Services.GetRequiredService<AutostartViewModel>();
        InitializeComponent();
    }

    public AutostartViewModel ViewModel { get; }

    private void OnImpactFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (ImpactCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            ViewModel.ImpactFilter = tag;
        }
    }

    private async void OnEntryToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && ts.Tag is StartupEntry entry && ts.IsOn != entry.IsEnabled)
        {
            bool target = ts.IsOn;
            await ViewModel.SetEntryEnabledAsync(entry, target);
            // Revert visual state if Dry-Run or user cancelled
            if (ts.IsOn != entry.IsEnabled)
            {
                ts.IsOn = entry.IsEnabled;
            }
        }
    }

    private void OnRemoveEntryClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is StartupEntry entry)
        {
            ViewModel.RemoveEntryCommand.Execute(entry);
        }
    }
}
