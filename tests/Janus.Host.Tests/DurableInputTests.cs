using Janus.Ahp;
using Janus.Runtime;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public sealed class DurableInputTests
{
    [Fact]
    public void SubmissionIsIdempotentAndDeliveryIsReplaySafe()
    {
        var session = Reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "Demo", "ws", "coding"));
        var submitted = AhpAction.NewThreadInputSubmitted(
            "t1",
            "input-1",
            ThreadInputKind.Queue,
            "queued prompt",
            FSharpOption<string>.None);

        session = Reduce(session, submitted);
        session = Reduce(session, submitted);

        var thread = session.TryThreadOrNull("t1")!;
        Assert.Single(thread.Inputs);
        Assert.Equal("input-1", thread.Inputs[0].Id);
        Assert.Equal(ThreadInputStatus.Pending, thread.Inputs[0].Status);
        Assert.Equal("queued prompt", thread.QueuedTextOrNull);

        var delivered = AhpAction.NewThreadInputDelivered("t1", "input-1");
        session = Reduce(session, delivered);
        session = Reduce(session, delivered);

        thread = session.TryThreadOrNull("t1")!;
        Assert.Equal(ThreadInputStatus.Delivered, thread.Inputs[0].Status);
        Assert.Null(thread.QueuedTextOrNull);
    }

    [Fact]
    public void SteerInputDoesNotBecomeQueuedText()
    {
        var session = Reduce(
            SessionModule.empty,
            AhpAction.NewThreadCreated("t1", "Demo", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn-1", "hello"));

        session = Reduce(session, AhpAction.NewThreadInputSubmitted(
            "t1",
            "steer-1",
            ThreadInputKind.Steer,
            "focus on the failing test",
            FSharpOption<string>.None));

        var thread = session.TryThreadOrNull("t1")!;
        Assert.Single(thread.Inputs);
        Assert.Equal(ThreadInputKind.Steer, thread.Inputs[0].Kind);
        Assert.Null(thread.QueuedTextOrNull);
    }

    [Fact]
    public void CancellationIsIdempotentAndCannotResurrectInput()
    {
        var session = Reduce(
            SessionModule.empty,
            AhpAction.NewThreadCreated("t1", "Demo", "ws", "coding"),
            AhpAction.NewThreadInputSubmitted(
                "t1",
                "queue-1",
                ThreadInputKind.Queue,
                "discard me",
                FSharpOption<string>.Some("media-1")));

        var cancelled = AhpAction.NewThreadInputCancelled("t1", "queue-1");
        session = Reduce(session, cancelled, cancelled, AhpAction.NewThreadInputDelivered("t1", "queue-1"));

        var input = session.TryThreadOrNull("t1")!.Inputs[0];
        Assert.Equal(ThreadInputStatus.Cancelled, input.Status);
        Assert.Null(session.TryThreadOrNull("t1")!.QueuedTextOrNull);
    }

    [Fact]
    public async Task HostSteerUsesStableIdDuringTurnCompletionWindow()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-steer-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        var engine = new CompletionWindowEngine();
        await using var host = new JanusHost(data, engine);
        var threadId = host.CreateThread("Demo", workspace);

        Assert.True(host.TryStartTurn(threadId, "initial", out _));
        await engine.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(host.Steer(threadId, "focus on the failing test", out _, "steer-1"));
        Assert.True(host.Steer(threadId, "focus on the failing test", out _, "steer-1"));
        engine.Release.TrySetResult(true);

        await HostTurns.WaitFor(() => !host.IsTurnActive(threadId));
        var thread = host.FindThread(threadId)!;
        Assert.Single(thread.Inputs);
        Assert.Equal(ThreadInputStatus.Delivered, thread.Inputs[0].Status);
        Assert.Single(thread.Turns[0].Items.OfType<Item.UserMessage>(),
            message => message.text == "focus on the failing test");
        Assert.Equal(["focus on the failing test"], engine.ConsumedSteers);
    }

    private static Session Reduce(Session session, params AhpAction[] actions)
    {
        foreach (var action in actions)
        {
            var result = Reducer.reduce(session, action);
            if (result.IsError)
            {
                throw new InvalidOperationException(result.ErrorValue.ToString());
            }

            session = result.ResultValue;
        }

        return session;
    }

    private sealed class CompletionWindowEngine : ITurnEngine
    {
        public TaskCompletionSource<bool> Ready { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> ConsumedSteers { get; } = [];

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
            yield return new AgentMessageEvent(request.ThreadId, request.TurnId, request.TurnId + ":agent", "final text");
            Ready.TrySetResult(true);
            await Release.Task.WaitAsync(cancellationToken);
            ConsumedSteers.AddRange(mailbox.Drain());
            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
        }
    }
}
