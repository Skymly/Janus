using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class HostQueueTests
{
    [Fact]
    public async Task QueueDuringTurnDoesNotStartSecondTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));

        Assert.True(host.QueueTurn(threadId, "remember janus-0.8, do not write a file", out _));
        var thread = host.FindThread(threadId)!;
        Assert.Equal(1, thread.Turns.Length);
        Assert.Equal("remember janus-0.8, do not write a file", thread.QueuedTextOrNull);
        Assert.True(host.QueueTurn(threadId, "second queue", out _));
        Assert.Equal(2, host.FindThread(threadId)!.QueuedText.Length);
        Assert.Equal("second queue", host.FindThread(threadId)!.QueuedText[1]);
        Assert.Equal(1, host.FindThread(threadId)!.Turns.Length);
    }

    [Fact]
    public async Task CompletedTurnConsumesQueue()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-go-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
        Assert.True(host.QueueTurn(threadId, "remember janus-0.8, do not write a file", out _));
        Assert.True(host.Steer(threadId, "also mention CHANGELOG", out _));
        Assert.True(host.ResolveApproval(threadId, HostTurns.FindWrite(host, threadId), true));
        await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId) || host.FindThread(threadId)!.Turns.Length == 2);
        if (HostTurns.HasCommand(host, threadId))
        {
            Assert.True(host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true));
        }

        await HostTurns.WaitFor(() => host.FindThread(threadId)!.Turns.Length == 2 && host.FindThread(threadId)!.QueuedTextOrNull is null);
        var second = host.FindThread(threadId)!.Turns[1];
        var user = second.Items.OfType<Item.UserMessage>().First();
        Assert.Contains("janus-0.8", user.text);
    }

    [Fact]
    public async Task InterruptClearsQueueWithoutStarting()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-int-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
        Assert.True(host.QueueTurn(threadId, "remember janus-0.8", out _));
        Assert.True(host.Interrupt(threadId, out _));
        await HostTurns.WaitFor(() => host.FindThread(threadId)!.Turns[0].Status.IsAborted);
        Assert.Equal(1, host.FindThread(threadId)!.Turns.Length);
        Assert.Null(host.FindThread(threadId)!.QueuedTextOrNull);
    }

    [Fact]
    public async Task QueueWithoutActiveTurnStarts()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-idle-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        var threadId = host.CreateThread("Demo", workspace);
        Assert.True(host.QueueTurn(threadId, "edit readme", out _));
        Assert.NotNull(host.FindActiveTurn(threadId));
        Assert.Null(host.FindThread(threadId)!.QueuedTextOrNull);
    }

    [Fact]
    public async Task QueuedTextIsVisibleToBothInProcessClients()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-fanout-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        using var pair = new DualClient(host);
        var threadId = pair.A.CreateThread("Demo", workspace);
        Assert.True(pair.A.TryStartTurn(threadId, "edit readme", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
        Assert.True(pair.A.QueueTurn(threadId, "remember janus-0.18", out _));
        Assert.Equal("remember janus-0.18", pair.A.FindThread(threadId)!.QueuedTextOrNull);
        pair.AssertSame(threadId, thread => thread.QueuedTextOrNull);
        Assert.Equal(1, pair.A.FindThread(threadId)!.Turns.Length);
        Assert.Equal(1, pair.B.FindThread(threadId)!.Turns.Length);
    }

    [Fact]
    public async Task DualClientSeesQueueThenConsumedTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-dual-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        using var a = host.Subscribe();
        using var b = host.Subscribe();
        var threadId = a.CreateThread("Demo", workspace);
        Assert.True(a.TryStartTurn(threadId, "edit readme", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
        Assert.True(a.QueueTurn(threadId, "remember janus-0.8, do not write a file", out _));

        Assert.Equal("remember janus-0.8, do not write a file", b.FindThread(threadId)!.QueuedTextOrNull);
        Assert.Equal(1, a.FindThread(threadId)!.Turns.Length);
        Assert.Equal(1, b.FindThread(threadId)!.Turns.Length);
        Assert.DoesNotContain(
            b.FindThread(threadId)!.Turns[0].Items,
            item => item is Item.UserMessage message && message.text.Contains("janus-0.8") && b.FindThread(threadId)!.Turns.Length == 1);

        Assert.True(host.ResolveApproval(threadId, HostTurns.FindWrite(host, threadId), true));
        await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId) || host.FindThread(threadId)!.Turns.Length == 2);
        if (HostTurns.HasCommand(host, threadId))
        {
            Assert.True(host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true));
        }

        await HostTurns.WaitFor(() =>
            a.FindThread(threadId)!.Turns.Length == 2
            && b.FindThread(threadId)!.Turns.Length == 2
            && a.FindThread(threadId)!.QueuedTextOrNull is null);

        var userA = a.FindThread(threadId)!.Turns[1].Items.OfType<Item.UserMessage>().First();
        var userB = b.FindThread(threadId)!.Turns[1].Items.OfType<Item.UserMessage>().First();
        Assert.Contains("janus-0.8", userA.text);
        Assert.Equal(userA.text, userB.text);
    }

    [Fact]
    public async Task ResumeAfterConsumeKeepsBothTurnsAndEmptyQueue()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-replay-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        string threadId;
        await using (var host = new JanusHost(data, new ScriptedTurnEngine()))
        {
            threadId = host.CreateThread("Demo", workspace);
            Assert.True(host.TryStartTurn(threadId, "edit readme", out _));
            await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
            Assert.True(host.QueueTurn(threadId, "remember janus-0.8, do not write a file", out _));
            Assert.True(host.ResolveApproval(threadId, HostTurns.FindWrite(host, threadId), true));
            await HostTurns.WaitFor(() => HostTurns.HasCommand(host, threadId) || host.FindThread(threadId)!.Turns.Length == 2);
            if (HostTurns.HasCommand(host, threadId))
            {
                Assert.True(host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true));
            }

            await HostTurns.WaitFor(() => host.FindThread(threadId)!.Turns.Length == 2 && host.FindThread(threadId)!.QueuedTextOrNull is null);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        var thread = resumed.FindThread(threadId)!;
        Assert.Equal(2, thread.Turns.Length);
        Assert.Null(thread.QueuedTextOrNull);
        Assert.Contains("janus-0.8", thread.Turns[1].Items.OfType<Item.UserMessage>().First().text);
        Assert.DoesNotContain(thread.Turns[0].Items.OfType<Item.UserMessage>(), message => message.text.Contains("janus-0.8"));
    }

    [Fact]
    public async Task TwoQueuedPromptsRunFifo()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-fifo-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        using var pair = new DualClient(host);
        var threadId = pair.A.CreateThread("Demo", workspace);
        Assert.True(pair.A.TryStartTurn(threadId, "edit readme", out _));
        await HostTurns.WaitFor(() => HostTurns.HasWrite(host, threadId));
        Assert.True(pair.A.QueueTurn(threadId, "queue-one", out _));
        Assert.True(pair.A.QueueTurn(threadId, "queue-two", out _));
        Assert.Equal(2, pair.A.FindThread(threadId)!.QueuedText.Length);
        pair.AssertSame(threadId, thread => thread.QueuedText.Length);
        await HostTurns.WaitFor(() =>
        {
            if (HostTurns.HasWrite(host, threadId))
            {
                host.ResolveApproval(threadId, HostTurns.FindWrite(host, threadId), true);
            }

            if (HostTurns.HasCommand(host, threadId))
            {
                host.ResolveApproval(threadId, HostTurns.FindCommand(host, threadId), true);
            }

            return pair.A.FindThread(threadId)!.Turns.Length == 3
                && pair.A.FindThread(threadId)!.QueuedTextOrNull is null;
        });
        var turns = pair.A.FindThread(threadId)!.Turns;
        Assert.Contains("queue-one", turns[1].Items.OfType<Item.UserMessage>().First().text);
        Assert.Contains("queue-two", turns[2].Items.OfType<Item.UserMessage>().First().text);
        pair.AssertSame(threadId, thread => thread.Turns.Length);
    }

    [Fact]
    public async Task RestartResumesDurableQueueAfterAbortingLeftoverTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-queue-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var rollout = Path.Combine(data, "rollout.jsonl");
        using (var store = new RolloutStore(rollout))
        {
            store.Append(AhpAction.NewThreadCreated("t1", "Demo", data, "ask"));
            store.Append(AhpAction.NewTurnStarted("t1", "turn-1", "first"));
            store.Append(AhpAction.NewThreadInputSubmitted(
                "t1",
                "queue-1",
                ThreadInputKind.Queue,
                "resume this prompt",
                Microsoft.FSharp.Core.FSharpOption<string>.None));
        }

        await using var host = new JanusHost(data, new ScriptedTurnEngine());
        await HostTurns.WaitFor(() =>
            host.FindThread("t1")!.Turns.Length == 2
            && host.FindThread("t1")!.Inputs[0].Status == ThreadInputStatus.Delivered);

        var thread = host.FindThread("t1")!;
        Assert.True(thread.Turns[0].Status.IsAborted);
        Assert.Contains("resume this prompt", thread.Turns[1].Items.OfType<Item.UserMessage>().First().text);
        Assert.Null(thread.QueuedTextOrNull);
    }
}
