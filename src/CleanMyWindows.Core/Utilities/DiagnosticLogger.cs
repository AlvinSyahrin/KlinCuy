using System.Globalization;
using System.Text;

namespace CleanMyWindows.Core.Utilities;

/// <summary>
/// Thread-safe daily rolling file logger writing to <c>%LocalAppData%\CleanMyWindows\Logs\cmw-YYYY-MM-DD.log</c>
/// with automatic 7-day log retention.
/// </summary>
public static class DiagnosticLogger
{
    private const int RetentionDays = 7;
    private const string FilePrefix = "cmw-";
    private const string FileExtension = ".log";
    private const string DateFormat = "yyyy-MM-dd";

    private static readonly object Sync = new();
    private static string _logsDirectory = AppPaths.Default.Logs;
    private static DateTime _lastCleanupDate = DateTime.MinValue;

    public static string LogsDirectory
    {
        get
        {
            lock (Sync)
            {
                return _logsDirectory;
            }
        }
    }

    public static void LogInfo(string message) =>
        WriteEntry("INFO", message, DateTimeOffset.Now);

    public static void LogWarning(string message) =>
        WriteEntry("WARN", message, DateTimeOffset.Now);

    public static void LogError(string context, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        string safeContext = string.IsNullOrWhiteSpace(context) ? "Unhandled error" : context.Trim();
        string formatted = $"{safeContext}: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}";
        WriteEntry("ERROR", formatted, DateTimeOffset.Now);
    }

    internal static void SetLogsDirectory(string? directory)
    {
        lock (Sync)
        {
            _logsDirectory = string.IsNullOrWhiteSpace(directory)
                ? AppPaths.Default.Logs
                : Path.GetFullPath(directory);
            _lastCleanupDate = DateTime.MinValue;
        }
    }

    internal static string GetLogFilePath(string logsDirectory, DateTimeOffset timestamp) =>
        Path.Combine(logsDirectory, $"{FilePrefix}{timestamp.ToString(DateFormat, CultureInfo.InvariantCulture)}{FileExtension}");

    internal static void WriteEntry(string level, string message, DateTimeOffset timestamp)
    {
        lock (Sync)
        {
            WriteEntryInternal(_logsDirectory, level, message, timestamp);
        }
    }

    internal static void WriteEntryToDirectory(string logsDirectory, string level, string message, DateTimeOffset timestamp)
    {
        lock (Sync)
        {
            WriteEntryInternal(logsDirectory, level, message, timestamp);
        }
    }

    internal static void CleanupOldLogs(string logsDirectory, DateTime nowDate, int retentionDays = RetentionDays)
    {
        if (!Directory.Exists(logsDirectory)) return;

        DateTime cutoffDate = nowDate.Date.AddDays(-(retentionDays - 1));
        foreach (string filePath in Directory.EnumerateFiles(logsDirectory, $"{FilePrefix}*{FileExtension}", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileNameWithoutExtension(filePath);
            if (!fileName.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)) continue;

            string datePart = fileName[FilePrefix.Length..];
            if (!DateTime.TryParseExact(datePart, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime fileDate))
            {
                continue;
            }

            if (fileDate.Date < cutoffDate)
            {
                try
                {
                    File.Delete(filePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Ignore locked or inaccessible old log files
                }
            }
        }
    }

    private static void WriteEntryInternal(string logsDirectory, string level, string message, DateTimeOffset timestamp)
    {
        try
        {
            Directory.CreateDirectory(logsDirectory);

            if (_lastCleanupDate != timestamp.Date)
            {
                CleanupOldLogs(logsDirectory, timestamp.Date, RetentionDays);
                _lastCleanupDate = timestamp.Date;
            }

            string logPath = GetLogFilePath(logsDirectory, timestamp);
            string line = $"[{timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
            File.AppendAllText(logPath, line, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Logging must never crash callers
        }
    }
}
