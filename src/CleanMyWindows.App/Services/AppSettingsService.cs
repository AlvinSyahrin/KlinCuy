using System.Text.Json;
using CleanMyWindows.Core.Utilities;
using Microsoft.UI.Xaml;

namespace CleanMyWindows.App.Services;

public sealed class AppSettingsData
{
    public string Theme { get; set; } = "System";
    public string Language { get; set; } = "en-US";
}

/// <summary>
/// Persists user appearance and language preferences in %LocalAppData%\CleanMyWindows\settings.json.
/// </summary>
public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsFile;

    public AppSettingsService()
        : this(AppPaths.Default)
    {
    }

    public AppSettingsService(AppPaths paths)
    {
        _settingsFile = paths.SettingsFile;
        Load();
    }

    public ElementTheme CurrentTheme { get; private set; } = ElementTheme.Default;
    public string CurrentLanguage { get; private set; } = "en-US";

    public event EventHandler<ElementTheme>? ThemeChanged;
    public event EventHandler<string>? LanguageChanged;

    public void Load()
    {
        try
        {
            if (!File.Exists(_settingsFile)) return;
            var json = File.ReadAllText(_settingsFile);
            var data = JsonSerializer.Deserialize<AppSettingsData>(json, JsonOptions);
            if (data is null) return;

            CurrentTheme = ParseTheme(data.Theme);
            CurrentLanguage = string.IsNullOrWhiteSpace(data.Language) ? "en-US" : data.Language;
        }
        catch (Exception)
        {
            CurrentTheme = ElementTheme.Default;
            CurrentLanguage = "en-US";
        }
    }

    public void SetTheme(ElementTheme theme)
    {
        if (CurrentTheme == theme) return;
        CurrentTheme = theme;
        Save();
        ThemeChanged?.Invoke(this, theme);
    }

    public void SetLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language)) return;
        if (string.Equals(CurrentLanguage, language, StringComparison.OrdinalIgnoreCase)) return;
        CurrentLanguage = language;
        Save();
        LanguageChanged?.Invoke(this, CurrentLanguage);
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var data = new AppSettingsData
            {
                Theme = CurrentTheme switch
                {
                    ElementTheme.Light => "Light",
                    ElementTheme.Dark => "Dark",
                    _ => "System",
                },
                Language = CurrentLanguage,
            };
            File.WriteAllText(_settingsFile, JsonSerializer.Serialize(data, JsonOptions));
        }
        catch (Exception)
        {
            // Non-fatal: UI still updates in memory even if settings disk write fails.
        }
    }

    private static ElementTheme ParseTheme(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
}
