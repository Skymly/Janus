using System.Text;

namespace Janus.Runtime;

public static class ProviderCredentialStore
{
    public static bool CanSaveLocally => PilotKeyStore.CanSaveLocally;

    private static string Root =>
        Path.Combine(PilotKeyStore.RootDirectory, "custom");

    public static bool TrySave(string credentialId, string baseUrl, string apiKey, out string? error) =>
        TrySave(Root, credentialId, baseUrl, apiKey, out error);

    public static string? Read(string credentialId, string? baseUrl) =>
        Read(Root, credentialId, baseUrl);

    public static bool TrySaveUsage(string credentialId, string url, string apiKey, out string? error) =>
        TrySaveUsage(Root, credentialId, url, apiKey, out error);

    public static string? ReadUsage(string credentialId, string url) =>
        ReadUsage(Root, credentialId, url);

    public static bool TryForget(string credentialId, out string? error) =>
        TryForget(Root, credentialId, out error);

    internal static bool TrySave(string root, string credentialId, string baseUrl, string apiKey, out string? error)
    {
        if (!TryPath(root, credentialId, out var path)
            || !ProviderModelDiscovery.TryGetEndpoint(baseUrl, out var endpoint))
        {
            error = "无法为此 API 地址保存本机密钥。";
            return false;
        }

        return PilotKeyStore.TrySaveProtected(path, Entropy(credentialId, endpoint!), apiKey, out error);
    }

    internal static string? Read(string root, string credentialId, string? baseUrl) =>
        TryPath(root, credentialId, out var path)
        && ProviderModelDiscovery.TryGetEndpoint(baseUrl, out var endpoint)
            ? PilotKeyStore.ReadProtected(path, Entropy(credentialId, endpoint!))
            : null;

    internal static bool TrySaveUsage(string root, string credentialId, string url, string apiKey, out string? error)
    {
        if (!TryPath(root, credentialId, out var path)
            || !ProviderUsageQuery.TryGetEndpoint(new ProviderUsageOptions(ProviderUsageKind.Custom, url), out var endpoint))
        {
            error = "无法为此用量地址保存本机密钥。";
            return false;
        }

        return PilotKeyStore.TrySaveProtected(path, UsageEntropy(credentialId, endpoint), apiKey, out error);
    }

    internal static string? ReadUsage(string root, string credentialId, string url) =>
        TryPath(root, credentialId, out var path)
        && ProviderUsageQuery.TryGetEndpoint(new ProviderUsageOptions(ProviderUsageKind.Custom, url), out var endpoint)
            ? PilotKeyStore.ReadProtected(path, UsageEntropy(credentialId, endpoint))
            : null;

    internal static bool TryForget(string root, string credentialId, out string? error)
    {
        if (TryPath(root, credentialId, out var path))
        {
            return PilotKeyStore.TryForgetProtected(path, out error);
        }

        error = "无法移除此提供商的本机密钥。";
        return false;
    }

    private static bool TryPath(string root, string credentialId, out string path)
    {
        path = "";
        if (!Guid.TryParseExact(credentialId, "N", out var id)
            || !string.Equals(credentialId, id.ToString("N"), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        path = Path.Combine(root, id.ToString("N") + ".bin");
        return true;
    }

    private static byte[] Entropy(string credentialId, Uri endpoint) =>
        Encoding.UTF8.GetBytes("Janus.CustomProviderKey/v1/" + credentialId.ToLowerInvariant() + "/" + endpoint.AbsoluteUri);

    private static byte[] UsageEntropy(string credentialId, Uri endpoint) =>
        Encoding.UTF8.GetBytes("Janus.ProviderUsageKey/v1/" + credentialId.ToLowerInvariant() + "/" + endpoint.AbsoluteUri);
}
