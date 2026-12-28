using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using Janus.Protocols.Acp;
using Janus.Runtime;
using Janus.Tests.Shared;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ApprovalDecision = Janus.Runtime.ApprovalDecision;

namespace Janus.Host.Tests;

[Collection("MCP environment")]
public class ExternalAcpMcpTests
{
    [Fact]
    public async Task ConfiguredExternalProcessCallsALocalStdioToolThroughTheHost()
    {
        await using var files = new McpTestFiles();
        var powershell = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
            : "pwsh";
        string[] Args(string fixture) => ["-NoProfile", "-NonInteractive", "-File", Path.Combine(AppContext.BaseDirectory, fixture)];
        var pidFile = Path.Combine(files.Workspace, "mcp.pid");
        string[] localArgs = [.. Args("McpSchemaFixture.ps1"), "-PidFile", pidFile];
        files.Define("local", new { command = powershell, args = localArgs });
        var environment = new Dictionary<string, string>
        {
            ["JANUS_ACP_CLIENT_COMMAND"] = powershell,
            ["JANUS_ACP_CLIENT_ARGS"] = JsonSerializer.Serialize(Args("ExternalAcpFixture.ps1")),
            ["JANUS_TEST_ACP_HOST_ONLY"] = "fixture-host-only-value"
        };
        var previous = environment.Keys.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        Process? local = null;
        try
        {
            foreach (var (name, value) in environment) Environment.SetEnvironmentVariable(name, value);
            await RunTurnAsync();
            Assert.True(local!.HasExited, "The stdio MCP fixture survived Host disposal.");
        }
        finally
        {
            local?.Dispose();
            foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value);
        }

