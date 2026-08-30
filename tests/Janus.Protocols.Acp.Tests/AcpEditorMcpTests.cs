using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp.Tests;

public class AcpEditorMcpTests
{
    [Fact]
    public async Task SessionNewEchoMcpServerYieldsEditorToolCall()
    {
        var engine = new CodingLiteTurnEngine(new EditorEchoChatClient());
        string data;
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(engine: engine))
        {
            await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            var created = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                mcpServers = new object[]
                {
                    new { name = "editor", command = "echo", args = Array.Empty<string>() }
                }
            });

            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await fixture.PromptUntilDoneAsync(sessionId, new object[]
            {
                new { type = "text", text = "echo please" }
            });

            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            var call = Assert.Single(
                fixture.Host.FindThread(sessionId)!.Turns[0].Items.OfType<Item.ToolCall>());
            Assert.Equal("editor", call.server);
            Assert.Equal("echo", call.name);
            Assert.Equal("janus-0.32", call.output);
            data = fixture.DataDirectory;
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        var replayed = Assert.Single(
            resumed.FindThread(sessionId)!.Turns[0].Items.OfType<Item.ToolCall>());
        Assert.Equal("editor", replayed.server);
        Assert.Equal("janus-0.32", replayed.output);
    }

    private sealed class EditorEchoChatClient : IChatClient
    {
        private bool _called;

        public ChatClientMetadata Metadata { get; } = new("scripted-editor-mcp");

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
                yield return new TextContent("editor echo done");
                yield break;
            }

            _called = true;
            var name = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n == "mcp_editor_echo")
                ?? "mcp_editor_echo";
            yield return new FunctionCallContent(
                "call-editor-echo",
                name,
                new Dictionary<string, object?> { ["text"] = "janus-0.32" });
        }
    }
}
