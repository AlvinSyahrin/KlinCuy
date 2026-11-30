using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Services;

/// <summary>
/// Shows WinUI 3 ContentDialogs anchored to the active Window's XamlRoot.
/// </summary>
public sealed class DialogService
{
    public XamlRoot? XamlRoot { get; set; }

    public async Task<bool> ConfirmAsync(
        string title,
        string message,
        string primaryButtonText,
        string closeButtonText = "Cancel",
        bool defaultToCancel = true)
    {
        if (XamlRoot is null) return false;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = closeButtonText,
            DefaultButton = defaultToCancel ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    public async Task<bool> ConfirmCriticalItemsAsync(
        string actionName,
        IReadOnlyList<string> criticalItemNames,
        bool isDryRun)
    {
        if (criticalItemNames.Count == 0) return true;

        string preview = string.Join("\n", criticalItemNames.Take(8).Select(n => $"- {n}"));
        if (criticalItemNames.Count > 8)
        {
            preview += $"\n... and {criticalItemNames.Count - 8} more.";
        }

        string modeNote = isDryRun
            ? "Dry-Run is active, so this will only simulate the change."
            : "Changing or removing Critical system items can make Windows or installed apps unstable.";

        string message = $"{modeNote}\n\nCritical items selected:\n{preview}\n\nDo you want to continue?";
        return await ConfirmAsync(
            $"Confirm {actionName} on critical items",
            message,
            actionName,
            "Keep safe",
            defaultToCancel: true);
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        if (XamlRoot is null) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
            },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };

        await dialog.ShowAsync();
    }
}
