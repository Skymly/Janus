using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

[Collection("MCP stdio processes")]
public class McpProcessOwnershipTests
{
    [Fact]
    public async Task CodingLiteTurnEngineDisposeKillsEnvStdioChild()
    {
        var (command, args, _) = McpHangCommand.Create();
        await McpTestEnv.Gate.WaitAsync();
        var oldCommand = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND");
        var oldArgs = Environment.GetEnvironmentVariable("JANUS_MCP_ARGS");
        var oldSecond = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND_2");
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", command);
        Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", args);
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", null);
        try
        {
            var clients = ChatClientFactory.CreateMcpClients();
            var pid = Assert.IsType<McpStdioClient>(Assert.Single(clients)).ProcessId;
            await using (var engine = new CodingLiteTurnEngine(new NoOpChatClient(), new CodingLiteMode(), clients))
            {
                Assert.True(McpHangCommand.IsAlive(pid));
            }

            Assert.False(McpHangCommand.IsAlive(pid));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", oldCommand);
            Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", oldArgs);
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", oldSecond);
            McpTestEnv.Gate.Release();
        }
    }

    private sealed class NoOpChatClient : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("noop");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("ok")]);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
