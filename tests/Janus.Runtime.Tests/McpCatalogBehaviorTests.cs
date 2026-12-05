using System.Text.Json;

namespace Janus.Runtime.Tests;

public class McpCatalogBehaviorTests
{
    [Fact]
    public async Task AliasesAreStableAndDoNotStealNaturalSuffixes()
    {
        var env = new CatalogClient("env", ["a_b", "a b", "a_b__2"]);
        var other = new CatalogClient("a", ["b"]);
        var first = await McpCatalog.BindAsync([env, other], CancellationToken.None);
        env.Tools.Reverse();
        var second = await McpCatalog.BindAsync([other, env], CancellationToken.None);
        var aliases = first.ToDictionary(binding => (binding.Server, binding.Name), binding => binding.FunctionName);

        Assert.Equal("mcp_a_b", aliases[("env", "a_b")]);
        Assert.Equal("mcp_a_b__2", aliases[("env", "a_b__2")]);
        Assert.Equal("mcp_a_b__3", aliases[("a", "b")]);
        Assert.Equal("mcp_a_b__4", aliases[("env", "a b")]);
        Assert.Equal(aliases.OrderBy(pair => pair.Key), second.ToDictionary(binding => (binding.Server, binding.Name), binding => binding.FunctionName).OrderBy(pair => pair.Key));
    }

    [Fact]
    public async Task ShadowedServersAreNotDiscoveredOrUsedEvenWhenWinnerFails()
    {
        var shadowed = new CatalogClient("same", ["shadow"]);
        var winner = new CatalogClient("same", ["shape", "shape"]) { Failure = new InvalidOperationException("sensitive failure") };
        var healthy = new CatalogClient("env", ["ping"]);
        var warnings = new List<string>();
        var bindings = await McpCatalog.BindAsync([shadowed, healthy, winner], CancellationToken.None, warnings.Add);
        Assert.Single(bindings);
        Assert.Equal("ping", bindings[0].Name);
        Assert.Equal(0, shadowed.Lists);
        Assert.Single(warnings);
        Assert.DoesNotContain("sensitive failure", warnings[0]);

        winner.Failure = null;
        warnings.Clear();
        bindings = await McpCatalog.BindAsync([shadowed, healthy, winner], CancellationToken.None, warnings.Add);
        Assert.Equal(2, bindings.Count);
        Assert.Single(warnings);
        Assert.Contains("duplicate", warnings[0]);
        var payload = JsonSerializer.SerializeToElement(new { count = 3 });
        Assert.Equal("winner:shape", await McpCatalog.CallAsync([shadowed, winner], "same", "shape", payload, CancellationToken.None));
        Assert.Equal(0, shadowed.Calls);
        Assert.Equal(1, winner.Calls);
        Assert.Equal("""{"count":3}""", winner.Arguments);
    }

    [Fact]
    public async Task DiscoveryCancellationPropagatesButUnrelatedCancellationIsIsolated()
    {
        var interrupted = new CatalogClient("broken", []) { Failure = new OperationCanceledException() };
        var good = new CatalogClient("env", ["ping"]);
        var warnings = new List<string>();
        var bindings = await McpCatalog.BindAsync([interrupted, good], CancellationToken.None, warnings.Add);
        Assert.Equal("ping", Assert.Single(bindings).Name);
        Assert.Single(warnings);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => McpCatalog.BindAsync([good], cancellation.Token));
    }

    [Fact]
    public async Task NamesAreAsciiSafeAndCappedEvenWhenSuffixesAreNeeded()
    {
        var client = new CatalogClient("env", [new string('x', 70) + "a", new string('x', 70) + "b", "bad / 名"]);
        var bindings = await McpCatalog.BindAsync([client], CancellationToken.None);
        Assert.Equal(3, bindings.Select(binding => binding.FunctionName).Distinct(StringComparer.Ordinal).Count());
        Assert.All(bindings, binding =>
        {
            Assert.True(binding.FunctionName.Length <= 64);
            Assert.All(binding.FunctionName, ch => Assert.True(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'));
        });
    }

    private sealed class CatalogClient(string server, IEnumerable<string> names) : IMcpClient
    {
        public List<string> Tools { get; } = names.ToList();
        public string ServerName => server;
        public Exception? Failure { get; set; }
        public int Lists { get; private set; }
        public int Calls { get; private set; }
        public string? Arguments { get; private set; }
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
        {
            Lists++;
            if (Failure is not null) throw Failure;
            return Task.FromResult<IReadOnlyList<McpTool>>(Tools.Select(name => new McpTool(name, name)).ToArray());
        }
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            Calls++;
            Arguments = arguments.GetRawText();
            return Task.FromResult("winner:" + name);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
