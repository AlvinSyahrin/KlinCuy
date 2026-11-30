using System.ComponentModel;
using CleanMyWindows.App.ViewModels;
using CleanMyWindows.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Views;

public sealed partial class HistorySettingsPage : Page
{
    private bool _isSyncingTheme;

    public HistorySettingsPage()
    {
        ViewModel = App.Services.GetRequiredService<HistorySettingsViewModel>();
        InitializeComponent();
        SyncThemeCombo();
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    public HistorySettingsViewModel ViewModel { get; }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        SyncThemeCombo();

        if (ViewModel.IsEmpty)
        {
            await ViewModel.LoadAllAsync();
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(HistorySettingsViewModel.SelectedThemeTag), StringComparison.Ordinal))
        {
            SyncThemeCombo();
        }
    }

    private void SyncThemeCombo()
    {
        _isSyncingTheme = true;
        try
        {
            foreach (var item in ThemeCombo.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag as string, ViewModel.SelectedThemeTag, StringComparison.Ordinal))
                {
                    ThemeCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isSyncingTheme = false;
        }
    }

    private void OnThemeComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingTheme || ViewModel is null) return;
        if (ThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            ViewModel.SetThemeTag(tag);
        }
    }

    private void OnRestoreBackupClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is BackupRecord record)
        {
            ViewModel.RestoreBackupCommand.Execute(record);
        }
    }

    private void OnRestoreQuarantineClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is QuarantineRecord record)
        {
            ViewModel.RestoreQuarantinedCommand.Execute(record);
        }
    }

    private void OnDeleteQuarantineClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is QuarantineRecord record)
        {
            ViewModel.DeleteQuarantinedCommand.Execute(record);
        }
    }
}
