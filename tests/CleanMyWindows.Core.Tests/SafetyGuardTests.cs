using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Infrastructure;

namespace CleanMyWindows.Core.Tests;

public sealed class SafetyGuardTests : IDisposable
{
    private readonly string _sandbox;
    private readonly string _work;
    private readonly AppPaths _paths;

    public SafetyGuardTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "cmw-tests-" + Guid.NewGuid().ToString("N"));
        _work = Path.Combine(_sandbox, "work");
        Directory.CreateDirectory(_work);
        _paths = new AppPaths(Path.Combine(_sandbox, "appdata"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_sandbox, recursive: true); } catch (IOException) { }
    }

    private string CreateFile(string name, int bytes = 1024)
    {
        var path = Path.Combine(_work, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void DryRun_IsOnByDefault()
    {
        Assert.True(new SafetyGuard(_paths).IsDryRun);
    }

    [Fact]
    public void DryRunChanged_FiresWithNewValue()
    {
        var guard = new SafetyGuard(_paths);
        bool? seen = null;
        guard.DryRunChanged += (_, v) => seen = v;
        guard.IsDryRun = false;
        Assert.False(seen);
    }

    [Fact]
    public async Task DeleteFile_InDryRun_KeepsFileAndReportsSize()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var file = CreateFile("junk.tmp", 2048);

        var result = await guard.DeleteFileSafelyAsync(file, DeleteMode.Permanent);

        Assert.True(File.Exists(file));
        Assert.True(result.WasDryRun);
        Assert.Equal(1, result.ItemsProcessed);
        Assert.Equal(2048, result.BytesFreed);
    }

    [Fact]
    public async Task DeleteFile_PermanentMode_RemovesFile()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var file = CreateFile("junk.tmp", 512);
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var result = await guard.DeleteFileSafelyAsync(file, DeleteMode.Permanent);

        Assert.False(File.Exists(file));
        Assert.True(result.Success);
        Assert.Equal(512, result.BytesFreed);
    }

    [Fact]
    public async Task DeleteDirectory_PermanentMode_SumsSizeAndRemoves()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var dir = Path.Combine(_work, "cache");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "a.bin"), new byte[100]);
        File.WriteAllBytes(Path.Combine(dir, "sub", "b.bin"), new byte[300]);

        var result = await guard.DeleteFileSafelyAsync(dir, DeleteMode.Permanent);

        Assert.False(Directory.Exists(dir));
        Assert.Equal(400, result.BytesFreed);
    }

    [Fact]
    public async Task DeleteFiles_Batch_MergesResultsAndSkipsMissing()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var a = CreateFile("a.tmp", 10);
        var b = CreateFile("b.tmp", 20);

        var result = await guard.DeleteFilesSafelyAsync(new[] { a, b, Path.Combine(_work, "missing.tmp") });

        Assert.Equal(2, result.ItemsProcessed);
        Assert.Equal(1, result.ItemsSkipped);
        Assert.Equal(30, result.BytesFreed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative\\path.txt")]
    [InlineData("C:\\")]
    [InlineData("C:\\*.tmp")]
    public void ProtectedPath_RejectsDangerousInput(string path)
    {
        Assert.True(new SafetyGuard(_paths).IsProtectedPath(path));
    }

    [Fact]
    public void ProtectedPath_CoversSystemFoldersButNotTheirTempContents()
    {
        var guard = new SafetyGuard(_paths);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        Assert.True(guard.IsProtectedPath(windows));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "System32", "kernel32.dll")));
        Assert.True(guard.IsProtectedPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.True(guard.IsProtectedPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "Temp")));
        Assert.False(guard.IsProtectedPath(Path.Combine(windows, "Temp", "old.log")));
        Assert.False(guard.IsProtectedPath(Path.Combine(_work, "file.txt")));
    }

    [Fact]
    public void ProtectedPath_BlocksDevicePrefixes_DirectWindowsFiles_AndSystemSubtrees()
    {
        var guard = new SafetyGuard(_paths);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        // Device prefix bypass attempts must remain protected
        Assert.True(guard.IsProtectedPath(@"\\?\" + Path.Combine(windows, "System32", "cmd.exe")));
        Assert.True(guard.IsProtectedPath(@"\\.\" + Path.Combine(windows, "System32", "cmd.exe")));
        Assert.True(guard.IsProtectedPath(@"\??\" + Path.Combine(windows, "System32", "cmd.exe")));
        Assert.True(guard.IsProtectedPath(@"\\?\" + Path.Combine(windows, "explorer.exe")));

        // Direct files and newly added subtrees under C:\Windows
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "explorer.exe")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "regedit.exe")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "SystemResources", "shell32.dll.mun")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "INF", "oem0.inf")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "Drivers", "sample.sys")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "SoftwareDistribution", "DataStore", "DataStore.edb")));

        // Cleanable subtree roots themselves stay protected, while files inside them are allowed
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "Prefetch")));
        Assert.False(guard.IsProtectedPath(Path.Combine(windows, "Prefetch", "APP.PF")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "Minidump")));
        Assert.False(guard.IsProtectedPath(Path.Combine(windows, "Minidump", "crash.dmp")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "SoftwareDistribution", "Download")));
        Assert.False(guard.IsProtectedPath(Path.Combine(windows, "SoftwareDistribution", "Download", "update.cab")));
        Assert.True(guard.IsProtectedPath(Path.Combine(windows, "SoftwareDistribution", "DeliveryOptimization")));
        Assert.False(guard.IsProtectedPath(Path.Combine(windows, "SoftwareDistribution", "DeliveryOptimization", "chunk.bin")));
        Assert.False(guard.IsProtectedPath(@"\\?\" + Path.Combine(windows, "Temp", "old.log")));
    }

    [Fact]
    public async Task Quarantine_RestoreBlocksProtectedOriginalPath_AndHandlesMalformedPaths()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var file = CreateFile("quarantined.bin", 128);
        var record = await guard.QuarantineFileAsync(file, "test");
        Assert.NotNull(record);

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var tamperedProtected = new QuarantineRecord
        {
            Id = record!.Id,
            OriginalPath = Path.Combine(windows, "explorer.exe"),
            QuarantinePath = record.QuarantinePath,
        };
        Assert.False(await guard.RestoreQuarantinedFileAsync(tamperedProtected));
        Assert.True(File.Exists(record.QuarantinePath));

        var malformed = new QuarantineRecord
        {
            Id = "bad",
            OriginalPath = Path.Combine(_work, "restored.bin"),
            QuarantinePath = "C:\\bad:colon\\path\0.quarantine",
        };
        Assert.False(await guard.RestoreQuarantinedFileAsync(malformed));
        Assert.False(await guard.DeleteQuarantinedFileAsync(malformed));
    }

    [Fact]
    public async Task DeleteFile_RefusesProtectedPath_EvenWhenLive()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        var result = await guard.DeleteFileSafelyAsync(Path.Combine(system32, "notepad.exe"), DeleteMode.Permanent);

        Assert.Equal(0, result.ItemsProcessed);
        Assert.Equal(1, result.ItemsSkipped);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public async Task Quarantine_InDryRun_DoesNotMoveFile()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = true };
        var file = CreateFile("suspect.exe");

        var record = await guard.QuarantineFileAsync(file, "test");

        Assert.NotNull(record);
        Assert.True(record!.IsSimulated);
        Assert.True(File.Exists(file));
        Assert.Equal(64, record.Sha256.Length);
    }

    [Fact]
    public async Task Quarantine_ThenRestore_RoundTrips()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var file = CreateFile("suspect.exe", 4096);

        var record = await guard.QuarantineFileAsync(file, "Trojan:Test");

        Assert.NotNull(record);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(record!.QuarantinePath));
        Assert.StartsWith(guard.QuarantineDirectory, record.QuarantinePath);

        var listed = await guard.GetQuarantineRecordsAsync();
        Assert.Contains(listed, r => r.Id == record.Id && r.Reason == "Trojan:Test");

        Assert.True(await guard.RestoreQuarantinedFileAsync(record));
        Assert.True(File.Exists(file));
        Assert.Equal(4096, new FileInfo(file).Length);
        Assert.Empty(await guard.GetQuarantineRecordsAsync());
    }

    [Fact]
    public async Task Quarantine_DeletePermanently_RemovesDataAndMetadata()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };
        var record = await guard.QuarantineFileAsync(CreateFile("bad.exe"), "test");

        Assert.True(await guard.DeleteQuarantinedFileAsync(record!));
        Assert.False(File.Exists(record!.QuarantinePath));
        Assert.Empty(await guard.GetQuarantineRecordsAsync());
    }

    [Fact]
    public async Task RegistryBackup_InDryRun_IsSimulated()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = true };

        var record = await guard.BackupRegistryKeyAsync(@"HKCU\Software", "test");

        Assert.NotNull(record);
        Assert.True(record!.IsSimulated);
        Assert.False(Directory.Exists(guard.BackupDirectory));
    }

    [Fact]
    public async Task RegistryBackup_ExportsRealKey()
    {
        var guard = new SafetyGuard(_paths) { IsDryRun = false };

        var record = await guard.BackupRegistryKeyAsync(@"HKCU\Control Panel\Desktop", "test");

        Assert.NotNull(record);
        Assert.True(File.Exists(record!.BackupFilePath));
        Assert.Contains("Windows Registry Editor", File.ReadAllText(record.BackupFilePath));
        Assert.Single(await guard.GetBackupRecordsAsync());
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Test", true)]
    [InlineData(@"HKEY_CURRENT_USER\Software", true)]
    [InlineData(@"C:\Windows", false)]
    [InlineData("HKCU\\\"evil", false)]
    public void RegistryKeyPath_Validation(string path, bool expected)
    {
        Assert.Equal(expected, SafetyGuard.IsValidRegistryKeyPath(path));
    }

    [Fact]
    public async Task RestorePoint_InDryRun_ReturnsTrueWithoutWmi()
    {
        Assert.True(await new SafetyGuard(_paths) { IsDryRun = true }.CreateRestorePointAsync("test"));
    }

    [Fact]
    public async Task DpapiSecretStore_RoundTripsAndEncrypts()
    {
        var store = new DpapiSecretStore(_paths);
        const string secret = "{\"installed\":{\"client_id\":\"abc\"}}";

        await store.SaveAsync(SecretNames.GmailClientSecret, secret);

        Assert.True(store.Exists(SecretNames.GmailClientSecret));
        Assert.Equal(secret, await store.LoadAsync(SecretNames.GmailClientSecret));
        var raw = File.ReadAllText(Path.Combine(store.Directory, SecretNames.GmailClientSecret + ".bin"));
        Assert.DoesNotContain("client_id", raw);

        store.Delete(SecretNames.GmailClientSecret);
        Assert.Null(await store.LoadAsync(SecretNames.GmailClientSecret));
    }

    [Fact]
    public void ByteSize_FormatsInvariant_AndHandlesLongMinValue()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal("512 B", ByteSize.Format(512, inv));
        Assert.Equal("1.5 KB", ByteSize.Format(1536, inv));
        Assert.Equal("-1.5 KB", ByteSize.Format(-1536, inv));
        Assert.Equal("1 GB", ByteSize.Format(1L << 30, inv));
        Assert.Equal("-8 EB", ByteSize.Format(long.MinValue, inv));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --min", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\tool.exe /s", "C:\\Tools\\tool.exe")]
    [InlineData("rundll32.exe C:\\x.dll,Entry", "rundll32.exe")]
    public void CommandLineHelper_ExtractsExecutable(string cmd, string expected)
    {
        Assert.Equal(expected, CommandLineHelper.ExtractExecutablePath(cmd));
    }

    [Fact]
    public void RegistryHelper_ParsesHives()
    {
        Assert.True(RegistryHelper.TryParse(@"HKEY_LOCAL_MACHINE\SOFTWARE\X\", out var hive, out var sub));
        Assert.Equal(Microsoft.Win32.RegistryHive.LocalMachine, hive);
        Assert.Equal(@"SOFTWARE\X", sub);
        Assert.False(RegistryHelper.TryParse(@"C:\nope", out _, out _));
    }

    [Fact]
    public void DuplicateGroup_WastedBytes()
    {
        var g = new DuplicateGroup { SizeBytes = 100, Files = { new ScanItem(), new ScanItem(), new ScanItem() } };
        Assert.Equal(200, g.WastedBytes);
    }
}
