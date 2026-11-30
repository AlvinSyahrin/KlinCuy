using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Platform.Infrastructure;
using CleanMyWindows.Platform.Security;
using Microsoft.Win32;

namespace CleanMyWindows.Platform.ContextMenu;

/// <summary>
/// Enumerates Windows Explorer context menu shell verbs and COM shellex handlers,
/// checks Windows 11 Blocked CLSIDs, and supports safe enable/disable/delete with .reg backups.
/// </summary>
public sealed class ContextMenuService : IContextMenuService
{
    private const string HkcuBlockedClsids = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
    private const string HklmBlockedClsids = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

    private static readonly (string KeyPath, ContextMenuScope Scope, bool IsShellEx)[] ScanLocations =
    {
        (@"HKCR\*\shell", ContextMenuScope.AllFiles, false),
        (@"HKCR\*\shellex\ContextMenuHandlers", ContextMenuScope.AllFiles, true),
        (@"HKCR\Directory\shell", ContextMenuScope.Directory, false),
        (@"HKCR\Directory\shellex\ContextMenuHandlers", ContextMenuScope.Directory, true),
        (@"HKCR\Directory\Background\shell", ContextMenuScope.DirectoryBackground, false),
        (@"HKCR\Folder\shell", ContextMenuScope.FileType, false),
    };

    private readonly ISafetyGuard _safetyGuard;

    public ContextMenuService(ISafetyGuard safetyGuard)
    {
        _safetyGuard = safetyGuard ?? throw new ArgumentNullException(nameof(safetyGuard));
    }