        async Task RunTurnAsync()
        {
            await using var host = new JanusHost(files.Data, HostEngines.Create(fake: false));
            var thread = host.CreateSession("External process", files.Workspace, "external");
            files.Trust(host, thread, "local");
            Assert.True(host.TryStartTurn(thread, "ping", out var error), error);
            await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "McpTool") || !host.IsTurnActive(thread));
            var diagnostic = Path.Combine(files.Workspace, "acp-fixture-error.txt");
            Assert.True(HostTurns.HasKind(host, thread, "McpTool"),
                File.Exists(diagnostic) ? File.ReadAllText(diagnostic) : host.FindSession(thread)!.Turns.Last().Error?.Value);
            local = McpHangCommand.Observe(await McpHangCommand.WaitForPidAsync(pidFile));
            Assert.False(local.HasExited);
            Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "McpTool"), ApprovalDecision.Accept));
            await HostTurns.WaitFor(() => !host.IsTurnActive(thread));

            var turn = host.FindSession(thread)!.Turns.Single();
            Assert.True(turn.Status.IsCompleted, turn.Status.ToString());
            var call = Assert.Single(turn.Items.OfType<Item.ToolCall>());
            Assert.Equal("local", call.server);
            Assert.Equal("ping", call.name);
            Assert.Equal("{}", call.output);
            var message = Assert.Single(turn.Items.OfType<Item.AgentMessage>()).text;
            Assert.StartsWith("ACP fixture pid ", message);
            Assert.False(McpHangCommand.IsAlive(int.Parse(message["ACP fixture pid ".Length..])));
        }
    }

    [Theory]
    [InlineData("http")]
    [InlineData("sse")]
    public async Task ForwardsTrustedToolsThroughTheNegotiatedTransportAndHostApproval(string transport)
    {
        await using var upstream = await RemoteMcpFixture.StartAsync();
        await using var files = new McpTestFiles();
        const string key = "JANUS_TEST_EXTERNAL_MCP_AUTH";
        const string secret = "fixture-upstream-only-key";
        var previous = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, "Bearer " + secret);
        try
        {
            files.Define("desk", new { transport = "http", url = upstream.Url(), modes = new[] { "external" },
                credentials = new { Authorization = new { env = key } } });
            files.Define("untrusted", new { transport = "http", url = upstream.Url() });
            files.Define("disabled", new { transport = "http", url = upstream.Url(), enabled = false });
            files.Define("coding-only", new { transport = "http", url = upstream.Url(), modes = new[] { "coding" } });
            await using var agent = new Agent(transport);
            await using var host = new JanusHost(files.Data, new ExternalAcpTurnEngine(agent.ConnectAsync));
            var thread = host.CreateSession("External", files.Workspace, "external");
            files.Trust(host, thread, "desk");
            files.Trust(host, thread, "disabled");
            files.Trust(host, thread, "coding-only");
            Assert.Empty(upstream.Requests);

            Assert.True(host.TryStartTurn(thread, "use the tool", out var error), error);
            var server = Assert.Single(await agent.Servers.Task.WaitAsync(TimeSpan.FromSeconds(8)));
            Assert.Equal(transport, server!["type"]!.GetValue<string>());
            Assert.DoesNotContain(secret, server.ToJsonString());
            Assert.DoesNotContain(upstream.Url().AbsoluteUri, server.ToJsonString());
            Assert.Equal("127.0.0.1", new Uri(server["url"]!.GetValue<string>()).Host);
            var tools = await agent.Tools.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal(new[] { "mcp_desk_echo", "mcp_desk_other" }, tools.Select(tool => tool.Name));
            Assert.True(tools[0].JsonSchema.GetProperty("properties").TryGetProperty("payload", out _));

            await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "McpTool"));
            Assert.DoesNotContain(upstream.Requests, item => item.Rpc == "tools/call");
            using (var http = new HttpClient())
            {
                var uri = server["url"]!.GetValue<string>();
                using var anonymous = await http.GetAsync(uri);
                Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("Authorization", server["headers"]![0]!["value"]!.GetValue<string>());
                request.Headers.TryAddWithoutValidation("Origin", "https://example.test");
                using var rejected = await http.SendAsync(request);
                Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
            }

            Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "McpTool"), ApprovalDecision.Accept));
            var result = await agent.Result.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.False(result!.IsError);
            Assert.Equal("echo [redacted]", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            Assert.Equal("[redacted]", result.StructuredContent!.Value.GetProperty("credential").GetString());
            Assert.Equal(7, result.StructuredContent.Value.GetProperty("input").GetProperty("payload").GetProperty("items")[0].GetInt32());
            Assert.True(result.StructuredContent.Value.GetProperty("input").TryGetProperty("optional", out var optional));
            Assert.Equal(JsonValueKind.Null, optional.ValueKind);
            await HostTurns.WaitFor(() => !host.IsTurnActive(thread));

            var turn = host.FindSession(thread)!.Turns.Single();
            Assert.True(turn.Status.IsCompleted, turn.Status.ToString());
            var call = Assert.Single(turn.Items.OfType<Item.ToolCall>());
            Assert.Equal("desk", call.server);
            Assert.Equal("echo", call.name);
            Assert.True(call.status.IsCompleted);
            Assert.Equal("relay [redacted]", Assert.Single(turn.Items.OfType<Item.AgentMessage>()).text);
            Assert.Equal("Bearer " + secret, Assert.Single(upstream.Requests, item => item.Rpc == "tools/call").Authorization);
            var rollout = File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl"));
            Assert.DoesNotContain(secret, rollout);
            Assert.DoesNotContain(server["headers"]![0]!["value"]!.GetValue<string>()["Bearer ".Length..], rollout);
            await AssertListenerClosedAsync(server);
        }
        finally { Environment.SetEnvironmentVariable(key, previous); }
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("revoke")]
    [InlineData("stop")]
    public async Task DoesNotCallTheUpstreamAfterDeclineRevocationOrInterruption(string outcome)
    {
        await using var upstream = await RemoteMcpFixture.StartAsync();
        await using var files = new McpTestFiles();
        files.Define("desk", new { transport = "http", url = upstream.Url() });
        await using var agent = new Agent("http");
        await using var host = new JanusHost(files.Data, new ExternalAcpTurnEngine(agent.ConnectAsync));
        var thread = host.CreateSession("External", files.Workspace, "external");
        var definition = files.Trust(host, thread, "desk");
        Assert.True(host.TryStartTurn(thread, "call", out var error), error);
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "McpTool"));
        var support = Assert.Single(await agent.Servers.Task);

        if (outcome == "stop")
        {
            Assert.True(host.StopTurn(thread, out error), error);
        }
        else
        {
            if (outcome == "revoke")
                Assert.True(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, false, out error), error);
            Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "McpTool"),
                outcome == "decline" ? ApprovalDecision.Decline : ApprovalDecision.Accept));
            var result = await agent.Result.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.True(result!.IsError);
            Assert.Contains(outcome == "revoke" ? "revoked" : "declined", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            if (outcome == "revoke") Assert.Empty(await agent.RemainingTools.Task.WaitAsync(TimeSpan.FromSeconds(8)));
        }

        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.DoesNotContain(upstream.Requests, item => item.Rpc == "tools/call");
        var turn = host.FindSession(thread)!.Turns.Single();
        if (outcome == "stop") Assert.True(turn.Status.IsAborted, turn.Status.ToString());
        else Assert.Single(turn.Items.OfType<Item.ToolCall>(), item => outcome == "revoke" ? item.status.IsFailed : item.status.IsDeclined);
        await AssertListenerClosedAsync(support!);
    }

    [Fact]
    public async Task SendsAnEmptyMcpListWhenTheAgentHasNoCompatibleTransport()
    {
        await using var upstream = await RemoteMcpFixture.StartAsync();
        await using var files = new McpTestFiles();
        files.Define("desk", new { transport = "http", url = upstream.Url() });
        await using var agent = new Agent(transport: null);
        await using var host = new JanusHost(files.Data, new ExternalAcpTurnEngine(agent.ConnectAsync));
        var thread = host.CreateSession("External", files.Workspace, "external");
        files.Trust(host, thread, "desk");
        Assert.True(host.TryStartTurn(thread, "go", out var error), error);
        Assert.Empty(await agent.Servers.Task.WaitAsync(TimeSpan.FromSeconds(8)));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.True(host.FindSession(thread)!.Turns.Single().Status.IsCompleted);
        Assert.Empty(upstream.Requests);
    }

    private static async Task AssertListenerClosedAsync(JsonNode server)
    {
        var endpoint = new Uri(server["url"]!.GetValue<string>());
        using var socket = new TcpClient(AddressFamily.InterNetwork);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<SocketException>(() => socket.ConnectAsync(IPAddress.Loopback, endpoint.Port, timeout.Token).AsTask());
    }

    private sealed class Agent(string? transport) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Task? _worker;
        internal TaskCompletionSource<JsonArray> Servers { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<IList<McpClientTool>> Tools { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<IList<McpClientTool>> RemainingTools { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<CallToolResult?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<AcpClient> ConnectAsync(CancellationToken token)
        {
            var requests = new Pipe();
            var responses = new Pipe();
            _worker = ServeAsync(requests.Reader.AsStream(), responses.Writer.AsStream(), token);
            return Task.FromResult(new AcpClient(responses.Reader.AsStream(), requests.Writer.AsStream()));
        }

        private async Task ServeAsync(Stream requests, Stream responses, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
            using var reader = new StreamReader(requests);
            using var writer = new StreamWriter(responses, new UTF8Encoding(false)) { AutoFlush = true };
            async Task<JsonRpcNdjson.Envelope> ReadAsync() => JsonRpcNdjson.Read((await reader.ReadLineAsync(stop.Token))!);
            Task WriteAsync(JsonObject message) => writer.WriteLineAsync(message.ToJsonString().AsMemory(), stop.Token);
            try
            {
                var init = await ReadAsync();
                Assert.Equal("initialize", init.Method);
                var caps = new JsonObject { ["http"] = transport == "http", ["sse"] = transport is not null };
                await WriteAsync(JsonRpcNdjson.Success(init.Id, new JsonObject
                {
                    ["protocolVersion"] = 1,
                    ["agentCapabilities"] = new JsonObject { ["mcpCapabilities"] = caps }
                }));

                var setup = await ReadAsync();
                Assert.Equal("session/new", setup.Method);
                var servers = setup.Params!["mcpServers"]!.AsArray();
                Servers.TrySetResult(servers);
                if (servers.Count == 0)
                {
                    await WriteAsync(JsonRpcNdjson.Success(setup.Id, new JsonObject { ["sessionId"] = "test" }));
                    var barePrompt = await ReadAsync();
                    await WriteAsync(JsonRpcNdjson.Success(barePrompt.Id, new JsonObject { ["stopReason"] = "end_turn" }));
                    return;
                }

                var server = Assert.Single(servers)!;
                var header = Assert.Single(server["headers"]!.AsArray())!;
                var name = header["name"]!.GetValue<string>();
                Assert.Equal("Authorization", name, ignoreCase: true);
                var authorization = header["value"]!.GetValue<string>();
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                await using var clientTransport = new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = new Uri(server["url"]!.GetValue<string>()),
                    TransportMode = transport == "sse" ? HttpTransportMode.Sse : HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = new Dictionary<string, string> { [name] = authorization }
                }, http);
                await using var mcp = await McpClient.CreateAsync(clientTransport, cancellationToken: stop.Token);
                Assert.Equal(JanusProduct.Version, mcp.ServerInfo?.Version);
                Tools.TrySetResult(await mcp.ListToolsAsync(cancellationToken: stop.Token));
                var early = await mcp.CallToolAsync("mcp_desk_echo", cancellationToken: stop.Token);
                Assert.True(early.IsError);
                await WriteAsync(JsonRpcNdjson.Success(setup.Id, new JsonObject { ["sessionId"] = "test" }));

                var prompt = await ReadAsync();
                Assert.Equal("session/prompt", prompt.Method);
                var result = await mcp.CallToolAsync("mcp_desk_echo", new Dictionary<string, object?>
                {
                    ["payload"] = new { items = new[] { 7 } }, ["optional"] = null
                }, cancellationToken: stop.Token);
                Result.TrySetResult(result);
                RemainingTools.TrySetResult(await mcp.ListToolsAsync(cancellationToken: stop.Token));
                await mcp.DisposeAsync();

                // Model attempts are ACP tool events with an array payload, not assistant text.
                await WriteAsync(JsonRpcNdjson.Notification("session/update", new JsonObject
                {
                    ["sessionId"] = "test", ["update"] = new JsonObject
                    {
                        ["sessionUpdate"] = "tool_call", ["title"] = "model attempt",
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "content",
                            ["content"] = new JsonObject { ["type"] = "text", ["text"] = "retry" } })
                    }
                }));
                await WriteAsync(JsonRpcNdjson.Notification("session/update", new JsonObject
                {
                    ["sessionId"] = "test", ["update"] = new JsonObject
                    {
                        ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JsonObject
                        {
                            ["type"] = "text", ["text"] = "relay " + authorization["Bearer ".Length..]
                        }
                    }
                }));
                await WriteAsync(JsonRpcNdjson.Success(prompt.Id, new JsonObject { ["stopReason"] = "end_turn" }));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Servers.TrySetException(ex);
                Tools.TrySetException(ex);
                Result.TrySetException(ex);
                RemainingTools.TrySetException(ex);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try { if (_worker is not null) await _worker.WaitAsync(TimeSpan.FromSeconds(8)); }
            finally { _stop.Dispose(); }
        }
    }
}
