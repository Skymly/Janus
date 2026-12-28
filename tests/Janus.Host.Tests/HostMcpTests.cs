using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using RuntimeDecision = Janus.Runtime.ApprovalDecision;

namespace Janus.Host.Tests;

public class HostMcpTests
{
    [Fact]
    public async Task EchoToolCallCompletesAndReplayKeepsIt()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        string threadId;

        await using (var host = new JanusHost(data, new EchoOnceEngine()))
        {
            threadId = host.CreateSession("Demo", data);
            Assert.True(host.TryStartTurn(threadId, "echo janus-0.5", out _));
            await WaitFor(() => HasApprovalKind(host, threadId, "Mcp"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Mcp"), true));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);

            var call = host.FindSession(threadId)!.Turns[0].Items.OfType<Item.ToolCall>().Single();
            Assert.Equal("echo", call.name);
            Assert.Equal("janus-0.5", call.output);
            Assert.True(call.status.IsCompleted);
        }

        await using var resumed = new JanusHost(data, new EchoOnceEngine());
        var replayed = resumed.FindSession(threadId)!.Turns[0].Items.OfType<Item.ToolCall>().Single();
        Assert.Equal("echo", replayed.name);
        Assert.Equal("janus-0.5", replayed.output);
    }

    [Fact]
    public async Task ForkRequiresConfirmationForCopiedBindings()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-fork-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await using var host = new JanusHost(data, new ExtraMcpEngine());
        var threadId = host.CreateSession("Demo", data);
        Assert.True(host.AttachSessionMcp(threadId, "desk", "echo", null, out var error), error);
        var sourceBinding = Assert.Single(host.FindSession(threadId)!.McpBindings);
        Assert.Equal(McpTrust.Pending, sourceBinding.Trust);
        Assert.True(host.SetSessionMcpTrust(threadId, "desk", sourceBinding.DefinitionId, true, out error), error);

        Assert.True(host.TryStartTurn(threadId, "echo source", out error), error);
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
        var sourceCall = host.FindSession(threadId)!.Turns[0].Items.OfType<Item.ToolCall>().Single();
        Assert.Equal("source", sourceCall.output);

        var sourceTurnId = host.FindSession(threadId)!.Turns[0].Id;
        var forkedId = host.ForkSession(threadId, sourceTurnId, out error);
        Assert.Null(error);
        Assert.False(string.IsNullOrWhiteSpace(forkedId));
        var forkBinding = Assert.Single(host.FindSession(forkedId!)!.McpBindings);
        Assert.Equal(McpTrust.Pending, forkBinding.Trust);
        Assert.True(host.SetSessionMcpTrust(forkedId!, "desk", forkBinding.DefinitionId, true, out error), error);

        Assert.True(host.TryStartTurn(forkedId!, "echo forked", out error), error);
        await WaitFor(() => host.FindActiveTurn(forkedId!) is null);
        var forkedCall = host.FindSession(forkedId!)!.Turns[1].Items.OfType<Item.ToolCall>().Single();
        Assert.Equal("forked", forkedCall.output);
        Assert.NotEqual("no mcp", host.FindSession(forkedId!)!.Turns[1].ErrorOrNull);
    }

    [Fact]
    public async Task AcceptForSessionSkipsSecondMcpApproval()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-mcp-grant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        await using var host = new JanusHost(data, new EchoOnceEngine());
        var threadId = host.CreateSession("Demo", data);
        Assert.True(host.TryStartTurn(threadId, "echo first", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Mcp"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Mcp"), RuntimeDecision.AcceptForSession));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        Assert.True(host.TryStartTurn(threadId, "echo second", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
        Assert.Equal(2, host.FindSession(threadId)!.Turns.Length);
        Assert.DoesNotContain(
            host.FindSession(threadId)!.Turns[1].Items,
            item => item is Item.Approval approval && approval.status.IsPending);
        Assert.Equal(2, host.FindSession(threadId)!.Turns.SelectMany(turn => turn.Items).OfType<Item.ToolCall>().Count());
    }

    private static string FindApproval(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId) ?? throw new InvalidOperationException("No active turn.");
        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (approvalId, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return approvalId;
                }
            }
        }

        throw new InvalidOperationException("Approval not found: " + kindPart);
    }

    private static bool HasApprovalKind(JanusHost host, string threadId, string kindPart)
    {
        var turn = host.FindActiveTurn(threadId);
        if (turn is null)
        {
            return false;
        }

        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (_, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class ExtraMcpEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = approvals;
            _ = mailbox;
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            if (request.Extra.Count == 0)
            {
                yield return new TurnFailedEvent(request.SessionId, request.TurnId, "no mcp");
                yield break;
            }

            var client = request.Extra[0];
            var output = await client.CallAsync("echo", request.UserText.Contains("forked", StringComparison.Ordinal) ? "forked" : "source", cancellationToken);
            yield return new ToolCallEvent(
                request.SessionId, request.TurnId, request.TurnId + ":mcp", client.ServerName, "echo", request.UserText, CommandExecutionStatus.Completed, output);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }

    private sealed class EchoOnceEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            var approvalId = request.TurnId + ":mcp";
            if (!approvals.IsGranted(request.SessionId, ApprovalKind.McpTool))
            {
                yield return new ApprovalRequestedEvent(
                    request.SessionId, request.TurnId, approvalId, approvalId, ApprovalKind.McpTool, "MCP echo");
                var decision = await approvals.WaitAsync(request.SessionId, ApprovalKind.McpTool, approvalId, cancellationToken);
                yield return new ApprovalResolvedEvent(request.SessionId, request.TurnId, approvalId, decision);
                if (decision == RuntimeDecision.Decline)
                {
                    yield return new ToolCallEvent(
                        request.SessionId, request.TurnId, approvalId + ":call", "env", "echo", "janus-0.5", CommandExecutionStatus.Declined, "");
                    yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                    yield break;
                }
            }

            yield return new ToolCallEvent(
                request.SessionId, request.TurnId, approvalId + ":call", "env", "echo", "janus-0.5", CommandExecutionStatus.Completed, "janus-0.5");
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }
}
