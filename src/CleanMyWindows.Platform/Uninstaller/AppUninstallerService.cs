using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Infrastructure;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace CleanMyWindows.Platform.Uninstaller;

/// <summary>Enumerates installed Win32, Store, Steam, and Epic apps, launches uninstallers, and cleans leftovers.</summary>
public sealed partial class AppUninstallerService : IAppUninstallerService
{
    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "microsoft corporation", "windows", "valve", "steam",
        "epic games", "epic games, inc.", "google", "google llc", "adobe",
        "adobe systems", "mozilla", "oracle", "intel", "nvidia", "amd",
        "software", "system", "common", "temp", "cache", "data", "app", "program",
    };

    private readonly ISafetyGuard _safetyGuard;
    private readonly AppUninstallerOptions _options;

    public AppUninstallerService(ISafetyGuard safetyGuard)
        : this(safetyGuard, AppUninstallerOptions.Default)
    {
    }

    internal AppUninstallerService(ISafetyGuard safetyGuard, AppUninstallerOptions options)
    {
        ArgumentNullException.ThrowIfNull(safetyGuard);
        ArgumentNullException.ThrowIfNull(options);
        _safetyGuard = safetyGuard;
        _options = options;
    }

    public Task<IReadOnlyList<AppEntry>> GetInstalledAppsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<AppEntry>>(() =>
        {
            var apps = new List<AppEntry>();
            var seenRegistryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Registry Uninstall (HKLM 64-bit, HKLM WOW6432Node, HKCU)
            ReadUninstallRegistryRoot(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", RegistryView.Registry64, apps, seenRegistryPaths, cancellationToken);
            ReadUninstallRegistryRoot(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", RegistryView.Registry64, apps, seenRegistryPaths, cancellationToken);
            ReadUninstallRegistryRoot(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", RegistryView.Registry64, apps, seenRegistryPaths, cancellationToken);
            ReadUninstallRegistryRoot(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", RegistryView.Registry32, apps, seenRegistryPaths, cancellationToken);

            // 2. Microsoft Store (Appx) packages for current user
            if (_options.IncludeStorePackages)
            {
                ReadStorePackages(apps, cancellationToken);
            }

            // 3. Steam games
            foreach (var steamApp in ReadSteamApps(cancellationToken))
            {
                MergeOrAddApp(apps, steamApp);
            }

            // 4. Epic Games manifests
            foreach (var epicApp in ReadEpicApps(cancellationToken))
            {
                MergeOrAddApp(apps, epicApp);
            }

            return apps
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    public async Task<CleanResult> UninstallAsync(
        AppEntry app,
        bool quiet = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.IsSystemComponent)
        {
            return CleanResult.Failed(_safetyGuard.IsDryRun, $"Refused to uninstall protected system component '{app.Name}'.");
        }

        if (_safetyGuard.IsDryRun)
        {
            var dry = CleanResult.Empty(dryRun: true);
            dry.ItemsProcessed = 1;
            dry.Messages.Add($"[Dry-Run] Would uninstall {app.Name}");
            return dry;
        }

        if (app.Source == AppSource.Store && !string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            return await UninstallStoreAppAsync(app, cancellationToken).ConfigureAwait(false);
        }

        string? command = quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString)
            ? app.QuietUninstallString
            : app.UninstallString;

        if (string.IsNullOrWhiteSpace(command))
        {
            return CleanResult.Failed(false, $"No uninstall command found for {app.Name}.");
        }

        command = Environment.ExpandEnvironmentVariables(command.Trim());

        if (SteamUriRegex().IsMatch(command) || command.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(command) { UseShellExecute = true });
                var res = CleanResult.Empty(dryRun: false);
                res.ItemsProcessed = 1;
                res.Messages.Add($"Launched launcher uninstaller for {app.Name}.");
                return res;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return CleanResult.Failed(false, $"Failed to launch uninstaller URI: {ex.Message}");
            }
        }

        var (fileName, arguments) = SplitCommandLine(command);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return CleanResult.Failed(false, $"Could not parse uninstall command for {app.Name}: {command}");
        }

        if (quiet && IsMsiExec(fileName))
        {
            arguments = EnsureQuietMsiArguments(arguments);
        }

        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = quiet,
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return CleanResult.Failed(false, $"Failed to start uninstaller for {app.Name}.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(15));
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            if (process.ExitCode is 0 or 3010)
            {
                var ok = CleanResult.Empty(dryRun: false);
                ok.ItemsProcessed = 1;
                ok.Messages.Add(process.ExitCode == 3010
                    ? $"Uninstalled {app.Name} (reboot required to finish)."
                    : $"Uninstalled {app.Name}.");
                return ok;
            }

            return CleanResult.Failed(false, $"Uninstaller exited with code {process.ExitCode} for {app.Name}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CleanResult.Failed(false, $"Uninstaller timed out for {app.Name}.");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return CleanResult.Failed(false, $"Failed to run uninstaller for {app.Name}: {ex.Message}");
        }
    }

    public Task<IReadOnlyList<ScanItem>> ScanLeftoversAsync(
        AppEntry app,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        return Task.Run<IReadOnlyList<ScanItem>>(() =>
        {
            var leftovers = new List<ScanItem>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Remaining InstallLocation folder
            if (!string.IsNullOrWhiteSpace(app.InstallLocation))
            {
                TryAddFolderLeftover(app.InstallLocation, "Remaining install directory", leftovers, seenPaths, cancellationToken);
            }

            var appNames = GetCandidateNames(app.Name);
            var publisherNames = GetCandidatePublishers(app.Publisher);

            // 2. Folder leftovers in %AppData%, %LocalAppData%, %ProgramData%
            string[] baseDirs =
            {
                _options.AppDataDirectory,
                _options.LocalAppDataDirectory,
                _options.ProgramDataDirectory,
            };

            foreach (var baseDir in baseDirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir)) continue;

                foreach (var appName in appNames)
                {
                    TryAddFolderLeftover(Path.Combine(baseDir, appName), $"Application data in {Path.GetFileName(baseDir)}", leftovers, seenPaths, cancellationToken);

                    foreach (var pub in publisherNames)
                    {
                        TryAddFolderLeftover(Path.Combine(baseDir, pub, appName), $"Publisher application data in {Path.GetFileName(baseDir)}", leftovers, seenPaths, cancellationToken);
                    }
                }
            }

            // 3. Registry leftovers in HKCU\Software
            var hkcuSoftwareRoot = _options.HkcuSoftwareRoot;
            foreach (var appName in appNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TryAddRegistryLeftover($"{hkcuSoftwareRoot}\\{appName}", leftovers, seenPaths);

                foreach (var pub in publisherNames)
                {
                    TryAddRegistryLeftover($"{hkcuSoftwareRoot}\\{pub}\\{appName}", leftovers, seenPaths);
                }
            }

            return leftovers;
        }, cancellationToken);
    }

    public async Task<CleanResult> CleanLeftoversAsync(
        IEnumerable<ScanItem> leftovers,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(leftovers);

        var total = CleanResult.Empty(_safetyGuard.IsDryRun);
        foreach (var item in leftovers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(item.Path)) continue;

            if (!item.IsRegistry)
            {
                var res = await _safetyGuard.DeleteFileSafelyAsync(item.Path, _options.LeftoverDeleteMode, cancellationToken).ConfigureAwait(false);
                total.Merge(res);
                continue;
            }

            var backup = await _safetyGuard.BackupRegistryKeyAsync(item.Path, $"Uninstall leftover backup: {item.Name}", cancellationToken).ConfigureAwait(false);
            if (backup is null)
            {
                total.ItemsFailed++;
                total.Errors.Add($"Refused to delete registry key without backup: {item.Path}");
                continue;
            }

            if (_safetyGuard.IsDryRun)
            {
                total.ItemsProcessed++;
                total.Messages.Add($"[Dry-Run] Would delete registry key (after backup): {item.Path}");
                continue;
            }

            if (TryDeleteRegistryKeyTree(item.Path, out var regError))
            {
                total.ItemsProcessed++;
                total.Messages.Add($"Deleted registry key: {item.Path}");
            }
            else
            {
                total.ItemsFailed++;
                total.Errors.Add($"{item.Path}: {regError}");
            }
        }

        return total;
    }

    // ---------------------------------------------------------------- enumeration helpers

    private static void ReadUninstallRegistryRoot(
        RegistryHive hive,
        string subKey,
        RegistryView view,
        List<AppEntry> target,
        HashSet<string> seenKeyPaths,
        CancellationToken ct)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(subKey, writable: false);
            if (uninstallKey is null) return;

            foreach (var childName in uninstallKey.GetSubKeyNames())
            {
                ct.ThrowIfCancellationRequested();
                string fullKeyPath = RegistryHelper.Combine(hive, $"{subKey}\\{childName}");
                if (!seenKeyPaths.Add(fullKeyPath)) continue;

                try
                {
                    using var appKey = uninstallKey.OpenSubKey(childName, writable: false);
                    if (appKey is null) continue;

                    var displayName = RegistryHelper.GetString(appKey, "DisplayName")?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName)) continue;

                    var uninstallString = RegistryHelper.GetString(appKey, "UninstallString");
                    var quietUninstallString = RegistryHelper.GetString(appKey, "QuietUninstallString");

                    if (string.IsNullOrWhiteSpace(uninstallString) &&
                        string.IsNullOrWhiteSpace(quietUninstallString) &&
                        TryGetInt(appKey, "WindowsInstaller") == 1 &&
                        Guid.TryParse(childName, out _))
                    {
                        uninstallString = $"MsiExec.exe /X{childName}";
                    }

                    if (string.IsNullOrWhiteSpace(uninstallString) && string.IsNullOrWhiteSpace(quietUninstallString))
                    {
                        continue;
                    }

                    bool isSystemComponent = TryGetInt(appKey, "SystemComponent") == 1
                        || !string.IsNullOrWhiteSpace(RegistryHelper.GetString(appKey, "ParentKeyName"));

                    long estimatedBytes = TryGetInt(appKey, "EstimatedSize") is int kb && kb > 0
                        ? kb * 1024L
                        : 0L;

                    target.Add(new AppEntry
                    {
                        Name = displayName,
                        Publisher = RegistryHelper.GetString(appKey, "Publisher")?.Trim() ?? string.Empty,
                        Version = RegistryHelper.GetString(appKey, "DisplayVersion")?.Trim() ?? string.Empty,
                        Source = AppSource.Win32,
                        InstallLocation = NormalizeOptionalPath(RegistryHelper.GetString(appKey, "InstallLocation")),
                        UninstallString = uninstallString,
                        QuietUninstallString = quietUninstallString,
                        RegistryKeyPath = fullKeyPath,
                        EstimatedSizeBytes = estimatedBytes,
                        InstallDate = ParseInstallDate(RegistryHelper.GetString(appKey, "InstallDate")),
                        IconPath = CommandLineHelper.ExtractExecutablePath(RegistryHelper.GetString(appKey, "DisplayIcon")),
                        IsSystemComponent = isSystemComponent,
                        Risk = isSystemComponent ? RiskLevel.Critical : RiskLevel.Caution,
                    });
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // Skip unreadable entry.
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Skip unreadable uninstall hive.
        }
    }

    private static void ReadStorePackages(List<AppEntry> target, CancellationToken ct)
    {
        try
        {
            var pm = new PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(string.Empty))
            {
                ct.ThrowIfCancellationRequested();
                if (pkg.IsFramework || pkg.IsResourcePackage) continue;

                var displayName = pkg.DisplayName;
                if (string.IsNullOrWhiteSpace(displayName)) continue;

                var version = pkg.Id.Version;
                string versionText = $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
                string? installLoc = null;
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                {
                    try { installLoc = pkg.InstalledPath; }
                    catch (Exception) { }
                }

                bool isSystem = pkg.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.System;
                target.Add(new AppEntry
                {
                    Name = displayName,
                    Publisher = pkg.PublisherDisplayName ?? pkg.Id.Publisher ?? string.Empty,
                    Version = versionText,
                    Source = AppSource.Store,
                    InstallLocation = installLoc,
                    PackageFullName = pkg.Id.FullName,
                    InstallDate = pkg.InstalledDate,
                    IsSystemComponent = isSystem,
                    Risk = isSystem ? RiskLevel.Critical : RiskLevel.Caution,
                });
            }
        }
        catch (Exception)
        {
            // PackageManager may be unavailable in non-interactive or restricted environments.
        }
    }

    internal IReadOnlyList<AppEntry> ReadSteamApps(CancellationToken ct)
    {
        var results = new List<AppEntry>();
        var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var steamRoot in GetSteamRootCandidates())
        {
            if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot)) continue;
            libraryRoots.Add(Path.GetFullPath(steamRoot));

            var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                try
                {
                    var text = File.ReadAllText(vdfPath);
                    foreach (var lib in ParseSteamLibraryFoldersVdf(text))
                    {
                        if (Directory.Exists(lib))
                        {
                            libraryRoots.Add(Path.GetFullPath(lib));
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable VDF.
                }
            }
        }

        var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var libRoot in libraryRoots)
        {
            ct.ThrowIfCancellationRequested();
            var steamAppsDir = Path.Combine(libRoot, "steamapps");
            if (!Directory.Exists(steamAppsDir)) continue;

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var manifest in manifests)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var entry = ParseSteamManifest(File.ReadAllText(manifest), steamAppsDir);
                    if (entry is not null && seenAppIds.Add(entry.UninstallString ?? entry.Name))
                    {
                        results.Add(entry);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip unreadable manifest.
                }
            }
        }

        return results;
    }

    internal IReadOnlyList<AppEntry> ReadEpicApps(CancellationToken ct)
    {
        var results = new List<AppEntry>();
        var manifestsDir = _options.EpicManifestsDirectory;
        if (string.IsNullOrWhiteSpace(manifestsDir) || !Directory.Exists(manifestsDir)) return results;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(manifestsDir, "*.item");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return results;
        }

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var entry = ParseEpicManifest(File.ReadAllText(file));
                if (entry is not null)
                {
                    results.Add(entry);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Skip malformed or unreadable manifest.
            }
        }

        return results;
    }

    private IEnumerable<string> GetSteamRootCandidates()
    {
        if (_options.SteamRootOverrides is { Count: > 0 })
        {
            foreach (var p in _options.SteamRootOverrides) yield return p;
            yield break;
        }

        string? hkcuPath = null;
        using (var k = RegistryHelper.OpenKey(@"HKCU\Software\Valve\Steam"))
        {
            hkcuPath = k is null ? null : RegistryHelper.GetString(k, "SteamPath");
        }
        if (!string.IsNullOrWhiteSpace(hkcuPath)) yield return hkcuPath;

        string? hklm32 = null;
        using (var k = RegistryHelper.OpenKey(@"HKLM\SOFTWARE\WOW6432Node\Valve\Steam", false, RegistryView.Registry64))
        {
            hklm32 = k is null ? null : RegistryHelper.GetString(k, "InstallPath");
        }
        if (!string.IsNullOrWhiteSpace(hklm32)) yield return hklm32;

        string? hklm64 = null;
        using (var k = RegistryHelper.OpenKey(@"HKLM\SOFTWARE\Valve\Steam", false, RegistryView.Registry64))
        {
            hklm64 = k is null ? null : RegistryHelper.GetString(k, "InstallPath");
        }
        if (!string.IsNullOrWhiteSpace(hklm64)) yield return hklm64;

        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(pf86)) yield return Path.Combine(pf86, "Steam");
    }

    // ---------------------------------------------------------------- VDF & Epic JSON parsers

    internal static IReadOnlyList<string> ParseSteamLibraryFoldersVdf(string content)
    {
        var paths = new List<string>();
        if (string.IsNullOrWhiteSpace(content)) return paths;

        foreach (Match m in VdfPairRegex().Matches(content))
        {
            var key = UnescapeVdf(m.Groups[1].Value);
            var val = UnescapeVdf(m.Groups[2].Value);

            if (string.Equals(key, "path", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val))
            {
                paths.Add(val);
            }
            else if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) &&
                     Path.IsPathFullyQualified(val))
            {
                // Legacy VDF format: "1" "D:\\SteamLibrary"
                paths.Add(val);
            }
        }

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static AppEntry? ParseSteamManifest(string content, string steamAppsDir)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;

        var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in VdfPairRegex().Matches(content))
        {
            var key = UnescapeVdf(m.Groups[1].Value);
            var val = UnescapeVdf(m.Groups[2].Value);
            kv.TryAdd(key, val);
        }

        if (!kv.TryGetValue("appid", out var appId) || string.IsNullOrWhiteSpace(appId)) return null;
        if (!kv.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) return null;

        string? installLoc = kv.TryGetValue("installdir", out var installDir) && !string.IsNullOrWhiteSpace(installDir)
            ? Path.Combine(steamAppsDir, "common", installDir)
            : null;

        long sizeBytes = 0;
        if (kv.TryGetValue("SizeOnDisk", out var sizeRaw))
        {
            long.TryParse(sizeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out sizeBytes);
        }

        DateTimeOffset? lastUpdated = null;
        if (kv.TryGetValue("LastUpdated", out var tsRaw) &&
            long.TryParse(tsRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix) &&
            unix > 0)
        {
            lastUpdated = DateTimeOffset.FromUnixTimeSeconds(unix);
        }

        return new AppEntry
        {
            Name = name,
            Publisher = "Steam",
            Source = AppSource.Win32,
            InstallLocation = installLoc,
            UninstallString = $"steam://uninstall/{appId}",
            EstimatedSizeBytes = sizeBytes,
            InstallDate = lastUpdated,
            Risk = RiskLevel.Caution,
        };
    }

    internal static AppEntry? ParseEpicManifest(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete) &&
            incomplete.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var appName = GetJsonString(root, "AppName");
        var mainGame = GetJsonString(root, "MainGameAppName");
        if (!string.IsNullOrWhiteSpace(mainGame) &&
            !string.IsNullOrWhiteSpace(appName) &&
            !string.Equals(mainGame, appName, StringComparison.OrdinalIgnoreCase))
        {
            // Skip DLC manifests tied to a separate main game.
            return null;
        }

        var displayName = GetJsonString(root, "DisplayName");
        if (string.IsNullOrWhiteSpace(displayName)) return null;

        var installLocation = NormalizeOptionalPath(GetJsonString(root, "InstallLocation"));
        long installSize = 0;
        if (root.TryGetProperty("InstallSize", out var sizeProp) && sizeProp.ValueKind == JsonValueKind.Number)
        {
            sizeProp.TryGetInt64(out installSize);
        }

        string? launchExe = GetJsonString(root, "LaunchExecutable");
        string? iconPath = !string.IsNullOrWhiteSpace(installLocation) && !string.IsNullOrWhiteSpace(launchExe)
            ? Path.Combine(installLocation, launchExe)
            : null;

        string? uninstallCmd = !string.IsNullOrWhiteSpace(appName)
            ? $"com.epicgames.launcher://apps/{appName}?action=uninstall"
            : null;

        return new AppEntry
        {
            Name = displayName,
            Publisher = "Epic Games",
            Version = GetJsonString(root, "AppVersionString") ?? string.Empty,
            Source = AppSource.Win32,
            InstallLocation = installLocation,
            UninstallString = uninstallCmd,
            EstimatedSizeBytes = installSize,
            IconPath = iconPath,
            Risk = RiskLevel.Caution,
        };
    }

    private static void MergeOrAddApp(List<AppEntry> apps, AppEntry incoming)
    {
        int existingIndex = apps.FindIndex(existing =>
            (!string.IsNullOrWhiteSpace(existing.InstallLocation) &&
             !string.IsNullOrWhiteSpace(incoming.InstallLocation) &&
             string.Equals(Path.TrimEndingDirectorySeparator(existing.InstallLocation),
                           Path.TrimEndingDirectorySeparator(incoming.InstallLocation),
                           StringComparison.OrdinalIgnoreCase))
            || string.Equals(existing.Name, incoming.Name, StringComparison.OrdinalIgnoreCase));

        if (existingIndex < 0)
        {
            apps.Add(incoming);
            return;
        }

        var existing = apps[existingIndex];
        if (existing.EstimatedSizeBytes == 0 && incoming.EstimatedSizeBytes > 0 ||
            string.IsNullOrWhiteSpace(existing.InstallLocation) && !string.IsNullOrWhiteSpace(incoming.InstallLocation))
        {
            apps[existingIndex] = new AppEntry
            {
                Id = existing.Id,
                Name = existing.Name,
                Publisher = string.IsNullOrWhiteSpace(existing.Publisher) ? incoming.Publisher : existing.Publisher,
                Version = string.IsNullOrWhiteSpace(existing.Version) ? incoming.Version : existing.Version,
                Source = existing.Source,
                InstallLocation = string.IsNullOrWhiteSpace(existing.InstallLocation) ? incoming.InstallLocation : existing.InstallLocation,
                UninstallString = string.IsNullOrWhiteSpace(existing.UninstallString) ? incoming.UninstallString : existing.UninstallString,
                QuietUninstallString = existing.QuietUninstallString,
                RegistryKeyPath = existing.RegistryKeyPath,
                PackageFullName = existing.PackageFullName,
                EstimatedSizeBytes = existing.EstimatedSizeBytes > 0 ? existing.EstimatedSizeBytes : incoming.EstimatedSizeBytes,
                InstallDate = existing.InstallDate ?? incoming.InstallDate,
                IconPath = existing.IconPath ?? incoming.IconPath,
                IsSystemComponent = existing.IsSystemComponent,
                Risk = existing.Risk,
            };
        }
    }

    // ---------------------------------------------------------------- leftover helpers

    private void TryAddFolderLeftover(
        string folderPath,
        string description,
        List<ScanItem> leftovers,
        HashSet<string> seenPaths,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;

        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }

        if (!Directory.Exists(full)) return;
        if (_safetyGuard.IsProtectedPath(full)) return;
        if (!seenPaths.Add(full)) return;

        long size = MeasureDirectorySize(full, ct);
        leftovers.Add(new ScanItem
        {
            Category = "Leftover Folders",
            Name = Path.GetFileName(full),
            Path = full,
            Description = description,
            SizeBytes = size,
            Risk = RiskLevel.Caution,
            IsDirectory = true,
            IsRegistry = false,
            LastModified = Directory.GetLastWriteTimeUtc(full),
            IsSelected = false,
        });
    }

    private static void TryAddRegistryLeftover(
        string keyPath,
        List<ScanItem> leftovers,
        HashSet<string> seenPaths)
    {
        if (!seenPaths.Add(keyPath)) return;
        if (!RegistryHelper.KeyExists(keyPath)) return;

        int lastSlash = keyPath.LastIndexOf('\\');
        string name = lastSlash >= 0 ? keyPath[(lastSlash + 1)..] : keyPath;

        leftovers.Add(new ScanItem
        {
            Category = "Leftover Registry Keys",
            Name = name,
            Path = keyPath,
            Description = "Leftover registry configuration key.",
            SizeBytes = 0,
            Risk = RiskLevel.Caution,
            IsDirectory = false,
            IsRegistry = true,
            IsSelected = false,
        });
    }

    private static IReadOnlyList<string> GetCandidateNames(string? appName)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(appName)) return names;

        var trimmed = SanitizeFolderSegment(appName.Trim());
        if (!string.IsNullOrWhiteSpace(trimmed) && !IsTooGeneric(trimmed))
        {
            names.Add(trimmed);
        }

        // Also try stripping trailing parentheticals like "App (64-bit)"
        var stripped = TrailingParenRegex().Replace(appName, string.Empty).Trim();
        stripped = SanitizeFolderSegment(stripped);
        if (!string.IsNullOrWhiteSpace(stripped) &&
            !IsTooGeneric(stripped) &&
            !names.Contains(stripped, StringComparer.OrdinalIgnoreCase))
        {
            names.Add(stripped);
        }

        return names;
    }

    private static IReadOnlyList<string> GetCandidatePublishers(string? publisher)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(publisher)) return list;

        var sanitized = SanitizeFolderSegment(publisher.Trim());
        if (!string.IsNullOrWhiteSpace(sanitized) && !IsTooGeneric(sanitized))
        {
            list.Add(sanitized);
        }

        return list;
    }

    private static bool IsTooGeneric(string name) =>
        name.Length < 3 || GenericNames.Contains(name);

    private static string SanitizeFolderSegment(string value)
    {
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            value = value.Replace(ch, ' ');
        }
        return value.Trim();
    }

    private static long MeasureDirectorySize(string path, CancellationToken ct)
    {
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", SafeEnumOptions))
            {
                ct.ThrowIfCancellationRequested();
                total += file.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Return partial size.
        }
        return total;
    }

    private static bool TryDeleteRegistryKeyTree(string keyPath, out string error)
    {
        error = string.Empty;
        if (!RegistryHelper.TryParse(keyPath, out var hive, out var subKey) || string.IsNullOrWhiteSpace(subKey))
        {
            error = "Invalid registry key path.";
            return false;
        }

        // Never allow deleting top-level roots like HKCU\Software.
        if (!subKey.Contains('\\'))
        {
            error = "Refused to delete top-level registry key.";
            return false;
        }

        int lastSlash = subKey.LastIndexOf('\\');
        string parentSubKey = subKey[..lastSlash];
        string childName = subKey[(lastSlash + 1)..];

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var parent = baseKey.OpenSubKey(parentSubKey, writable: true);
            if (parent is null) return true; // Already gone.
            parent.DeleteSubKeyTree(childName, throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------- uninstall command helpers

    private static async Task<CleanResult> UninstallStoreAppAsync(AppEntry app, CancellationToken ct)
    {
        string pkg = app.PackageFullName!;
        if (!StorePackageNameRegex().IsMatch(pkg))
        {
            return CleanResult.Failed(false, $"Invalid Store package name: {pkg}");
        }

        var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var run = await ProcessRunner.RunAsync(
            File.Exists(ps) ? ps : "powershell.exe",
            new[] { "-NoProfile", "-NonInteractive", "-Command", $"Remove-AppxPackage -Package '{pkg}'" },
            TimeSpan.FromMinutes(5),
            ct).ConfigureAwait(false);

        if (!run.Succeeded)
        {
            return CleanResult.Failed(false, $"Store uninstall failed for {app.Name}: {run.StandardError.Trim()}");
        }

        var ok = CleanResult.Empty(dryRun: false);
        ok.ItemsProcessed = 1;
        ok.Messages.Add($"Uninstalled Store app {app.Name}.");
        return ok;
    }

    internal static (string FileName, string Arguments) SplitCommandLine(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return (string.Empty, string.Empty);
        var cmd = command.Trim();

        if (cmd.StartsWith('"'))
        {
            int endQuote = cmd.IndexOf('"', 1);
            if (endQuote > 1)
            {
                return (cmd[1..endQuote], cmd[(endQuote + 1)..].TrimStart());
            }
        }

        var extracted = CommandLineHelper.ExtractExecutablePath(cmd);
        if (!string.IsNullOrWhiteSpace(extracted) && cmd.StartsWith(extracted, StringComparison.OrdinalIgnoreCase))
        {
            return (extracted, cmd[extracted.Length..].TrimStart());
        }

        int space = cmd.IndexOf(' ');
        return space > 0 ? (cmd[..space], cmd[(space + 1)..].TrimStart()) : (cmd, string.Empty);
    }

    private static bool IsMsiExec(string fileName) =>
        string.Equals(Path.GetFileName(fileName), "msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFileName(fileName), "msiexec", StringComparison.OrdinalIgnoreCase);

    private static string EnsureQuietMsiArguments(string arguments)
    {
        string updated = MsiInstallFlagRegex().Replace(arguments, "/X");
        if (!updated.Contains("/qn", StringComparison.OrdinalIgnoreCase) &&
            !updated.Contains("/quiet", StringComparison.OrdinalIgnoreCase))
        {
            updated = $"{updated} /qn /norestart".Trim();
        }
        return updated;
    }

    private static int? TryGetInt(RegistryKey key, string name)
    {
        try
        {
            var val = key.GetValue(name);
            return val switch
            {
                int i => i,
                long l => (int)l,
                string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) => parsed,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ParseInstallDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (DateTime.TryParseExact(raw.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
        {
            return new DateTimeOffset(dt);
        }
        return null;
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        return string.IsNullOrWhiteSpace(expanded) ? null : expanded;
    }

    private static string? GetJsonString(JsonElement obj, string propName) =>
        obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static string UnescapeVdf(string value) =>
        value.Replace(@"\\", @"\").Replace(@"\""", @"""");

    [GeneratedRegex(@"""((?:\\.|[^""])*)""\s+""((?:\\.|[^""])*)""", RegexOptions.Compiled)]
    private static partial Regex VdfPairRegex();

    [GeneratedRegex(@"\s*\([^)]*\)\s*$", RegexOptions.Compiled)]
    private static partial Regex TrailingParenRegex();

    [GeneratedRegex(@"^steam://uninstall/\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SteamUriRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._+-]+$", RegexOptions.Compiled)]
    private static partial Regex StorePackageNameRegex();

    [GeneratedRegex(@"(?i)(?:^|\s)/I(?=\{|[A-F0-9-])", RegexOptions.Compiled)]
    private static partial Regex MsiInstallFlagRegex();

    internal sealed record AppUninstallerOptions(
        string AppDataDirectory,
        string LocalAppDataDirectory,
        string ProgramDataDirectory,
        string HkcuSoftwareRoot,
        string EpicManifestsDirectory,
        IReadOnlyList<string>? SteamRootOverrides,
        bool IncludeStorePackages,
        DeleteMode LeftoverDeleteMode = DeleteMode.RecycleBin)
    {
        public static AppUninstallerOptions Default { get; } = new(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"HKCU\Software",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests"),
            null,
            IncludeStorePackages: true);
    }
}
