using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CleanMyWindows.Core.Contracts;

namespace CleanMyWindows.Core.Utilities;

/// <summary>
/// Checks GitHub Releases for newer KlinCuy versions, verifies SHA-256 integrity,
/// extracts the portable package, and spawns a detached PowerShell updater script.
/// </summary>
public sealed partial class AppUpdateService : IAppUpdateService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/AlvinSyahrin/KlinCuy/releases/latest";
    public const string FallbackReleasesUrl = "https://github.com/AlvinSyahrin/KlinCuy/releases/latest";
    private const string PreferredZipAssetName = "KlinCuy-win-x64.zip";

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    private readonly HttpClient _httpClient;
    private readonly string _currentVersion;

    public AppUpdateService()
        : this(SharedHttpClient, ResolveEntryVersion())
    {
    }

    internal AppUpdateService(HttpClient httpClient, string? currentVersion = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? ResolveEntryVersion()
            : currentVersion.Trim();
    }

    public string CurrentVersion => _currentVersion;

    public async Task<AppUpdateInfo> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ApiTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                timeoutCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string statusMessage = $"GitHub returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
                DiagnosticLogger.LogWarning($"Update check failed: {statusMessage}");
                return CreateErrorInfo(_currentVersion, statusMessage);
            }

            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseReleaseJson(json, _currentVersion);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return CreateErrorInfo(_currentVersion, "Update check was canceled.");
        }
        catch (OperationCanceledException)
        {
            DiagnosticLogger.LogWarning("Update check timed out after 15 seconds.");
            return CreateErrorInfo(_currentVersion, "Update check timed out. Check your internet connection and try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException)
        {
            DiagnosticLogger.LogError("Update check failed", ex);
            return CreateErrorInfo(_currentVersion, $"Could not check for updates: {ex.Message}");
        }
    }

    public async Task<(bool Success, string Message)> DownloadAndLaunchUpdaterAsync(
        AppUpdateInfo update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (!IsHttpsUrl(update.ZipDownloadUrl))
        {
            return (false, "No valid HTTPS download URL is available for this release.");
        }

        string updateDir = Path.Combine(Path.GetTempPath(), "KlinCuyUpdate");
        string zipPath = Path.Combine(updateDir, PreferredZipAssetName);
        string extractDir = Path.Combine(updateDir, "extracted");
        string scriptPath = Path.Combine(updateDir, "apply-update.ps1");

        try
        {
            Directory.CreateDirectory(updateDir);
            DeleteFileIfExists(zipPath);
            DeleteDirectoryIfExists(extractDir);
            progress?.Report(0);

            using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            downloadCts.CancelAfter(DownloadTimeout);

            await DownloadFileAsync(update.ZipDownloadUrl!, zipPath, progress, downloadCts.Token).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(update.Sha256DownloadUrl))
            {
                if (!IsHttpsUrl(update.Sha256DownloadUrl))
                {
                    DeleteFileIfExists(zipPath);
                    return (false, "Invalid SHA-256 checksum URL. Update aborted.");
                }

                using var shaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                shaCts.CancelAfter(ApiTimeout);

                string expectedHashLine = await _httpClient.GetStringAsync(update.Sha256DownloadUrl, shaCts.Token).ConfigureAwait(false);
                bool verified = await VerifySha256Async(zipPath, expectedHashLine, ct).ConfigureAwait(false);
                if (!verified)
                {
                    DeleteFileIfExists(zipPath);
                    DiagnosticLogger.LogWarning("Update aborted because SHA-256 verification failed.");
                    return (false, "SHA-256 checksum mismatch. The downloaded package failed verification and was deleted.");
                }
            }

            progress?.Report(94);

            Directory.CreateDirectory(extractDir);
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            if (!Directory.EnumerateFileSystemEntries(extractDir).Any())
            {
                return (false, "The downloaded update archive was empty.");
            }

            progress?.Report(97);

            string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string scriptContent = BuildApplyUpdateScript(
                Environment.ProcessId,
                extractDir,
                installDir,
                updateDir);

            await File.WriteAllTextAsync(
                scriptPath,
                scriptContent,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                ct).ConfigureAwait(false);

            LaunchUpdaterScript(scriptPath, updateDir);
            progress?.Report(100);

            return (true, "Update verified and ready. Restarting KlinCuy to finish installing...");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            DeleteFileIfExists(zipPath);
            return (false, "Update download was canceled.");
        }
        catch (OperationCanceledException)
        {
            DeleteFileIfExists(zipPath);
            DiagnosticLogger.LogWarning("Update download timed out after 5 minutes.");
            return (false, "Update download timed out. Please try again on a faster connection.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DeleteFileIfExists(zipPath);
            DiagnosticLogger.LogError("DownloadAndLaunchUpdaterAsync failed", ex);
            return (false, $"Update failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Compares two version strings (with optional leading 'v' and pre-release tags).
    /// Returns negative if <paramref name="current"/> is older than <paramref name="latest"/>,
    /// zero if equal or unparseable, and positive if <paramref name="current"/> is newer.
    /// </summary>
    public static int CompareVersions(string? current, string? latest)
    {
        var (currentVer, currentPre) = ParseVersionParts(current);
        var (latestVer, latestPre) = ParseVersionParts(latest);

        if (currentVer is null || latestVer is null)
        {
            return 0;
        }

        int coreComparison = currentVer.CompareTo(latestVer);
        if (coreComparison != 0)
        {
            return coreComparison < 0 ? -1 : 1;
        }

        bool currentHasPre = !string.IsNullOrEmpty(currentPre);
        bool latestHasPre = !string.IsNullOrEmpty(latestPre);

        if (!currentHasPre && !latestHasPre)
        {
            return 0;
        }

        if (currentHasPre && !latestHasPre)
        {
            return -1;
        }

        if (!currentHasPre && latestHasPre)
        {
            return 1;
        }

        int preComparison = string.Compare(currentPre, latestPre, StringComparison.OrdinalIgnoreCase);
        return preComparison == 0 ? 0 : (preComparison < 0 ? -1 : 1);
    }

    /// <summary>
    /// Extracts a 64-hex SHA-256 digest from <paramref name="expectedHashLine"/> and verifies
    /// it against the file at <paramref name="filePath"/> using <see cref="SHA256.HashDataAsync"/>.
    /// </summary>
    public static async Task<bool> VerifySha256Async(
        string filePath,
        string expectedHashLine,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            string.IsNullOrWhiteSpace(expectedHashLine) ||
            !File.Exists(filePath))
        {
            return false;
        }

        Match match = Sha256HexRegex().Match(expectedHashLine);
        if (!match.Success)
        {
            return false;
        }

        byte[] expectedBytes = Convert.FromHexString(match.Value);
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        byte[] actualBytes = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    internal static AppUpdateInfo ParseReleaseJson(string json, string currentVersion)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
            ? tagEl.GetString() ?? string.Empty
            : string.Empty;

        string latestVersion = NormalizeVersionDisplay(rawTag);
        if (string.IsNullOrWhiteSpace(latestVersion))
        {
            return CreateErrorInfo(currentVersion, "Latest release did not specify a valid version tag.");
        }

        string releaseNotes = root.TryGetProperty("body", out JsonElement bodyEl) && bodyEl.ValueKind == JsonValueKind.String
            ? bodyEl.GetString() ?? string.Empty
            : string.Empty;

        string? htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) && htmlEl.ValueKind == JsonValueKind.String
            ? htmlEl.GetString()
            : null;
        if (!IsHttpsUrl(htmlUrl))
        {
            htmlUrl = FallbackReleasesUrl;
        }

        string? zipName = null;
        string? zipUrl = null;
        string? shaUrl = null;
        string? preferredShaUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            var zipCandidates = new List<(string Name, string Url)>();
            var shaCandidates = new List<(string Name, string Url)>();

            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString()
                    : null;
                string? url = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
                    ? urlEl.GetString()
                    : null;

                if (string.IsNullOrWhiteSpace(name) || !IsHttpsUrl(url))
                {
                    continue;
                }

                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    zipCandidates.Add((name, url!));
                }
                else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                {
                    shaCandidates.Add((name, url!));
                }
            }

            if (zipCandidates.Count > 0)
            {
                var preferredZip = zipCandidates.FirstOrDefault(
                    c => string.Equals(c.Name, PreferredZipAssetName, StringComparison.OrdinalIgnoreCase));
                (zipName, zipUrl) = preferredZip != default ? preferredZip : zipCandidates[0];
            }

            if (shaCandidates.Count > 0)
            {
                if (!string.IsNullOrEmpty(zipName))
                {
                    string expectedShaName = zipName + ".sha256";
                    preferredShaUrl = shaCandidates.FirstOrDefault(
                        c => string.Equals(c.Name, expectedShaName, StringComparison.OrdinalIgnoreCase)).Url;
                }

                preferredShaUrl ??= shaCandidates.FirstOrDefault(
                    c => string.Equals(c.Name, PreferredZipAssetName + ".sha256", StringComparison.OrdinalIgnoreCase)).Url;

                shaUrl = preferredShaUrl ?? shaCandidates[0].Url;
            }
        }

        bool isUpdateAvailable = CompareVersions(currentVersion, latestVersion) < 0;

        return new AppUpdateInfo
        {
            CurrentVersion = NormalizeVersionDisplay(currentVersion),
            LatestVersion = latestVersion,
            IsUpdateAvailable = isUpdateAvailable,
            ReleaseNotes = releaseNotes,
            ZipDownloadUrl = zipUrl,
            Sha256DownloadUrl = shaUrl,
            HtmlUrl = htmlUrl,
            ErrorMessage = null
        };
    }

    internal static string BuildApplyUpdateScript(
        int targetPid,
        string extractDir,
        string installDir,
        string tempRootDir)
    {
        string escapedSource = EscapePowerShellSingleQuoted(extractDir);
        string escapedDest = EscapePowerShellSingleQuoted(installDir);
        string escapedTemp = EscapePowerShellSingleQuoted(tempRootDir);

        return $$"""
            $ErrorActionPreference = 'Stop'
            $targetPid = {{targetPid}}
            $sourceDir = '{{escapedSource}}'
            $destDir = '{{escapedDest}}'
            $tempRoot = '{{escapedTemp}}'
            $exePath = Join-Path $destDir 'KlinCuy.exe'

            try {
                $proc = Get-Process -Id $targetPid -ErrorAction SilentlyContinue
                if ($null -ne $proc) {
                    $null = $proc.WaitForExit(30000)
                    if (-not $proc.HasExited) {
                        Stop-Process -Id $targetPid -Force -ErrorAction SilentlyContinue
                        Start-Sleep -Milliseconds 500
                    }
                }
            } catch {
                Start-Sleep -Seconds 2
            }

            Start-Sleep -Milliseconds 400

            if (-not (Test-Path (Join-Path $sourceDir 'KlinCuy.exe'))) {
                $subDirs = @(Get-ChildItem -Path $sourceDir -Directory -ErrorAction SilentlyContinue)
                if ($subDirs.Count -eq 1 -and (Test-Path (Join-Path $subDirs[0].FullName 'KlinCuy.exe'))) {
                    $sourceDir = $subDirs[0].FullName
                }
            }

            $maxAttempts = 5
            for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
                try {
                    Copy-Item -Path (Join-Path $sourceDir '*') -Destination $destDir -Recurse -Force
                    break
                } catch {
                    if ($attempt -eq $maxAttempts) {
                        throw
                    }
                    Start-Sleep -Milliseconds 800
                }
            }

            if (Test-Path $exePath) {
                Start-Process -FilePath $exePath -WorkingDirectory $destDir
            }

            Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
            """;
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        using var response = await _httpClient.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fileStream = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        byte[] buffer = new byte[81920];
        long totalRead = 0;
        double lastReported = -1;

        while (true)
        {
            int read = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;

            if (progress is not null && totalBytes is > 0)
            {
                double pct = Math.Min(90.0, (totalRead * 90.0) / totalBytes.Value);
                if (pct - lastReported >= 1.0 || totalRead == totalBytes.Value)
                {
                    lastReported = pct;
                    progress.Report(pct);
                }
            }
        }

        await fileStream.FlushAsync(ct).ConfigureAwait(false);
        progress?.Report(90.0);
    }

    private static void LaunchUpdaterScript(string scriptPath, string workingDirectory)
    {
        string sysPs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        string powershellExe = File.Exists(sysPs) ? sysPs : "powershell.exe";

        var psi = new ProcessStartInfo(powershellExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = workingDirectory
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);

        using Process? process = Process.Start(psi);
        if (process is null)
        {
            throw new IOException("Failed to start powershell.exe to apply the update.");
        }
    }

    private static HttpClient CreateSharedHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = DownloadTimeout
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KlinCuy-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string ResolveEntryVersion()
    {
        Version? version = Assembly.GetEntryAssembly()?.GetName().Version;
        if (version is null || (version.Major == 0 && version.Minor == 0 && version.Build <= 0 && version.Revision <= 0))
        {
            return "1.0.1";
        }

        return version.Revision > 0 ? version.ToString(4) : version.ToString(3);
    }

    private static AppUpdateInfo CreateErrorInfo(string currentVersion, string errorMessage) =>
        new()
        {
            CurrentVersion = NormalizeVersionDisplay(currentVersion),
            LatestVersion = string.Empty,
            IsUpdateAvailable = false,
            HtmlUrl = FallbackReleasesUrl,
            ErrorMessage = errorMessage
        };

    private static string NormalizeVersionDisplay(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].Trim();
        }

        return trimmed;
    }

    private static (Version? Core, string? PreRelease) ParseVersionParts(string? raw)
    {
        string normalized = NormalizeVersionDisplay(raw);
        if (string.IsNullOrEmpty(normalized))
        {
            return (null, null);
        }

        int plusIdx = normalized.IndexOf('+');
        if (plusIdx >= 0)
        {
            normalized = normalized[..plusIdx];
        }

        string corePart = normalized;
        string? preRelease = null;
        int dashIdx = normalized.IndexOf('-');
        if (dashIdx >= 0)
        {
            corePart = normalized[..dashIdx];
            preRelease = normalized[(dashIdx + 1)..];
        }

        if (!corePart.Contains('.', StringComparison.Ordinal))
        {
            corePart += ".0";
        }

        if (!Version.TryParse(corePart, out Version? parsed))
        {
            return (null, null);
        }

        var normalizedVersion = new Version(
            parsed.Major,
            parsed.Minor,
            parsed.Build >= 0 ? parsed.Build : 0,
            parsed.Revision >= 0 ? parsed.Revision : 0);

        return (normalizedVersion, preRelease);
    }

    private static bool IsHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static string EscapePowerShellSingleQuoted(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static void DeleteFileIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"(?<![0-9a-fA-F])[0-9a-fA-F]{64}(?![0-9a-fA-F])", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexRegex();
}
