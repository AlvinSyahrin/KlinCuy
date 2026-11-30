using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace CleanMyWindows.App.Controls;

/// <summary>
/// Resolves ThemeDictionaries brushes using a FrameworkElement's runtime ActualTheme
/// instead of Application.Current.RequestedTheme.
/// </summary>
internal static class ThemeResourceHelper
{
    private static readonly AccessibilitySettings AccessibilitySettings = new();

    public static Brush? ResolveBrush(FrameworkElement element, string key)
    {
        bool isHighContrast = AccessibilitySettings.HighContrast;
        string themeKey = GetThemeKey(element);

        if (TryResolveFromThemeDictionaries(element.Resources, themeKey, isHighContrast, key) is Brush localThemed)
        {
            return localThemed;
        }

        var appResources = Application.Current?.Resources;
        if (appResources is not null &&
            TryResolveFromThemeDictionaries(appResources, themeKey, isHighContrast, key) is Brush appThemed)
        {
            return appThemed;
        }

        if (element.Resources.TryGetValue(key, out var localFallback) && localFallback is Brush b1)
        {
            return b1;
        }

        if (appResources is not null && appResources.TryGetValue(key, out var appFallback) && appFallback is Brush b2)
        {
            return b2;
        }

        return null;
    }

    private static string GetThemeKey(FrameworkElement element)
    {
        return element.ActualTheme switch
        {
            ElementTheme.Dark => "Dark",
            ElementTheme.Light => "Light",
            _ => Application.Current?.RequestedTheme == ApplicationTheme.Dark ? "Dark" : "Light",
        };
    }

    private static Brush? TryResolveFromThemeDictionaries(
        ResourceDictionary dictionary,
        string themeKey,
        bool isHighContrast,
        string key)
    {
        if (dictionary.ThemeDictionaries is { Count: > 0 } themeDicts)
        {
            if (isHighContrast && TryGetBrushFromThemeDict(themeDicts, "HighContrast", key) is Brush hcBrush)
            {
                return hcBrush;
            }

            if (TryGetBrushFromThemeDict(themeDicts, themeKey, key) is Brush exactBrush)
            {
                return exactBrush;
            }

            // WinUI XamlControlsResources stores Dark theme entries under "Default".
            if (string.Equals(themeKey, "Dark", StringComparison.Ordinal) &&
                TryGetBrushFromThemeDict(themeDicts, "Default", key) is Brush defaultBrush)
            {
                return defaultBrush;
            }
        }

        for (int i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (TryResolveFromThemeDictionaries(dictionary.MergedDictionaries[i], themeKey, isHighContrast, key) is Brush mergedBrush)
            {
                return mergedBrush;
            }
        }

        return null;
    }

    private static Brush? TryGetBrushFromThemeDict(
        IDictionary<object, object> themeDictionaries,
        string themeKey,
        string resourceKey)
    {
        if (themeDictionaries.TryGetValue(themeKey, out var dictObj) &&
            dictObj is ResourceDictionary themeDict &&
            themeDict.TryGetValue(resourceKey, out var val) &&
            val is Brush brush)
        {
            return brush;
        }

        return null;
    }
}
