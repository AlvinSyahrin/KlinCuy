using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Gmail;
using CleanMyWindows.Platform.Autostart;
using CleanMyWindows.Platform.Cleaners;
using CleanMyWindows.Platform.ContextMenu;
using CleanMyWindows.Platform.Performance;
using CleanMyWindows.Platform.Persistence;
using CleanMyWindows.Platform.Security;
using CleanMyWindows.Platform.Storage;
using CleanMyWindows.Platform.TasksServices;
using CleanMyWindows.Platform.Uninstaller;

namespace CleanMyWindows.Core.Tests;

public sealed class ViewModelWiringTests : IDisposable
{
    private readonly string _sandbox;
    private readonly AppPaths _paths;

    public ViewModelWiringTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "cmw-wiring-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
        _paths = new AppPaths(Path.Combine(_sandbox, "appdata"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_sandbox, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void AllPlatformAndGmailServices_ConstructCleanly_WithDryRunSafetyGuardAndDpapiSecretStore()
    {
        var safetyGuard = new SafetyGuard(_paths) { IsDryRun = true };
        var secretStore = new DpapiSecretStore(_paths);

        Assert.True(safetyGuard.IsDryRun);

        IJunkCleanerService junkCleaner = new JunkCleanerService(safetyGuard);
        IMalwareScannerService malwareScanner = new MalwareScannerService(safetyGuard, secretStore);
        IAppUninstallerService appUninstaller = new AppUninstallerService(safetyGuard);
        IStorageAnalyzerService storageAnalyzer = new StorageAnalyzerService();
        ILargeAndDuplicatesService largeAndDuplicates = new LargeAndDuplicatesService(safetyGuard);
        IAutostartService autostart = new AutostartService(safetyGuard);
        ITasksAndServicesService tasksAndServices = new TasksAndServicesService(safetyGuard);
        IContextMenuService contextMenu = new ContextMenuService(safetyGuard);
        IPersistenceDetectorService persistenceDetector = new PersistenceDetectorService(safetyGuard);
        IPerformanceOptimizerService performanceOptimizer = new PerformanceOptimizerService(safetyGuard);
        IGmailCleanerService gmailCleaner = new GmailCleanerService(safetyGuard, secretStore);

        object[] services =
        {
            junkCleaner,
            malwareScanner,
            appUninstaller,
            storageAnalyzer,
            largeAndDuplicates,
            autostart,
            tasksAndServices,
            contextMenu,
            persistenceDetector,
            performanceOptimizer,
            gmailCleaner,
        };

        Assert.Equal(11, services.Length);
        Assert.All(services, Assert.NotNull);
    }
}
