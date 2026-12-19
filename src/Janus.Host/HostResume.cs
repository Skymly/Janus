using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal static class HostResume
{
    public static Session Replay(IEnumerable<AhpAction> actions) =>
        Reducer.replay(ListModule.OfSeq(actions));

    public static Session ReplayStamped(IEnumerable<(AhpAction Action, long? TimestampUtc)> entries, Action<AhpAction>? observe = null)
    {
        var session = Reducer.replay(ListModule.Empty<AhpAction>());
        foreach (var (action, timestamp) in entries)
        {
            observe?.Invoke(action);
            if (action is not AhpAction.ThreadMcpTrustChanged)
                session = Reducer.applyAt(timestamp is { } ts ? FSharpOption<long>.Some(ts) : null, session, action);
        }
        return session;
    }

    public static IReadOnlyList<AhpAction> AbortLeftovers(Session session)
    {
        var extras = new List<AhpAction>();
        foreach (var thread in session.Threads)
        {
            // A crash can fall between the previous terminal action and
            // ThreadPromptConsumed. Queued inputs may have had volatile images.
            if (thread.QueuedTextOrNull is not null)
                extras.Add(AhpAction.NewThreadPromptCleared(thread.Id));

            var active = thread.ActiveTurnOrNull;
            if (active is null)
            {
                continue;
            }

            extras.Add(AhpAction.NewTurnAborted(thread.Id, active.Id, "leftover"));
        }

        return extras;
    }
}
