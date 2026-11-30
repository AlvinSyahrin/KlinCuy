using Microsoft.Win32;

namespace CleanMyWindows.Platform.Infrastructure;

/// <summary>Shared registry helpers. Paths use reg.exe style: <c>HKLM\SOFTWARE\...</c> or <c>HKEY_LOCAL_MACHINE\SOFTWARE\...</c>.</summary>
public static class RegistryHelper
{
    /// <summary>Splits a full key path into hive and sub key. Returns false for an unknown hive.</summary>
    public static bool TryParse(string fullPath, out RegistryHive hive, out string subKey)
    {
        hive = default;
        subKey = string.Empty;
        if (string.IsNullOrWhiteSpace(fullPath)) return false;

        int slash = fullPath.IndexOf('\\');
        string root = slash < 0 ? fullPath : fullPath[..slash];
        subKey = slash < 0 ? string.Empty : fullPath[(slash + 1)..].TrimEnd('\\');

        switch (root.ToUpperInvariant())
        {
            case "HKLM": case "HKEY_LOCAL_MACHINE": hive = RegistryHive.LocalMachine; return true;
            case "HKCU": case "HKEY_CURRENT_USER": hive = RegistryHive.CurrentUser; return true;
            case "HKCR": case "HKEY_CLASSES_ROOT": hive = RegistryHive.ClassesRoot; return true;
            case "HKU": case "HKEY_USERS": hive = RegistryHive.Users; return true;
            case "HKCC": case "HKEY_CURRENT_CONFIG": hive = RegistryHive.CurrentConfig; return true;
            default: return false;
        }
    }

    public static string HiveShortName(RegistryHive hive) => hive switch
    {
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.ClassesRoot => "HKCR",
        RegistryHive.Users => "HKU",
        RegistryHive.CurrentConfig => "HKCC",
        _ => hive.ToString(),
    };

    /// <summary>Builds <c>HKLM\sub\key</c> from parts.</summary>
    public static string Combine(RegistryHive hive, string subKey) =>
        string.IsNullOrEmpty(subKey) ? HiveShortName(hive) : HiveShortName(hive) + "\\" + subKey.Trim('\\');

    /// <summary>Opens a key. Returns null when missing or access is denied. Caller disposes.</summary>
    public static RegistryKey? OpenKey(string fullPath, bool writable = false, RegistryView view = RegistryView.Default)
    {
        if (!TryParse(fullPath, out var hive, out var subKey)) return null;
        try
        {
            if (string.IsNullOrEmpty(subKey))
            {
                return RegistryKey.OpenBaseKey(hive, view);
            }

            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            return baseKey.OpenSubKey(subKey, writable);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public static bool KeyExists(string fullPath, RegistryView view = RegistryView.Default)
    {
        using var key = OpenKey(fullPath, false, view);
        return key is not null;
    }

    /// <summary>Reads a value as string (expanding REG_EXPAND_SZ). Null when missing.</summary>
    public static string? GetString(RegistryKey key, string? valueName)
    {
        try
        {
            return key.GetValue(valueName) switch
            {
                null => null,
                string s => s,
                string[] arr => string.Join(";", arr),
                var other => other.ToString(),
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }
}
