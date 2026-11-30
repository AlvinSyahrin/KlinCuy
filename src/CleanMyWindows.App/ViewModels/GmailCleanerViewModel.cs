using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class GmailCategoryDisplay : ObservableObject
{
    public GmailCategoryDisplay(GmailCategorySummary summary, Action selectionChanged)
    {
        Summary = summary;
        TopSendersText = summary.TopSenders.Count > 0
            ? $"Top senders: {string.Join(", ", summary.TopSenders)}"
            : "No sender details available";
        CountDisplay = summary.IsEstimate ? $"{summary.MessageCount}+ messages" : $"{summary.MessageCount} messages";
        SizeDisplay = ByteSize.Format(summary.EstimatedSizeBytes);

        summary.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GmailCategorySummary.IsSelected))
            {
                selectionChanged();
            }
        };
    }

    public GmailCategorySummary Summary { get; }
    public string TopSendersText { get; }
    public string CountDisplay { get; }
    public string SizeDisplay { get; }
}

public sealed partial class GmailCleanerViewModel : PageViewModelBase
{
    private readonly IGmailCleanerService _gmailService;
    private readonly DialogService _dialogService;

    public GmailCleanerViewModel(
        ISafetyGuard safetyGuard,
        IGmailCleanerService gmailService,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _gmailService = gmailService;
        _dialogService = dialogService;
        RefreshAuthStatus();
    }

    public ObservableCollection<GmailCategoryDisplay> Summaries { get; } = new();

    [ObservableProperty]
    private bool _hasClientSecret;

    [ObservableProperty]
    private bool _isSignedIn;

    [ObservableProperty]
    private string _accountStatusText = "Not connected";

    [ObservableProperty]
    private bool _includePromotions = true;

    [ObservableProperty]
    private bool _includeSocial = true;

    [ObservableProperty]
    private bool _includeUpdates = true;

    [ObservableProperty]
    private bool _includeForums = true;

    [ObservableProperty]
    private bool _includeSpam = true;

    [ObservableProperty]
    private bool _includeLargeAttachments = true;

    [ObservableProperty]
    private int _olderThanDays = 30;

    [ObservableProperty]
    private int _largeAttachmentMinMb = 10;

    [ObservableProperty]
    private int _selectedCategoryCount;

    public bool HasSelection => SelectedCategoryCount > 0;
    public bool CanScan => HasClientSecret && IsSignedIn;

