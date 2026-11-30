using CleanMyWindows.App.ViewModels;
using CleanMyWindows.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CleanMyWindows.App.Views;

public sealed partial class StorageTreePage : Page
{
    public StorageTreePage()
    {
        ViewModel = App.Services.GetRequiredService<StorageTreeViewModel>();
        InitializeComponent();
    }

    public StorageTreeViewModel ViewModel { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = ViewModel.LoadDrivesAsync();
    }

    private async void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            ViewModel.TargetPath = folder.Path;
        }
    }

    private void OnBreadcrumbItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is StorageNode node)
        {
            ViewModel.DrillInto(node);
        }
    }

    private void OnTreemapDrillDownRequested(object? sender, StorageNode node) => ViewModel.DrillInto(node);

    private void OnTreemapOpenInExplorerRequested(object? sender, StorageNode node) => ViewModel.OpenInExplorer(node);

    private async void OnTreemapDeleteRequested(object? sender, StorageNode node) => await ViewModel.MoveToRecycleBinAsync(node);

    private void OnRowDrillDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is StorageNode node)
        {
            ViewModel.DrillInto(node);
        }
    }

    private void OnRowExplorerClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is StorageNode node)
        {
            ViewModel.OpenInExplorer(node);
        }
    }

    private async void OnRowDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is StorageNode node)
        {
            await ViewModel.MoveToRecycleBinAsync(node);
        }
    }
}
