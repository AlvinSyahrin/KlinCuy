using System.Diagnostics;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Cleaners;
using CleanMyWindows.Platform.Infrastructure;
using CleanMyWindows.Platform.Storage;
using CleanMyWindows.Platform.Uninstaller;
using Microsoft.Win32;

namespace CleanMyWindows.Core.Tests;

public sealed class CleanersTests : IDisposable
{
    private readonly string _sandbox;
    private readonly AppPaths _paths;
    private readonly List<string> _createdTestRegistryKeys = new();

    public CleanersTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "cmw-cleaners-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        _paths = new AppPaths(Path.Combine(_sandbox, "appdata"));
    }

    public void Dispose()
    {
        foreach (var regSubKey in _createdTestRegistryKeys)
        {
            try
            {
                using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
                hkcu.DeleteSubKeyTree(regSubKey, throwOnMissingSubKey: false);
            }
            catch (Exception)
            {
                // Best effort test cleanup.
            }
        }

        try
        {
            // Remove any junctions first so Directory.Delete doesn't follow or fail on links.
            if (Directory.Exists(_sandbox))
            {
                foreach (var dir in Directory.GetDirectories(_sandbox, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(dir);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        Directory.Delete(dir, false);
                    }
                }
                Directory.Delete(_sandbox, recursive: true);
            }
        }
        catch (Exception)
        {
            // Ignore locked file handles if any.
        }
    }

    // ================================================================ JunkCleanerService

    [Fact]
    public void JunkCleaner_DefaultTargets_ContainsAtLeast28SafeTargetsAndNoSensitiveData()
    {
        var guard = new SafetyGuard(_paths);
        var cleaner = new JunkCleanerService(guard);

        Assert.True(cleaner.Targets.Count >= 28, $"Expected >= 28 targets, got {cleaner.Targets.Count}");

        var allNames = string.Join(" | ", cleaner.Targets.Select(t => t.Name));
        string[] expectedKeywords =
        {
            "Windows Temp", "Windows Update", "Delivery Optimization", "Prefetch",
            "Thumbnail", "Crash Dumps", "Recycle Bin", "DirectX", "NVIDIA", "AMD",
            "Chrome", "Edge", "Firefox", "Brave", "Opera", "Discord", "Slack",
            "Teams", "Zoom", "Spotify", "VS Code", "JetBrains", "Steam",
            "Epic Games", "Adobe", "npm", "pip", "NuGet"
        };

        foreach (var keyword in expectedKeywords)
        {
            Assert.Contains(keyword, allNames, StringComparison.OrdinalIgnoreCase);
        }

        var forbiddenTerms = new[] { "Cookies", "Login Data", "Passwords", "System32", "SysWOW64", "WinSxS" };
        foreach (var target in cleaner.Targets)
        {
            foreach (var forbidden in forbiddenTerms)
            {
                Assert.DoesNotContain(forbidden, target.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(forbidden, target.Description, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task JunkCleaner_ScanAndClean_RespectsDryRunAndSkipsLockedFilesGracefully()
    {
        var tempDir = Path.Combine(_sandbox, "junk-temp");
        var cautionDir = Path.Combine(_sandbox, "junk-prefetch");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(cautionDir);

        var unlocked1 = Path.Combine(tempDir, "a.tmp");
        var unlocked2 = Path.Combine(tempDir, "b.tmp");
        var locked = Path.Combine(tempDir, "locked.tmp");
        var pfFile = Path.Combine(cautionDir, "APP.PF");

        await File.WriteAllBytesAsync(unlocked1, new byte[500]);
        await File.WriteAllBytesAsync(unlocked2, new byte[700]);
        await File.WriteAllBytesAsync(locked, new byte[300]);
        await File.WriteAllBytesAsync(pfFile, new byte[400]);

        var targets = new List<JunkCleanerService.JunkTarget>
        {
            new("test-temp", "Windows System", "Test Temp", "Test temp files", RiskLevel.Safe, () => new[] { tempDir }),
            new("test-caution", "Windows System", "Test Prefetch", "Test prefetch", RiskLevel.Caution, () => new[] { cautionDir }, new[] { "*.pf" }),
        };

        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var cleaner = new JunkCleanerService(guard, targets);

        var scanned = await cleaner.ScanAsync();
        Assert.Equal(2, scanned.Count);

        var safeItem = Assert.Single(scanned, s => s.Name == "Test Temp");
        var cautionItem = Assert.Single(scanned, s => s.Name == "Test Prefetch");
        Assert.True(safeItem.IsSelected);
        Assert.False(cautionItem.IsSelected);
        Assert.Equal(1500, safeItem.SizeBytes);

        // Dry-Run leaves everything intact
        var dryResult = await cleaner.CleanAsync(new[] { safeItem });
        Assert.True(dryResult.WasDryRun);
        Assert.True(dryResult.Success);
        Assert.Equal(1500, dryResult.BytesFreed);
        Assert.True(File.Exists(unlocked1));
        Assert.True(File.Exists(locked));

        // Live run deletes unlocked files and gracefully skips locked file
        guard.IsDryRun = false;
        CleanResult liveResult;
        using (var lockStream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            liveResult = await cleaner.CleanAsync(new[] { safeItem });
        }

        Assert.False(liveResult.WasDryRun);
        Assert.True(liveResult.Success);
        Assert.Equal(2, liveResult.ItemsProcessed);
        Assert.Equal(1, liveResult.ItemsSkipped);
        Assert.Equal(1200, liveResult.BytesFreed);
        Assert.False(File.Exists(unlocked1));
        Assert.False(File.Exists(unlocked2));
        Assert.True(File.Exists(locked));
        Assert.True(Directory.Exists(tempDir)); // Keep root directory intact
    }

    [Fact]
    public async Task JunkCleaner_RecycleBinTarget_SkipsDesktopIniInSidFolders()
    {
        var sidFolder = Path.Combine(_sandbox, "$Recycle.Bin", "S-1-5-21-123456789-1001");
        Directory.CreateDirectory(sidFolder);

        var desktopIni = Path.Combine(sidFolder, "desktop.ini");
        var trashedFile = Path.Combine(sidFolder, "$R123456.txt");
        await File.WriteAllTextAsync(desktopIni, "[.ShellClassInfo]\r\nCLSID={645FF040-5081-101B-9F08-00AA002F954E}");
        await File.WriteAllBytesAsync(trashedFile, new byte[250]);

        var targets = new List<JunkCleanerService.JunkTarget>
        {
            new("recycle-bin", "Windows System", "Recycle Bin", "Recycle Bin test", RiskLevel.Caution, () => new[] { sidFolder }, ForcePermanent: true),
        };

        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var cleaner = new JunkCleanerService(guard, targets);

        var scanned = await cleaner.ScanAsync();
        var item = Assert.Single(scanned);
        Assert.Equal(250, item.SizeBytes);

        var cleanResult = await cleaner.CleanAsync(scanned);
        Assert.True(cleanResult.Success);
        Assert.Equal(1, cleanResult.ItemsProcessed);
        Assert.True(File.Exists(desktopIni));
        Assert.False(File.Exists(trashedFile));
    }

    // ================================================================ AppUninstallerService

    [Fact]
    public void AppUninstaller_ParsesSteamVdfAndManifests()
    {
        var steamRoot = Path.Combine(_sandbox, "Steam");
        var library2 = Path.Combine(_sandbox, "SteamLibrary2");
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps", "common", "GameOne"));
        Directory.CreateDirectory(Path.Combine(library2, "steamapps", "common", "GameTwo"));

        var escapedLib2 = library2.Replace(@"\", @"\\");
        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
            $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path"		"{{steamRoot.Replace(@"\", @"\\")}}"
                }
                "1"
                {
                    "path"		"{{escapedLib2}}"
                }
            }
            """);

        File.WriteAllText(Path.Combine(steamRoot, "steamapps", "appmanifest_100.acf"),
            """
            "AppState"
            {
                "appid"		"100"
                "name"		"Game One"
                "installdir"		"GameOne"
                "SizeOnDisk"		"1048576"
                "LastUpdated"		"1700000000"
            }
            """);

        File.WriteAllText(Path.Combine(library2, "steamapps", "appmanifest_200.acf"),
            """
            "AppState"
            {
                "appid"		"200"
                "name"		"Game Two"
                "installdir"		"GameTwo"
                "SizeOnDisk"		"2097152"
                "LastUpdated"		"1700001000"
            }
            """);

        var guard = new SafetyGuard(_paths);
        var options = new AppUninstallerService.AppUninstallerOptions(
            _sandbox, _sandbox, _sandbox, @"HKCU\Software",
            Path.Combine(_sandbox, "EpicManifests"),
            new[] { steamRoot },
            IncludeStorePackages: false);
        var service = new AppUninstallerService(guard, options);

        var steamApps = service.ReadSteamApps(CancellationToken.None);
        Assert.Equal(2, steamApps.Count);
        Assert.Contains(steamApps, a => a.Name == "Game One" && a.EstimatedSizeBytes == 1048576 && a.UninstallString == "steam://uninstall/100");
        Assert.Contains(steamApps, a => a.Name == "Game Two" && a.EstimatedSizeBytes == 2097152 && a.UninstallString == "steam://uninstall/200");
    }

    [Fact]
    public void AppUninstaller_ParsesEpicManifests_AndSkipsIncompleteOrDlc()
    {
        var epicDir = Path.Combine(_sandbox, "EpicManifests");
        Directory.CreateDirectory(epicDir);

        File.WriteAllText(Path.Combine(epicDir, "main.item"),
            """
            {
                "DisplayName": "Unreal Sample Game",
                "InstallLocation": "C:\\Games\\UnrealSample",
                "InstallSize": 536870912,
                "AppName": "UnrealSampleMain",
                "MainGameAppName": "UnrealSampleMain",
                "AppVersionString": "1.2.3",
                "bIsIncompleteInstall": false
            }
            """);

        File.WriteAllText(Path.Combine(epicDir, "dlc.item"),
            """
            {
                "DisplayName": "Unreal Sample DLC",
                "InstallLocation": "C:\\Games\\UnrealSample\\DLC",
                "InstallSize": 1024,
                "AppName": "UnrealSampleDlc1",
                "MainGameAppName": "UnrealSampleMain",
                "bIsIncompleteInstall": false
            }
            """);

        File.WriteAllText(Path.Combine(epicDir, "incomplete.item"),
            """
            {
                "DisplayName": "Broken Download",
                "InstallLocation": "C:\\Games\\Broken",
                "InstallSize": 100,
                "AppName": "BrokenApp",
                "bIsIncompleteInstall": true
            }
            """);

        var guard = new SafetyGuard(_paths);
        var options = new AppUninstallerService.AppUninstallerOptions(
            _sandbox, _sandbox, _sandbox, @"HKCU\Software",
            epicDir,
            Array.Empty<string>(),
            IncludeStorePackages: false);
        var service = new AppUninstallerService(guard, options);

        var epicApps = service.ReadEpicApps(CancellationToken.None);
        var single = Assert.Single(epicApps);
        Assert.Equal("Unreal Sample Game", single.Name);
        Assert.Equal("Epic Games", single.Publisher);
        Assert.Equal(536870912, single.EstimatedSizeBytes);
        Assert.Equal("1.2.3", single.Version);
    }

    [Fact]
    public async Task AppUninstaller_UninstallDryRun_AndLeftoversScanAndClean()
    {
        var appData = Path.Combine(_sandbox, "Roaming");
        var localAppData = Path.Combine(_sandbox, "Local");
        var programData = Path.Combine(_sandbox, "ProgramData");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);
        Directory.CreateDirectory(programData);

        string uniqueAppName = "CMWTestApp_" + Guid.NewGuid().ToString("N")[..8];
        var leftoverFolder = Path.Combine(appData, uniqueAppName);
        Directory.CreateDirectory(leftoverFolder);
        await File.WriteAllBytesAsync(Path.Combine(leftoverFolder, "settings.json"), new byte[256]);

        string regSubKey = $@"Software\{uniqueAppName}";
        _createdTestRegistryKeys.Add(regSubKey);
        using (var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default))
        using (var created = hkcu.CreateSubKey(regSubKey))
        {
            created.SetValue("LastRun", "test");
        }

        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var options = new AppUninstallerService.AppUninstallerOptions(
            appData, localAppData, programData, @"HKCU\Software",
            Path.Combine(_sandbox, "Epic"),
            Array.Empty<string>(),
            IncludeStorePackages: false,
            LeftoverDeleteMode: DeleteMode.Permanent);
        var service = new AppUninstallerService(guard, options);

        var entry = new AppEntry
        {
            Name = uniqueAppName,
            Publisher = "TestVendor",
            UninstallString = "\"C:\\NonExistent\\uninstall.exe\" /S",
        };

        var dryUninstall = await service.UninstallAsync(entry);
        Assert.True(dryUninstall.WasDryRun);
        Assert.Equal(1, dryUninstall.ItemsProcessed);

        var leftovers = await service.ScanLeftoversAsync(entry);
        Assert.Contains(leftovers, l => !l.IsRegistry && l.IsDirectory && l.Path.Equals(leftoverFolder, StringComparison.OrdinalIgnoreCase) && l.SizeBytes == 256);
        Assert.Contains(leftovers, l => l.IsRegistry && l.Path.Equals($@"HKCU\{regSubKey}", StringComparison.OrdinalIgnoreCase));

        // Dry-run clean leaves folder & registry key untouched
        var dryClean = await service.CleanLeftoversAsync(leftovers);
        Assert.True(dryClean.WasDryRun);
        Assert.True(dryClean.Success);
        Assert.True(Directory.Exists(leftoverFolder));
        Assert.True(RegistryHelper.KeyExists($@"HKCU\{regSubKey}"));

        // Live clean backs up registry key and removes both leftovers
        guard.IsDryRun = false;
        var liveClean = await service.CleanLeftoversAsync(leftovers);
        Assert.True(liveClean.Success);
        Assert.Equal(2, liveClean.ItemsProcessed);
        Assert.False(Directory.Exists(leftoverFolder));
        Assert.False(RegistryHelper.KeyExists($@"HKCU\{regSubKey}"));
        Assert.Single(await guard.GetBackupRecordsAsync());
    }

    // ================================================================ StorageAnalyzerService

    [Fact]
    public async Task StorageAnalyzer_ComputesTreeSortedBySize_RespectsMaxDepth_AndSkipsJunctions()
    {
        var root = Path.Combine(_sandbox, "storage-root");
        var smallDir = Path.Combine(root, "small");
        var bigDir = Path.Combine(root, "big");
        var deepDir = Path.Combine(bigDir, "level2", "level3");
        Directory.CreateDirectory(smallDir);
        Directory.CreateDirectory(deepDir);

        await File.WriteAllBytesAsync(Path.Combine(root, "root.bin"), new byte[100]);
        await File.WriteAllBytesAsync(Path.Combine(smallDir, "s.bin"), new byte[200]);
        await File.WriteAllBytesAsync(Path.Combine(bigDir, "b.bin"), new byte[500]);
        await File.WriteAllBytesAsync(Path.Combine(deepDir, "deep.bin"), new byte[1000]);

        // Create an NTFS junction pointing back to bigDir (would double-count or loop if followed!)
        var junctionPath = Path.Combine(smallDir, "loop-junction");
        TryCreateJunction(junctionPath, bigDir);

        var analyzer = new StorageAnalyzerService();
        Assert.NotEmpty(analyzer.GetDrives());

        var tree = await analyzer.AnalyzeAsync(root, maxDepth: 2);

        Assert.Equal(1800, tree.SizeBytes); // 100 + 200 + 500 + 1000 (junction NOT double-counted!)
        Assert.Equal(4, tree.FileCount);
        Assert.Equal("big", tree.Children[0].Name);
        Assert.Equal(1500, tree.Children[0].SizeBytes);
        Assert.Equal(tree, tree.Children[0].Parent);
        Assert.Equal(1500d / 1800d, tree.Children[0].FractionOfParent, 6);

        // Check maxDepth=1 trims grandchildren while keeping accurate parent SizeBytes
        var shallow = await analyzer.AnalyzeAsync(root, maxDepth: 1);
        Assert.Equal(1800, shallow.SizeBytes);
        var shallowBig = Assert.Single(shallow.Children, c => c.Name == "big");
        Assert.Equal(1500, shallowBig.SizeBytes);
        Assert.Empty(shallowBig.Children);
    }

    // ================================================================ LargeAndDuplicatesService

    [Fact]
    public async Task LargeAndDuplicates_FindsLargeFiles_AndRuns3StageDuplicateDetection()
    {
        var root = Path.Combine(_sandbox, "dup-root");
        Directory.CreateDirectory(Path.Combine(root, "sub"));

        // Large files test
        var large1 = Path.Combine(root, "large1.dat");
        var large2 = Path.Combine(root, "large2.dat");
        var tiny = Path.Combine(root, "tiny.dat");
        await File.WriteAllBytesAsync(large1, new byte[20_000]);
        await File.WriteAllBytesAsync(large2, new byte[30_000]);
        await File.WriteAllBytesAsync(tiny, new byte[100]);

        // 3-stage duplicate detection test (20KB files):
        // Group A: 3 identical files with distinct timestamps (20,000 bytes -> wasted = 40,000)
        var payloadA = CreateDeterministicBytes(20_000, seed: 42);
        var dupOldest = Path.Combine(root, "dupA_oldest.bin");
        var dupMiddle = Path.Combine(root, "sub", "dupA_middle.bin");
        var dupNewest = Path.Combine(root, "sub", "dupA_newest.bin");
        await File.WriteAllBytesAsync(dupOldest, payloadA);
        await File.WriteAllBytesAsync(dupMiddle, payloadA);
        await File.WriteAllBytesAsync(dupNewest, payloadA);

        var t0 = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(dupOldest, t0);
        File.SetLastWriteTimeUtc(dupMiddle, t0.AddDays(1));
        File.SetLastWriteTimeUtc(dupNewest, t0.AddDays(2));

        // Trap file: EXACT same size (20,000), EXACT same first 4KB and last 4KB, DIFFERENT middle byte!
        // Must pass Stage 1 (size) and Stage 2 (head+tail 4KB), and be REJECTED by Stage 3 (full SHA-256)!
        var payloadTrap = (byte[])payloadA.Clone();
        payloadTrap[10_000] ^= 0xFF;
        var trapFile = Path.Combine(root, "trap_same_head_tail.bin");
        await File.WriteAllBytesAsync(trapFile, payloadTrap);

        // Smaller duplicate group B: 2 identical files of 12,000 bytes (wasted = 12,000)
        var payloadB = CreateDeterministicBytes(12_000, seed: 99);
        var dupB1 = Path.Combine(root, "dupB_1.bin");
        var dupB2 = Path.Combine(root, "sub", "dupB_2.bin");
        await File.WriteAllBytesAsync(dupB1, payloadB);
        await File.WriteAllBytesAsync(dupB2, payloadB);
        File.SetLastWriteTimeUtc(dupB1, t0);
        File.SetLastWriteTimeUtc(dupB2, t0.AddHours(5));

        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var service = new LargeAndDuplicatesService(guard);

        var largeFiles = await service.FindLargeFilesAsync(new[] { root }, minSizeBytes: 20_000, maxResults: 2);
        Assert.Equal(2, largeFiles.Count);
        Assert.Equal(large2, largeFiles[0].Path); // Sorted descending
        Assert.All(largeFiles, f => Assert.False(f.IsSelected));

        var groups = await service.FindDuplicatesAsync(new[] { root }, minSizeBytes: 10_000);
        Assert.Equal(2, groups.Count);

        // Sorted by wasted bytes descending (Group A wastes 40,000 > Group B wastes 12,000)
        var groupA = groups[0];
        Assert.Equal(20_000, groupA.SizeBytes);
        Assert.Equal(3, groupA.Files.Count);
        Assert.Equal(40_000, groupA.WastedBytes);
        Assert.DoesNotContain(groupA.Files, f => f.Path.Equals(trapFile, StringComparison.OrdinalIgnoreCase));

        // Oldest is unselected; newer copies are pre-selected
        Assert.Equal(dupOldest, groupA.Files[0].Path);
        Assert.False(groupA.Files[0].IsSelected);
        Assert.True(groupA.Files[1].IsSelected);
        Assert.True(groupA.Files[2].IsSelected);

        // DeleteAsync respects Dry-Run
        var selectedToDelete = groups.SelectMany(g => g.Files).Where(f => f.IsSelected).ToList();
        Assert.Equal(3, selectedToDelete.Count);
        var deleteDry = await service.DeleteAsync(selectedToDelete);
        Assert.True(deleteDry.WasDryRun);
        Assert.Equal(3, deleteDry.ItemsProcessed);
        Assert.Equal(52_000, deleteDry.BytesFreed);
        Assert.True(File.Exists(dupMiddle));
        Assert.True(File.Exists(dupNewest));
    }

    private static byte[] CreateDeterministicBytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static void TryCreateJunction(string junctionPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        proc?.WaitForExit(5000);
    }
}
