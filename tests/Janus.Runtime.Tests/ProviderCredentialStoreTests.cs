using System.Text;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ProviderCredentialStoreTests
{
    private const string ProviderId = "custom-gateway";
    private const string ModelId = "test/model";
    private const string BaseUrl = "https://api.openai.com/v1";
    private const string OtherBaseUrl = "https://other.example.test/v1";
    private const string CredentialId = "f8eae5294c634204b50c48177d72c488";
    private const string CustomKey = "sk-custom-test-credential";

    [Fact]
    public void ProtectedCredentialIsScopedToSlotAndEndpoint()
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-custom-credentials-" + Guid.NewGuid().ToString("N"));
        var customRoot = Path.Combine(root, "custom");
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(ProviderCredentialStore.CanSaveLocally);
            Assert.False(ProviderCredentialStore.TrySave(customRoot, CredentialId, BaseUrl, CustomKey, out _));
            Assert.False(Directory.Exists(root));
            return;
        }

        try
        {
            const string pilotKey = "sk-pilot-test-credential";
            Assert.True(PilotKeyStore.TrySave(root, "openai", pilotKey, out var pilotError), pilotError);
            Assert.True(ProviderCredentialStore.TrySave(customRoot, CredentialId, BaseUrl, CustomKey, out var error), error);
            var customPath = Path.Combine(customRoot, CredentialId + ".bin");
            var cipher = File.ReadAllBytes(customPath);
            Assert.True(cipher.AsSpan().IndexOf(Encoding.UTF8.GetBytes(CustomKey)) < 0);
            Assert.False(ProviderCredentialStore.TrySave(customRoot, $" {CredentialId} ", BaseUrl, "sk-padded-slot", out _));
            Assert.Equal(CustomKey, ProviderCredentialStore.Read(customRoot, CredentialId.ToUpperInvariant(), BaseUrl + "/"));
            Assert.Null(ProviderCredentialStore.Read(customRoot, CredentialId, OtherBaseUrl));
            Assert.Null(ProviderCredentialStore.Read(customRoot, CredentialId, "https://api.openai.com/v2"));

            var otherSlot = Guid.NewGuid().ToString("N");
            var otherPath = Path.Combine(customRoot, otherSlot + ".bin");
            File.Copy(customPath, otherPath);
            Assert.Null(ProviderCredentialStore.Read(customRoot, otherSlot, BaseUrl));
            File.Copy(Path.Combine(root, "openai.bin"), otherPath, overwrite: true);
            Assert.Null(ProviderCredentialStore.Read(customRoot, otherSlot, BaseUrl));

            Assert.False(ProviderCredentialStore.TryForget(customRoot, "../openai", out _));
            Assert.True(ProviderCredentialStore.TryForget(customRoot, CredentialId, out var forgetError), forgetError);
            Assert.Null(ProviderCredentialStore.Read(customRoot, CredentialId, BaseUrl));
            Assert.Equal(pilotKey, PilotKeyStore.Read(root, "openai"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void UsageCredentialIsScopedToItsPurposeAndExactPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("janus-usage-credentials-");
        var url = "https://usage.example.test/v1/balance";
        var inferenceId = Guid.NewGuid().ToString("N");
        try
        {
            Assert.True(ProviderCredentialStore.TrySaveUsage(root.FullName, CredentialId, url, CustomKey, out var usageError), usageError);
            Assert.True(ProviderCredentialStore.TrySave(root.FullName, inferenceId, url, CustomKey, out var inferenceError), inferenceError);

            Assert.Equal(CustomKey, ProviderCredentialStore.ReadUsage(root.FullName, CredentialId, url));
            Assert.Null(ProviderCredentialStore.ReadUsage(root.FullName, CredentialId, url + "/"));
            Assert.Null(ProviderCredentialStore.Read(root.FullName, CredentialId, url));
            Assert.Null(ProviderCredentialStore.ReadUsage(root.FullName, inferenceId, url));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void RuntimeResolvesSavedKeyForTheEffectiveEndpoint()
    {
        var endpoints = new List<string?>();
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?>
        {
            ["JANUS_BASE_URL"] = OtherBaseUrl,
            ["JANUS_PROVIDER"] = ProviderId,
            ["JANUS_API_KEY"] = "sk-unrelated-test-credential"
        }, CreateCatalog()) with
        {
            SavedProviderKey = (id, endpoint) =>
            {
                Assert.Equal(CredentialId, id);
                endpoints.Add(endpoint);
                return endpoint == BaseUrl ? CustomKey : null;
            }
        };

        Assert.False(ChatClientFactory.TryResolveDefault(resolution, out var defaultSettings, out var defaultError));
        Assert.Null(defaultSettings);
        Assert.Contains("credentials", defaultError);
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, $"{ProviderId}/{ModelId}", out var selected, out var error), error);
        Assert.Equal(CustomKey, selected!.ApiKey);
        Assert.Equal(BaseUrl, selected.BaseUrl);
        Assert.Equal(ModelId, selected.Model);
        Assert.Equal(new[] { OtherBaseUrl, BaseUrl }, endpoints);
    }

    [Theory]
    [InlineData(CustomKey, "sk-legacy", CustomKey)]
    [InlineData(null, "sk-legacy", "sk-legacy")]
    [InlineData(null, null, "sk-env")]
    public void CredentialResolutionKeepsLegacyFallbacks(string? savedKey, string? catalogKey, string expected)
    {
        var resolution = ProviderResolution.Isolated(new Dictionary<string, string?> { ["CUSTOM_API_KEY"] = "sk-env" }, CreateCatalog(catalogKey)) with
        {
            SavedProviderKey = (_, _) => savedKey
        };

        var selected = ChatClientFactory.Resolve(resolution);

        Assert.Equal(expected, selected!.ApiKey);
    }

    private static ProviderCatalog CreateCatalog(string? catalogKey = null)
    {
        var provider = new ProviderDefinition(
            ProviderId, null, BaseUrl, catalogKey, ["CUSTOM_API_KEY"], ModelId,
            new Dictionary<string, ProviderModel> { [ModelId] = new(ModelId, null) })
        {
            LocalCredentialId = CredentialId
        };
        return new ProviderCatalog(null, ProviderId, new Dictionary<string, ProviderDefinition> { [ProviderId] = provider });
    }
}
