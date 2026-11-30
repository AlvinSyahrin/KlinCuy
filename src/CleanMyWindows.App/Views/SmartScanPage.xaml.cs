using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Views;

public sealed partial class SmartScanPage : Page
{
    public SmartScanPage()
    {
        ViewModel = App.Services.GetRequiredService<SmartScanViewModel>();
        InitializeComponent();
    }

    public SmartScanViewModel ViewModel { get; }
}
