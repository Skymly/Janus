using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

[Collection("MCP stdio processes")]
public class McpSchemaTests
{
    private const string ShapeSchema = """{"type":"object","properties":{"payload":{"type":"object","properties":{"items":{"type":"array","items":{"$ref":"#/$defs/item"}},"extra":{"type":"object"},"credentials":{"type":"object"}},"required":["items"],"additionalProperties":false},"flag":{"type":"boolean"},"note":{"type":["string","null"]}},"required":["payload","flag"],"additionalProperties":false,"$defs":{"item":{"type":"integer"}}}""";

    [Fact]
    public async Task StdioSchemaIsAdvertisedUnchangedToTheModel()
    {
        await using var client = StartFixture();
        var chat = new SchemaChatClient();
        var engine = new CodingLiteTurnEngine(chat, new CodingLiteMode(), [client]);
        var request = new TurnRequest("t", "turn", Path.GetTempPath(), "inspect", new CodingLiteMode());
        await foreach (var _ in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None)) { }

        Assert.NotNull(chat.Schema);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ShapeSchema), JsonNode.Parse(chat.Schema)));
    }

    [Fact]
    public async Task StructuredCallsAndFailuresRemainIsolatedWithinOneTurn()
    {
        await using var client = StartFixture();
        var chat = new StructuredChatClient();
        var engine = new CodingLiteTurnEngine(chat, new CodingLiteMode(), [client]);
        var request = new TurnRequest("t", "turn", Path.GetTempPath(), "inspect", new CodingLiteMode());
        var approvals = new ApprovalGate();
        approvals.Grant("t", ApprovalKind.McpTool);
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var claims = events.OfType<ToolClaimedEvent>().ToArray();
        Assert.NotEmpty(claims);
        Assert.All(claims, claim => Assert.Equal("[redacted]", claim.Arguments));
        Assert.Equal(4, chat.Results.Count);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"payload":{"items":[1,2,3],"extra":{"ExactKey":null}},"flag":true,"note":null}"""),
            JsonNode.Parse(chat.Results[0])));
        Assert.True(JsonNode.Parse(chat.Results[1])!["isError"]!.GetValue<bool>());
        Assert.Equal("Fixture tool failure", JsonNode.Parse(chat.Results[1])!["message"]!.GetValue<string>());
        Assert.True(JsonNode.Parse(chat.Results[2])!["isError"]!.GetValue<bool>());
        Assert.Equal("RPC fixture failure", JsonNode.Parse(chat.Results[2])!["message"]!.GetValue<string>());
        Assert.Equal("{}", chat.Results[3]);
        Assert.Equal(
            [CommandExecutionStatus.Completed, CommandExecutionStatus.Failed, CommandExecutionStatus.Failed, CommandExecutionStatus.Completed],
            events.OfType<ToolCallEvent>().Select(call => call.Status).ToArray());
        Assert.Contains(events, ev => ev is TurnCompletedEvent);
    }

    [Fact]
    public async Task MalformedRpcErrorCompletesAndConnectionRemainsUsable()
    {
        await using var client = StartFixture();
        await AssertFixtureReadyAsync(client);
        var empty = JsonSerializer.SerializeToElement(new { });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CallAsync("malformed", empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal("MCP JSON-RPC error.", error.Message);
        error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CallAsync("malformed2", empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal("MCP JSON-RPC error.", error.Message);
        error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CallAsync("malformed3", empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal("MCP JSON-RPC error.", error.Message);
        Assert.Equal("{}", await client.CallAsync("ping", empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task InvalidEnvelopesAndCallResultsDoNotPoisonTheConnection()
    {
        await using var client = StartFixture();
        await AssertFixtureReadyAsync(client);
        var empty = JsonSerializer.SerializeToElement(new { });
        foreach (var name in new[] { "duplicate-result", "duplicate-error", "missing-result", "null-result" })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.CallAsync(name, empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal("MCP JSON-RPC error.", error.Message);
            Assert.Equal("{}", await client.CallAsync("ping", empty, CancellationToken.None));
        }
        foreach (var name in new[] { "bad-result", "missing-content", "bad-isError" })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.CallAsync(name, empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal("Invalid MCP tools/call result.", error.Message);
            Assert.Equal("{}", await client.CallAsync("ping", empty, CancellationToken.None));
        }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"content":[]}"""),
            JsonNode.Parse(await client.CallAsync("empty-content", empty, CancellationToken.None))));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"structuredContent":{"answer":42}}"""),
            JsonNode.Parse(await client.CallAsync("structured-content", empty, CancellationToken.None))));
        var pingError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CallAsync("ping", JsonSerializer.SerializeToElement(new { extra = true }), CancellationToken.None));
        Assert.Equal("ping requires an empty object", pingError.Message);
    }

    [Fact]
    public async Task InvalidToolsListIsReportedAndOtherCallsRemainUsable()
    {
        await using var client = StartFixture("-InvalidList");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ListToolsAsync(CancellationToken.None));
        Assert.Equal("Invalid MCP tools/list result.", error.Message);
        var warnings = new List<string>();
        Assert.Empty(await McpCatalog.BindAsync([client], CancellationToken.None, warnings.Add));
        Assert.Single(warnings);
        Assert.Equal("{}", await client.CallAsync("ping", JsonSerializer.SerializeToElement(new { }), CancellationToken.None));
    }

    [Fact]
    public async Task InvalidSchemasAreSkippedWithoutLosingValidSiblingsAndLegacyFallback()
    {
        await using var client = StartFixture();
        var tools = await client.ListToolsAsync(CancellationToken.None);
        Assert.DoesNotContain(tools, tool => tool.Name is "nullSchema" or "badType" or "badSchema");
        Assert.Contains(tools, tool => tool.Name == "shape");
        var legacy = Assert.Single(tools, tool => tool.Name == "legacy");
        Assert.Equal("legacy", legacy.Description);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
            JsonNode.Parse(legacy.InputSchema.GetRawText())));
        var withoutType = Assert.Single(tools, tool => tool.Name == "withoutType");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"properties":{}}"""), JsonNode.Parse(withoutType.InputSchema.GetRawText())));
    }

    [Fact]
    public async Task UnexpectedEofFailsCurrentAndLaterCallsWithoutHanging()
    {
        await using var client = StartFixture();
        await AssertFixtureReadyAsync(client);
        var empty = JsonSerializer.SerializeToElement(new { });
        await Assert.ThrowsAsync<IOException>(() => client.CallAsync("exit", empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAsync<IOException>(() => client.CallAsync("ping", empty, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void ToolSchemaOutlivesTheJsonDocument()
    {
        McpTool tool;
        using (var document = JsonDocument.Parse(ShapeSchema))
        {
            tool = new McpTool("shape", "shape", document.RootElement);
        }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ShapeSchema), JsonNode.Parse(tool.InputSchema.GetRawText())));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"text":null}""")]
    [InlineData("""{"text":42}""")]
    [InlineData("[]")]
    public async Task LegacyEchoRejectsMalformedTextArguments(string json)
    {
        var client = new EchoMcpClient();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CallAsync("echo", JsonSerializer.Deserialize<JsonElement>(json), CancellationToken.None));
        Assert.Equal("MCP echo requires a string text argument.", error.Message);
    }

    [Fact]
    public async Task StdioRejectsNonObjectArgumentsWithoutDroppingConnection()
    {
        await using var client = StartFixture();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.CallAsync("ping", JsonSerializer.Deserialize<JsonElement>("42"), CancellationToken.None));
        Assert.Equal("{}", await client.CallAsync("ping", JsonSerializer.SerializeToElement(new { }), CancellationToken.None));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UnparseableMcpArgumentsReturnFixedErrorWithoutEndingTurn(bool marshalFailure, bool budgeted)
    {
        await using var client = StartFixture();
        var chat = new MalformedArgumentsChatClient(marshalFailure);
        var engine = new CodingLiteTurnEngine(chat, new CodingLiteMode(), [client],
            harness: budgeted ? new HarnessRuntimeSettings(10, 32000, 1000) : null);
        var request = new TurnRequest("t", "turn", Path.GetTempPath(), "inspect", new CodingLiteMode());
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None)) events.Add(ev);
        var result = JsonNode.Parse(chat.Result)!;
        Assert.True(result["isError"]!.GetValue<bool>());
        Assert.Equal("Invalid MCP tool arguments.", result["message"]!.GetValue<string>());
        Assert.DoesNotContain("untrusted raw input", chat.Result);
        Assert.Contains(events, ev => ev is TurnCompletedEvent);
        Assert.Empty(events.OfType<ToolCallEvent>());
    }

    // Measure protocol failures only after the subprocess has completed the MCP handshake.
    private static async Task AssertFixtureReadyAsync(McpStdioClient client) =>
        Assert.Contains(await client.ListToolsAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)), tool => tool.Name == "ping");

    private static McpStdioClient StartFixture(string extra = "") =>
        McpStdioClient.Start(
            OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
                : "pwsh",
            "-NoProfile -NonInteractive -File \"" + Path.Combine(AppContext.BaseDirectory, "McpSchemaFixture.ps1") + "\" " + extra,
            "fixture");

    private sealed class SchemaChatClient : IChatClient
    {
        public string? Schema { get; private set; }
        public ChatClientMetadata Metadata { get; } = new("schema-fixture");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "done")]));
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Schema = options!.Tools!.OfType<AIFunction>().Single(tool => tool.Name == "mcp_fixture_shape").JsonSchema.GetRawText();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "done");
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
        public void Dispose() { }
    }

    private sealed class StructuredChatClient : IChatClient
    {
        private int _round;
        public List<string> Results { get; } = [];
        public ChatClientMetadata Metadata { get; } = new("structured-fixture");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (_round > 0)
            {
                Results.Add(messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!);
            }
            AIContent content = _round++ switch
            {
                0 => new FunctionCallContent("shape", "mcp_fixture_shape", new Dictionary<string, object?>
                {
                    ["payload"] = new Dictionary<string, object?>
                    {
                        ["items"] = new[] { 1, 2, 3 },
                        ["extra"] = JsonSerializer.Deserialize<JsonElement>("""{"ExactKey":null}""")
                    },
                    ["flag"] = true,
                    ["note"] = null
                }),
                1 => new FunctionCallContent("fail", "mcp_fixture_fail", new Dictionary<string, object?>()),
                2 => new FunctionCallContent("rpc", "mcp_fixture_rpc", new Dictionary<string, object?>()),
                3 => new FunctionCallContent("ping", "mcp_fixture_ping", new Dictionary<string, object?>()),
                _ => new TextContent("done")
            };
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
        public void Dispose() { }
    }

    private sealed class MalformedArgumentsChatClient(bool marshalFailure) : IChatClient
    {
        private bool _called;
        public string Result { get; private set; } = "";
        public ChatClientMetadata Metadata { get; } = new("malformed-arguments");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            AIContent content;
            if (_called)
            {
                Result = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!;
                content = new TextContent("done");
            }
            else
            {
                _called = true;
                content = marshalFailure
                    ? new FunctionCallContent("bad", "mcp_fixture_shape", new Dictionary<string, object?> { ["nested"] = new[] { double.NaN } })
                    : new FunctionCallContent("bad", "mcp_fixture_shape", null) { Exception = new JsonException("untrusted raw input") };
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
        public void Dispose() { }
    }
}
