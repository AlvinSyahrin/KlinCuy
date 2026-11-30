using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CleanMyWindows.App.Controls;

public sealed partial class RiskBadge : UserControl
{
    public static readonly DependencyProperty RiskProperty =
        DependencyProperty.Register(
            nameof(Risk),
            typeof(RiskLevel),
            typeof(RiskBadge),
            new PropertyMetadata(RiskLevel.Safe, OnRiskChanged));

    public RiskBadge()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyVisuals();
        ActualThemeChanged += (_, _) => ApplyVisuals();
    }

    public RiskLevel Risk
    {
        get => (RiskLevel)GetValue(RiskProperty);
        set => SetValue(RiskProperty, value);
    }

    private static void OnRiskChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RiskBadge badge)
        {
            badge.ApplyVisuals();
        }
    }

    private void ApplyVisuals()
    {
        var (glyph, key, fgKey, bgKey) = Risk switch
        {
            RiskLevel.Caution => ("\uE7BA", "RiskCaution", "CmwCautionBrush", "CmwCautionTintBrush"),
            RiskLevel.Critical => ("\uEA39", "RiskCritical", "CmwCriticalBrush", "CmwCriticalTintBrush"),
            _ => ("\uE930", "RiskSafe", "CmwSafeBrush", "CmwSafeTintBrush"),
        };

        string label = LocalizationService.GetString(key);
        BadgeIcon.Glyph = glyph;
        BadgeLabel.Text = label;

        if (TryGetBrush(fgKey) is Brush fg)
        {
            BadgeIcon.Foreground = fg;
            BadgeLabel.Foreground = fg;
        }
        if (TryGetBrush(bgKey) is Brush bg)
        {
            PillBorder.Background = bg;
        }

        AutomationProperties.SetName(this, $"Risk: {label}");
    }

    private Brush? TryGetBrush(string key) => ThemeResourceHelper.ResolveBrush(this, key);
}
