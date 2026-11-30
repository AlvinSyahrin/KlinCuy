using CleanMyWindows.App.ViewModels;
using CleanMyWindows.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Views;

public sealed partial class ContextMenuPage : Page
{
    public ContextMenuPage()
    {
        ViewModel = App.Services.GetRequiredService<ContextMenuViewModel>();
        InitializeComponent();
    }

    public ContextMenuViewModel ViewModel { get; }

    private void OnScopeFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (ScopeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            ViewModel.ScopeFilter = tag;
        }
    }

    private async void OnEntryToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && ts.Tag is ContextMenuEntry entry && ts.IsOn != entry.IsEnabled)
        {
            bool target = ts.IsOn;
            await ViewModel.SetEntryEnabledAsync(entry, target);
            if (ts.IsOn != entry.IsEnabled)
            {
                ts.IsOn = entry.IsEnabled;
            }
        }
    }

    private void OnDeleteEntryClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ContextMenuEntry entry)
        {
            ViewModel.RemoveEntryCommand.Execute(entry);
        }
    }
}