    public Task<IReadOnlyList<ContextMenuEntry>> GetEntriesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<ContextMenuEntry>>(() =>
        {
            var blocked = LoadBlockedClsids();
            var entries = new List<ContextMenuEntry>();

            foreach (var (keyPath, scope, isShellEx) in ScanLocations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (isShellEx)
                {
                    ReadShellExtensions(keyPath, scope, blocked, entries, cancellationToken);
                }
                else
                {
                    ReadShellVerbs(keyPath, scope, entries, cancellationToken);
                }
            }

            return entries;
        }, cancellationToken);
    }

    public async Task<CleanResult> SetEnabledAsync(
        ContextMenuEntry entry,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool dryRun = _safetyGuard.IsDryRun;

        if (entry.IsShellExtension)
        {
            return await SetShellExtensionEnabledAsync(entry, enabled, dryRun, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(entry.RegistryPath))
        {
            return CleanResult.Failed(dryRun, $"Registry path is missing for context menu entry '{entry.Name}'.");
        }

        var backup = await _safetyGuard.BackupRegistryKeyAsync(
            entry.RegistryPath,
            $"Backup context menu verb '{entry.Name}' before {(enabled ? "enabling" : "disabling")}",
            cancellationToken).ConfigureAwait(false);

        if (backup is null && !dryRun)
        {
            return CleanResult.Failed(dryRun, $"Failed to back up '{entry.RegistryPath}'.");
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would {(enabled ? "enable" : "disable")} context menu verb '{entry.Name}'.");
            return sim;
        }

        try
        {
            using var key = RegistryHelper.OpenKey(entry.RegistryPath, writable: true);
            if (key is null)
            {
                return CleanResult.Failed(false, $"Could not open '{entry.RegistryPath}' for writing.");
            }

            if (enabled)
            {
                key.DeleteValue("LegacyDisable", throwOnMissingValue: false);
            }
            else
            {
                key.SetValue("LegacyDisable", string.Empty, RegistryValueKind.String);
            }

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"{(enabled ? "Enabled" : "Disabled")} context menu verb '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to update '{entry.Name}': {ex.Message}");
        }
    }

    public async Task<CleanResult> RemoveAsync(
        ContextMenuEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        bool dryRun = _safetyGuard.IsDryRun;

        if (string.IsNullOrWhiteSpace(entry.RegistryPath))
        {
            return CleanResult.Failed(dryRun, $"Registry path is missing for '{entry.Name}'.");
        }

        int lastSlash = entry.RegistryPath.LastIndexOf('\\');
        if (lastSlash <= 0 || lastSlash >= entry.RegistryPath.Length - 1)
        {
            return CleanResult.Failed(dryRun, $"Invalid registry path '{entry.RegistryPath}'.");
        }

        string parentPath = entry.RegistryPath[..lastSlash];
        string subKeyName = entry.RegistryPath[(lastSlash + 1)..];

        var backup = await _safetyGuard.BackupRegistryKeyAsync(
            entry.RegistryPath,
            $"Backup context menu entry '{entry.Name}' before deletion",
            cancellationToken).ConfigureAwait(false);

        if (backup is null && !dryRun)
        {
            return CleanResult.Failed(dryRun, $"Failed to back up '{entry.RegistryPath}'.");
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would delete context menu key '{entry.RegistryPath}'.");
            return sim;
        }

        try
        {
            using var parent = RegistryHelper.OpenKey(parentPath, writable: true);
            if (parent is null)
            {
                return CleanResult.Failed(false, $"Could not open parent key '{parentPath}' for writing.");
            }

            parent.DeleteSubKeyTree(subKeyName, throwOnMissingSubKey: false);
            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"Deleted context menu key '{entry.RegistryPath}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to delete '{entry.RegistryPath}': {ex.Message}");
        }
    }

    internal static HashSet<string> LoadBlockedClsids()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReadBlockedKey(HkcuBlockedClsids, set);
        ReadBlockedKey(HklmBlockedClsids, set);
        return set;
    }

    private static void ReadBlockedKey(string keyPath, HashSet<string> blocked)
    {
        using var key = RegistryHelper.OpenKey(keyPath, writable: false);
        if (key is null) return;

        foreach (var valueName in key.GetValueNames())
        {
            if (TryNormalizeGuid(valueName, out var normalized))
            {
                blocked.Add(normalized);
            }
        }
    }

    private async Task<CleanResult> SetShellExtensionEnabledAsync(
        ContextMenuEntry entry,
        bool enabled,
        bool dryRun,
        CancellationToken ct)
    {
        if (!TryNormalizeGuid(entry.Clsid, out var clsid))
        {
            return CleanResult.Failed(dryRun, $"Shell extension '{entry.Name}' has no valid CLSID.");
        }

        string backupKey = RegistryHelper.KeyExists(HkcuBlockedClsids)
            ? HkcuBlockedClsids
            : entry.RegistryPath;

        if (!string.IsNullOrWhiteSpace(backupKey) && RegistryHelper.KeyExists(backupKey))
        {
            var backup = await _safetyGuard.BackupRegistryKeyAsync(
                backupKey,
                $"Backup shell extension blocked list before {(enabled ? "enabling" : "disabling")} '{entry.Name}'",
                ct).ConfigureAwait(false);

            if (backup is null && !dryRun)
            {
                return CleanResult.Failed(dryRun, $"Failed to back up '{backupKey}'.");
            }
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would {(enabled ? "unblock" : "block")} shell extension '{entry.Name}' ({clsid}).");
            return sim;
        }

        try
        {
            if (!enabled)
            {
                if (!RegistryHelper.TryParse(HkcuBlockedClsids, out var hive, out var subKey))
                {
                    return CleanResult.Failed(false, "Invalid Blocked CLSID registry path.");
                }

                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var blockedKey = baseKey.CreateSubKey(subKey, writable: true);
                blockedKey.SetValue(clsid, entry.Name, RegistryValueKind.String);
            }
            else
            {
                using var hkcuBlocked = RegistryHelper.OpenKey(HkcuBlockedClsids, writable: true);
                hkcuBlocked?.DeleteValue(clsid, throwOnMissingValue: false);

                if (RegistryHelper.KeyExists(HklmBlockedClsids))
                {
                    await _safetyGuard.BackupRegistryKeyAsync(
                        HklmBlockedClsids,
                        $"Backup HKLM shell extension blocked list before enabling '{entry.Name}'",
                        ct).ConfigureAwait(false);
                }

                using var hklmBlocked = RegistryHelper.OpenKey(HklmBlockedClsids, writable: true);
                hklmBlocked?.DeleteValue(clsid, throwOnMissingValue: false);
            }

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"{(enabled ? "Enabled" : "Disabled")} shell extension '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to update shell extension '{entry.Name}': {ex.Message}");
        }
    }

    private static void ReadShellVerbs(
        string rootPath,
        ContextMenuScope scope,
        List<ContextMenuEntry> entries,
        CancellationToken ct)
    {
        using var rootKey = RegistryHelper.OpenKey(rootPath, writable: false);
        if (rootKey is null) return;

        foreach (var subName in rootKey.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            string verbPath = $@"{rootPath}\{subName}";
            using var verbKey = RegistryHelper.OpenKey(verbPath, writable: false);
            if (verbKey is null) continue;

            string displayName = RegistryHelper.GetString(verbKey, "MUIVerb")
                ?? RegistryHelper.GetString(verbKey, null)
                ?? subName;
            if (displayName.StartsWith("@", StringComparison.Ordinal))
            {
                displayName = subName;
            }

            string? command = null;
            using (var cmdKey = verbKey.OpenSubKey("command", writable: false))
            {
                if (cmdKey is not null)
                {
                    command = RegistryHelper.GetString(cmdKey, null);
                }
            }

            bool isEnabled = verbKey.GetValue("LegacyDisable") is null;
            string? exePath = CommandLineHelper.ExtractExecutablePath(command);
            (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(exePath);
            string publisher = AuthenticodeHelper.GetPublisher(exePath, signer);

            entries.Add(new ContextMenuEntry
            {
                Name = displayName,
                Command = command,
                Scope = scope,
                RegistryPath = verbPath,
                IsShellExtension = false,
                Publisher = publisher,
                Risk = ClassifyRisk(exePath, isSigned, publisher),
                IsEnabled = isEnabled,
            });
        }
    }

    private static void ReadShellExtensions(
        string rootPath,
        ContextMenuScope scope,
        HashSet<string> blockedClsids,
        List<ContextMenuEntry> entries,
        CancellationToken ct)
    {
        using var rootKey = RegistryHelper.OpenKey(rootPath, writable: false);
        if (rootKey is null) return;

        foreach (var subName in rootKey.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            string handlerPath = $@"{rootPath}\{subName}";
            using var handlerKey = RegistryHelper.OpenKey(handlerPath, writable: false);
            if (handlerKey is null) continue;

            string? rawClsid = RegistryHelper.GetString(handlerKey, null);
            if (!TryNormalizeGuid(rawClsid, out var clsid) && !TryNormalizeGuid(subName, out clsid))
            {
                continue;
            }

            string? dllPath = ResolveComServerPath(clsid);
            (bool isSigned, string? signer) = AuthenticodeHelper.CheckSignature(dllPath);
            string publisher = AuthenticodeHelper.GetPublisher(dllPath, signer);
            bool isEnabled = !blockedClsids.Contains(clsid);

            entries.Add(new ContextMenuEntry
            {
                Name = subName,
                Scope = scope,
                RegistryPath = handlerPath,
                IsShellExtension = true,
                Clsid = clsid,
                DllPath = dllPath,
                Publisher = publisher,
                Risk = ClassifyRisk(dllPath, isSigned, publisher),
                IsEnabled = isEnabled,
            });
        }
    }

    private static string? ResolveComServerPath(string clsid)
    {
        string inprocPath = $@"HKCR\CLSID\{clsid}\InprocServer32";
        using var key = RegistryHelper.OpenKey(inprocPath, writable: false);
        string? raw = key is not null ? RegistryHelper.GetString(key, null) : null;
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string expanded = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        return expanded;
    }

    internal static bool TryNormalizeGuid(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (Guid.TryParse(raw.Trim(), out var guid))
        {
            normalized = guid.ToString("B").ToUpperInvariant();
            return true;
        }
        return false;
    }

    private static RiskLevel ClassifyRisk(string? binaryPath, bool isSigned, string publisher)
    {
        if (!string.IsNullOrWhiteSpace(binaryPath) && MalwareScannerService.IsSuspiciousLocation(binaryPath) && !isSigned)
        {
            return RiskLevel.Critical;
        }

        if (isSigned || publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return RiskLevel.Safe;
        }

        return RiskLevel.Caution;
    }
}
