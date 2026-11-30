using CleanMyWindows.App.Controls;
using CleanMyWindows.App.Services;
using CleanMyWindows.App.ViewModels;
using CleanMyWindows.App.Views;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Platform.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace CleanMyWindows.App;

public sealed partial class MainWindow : Window
{
    private readonly ISafetyGuard _safetyGuard;
    private readonly AppSettingsService _settingsService;
    private readonly NavigationService _navigationService;
    private readonly DialogService _dialogService;
    private readonly IAppUpdateService _appUpdateService;
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly object _updateCheckLock = new();
    private CancellationTokenSource? _updateCheckCts;
    private bool _hasStartedSessionUpdateCheck;
    private bool _isWindowClosed;
    private bool _isUpdatingThemePicker;

    private static readonly Dictionary<string, Type> PageRoutes = new(StringComparer.Ordinal)
    {
        ["smart-scan"] = typeof(SmartScanPage),
        ["junk-cleaner"] = typeof(JunkCleanerPage),
        ["malware-scanner"] = typeof(MalwareScannerPage),
        ["app-uninstaller"] = typeof(AppUninstallerPage),
        ["storage-tree"] = typeof(StorageTreePage),
        ["autostart"] = typeof(AutostartPage),
        ["tasks-services"] = typeof(TasksServicesPage),
        ["large-duplicates"] = typeof(LargeDuplicatesPage),
        ["context-menu"] = typeof(ContextMenuPage),
        ["persistence"] = typeof(PersistencePage),
        ["Performance"] = typeof(PerformancePage),
        ["gmail-cleaner"] = typeof(GmailCleanerPage),
        ["history-settings"] = typeof(HistorySettingsPage),
    };

    public MainWindow(
        ISafetyGuard safetyGuard,
        AppSettingsService settingsService,
        NavigationService navigationService,
        DialogService dialogService,
        IAppUpdateService appUpdateService)
    {
        _safetyGuard = safetyGuard;
        _settingsService = settingsService;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _appUpdateService = appUpdateService;

        InitializeComponent();

        ConfigureBackdrop();
        ConfigureWindowChrome();

        _safetyGuard.DryRunChanged += OnDryRunChanged;
        _settingsService.ThemeChanged += OnSettingsThemeChanged;
        _navigationService.NavigationRequested += OnNavigationRequested;
        RootGrid.ActualThemeChanged += OnRootActualThemeChanged;
        RootGrid.Loaded += OnRootLoaded;
        Closed += OnWindowClosed;

        SyncDryRunHeader(_safetyGuard.IsDryRun);
        SyncAdminHeader();
        ApplyTheme(_settingsService.CurrentTheme);
        SyncThemeCombo(_settingsService.CurrentTheme);

        // Start on Smart Scan
        NavigateToRoute("smart-scan", null, drillIn: false);
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        _dialogService.XamlRoot = RootGrid.XamlRoot;
        UpdateTitleBarInsets();
        ApplyShellCanvasBrushes();
        UpdateTitleBarColors();

        if (!_hasStartedSessionUpdateCheck)
        {
            _hasStartedSessionUpdateCheck = true;
            StartStartupUpdateCheck();
        }
    }

    private void StartStartupUpdateCheck()
    {
        CancellationTokenSource cts;
        CancellationToken token;
        lock (_updateCheckLock)
        {
            if (_isWindowClosed)
            {
                return;
            }

            cts = new CancellationTokenSource();
            _updateCheckCts = cts;
            token = cts.Token;
        }

        _ = RunStartupUpdateCheckAsync(cts, token);
    }

    private async Task RunStartupUpdateCheckAsync(CancellationTokenSource cts, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            AppUpdateInfo info = await _appUpdateService.CheckForUpdatesAsync(ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || _isWindowClosed || !info.IsUpdateAvailable)
            {
                return;
            }

            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isWindowClosed || ct.IsCancellationRequested)
                {
                    return;
                }

