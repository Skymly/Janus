using System.Runtime.CompilerServices;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

[Collection("MCP stdio processes")]
public class McpStdioTests
{
    [Fact]
    public async Task UnsupportedStdioVersionStopsBeforeToolDiscovery()
    {
        await using var client = McpStdioClient.Start(FixtureCommand(),FixtureArgs(),"version",
            new Dictionary<string,string> { ["JANUS_TEST_RPC"]="unsupported" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.ListToolsAsync(timeout.Token));
    }

    [Fact]
    public async Task SameIdReversePingDoesNotSettleListAndNextCursorIsFollowed()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var client = McpStdioClient.Start(FixtureCommand(), FixtureArgs(), "pages",
            new Dictionary<string, string> { ["JANUS_TEST_RPC"] = "pages" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var tools = await client.ListToolsAsync(timeout.Token);
        Assert.Equal(["first", "second"], tools.Select(tool => tool.Name).ToArray());
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(3, true)]
    public void NumericBoundsDisambiguateOneOf(int value, bool accepted)
    {
        using var schema = System.Text.Json.JsonDocument.Parse(
            """{"oneOf":[{"type":"integer","maximum":0},{"type":"integer","exclusiveMinimum":1}]}""");
        Assert.Equal(accepted, ToolArguments.Matches(schema.RootElement, System.Text.Json.JsonSerializer.SerializeToElement(value)));
    }

    [Fact]
    public async Task NonEchoCommandListsAndCallsFixtureProcess()
    {
        await McpTestEnv.Gate.WaitAsync();
        var oldCommand = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND");
        var oldArgs = Environment.GetEnvironmentVariable("JANUS_MCP_ARGS");
        var oldSecond = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND_2");
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", FixtureCommand());
        Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", FixtureArgs());
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", null);
        IReadOnlyList<IMcpClient> clients = [];
        try
        {
            clients = ChatClientFactory.CreateMcpClients();
            var client = Assert.Single(clients);
            Assert.Equal("env", client.ServerName);
            Assert.IsNotType<EchoMcpClient>(client);

            var tools = await client.ListToolsAsync(CancellationToken.None);
            var echo = Assert.Single(tools);
            Assert.Equal("echo", echo.Name);

            Assert.Equal("stdio:janus-0.31", await client.CallAsync("echo", "janus-0.31", CancellationToken.None));
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }

            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", oldCommand);
            Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", oldArgs);
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", oldSecond);
            McpTestEnv.Gate.Release();
        }
    }

    [Fact]
    public async Task EchoCommandStillUsesInProcessClient()
    {
        await McpTestEnv.Gate.WaitAsync();
        var oldCommand = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND");
        var oldSecond = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND_2");
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", "echo");
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", "echo");
        try
        {
            var clients = ChatClientFactory.CreateMcpClients();
            Assert.Equal(2, clients.Count);
            Assert.All(clients, client => Assert.IsType<EchoMcpClient>(client));
            Assert.Equal("mcp_echo", McpCatalog.FunctionName(clients[0], (await clients[0].ListToolsAsync(CancellationToken.None))[0]));
            Assert.Equal("mcp_env2_echo", McpCatalog.FunctionName(clients[1], (await clients[1].ListToolsAsync(CancellationToken.None))[0]));
            Assert.Equal("kept", await clients[0].CallAsync("echo", "kept", CancellationToken.None));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", oldCommand);
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", oldSecond);
            McpTestEnv.Gate.Release();
        }
    }

    [Fact]
    public async Task CancelEndsInFlightCall()
    {
        using var dir = new TempWorkspace();
        var signal = Path.Combine(dir.FullName, "entered");
        await using var client = McpStdioClient.Start(FixtureCommand(), FixtureArgs(), "env",
            new Dictionary<string, string> { ["JANUS_SLEEP_SIGNAL"] = signal });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var call = ((IMcpClient)client).CallAsync("echo", "SLEEP", cts.Token);
        while (!File.Exists(signal) && !call.IsCompleted)
            await Task.Delay(20, cts.Token);
        Assert.True(File.Exists(signal));
        Assert.False(call.IsCompleted);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public async Task StdioProcessToolCallEmitsEvent()
    {
        await using var client = McpStdioClient.Start(FixtureCommand(), FixtureArgs(), "env");
        using var workspace = new TempWorkspace();
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.McpTool);
        await using var engine = new CodingLiteTurnEngine(new StdioEchoChatClient(), new CodingLiteMode(), [client]);
        var request = new TurnRequest("t1", "turn1", workspace.FullName, "echo janus-0.31", new CodingLiteMode());
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            events.Add(ev);

        var call = Assert.Single(events.OfType<ToolCallEvent>());
        Assert.Equal("env", call.Server);
        Assert.Equal("echo", call.Name);
        Assert.Equal("janus-0.31", call.Arguments);
        Assert.Equal("stdio:janus-0.31", call.Output);
    }

    private static string FixtureCommand() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

    private static string FixtureArgs() =>
        "-NoProfile -NonInteractive -File \"" + Path.Combine(AppContext.BaseDirectory, "McpStdioFixture.ps1") + "\"";

    private sealed class StdioEchoChatClient : IChatClient
    {
        private bool _called;

        public ChatClientMetadata Metadata { get; } = new("scripted-stdio-mcp");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(options).ToList())]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private IEnumerable<AIContent> Collect(ChatOptions? options)
        {
            if (_called)
            {
                yield return new TextContent("stdio done");
                yield break;
            }

            _called = true;
            yield return new FunctionCallContent(
                "call-echo",
                "mcp_echo",
                new Dictionary<string, object?> { ["text"] = "janus-0.31" });
        }
    }
}
