using System.Diagnostics;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class HostMcpProcessLeakTests
{
    [Fact]
    public async Task ClearThreadMcpKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = HangCommand();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
        var pid = await WaitForPid(pidFile);
        Assert.True(IsAlive(pid));

        Assert.True(host.ClearThreadMcp(threadId, out error), error);
        Assert.False(IsAlive(pid));
    }

    [Fact]
    public async Task DeleteThreadKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = HangCommand();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
        var pid = await WaitForPid(pidFile);
        Assert.True(IsAlive(pid));

        Assert.True(host.DeleteThread(threadId, out error), error);
        Assert.False(IsAlive(pid));
    }

    [Fact]
    public async Task DetachThreadMcpKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-detach-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = HangCommand();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
        var pid = await WaitForPid(pidFile);
        Assert.True(IsAlive(pid));

        Assert.True(host.DetachThreadMcp(threadId, "desk", out error), error);
        Assert.False(IsAlive(pid));
    }

    [Fact]
    public async Task HostDisposeKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-shutdown-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = HangCommand();
        int pid;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            var threadId = host.CreateThread("Demo", data);
            Assert.True(host.AttachThreadMcp(threadId, "desk", command, args, out var error), error);
            pid = await WaitForPid(pidFile);
            Assert.True(IsAlive(pid));
        }

        Assert.False(IsAlive(pid));
    }

    [Fact]
    public async Task SameNameAttachReplacesPreviousStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-replace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args1, pidFile1) = HangCommand();
        var (_, args2, pidFile2) = HangCommand();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", data);

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args1, out var error), error);
        var first = await WaitForPid(pidFile1);
        Assert.True(IsAlive(first));

        Assert.True(host.AttachThreadMcp(threadId, "desk", command, args2, out error), error);
        var second = await WaitForPid(pidFile2);
        Assert.True(IsAlive(second));
        Assert.False(IsAlive(first));
        Assert.NotEqual(first, second);

        Assert.True(host.ClearThreadMcp(threadId, out error), error);
        Assert.False(IsAlive(second));
    }

    [Fact]
    public async Task HostDisposeKillsEnvStdioChild()
    {
        var (command, args, pidFile) = HangCommand();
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
                pid = await WaitForPid(pidFile);
                Assert.True(IsAlive(pid));
            }

            Assert.False(IsAlive(pid));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", oldCommand);
            Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", oldArgs);
            Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", oldSecond);
        }
    }

    private static (string Command, string Args, string PidFile) HangCommand()
    {
        var pidFile = Path.Combine(Path.GetTempPath(), "janus-mcp-pid-" + Guid.NewGuid().ToString("N"));
        var script = Path.Combine(AppContext.BaseDirectory, "McpHangFixture.py");
        Assert.True(File.Exists(script), "Missing hang fixture: " + script);
        return ("python3", script + " " + pidFile, pidFile);
    }

    private static async Task<int> WaitForPid(string pidFile)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(5))
        {
            if (File.Exists(pidFile))
            {
                var text = (await File.ReadAllTextAsync(pidFile)).Trim();
                if (int.TryParse(text, out var pid) && pid > 0)
                {
                    return pid;
                }
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("PID file not written: " + pidFile);
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed class NoOpChatClient : Microsoft.Extensions.AI.IChatClient
    {
        public Microsoft.Extensions.AI.ChatClientMetadata Metadata { get; } = new("noop");

        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(
                [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new Microsoft.Extensions.AI.ChatResponseUpdate(
                Microsoft.Extensions.AI.ChatRole.Assistant,
                [new Microsoft.Extensions.AI.TextContent("ok")]);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(Microsoft.Extensions.AI.ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }
}
