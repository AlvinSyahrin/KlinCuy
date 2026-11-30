using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace CleanMyWindows.App.Views;

public sealed partial class AppUninstallerPage : Page
{
    public AppUninstallerPage()
    {
        ViewModel = App.Services.GetRequiredService<AppUninstallerViewModel>();
        InitializeComponent();
    }

    public AppUninstallerViewModel ViewModel { get; }

    private void OnFilterTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton tb)
        {
            tb.IsChecked = true;
        }
        if (sender is FrameworkElement fe && fe.Tag is string tab)
        {
            ViewModel.SetFilterTab(tab);
        }
    }
}
