using Microsoft.Windows.ApplicationModel.Resources;

namespace CleanMyWindows.App.Services;

/// <summary>
/// Resolves localized strings from packaged/unpackaged .resw resources with safe fallback.
/// </summary>
public static class LocalizationService
{
    private static readonly Lazy<ResourceManager?> Manager = new(() =>
    {
        try
        {
            return new ResourceManager();
        }
        catch
        {
            return null;
        }
    });

    private static readonly Dictionary<string, (string En, string Id)> Fallback = new(StringComparer.Ordinal)
    {
        ["AppTitle"] = ("KlinCuy", "KlinCuy"),
        ["DryRunToggleLabel"] = ("Dry-Run mode", "Mode Dry-Run (Simulasi)"),
        ["DryRunBannerMessage"] = ("Dry-Run is on. KlinCuy only previews actions and will not delete or change anything.", "Mode Dry-Run aktif. KlinCuy hanya meninjau perubahan tanpa menghapus atau mengubah file apa pun."),
        ["RelaunchAdminLabel"] = ("Relaunch as Admin", "Buka ulang sebagai Admin"),
        ["RiskSafe"] = ("Safe", "Aman"),
        ["RiskCaution"] = ("Caution", "Hati-hati"),
        ["RiskCritical"] = ("Critical", "Kritis"),
        ["ActionCancel"] = ("Cancel", "Batal"),
        ["ActionRetry"] = ("Retry", "Coba lagi"),
        ["ActionScanNow"] = ("Scan PC now", "Pindai PC sekarang"),
        ["ActionSimulateClean"] = ("Preview cleanup", "Tinjau pembersihan"),
        ["ActionClean"] = ("Clean selected items", "Bersihkan yang dipilih"),
    };

    public static string CurrentLanguage { get; set; } = "en-US";

    public static string GetString(string key)
    {
        try
        {
            var mgr = Manager.Value;
            if (mgr is not null)
            {
                var ctx = mgr.CreateResourceContext();
                ctx.QualifierValues["Language"] = CurrentLanguage;
                var candidate = mgr.MainResourceMap.TryGetValue($"Resources/{key}", ctx);
                var value = candidate?.ValueAsString;
                if (!string.IsNullOrEmpty(value)) return value;
            }
        }
        catch
        {
            // Fall through to in-memory fallback when running outside PRI context.
        }

        if (Fallback.TryGetValue(key, out var pair))
        {
            return CurrentLanguage.StartsWith("id", StringComparison.OrdinalIgnoreCase) ? pair.Id : pair.En;
        }

        return key;
    }
}
