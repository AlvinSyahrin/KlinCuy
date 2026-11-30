using System.Numerics;
using CleanMyWindows.App.Controls;
using CleanMyWindows.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace CleanMyWindows.App.Views;

public sealed partial class SmartScanPage : Page
{
    private readonly List<FrameworkElement> _hoverCards = new();
    private readonly List<FrameworkElement> _hoverFabs = new();
    private bool _hoverAttached;

    public SmartScanPage()
    {
        ViewModel = App.Services.GetRequiredService<SmartScanViewModel>();
        InitializeComponent();

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    public SmartScanViewModel ViewModel { get; }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        AttachHoverAnimations();
        ApplyThemeCardBrushes();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        DetachHoverAnimations();
        Loaded -= OnPageLoaded;
        Unloaded -= OnPageUnloaded;
        ActualThemeChanged -= OnActualThemeChanged;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyThemeCardBrushes();
    }

    private void AttachHoverAnimations()
    {
        if (_hoverAttached)
        {
            return;
        }

        _hoverAttached = true;

        _hoverCards.Clear();
        _hoverCards.AddRange(new FrameworkElement[]
        {
            CleanupCard,
            ProtectionCard,
            PerformanceCard,
            AppsCard,
            ClutterCard,
            IdleChipCleanup,
            IdleChipProtection,
            IdleChipPerformance,
            IdleChipApps,
            IdleChipClutter,
        });

        foreach (var card in _hoverCards)
        {
            card.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            card.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) };
            card.PointerEntered += OnCardPointerEntered;
            card.PointerExited += OnCardPointerExited;
        }

        _hoverFabs.Clear();
        _hoverFabs.AddRange(new FrameworkElement[]
        {
            IdleScanFab,
            ScanningStopFab,
            ReadyRunFab,
        });

        foreach (var fab in _hoverFabs)
        {
            fab.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(150) };
            fab.PointerEntered += OnFabPointerEntered;
            fab.PointerExited += OnFabPointerExited;
        }
    }

    private void DetachHoverAnimations()
    {
        if (!_hoverAttached)
        {
            return;
        }

        foreach (var card in _hoverCards)
        {
            card.PointerEntered -= OnCardPointerEntered;
            card.PointerExited -= OnCardPointerExited;
            card.Scale = Vector3.One;
            card.Translation = Vector3.Zero;
        }

        foreach (var fab in _hoverFabs)
        {
            fab.PointerEntered -= OnFabPointerEntered;
            fab.PointerExited -= OnFabPointerExited;
            fab.Scale = Vector3.One;
        }

        _hoverCards.Clear();
        _hoverFabs.Clear();
        _hoverAttached = false;
    }

    private static void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            element.CenterPoint = new Vector3((float)(element.ActualWidth / 2.0), (float)(element.ActualHeight / 2.0), 0f);
            element.Scale = new Vector3(1.015f, 1.015f, 1f);
            element.Translation = new Vector3(0f, -3f, 0f);
        }
    }

    private static void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            element.Scale = Vector3.One;
            element.Translation = Vector3.Zero;
        }
    }

    private static void OnFabPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            element.CenterPoint = new Vector3((float)(element.ActualWidth / 2.0), (float)(element.ActualHeight / 2.0), 0f);
            element.Scale = new Vector3(1.06f, 1.06f, 1f);
        }
    }

    private static void OnFabPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            element.Scale = Vector3.One;
        }
    }

    private void ApplyThemeCardBrushes()
    {
        ApplyCardBrushes(CleanupCard, "CmwCleanupTintBrush");
        ApplyCardBrushes(ProtectionCard, "CmwProtectionTintBrush");
        ApplyCardBrushes(PerformanceCard, "CmwPerformanceTintBrush");
        ApplyCardBrushes(AppsCard, "CmwAppsTintBrush");
        ApplyCardBrushes(ClutterCard, "CmwClutterTintBrush");

        ApplyCardBrushes(IdleChipCleanup, "CmwCleanupTintBrush");
        ApplyCardBrushes(IdleChipProtection, "CmwProtectionTintBrush");
        ApplyCardBrushes(IdleChipPerformance, "CmwPerformanceTintBrush");
        ApplyCardBrushes(IdleChipApps, "CmwAppsTintBrush");
        ApplyCardBrushes(IdleChipClutter, "CmwClutterTintBrush");

        ApplyCardBrushes(ScanCleanupCard, "CmwCleanupTintBrush");
        ApplyCardBrushes(ScanPerformanceCard, "CmwPerformanceTintBrush");
        ApplyCardBrushes(ScanAppsCard, "CmwAppsTintBrush");
        ApplyCardBrushes(ScanClutterCard, "CmwClutterTintBrush");

        if (ThemeResourceHelper.ResolveBrush(this, "CmwActiveScanCenterBrush") is Brush centerBg)
        {
            ScanCenterCard.Background = centerBg;
        }
        if (ThemeResourceHelper.ResolveBrush(this, "CmwActiveScanCenterBorderBrush") is Brush centerBorder)
        {
            ScanCenterCard.BorderBrush = centerBorder;
        }
        if (ThemeResourceHelper.ResolveBrush(this, "CmwHeroHaloBrush") is Brush haloBrush)
        {
            HeroOuterHalo.Fill = haloBrush;
        }

        if (ThemeResourceHelper.ResolveBrush(this, "CmwPrimaryCtaBrush") is Brush ctaBg)
        {
            IdleScanFab.Background = ctaBg;
            ScanningStopFab.Background = ctaBg;
            ReadyRunFab.Background = ctaBg;
        }
        if (ThemeResourceHelper.ResolveBrush(this, "CmwPrimaryCtaBorderBrush") is Brush ctaBorder)
        {
            IdleScanFab.BorderBrush = ctaBorder;
            ScanningStopFab.BorderBrush = ctaBorder;
            ReadyRunFab.BorderBrush = ctaBorder;
        }
    }

    private void ApplyCardBrushes(Border card, string tintKey)
    {
        if (ThemeResourceHelper.ResolveBrush(this, tintKey) is Brush tintBrush)
        {
            card.Background = tintBrush;
        }
        if (ThemeResourceHelper.ResolveBrush(this, "CmwGlassCardBorderBrush") is Brush borderBrush)
        {
            card.BorderBrush = borderBrush;
        }
    }
}
