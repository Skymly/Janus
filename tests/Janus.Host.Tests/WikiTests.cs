using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class WikiTests
{
    [Fact]
    public async Task WorkspaceCannotShadowOfficialHelpAndConcurrentReadsShareOneAllowance()
    {
        var root = Directory.CreateTempSubdirectory("wiki-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "gateway.authentication"), "workspace-only");
            var reader = new WikiReader(WikiCatalog.Current);
            var reads = await Task.WhenAll(Enumerable.Range(0, 8)
                .Select(_ => Task.Run(() => reader.ReadWiki("gateway.authentication", "只读定位"))));
            Assert.Single(reads, text => text.Contains("ahp-token"));
            Assert.DoesNotContain("workspace-only", reader.ReadWiki("gateway.authentication"));
            Assert.DoesNotContain("ahp-token", reader.ReadWiki("gateway.authentication", "只读定位"));
            Assert.Contains("Unknown", reader.ReadWiki("../private"));
            for (int i = 0; i < 100; i++) reader.SearchWiki("Gateway", 99);
            Assert.Contains("truncated", reader.SearchWiki("Gateway"));
            Assert.InRange(WikiCatalog.Current.Search("Gateway", 100).Count, 1, 10);
            var broken = WikiCatalog.Load(new MemoryStream("{\"Index\":["u8.ToArray()));
            Assert.Empty(broken.Search("Gateway"));
            Assert.Null(broken.Read("gateway.authentication"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void EmbeddedEditionMatchesProductAndResolvesKnownErrorsAndSymptoms()
    {
        var catalog = WikiCatalog.Current;
        Assert.Equal(JanusBuildInfo.Current.Version, catalog.Manifest.ProductVersion);
        Assert.InRange(catalog.Count, 24, 32);
        foreach (var code in new[] { "AHP_TOKEN_REJECTED", "AHP_ACTION_QUEUE_OVERFLOW", "AHP_INSTANCE_MISMATCH", "AHP_OUTCOME_UNKNOWN" })
        {
            var match = catalog.Search(code).First();
            Assert.Equal(GatewayErrors.Describe(code).WikiId, match.Id);
            Assert.Contains(code, catalog.Read(match.Id)!.Text);
        }
        Assert.Equal("gateway.authentication", catalog.Search("令牌被拒绝").First().Id);
        Assert.Equal("gateway.reconnect", catalog.Search("connection lost").First().Id);
        Assert.Null(catalog.Read("../providers.json"));
        Assert.Null(catalog.Read("https://example.invalid"));
        Assert.Null(GatewayErrors.Describe("unknown").WikiId);
    }
}
