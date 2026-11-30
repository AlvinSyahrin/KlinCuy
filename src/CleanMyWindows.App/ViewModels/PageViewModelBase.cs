using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace CleanMyWindows.App.ViewModels;

public enum PageVisualState
{
    Empty = 0,
    Loading = 1,
    Ready = 2,
    Error = 3,
}

/// <summary>
/// Shared state machine (Empty, Loading + Cancel, Ready, Error + Retry) and Dry-Run helpers for all module pages.
/// </summary>
public abstract partial class PageViewModelBase : ObservableObject, IDisposable
{
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly AsyncLocal<CancellationTokenSource?> _activeScopeCts = new();
    private CancellationTokenSource? _operationCts;
    private bool _disposed;

    protected PageViewModelBase(ISafetyGuard safetyGuard)
    {
        SafetyGuard = safetyGuard;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        SafetyGuard.DryRunChanged += OnSafetyGuardDryRunChanged;
    }

    public ISafetyGuard SafetyGuard { get; }

    public bool IsDryRun => SafetyGuard.IsDryRun;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private PageVisualState _visualState = PageVisualState.Empty;

    [ObservableProperty]
    private string _loadingTitle = "Scanning...";

    [ObservableProperty]
    private string _statusMessage = "Preparing...";

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    [ObservableProperty]
    private int _itemsFoundCount;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private string _resultBannerTitle = string.Empty;

    [ObservableProperty]
    private string _resultBannerMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultBannerSeverity))]
    private bool _hasResultBanner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultBannerSeverity))]
    private bool _isResultError;

    public bool IsEmpty => VisualState == PageVisualState.Empty;
    public bool IsLoading => VisualState == PageVisualState.Loading;
    public bool IsReady => VisualState == PageVisualState.Ready;
    public bool IsError => VisualState == PageVisualState.Error;

    public string CleanActionLabel => IsDryRun ? "Simulate clean" : "Clean selected";

    public InfoBarSeverity ResultBannerSeverity => IsResultError
        ? InfoBarSeverity.Error
        : (IsDryRun ? InfoBarSeverity.Informational : InfoBarSeverity.Success);

    protected void RunOnUiThread(Action action)
    {
        var queue = _dispatcherQueue ?? App.MainWindowInstance?.DispatcherQueue;
        if (queue is null || queue.HasThreadAccess)
        {
            action();
        }
        else
        {
            queue.TryEnqueue(() => action());
        }
    }

    protected virtual void OnDryRunStateChanged(bool isDryRun)
    {
        OnPropertyChanged(nameof(IsDryRun));
        OnPropertyChanged(nameof(CleanActionLabel));
        OnPropertyChanged(nameof(ResultBannerSeverity));
    }

    private void OnSafetyGuardDryRunChanged(object? sender, bool value) =>
        RunOnUiThread(() => OnDryRunStateChanged(value));

    protected CancellationToken BeginOperation(string loadingTitle, string initialMessage = "Starting...")
    {
        var previous = _operationCts;
        var cts = new CancellationTokenSource();
        _operationCts = cts;
        _activeScopeCts.Value = cts;

        if (previous is not null)
        {
            try
            {
                if (!previous.IsCancellationRequested)
                {
                    previous.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by the completing operation.
            }
        }

        HasResultBanner = false;
        ErrorMessage = string.Empty;
        LoadingTitle = loadingTitle;
        StatusMessage = initialMessage;
        ProgressPercent = 0;
        IsProgressIndeterminate = true;
        ItemsFoundCount = 0;
        VisualState = PageVisualState.Loading;
        return cts.Token;
    }

    protected IProgress<ScanProgress> CreateProgressReporter() =>
        new Progress<ScanProgress>(p =>
        {
            if (!string.IsNullOrWhiteSpace(p.Message))
            {
                StatusMessage = p.Message;
            }
            ItemsFoundCount = p.ItemsFound;
            if (p.Percent.HasValue)
            {
                IsProgressIndeterminate = false;
                ProgressPercent = Math.Clamp(p.Percent.Value, 0, 100);
            }
            else
            {
                IsProgressIndeterminate = true;
            }
        });

    protected void FinishEmpty()
    {
        if (!CleanupOperation()) return;
        VisualState = PageVisualState.Empty;
    }

    protected void FinishReady()
    {
        if (!CleanupOperation()) return;
        VisualState = PageVisualState.Ready;
    }

    protected void FinishError(string message)
    {
        if (!CleanupOperation()) return;
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? "An unexpected error occurred." : message;
        VisualState = PageVisualState.Error;
    }

    protected void FinishCancelled(bool returnToReadyIfDataExists)
    {
        if (!CleanupOperation()) return;
        VisualState = returnToReadyIfDataExists ? PageVisualState.Ready : PageVisualState.Empty;
        ResultBannerTitle = "Operation cancelled";
        ResultBannerMessage = "The scan or cleanup was stopped before finishing.";
        IsResultError = false;
        HasResultBanner = true;
    }

    protected void ShowResultBanner(CleanResult result, string pastVerb = "Cleaned", string dryRunVerb = "Would clean")
    {
        string size = ByteSize.Format(result.BytesFreed);
        if (result.WasDryRun)
        {
            ResultBannerTitle = "Dry-Run simulation complete";
            ResultBannerMessage = result.BytesFreed > 0
                ? $"Would free {size} across {result.ItemsProcessed} item(s). Skipped: {result.ItemsSkipped}."
                : $"{dryRunVerb} {result.ItemsProcessed} item(s). Skipped: {result.ItemsSkipped}.";
        }
        else
        {
            ResultBannerTitle = result.Success ? $"{pastVerb} complete" : $"{pastVerb} finished with issues";
            ResultBannerMessage = result.BytesFreed > 0
                ? $"Freed {size} across {result.ItemsProcessed} item(s). Failed: {result.ItemsFailed}, Skipped: {result.ItemsSkipped}."
                : $"{pastVerb} {result.ItemsProcessed} item(s). Failed: {result.ItemsFailed}, Skipped: {result.ItemsSkipped}.";
        }

        if (result.Errors.Count > 0)
        {
            ResultBannerMessage += $" First issue: {result.Errors[0]}";
        }

        IsResultError = !result.Success && !result.WasDryRun;
        HasResultBanner = true;
        OnPropertyChanged(nameof(ResultBannerSeverity));
    }

    [RelayCommand]
    public void CancelOperation()
    {
        var cts = _operationCts;
        if (cts is not null)
        {
            try
            {
                if (!cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }
    }

    [RelayCommand]
    private void DismissResultBanner() => HasResultBanner = false;

    private bool CleanupOperation()
    {
        var cts = _activeScopeCts.Value;
        if (cts is null)
        {
            var current = _operationCts;
            _operationCts = null;
            current?.Dispose();
            return true;
        }

        _activeScopeCts.Value = null;
        bool isCurrent = ReferenceEquals(cts, _operationCts);
        if (isCurrent)
        {
            _operationCts = null;
        }

        cts.Dispose();
        return isCurrent;
    }

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SafetyGuard.DryRunChanged -= OnSafetyGuardDryRunChanged;
        var cts = _operationCts;
        _operationCts = null;
        if (cts is not null)
        {
            try
            {
                if (!cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            cts.Dispose();
        }
    }
}
