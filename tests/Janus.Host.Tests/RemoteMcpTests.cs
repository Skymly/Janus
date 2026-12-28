using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;

namespace Janus.Host.Tests;

[Collection("MCP environment")]
public class RemoteMcpTests
{
    [Theory]
    [InlineData("http", false)]
    [InlineData("http", true)]
    [InlineData("sse", false)]
    public async Task TrustedRemoteToolsUseHostLeasesAcrossSessions(string transport, bool streamResponses)
    {
        await using var server = await RemoteMcpFixture.StartAsync(streamResponses);
        await using var files = new McpTestFiles();
        const string key = "JANUS_TEST_MCP_REMOTE_AUTH";
        const string secret = "fixture-remote-bearer";
        var previous = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, "Bearer " + secret);
        try
        {
            var endpoint = server.Url(transport == "sse" ? "/sse" : "/mcp");
            files.Define("desk", new { transport, url = endpoint, credentials = new { Authorization = new { env = key } } });
            var engine = new ProbeEngine(async (request, token) =>
            {
                if (request.UserText == "unavailable") { Assert.Empty(request.Extra); return; }

                var client = Assert.Single(request.Extra);
                var tools = await client.ListToolsAsync(token);
                Assert.Equal(new[] { "echo", "other" }, tools.Select(tool => tool.Name));
                Assert.Equal("array", tools[0].InputSchema.GetProperty("properties").GetProperty("payload")
                    .GetProperty("properties").GetProperty("items").GetProperty("type").GetString());
                var arguments = JsonSerializer.Deserialize<JsonElement>("""{"payload":{"items":[1,2]},"exact":null}""");
                Assert.Equal("echo [redacted]", await client.CallAsync("echo", arguments, token));
                var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CallAsync("echo",
                    JsonSerializer.SerializeToElement(new { fail = true }), token));
                Assert.Equal("echo [redacted]", failed.Message);
            });

            await using (var host = new JanusHost(files.Data, engine))
            {
                var thread = host.CreateSession("Remote", files.Workspace);
                var definition = files.Find(host, thread, "desk");
                Assert.Equal(transport, definition.Transport);
                Assert.Equal(McpAvailability.TrustRequired, definition.Reason);
                Assert.True(host.TryDescribeMcpDefinition(thread, definition.DefinitionId, definition.ConfigHash, out var preview, out var error), error);
                Assert.Contains(endpoint.AbsoluteUri, preview);
                Assert.DoesNotContain(secret, preview);
                await RunAsync(host, thread, "unavailable");
                files.Trust(host, thread, "desk");
                Assert.True(host.SetSessionWorkMode(thread, "ask", out error), error);
                await RunAsync(host, thread, "unavailable");
                Assert.True(host.SetSessionWorkMode(thread, WorkModes.Plan.Id, out error), error);
                await RunAsync(host, thread, "unavailable");
                Assert.Empty(server.Requests);
                Assert.True(host.SetSessionWorkMode(thread, WorkModes.Code.Id, out error), error);

                await RunAsync(host, thread, "use");
                var second = host.CreateSession("Reuse", files.Workspace, "cowork");
                await RunAsync(host, second, "use");
                Assert.Equal(McpConnectionState.Connected, files.Find(host, second, "desk").Connection);
            }

