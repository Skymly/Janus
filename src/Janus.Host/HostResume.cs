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
            var active = thread.ActiveTurnOrNull;
            if (active is null)
            {
                continue;
            }

            foreach (var tool in active.Items.OfType<Item.ToolCall>().Where(item => item.status.IsRunning))
            {
                extras.Add(AhpAction.NewItemUpserted(
                    thread.Id,
                    active.Id,
                    Item.NewToolCall(
                        tool.id,
                        tool.server,
                        tool.name,
                        tool.arguments,
                        CommandStatus.Unknown,
                        "Tool claim was recovered without a settlement event.")));
            }
            foreach (var command in active.Items.OfType<Item.CommandExecution>().Where(item => item.status.IsRunning))
            {
                extras.Add(AhpAction.NewItemUpserted(thread.Id, active.Id,
                    Item.NewCommandExecution(command.id, command.command, CommandStatus.Unknown, command.output)));
            }
            extras.Add(AhpAction.NewTurnAborted(thread.Id, active.Id, "leftover"));
        }

        return extras;
    }
}
