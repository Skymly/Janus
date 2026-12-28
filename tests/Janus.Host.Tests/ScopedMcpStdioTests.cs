using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

[Collection("MCP stdio processes")]
public class ScopedMcpStdioTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScopedStdioToolsReachMeaiWithSchemasAndStillRequirePerCallApproval(bool workspaceDefinition)
    {
        var root = Path.Combine(Path.GetTempPath(), "janus-scoped-stdio-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        var workspace = Path.Combine(root, "workspace");
        var directory = Path.Combine(workspaceDefinition ? workspace : data, workspaceDefinition ? ".janus" : "customizations", "mcp");
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(workspace);
        var command = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe") : "pwsh";
        File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(new
        {
            command, args = new[] { "-NoProfile", "-NonInteractive", "-File", Path.Combine(AppContext.BaseDirectory, "McpSchemaFixture.ps1") }
        }));
        var model = new ToolModel();
        var processId = 0;
        try
        {
            await using (var host = new JanusHost(data, new CodingLiteTurnEngine(model), null, (exe, args, name) =>
            {
                var client = McpStdioClient.Start(exe, args, name);
                Volatile.Write(ref processId, client.ProcessId);
                return client;
            }))
            {
                var thread = host.CreateSession("Stdio", workspace);
                Assert.True(host.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
                var definition = Assert.Single(discovery.Definitions);
                Assert.True(host.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, true, out error), error);
                Assert.Equal(0, processId);
                Assert.True(host.TryStartTurn(thread, "Call the scoped tools", out error), error);
                await WaitFor(() => host.FindActiveTurn(thread)?.Items.OfType<Item.Approval>().Any(a => a.status.IsPending) == true);
                Assert.True(McpHangCommand.IsAlive(Volatile.Read(ref processId)));
                var claimed = Assert.Single(host.FindActiveTurn(thread)!.Items.OfType<Item.ToolCall>());
                Assert.Equal("mcp_fixture_shape", claimed.name);
                Assert.True(claimed.status.IsRunning);
                var approval = host.FindActiveTurn(thread)!.Items.OfType<Item.Approval>().Single(a => a.status.IsPending);
                Assert.True(host.ResolveApproval(thread, approval.approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession));
                await WaitFor(() => !host.IsTurnActive(thread));
                var calls = host.FindSession(thread)!.Turns.Single().Items.OfType<Item.ToolCall>().ToArray();
                Assert.Equal(3, calls.Length);
                Assert.True(calls[0].status.IsCompleted);
                Assert.True(calls[1].status.IsFailed);
                Assert.True(calls[2].status.IsCompleted);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(ToolModel.Arguments), JsonNode.Parse(calls[0].output)));
                Assert.Equal("{}", calls[2].output);
                Assert.Equal(3, model.Results.Count);
                Assert.True(JsonNode.Parse(model.Results[1])!["isError"]!.GetValue<bool>());
                Assert.True(host.FindSession(thread)!.Turns.Single().Status.IsCompleted);
            }
            Assert.False(McpHangCommand.IsAlive(processId));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    private sealed class ToolModel : IChatClient
    {
        internal const string Arguments = """{"payload":{"items":[1,2,3],"extra":{"ExactKey":null}},"flag":true,"note":null}""";
        private int _round;
        internal List<string> Results { get; } = [];
        public ChatClientMetadata Metadata { get; } = new("scoped-fixture");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var schema = options!.Tools!.OfType<AIFunction>().Single(tool => tool.Name == "mcp_fixture_shape").JsonSchema;
            Assert.Equal("object", schema.GetProperty("properties").GetProperty("payload").GetProperty("type").GetString());
            Assert.True(schema.TryGetProperty("$defs", out _));
            if (_round > 0) Results.Add(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!);
            AIContent content = _round++ switch
            {
                0 => new FunctionCallContent("shape", "mcp_fixture_shape", JsonSerializer.Deserialize<Dictionary<string, object?>>(Arguments)),
                1 => new FunctionCallContent("fail", "mcp_fixture_fail", new Dictionary<string, object?>()),
                2 => new FunctionCallContent("ping", "mcp_fixture_ping", new Dictionary<string, object?>()),
                _ => new TextContent("done")
            };
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
        public void Dispose() { }
    }
}
