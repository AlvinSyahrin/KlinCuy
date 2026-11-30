namespace CleanMyWindows.Core.Utilities;

/// <summary>Well-known app data folders under <c>%LocalAppData%\CleanMyWindows</c>.</summary>
public sealed class AppPaths
{
    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CleanMyWindows"));

    public AppPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string Quarantine => Path.Combine(Root, "Quarantine");
    public string Backups => Path.Combine(Root, "Backups");
    public string Secrets => Path.Combine(Root, "Secrets");
    public string Logs => Path.Combine(Root, "Logs");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string Ensure(string directory)
    {
        Directory.CreateDirectory(directory);
        return directory;
    }
}
