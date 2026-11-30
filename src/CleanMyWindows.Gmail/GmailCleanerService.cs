using System.Net.Mail;
using System.Runtime.CompilerServices;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Services;

[assembly: InternalsVisibleTo("CleanMyWindows.Core.Tests")]

namespace CleanMyWindows.Gmail;

/// <summary>
/// Scans Gmail categories and moves selected messages to Trash via batchModify,
/// always respecting <see cref="ISafetyGuard.IsDryRun"/>.
/// </summary>
public sealed class GmailCleanerService : IGmailCleanerService, IDisposable
{
    private const string ApplicationName = "KlinCuy";
    private const string UserId = "me";
    private const int BatchModifyChunkSize = 1000;
    private const int MaxScanMessagesPerCategory = 2000;
    private const int MetadataSampleLimit = 50;

    private readonly ISafetyGuard _guard;
    private readonly GmailAuthHelper _authHelper;
    private UserCredential? _credential;
    private GmailService? _gmailService;
    private bool _disposed;

    public GmailCleanerService(ISafetyGuard guard, ISecretStore secretStore)
    {
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _authHelper = new GmailAuthHelper(secretStore ?? throw new ArgumentNullException(nameof(secretStore)));
    }

    public bool HasClientSecret => _authHelper.HasClientSecret;

    public bool IsSignedIn => _credential is not null || _authHelper.HasStoredToken;

    public string? AccountEmail { get; private set; }

    public Task<bool> ImportClientSecretAsync(string jsonFilePath, CancellationToken cancellationToken = default)
        => _authHelper.ImportClientSecretAsync(jsonFilePath, cancellationToken);

    public async Task RemoveClientSecretAsync(CancellationToken cancellationToken = default)
    {
        await _authHelper.SignOutAsync(_credential, cancellationToken).ConfigureAwait(false);
        await _authHelper.RemoveClientSecretAsync(cancellationToken).ConfigureAwait(false);
        ResetSession();
    }

