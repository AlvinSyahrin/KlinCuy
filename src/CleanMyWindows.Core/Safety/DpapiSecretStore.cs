using System.Security.Cryptography;
using System.Text;
using CleanMyWindows.Core.Utilities;

namespace CleanMyWindows.Core.Safety;

/// <summary>Well-known secret names.</summary>
public static class SecretNames
{
    /// <summary>The Google OAuth Desktop client JSON the user downloaded from Cloud Console.</summary>
    public const string GmailClientSecret = "gmail-client-secret";

    /// <summary>Prefix for Google OAuth token entries (refresh tokens) written by the Gmail module's IDataStore.</summary>
    public const string GmailTokenPrefix = "gmail-token-";

    public const string VirusTotalApiKey = "virustotal-api-key";
}

public interface ISecretStore
{
    Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default);

    /// <summary>Returns null when the secret does not exist or cannot be decrypted (e.g. another Windows user).</summary>
    Task<string?> LoadAsync(string name, CancellationToken cancellationToken = default);

    bool Exists(string name);

    void Delete(string name);

    /// <summary>Names of stored secrets starting with <paramref name="prefix"/>.</summary>
    IReadOnlyList<string> List(string prefix = "");
}

/// <summary>
/// Stores secrets in <c>%LocalAppData%\CleanMyWindows\Secrets\</c>, encrypted with Windows DPAPI
/// (<see cref="DataProtectionScope.CurrentUser"/>). Only the same Windows user on the same machine can decrypt.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private const string Extension = ".bin";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CleanMyWindows.SecretStore.v1");

    public DpapiSecretStore()
        : this(AppPaths.Default)
    {
    }

    public DpapiSecretStore(AppPaths paths)
    {
        Directory = paths.Secrets;
    }

    public string Directory { get; }

    public async Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        System.IO.Directory.CreateDirectory(Directory);
        byte[] plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            byte[] cipher = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            string target = FilePath(name);
            string temp = target + ".tmp";
            await File.WriteAllBytesAsync(temp, cipher, cancellationToken).ConfigureAwait(false);
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public async Task<string?> LoadAsync(string name, CancellationToken cancellationToken = default)
    {
        string path = FilePath(name);
        if (!File.Exists(path)) return null;
        try
        {
            byte[] cipher = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            byte[] plain = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public bool Exists(string name) => File.Exists(FilePath(name));

    public void Delete(string name)
    {
        string path = FilePath(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public IReadOnlyList<string> List(string prefix = "")
    {
        if (!System.IO.Directory.Exists(Directory)) return Array.Empty<string>();
        return System.IO.Directory.EnumerateFiles(Directory, "*" + Extension)
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private string FilePath(string name) => Path.Combine(Directory, Sanitize(name) + Extension);

    internal static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Secret name is required.", nameof(name));
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        }
        return sb.ToString();
    }
}
