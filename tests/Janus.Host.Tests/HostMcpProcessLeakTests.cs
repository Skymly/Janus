using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class HostMcpProcessLeakTests
{
    [Fact]
    public async Task ClearThreadMcpKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
        var pid = await McpHangCommand.WaitForPidAsync(pidFile);
        Assert.True(McpHangCommand.IsAlive(pid));

        Assert.True(host.ClearThreadMcp(threadId, out error), error);
        Assert.False(McpHangCommand.IsAlive(pid));
    }

    [Fact]
    public async Task DeleteThreadKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
        var pid = await McpHangCommand.WaitForPidAsync(pidFile);
        Assert.True(McpHangCommand.IsAlive(pid));

        Assert.True(host.DeleteThread(threadId, out error), error);
        Assert.False(McpHangCommand.IsAlive(pid));
    }

    [Fact]
    public async Task WaitForPidRetriesWhileWriterStillOwnsFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var pidFile = Path.Combine(Path.GetTempPath(), "janus-mcp-pid-" + Guid.NewGuid().ToString("N"));
        try
        {
            Task<int> waitForPid;
            using (var writer = new FileStream(pidFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writer.Write("12345"u8);
                Assert.True(File.Exists(pidFile));
                waitForPid = McpHangCommand.WaitForPidAsync(pidFile);
            }

            Assert.Equal(12345, await waitForPid);
        }
        finally
        {
            File.Delete(pidFile);
        }
    }

    [Fact]
    public async Task DetachThreadMcpKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-detach-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
        var pid = await McpHangCommand.WaitForPidAsync(pidFile);
        Assert.True(McpHangCommand.IsAlive(pid));

        Assert.True(host.DetachThreadMcp(threadId, "desk", out error), error);
        Assert.False(McpHangCommand.IsAlive(pid));
    }

    [Fact]
    public async Task HostDisposeKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-shutdown-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        int pid;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            var threadId = host.CreateThread("Demo", data);
            Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
            pid = await McpHangCommand.WaitForPidAsync(pidFile);
            Assert.True(McpHangCommand.IsAlive(pid));
        }

        Assert.False(McpHangCommand.IsAlive(pid));
    }

    [Fact]
    public async Task SameNameAttachReplacesPreviousStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-replace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args1, pidFile1) = McpHangCommand.Create();
        var (_, args2, pidFile2) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args1, out var error), error);
        var first = await McpHangCommand.WaitForPidAsync(pidFile1);
        Assert.True(McpHangCommand.IsAlive(first));

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args2, out error), error);
        var second = await McpHangCommand.WaitForPidAsync(pidFile2);
        Assert.True(McpHangCommand.IsAlive(second));
        Assert.False(McpHangCommand.IsAlive(first));
        Assert.NotEqual(first, second);

        Assert.True(host.ClearThreadMcp(threadId, out error), error);
        Assert.False(McpHangCommand.IsAlive(second));
    }

    [Fact]
    public async Task HostDisposeKillsEnvStdioChild()
    {
        var (command, args, pidFile) = McpHangCommand.Create();
        await McpTestEnv.Gate.WaitAsync();
        var oldCommand = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND");
        var oldArgs = Environment.GetEnvironmentVariable("JANUS_MCP_ARGS");
        var oldSecond = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND_2");
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", command);
        Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", args);
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", null);
        int pid;
        try
        {
            var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-env-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            var engine = new CodingLiteTurnEngine(
                new NoOpChatClient(),
                new CodingLiteMode(),
                ChatClientFactory.CreateMcpClients());
            await using (var host = new JanusHost(data, engine))
            {
                pid = await McpHangCommand.WaitForPidAsync(pidFile);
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
