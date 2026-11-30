using System.Globalization;

namespace CleanMyWindows.Core.Utilities;

public static class ByteSize
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };

    /// <summary>Formats bytes with 1024 steps, e.g. 1536 to "1.5 KB".</summary>
    public static string Format(long bytes, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (bytes == long.MinValue) return "-8 EB";
        if (bytes < 0) return "-" + Format(-bytes, culture);
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? string.Create(culture, $"{bytes} B")
            : string.Create(culture, $"{value:0.#} {Units[unit]}");
    }
}
