using System.Text;
using System.Text.Json;
using CleanMyWindows.Core.Safety;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Util.Store;

namespace CleanMyWindows.Gmail;

/// <summary>
/// Handles OAuth 2.0 loopback authentication for Gmail using user-supplied client secrets
/// and DPAPI-backed token storage via <see cref="ISecretStore"/>.
/// </summary>
public sealed class GmailAuthHelper
{
    private static readonly string[] Scopes = [GmailService.Scope.GmailModify];

    private readonly ISecretStore _secretStore;
    private readonly SecretStoreDataStore _dataStore;

    public GmailAuthHelper(ISecretStore secretStore)
    {
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _dataStore = new SecretStoreDataStore(secretStore);
    }

    public bool HasClientSecret => _secretStore.Exists(SecretNames.GmailClientSecret);

    public bool HasStoredToken => _secretStore.List(SecretNames.GmailTokenPrefix).Count > 0;

    /// <summary>
    /// Validates a downloaded Google OAuth Desktop client_secret JSON file and saves it to <see cref="ISecretStore"/>.
    /// </summary>
    public async Task<bool> ImportClientSecretAsync(string jsonFilePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jsonFilePath) || !File.Exists(jsonFilePath))
        {
            return false;
        }

        string json = await File.ReadAllTextAsync(jsonFilePath, cancellationToken).ConfigureAwait(false);
        if (!TryParseClientSecrets(json, out _))
        {
            return false;
        }

        await _secretStore.SaveAsync(SecretNames.GmailClientSecret, json, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Removes the stored OAuth client secret and all cached tokens.
    /// </summary>
    public async Task RemoveClientSecretAsync(CancellationToken cancellationToken = default)
    {
        await _dataStore.ClearAsync().ConfigureAwait(false);
        _secretStore.Delete(SecretNames.GmailClientSecret);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Authorizes the user via <see cref="GoogleWebAuthorizationBroker"/> and <see cref="LocalServerCodeReceiver"/>.
    /// </summary>
    public async Task<UserCredential?> AuthorizeAsync(CancellationToken cancellationToken = default)
    {
        string? json = await _secretStore.LoadAsync(SecretNames.GmailClientSecret, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json) || !TryParseClientSecrets(json, out ClientSecrets? secrets) || secrets is null)
        {
            return null;
        }

        return await GoogleWebAuthorizationBroker.AuthorizeAsync(
            secrets,
            Scopes,
            "user",
            cancellationToken,
            _dataStore,
            new LocalServerCodeReceiver()).ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes the active credential if present and clears all stored tokens.
    /// </summary>
    public async Task SignOutAsync(UserCredential? credential, CancellationToken cancellationToken = default)
    {
        if (credential is not null)
        {
            try
            {
                await credential.RevokeTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort revocation; local token is always cleared below.
            }
        }

        await _dataStore.ClearAsync().ConfigureAwait(false);
    }

    private static bool TryParseClientSecrets(string json, out ClientSecrets? secrets)
    {
        secrets = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            GoogleClientSecrets parsed = GoogleClientSecrets.FromStream(stream);
            if (parsed.Secrets is null ||
                string.IsNullOrWhiteSpace(parsed.Secrets.ClientId) ||
                string.IsNullOrWhiteSpace(parsed.Secrets.ClientSecret))
            {
                return false;
            }

            secrets = parsed.Secrets;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Google <see cref="IDataStore"/> implementation backed by <see cref="ISecretStore"/>.
    /// </summary>
    internal sealed class SecretStoreDataStore : IDataStore
    {
        private readonly ISecretStore _secretStore;

        public SecretStoreDataStore(ISecretStore secretStore)
        {
            _secretStore = secretStore;
        }

        public async Task StoreAsync<T>(string key, T value)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Key is required.", nameof(key));
            }

            string json = JsonSerializer.Serialize(value);
            await _secretStore.SaveAsync(PrefixedKey(key), json).ConfigureAwait(false);
        }

        public Task DeleteAsync<T>(string key)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                _secretStore.Delete(PrefixedKey(key));
            }

            return Task.CompletedTask;
        }

        public async Task<T> GetAsync<T>(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return default!;
            }

            string? json = await _secretStore.LoadAsync(PrefixedKey(key)).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return default!;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(json)!;
            }
            catch (JsonException)
            {
                _secretStore.Delete(PrefixedKey(key));
                return default!;
            }
        }

        public Task ClearAsync()
        {
            foreach (string name in _secretStore.List(SecretNames.GmailTokenPrefix))
            {
                _secretStore.Delete(name);
            }

            return Task.CompletedTask;
        }

        private static string PrefixedKey(string key) => SecretNames.GmailTokenPrefix + key;
    }
}
