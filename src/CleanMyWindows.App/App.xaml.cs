using CleanMyWindows.App.Services;
using CleanMyWindows.App.ViewModels;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace CleanMyWindows.App;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();

        this.UnhandledException += OnAppUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        Services = ConfigureServices();
    }

    public static IServiceProvider Services { get; private set; } = null!;

    public static MainWindow MainWindowInstance { get; private set; } = null!;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var settings = Services.GetRequiredService<AppSettingsService>();
        LocalizationService.CurrentLanguage = settings.CurrentLanguage;

        MainWindowInstance = Services.GetRequiredService<MainWindow>();
        MainWindowInstance.Activate();
    }

    public static void BringMainWindowToFront()
    {
        MainWindow? window = MainWindowInstance;
        if (window is null)
        {
            return;
        }

        window.DispatcherQueue.TryEnqueue(() =>
        {
            if (window.AppWindow?.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            window.Activate();
        });
    }

    private static void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.Exception is Exception ex)
            {
                DiagnosticLogger.LogError("WinUI UnhandledException", ex);
            }
            else
            {
                DiagnosticLogger.LogWarning($"WinUI UnhandledException: {e.Message}");
            }
        }
        catch
        {
            // Never throw from the global exception handler.
        }

        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.ExceptionObject is Exception ex)
            {
                DiagnosticLogger.LogError($"AppDomain UnhandledException (IsTerminating={e.IsTerminating})", ex);
            }
            else
            {
                DiagnosticLogger.LogWarning($"AppDomain UnhandledException (IsTerminating={e.IsTerminating}): {e.ExceptionObject}");
            }
        }
        catch
        {
            // Never throw from the global exception handler.
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        try
        {
            DiagnosticLogger.LogError("TaskScheduler UnobservedTaskException", e.Exception);
        }
        catch
        {
            // Never throw from the global exception handler.
        }

        e.SetObserved();
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Core Safety & Secrets
        services.AddSingleton<ISafetyGuard, SafetyGuard>();
        services.AddSingleton<ISecretStore, DpapiSecretStore>();
        services.AddSingleton<IAppUpdateService, AppUpdateService>();

        // App Services
        services.AddSingleton<AppSettingsService>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<DialogService>();

        // Platform & Gmail Services
        services.AddSingleton<IJunkCleanerService, JunkCleanerService>();
        services.AddSingleton<IMalwareScannerService, MalwareScannerService>();
        services.AddSingleton<IAppUninstallerService, AppUninstallerService>();
        services.AddSingleton<IStorageAnalyzerService, StorageAnalyzerService>();
        services.AddSingleton<ILargeAndDuplicatesService, LargeAndDuplicatesService>();
        services.AddSingleton<IAutostartService, AutostartService>();
        services.AddSingleton<ITasksAndServicesService, TasksAndServicesService>();
        services.AddSingleton<IContextMenuService, ContextMenuService>();
        services.AddSingleton<IPersistenceDetectorService, PersistenceDetectorService>();
        services.AddSingleton<IPerformanceOptimizerService, PerformanceOptimizerService>();
        services.AddSingleton<IGmailCleanerService, GmailCleanerService>();

        // ViewModels
        services.AddSingleton<SmartScanViewModel>();
        services.AddSingleton<JunkCleanerViewModel>();
        services.AddSingleton<MalwareScannerViewModel>();
        services.AddSingleton<AppUninstallerViewModel>();
        services.AddSingleton<StorageTreeViewModel>();
        services.AddSingleton<AutostartViewModel>();
        services.AddSingleton<TasksServicesViewModel>();
        services.AddSingleton<LargeDuplicatesViewModel>();
        services.AddSingleton<ContextMenuViewModel>();
        services.AddSingleton<PersistenceViewModel>();
        services.AddSingleton<PerformanceViewModel>();
        services.AddSingleton<GmailCleanerViewModel>();
        services.AddSingleton<HistorySettingsViewModel>();

        // Shell Window
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }
}
