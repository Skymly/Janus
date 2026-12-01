using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal static class HostResume
{
    public static Session Replay(IEnumerable<AhpAction> actions) =>
        Reducer.replay(ListModule.OfSeq(actions));

    public static Session ReplayStamped(IEnumerable<(AhpAction Action, long? TimestampUtc)> entries) =>
        Reducer.replayStamped(ListModule.OfSeq(
            entries.Select(entry => Tuple.Create<AhpAction, FSharpOption<long>?>(
                entry.Action,
                entry.TimestampUtc is { } ts ? FSharpOption<long>.Some(ts) : FSharpOption<long>.None))));

    public static IReadOnlyList<AhpAction> AbortLeftovers(Session session)
    {
        var extras = new List<AhpAction>();
        foreach (var thread in session.Threads)
        {
            var active = thread.ActiveTurnOrNull;
            if (active is null)
            {
                continue;
            }

            if (thread.QueuedTextOrNull is not null)
            {
                extras.Add(AhpAction.NewThreadPromptCleared(thread.Id));
            }

            extras.Add(AhpAction.NewTurnAborted(thread.Id, active.Id, "leftover"));
        }

        return extras;
    }
}
