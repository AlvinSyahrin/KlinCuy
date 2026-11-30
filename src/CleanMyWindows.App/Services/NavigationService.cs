using Microsoft.UI.Xaml.Media.Animation;

namespace CleanMyWindows.App.Services;

public sealed record NavigationRequest(string PageKey, object? Parameter = null, bool DrillIn = false);

/// <summary>
/// Allows ViewModels to trigger frame navigation with WinUI 3 transitions without referencing Frame directly.
/// </summary>
public sealed class NavigationService
{
    public event EventHandler<NavigationRequest>? NavigationRequested;

    public void NavigateTo(string pageKey, object? parameter = null, bool drillIn = false)
    {
        NavigationRequested?.Invoke(this, new NavigationRequest(pageKey, parameter, drillIn));
    }

    public static NavigationTransitionInfo GetTransition(bool drillIn) =>
        drillIn ? new DrillInNavigationTransitionInfo() : new EntranceNavigationTransitionInfo();
}
