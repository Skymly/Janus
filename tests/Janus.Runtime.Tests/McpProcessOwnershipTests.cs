using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class McpProcessOwnershipTests
{
    [Fact]
    public async Task CodingLiteTurnEngineDisposeKillsEnvStdioChild()
    {
        var (command, args, pidFile) = HangCommand();
        var oldCommand = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND");
        var oldArgs = Environment.GetEnvironmentVariable("JANUS_MCP_ARGS");
        var oldSecond = Environment.GetEnvironmentVariable("JANUS_MCP_COMMAND_2");
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND", command);
        Environment.SetEnvironmentVariable("JANUS_MCP_ARGS", args);
        Environment.SetEnvironmentVariable("JANUS_MCP_COMMAND_2", null);
        try
        {
            var clients = ChatClientFactory.CreateMcpClients();
            Assert.IsType<McpStdioClient>(Assert.Single(clients));
            await using (var engine = new CodingLiteTurnEngine(new NoOpChatClient(), new CodingLiteMode(), clients))
            {
                var pid = await WaitForPid(pidFile);
                Assert.True(IsAlive(pid));
            }

            var finalPid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            Assert.False(IsAlive(finalPid));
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
