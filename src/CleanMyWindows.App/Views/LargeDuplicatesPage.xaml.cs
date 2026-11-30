using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CleanMyWindows.App.Views;

public sealed partial class LargeDuplicatesPage : Page
{
    public LargeDuplicatesPage()
    {
        ViewModel = App.Services.GetRequiredService<LargeDuplicatesViewModel>();
        InitializeComponent();
    }

    public LargeDuplicatesViewModel ViewModel { get; }

    private void OnLargeFilesTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SwitchToLargeFilesCommand.Execute(null);
    }

    private void OnDuplicatesTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb) tb.IsChecked = true;
        ViewModel.SwitchToDuplicatesCommand.Execute(null);
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string folder)
        {
            ViewModel.RemoveScanRootCommand.Execute(folder);
        }
    }

    private async void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        InitializeWithWindow.Initialize(picker, hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            ViewModel.AddScanRoot(folder.Path);
        }
    }
}