                string version = info.LatestVersion.TrimStart('v', 'V');
                UpdateAvailableInfoBar.Message = $"Update v{version} is available. Open History & Settings to install.";
                UpdateAvailableInfoBar.Visibility = Visibility.Visible;
                UpdateAvailableInfoBar.IsOpen = true;

                App.Services.GetService<HistorySettingsViewModel>()?.ApplyUpdateInfo(info);
            });
        }
        catch (OperationCanceledException)
        {
            // Window closed before startup update check completed.
        }
        catch (ObjectDisposedException)
        {
            // Window closed and disposed cancellation source during startup check.
        }
        catch (Exception ex)
        {
            DiagnosticLogger.LogWarning($"Startup update check skipped: {ex.Message}");
        }
        finally
        {
            lock (_updateCheckLock)
            {
                if (ReferenceEquals(_updateCheckCts, cts))
                {
                    _updateCheckCts = null;
                    cts.Dispose();
                }
            }
        }
    }

    private void OnOpenUpdateSettingsClick(object sender, RoutedEventArgs e)
    {
        UpdateAvailableInfoBar.IsOpen = false;
        UpdateAvailableInfoBar.Visibility = Visibility.Collapsed;
        NavigateToRoute("history-settings", null, drillIn: false);
    }

    private void OnUpdateInfoBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        UpdateAvailableInfoBar.Visibility = Visibility.Collapsed;
    }

    private void ConfigureBackdrop()
    {
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
    }

    private void ApplyShellCanvasBrushes()
    {
        if (ThemeResourceHelper.ResolveBrush(RootGrid, "CmwShellCanvasBrush") is Brush canvasBrush)
        {
            RootGrid.Background = canvasBrush;
        }

        if (ThemeResourceHelper.ResolveBrush(RootGrid, "CmwContentSurfaceBrush") is Brush contentBrush)
        {
            ContentHostBorder.Background = contentBrush;
        }

        if (ThemeResourceHelper.ResolveBrush(RootGrid, "CmwGlassCardBorderBrush") is Brush borderBrush)
        {
            ContentHostBorder.BorderBrush = borderBrush;
            VersionPillBorder.BorderBrush = borderBrush;
        }

        if (ThemeResourceHelper.ResolveBrush(RootGrid, "CmwVersionPillBrush") is Brush pillBrush)
        {
            VersionPillBorder.Background = pillBrush;
        }
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (AppWindow is not null)
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "KlinCuy.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }

            var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            int targetWidth = displayArea is not null ? Math.Min(1280, Math.Max(960, displayArea.WorkArea.Width - 48)) : 1280;
            int targetHeight = displayArea is not null ? Math.Min(820, Math.Max(640, displayArea.WorkArea.Height - 40)) : 820;
            AppWindow.Resize(new SizeInt32(targetWidth, targetHeight));
            AppWindow.Changed += OnAppWindowChanged;
        }
    }

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyShellCanvasBrushes();
        UpdateTitleBarColors();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange)
        {
            DispatcherQueue.TryEnqueue(UpdateTitleBarInsets);
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        lock (_updateCheckLock)
        {
            _isWindowClosed = true;
            if (_updateCheckCts is not null)
            {
                try
                {
                    if (!_updateCheckCts.IsCancellationRequested)
                    {
                        _updateCheckCts.Cancel();
                    }
                }
                catch (ObjectDisposedException)
                {
                }

                _updateCheckCts.Dispose();
                _updateCheckCts = null;
            }
        }

        _safetyGuard.DryRunChanged -= OnDryRunChanged;
        _settingsService.ThemeChanged -= OnSettingsThemeChanged;
        _navigationService.NavigationRequested -= OnNavigationRequested;
        RootGrid.ActualThemeChanged -= OnRootActualThemeChanged;
        RootGrid.Loaded -= OnRootLoaded;
        if (AppWindow is not null)
        {
            AppWindow.Changed -= OnAppWindowChanged;
        }
        Closed -= OnWindowClosed;
        _dialogService.XamlRoot = null;
    }

    private void UpdateTitleBarInsets()
    {
        if (AppWindow is null) return;
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0) scale = 1.0;
        double rightInset = AppWindow.TitleBar.RightInset / scale;
        if (rightInset > 0)
        {
            RightPaddingColumn.Width = new GridLength(rightInset);
        }
    }

    private void ApplyTheme(ElementTheme theme)
    {
        if (_accessibilitySettings.HighContrast)
        {
            RootGrid.RequestedTheme = ElementTheme.Default;
        }
        else
        {
            RootGrid.RequestedTheme = theme;
        }
        ApplyShellCanvasBrushes();
        UpdateTitleBarColors();
    }

    private void UpdateTitleBarColors()
    {
        if (AppWindow is null || _accessibilitySettings.HighContrast) return;

        var titleBar = AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(24, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(40, 255, 255, 255);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Color.FromArgb(255, 24, 24, 27);
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(18, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = Colors.Black;
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(32, 0, 0, 0);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, 24, 24, 27);
        }
    }

    private void SyncDryRunHeader(bool isDryRun)
    {
        DryRunToggleButton.IsChecked = isDryRun;
        DryRunToggleText.Text = isDryRun ? "Dry-Run: ON" : "Dry-Run: OFF";
    }

    private void SyncAdminHeader()
    {
        bool isAdmin = ElevationHelper.IsAdministrator();
        RelaunchAdminButton.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
        AdminActiveBadge.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncThemeCombo(ElementTheme theme)
    {
        _isUpdatingThemePicker = true;
        try
        {
            string tag = theme switch
            {
                ElementTheme.Light => "Light",
                ElementTheme.Dark => "Dark",
                _ => "System",
            };
            foreach (var item in HeaderThemeCombo.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
                {
                    HeaderThemeCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isUpdatingThemePicker = false;
        }
    }

    private void OnDryRunToggleClick(object sender, RoutedEventArgs e)
    {
        _safetyGuard.IsDryRun = DryRunToggleButton.IsChecked == true;
    }

    private void OnDryRunChanged(object? sender, bool isDryRun)
    {
        DispatcherQueue.TryEnqueue(() => SyncDryRunHeader(isDryRun));
    }

    private void OnSettingsThemeChanged(object? sender, ElementTheme theme)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyTheme(theme);
            SyncThemeCombo(theme);
        });
    }

    private void OnRelaunchAdminClick(object sender, RoutedEventArgs e)
    {
        if (ElevationHelper.TryRelaunchElevated("--relaunch"))
        {
            Application.Current.Exit();
        }
    }

    private void OnHeaderThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingThemePicker) return;
        if (HeaderThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            var theme = tag switch
            {
                "Light" => ElementTheme.Light,
                "Dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
            _settingsService.SetTheme(theme);
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string key)
        {
            NavigateToRoute(key, null, drillIn: false);
        }
    }

    private void OnNavigationRequested(object? sender, NavigationRequest request)
    {
        DispatcherQueue.TryEnqueue(() => NavigateToRoute(request.PageKey, request.Parameter, request.DrillIn));
    }

    private void NavigateToRoute(string key, object? parameter, bool drillIn)
    {
        if (!PageRoutes.TryGetValue(key, out var pageType)) return;

        SelectNavigationItem(key);

        if (ContentFrame.CurrentSourcePageType == pageType && parameter is null)
        {
            return;
        }

        ContentFrame.Navigate(pageType, parameter, NavigationService.GetTransition(drillIn));
        ContentFrame.BackStack.Clear();
    }

    private void SelectNavigationItem(string key)
    {
        var allItems = RootNavigationView.MenuItems
            .Concat(RootNavigationView.FooterMenuItems)
            .OfType<NavigationViewItem>();

        foreach (var item in allItems)
        {
            if (string.Equals(item.Tag as string, key, StringComparison.Ordinal))
            {
                if (!ReferenceEquals(RootNavigationView.SelectedItem, item))
                {
                    RootNavigationView.SelectedItem = item;
                }
                break;
            }
        }
    }
}
