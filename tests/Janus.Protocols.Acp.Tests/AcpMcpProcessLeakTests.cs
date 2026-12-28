using System.Runtime.CompilerServices;
using Janus.Runtime;
using Janus.Tests.Shared;

namespace Janus.Protocols.Acp.Tests;

[Collection("MCP stdio processes")]
public class AcpMcpProcessLeakTests
{
    [Fact]
    public async Task SessionCloseKillsStdioChild()
    {
        var (command, argList, pidFile) = McpHangCommand.CreateWithArgList();
        var engine = new CaptureMcpEngine();
        var started = new List<int>();
        await using var fixture = AcpPipeFixture.Start(engine: engine, onStdioStart: started.Add);
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = new object[]
            {
                new { name = "editor", command, args = argList }
            }
        });

        var sessionId = created["sessionId"]!.GetValue<string>();
        var binding = Assert.Single(fixture.Host.FindSession(sessionId)!.McpBindings);
        Assert.Equal(Janus.Ahp.McpTrust.Pending, binding.Trust);
        Assert.Empty(started);
        Assert.False(File.Exists(pidFile));
        Assert.True(fixture.Host.SetSessionMcpTrust(sessionId, binding.Name, binding.DefinitionId, true, out var error), error);
        using var child = McpHangCommand.Observe(Assert.Single(started));
        var prompt = await fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new[] { new { type = "text", text = "observe attached MCP client" } }
        });
        Assert.Equal("end_turn", prompt["stopReason"]!.GetValue<string>());
        var client = Assert.Single(engine.Clients);
        Assert.Equal("editor", client.ServerName);
        Assert.Single(started);
        Assert.False(child.HasExited, "The MCP child exited before session/close.");

        await fixture.RequestAsync("session/close", new { sessionId });
        Assert.True(child.HasExited, "The MCP child survived session/close.");
        Assert.NotNull(fixture.Host.FindSession(sessionId));
    }

    private sealed class CaptureMcpEngine : ITurnEngine
    {
        public IReadOnlyList<IMcpClient> Clients { get; private set; } = [];

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Clients = request.Extra;
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
            await Task.CompletedTask;
        }
    }
}
