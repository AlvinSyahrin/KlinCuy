using System.Collections.ObjectModel;
using System.Diagnostics;
using CleanMyWindows.App.Services;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CleanMyWindows.App.ViewModels;

public sealed record DriveOption(string Path, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class StorageTreeViewModel : PageViewModelBase
{
    private readonly IStorageAnalyzerService _storageService;
    private readonly DialogService _dialogService;
    private bool _drivesLoaded;
    private bool _isLoadingDrives;

    public StorageTreeViewModel(
        ISafetyGuard safetyGuard,
        IStorageAnalyzerService storageService,
        DialogService dialogService)
        : base(safetyGuard)
    {
        _storageService = storageService;
        _dialogService = dialogService;
    }

    public ObservableCollection<DriveOption> Drives { get; } = new();
    public ObservableCollection<StorageNode> Breadcrumbs { get; } = new();
    public ObservableCollection<StorageNode> CurrentChildren { get; } = new();

    [ObservableProperty]
    private string _targetPath = @"C:\";

    [ObservableProperty]
    private DriveOption? _selectedDrive;

    [ObservableProperty]
    private StorageNode? _currentNode;

    [ObservableProperty]
    private int _treeVersion;

    [ObservableProperty]
    private string _currentSummaryText = string.Empty;

    partial void OnSelectedDriveChanged(DriveOption? value)
    {
        if (value is not null)
        {
            TargetPath = value.Path;
        }
    }

    public async Task LoadDrivesAsync(CancellationToken cancellationToken = default)
    {
        if (_drivesLoaded || _isLoadingDrives) return;
        _isLoadingDrives = true;
        try
        {
            var options = await Task.Run(() =>
            {
                var list = new List<DriveOption>();
                foreach (var d in _storageService.GetDrives())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string vol = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Drive" : d.VolumeLabel;
                    string label = $"{d.Name} ({vol}, {ByteSize.Format(d.AvailableFreeSpace)} free)";
                    list.Add(new DriveOption(d.RootDirectory.FullName, label));
                }
                return list;
            }, cancellationToken);

            Drives.Clear();
            foreach (var option in options)
            {
                Drives.Add(option);
            }

            if (Drives.Count == 0)
            {
                Drives.Add(new DriveOption(@"C:\", @"C:\"));
            }

            if (SelectedDrive is null)
            {
                SelectedDrive = Drives[0];
            }

            _drivesLoaded = true;
        }
        catch (OperationCanceledException)
        {
            // Cancelled before completion; allow retry on next navigation.
        }
        catch
        {
            Drives.Clear();
            Drives.Add(new DriveOption(@"C:\", @"C:\"));
            if (SelectedDrive is null)
            {
                SelectedDrive = Drives[0];
            }
        }
        finally
        {
            _isLoadingDrives = false;
        }
    }

    [RelayCommand]
    public async Task AnalyzeAsync()
    {
        if (string.IsNullOrWhiteSpace(TargetPath))
        {
            FinishError("Choose a drive or folder path to analyze.");
            return;
        }

        var ct = BeginOperation("Analyzing disk usage...", $"Scanning {TargetPath}...");
        try
        {
            var root = await _storageService.AnalyzeAsync(TargetPath, maxDepth: 4, CreateProgressReporter(), ct);
            SetCurrentNode(root);
            FinishReady();
        }
        catch (OperationCanceledException)
        {
            FinishCancelled(CurrentNode is not null);
        }
        catch (Exception ex)
        {
            FinishError($"Storage analysis failed: {ex.Message}");
        }
    }

    public void DrillInto(StorageNode? node)
    {
        if (node is null || !node.IsDirectory) return;
        SetCurrentNode(node);
    }

    [RelayCommand]
    private void NavigateUp()
    {
        if (CurrentNode?.Parent is not null)
        {
            SetCurrentNode(CurrentNode.Parent);
        }
    }

    public void OpenInExplorer(StorageNode? node)
    {
        if (node is null) return;
        try
        {
            if (node.IsDirectory && Directory.Exists(node.FullPath))
            {
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{node.FullPath}\"") { UseShellExecute = true });
            }
            else if (File.Exists(node.FullPath))
            {
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{node.FullPath}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            ShowResultBanner(CleanResult.Failed(IsDryRun, $"Could not open Explorer: {ex.Message}"));
        }
    }

    public async Task MoveToRecycleBinAsync(StorageNode? node)
    {
        if (node is null) return;

        if (SafetyGuard.IsProtectedPath(node.FullPath))
        {
            await _dialogService.ShowMessageAsync(
                "Protected path",
                $"'{node.FullPath}' is a protected Windows or user root folder and cannot be deleted.");
            return;
        }

        if (!IsDryRun)
        {
            bool ok = await _dialogService.ConfirmAsync(
                "Move to Recycle Bin",
                $"Move '{node.Name}' ({ByteSize.Format(node.SizeBytes)}) to the Recycle Bin?",
                "Move to Recycle Bin",
                "Cancel");
            if (!ok) return;
        }

        var result = await SafetyGuard.DeleteFileSafelyAsync(node.FullPath, DeleteMode.RecycleBin);
        if (result.Success && !result.WasDryRun && CurrentNode is not null)
        {
            CurrentNode.Children.Remove(node);
            CurrentChildren.Remove(node);
            CurrentNode.SizeBytes = Math.Max(0, CurrentNode.SizeBytes - node.SizeBytes);
            TreeVersion++;
            UpdateCurrentSummary();
        }
        ShowResultBanner(result, "Moved to Recycle Bin", "Would move to Recycle Bin");
    }

    private void SetCurrentNode(StorageNode node)
    {
        CurrentNode = node;

        var trail = new List<StorageNode>();
        var cursor = node;
        while (cursor is not null)
        {
            trail.Add(cursor);
            cursor = cursor.Parent;
        }
        trail.Reverse();

        Breadcrumbs.Clear();
        foreach (var item in trail)
        {
            Breadcrumbs.Add(item);
        }

        CurrentChildren.Clear();
        foreach (var child in node.Children.OrderByDescending(c => c.SizeBytes))
        {
            CurrentChildren.Add(child);
        }

        UpdateCurrentSummary();
    }

    private void UpdateCurrentSummary()
    {
        if (CurrentNode is null)
        {
            CurrentSummaryText = string.Empty;
            return;
        }
        string partialNote = CurrentNode.IsPartial ? " (some subfolders could not be read)" : string.Empty;
        CurrentSummaryText = $"{CurrentNode.FullPath}: {ByteSize.Format(CurrentNode.SizeBytes)} across {CurrentNode.FileCount} files and {CurrentNode.DirectoryCount} folders{partialNote}";
    }
}
