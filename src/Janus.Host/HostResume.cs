using Janus.Ahp;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal static class HostResume
{
    public static HostState Replay(IEnumerable<AhpAction> actions) =>
        Reducer.replay(ListModule.OfSeq(actions));

    public static HostState ReplayStamped(IEnumerable<(AhpAction Action, long? TimestampUtc)> entries, Action<AhpAction>? observe = null)
    {
        var hostState = Reducer.replay(ListModule.Empty<AhpAction>());
        foreach (var (action, timestamp) in entries)
        {
            observe?.Invoke(action);
            if (action is not AhpAction.SessionMcpTrustChanged)
                hostState = Reducer.applyAt(timestamp is { } ts ? FSharpOption<long>.Some(ts) : null, hostState, action);
        }
        return hostState;
    }

    public static IReadOnlyList<AhpAction> AbortLeftovers(HostState hostState)
    {
        var extras = new List<AhpAction>();
        foreach (var session in hostState.Sessions)
        {
            var active = session.ActiveTurnOrNull;
            if (active is null)
            {
                continue;
            }

            foreach (var tool in active.Items.OfType<Item.ToolCall>().Where(item => item.status.IsRunning))
            {
                extras.Add(AhpAction.NewItemUpserted(
                    session.Id,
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
                extras.Add(AhpAction.NewItemUpserted(session.Id, active.Id,
                    Item.NewCommandExecution(command.id, command.command, CommandStatus.Unknown, command.output)));
            }
            foreach (var attempt in active.Items.OfType<Item.ModelAttempt>().Where(item => item.status.IsRunning))
            {
                extras.Add(AhpAction.NewItemUpserted(session.Id, active.Id,
                    Item.NewModelAttempt(attempt.id, "Unknown", attempt.metadata, CommandStatus.Unknown,
                        "Model request was recovered without a settlement event.")));
            }
            // One discard settles every pending item with the same approval ID in this turn.
            foreach (var approvalId in active.Items.OfType<Item.Approval>()
                .Where(item => item.status.IsPending).Select(item => item.approvalId).Distinct())
            {
                extras.Add(AhpAction.NewApprovalDiscarded(session.Id, active.Id, approvalId));
            }
            extras.Add(AhpAction.NewTurnAborted(session.Id, active.Id, "leftover"));
        }

        return extras;
    }
}
