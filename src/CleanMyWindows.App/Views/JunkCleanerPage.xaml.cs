using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Views;

public sealed partial class JunkCleanerPage : Page
{
    public JunkCleanerPage()
    {
        ViewModel = App.Services.GetRequiredService<JunkCleanerViewModel>();
        InitializeComponent();
    }

    public JunkCleanerViewModel ViewModel { get; }
}
