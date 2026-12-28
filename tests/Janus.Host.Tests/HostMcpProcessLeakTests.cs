using System.Diagnostics;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

[Collection("MCP environment")]
public class HostMcpProcessLeakTests
{
    [Fact]
    public async Task RevokingSessionMcpKillsChildButKeepsPendingBinding()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-revoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        try
        {
            await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
            {
                var thread = host.CreateSession("Demo", data);
                Assert.True(host.AttachSessionMcp(thread, "desk", command, args, out var error), error);
                Assert.False(File.Exists(pidFile));
                Confirm(host, thread);
                using var child = McpHangCommand.Observe(await McpHangCommand.WaitForPidAsync(pidFile));
                Assert.False(child.HasExited);
                var binding = Assert.Single(host.FindSession(thread)!.McpBindings);
                Assert.True(host.SetSessionMcpTrust(thread, binding.Name, binding.DefinitionId, false, out error), error);
                Assert.True(child.HasExited, "The MCP child survived revocation.");
                var pending = Assert.Single(host.FindSession(thread)!.McpBindings);
                Assert.Equal(binding.DefinitionId, pending.DefinitionId);
                Assert.Equal(Janus.Ahp.McpTrust.Pending, pending.Trust);
            }
        }
        finally
        {
            if (File.Exists(pidFile)) File.Delete(pidFile);
            await McpTestDirectory.DeleteAsync(data);
        }
    }

    [Fact]
    public void ObserverRetainsTheOriginalWindowsProcessAfterTheOwnerCloses()
    {
        if (!OperatingSystem.IsWindows()) return;

        // Block on stdin until the observer attaches. Once the owner closes,
        // the exit code is available only through an already held handle.
        using var owner = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c set /p signal= & exit /b 7")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        })!;
        using var observed = McpHangCommand.Observe(owner.Id);
        Assert.False(observed.HasExited);
        owner.StandardInput.Close();
        Assert.True(owner.WaitForExit(TimeSpan.FromSeconds(2)));
        owner.Dispose();
        Assert.True(observed.WaitForExit(0));
        Assert.Equal(7, observed.ExitCode);
    }

    [Fact]
    public async Task ClearSessionMcpKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-clear-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", data);

        Assert.True(host.AttachSessionMcp(threadId, "desk", command, args, out var error), error);
        Assert.False(File.Exists(pidFile));
        Confirm(host, threadId);
        var pid = await McpHangCommand.WaitForPidAsync(pidFile);
        Assert.True(McpHangCommand.IsAlive(pid));

        Assert.True(host.ClearSessionMcp(threadId, out error), error);
        Assert.False(McpHangCommand.IsAlive(pid));
    }

    [Fact]
    public async Task DeleteSessionKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-delete-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", data);

        Assert.True(host.AttachSessionMcp(threadId, "desk", command, args, out var error), error);
        Assert.False(File.Exists(pidFile));
        Confirm(host, threadId);
        var pid = await McpHangCommand.WaitForPidAsync(pidFile);
        Assert.True(McpHangCommand.IsAlive(pid));

        Assert.True(host.DeleteSession(threadId, out error), error);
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
    public async Task DetachSessionMcpKillsStdioChild()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-detach-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var (command, args, pidFile) = McpHangCommand.Create();
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", data);

        Assert.True(host.AttachSessionMcp(threadId, "desk", command, args, out var error), error);
        Assert.False(File.Exists(pidFile));
        Confirm(host, threadId);
        var pid = await McpHangCommand.WaitForPidAsync(pidFile);
        Assert.True(McpHangCommand.IsAlive(pid));

        Assert.True(host.DetachSessionMcp(threadId, "desk", out error), error);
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
            var threadId = host.CreateSession("Demo", data);
            Assert.True(host.AttachSessionMcp(threadId, "desk", command, args, out var error), error);
            Assert.False(File.Exists(pidFile));
            Confirm(host, threadId);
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
        var threadId = host.CreateSession("Demo", data);

        Assert.True(host.AttachSessionMcp(threadId, "desk", command, args1, out var error), error);
        Assert.False(File.Exists(pidFile1));
        Confirm(host, threadId);
        var first = await McpHangCommand.WaitForPidAsync(pidFile1);
        Assert.True(McpHangCommand.IsAlive(first));

        Assert.True(host.AttachSessionMcp(threadId, "desk", command, args2, out error), error);
        Assert.False(McpHangCommand.IsAlive(first));
        Assert.False(File.Exists(pidFile2));
        Confirm(host, threadId);
        var second = await McpHangCommand.WaitForPidAsync(pidFile2);
        Assert.True(McpHangCommand.IsAlive(second));
        Assert.False(McpHangCommand.IsAlive(first));
        Assert.NotEqual(first, second);

        Assert.True(host.ClearSessionMcp(threadId, out error), error);
        Assert.False(McpHangCommand.IsAlive(second));
    }

    [Fact]
    public async Task HostDisposeKillsEnvStdioChild()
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
            var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-env-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            var clients = ChatClientFactory.CreateMcpClients();
            var pid = Assert.IsType<McpStdioClient>(Assert.Single(clients)).ProcessId;
            var engine = new CodingLiteTurnEngine(new NoOpChatClient(), new CodingLiteMode(), clients);
            await using (var host = new JanusHost(data, engine))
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

    private static void Confirm(JanusHost host, string threadId)
    {
        var binding = Assert.Single(host.FindSession(threadId)!.McpBindings);
        Assert.Equal(Janus.Ahp.McpTrust.Pending, binding.Trust);
        Assert.True(host.SetSessionMcpTrust(threadId, binding.Name, binding.DefinitionId, true, out var error), error);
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
