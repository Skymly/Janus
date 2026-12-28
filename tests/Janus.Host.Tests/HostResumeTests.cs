using Janus.Ahp;
using Janus.Host;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class HostResumeTests
{
    [Fact]
    public void AbortLeftoversPreservesQueueAndAbortsActiveTurn()
    {
        var session = Unwrap(Reducer.reduce(HostStateModule.empty, AhpAction.NewSessionCreated("t1", "A", "ws", "coding")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewSessionPromptQueued("t1", "queued next")));

        var extras = HostResume.AbortLeftovers(session);
        Assert.Single(extras);
        var aborted = Assert.IsType<AhpAction.TurnAborted>(extras[0]);
        Assert.Equal("leftover", aborted.error);

        var resumed = extras.Aggregate(session, (current, action) => Unwrap(Reducer.reduce(current, action)));
        Assert.True(resumed.TrySessionOrNull("t1")!.Turns[0].Status.IsAborted);
        Assert.Equal("leftover", resumed.TrySessionOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Equal("queued next", resumed.TrySessionOrNull("t1")!.QueuedTextOrNull);
        Assert.Equal(1, resumed.TrySessionOrNull("t1")!.Turns.Length);
    }

    [Fact]
    public void ReplayThenAbortLeftoversMatchesHostResume()
    {
        var rollout = new[]
        {
            AhpAction.NewSessionCreated("t1", "A", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello")
        };
        var session = HostResume.Replay(rollout);
        Assert.NotNull(session.TrySessionOrNull("t1")!.ActiveTurnOrNull);
        foreach (var action in HostResume.AbortLeftovers(session))
        {
            session = Unwrap(Reducer.reduce(session, action));
        }

        Assert.True(session.TrySessionOrNull("t1")!.Turns[0].Status.IsAborted);
        Assert.Equal("leftover", session.TrySessionOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Null(session.TrySessionOrNull("t1")!.ActiveTurnOrNull);
    }

    private static HostState Unwrap(Microsoft.FSharp.Core.FSharpResult<HostState, ReduceError> result)
    {
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorValue.ToString());
        }

        return result.ResultValue;
    }
}
