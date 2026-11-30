using System.Diagnostics;
using System.Security.Principal;

namespace CleanMyWindows.Platform.Infrastructure;

public static class ElevationHelper
{
    /// <summary>True when the current process runs with an elevated administrator token.</summary>
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Starts a new elevated copy of this app (UAC prompt). Returns false if the user cancelled. Caller should exit on true.</summary>
    public static bool TryRelaunchElevated(string? arguments = null)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = arguments ?? string.Empty,
            });
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // ERROR_CANCELLED: user said no to UAC
        }
    }
}