    public async Task<bool> SignInAsync(CancellationToken cancellationToken = default)
    {
        UserCredential? credential = await _authHelper.AuthorizeAsync(cancellationToken).ConfigureAwait(false);
        if (credential is null)
        {
            return false;
        }

        _credential = credential;
        _gmailService?.Dispose();
        _gmailService = new GmailService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = ApplicationName,
        });

        try
        {
            Profile profile = await _gmailService.Users.GetProfile(UserId).ExecuteAsync(cancellationToken).ConfigureAwait(false);
            AccountEmail = profile.EmailAddress;
        }
        catch
        {
            AccountEmail = null;
        }

        return true;
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _authHelper.SignOutAsync(_credential, cancellationToken).ConfigureAwait(false);
        ResetSession();
    }

    public async Task<IReadOnlyList<GmailCategorySummary>> GetCategorySummariesAsync(
        int olderThanDays = 30,
        long largeAttachmentMinBytes = 10L * 1024 * 1024,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        GmailService service = await EnsureServiceAsync(cancellationToken).ConfigureAwait(false);
        GmailCategoryType[] categories = Enum.GetValues<GmailCategoryType>();
        var summaries = new List<GmailCategorySummary>(categories.Length);

        for (int i = 0; i < categories.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GmailCategoryType category = categories[i];
            string query = GmailQueryBuilder.BuildQuery(category, olderThanDays, largeAttachmentMinBytes);

            double percent = (double)i / categories.Length * 100d;
            progress?.Report(new ScanProgress(percent, $"Scanning Gmail: {category}...", summaries.Sum(s => s.MessageCount)));

            (List<string> messageIds, bool isEstimate) = await ListMessageIdsAsync(
                service,
                query,
                includeSpamTrash: category == GmailCategoryType.Spam,
                maxMessages: MaxScanMessagesPerCategory,
                cancellationToken).ConfigureAwait(false);

            (long estimatedSizeBytes, IReadOnlyList<string> topSenders) = await SampleMetadataAsync(
                service,
                messageIds,
                cancellationToken).ConfigureAwait(false);

            summaries.Add(new GmailCategorySummary
            {
                Category = category,
                Query = query,
                MessageCount = messageIds.Count,
                IsEstimate = isEstimate,
                EstimatedSizeBytes = estimatedSizeBytes,
                TopSenders = topSenders,
                Risk = category == GmailCategoryType.LargeAttachments ? RiskLevel.Caution : RiskLevel.Safe,
                IsSelected = category != GmailCategoryType.LargeAttachments && messageIds.Count > 0,
            });
        }

        progress?.Report(new ScanProgress(100d, "Gmail scan complete.", summaries.Sum(s => s.MessageCount)));
        return summaries;
    }

    public async Task<CleanResult> TrashCategoryAsync(
        GmailCategorySummary summary,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);

        if (_guard.IsDryRun)
        {
            progress?.Report(new ScanProgress(100d, $"[Dry-Run] Simulated trashing {summary.MessageCount} messages for {summary.Category}.", summary.MessageCount));
            return new CleanResult
            {
                WasDryRun = true,
                ItemsProcessed = summary.MessageCount,
                BytesFreed = summary.EstimatedSizeBytes,
                Messages = { $"[Dry-Run] Would move {summary.MessageCount} messages matching '{summary.Query}' to Trash." },
            };
        }

        if (string.IsNullOrWhiteSpace(summary.Query))
        {
            return CleanResult.Failed(dryRun: false, "Category query is empty.");
        }

        GmailService service = await EnsureServiceAsync(cancellationToken).ConfigureAwait(false);
        (List<string> messageIds, _) = await ListMessageIdsAsync(
            service,
            summary.Query,
            includeSpamTrash: summary.Category == GmailCategoryType.Spam,
            maxMessages: int.MaxValue,
            cancellationToken).ConfigureAwait(false);

        if (messageIds.Count == 0)
        {
            return CleanResult.Empty(dryRun: false);
        }

        var result = new CleanResult { WasDryRun = false };
        int processed = 0;

        foreach (string[] chunk in messageIds.Chunk(BatchModifyChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var requestBody = new BatchModifyMessagesRequest
            {
                Ids = chunk,
                AddLabelIds = ["TRASH"],
                RemoveLabelIds = GetRemoveLabelIds(summary.Category),
            };

            try
            {
                await service.Users.Messages.BatchModify(requestBody, UserId).ExecuteAsync(cancellationToken).ConfigureAwait(false);
                processed += chunk.Length;
                result.ItemsProcessed += chunk.Length;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.ItemsFailed += chunk.Length;
                result.Errors.Add($"BatchModify failed for {chunk.Length} messages: {ex.Message}");
            }

            double percent = (double)processed / messageIds.Count * 100d;
            progress?.Report(new ScanProgress(percent, $"Moved {processed}/{messageIds.Count} messages to Trash...", processed));
        }

        if (result.ItemsProcessed > 0 && summary.MessageCount > 0)
        {
            double ratio = Math.Min(1d, (double)result.ItemsProcessed / summary.MessageCount);
            result.BytesFreed = (long)(summary.EstimatedSizeBytes * ratio);
        }

        result.Messages.Add($"Moved {result.ItemsProcessed} messages in '{summary.Category}' to Trash.");
        return result;
    }

    private async Task<GmailService> EnsureServiceAsync(CancellationToken cancellationToken)
    {
        if (_gmailService is not null)
        {
            return _gmailService;
        }

        bool signedIn = await SignInAsync(cancellationToken).ConfigureAwait(false);
        if (!signedIn || _gmailService is null)
        {
            throw new InvalidOperationException("Gmail client secret is missing or OAuth authorization failed.");
        }

        return _gmailService;
    }

    private static async Task<(List<string> Ids, bool IsEstimate)> ListMessageIdsAsync(
        GmailService service,
        string query,
        bool includeSpamTrash,
        int maxMessages,
        CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        string? pageToken = null;
        bool isEstimate = false;

        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            UsersResource.MessagesResource.ListRequest listRequest = service.Users.Messages.List(UserId);
            listRequest.Q = query;
            listRequest.IncludeSpamTrash = includeSpamTrash;
            listRequest.MaxResults = Math.Min(500, Math.Max(1, maxMessages - ids.Count));
            listRequest.PageToken = pageToken;

            ListMessagesResponse response = await listRequest.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            if (response.Messages is not null)
            {
                foreach (Message msg in response.Messages)
                {
                    if (!string.IsNullOrEmpty(msg.Id))
                    {
                        ids.Add(msg.Id);
                    }
                }
            }

            pageToken = response.NextPageToken;
            if (ids.Count >= maxMessages && !string.IsNullOrEmpty(pageToken))
            {
                isEstimate = true;
                break;
            }
        }
        while (!string.IsNullOrEmpty(pageToken));

        return (ids, isEstimate);
    }

    private static async Task<(long EstimatedSizeBytes, IReadOnlyList<string> TopSenders)> SampleMetadataAsync(
        GmailService service,
        IReadOnlyList<string> messageIds,
        CancellationToken cancellationToken)
    {
        if (messageIds.Count == 0)
        {
            return (0L, Array.Empty<string>());
        }

        int sampleCount = Math.Min(MetadataSampleLimit, messageIds.Count);
        int sampledMessages = 0;
        long sampleSizeSum = 0;
        var domainCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < sampleCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Message message;
            try
            {
                UsersResource.MessagesResource.GetRequest getRequest = service.Users.Messages.Get(UserId, messageIds[i]);
                getRequest.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
                getRequest.MetadataHeaders = "From";

                message = await getRequest.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (GoogleApiException)
            {
                continue;
            }

            sampledMessages++;
            sampleSizeSum += message.SizeEstimate ?? 0;

            string? fromHeader = message.Payload?.Headers?
                .FirstOrDefault(h => string.Equals(h.Name, "From", StringComparison.OrdinalIgnoreCase))
                ?.Value;

            string? domain = ExtractSenderDomain(fromHeader);
            if (!string.IsNullOrEmpty(domain))
            {
                domainCounts[domain] = domainCounts.TryGetValue(domain, out int count) ? count + 1 : 1;
            }
        }

        if (sampledMessages == 0)
        {
            return (0L, Array.Empty<string>());
        }

        long estimatedSizeBytes = sampledMessages == messageIds.Count
            ? sampleSizeSum
            : (long)((double)sampleSizeSum / sampledMessages * messageIds.Count);

        IReadOnlyList<string> topSenders = domainCounts
            .OrderByDescending(kvp => kvp.Value)
            .ThenBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .Select(kvp => kvp.Key)
            .ToList();

        return (estimatedSizeBytes, topSenders);
    }

    internal static string? ExtractSenderDomain(string? fromHeader)
    {
        if (string.IsNullOrWhiteSpace(fromHeader))
        {
            return null;
        }

        try
        {
            var address = new MailAddress(fromHeader);
            return string.IsNullOrWhiteSpace(address.Host) ? null : address.Host.ToLowerInvariant();
        }
        catch (FormatException)
        {
            int atIndex = fromHeader.LastIndexOf('@');
            if (atIndex < 0 || atIndex == fromHeader.Length - 1)
            {
                return null;
            }

            string tail = fromHeader[(atIndex + 1)..].Trim('>', ' ', '"', '\'');
            int spaceIndex = tail.IndexOfAny([' ', '>', ';', ',']);
            return spaceIndex > 0 ? tail[..spaceIndex].ToLowerInvariant() : tail.ToLowerInvariant();
        }
    }

    internal static IList<string> GetRemoveLabelIds(GmailCategoryType category) =>
        category == GmailCategoryType.Spam
            ? ["INBOX", "SPAM"]
            : ["INBOX"];

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ResetSession();
    }

    private void ResetSession()
    {
        _credential = null;
        _gmailService?.Dispose();
        _gmailService = null;
        AccountEmail = null;
    }
}
