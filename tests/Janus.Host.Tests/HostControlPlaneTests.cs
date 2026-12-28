using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class HostControlPlaneTests
{
    [Fact]
    public async Task SteerAndInterruptFailWhenNoActiveTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-control-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);

        Assert.False(host.Steer(threadId, "follow up", out var steerError));
        Assert.False(string.IsNullOrWhiteSpace(steerError));
        Assert.False(host.Interrupt(threadId, out var interruptError));
        Assert.False(string.IsNullOrWhiteSpace(interruptError));
        Assert.Null(host.FindActiveTurn(threadId));
    }

    [Fact]
    public async Task SteerAppendsUserMessageToCurrentTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-steer-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));

        var turnId = host.FindActiveTurn(threadId)!.Id;
        Assert.False(host.TryStartTurn(threadId, "another turn", out var startError));
        Assert.Contains("progress", startError, StringComparison.OrdinalIgnoreCase);

        Assert.True(host.Steer(threadId, "change CHANGELOG instead", out _));

        var thread = host.FindSession(threadId)!;
        Assert.Equal(1, thread.Turns.Length);
        var turn = thread.Turns[0];
        Assert.Equal(turnId, turn.Id);
        var userTexts = UserTexts(turn).ToList();
        Assert.Equal(2, userTexts.Count);
        Assert.Equal("edit readme", userTexts[0]);
        Assert.Equal("change CHANGELOG instead", userTexts[1]);
    }

    [Fact]
    public async Task InterruptAbortsTurnAndDiscardsLateApproval()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-abort-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        var approvalId = FindApproval(host, threadId, "Write");

        Assert.True(host.Interrupt(threadId, out _));
        await WaitFor(() =>
        {
            var current = host.FindSession(threadId);
            return current is not null
                && current.Turns.Length == 1
                && current.Turns[0].Status.IsAborted;
        });

        var before = SnapshotItems(host.FindSession(threadId)!.Turns[0]);
        Assert.False(host.ResolveApproval(threadId, approvalId, true));
        Assert.Contains(approvalId, host.DiscardedApprovals);
        Assert.Equal(before, SnapshotItems(host.FindSession(threadId)!.Turns[0]));
        Assert.True(host.FindSession(threadId)!.Turns[0].Status.IsAborted);
        Assert.Equal("interrupted", host.FindSession(threadId)!.Turns[0].ErrorOrNull);
        Assert.Null(host.FindActiveTurn(threadId));
    }

    [Fact]
    public async Task InterruptAbortedErrorFansOutToBothInProcessClients()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-abort-fanout-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var threadId = a.CreateSession("Demo", workspace);
        Assert.True(a.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "Write"));
        Assert.True(a.Interrupt(threadId, out _));
        await WaitFor(() =>
        {
            var current = a.FindSession(threadId);
            return current is not null
                && current.Turns.Length == 1
                && current.Turns[0].Status.IsAborted;
        });

        Assert.Equal("interrupted", a.FindSession(threadId)!.Turns[0].ErrorOrNull);
        Assert.Equal(a.FindSession(threadId)!.Turns[0].ErrorOrNull, b.FindSession(threadId)!.Turns[0].ErrorOrNull);
        Assert.Null(a.FindActiveTurn(threadId));
        Assert.Null(b.FindActiveTurn(threadId));
    }

    [Fact]
    public async Task LateCompletedFromPreviousTurnDoesNotDropCurrentSession()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-stale-terminal-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var engine = new LatePreviousTerminalEngine();

        await using var host = new JanusHost(data, engine);
        var abortedApplied = false;
        host.ActionApplied += (_, action) =>
        {
            if (action.IsTurnAborted)
            {
                abortedApplied = true;
            }
        };
        var threadId = host.CreateSession("Demo", workspace);

        Assert.True(host.TryStartTurn(threadId, "first", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
        var firstTurnId = host.FindSession(threadId)!.Turns[0].Id;
        Assert.True(host.FindSession(threadId)!.Turns[0].Status.IsCompleted);

        Assert.True(host.TryStartTurn(threadId, "second", out _));
        await WaitFor(() => host.FindActiveTurn(threadId) is not null);
        var currentTurnId = host.FindActiveTurn(threadId)!.Id;
        Assert.NotEqual(firstTurnId, currentTurnId);

        engine.ReleaseLateTerminal.TrySetResult();
        await engine.LateTerminalObserved.Task.WaitAsync(TimeSpan.FromSeconds(8));

        var thread = host.FindSession(threadId)!;
        Assert.Equal(2, thread.Turns.Length);
        Assert.True(thread.Turns[0].Status.IsCompleted);
        Assert.Equal(firstTurnId, thread.Turns[0].Id);
        Assert.True(thread.Turns[1].Status.IsInProgress);
        Assert.Equal(currentTurnId, thread.Turns[1].Id);
        Assert.NotNull(host.FindActiveTurn(threadId));
        Assert.Equal(currentTurnId, host.FindActiveTurn(threadId)!.Id);
        Assert.True(thread.Turns[1].Items[0].IsUserMessage);

        Assert.True(host.Interrupt(threadId, out var error));
        Assert.True(string.IsNullOrWhiteSpace(error));
        await WaitFor(() => abortedApplied);

        Assert.Null(host.FindActiveTurn(threadId));
        Assert.True(host.FindSession(threadId)!.Turns[0].Status.IsCompleted);
        Assert.True(host.FindSession(threadId)!.Turns[1].Status.IsAborted);
        Assert.True(abortedApplied);
    }

    [Fact]
    public async Task InterruptExitsRunningCommandProcess()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-cmd-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var pidPath = Path.Combine(workspace, "pid.txt");

        await using var host = new JanusHost(data, new CodingLiteTurnEngine(new SleepCommandChatClient()));
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "sleep", out _));
        await WaitFor(() => HasApprovalKind(host, threadId, "RunCommand"));
        Assert.True(host.ResolveApproval(threadId, FindApproval(host, threadId, "RunCommand"), true));
        // File publication and release of the rename handle can be observed separately on Windows.
        var pid = 0;
        await WaitFor(() =>
        {
            try { return File.Exists(pidPath) && int.TryParse(File.ReadAllText(pidPath).Trim(), out pid) && pid > 0; }
            catch (IOException) { return false; }
        });
        Assert.True(ProcessIsRunning(pid));
        Assert.True(host.Interrupt(threadId, out _));
        await WaitFor(() => host.FindSession(threadId)!.Turns[0].Status.IsAborted);
        await WaitFor(() => !ProcessIsRunning(pid));
    }

    private static bool ProcessIsRunning(int pid)
    {
        try
        {
            var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string SnapshotItems(Turn turn) =>
        string.Join("|", turn.Items.Select(item => item.ToString()));

    private static IEnumerable<string> UserTexts(Turn turn)
    {
        foreach (var item in turn.Items)
        {
            if (item is Item.UserMessage user)
            {
                yield return user.text;
            }
        }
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

            await Task.Delay(30);
        }
    }

    private sealed class LatePreviousTerminalEngine : ITurnEngine
    {
        private string? _previousTurnId;

        public TaskCompletionSource ReleaseLateTerminal { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource LateTerminalObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = approvals;
            _ = mailbox;

            if (_previousTurnId is null)
            {
                _previousTurnId = request.TurnId;
                yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
                yield return new AgentMessageEvent(
                    request.SessionId,
                    request.TurnId,
                    request.TurnId + ":agent",
                    "ok: " + request.UserText);
                yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                yield break;
            }

            await ReleaseLateTerminal.Task.WaitAsync(cancellationToken);
            yield return new TurnCompletedEvent(request.SessionId, _previousTurnId);
            LateTerminalObserved.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }

            yield return new TurnAbortedEvent(request.SessionId, request.TurnId);
        }
    }

    private sealed class SleepCommandChatClient : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("scripted");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(messages, options).ToList())]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(messages, options))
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

        private static IEnumerable<AIContent> Collect(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            if (messages.Any(message => message.Role == ChatRole.Tool))
            {
                yield return new TextContent("command finished");
                yield break;
            }

            var name = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n.Contains("Run", StringComparison.OrdinalIgnoreCase))
                ?? "RunCommandAsync";

            yield return new FunctionCallContent(
                "call-sleep",
                name,
                new Dictionary<string, object?>
                {
                    ["command"] = OperatingSystem.IsWindows()
                        ? "powershell -NoProfile -Command \"Set-Content -Path pid.pending -Value $PID; Move-Item -LiteralPath pid.pending -Destination pid.txt; Start-Sleep -Seconds 60\""
                        : "echo $$ > pid.pending && mv pid.pending pid.txt && sleep 60"
                });
        }
    }
}