            Assert.Single(server.Requests, item => item.Rpc == "initialize");
            Assert.Equal(JanusProduct.Version, server.ClientVersion);
            Assert.All(server.Requests, item => Assert.Equal("Bearer " + secret, item.Authorization));
            var calls = server.Requests.Where(item => item.Rpc == "tools/call").ToArray();
            Assert.Equal(4, calls.Length);
            Assert.Null(calls[0].Arguments!["exact"]);
            Assert.True(calls[0].Arguments!.AsObject().ContainsKey("exact"));
            Assert.Equal(2, calls[0].Arguments!["payload"]!["items"]![1]!.GetValue<int>());
            if (transport == "http")
            {
                Assert.All(calls, item => { Assert.Equal("mcp-1", item.Session); Assert.Equal("2025-11-25", item.Version); });
                Assert.Equal("mcp-1", Assert.Single(server.Requests, item => item.Method == "DELETE").Session);
            }
            else Assert.Single(server.Requests, item => item.Rpc == "connect");
        }
        finally { Environment.SetEnvironmentVariable(key, previous); }
    }

    [Fact]
    public async Task ExpiredHttpSessionReopensWithoutReplayingAToolCall()
    {
        await using var server = await RemoteMcpFixture.StartAsync();
        await using var files = new McpTestFiles();
        files.Define("desk", new { transport = "http", url = server.Url() });
        var engine = new ProbeEngine(async (request, token) =>
        {
            var client = Assert.Single(request.Extra);
            await client.ListToolsAsync(token);
            server.ExpireNextCall();
            await Assert.ThrowsAsync<IOException>(() => client.CallAsync("echo", "first", token));
            Assert.Equal("ok", await client.CallAsync("echo", "second", token));
        });

        await using var host = new JanusHost(files.Data, engine);
        var thread = host.CreateSession("Expires", files.Workspace);
        files.Trust(host, thread, "desk");
        await RunAsync(host, thread, "call");
        var calls = server.Requests.Where(item => item.Rpc == "tools/call").ToArray();
        Assert.Equal(new[] { "first", "second" }, calls.Select(item => item.Arguments!["text"]!.GetValue<string>()));
        Assert.Equal(new[] { "mcp-1", "mcp-2" }, calls.Select(item => item.Session));
        Assert.Equal(new[] { "", "" }, server.Requests.Where(item => item.Rpc == "initialize").Select(item => item.Session));
    }

    [Fact]
    public async Task RevokingTrustClosesAnInFlightHttpRequestAndInvalidatesItsLease()
    {
        await using var server = await RemoteMcpFixture.StartAsync();
        await using var files = new McpTestFiles();
        files.Define("desk", new { transport = "http", url = server.Url() });
        var engine = new ProbeEngine(async (request, token) =>
        {
            var oldLease = Assert.Single(request.Extra);
            await oldLease.ListToolsAsync(token);
            var failed = await Record.ExceptionAsync(() => oldLease.CallAsync("echo", JsonSerializer.SerializeToElement(new { hold = true }), token));
            Assert.True(failed is OperationCanceledException or IOException, failed?.ToString());
            await Assert.ThrowsAsync<InvalidOperationException>(() => oldLease.CallAsync("echo", "after revoke", token));
        });

        await using var host = new JanusHost(files.Data, engine);
        var thread = host.CreateSession("Trust", files.Workspace);
        var definition = files.Trust(host, thread, "desk");
        Assert.True(host.TryStartTurn(thread, "call", out var error), error);
        await HostTurns.WaitFor(() => server.Requests.Any(item => item.Rpc == "tools/call"));
        Assert.True(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        await server.HeldCallCanceled.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        var status = host.FindSession(thread)!.Turns.Single().Status;
        Assert.True(status.IsCompleted, status.ToString());
        Assert.Single(server.Requests, item => item.Rpc == "tools/call");
        Assert.Single(server.Requests, item => item.Method == "DELETE");
    }

    [Fact]
    public async Task RemoteDefinitionsKeepTrustBoundToUrlAndDeclineOriginChanges()
    {
        await using var other = await RemoteMcpFixture.StartAsync();
        await using var server = await RemoteMcpFixture.StartAsync(otherOrigin: other.Url());
        await using var files = new McpTestFiles();
        const string key = "JANUS_TEST_MCP_ORIGIN_AUTH";
        var previous = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, "fixture-origin-secret");
        try
        {
            var credentials = new { Authorization = new { env = key } };
            files.Define("sse", new { transport = "sse", url = server.Url("/sse"), credentials });
            files.Define("redirect", new { transport = "http", url = server.Url("/redirect"), credentials });
            files.Define("invalid-userinfo", new { transport = "http", url = "https://user:password@example.com/mcp" });
            files.Define("invalid-header", new { transport = "http", url = server.Url(), credentials = new { Host = new { env = key } } });
            files.Define("invalid-mode", new { transport = "http", url = server.Url(), modes = new[] { "plan" } });
            var engine = new ProbeEngine(async (request, token) =>
            {
                var warnings = new List<string>();
                Assert.Equal(2, request.Extra.Count);
                var tools = await McpCatalog.BindAsync(request.Extra, token, warnings.Add);
                Assert.Empty(tools);
                Assert.Equal(new[] { "MCP discovery failed: redirect", "MCP discovery failed: sse" }, warnings);
            });
            await using var host = new JanusHost(files.Data, engine);
            var thread = host.CreateSession("Origins", files.Workspace);
            Assert.True(host.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
            Assert.Equal(3, discovery.Diagnostics.Length);
            var reviewed = files.Trust(host, thread, "sse");
            files.Trust(host, thread, "redirect");
            await RunAsync(host, thread, "try");
            Assert.Contains(server.Requests, item => item.Rpc == "connect");
            Assert.Contains(server.Requests, item => item.Rpc == "redirect");
            Assert.Empty(other.Requests);

            files.Define("sse", new { transport = "sse", url = other.Url("/sse"), credentials });
            var changed = files.Find(host, thread, "sse");
            Assert.Equal(reviewed.DefinitionId, changed.DefinitionId);
            Assert.NotEqual(reviewed.ConfigHash, changed.ConfigHash);
            Assert.Equal(McpAvailability.TrustRequired, changed.Reason);
            Assert.False(host.SetMcpDefinitionTrust(thread, reviewed.DefinitionId, reviewed.ConfigHash, true, out _));
        }
        finally { Environment.SetEnvironmentVariable(key, previous); }
    }

    private static async Task RunAsync(JanusHost host, string thread, string prompt)
    {
        Assert.True(host.TryStartTurn(thread, prompt, out var error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        var turn = host.FindSession(thread)!.Turns.Last();
        Assert.True(turn.Status.IsCompleted, turn.Status.ToString());
    }

    private sealed class ProbeEngine(Func<TurnRequest, CancellationToken, Task> probe) : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            await probe(request, cancellationToken);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }
}

internal sealed class McpTestFiles : IAsyncDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-remote-mcp-");
    internal string Data => Path.Combine(_root.FullName, "data");
    internal string Workspace => Path.Combine(_root.FullName, "workspace");

    internal void Define(string name, object definition)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Workspace, ".janus", "mcp"));
        File.WriteAllText(Path.Combine(folder.FullName, name + ".json"), JsonSerializer.Serialize(definition));
    }

    internal McpDefinitionInfo Find(JanusHost host, string thread, string name)
    {
        Assert.True(host.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
        return Assert.Single(discovery.Definitions, item => item.Name == name);
    }

    internal McpDefinitionInfo Trust(JanusHost host, string thread, string name)
    {
        var definition = Find(host, thread, name);
        Assert.True(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, true, out var error), error);
        return definition;
    }

    public ValueTask DisposeAsync() => new(McpTestDirectory.DeleteAsync(_root.FullName));
}
