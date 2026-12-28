using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using ApprovalDecision = Janus.Runtime.ApprovalDecision;

namespace Janus.Host.Tests;

public class HostSessionGrantTests
{
    [Fact]
    public async Task AcceptForSessionSkipsLaterWriteOnSameSession()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-grant-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);

        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), ApprovalDecision.AcceptForSession));
        await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), ApprovalDecision.Accept));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        Assert.Equal(new[] { "WriteFile" }, GrantedKinds(host, threadId));

        var readme = Path.Combine(workspace, "README.md");
        var firstWrite = File.ReadAllText(readme);
        Assert.Equal("janus-0.1" + Environment.NewLine, firstWrite);
        Assert.True(host.TryStartTurn(threadId, "edit readme again", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write") || HasApprovalKind(host, threadId, "RunCommand"));

        Assert.False(HasApprovalKind(host, threadId, "Write"));
        Assert.True(HasApprovalKind(host, threadId, "RunCommand"));
        Assert.Equal(firstWrite + "janus-0.1" + Environment.NewLine, File.ReadAllText(readme));
    }

    [Fact]
    public async Task NewSessionStillRequiresWriteApproval()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-grant-new-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var first = host.CreateSession("First", workspace);
        Assert.True(host.TryStartTurn(first, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, first, "Write"));
        Assert.True(host.ResolveApproval(first, FindApproval(host, first, "Write"), ApprovalDecision.AcceptForSession));
        await WaitFor(() => HasApprovalKind(host, first, "RunCommand"));
        Assert.True(host.Interrupt(first, out _));
        await WaitFor(() => host.FindActiveTurn(first) is null);

        var second = host.CreateSession("Second", workspace);
        Assert.True(host.TryStartTurn(second, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, second, "Write") || HasApprovalKind(host, second, "RunCommand"));
        Assert.True(HasApprovalKind(host, second, "Write"));
        Assert.Empty(GrantedKinds(host, second));
    }

    [Fact]
    public async Task ResumeKeepsSessionGrant()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-grant-resume-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;

        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            threadId = host.CreateSession("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), ApprovalDecision.AcceptForSession));
            await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), ApprovalDecision.Accept));
            await WaitFor(() => host.FindActiveTurn(threadId) is null);
            Assert.Equal(new[] { "WriteFile" }, GrantedKinds(host, threadId));
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal(new[] { "WriteFile" }, GrantedKinds(resumed, threadId));
        Assert.True(resumed.TryStartTurn(threadId, "edit readme again", out _));
        await WaitFor(() => HasApprovalKind(resumed, threadId, "Write") || HasApprovalKind(resumed, threadId, "RunCommand"));
        Assert.False(HasApprovalKind(resumed, threadId, "Write"));
        Assert.True(HasApprovalKind(resumed, threadId, "RunCommand"));
    }

    [Fact]
    public async Task LateAcceptForSessionDoesNotGrant()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-grant-late-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        var approvalId = FindApproval(host, threadId, "Write");
        Assert.True(host.ResolveApproval(threadId, approvalId, ApprovalDecision.Accept));
        await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), ApprovalDecision.Accept));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);

        var before = SnapshotItems(host.FindSession(threadId)!.Turns[0]);
        Assert.False(host.ResolveApproval(threadId, approvalId, ApprovalDecision.AcceptForSession));
        Assert.Contains(approvalId, host.DiscardedApprovals);
        Assert.Equal(before, SnapshotItems(host.FindSession(threadId)!.Turns[0]));
        Assert.Empty(GrantedKinds(host, threadId));
    }

    [Fact]
    public async Task AbortedTurnAcceptForSessionDoesNotGrant()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-grant-abort-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        var approvalId = FindApproval(host, threadId, "Write");

        Assert.True(host.Interrupt(threadId, out _));
        await WaitFor(() => host.FindSession(threadId)!.Turns[0].Status.IsAborted);

        var before = SnapshotItems(host.FindSession(threadId)!.Turns[0]);
        Assert.False(host.ResolveApproval(threadId, approvalId, ApprovalDecision.AcceptForSession));
        Assert.Contains(approvalId, host.DiscardedApprovals);
        Assert.Equal(before, SnapshotItems(host.FindSession(threadId)!.Turns[0]));
        Assert.Empty(GrantedKinds(host, threadId));
        Assert.True(host.FindSession(threadId)!.Turns[0].Status.IsAborted);
    }

    [Fact]
    public async Task AcceptForSessionIsPersistedEvenIfTurnAbortsAfterwards()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-grant-persist-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        string threadId;
        await using (var host = new JanusHost(data, new HangAfterApprovalEngine()))
        {
            threadId = host.CreateSession("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
            await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
            Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "Write"), ApprovalDecision.AcceptForSession));
            Assert.Equal(new[] { "WriteFile" }, GrantedKinds(host, threadId));

            Assert.True(host.Interrupt(threadId, out _));
            await WaitFor(() => host.FindSession(threadId)!.Turns[0].Status.IsAborted);
            Assert.Equal(new[] { "WriteFile" }, GrantedKinds(host, threadId));
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal(new[] { "WriteFile" }, GrantedKinds(resumed, threadId));
        Assert.True(resumed.TryStartTurn(threadId, "edit readme again", out _));
        await WaitFor(() => HasApprovalKind(resumed, threadId, "Write") || HasApprovalKind(resumed, threadId, "RunCommand"));
        Assert.False(HasApprovalKind(resumed, threadId, "Write"));
        Assert.True(HasApprovalKind(resumed, threadId, "RunCommand"));
    }

    private static string[] GrantedKinds(JanusHost host, string threadId) =>
        [.. SessionGrants.live(host.FindSession(threadId)!)];

    private static string SnapshotItems(Turn turn) =>
        string.Join("|", turn.Items.Select(item => item.ToString()));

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

            await Task.Delay(30);
        }
    }

    private sealed class HangAfterApprovalEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = mailbox;
            yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
            var approvalId = request.TurnId + ":write";
            yield return new ApprovalRequestedEvent(
                request.SessionId,
                request.TurnId,
                approvalId,
                approvalId,
                ApprovalKind.WriteFile,
                "Write README.md");

            var canceled = false;
            try
            {
                _ = await approvals.WaitAsync(request.SessionId, ApprovalKind.WriteFile, approvalId, cancellationToken);
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }

            if (canceled)
            {
                yield return new TurnAbortedEvent(request.SessionId, request.TurnId);
            }
        }
    }
}
