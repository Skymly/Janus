using Janus.Ahp;
using Janus.Runtime;
using Microsoft.Extensions.AI;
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
        Assert.Equal(ThreadInputStatus.Pending, Assert.Single(host.FindThread(threadId)!.Inputs).Status);
        engine.Release.TrySetResult(true);

        await HostTurns.WaitFor(() => !host.IsTurnActive(threadId));
        var thread = host.FindThread(threadId)!;
        Assert.Single(thread.Inputs);
        Assert.Equal(ThreadInputStatus.Delivered, thread.Inputs[0].Status);
        Assert.Single(thread.Turns[0].Items.OfType<Item.UserMessage>(),
            message => message.text == "focus on the failing test");
        Assert.Equal(["focus on the failing test"], engine.ConsumedSteers);
    }

    [Fact]
    public async Task QueuedIdentitySurvivesIdleAndRestart()
    {
        using var files = new KnowledgeFixture();
        var engine = new CompletionWindowEngine();
        string id;
        await using (var host = new JanusHost(files.Data, engine))
        {
            id = host.CreateThread("Test",files.Workspace);
            Assert.True(host.QueueTurn(id,"first",out _,"idle-id"));
            Assert.True(host.QueueTurn(id,"repeat",out _,"stable"));
            Assert.True(host.QueueTurn(id,"repeat",out _,"stable"));
            engine.Release.TrySetResult(true);
            await HostTurns.WaitFor(() => host.FindThread(id)!.Turns.Length == 2 && !host.IsTurnActive(id));
            Assert.True(host.QueueTurn(id,"repeat",out _,"stable"));
            Assert.False(host.QueueTurn(id,"changed",out _,"stable"));
            Assert.Equal(2,host.FindThread(id)!.Turns.Length);
        }
        await using var resumed = new JanusHost(files.Data,engine);
        Assert.True(resumed.QueueTurn(id,"first",out _,"idle-id"));
        Assert.False(resumed.QueueTurn(id,"changed",out _,"idle-id"));
        Assert.Equal(2,resumed.FindThread(id)!.Turns.Length);
        Assert.All(resumed.FindThread(id)!.Inputs,input => Assert.Equal(ThreadInputStatus.Delivered,input.Status));
    }

    [Fact]
    public async Task RestartAfterQueuedStartNeverRepeatsThatInput()
    {
        using var files = new KnowledgeFixture();
        using (var log = new RolloutStore(Path.Combine(files.Data,"rollout.jsonl")))
        {
            log.Append(AhpAction.NewThreadCreated("t","Test",files.Workspace,"coding"));
            foreach (var id in new[] { "begun", "still-pending" })
                log.Append(AhpAction.NewThreadInputSubmitted("t",id,ThreadInputKind.Queue,"same text",null));
            log.Append(ActionMapper.StartTurn("t","started","same text",inputId:"begun"));
        }
        var engine = new CompletionWindowEngine();
        engine.Release.SetResult(true);
        await using var host = new JanusHost(files.Data, engine);
        await HostTurns.WaitFor(() => !host.IsTurnActive("t") && host.FindThread("t")!.QueuedText.IsEmpty);
        var thread = host.FindThread("t")!;
        Assert.Equal(2,thread.Turns.Length);
        Assert.True(thread.Turns[0].Status.IsAborted);
        Assert.True(thread.Turns[1].Status.IsCompleted);
        Assert.All(thread.Inputs, input => Assert.Equal(ThreadInputStatus.Delivered,input.Status));
    }

    [Theory]
    [InlineData("IT")]
    [InlineData("TI")]
    [InlineData("II")]
    [InlineData("ITITI")]
    [InlineData("TTT")]
    public async Task RestartCancelsEveryMissingImageAndContinuesTextInOrder(string inputs)
    {
        using var files = new KnowledgeFixture();
        using (var log = new RolloutStore(Path.Combine(files.Data,"rollout.jsonl")))
        {
            log.Append(AhpAction.NewThreadCreated("t","Test",files.Workspace,"coding"));
            for (var i=0; i<inputs.Length; i++)
                log.Append(AhpAction.NewThreadInputSubmitted("t",$"id{i}",ThreadInputKind.Queue,$"{inputs[i]}{i}",
                    inputs[i]=='I' ? FSharpOption<string>.Some($"media{i}") : null));
        }
        var engine = new CompletionWindowEngine();
        engine.Release.SetResult(true);
        await using var host = new JanusHost(files.Data, engine);
        await HostTurns.WaitFor(() => !host.IsTurnActive("t") && host.FindThread("t")!.QueuedText.IsEmpty);
        var thread = host.FindThread("t")!;
        Assert.All(thread.Inputs, input => Assert.Equal(input.MediaIdOrNull == null
            ? ThreadInputStatus.Delivered : ThreadInputStatus.Cancelled, input.Status));
        Assert.Equal(inputs.Select((c,i)=> $"{c}{i}").Where(s=>s.StartsWith('T')),
            thread.Turns.Select(t=>t.Items.OfType<Item.UserMessage>().First().text));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownDoesNotStartOrDiscardQueuedText(bool receipt)
    {
        using var files = new KnowledgeFixture();
        var engine = new CompletionWindowEngine();
        string id;
        using var source = new PromptSource((_,_)=>{});
        await using (var host = new JanusHost(files.Data,engine))
        {
            id = host.CreateThread("Test",files.Workspace);
            Assert.True(host.TryStartTurn(id,"first",out _));
            await engine.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(host.QueueTurn(id,"next",out _));
            if (receipt) Assert.True(host.TrySubmitPrompt(id,"last",null,Guid.NewGuid(),source,out _));
        }
        var replay = new CompletionWindowEngine();
        replay.Release.SetResult(true);
        await using var resumed = new JanusHost(files.Data,replay);
        await HostTurns.WaitFor(() => !resumed.IsTurnActive(id) && resumed.FindThread(id)!.QueuedText.IsEmpty);
        var turns = resumed.FindThread(id)!.Turns;
        Assert.Equal(receipt ? 3 : 2,turns.Length);
        Assert.True(turns[0].Status.IsAborted);
        Assert.All(turns.Skip(1), t=>Assert.True(t.Status.IsCompleted));
    }

    [Fact]
    public async Task LateSteerReachesAnotherModelSampleBeforeCompletion()
    {
        using var files = new KnowledgeFixture();
        var model = new LateModel();
        await using var host = new JanusHost(files.Data,new CodingLiteTurnEngine(model));
        var id = host.CreateThread("Test",files.Workspace);
        Assert.True(host.TryStartTurn(id,"initial",out _));
        await model.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(host.Steer(id,"use local fonts",out _,"late"));
        Assert.Equal(ThreadInputStatus.Pending,Assert.Single(host.FindThread(id)!.Inputs).Status);
        model.Release.SetResult();
        await HostTurns.WaitFor(() => !host.IsTurnActive(id));
        Assert.Equal(2, model.Samples.Count);
        Assert.Contains(model.Samples[1], m=>m.Role==ChatRole.User && m.Text=="use local fonts");
        Assert.True(Assert.Single(host.FindThread(id)!.Turns).Status.IsCompleted);
        Assert.Equal(ThreadInputStatus.Delivered,Assert.Single(host.FindThread(id)!.Inputs).Status);
    }

    private sealed class LateModel : IChatClient
    {
        internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<ChatMessage[]> Samples { get; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Samples.Add(messages.ToArray());
            Ready.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            yield return new(ChatRole.Assistant,"answer");
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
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
