using Janus.Ahp;
using Janus.Host;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class HostResumeTests
{
    [Fact]
    public void AbortLeftoversClearsQueueAndAbortsActiveTurn()
    {
        var session = Unwrap(Reducer.reduce(SessionModule.empty, AhpAction.NewThreadCreated("t1", "A", "ws", "coding")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewTurnStarted("t1", "turn1", "hello")));
        session = Unwrap(Reducer.reduce(session, AhpAction.NewThreadPromptQueued("t1", "queued next")));

        var extras = HostResume.AbortLeftovers(session);
        Assert.Equal(2, extras.Count);
        Assert.True(extras[0].IsThreadPromptCleared);
        var aborted = Assert.IsType<AhpAction.TurnAborted>(extras[1]);
        Assert.Equal("leftover", aborted.error);

        var resumed = extras.Aggregate(session, (current, action) => Unwrap(Reducer.reduce(current, action)));
        Assert.True(resumed.TryThreadOrNull("t1")!.Turns[0].Status.IsAborted);
        Assert.Equal("leftover", resumed.TryThreadOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Null(resumed.TryThreadOrNull("t1")!.QueuedTextOrNull);
        Assert.Equal(1, resumed.TryThreadOrNull("t1")!.Turns.Length);
    }

    [Fact]
    public void ReplayThenAbortLeftoversMatchesHostResume()
    {
        var rollout = new[]
        {
            AhpAction.NewThreadCreated("t1", "A", "ws", "coding"),
            AhpAction.NewTurnStarted("t1", "turn1", "hello")
        };
        var session = HostResume.Replay(rollout);
        Assert.NotNull(session.TryThreadOrNull("t1")!.ActiveTurnOrNull);
        foreach (var action in HostResume.AbortLeftovers(session))
        {
            session = Unwrap(Reducer.reduce(session, action));
        }

        Assert.True(session.TryThreadOrNull("t1")!.Turns[0].Status.IsAborted);
        Assert.Equal("leftover", session.TryThreadOrNull("t1")!.Turns[0].ErrorOrNull);
        Assert.Null(session.TryThreadOrNull("t1")!.ActiveTurnOrNull);
    }

    private static Session Unwrap(Microsoft.FSharp.Core.FSharpResult<Session, ReduceError> result)
    {
        if (result.IsError)
        {
            throw new InvalidOperationException(result.ErrorValue.ToString());
        }

        return result.ResultValue;
    }
}
