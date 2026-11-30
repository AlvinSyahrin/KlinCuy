using System.Runtime.InteropServices;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Infrastructure;
using CleanMyWindows.Platform.Security;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;

namespace CleanMyWindows.Platform.Persistence;

/// <summary>
/// Audits Windows persistence mechanisms (Run/RunOnce, Winlogon Shell/Userinit, IFEO Debugger,
/// AppInit_DLLs, LSA packages, and Services/Scheduled Tasks pointing to Temp/AppData) with plain-language explanations
/// and safe .reg backup + file quarantine removal.
/// </summary>
public sealed class PersistenceDetectorService : IPersistenceDetectorService
{
    private const string HkcuWinlogon = @"HKCU\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string HklmWinlogon = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    private const string HklmIfeo64 = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string HklmIfeo32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private const string HklmWindows64 = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows";
    private const string HklmWindows32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Windows";
    private const string HklmLsa = @"HKLM\SYSTEM\CurrentControlSet\Control\Lsa";
    private const string HklmServices = @"HKLM\SYSTEM\CurrentControlSet\Services";

    private static readonly (string KeyPath, PersistenceMechanism Mechanism, RegistryView View)[] RunLocations =
    {
        (@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", PersistenceMechanism.RunKey, RegistryView.Default),
        (@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", PersistenceMechanism.RunOnceKey, RegistryView.Default),
        (@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", PersistenceMechanism.RunKey, RegistryView.Registry64),
        (@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", PersistenceMechanism.RunOnceKey, RegistryView.Registry64),
        (@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", PersistenceMechanism.RunKey, RegistryView.Registry64),
    };

    private static readonly HashSet<string> ScriptLaunchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "powershell", "pwsh.exe", "pwsh",
        "cmd.exe", "cmd", "wscript.exe", "wscript", "cscript.exe", "cscript",
        "mshta.exe", "mshta", "rundll32.exe", "rundll32", "regsvr32.exe", "regsvr32",
        "bitsadmin.exe", "bitsadmin", "certutil.exe", "certutil",
    };

    private static readonly HashSet<string> ProtectedSystemBinaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "rundll32.exe", "regsvr32.exe", "explorer.exe", "userinit.exe",
        "svchost.exe", "bitsadmin.exe", "certutil.exe",
    };

    private static readonly Dictionary<string, HashSet<string>> DefaultLsaPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Authentication Packages"] = new(StringComparer.OrdinalIgnoreCase) { "msv1_0" },
        ["Notification Packages"] = new(StringComparer.OrdinalIgnoreCase) { "scecli" },
        ["Security Packages"] = new(StringComparer.OrdinalIgnoreCase)
        {
            "", "kerberos", "msv1_0", "schannel", "wdigest", "tspkg", "pku2u", "cloudap", "livessp",
        },
    };

    private readonly ISafetyGuard _safetyGuard;

    public PersistenceDetectorService(ISafetyGuard safetyGuard)
    {
        _safetyGuard = safetyGuard ?? throw new ArgumentNullException(nameof(safetyGuard));
    }

    public System.Threading.Tasks.Task<IReadOnlyList<PersistenceEntry>> ScanAsync(
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return System.Threading.Tasks.Task.Run<IReadOnlyList<PersistenceEntry>>(() =>
        {
            var findings = new List<PersistenceEntry>();

            progress?.Report(new ScanProgress(10, "Checking Run and RunOnce keys...", findings.Count));
            foreach (var (keyPath, mech, view) in RunLocations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScanRunKey(keyPath, mech, view, findings, cancellationToken);
            }

            progress?.Report(new ScanProgress(30, "Checking Winlogon Shell and Userinit...", findings.Count));
            ScanWinlogon(HklmWinlogon, isCurrentUser: false, findings, cancellationToken);
            ScanWinlogon(HkcuWinlogon, isCurrentUser: true, findings, cancellationToken);

            progress?.Report(new ScanProgress(45, "Checking Image File Execution Options...", findings.Count));
            ScanIfeo(HklmIfeo64, RegistryView.Registry64, findings, cancellationToken);
            ScanIfeo(HklmIfeo32, RegistryView.Registry64, findings, cancellationToken);

            progress?.Report(new ScanProgress(60, "Checking AppInit_DLLs...", findings.Count));
            ScanAppInitDlls(HklmWindows64, RegistryView.Registry64, findings, cancellationToken);
            ScanAppInitDlls(HklmWindows32, RegistryView.Registry64, findings, cancellationToken);

            progress?.Report(new ScanProgress(75, "Checking LSA packages...", findings.Count));
            ScanLsaPackages(findings, cancellationToken);

            progress?.Report(new ScanProgress(85, "Checking Services for suspicious paths...", findings.Count));
            ScanServices(findings, cancellationToken);

            progress?.Report(new ScanProgress(95, "Checking Scheduled Tasks for suspicious paths...", findings.Count));
            ScanScheduledTasks(findings, cancellationToken);

            progress?.Report(new ScanProgress(100, "Persistence scan complete", findings.Count));
            return findings;
        }, cancellationToken);
    }

    public async System.Threading.Tasks.Task<CleanResult> RemoveAsync(
        IEnumerable<PersistenceEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        bool dryRun = _safetyGuard.IsDryRun;
        var result = CleanResult.Empty(dryRun);

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var single = await RemoveSingleAsync(entry, dryRun, cancellationToken).ConfigureAwait(false);
            result.Merge(single);
        }

        return result;
    }

    internal static void ScanRunKey(
        string keyPath,
        PersistenceMechanism mechanism,
        RegistryView view,
        List<PersistenceEntry> findings,
        CancellationToken ct)
    {
        using var key = RegistryHelper.OpenKey(keyPath, writable: false, view);
        if (key is null) return;

        foreach (var valueName in key.GetValueNames())
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(valueName)) continue;

            string? rawValue = RegistryHelper.GetString(key, valueName);
            if (string.IsNullOrWhiteSpace(rawValue)) continue;

            var finding = EvaluateCommandPersistence(mechanism, valueName, keyPath, rawValue);
            if (finding is not null)
            {
                findings.Add(finding);
            }
        }
    }

    internal static PersistenceEntry? EvaluateCommandPersistence(
        PersistenceMechanism mechanism,
        string name,
        string location,
        string rawCommand)
    {
        string? exePath = CommandLineHelper.ExtractExecutablePath(rawCommand);
        bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);

        string exeName = string.IsNullOrWhiteSpace(exePath) ? string.Empty : Path.GetFileName(exePath);
        bool usesScriptLauncher = ScriptLaunchers.Contains(exeName);
        bool inSuspiciousLocation = !string.IsNullOrWhiteSpace(exePath) && MalwareScannerService.IsSuspiciousLocation(exePath);
        bool commandMentionsTempOrAppData = MentionsUserWritableDirectory(rawCommand);

        var reasons = new List<string>();
        RiskLevel risk = RiskLevel.Safe;

        if (usesScriptLauncher)
        {
            reasons.Add($"Uses script/command launcher '{exeName}' at startup, a technique commonly used to execute hidden payloads.");
            risk = RiskLevel.Critical;
        }

        if (inSuspiciousLocation || commandMentionsTempOrAppData)
        {
            bool isSignedRunInAppData =
                (mechanism is PersistenceMechanism.RunKey or PersistenceMechanism.RunOnceKey) &&
                !usesScriptLauncher &&
                isSigned &&
                IsAppDataNonTempLocation(exePath, rawCommand);

            if (isSignedRunInAppData)
            {
                reasons.Add("Points to a digitally signed executable in user AppData rather than Program Files.");
                if (risk < RiskLevel.Caution) risk = RiskLevel.Caution;
            }
            else
            {
                reasons.Add("Points to a user-writable Temp, AppData, or Public folder rather than Program Files.");
                risk = RiskLevel.Critical;
            }
        }

        if (!exists && !string.IsNullOrWhiteSpace(exePath))
        {
            reasons.Add($"Referenced target '{exePath}' does not exist on disk (orphaned or removed payload).");
            if (risk < RiskLevel.Caution) risk = RiskLevel.Caution;
        }
        else if (exists && !isSigned)
        {
            reasons.Add("Target executable is not digitally signed.");
            if (risk < RiskLevel.Caution) risk = RiskLevel.Caution;
        }

        if (reasons.Count == 0) return null;

        return new PersistenceEntry
        {
            Mechanism = mechanism,
            Name = name,
            Location = location,
            Value = rawCommand,
            FilePath = exePath,
            FileExists = exists,
            IsSigned = isSigned,
            Signer = signer,
            Reason = string.Join(" ", reasons),
            Risk = risk,
        };
    }

    internal static PersistenceEntry? EvaluateWinlogonShell(string location, string? shellValue, bool isCurrentUser)
    {
        if (string.IsNullOrWhiteSpace(shellValue)) return null;
        string trimmed = shellValue.Trim();

        if (!isCurrentUser)
        {
            string sysRootExplorer = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\explorer.exe");
            if (string.Equals(trimmed, "explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, sysRootExplorer, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        string? exePath = CommandLineHelper.ExtractExecutablePath(trimmed);
        bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);

        string reason = isCurrentUser
            ? $"Per-user Winlogon Shell override '{trimmed}' replaces the default Windows desktop shell on sign-in."
            : $"Winlogon Shell was modified from the default 'explorer.exe' to '{trimmed}', allowing arbitrary code execution at logon.";

        return new PersistenceEntry
        {
            Mechanism = PersistenceMechanism.WinlogonShell,
            Name = "Shell",
            Location = location,
            Value = shellValue,
            FilePath = exePath,
            FileExists = exists,
            IsSigned = isSigned,
            Signer = signer,
            Reason = reason,
            Risk = RiskLevel.Critical,
        };
    }

    internal static PersistenceEntry? EvaluateWinlogonUserinit(string location, string? userinitValue, bool isCurrentUser)
    {
        if (string.IsNullOrWhiteSpace(userinitValue)) return null;

        var parts = userinitValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!isCurrentUser && parts.Length == 1)
        {
            string sysUserinit = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "userinit.exe");
            string p = Environment.ExpandEnvironmentVariables(parts[0]);
            if (string.Equals(p, sysUserinit, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, "userinit.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        string? extraTarget = parts.FirstOrDefault(p =>
        {
            string expanded = Environment.ExpandEnvironmentVariables(p);
            string sysUserinit = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "userinit.exe");
            return !string.Equals(expanded, sysUserinit, StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(expanded, "userinit.exe", StringComparison.OrdinalIgnoreCase);
        }) ?? parts.FirstOrDefault();

        string? exePath = CommandLineHelper.ExtractExecutablePath(extraTarget);
        bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);

        return new PersistenceEntry
        {
            Mechanism = PersistenceMechanism.WinlogonUserinit,
            Name = "Userinit",
            Location = location,
            Value = userinitValue,
            FilePath = exePath,
            FileExists = exists,
            IsSigned = isSigned,
            Signer = signer,
            Reason = $"Winlogon Userinit contains non-standard startup command '{userinitValue}', which runs during every user login.",
            Risk = RiskLevel.Critical,
        };
    }

    internal static PersistenceEntry? EvaluateAppInitDlls(string location, string? dllsValue, int loadAppInit)
    {
        if (string.IsNullOrWhiteSpace(dllsValue)) return null;

        string? firstDll = dllsValue.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        string? exePath = firstDll is null ? null : Environment.ExpandEnvironmentVariables(firstDll.Trim('"'));
        bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);

        string activeText = loadAppInit != 0 ? "currently active (LoadAppInit_DLLs=1)" : "configured (LoadAppInit_DLLs=0)";
        return new PersistenceEntry
        {
            Mechanism = PersistenceMechanism.AppInitDlls,
            Name = "AppInit_DLLs",
            Location = location,
            Value = dllsValue,
            FilePath = exePath,
            FileExists = exists,
            IsSigned = isSigned,
            Signer = signer,
            Reason = $"AppInit_DLLs is {activeText} with '{dllsValue}', causing Windows to inject this DLL into user-mode GUI processes.",
            Risk = RiskLevel.Critical,
        };
    }

    internal static IEnumerable<PersistenceEntry> EvaluateLsaPackages(
        string location,
        string valueName,
        IEnumerable<string> packages)
    {
        if (!DefaultLsaPackages.TryGetValue(valueName, out var defaults)) yield break;

        foreach (var raw in packages)
        {
            string pkg = raw.Trim();
            if (string.IsNullOrEmpty(pkg) || defaults.Contains(pkg)) continue;

            string candidateDll = Path.IsPathFullyQualified(pkg)
                ? pkg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), pkg.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? pkg : pkg + ".dll");
            bool exists = File.Exists(candidateDll);
            (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(candidateDll) : (false, null);

            yield return new PersistenceEntry
            {
                Mechanism = PersistenceMechanism.Other,
                Name = $"{valueName}:{pkg}",
                Location = location,
                Value = pkg,
                FilePath = exists ? candidateDll : null,
                FileExists = exists,
                IsSigned = isSigned,
                Signer = signer,
                Reason = $"Non-standard LSA '{valueName}' entry '{pkg}' loads inside LSASS at boot and can intercept credentials.",
                Risk = RiskLevel.Critical,
            };
        }
    }

    private static void ScanWinlogon(
        string keyPath,
        bool isCurrentUser,
        List<PersistenceEntry> findings,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var key = RegistryHelper.OpenKey(keyPath, writable: false, RegistryView.Registry64);
        if (key is null) return;

        var shellHit = EvaluateWinlogonShell(keyPath, RegistryHelper.GetString(key, "Shell"), isCurrentUser);
        if (shellHit is not null) findings.Add(shellHit);

        var userinitHit = EvaluateWinlogonUserinit(keyPath, RegistryHelper.GetString(key, "Userinit"), isCurrentUser);
        if (userinitHit is not null) findings.Add(userinitHit);
    }

    private static void ScanIfeo(
        string rootPath,
        RegistryView view,
        List<PersistenceEntry> findings,
        CancellationToken ct)
    {
        using var rootKey = RegistryHelper.OpenKey(rootPath, writable: false, view);
        if (rootKey is null) return;

        foreach (var targetExe in rootKey.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            string subPath = $@"{rootPath}\{targetExe}";
            using var subKey = RegistryHelper.OpenKey(subPath, writable: false, view);
            if (subKey is null) continue;

            string? debugger = RegistryHelper.GetString(subKey, "Debugger");
            if (string.IsNullOrWhiteSpace(debugger)) continue;

            string? exePath = CommandLineHelper.ExtractExecutablePath(debugger);
            bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
            (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);
            bool isKnownDevDebugger = string.Equals(Path.GetFileName(exePath), "vsjitdebugger.exe", StringComparison.OrdinalIgnoreCase);

            findings.Add(new PersistenceEntry
            {
                Mechanism = PersistenceMechanism.ImageFileExecutionOptions,
                Name = targetExe,
                Location = subPath,
                Value = debugger,
                FilePath = exePath,
                FileExists = exists,
                IsSigned = isSigned,
                Signer = signer,
                Reason = $"Image File Execution Options redirects '{targetExe}' to launch '{debugger}' whenever '{targetExe}' starts.",
                Risk = isKnownDevDebugger ? RiskLevel.Caution : RiskLevel.Critical,
            });
        }
    }

    private static void ScanAppInitDlls(
        string keyPath,
        RegistryView view,
        List<PersistenceEntry> findings,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var key = RegistryHelper.OpenKey(keyPath, writable: false, view);
        if (key is null) return;

        string? dlls = RegistryHelper.GetString(key, "AppInit_DLLs");
        int loadFlag = key.GetValue("LoadAppInit_DLLs") is int v ? v : 0;

        var hit = EvaluateAppInitDlls(keyPath, dlls, loadFlag);
        if (hit is not null) findings.Add(hit);
    }

    private static void ScanLsaPackages(List<PersistenceEntry> findings, CancellationToken ct)
    {
        using var key = RegistryHelper.OpenKey(HklmLsa, writable: false, RegistryView.Registry64);
        if (key is null) return;

        foreach (var valueName in DefaultLsaPackages.Keys)
        {
            ct.ThrowIfCancellationRequested();
            var raw = key.GetValue(valueName);
            IEnumerable<string> packages = raw switch
            {
                string[] arr => arr,
                string s => s.Split(new[] { ' ', ';', ',' }, StringSplitOptions.RemoveEmptyEntries),
                _ => Array.Empty<string>(),
            };

            findings.AddRange(EvaluateLsaPackages(HklmLsa, valueName, packages));
        }
    }

    private static void ScanServices(List<PersistenceEntry> findings, CancellationToken ct)
    {
        using var root = RegistryHelper.OpenKey(HklmServices, writable: false, RegistryView.Registry64);
        if (root is null) return;

        foreach (var svcName in root.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            string svcPath = $@"{HklmServices}\{svcName}";
            using var svcKey = RegistryHelper.OpenKey(svcPath, writable: false, RegistryView.Registry64);
            if (svcKey is null) continue;

            string? imagePath = RegistryHelper.GetString(svcKey, "ImagePath");
            if (string.IsNullOrWhiteSpace(imagePath)) continue;

            string? exePath = CommandLineHelper.ExtractExecutablePath(imagePath);
            string exeName = string.IsNullOrWhiteSpace(exePath) ? string.Empty : Path.GetFileName(exePath);
            bool inSuspiciousLoc = (!string.IsNullOrWhiteSpace(exePath) && MalwareScannerService.IsSuspiciousLocation(exePath))
                                   || MentionsUserWritableDirectory(imagePath);
            bool usesScript = ScriptLaunchers.Contains(exeName);

            if (!inSuspiciousLoc && !usesScript) continue;

            bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
            (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);

            string reason = usesScript
                ? $"Windows service '{svcName}' executes via script/command interpreter '{exeName}', a common persistence pattern."
                : $"Windows service '{svcName}' points to a binary inside a Temp/AppData/Public folder ('{imagePath}').";

            findings.Add(new PersistenceEntry
            {
                Mechanism = PersistenceMechanism.Service,
                Name = svcName,
                Location = svcPath,
                Value = imagePath,
                FilePath = exePath,
                FileExists = exists,
                IsSigned = isSigned,
                Signer = signer,
                Reason = reason,
                Risk = RiskLevel.Critical,
            });
        }
    }

    private static void ScanScheduledTasks(List<PersistenceEntry> findings, CancellationToken ct)
    {
        try
        {
            using var ts = new TaskService();
            foreach (var task in ts.AllTasks)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (task.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                    var definition = task.Definition;
                    if (definition is null) continue;

                    var exec = definition.Actions.OfType<ExecAction>().FirstOrDefault();
                    if (exec is null) continue;

                    string cmd = string.IsNullOrWhiteSpace(exec.Arguments) ? exec.Path : $"{exec.Path} {exec.Arguments}";
                    string? exePath = CommandLineHelper.ExtractExecutablePath(exec.Path);
                    string exeName = string.IsNullOrWhiteSpace(exePath) ? string.Empty : Path.GetFileName(exePath);

                    bool inSuspiciousLoc = (!string.IsNullOrWhiteSpace(exePath) && MalwareScannerService.IsSuspiciousLocation(exePath))
                                           || MentionsUserWritableDirectory(cmd);
                    bool usesScript = ScriptLaunchers.Contains(exeName);

                    if (!inSuspiciousLoc && !usesScript) continue;

                    bool exists = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
                    (bool isSigned, string? signer) = exists ? AuthenticodeHelper.CheckSignature(exePath) : (false, null);

                    string reason = inSuspiciousLoc
                        ? $"Scheduled task '{task.Path}' executes a file from Temp/AppData/Public ('{cmd}')."
                        : $"Scheduled task '{task.Path}' invokes script launcher '{exeName}' ('{cmd}').";

                    findings.Add(new PersistenceEntry
                    {
                        Mechanism = PersistenceMechanism.ScheduledTask,
                        Name = task.Path,
                        Location = task.Path,
                        Value = cmd,
                        FilePath = exePath,
                        FileExists = exists,
                        IsSigned = isSigned,
                        Signer = signer,
                        Reason = reason,
                        Risk = RiskLevel.Critical,
                    });
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException or InvalidOperationException)
                {
                    // Skip individual inaccessible or corrupted task
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            // Task Scheduler unavailable
        }
    }

    private async System.Threading.Tasks.Task<CleanResult> RemoveSingleAsync(
        PersistenceEntry entry,
        bool dryRun,
        CancellationToken ct)
    {
        if (entry.Mechanism == PersistenceMechanism.ScheduledTask)
        {
            return await RemoveScheduledTaskPersistenceAsync(entry, dryRun, ct).ConfigureAwait(false);
        }

        if (RegistryHelper.KeyExists(entry.Location, RegistryView.Registry64) ||
            RegistryHelper.KeyExists(entry.Location, RegistryView.Default))
        {
            var backup = await _safetyGuard.BackupRegistryKeyAsync(
                entry.Location,
                $"Backup persistence key '{entry.Location}' before neutralizing '{entry.Name}'",
                ct).ConfigureAwait(false);

            if (backup is null && !dryRun)
            {
                return CleanResult.Failed(dryRun, $"Failed to create .reg backup for '{entry.Location}'.");
            }
        }

        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would neutralize persistence '{entry.Name}' at '{entry.Location}'.");
            return sim;
        }

        try
        {
            bool updated;
            switch (entry.Mechanism)
            {
                case PersistenceMechanism.RunKey:
                case PersistenceMechanism.RunOnceKey:
                    updated = TryDeleteRegistryValue(entry.Location, entry.Name);
                    break;

                case PersistenceMechanism.WinlogonShell:
                    updated = entry.Location.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase)
                        ? TryDeleteRegistryValue(entry.Location, "Shell")
                        : TrySetRegistryStringValue(entry.Location, "Shell", "explorer.exe");
                    break;

                case PersistenceMechanism.WinlogonUserinit:
                    if (entry.Location.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase))
                    {
                        updated = TryDeleteRegistryValue(entry.Location, "Userinit");
                    }
                    else
                    {
                        string defaultUserinit = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "userinit.exe") + ",";
                        updated = TrySetRegistryStringValue(entry.Location, "Userinit", defaultUserinit);
                    }
                    break;

                case PersistenceMechanism.ImageFileExecutionOptions:
                    updated = TryDeleteRegistryValue(entry.Location, "Debugger");
                    break;

                case PersistenceMechanism.AppInitDlls:
                    updated = TrySetRegistryStringValue(entry.Location, "AppInit_DLLs", string.Empty) &&
                              TrySetRegistryDwordValue(entry.Location, "LoadAppInit_DLLs", 0);
                    break;

                case PersistenceMechanism.Service:
                    var scRun = await ProcessRunner.RunAsync(
                        ProcessRunner.SystemTool("sc.exe"),
                        new[] { "config", entry.Name, "start=", "disabled" },
                        TimeSpan.FromSeconds(30),
                        ct).ConfigureAwait(false);
                    if (!scRun.Succeeded)
                    {
                        string detail = string.IsNullOrWhiteSpace(scRun.StandardError) ? scRun.StandardOutput.Trim() : scRun.StandardError.Trim();
                        return CleanResult.Failed(false, $"Failed to disable service '{entry.Name}' (Administrator privileges may be required): {detail}");
                    }
                    updated = true;
                    break;

                case PersistenceMechanism.Other:
                    updated = TryRemoveLsaPackage(entry);
                    break;

                default:
                    updated = false;
                    break;
            }

            if (!updated)
            {
                return CleanResult.Failed(false, $"Access denied modifying '{entry.Location}' for '{entry.Name}'. Run KlinCuy as Administrator.");
            }

            await QuarantineTargetFileIfSafeAsync(entry, ct).ConfigureAwait(false);

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"Neutralized persistence entry '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to remove '{entry.Name}': {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task<CleanResult> RemoveScheduledTaskPersistenceAsync(
        PersistenceEntry entry,
        bool dryRun,
        CancellationToken ct)
    {
        if (dryRun)
        {
            var sim = CleanResult.Empty(true);
            sim.ItemsProcessed = 1;
            sim.Messages.Add($"[Dry-Run] Would export XML and delete scheduled task '{entry.Name}'.");
            return sim;
        }

        try
        {
            using var ts = new TaskService();
            using var task = ts.GetTask(entry.Name);
            if (task is null)
            {
                var skipped = CleanResult.Empty(false);
                skipped.ItemsSkipped = 1;
                skipped.Messages.Add($"Scheduled task '{entry.Name}' was not found.");
                return skipped;
            }

            Directory.CreateDirectory(_safetyGuard.BackupDirectory);
            string safeName = string.Join("_", entry.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            string file = Path.Combine(_safetyGuard.BackupDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}_persistence_task_{safeName}.xml");
            await File.WriteAllTextAsync(file, task.Xml, ct).ConfigureAwait(false);
            task.Folder.DeleteTask(task.Name, exceptionOnNotExists: false);

            await QuarantineTargetFileIfSafeAsync(entry, ct).ConfigureAwait(false);

            var result = CleanResult.Empty(false);
            result.ItemsProcessed = 1;
            result.Messages.Add($"Removed suspicious scheduled task '{entry.Name}'.");
            return result;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or IOException)
        {
            return CleanResult.Failed(false, $"Failed to remove scheduled task '{entry.Name}': {ex.Message}");
        }
    }

    private async System.Threading.Tasks.Task QuarantineTargetFileIfSafeAsync(PersistenceEntry entry, CancellationToken ct)
    {
        if (!entry.FileExists || string.IsNullOrWhiteSpace(entry.FilePath)) return;
        if (entry.IsSigned && entry.Risk != RiskLevel.Critical) return;
        if (!File.Exists(entry.FilePath)) return;
        if (_safetyGuard.IsProtectedPath(entry.FilePath)) return;

        string fileName = Path.GetFileName(entry.FilePath);
        if (ProtectedSystemBinaries.Contains(fileName)) return;

        await _safetyGuard.QuarantineFileAsync(entry.FilePath, entry.Reason, ct).ConfigureAwait(false);
    }

    private static bool TryDeleteRegistryValue(string keyPath, string valueName)
    {
        var view = keyPath.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ? RegistryView.Registry64 : RegistryView.Default;
        using var key = RegistryHelper.OpenKey(keyPath, writable: true, view);
        if (key is null) return false;
        key.DeleteValue(valueName, throwOnMissingValue: false);
        return true;
    }

    private static bool TrySetRegistryStringValue(string keyPath, string valueName, string value)
    {
        var view = keyPath.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ? RegistryView.Registry64 : RegistryView.Default;
        using var key = RegistryHelper.OpenKey(keyPath, writable: true, view);
        if (key is null) return false;
        key.SetValue(valueName, value, RegistryValueKind.String);
        return true;
    }

    private static bool TrySetRegistryDwordValue(string keyPath, string valueName, int value)
    {
        var view = keyPath.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ? RegistryView.Registry64 : RegistryView.Default;
        using var key = RegistryHelper.OpenKey(keyPath, writable: true, view);
        if (key is null) return false;
        key.SetValue(valueName, value, RegistryValueKind.DWord);
        return true;
    }

    private static bool TryRemoveLsaPackage(PersistenceEntry entry)
    {
        int colon = entry.Name.IndexOf(':');
        if (colon <= 0) return false;

        string valueName = entry.Name[..colon];
        string targetPkg = entry.Name[(colon + 1)..];

        using var key = RegistryHelper.OpenKey(entry.Location, writable: true, RegistryView.Registry64);
        if (key is null) return false;

        if (key.GetValue(valueName) is string[] existing)
        {
            var filtered = existing.Where(p => !string.Equals(p.Trim(), targetPkg, StringComparison.OrdinalIgnoreCase)).ToArray();
            key.SetValue(valueName, filtered, RegistryValueKind.MultiString);
        }
        else if (key.GetValue(valueName) is string strVal)
        {
            var filtered = strVal.Split(new[] { ' ', ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !string.Equals(p.Trim(), targetPkg, StringComparison.OrdinalIgnoreCase));
            key.SetValue(valueName, string.Join(" ", filtered), RegistryValueKind.String);
        }
        return true;
    }

    internal static bool IsAppDataNonTempLocation(string? exePath, string rawCommand)
    {
        string expandedCmd = string.IsNullOrWhiteSpace(rawCommand) ? string.Empty : Environment.ExpandEnvironmentVariables(rawCommand);
        string tempRoot = NormalizeDirPrefix(Path.GetTempPath());
        string appDataRoot = NormalizeDirPrefix(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        string localAppDataRoot = NormalizeDirPrefix(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                string full = Path.GetFullPath(exePath);
                if (!string.IsNullOrEmpty(tempRoot) && full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if ((!string.IsNullOrEmpty(appDataRoot) && full.StartsWith(appDataRoot, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(localAppDataRoot) && full.StartsWith(localAppDataRoot, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Fall through to command check
            }
        }

        if (rawCommand.Contains("%TEMP%", StringComparison.OrdinalIgnoreCase) ||
            rawCommand.Contains("%TMP%", StringComparison.OrdinalIgnoreCase) ||
            rawCommand.Contains("%PUBLIC%", StringComparison.OrdinalIgnoreCase) ||
            expandedCmd.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase) ||
            expandedCmd.Contains(@"\Windows\Temp\", StringComparison.OrdinalIgnoreCase) ||
            expandedCmd.Contains(@"\Users\Public\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return rawCommand.Contains("%APPDATA%", StringComparison.OrdinalIgnoreCase) ||
               rawCommand.Contains("%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase) ||
               expandedCmd.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDirPrefix(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    private static bool MentionsUserWritableDirectory(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        string expanded = Environment.ExpandEnvironmentVariables(command);
        return command.Contains("%TEMP%", StringComparison.OrdinalIgnoreCase) ||
               command.Contains("%TMP%", StringComparison.OrdinalIgnoreCase) ||
               command.Contains("%APPDATA%", StringComparison.OrdinalIgnoreCase) ||
               command.Contains("%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase) ||
               command.Contains("%PUBLIC%", StringComparison.OrdinalIgnoreCase) ||
               expanded.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase) ||
               expanded.Contains(@"\Users\Public\", StringComparison.OrdinalIgnoreCase) ||
               expanded.Contains(@"\Windows\Temp\", StringComparison.OrdinalIgnoreCase);
    }
}
