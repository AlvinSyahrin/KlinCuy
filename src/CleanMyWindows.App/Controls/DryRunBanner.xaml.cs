using System.ComponentModel;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Platform.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.Controls;

public sealed partial class DryRunBanner : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty RequiresAdminProperty =
        DependencyProperty.Register(
            nameof(RequiresAdmin),
            typeof(bool),
            typeof(DryRunBanner),
            new PropertyMetadata(false, OnPropertyAffectingNoticeChanged));

    private ISafetyGuard? _guard;

    public DryRunBanner()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool RequiresAdmin
    {
        get => (bool)GetValue(RequiresAdminProperty);
        set => SetValue(RequiresAdminProperty, value);
    }

    public bool IsDryRun => _guard?.IsDryRun ?? true;

    public bool ShowAdminNotice => RequiresAdmin && !ElevationHelper.IsAdministrator();

    private static void OnPropertyAffectingNoticeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DryRunBanner banner)
        {
            banner.PropertyChanged?.Invoke(banner, new PropertyChangedEventArgs(nameof(ShowAdminNotice)));
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_guard is null && App.Services is not null)
        {
            _guard = App.Services.GetService<ISafetyGuard>();
        }
        if (_guard is not null)
        {
            _guard.DryRunChanged -= OnDryRunChanged;
            _guard.DryRunChanged += OnDryRunChanged;
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDryRun)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowAdminNotice)));
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_guard is not null)
        {
            _guard.DryRunChanged -= OnDryRunChanged;
        }
    }

    private void OnDryRunChanged(object? sender, bool e)
    {
        DispatcherQueue?.TryEnqueue(() =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDryRun))));
    }

    private void OnRelaunchAdminClick(object sender, RoutedEventArgs e)
    {
        if (ElevationHelper.TryRelaunchElevated())
        {
            Application.Current.Exit();
        }
    }
}