    public string TrashButtonLabel => IsDryRun ? "Simulate move to Trash" : "Move selected to Trash";

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        OnPropertyChanged(nameof(TrashButtonLabel));
    }

    public void RefreshAuthStatus()
    {
        HasClientSecret = _gmailService.HasClientSecret;
        IsSignedIn = _gmailService.IsSignedIn;
        OnPropertyChanged(nameof(CanScan));

        if (!HasClientSecret)
        {
            AccountStatusText = "Step 1: Import your Google OAuth Desktop client_secret.json file.";
        }
        else if (!IsSignedIn)
        {
            AccountStatusText = "OAuth client configured (DPAPI encrypted). Click 'Sign in with Google' to authorize.";
        }
        else
        {
            AccountStatusText = string.IsNullOrWhiteSpace(_gmailService.AccountEmail)
                ? "Signed in to Gmail"
                : $"Connected as {_gmailService.AccountEmail}";
        }
    }

    public async Task ImportClientSecretAsync(string filePath)
    {
        try
        {
            bool ok = await _gmailService.ImportClientSecretAsync(filePath);
            RefreshAuthStatus();
            HasResultBanner = true;
            ResultBannerTitle = ok ? "OAuth client imported" : "Invalid client_secret.json";
            ResultBannerMessage = ok
                ? "Credentials stored encrypted with Windows DPAPI. You can now sign in with Google."
                : "The selected file is not a valid Google Desktop OAuth JSON file.";
            IsResultError = !ok;
        }
        catch (Exception ex)
        {
            HasResultBanner = true;
            ResultBannerTitle = "Import failed";
            ResultBannerMessage = ex.Message;
            IsResultError = true;
        }
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        var ct = BeginOperation("Signing in with Google...", "Complete sign-in in the browser window that opens...");
        try
        {
            bool ok = await _gmailService.SignInAsync(ct);
            RefreshAuthStatus();
            if (ok)
            {
                FinishEmpty();
                HasResultBanner = true;
                ResultBannerTitle = "Gmail connected";
                ResultBannerMessage = AccountStatusText;
                IsResultError = false;
            }
            else
            {
                FinishError("Google sign-in did not complete.");
            }
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(Summaries.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Sign-in failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        await _gmailService.SignOutAsync();
        Summaries.Clear();
        RefreshAuthStatus();
        FinishEmpty();
    }

    [RelayCommand]
    private async Task RemoveClientSecretAsync()
    {
        bool ok = await _dialogService.ConfirmAsync(
            "Remove OAuth credentials",
            "Remove the stored Gmail client_secret.json and sign-out tokens from DPAPI storage?",
            "Remove credentials",
            "Cancel");
        if (!ok) return;

        await _gmailService.RemoveClientSecretAsync();
        Summaries.Clear();
        RefreshAuthStatus();
        FinishEmpty();
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        if (!CanScan)
        {
            FinishError("Import your client_secret.json and sign in to Gmail first.");
            return;
        }

        var ct = BeginOperation("Scanning Gmail categories...", "Querying Gmail message counts and size estimates...");
        try
        {
            long minAttachmentBytes = (long)LargeAttachmentMinMb * 1024L * 1024L;
            var results = await _gmailService.GetCategorySummariesAsync(
                OlderThanDays,
                minAttachmentBytes,
                CreateProgressReporter(),
                ct);

            Summaries.Clear();
            foreach (var item in results)
            {
                if (!IsCategoryRequested(item.Category)) continue;
                item.IsSelected = item.Risk == RiskLevel.Safe && item.MessageCount > 0;
                Summaries.Add(new GmailCategoryDisplay(item, RefreshSelectionCount));
            }
            RefreshSelectionCount();
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(Summaries.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Gmail scan failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task MoveSelectedToTrashAsync()
    {
        var selected = Summaries.Where(s => s.Summary.IsSelected).Select(s => s.Summary).ToList();
        if (selected.Count == 0) return;

        var criticalNames = selected.Where(s => s.Risk == RiskLevel.Critical).Select(s => s.Category.ToString()).ToList();
        if (!await _dialogService.ConfirmCriticalItemsAsync(TrashButtonLabel, criticalNames, IsDryRun))
        {
            return;
        }

        if (!IsDryRun)
        {
            int count = selected.Sum(s => s.MessageCount);
            bool ok = await _dialogService.ConfirmAsync(
                "Move Gmail messages to Trash",
                $"Move approximately {count} message(s) across {selected.Count} category/categories to Gmail Trash? (Messages stay in Trash for 30 days and are never permanently deleted.)",
                "Move to Trash",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating Gmail Trash move..." : "Moving Gmail messages to Trash...", "Processing selected categories...");
        try
        {
            var combined = CleanResult.Empty(IsDryRun);
            var progress = CreateProgressReporter();
            foreach (var cat in selected)
            {
                ct.ThrowIfCancellationRequested();
                StatusMessage = $"Processing {cat.Category}...";
                var res = await _gmailService.TrashCategoryAsync(cat, progress, ct);
                combined.Merge(res);
            }
            FinishReady();
            ShowResultBanner(combined, "Moved to Gmail Trash", "Would move to Gmail Trash");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Gmail cleanup failed: {ex.Message}");
        }
    }

    private bool IsCategoryRequested(GmailCategoryType type) => type switch
    {
        GmailCategoryType.Promotions => IncludePromotions,
        GmailCategoryType.Social => IncludeSocial,
        GmailCategoryType.Updates => IncludeUpdates,
        GmailCategoryType.Forums => IncludeForums,
        GmailCategoryType.Spam => IncludeSpam,
        GmailCategoryType.LargeAttachments => IncludeLargeAttachments,
        _ => true,
    };

    private void RefreshSelectionCount()
    {
        SelectedCategoryCount = Summaries.Count(s => s.Summary.IsSelected);
        OnPropertyChanged(nameof(HasSelection));
    }
}
