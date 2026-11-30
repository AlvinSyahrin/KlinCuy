using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Core.Contracts;

/// <summary>
/// Gmail cleanup using the user's own OAuth Desktop client (imported once, stored with DPAPI under
/// <see cref="Safety.SecretNames.GmailClientSecret"/>). Messages are moved to Trash, never deleted permanently.
/// </summary>
public interface IGmailCleanerService
{
    /// <summary>True when a client secret JSON has been imported.</summary>
    bool HasClientSecret { get; }

    bool IsSignedIn { get; }

    /// <summary>Signed-in account address, or null.</summary>
    string? AccountEmail { get; }

    /// <summary>Validates and imports a downloaded client_secret JSON file into the DPAPI secret store.</summary>
    Task<bool> ImportClientSecretAsync(string jsonFilePath, CancellationToken cancellationToken = default);

    /// <summary>Removes the stored client secret and tokens.</summary>
    Task RemoveClientSecretAsync(CancellationToken cancellationToken = default);

    /// <summary>Opens the browser for OAuth consent (loopback flow). Tokens are stored encrypted.</summary>
    Task<bool> SignInAsync(CancellationToken cancellationToken = default);

    /// <summary>Revokes and deletes the stored token.</summary>
    Task SignOutAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts messages per category.</summary>
    /// <param name="olderThanDays">Only count messages older than this many days (0 = any age).</param>
    /// <param name="largeAttachmentMinBytes">Threshold for <see cref="GmailCategoryType.LargeAttachments"/>.</param>
    Task<IReadOnlyList<GmailCategorySummary>> GetCategorySummariesAsync(
        int olderThanDays = 30,
        long largeAttachmentMinBytes = 10L * 1024 * 1024,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Moves every message matching the summary's query to Trash (batchModify). Respects Dry-Run.</summary>
    Task<CleanResult> TrashCategoryAsync(GmailCategorySummary summary, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default);
}
