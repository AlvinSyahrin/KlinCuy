using CleanMyWindows.Core.Models;

namespace CleanMyWindows.Gmail;

/// <summary>
/// Builds Gmail search queries for <see cref="GmailCategoryType"/> categories and age filters.
/// </summary>
public static class GmailQueryBuilder
{
    public const long BytesPerMegabyte = 1024L * 1024L;

    /// <summary>
    /// Builds the base Gmail search query for a category.
    /// </summary>
    public static string BuildBaseQuery(GmailCategoryType category, long largeAttachmentMinBytes = 10L * BytesPerMegabyte)
    {
        return category switch
        {
            GmailCategoryType.Promotions => "category:promotions",
            GmailCategoryType.Social => "category:social",
            GmailCategoryType.Updates => "category:updates -is:starred",
            GmailCategoryType.Forums => "category:forums",
            GmailCategoryType.Spam => "in:spam",
            GmailCategoryType.LargeAttachments => $"has:attachment larger:{Math.Max(1L, largeAttachmentMinBytes / BytesPerMegabyte)}M -in:sent -in:drafts -is:starred",
            _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unsupported Gmail category."),
        };
    }

    /// <summary>
    /// Builds a Gmail query for <paramref name="category"/> with an optional age filter in days.
    /// Exact multiples of 365 days use <c>older_than:{years}y</c>; exact multiples of 30 days use <c>older_than:{months}m</c>;
    /// other positive values use <c>older_than:{days}d</c>.
    /// </summary>
    public static string BuildQuery(
        GmailCategoryType category,
        int olderThanDays = 0,
        long largeAttachmentMinBytes = 10L * BytesPerMegabyte)
    {
        string baseQuery = BuildBaseQuery(category, largeAttachmentMinBytes);
        string? ageFilter = BuildOlderThanFilter(olderThanDays);
        return string.IsNullOrEmpty(ageFilter) ? baseQuery : $"{baseQuery} {ageFilter}";
    }

    /// <summary>
    /// Builds a Gmail query for <paramref name="category"/> with explicit month or year age filters.
    /// </summary>
    public static string BuildQuery(
        GmailCategoryType category,
        int? olderThanMonths,
        int? olderThanYears,
        long largeAttachmentMinBytes = 10L * BytesPerMegabyte)
    {
        string baseQuery = BuildBaseQuery(category, largeAttachmentMinBytes);

        if (olderThanYears is > 0)
        {
            return $"{baseQuery} older_than:{olderThanYears.Value}y";
        }

        if (olderThanMonths is > 0)
        {
            return $"{baseQuery} older_than:{olderThanMonths.Value}m";
        }

        return baseQuery;
    }

    /// <summary>
    /// Formats a Gmail <c>older_than:</c> token from a number of days, or <c>null</c> when <paramref name="olderThanDays"/> &lt;= 0.
    /// </summary>
    public static string? BuildOlderThanFilter(int olderThanDays)
    {
        if (olderThanDays <= 0)
        {
            return null;
        }

        if (olderThanDays >= 365 && olderThanDays % 365 == 0)
        {
            return $"older_than:{olderThanDays / 365}y";
        }

        if (olderThanDays >= 30 && olderThanDays % 30 == 0)
        {
            return $"older_than:{olderThanDays / 30}m";
        }

        return $"older_than:{olderThanDays}d";
    }
}
