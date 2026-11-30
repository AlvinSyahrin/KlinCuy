using System.Collections.ObjectModel;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed partial class DuplicateGroupDisplay : ObservableObject
{
    public DuplicateGroupDisplay(DuplicateGroup group, Action selectionChanged)
    {
        Group = group;
        ShortHash = group.Hash.Length > 12 ? group.Hash[..12] : group.Hash;
        SingleSizeText = ByteSize.Format(group.SizeBytes);
        WastedSizeText = ByteSize.Format(group.WastedBytes);
        Files = new ObservableCollection<ScanItem>(group.Files);
        foreach (var file in Files)
        {
            file.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ScanItem.IsSelected))
                {
                    selectionChanged();
                }
            };
        }
    }

    public DuplicateGroup Group { get; }
    public string ShortHash { get; }
    public string SingleSizeText { get; }
    public string WastedSizeText { get; }
    public ObservableCollection<ScanItem> Files { get; }
}

public sealed partial class LargeDuplicatesViewModel : PageViewModelBase
{
    private readonly ILargeAndDuplicatesService _service;
    private readonly DialogService _dialogService;

    public LargeDuplicatesViewModel(
        ISafetyGuard safetyGuard,
        ILargeAndDuplicatesService service,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _service = service;
        _dialogService = dialogService;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            ScanRoots.Add(profile);
        }
    }

    public ObservableCollection<string> ScanRoots { get; } = new();
    public ObservableCollection<ScanItem> LargeFiles { get; } = new();
    public ObservableCollection<DuplicateGroupDisplay> DuplicateGroups { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDuplicatesTab))]
    [NotifyPropertyChangedFor(nameof(SelectedCountText))]
    private bool _isLargeFilesTab = true;

    public bool IsDuplicatesTab => !IsLargeFilesTab;

    [ObservableProperty]
    private int _minLargeFileMb = 100;

    [ObservableProperty]
    private int _minDuplicateMb = 1;

    [ObservableProperty]
    private int _selectedLargeCount;

    [ObservableProperty]
    private long _selectedLargeBytes;

    [ObservableProperty]
    private int _selectedDuplicateCount;

    [ObservableProperty]
    private long _selectedDuplicateBytes;

    public string SelectedCountText => IsLargeFilesTab
        ? $"{SelectedLargeCount} large file(s) selected ({ByteSize.Format(SelectedLargeBytes)})"
        : $"{SelectedDuplicateCount} duplicate copy/copies selected ({ByteSize.Format(SelectedDuplicateBytes)})";

    public bool HasActiveSelection => IsLargeFilesTab ? SelectedLargeCount > 0 : SelectedDuplicateCount > 0;
    public bool HasDuplicateGroups => DuplicateGroups.Count > 0;
    public bool HasSelectedDuplicates => SelectedDuplicateCount > 0;

    public string RecycleButtonLabel => IsDryRun ? "Simulate Recycle Bin move" : "Move selected to Recycle Bin";

    protected override void OnDryRunStateChanged(bool isDryRun)
    {
        base.OnDryRunStateChanged(isDryRun);
        OnPropertyChanged(nameof(RecycleButtonLabel));
    }

    public void AddScanRoot(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        if (!ScanRoots.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            ScanRoots.Add(folder);
        }
    }

    [RelayCommand]
    private void RemoveScanRoot(string folder)
    {
        ScanRoots.Remove(folder);
    }

    [RelayCommand]
    private void SwitchToLargeFiles()
    {
        IsLargeFilesTab = true;
        OnPropertyChanged(nameof(IsLargeFilesTab));
        OnPropertyChanged(nameof(HasActiveSelection));
    }

    [RelayCommand]
    private void SwitchToDuplicates()
    {
        IsLargeFilesTab = false;
        OnPropertyChanged(nameof(IsDuplicatesTab));
        OnPropertyChanged(nameof(HasActiveSelection));
    }

    [RelayCommand]
    public async Task ScanAsync()
    {
        if (ScanRoots.Count == 0)
        {
            FinishError("Add at least one folder to scan.");
            return;
        }

        var ct = BeginOperation("Scanning large files and duplicates...", "Walking selected folders...");
        try
        {
            var progress = CreateProgressReporter();
            long largeMin = (long)MinLargeFileMb * 1024L * 1024L;
            long dupMin = (long)MinDuplicateMb * 1024L * 1024L;

            StatusMessage = "Finding large files...";
            var large = await _service.FindLargeFilesAsync(ScanRoots, largeMin, 500, progress, ct);

            StatusMessage = "Hashing files to detect exact duplicates...";
            var dups = await _service.FindDuplicatesAsync(ScanRoots, dupMin, progress, ct);

            LargeFiles.Clear();
            foreach (var item in large)
            {
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ScanItem.IsSelected)) RefreshSelectionCounts();
                };
                LargeFiles.Add(item);
            }

            DuplicateGroups.Clear();
            foreach (var g in dups)
            {
                DuplicateGroups.Add(new DuplicateGroupDisplay(g, RefreshSelectionCounts));
            }

            RefreshSelectionCounts();
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(LargeFiles.Count > 0 || DuplicateGroups.Count > 0);
        }
        catch (Exception ex)
        {
            FinishError($"Scan failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void KeepOldest()
    {
        foreach (var group in DuplicateGroups)
        {
            var ordered = group.Files
                .OrderBy(f => f.LastModified ?? DateTimeOffset.MaxValue)
                .ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].IsSelected = i > 0 && ordered[i].Risk != RiskLevel.Critical;
            }
        }
        RefreshSelectionCounts();
    }

    [RelayCommand]
    private void KeepNewest()
    {
        foreach (var group in DuplicateGroups)
        {
            var ordered = group.Files
                .OrderByDescending(f => f.LastModified ?? DateTimeOffset.MinValue)
                .ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].IsSelected = i > 0 && ordered[i].Risk != RiskLevel.Critical;
            }
        }
        RefreshSelectionCounts();
    }

    [RelayCommand]
    private void DeselectDuplicates()
    {
        foreach (var group in DuplicateGroups)
        {
            foreach (var file in group.Files)
            {
                file.IsSelected = false;
            }
        }
        RefreshSelectionCounts();
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var targets = IsLargeFilesTab
            ? LargeFiles.Where(f => f.IsSelected).ToList()
            : DuplicateGroups.SelectMany(g => g.Files).Where(f => f.IsSelected).ToList();

        if (targets.Count == 0) return;

        var criticalNames = targets.Where(t => t.Risk == RiskLevel.Critical).Select(t => t.Name).ToList();
        if (!await _dialogService.ConfirmCriticalItemsAsync(RecycleButtonLabel, criticalNames, IsDryRun))
        {
            return;
        }

        if (!IsDryRun)
        {
            long bytes = targets.Sum(t => t.SizeBytes);
            bool ok = await _dialogService.ConfirmAsync(
                "Move files to Recycle Bin",
                $"Move {targets.Count} selected file(s) ({ByteSize.Format(bytes)}) to the Recycle Bin?",
                "Move to Recycle Bin",
                "Cancel");
            if (!ok) return;
        }

        var ct = BeginOperation(IsDryRun ? "Simulating Recycle Bin move..." : "Moving files to Recycle Bin...", "Processing files...");
        try
        {
            var result = await _service.DeleteAsync(targets, CreateProgressReporter(), ct);
            if (!IsDryRun)
            {
                if (IsLargeFilesTab)
                {
                    foreach (var t in targets) LargeFiles.Remove(t);
                }
                else
                {
                    for (int i = DuplicateGroups.Count - 1; i >= 0; i--)
                    {
                        var group = DuplicateGroups[i];
                        foreach (var t in targets) group.Files.Remove(t);
                        if (group.Files.Count <= 1) DuplicateGroups.RemoveAt(i);
                    }
                }
            }
            RefreshSelectionCounts();
            FinishReady();
            ShowResultBanner(result, "Moved to Recycle Bin", "Would move to Recycle Bin");
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(true);
        }
        catch (Exception ex)
        {
            FinishError($"Recycle Bin operation failed: {ex.Message}");
        }
    }

    private void RefreshSelectionCounts()
    {
        var largeSel = LargeFiles.Where(f => f.IsSelected).ToList();
        SelectedLargeCount = largeSel.Count;
        SelectedLargeBytes = largeSel.Sum(f => f.SizeBytes);

        var dupSel = DuplicateGroups.SelectMany(g => g.Files).Where(f => f.IsSelected).ToList();
        SelectedDuplicateCount = dupSel.Count;
        SelectedDuplicateBytes = dupSel.Sum(f => f.SizeBytes);

        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(HasActiveSelection));
        OnPropertyChanged(nameof(HasDuplicateGroups));
        OnPropertyChanged(nameof(HasSelectedDuplicates));
    }
}
