using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Utilities;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CleanMyWindows.App.Controls;

/// <summary>
/// Interactive squarified treemap canvas for visualizing folder and file sizes under a StorageNode.
/// </summary>
public sealed partial class TreemapControl : UserControl
{
    private const int MaxDisplayedTiles = 36;
    private const double SizeChangeThreshold = 2.0;

    private readonly DispatcherQueueTimer? _resizeDebounceTimer;
    private StorageNode? _lastRenderedNode;
    private int _lastRenderedVersion = -1;
    private ElementTheme _lastRenderedTheme = ElementTheme.Default;
    private double _lastRenderedWidth;
    private double _lastRenderedHeight;

    public static readonly DependencyProperty RootNodeProperty =
        DependencyProperty.Register(
            nameof(RootNode),
            typeof(StorageNode),
            typeof(TreemapControl),
            new PropertyMetadata(null, OnRootNodeChanged));

    public static readonly DependencyProperty RefreshTokenProperty =
        DependencyProperty.Register(
            nameof(RefreshToken),
            typeof(int),
            typeof(TreemapControl),
            new PropertyMetadata(0, OnRefreshTokenChanged));

    public TreemapControl()
    {
        InitializeComponent();
        _resizeDebounceTimer = DispatcherQueue?.CreateTimer();
        if (_resizeDebounceTimer is not null)
        {
            _resizeDebounceTimer.Interval = TimeSpan.FromMilliseconds(80);
            _resizeDebounceTimer.IsRepeating = false;
        }

        Loaded += OnControlLoaded;
        Unloaded += OnControlUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    public StorageNode? RootNode
    {
        get => (StorageNode?)GetValue(RootNodeProperty);
        set => SetValue(RootNodeProperty, value);
    }

    public int RefreshToken
    {
        get => (int)GetValue(RefreshTokenProperty);
        set => SetValue(RefreshTokenProperty, value);
    }

    public event EventHandler<StorageNode>? NodeDrillDownRequested;
    public event EventHandler<StorageNode>? OpenInExplorerRequested;
    public event EventHandler<StorageNode>? DeleteRequested;

    private static void OnRootNodeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TreemapControl control)
        {
            control.RenderTiles(force: true);
        }
    }

    private static void OnRefreshTokenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TreemapControl control)
        {
            control.RenderTiles(force: true);
        }
    }

    private void OnControlLoaded(object sender, RoutedEventArgs e)
    {
        if (_resizeDebounceTimer is not null)
        {
            _resizeDebounceTimer.Tick -= OnResizeDebounceTick;
            _resizeDebounceTimer.Tick += OnResizeDebounceTick;
        }

        if (TileCanvas.Children.Count == 0 && RootNode is not null)
        {
            RenderTiles(force: true);
        }
    }

    private void OnControlUnloaded(object sender, RoutedEventArgs e)
    {
        if (_resizeDebounceTimer is not null)
        {
            _resizeDebounceTimer.Stop();
            _resizeDebounceTimer.Tick -= OnResizeDebounceTick;
        }

        ClearTileCanvas();
        _lastRenderedNode = null;
        _lastRenderedWidth = 0;
        _lastRenderedHeight = 0;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        RenderTiles(force: true);
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RootNode is null)
        {
            return;
        }

        if (ReferenceEquals(_lastRenderedNode, RootNode) &&
            _lastRenderedVersion == RefreshToken &&
            _lastRenderedTheme == ActualTheme &&
            Math.Abs(e.NewSize.Width - _lastRenderedWidth) < SizeChangeThreshold &&
            Math.Abs(e.NewSize.Height - _lastRenderedHeight) < SizeChangeThreshold)
        {
            return;
        }

        // Render immediately on first layout; debounce rapid window resizes.
        if (TileCanvas.Children.Count == 0 || _resizeDebounceTimer is null)
        {
            RenderTiles(force: false);
            return;
        }

        _resizeDebounceTimer.Stop();
        _resizeDebounceTimer.Start();
    }

    private void OnResizeDebounceTick(DispatcherQueueTimer sender, object args)
    {
        RenderTiles(force: false);
    }

    private void ClearTileCanvas()
    {
        foreach (var child in TileCanvas.Children)
        {
            if (child is Button btn)
            {
                btn.Click -= OnTileButtonClick;
                if (btn.ContextFlyout is MenuFlyout flyout)
                {
                    foreach (var item in flyout.Items)
                    {
                        if (item is MenuFlyoutItem menuItem)
                        {
                            menuItem.Click -= OnFlyoutDrillDownClick;
                            menuItem.Click -= OnFlyoutOpenInExplorerClick;
                            menuItem.Click -= OnFlyoutDeleteClick;
                            menuItem.Tag = null;
                        }
                    }
                    flyout.Items.Clear();
                }
                btn.ContextFlyout = null;
                btn.Tag = null;
            }
        }

        TileCanvas.Children.Clear();
    }

    private void RenderTiles(bool force)
    {
        double width = TileCanvas.ActualWidth;
        double height = TileCanvas.ActualHeight;

        if (!force &&
            ReferenceEquals(_lastRenderedNode, RootNode) &&
            _lastRenderedVersion == RefreshToken &&
            _lastRenderedTheme == ActualTheme &&
            Math.Abs(width - _lastRenderedWidth) < SizeChangeThreshold &&
            Math.Abs(height - _lastRenderedHeight) < SizeChangeThreshold)
        {
            return;
        }

        ClearTileCanvas();

        if (width < 24 || height < 24 || RootNode is null)
        {
            _lastRenderedNode = RootNode;
            _lastRenderedVersion = RefreshToken;
            _lastRenderedTheme = ActualTheme;
            _lastRenderedWidth = width;
            _lastRenderedHeight = height;
            return;
        }

        _lastRenderedNode = RootNode;
        _lastRenderedVersion = RefreshToken;
        _lastRenderedTheme = ActualTheme;
        _lastRenderedWidth = width;
        _lastRenderedHeight = height;

        var items = RootNode.Children
            .Where(c => c.SizeBytes > 0)
            .OrderByDescending(c => c.SizeBytes)
            .Take(MaxDisplayedTiles)
            .ToList();

        if (items.Count == 0)
        {
            var emptyLabel = new TextBlock
            {
                Text = "No sized items inside this folder.",
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                Foreground = TryGetBrush("TextFillColorSecondaryBrush"),
            };
            Canvas.SetLeft(emptyLabel, 12);
            Canvas.SetTop(emptyLabel, 12);
            TileCanvas.Children.Add(emptyLabel);
            return;
        }

        var rects = ComputeTreemap(items, 0, 0, width, height);
        var folderBorderBrush = TryGetBrush("CmwAccentBrush") ?? TryGetBrush("CardStrokeColorDefaultBrush");
        var fileBorderBrush = TryGetBrush("CardStrokeColorDefaultBrush");
        var folderFillBrush = TryGetBrush("LayerOnMicaBaseAltFillColorSecondaryBrush") ?? TryGetBrush("CardBackgroundFillColorDefaultBrush");
        var fileFillBrush = TryGetBrush("CardBackgroundFillColorDefaultBrush");
        var textBrush = TryGetBrush("TextFillColorPrimaryBrush");
        var subTextBrush = TryGetBrush("TextFillColorSecondaryBrush");
        var accentTextBrush = TryGetBrush("CmwAccentTextBrush");

        foreach (var (node, rect) in rects)
        {
            double w = Math.Max(0, rect.W - 3);
            double h = Math.Max(0, rect.H - 3);
            if (w < 6 || h < 6) continue;

            var tileContent = BuildTileContent(node, w, h, textBrush, subTextBrush, accentTextBrush);
            var btn = new Button
            {
                Width = w,
                Height = h,
                Padding = new Thickness(6, 4, 6, 4),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(node.IsDirectory ? 1.5 : 1),
                BorderBrush = node.IsDirectory ? folderBorderBrush : fileBorderBrush,
                Background = node.IsDirectory ? folderFillBrush : fileFillBrush,
                Content = tileContent,
                Tag = node,
            };

            string sizeText = ByteSize.Format(node.SizeBytes);
            string kind = node.IsDirectory ? "Folder" : "File";
            string tooltipText = $"{node.Name} ({kind})\nSize: {sizeText} ({node.FractionOfParent:P1})\nPath: {node.FullPath}";
            ToolTipService.SetToolTip(btn, tooltipText);
            AutomationProperties.SetName(btn, $"{node.Name}, {kind}, {sizeText}");

            btn.ContextFlyout = BuildTileFlyout(node);
            btn.Click += OnTileButtonClick;

            Canvas.SetLeft(btn, rect.X + 1.5);
            Canvas.SetTop(btn, rect.Y + 1.5);
            TileCanvas.Children.Add(btn);
        }
    }

    private void OnTileButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: StorageNode node })
        {
            if (node.IsDirectory)
            {
                NodeDrillDownRequested?.Invoke(this, node);
            }
            else
            {
                OpenInExplorerRequested?.Invoke(this, node);
            }
        }
    }

    private void OnFlyoutDrillDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: StorageNode node })
        {
            NodeDrillDownRequested?.Invoke(this, node);
        }
    }

    private void OnFlyoutOpenInExplorerClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: StorageNode node })
        {
            OpenInExplorerRequested?.Invoke(this, node);
        }
    }

    private void OnFlyoutDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: StorageNode node })
        {
            DeleteRequested?.Invoke(this, node);
        }
    }

    private UIElement BuildTileContent(
        StorageNode node,
        double width,
        double height,
        Brush? primaryBrush,
        Brush? secondaryBrush,
        Brush? accentTextBrush)
    {
        if (width < 46 || height < 28)
        {
            return new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 12,
                Glyph = node.IsDirectory ? "\uE8B7" : "\uE8A5",
                Foreground = primaryBrush,
            };
        }

        var stack = new StackPanel { Spacing = 2 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        titleRow.Children.Add(new FontIcon
        {
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 12,
            Glyph = node.IsDirectory ? "\uE8B7" : "\uE8A5",
            Foreground = node.IsDirectory ? accentTextBrush ?? primaryBrush : secondaryBrush,
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = node.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(20, width - 34),
            Foreground = primaryBrush,
        });
        stack.Children.Add(titleRow);

        if (height >= 44)
        {
            stack.Children.Add(new TextBlock
            {
                Text = ByteSize.Format(node.SizeBytes),
                FontSize = 11,
                Foreground = secondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        if (height >= 64 && width >= 110)
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"{node.FractionOfParent:P1}",
                FontSize = 11,
                Foreground = secondaryBrush,
            });
        }

        return stack;
    }

    private MenuFlyout BuildTileFlyout(StorageNode node)
    {
        var flyout = new MenuFlyout();

        if (node.IsDirectory)
        {
            var drillItem = new MenuFlyoutItem
            {
                Text = "Open folder",
                Icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE8B7" },
                Tag = node,
            };
            drillItem.Click += OnFlyoutDrillDownClick;
            flyout.Items.Add(drillItem);
        }

        var explorerItem = new MenuFlyoutItem
        {
            Text = "Open in Explorer",
            Icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE838" },
            Tag = node,
        };
        explorerItem.Click += OnFlyoutOpenInExplorerClick;
        flyout.Items.Add(explorerItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var deleteItem = new MenuFlyoutItem
        {
            Text = "Move to Recycle Bin",
            Icon = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE74D" },
            Tag = node,
        };
        deleteItem.Click += OnFlyoutDeleteClick;
        flyout.Items.Add(deleteItem);

        return flyout;
    }

    private static List<(StorageNode Node, TileRect Rect)> ComputeTreemap(
        IReadOnlyList<StorageNode> nodes,
        double x,
        double y,
        double width,
        double height)
    {
        var results = new List<(StorageNode, TileRect)>(nodes.Count);
        SplitSlice(nodes, 0, nodes.Count, x, y, width, height, results);
        return results;
    }

    private static void SplitSlice(
        IReadOnlyList<StorageNode> nodes,
        int start,
        int count,
        double x,
        double y,
        double width,
        double height,
        List<(StorageNode, TileRect)> results)
    {
        if (count <= 0 || width <= 0 || height <= 0) return;

        if (count == 1)
        {
            results.Add((nodes[start], new TileRect(x, y, width, height)));
            return;
        }

        long total = 0;
        for (int i = 0; i < count; i++)
        {
            total += Math.Max(1, nodes[start + i].SizeBytes);
        }

        long halfTarget = total / 2;
        long running = 0;
        int splitIndex = 1;
        for (int i = 0; i < count - 1; i++)
        {
            running += Math.Max(1, nodes[start + i].SizeBytes);
            splitIndex = i + 1;
            if (running >= halfTarget) break;
        }

        double ratio = total > 0 ? (double)running / total : 0.5;
        ratio = Math.Clamp(ratio, 0.08, 0.92);

        if (width >= height)
        {
            double leftW = width * ratio;
            SplitSlice(nodes, start, splitIndex, x, y, leftW, height, results);
            SplitSlice(nodes, start + splitIndex, count - splitIndex, x + leftW, y, width - leftW, height, results);
        }
        else
        {
            double topH = height * ratio;
            SplitSlice(nodes, start, splitIndex, x, y, width, topH, results);
            SplitSlice(nodes, start + splitIndex, count - splitIndex, x, y + topH, width, height - topH, results);
        }
    }

    private Brush? TryGetBrush(string key) => ThemeResourceHelper.ResolveBrush(this, key);

    private readonly record struct TileRect(double X, double Y, double W, double H);
}
