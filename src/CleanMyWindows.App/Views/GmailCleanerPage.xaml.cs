using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace CleanMyWindows.App.Views;

public sealed partial class GmailCleanerPage : Page
{
    public GmailCleanerPage()
    {
        ViewModel = App.Services.GetRequiredService<GmailCleanerViewModel>();
        InitializeComponent();
    }

    public GmailCleanerViewModel ViewModel { get; }

    private async void OnImportClientJsonClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            await ViewModel.ImportClientSecretAsync(file.Path);
        }
    }

    private void OnOlderThanChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (OlderThanCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string s &&
            int.TryParse(s, out int days))
        {
            ViewModel.OlderThanDays = days;
        }
    }

    private void OnAttachmentSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null) return;
        if (AttachmentSizeCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string s &&
            int.TryParse(s, out int mb))
        {
            ViewModel.LargeAttachmentMinMb = mb;
        }
    }
}
