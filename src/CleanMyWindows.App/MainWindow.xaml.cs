using CleanMyWindows.App.Services;
using CleanMyWindows.App.Views;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Platform.Infrastructure;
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
    private readonly AccessibilitySettings _accessibilitySettings = new();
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
        DialogService dialogService)
    {
        _safetyGuard = safetyGuard;
        _settingsService = settingsService;
        _navigationService = navigationService;
        _dialogService = dialogService;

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
        UpdateTitleBarColors();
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
        else if (Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out var brush) && brush is Brush solid)
        {
            RootGrid.Background = solid;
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

            AppWindow.Resize(new SizeInt32(1280, 820));
            AppWindow.Changed += OnAppWindowChanged;
        }
    }

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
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
        if (ElevationHelper.TryRelaunchElevated())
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
