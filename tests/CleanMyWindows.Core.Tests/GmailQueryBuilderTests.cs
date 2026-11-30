using CleanMyWindows.Core.Models;
using CleanMyWindows.Core.Safety;
using CleanMyWindows.Core.Utilities;
using CleanMyWindows.Gmail;

namespace CleanMyWindows.Core.Tests;

public sealed class GmailQueryBuilderTests
{
    [Theory]
    [InlineData(GmailCategoryType.Promotions, "category:promotions")]
    [InlineData(GmailCategoryType.Social, "category:social")]
    [InlineData(GmailCategoryType.Updates, "category:updates -is:starred")]
    [InlineData(GmailCategoryType.Forums, "category:forums")]
    [InlineData(GmailCategoryType.Spam, "in:spam")]
    public void BuildBaseQuery_StandardCategories_ReturnsExpectedGmailOperator(GmailCategoryType category, string expected)
    {
        string actual = GmailQueryBuilder.BuildBaseQuery(category);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(10L * 1024 * 1024, "has:attachment larger:10M -in:sent -in:drafts -is:starred")]
    [InlineData(25L * 1024 * 1024, "has:attachment larger:25M -in:sent -in:drafts -is:starred")]
    [InlineData(512L * 1024, "has:attachment larger:1M -in:sent -in:drafts -is:starred")]
    public void BuildBaseQuery_LargeAttachments_FormatsSizeInMegabytes(long minBytes, string expected)
    {
        string actual = GmailQueryBuilder.BuildBaseQuery(GmailCategoryType.LargeAttachments, minBytes);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-5, null)]
    [InlineData(7, "older_than:7d")]
    [InlineData(30, "older_than:1m")]
    [InlineData(90, "older_than:3m")]
    [InlineData(365, "older_than:1y")]
    [InlineData(730, "older_than:2y")]
    public void BuildOlderThanFilter_FormatsDaysMonthsAndYears(int days, string? expected)
    {
        string? actual = GmailQueryBuilder.BuildOlderThanFilter(days);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void BuildQuery_WithDays_AppendsOlderThanFilter()
    {
        string query = GmailQueryBuilder.BuildQuery(GmailCategoryType.Promotions, olderThanDays: 90);

        Assert.Equal("category:promotions older_than:3m", query);
    }

    [Fact]
    public void BuildQuery_WithZeroDays_OmitsOlderThanFilter()
    {
        string query = GmailQueryBuilder.BuildQuery(GmailCategoryType.Spam, olderThanDays: 0);

        Assert.Equal("in:spam", query);
    }

    [Fact]
    public void BuildQuery_WithExplicitMonthsAndYears_UsesExpectedTokens()
    {
        Assert.Equal("category:social older_than:6m", GmailQueryBuilder.BuildQuery(GmailCategoryType.Social, olderThanMonths: 6, olderThanYears: null));
        Assert.Equal("category:updates -is:starred older_than:2y", GmailQueryBuilder.BuildQuery(GmailCategoryType.Updates, olderThanMonths: null, olderThanYears: 2));
        Assert.Equal("has:attachment larger:15M -in:sent -in:drafts -is:starred older_than:1y", GmailQueryBuilder.BuildQuery(GmailCategoryType.LargeAttachments, olderThanMonths: 6, olderThanYears: 1, largeAttachmentMinBytes: 15L * 1024 * 1024));
    }

    [Fact]
    public async Task GmailCleaner_SpamLabelRemoval_Disposable_AndCorruptTokenHandling()
    {
        Assert.Contains("SPAM", GmailCleanerService.GetRemoveLabelIds(GmailCategoryType.Spam));
        Assert.DoesNotContain("SPAM", GmailCleanerService.GetRemoveLabelIds(GmailCategoryType.Promotions));

        string sandbox = Path.Combine(Path.GetTempPath(), "cmw-gmail-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(sandbox);
            var guard = new SafetyGuard(paths);
            var store = new DpapiSecretStore(paths);

            using (var service = new GmailCleanerService(guard, store))
            {
                Assert.False(service.HasClientSecret);
            }

            await store.SaveAsync(SecretNames.GmailTokenPrefix + "user", "{not-valid-json");
            var dataStore = new GmailAuthHelper.SecretStoreDataStore(store);
            var token = await dataStore.GetAsync<Dictionary<string, string>>("user");
            Assert.Null(token);
            Assert.False(store.Exists(SecretNames.GmailTokenPrefix + "user"));
        }
        finally
        {
            try { Directory.Delete(sandbox, recursive: true); } catch (IOException) { }
        }
    }
}
