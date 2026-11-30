using System.Text.RegularExpressions;

namespace CleanMyWindows.Platform.Infrastructure;

public static partial class CommandLineHelper
{
    /// <summary>
    /// Extracts the executable path from a command line such as
    /// <c>"C:\Program Files\App\app.exe" --min</c> or <c>rundll32.exe C:\x.dll,Entry</c>.
    /// Expands environment variables. Returns null if nothing usable.
    /// </summary>
    public static string? ExtractExecutablePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        var cmd = Environment.ExpandEnvironmentVariables(commandLine.Trim());

        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end > 1 ? cmd[1..end] : null;
        }

        if (cmd.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            cmd = cmd[4..];
        }
        else if (cmd.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(win))
            {
                cmd = Path.Combine(win, cmd[12..]);
            }
        }

        var match = ExeRegex().Match(cmd);
        if (match.Success) return match.Value.Trim();

        int space = cmd.IndexOf(' ');
        return space > 0 ? cmd[..space] : cmd;
    }

    [GeneratedRegex(@"^.+?\.(exe|dll|bat|cmd|com|ps1|vbs|js|scr|lnk)(?=\s|,|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ExeRegex();
}
