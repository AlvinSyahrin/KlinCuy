using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using CleanMyWindows.Core.Contracts;
using CleanMyWindows.Core.Utilities;

namespace CleanMyWindows.Core.Tests;

public sealed class AppUpdateServiceTests : IDisposable
{
    private readonly string _sandbox;

    public AppUpdateServiceTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "cmw-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_sandbox);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_sandbox))
            {
                Directory.Delete(_sandbox, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("v1.0.1", "v1.0.2", -1)]
    [InlineData("1.0.1", "v1.1.0", -1)]
    [InlineData("1.2.0", "1.10.0", -1)]
    [InlineData("1.0.1-beta.1", "1.0.1", -1)]
    [InlineData("1.0.1", "1.0.1", 0)]
    [InlineData("v1.0.1", "1.0.1", 0)]
    [InlineData("1.0.1", "1.0.1.0", 0)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.2", "1.0.1", 1)]
    [InlineData("v2.0.0", "1.9.9", 1)]
    [InlineData("1.0.1", "1.0.1-rc.1", 1)]
    [InlineData("", "1.0.1", 0)]
    [InlineData("not-a-version", "1.0.1", 0)]
    public void CompareVersions_ReturnsExpectedOrdering(string current, string latest, int expectedSign)
    {
        int actual = AppUpdateService.CompareVersions(current, latest);

        Assert.Equal(expectedSign, Math.Sign(actual));
    }

    [Fact]
    public async Task VerifySha256Async_ValidHashLine_ReturnsTrue()
    {
        string filePath = Path.Combine(_sandbox, "KlinCuy-win-x64.zip");
        byte[] payload = Encoding.UTF8.GetBytes("klincuy-portable-release-payload");
        await File.WriteAllBytesAsync(filePath, payload);

        string hexLower = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string shaFileLine = $"{hexLower}  KlinCuy-win-x64.zip";

        Assert.True(await AppUpdateService.VerifySha256Async(filePath, shaFileLine));
        Assert.True(await AppUpdateService.VerifySha256Async(filePath, hexLower.ToUpperInvariant()));
        Assert.True(await AppUpdateService.VerifySha256Async(filePath, $"SHA256 (KlinCuy-win-x64.zip) = {hexLower}\r\n"));
    }

    [Fact]
    public async Task VerifySha256Async_MismatchedHash_ReturnsFalse()
    {
        string filePath = Path.Combine(_sandbox, "tampered.zip");
        await File.WriteAllBytesAsync(filePath, Encoding.UTF8.GetBytes("actual-content"));

        string wrongHash = new string('a', 64);
        string shaFileLine = $"{wrongHash}  KlinCuy-win-x64.zip";

        Assert.False(await AppUpdateService.VerifySha256Async(filePath, shaFileLine));
    }

    [Fact]
    public async Task VerifySha256Async_InvalidLineOrMissingFile_ReturnsFalse()
    {
        string existingFile = Path.Combine(_sandbox, "sample.zip");
        await File.WriteAllBytesAsync(existingFile, new byte[] { 1, 2, 3 });

        Assert.False(await AppUpdateService.VerifySha256Async(existingFile, "not-a-sha256-hash"));
        Assert.False(await AppUpdateService.VerifySha256Async(existingFile, string.Empty));
        Assert.False(await AppUpdateService.VerifySha256Async(
            Path.Combine(_sandbox, "missing.zip"),
            new string('0', 64)));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_ParsesLatestReleaseAndPrefersWinX64Zip()
    {
        const string json = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/AlvinSyahrin/KlinCuy/releases/tag/v1.2.0",
              "body": "Bug fixes and performance improvements.",
              "assets": [
                {
                  "name": "other-package.zip",
                  "browser_download_url": "https://github.com/AlvinSyahrin/KlinCuy/releases/download/v1.2.0/other-package.zip"
                },
                {
                  "name": "KlinCuy-win-x64.zip",
                  "browser_download_url": "https://github.com/AlvinSyahrin/KlinCuy/releases/download/v1.2.0/KlinCuy-win-x64.zip"
                },
                {
                  "name": "KlinCuy-win-x64.zip.sha256",
                  "browser_download_url": "https://github.com/AlvinSyahrin/KlinCuy/releases/download/v1.2.0/KlinCuy-win-x64.zip.sha256"
                }
              ]
            }
            """;

        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        using var client = new HttpClient(handler);
        var service = new AppUpdateService(client, currentVersion: "1.0.1");

        AppUpdateInfo info = await service.CheckForUpdatesAsync();

        Assert.Null(info.ErrorMessage);
        Assert.Equal("1.0.1", info.CurrentVersion);
        Assert.Equal("1.2.0", info.LatestVersion);
        Assert.True(info.IsUpdateAvailable);
        Assert.Equal("Bug fixes and performance improvements.", info.ReleaseNotes);
        Assert.Equal("https://github.com/AlvinSyahrin/KlinCuy/releases/download/v1.2.0/KlinCuy-win-x64.zip", info.ZipDownloadUrl);
        Assert.Equal("https://github.com/AlvinSyahrin/KlinCuy/releases/download/v1.2.0/KlinCuy-win-x64.zip.sha256", info.Sha256DownloadUrl);
        Assert.Equal("https://github.com/AlvinSyahrin/KlinCuy/releases/tag/v1.2.0", info.HtmlUrl);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenAlreadyUpToDate_ReportsNoUpdateAvailable()
    {
        const string json = """
            {
              "tag_name": "v1.0.1",
              "html_url": "https://github.com/AlvinSyahrin/KlinCuy/releases/tag/v1.0.1",
              "body": "Current release",
              "assets": []
            }
            """;

        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        using var client = new HttpClient(handler);
        var service = new AppUpdateService(client, currentVersion: "1.0.1");

        AppUpdateInfo info = await service.CheckForUpdatesAsync();

        Assert.Null(info.ErrorMessage);
        Assert.False(info.IsUpdateAvailable);
        Assert.Equal("1.0.1", info.LatestVersion);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_WhenGitHubReturnsError_ReturnsErrorMessageWithoutThrowing()
    {
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            ReasonPhrase = "Not Found"
        });
        using var client = new HttpClient(handler);
        var service = new AppUpdateService(client, currentVersion: "1.0.1");

        AppUpdateInfo info = await service.CheckForUpdatesAsync();

        Assert.False(info.IsUpdateAvailable);
        Assert.Contains("404", info.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildApplyUpdateScript_EscapesQuotesAndTargetsKlinCuyExe()
    {
        string script = AppUpdateService.BuildApplyUpdateScript(
            targetPid: 4242,
            extractDir: @"C:\Users\O'Connor\AppData\Local\Temp\KlinCuyUpdate\extracted",
            installDir: @"C:\Apps\Klin'Cuy",
            tempRootDir: @"C:\Users\O'Connor\AppData\Local\Temp\KlinCuyUpdate");

        Assert.Contains("$targetPid = 4242", script, StringComparison.Ordinal);
        Assert.Contains("O''Connor", script, StringComparison.Ordinal);
        Assert.Contains("Klin''Cuy", script, StringComparison.Ordinal);
        Assert.Contains("KlinCuy.exe", script, StringComparison.Ordinal);
        Assert.Contains("Remove-Item -Path $tempRoot -Recurse -Force", script, StringComparison.Ordinal);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
