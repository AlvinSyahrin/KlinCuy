using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Views;

public sealed partial class PersistencePage : Page
{
    public PersistencePage()
    {
        ViewModel = App.Services.GetRequiredService<PersistenceViewModel>();
        InitializeComponent();
    }

    public PersistenceViewModel ViewModel { get; }
}
