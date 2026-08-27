using Janus.Ahp;
using Janus.Runtime;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Host;

internal static class ThreadHistory
{
    public static IReadOnlyList<HistoryItem> FromCompleted(AhpThread thread)
    {
        var history = new List<HistoryItem>();
        foreach (var turn in thread.Turns)
        {
            if (!turn.Status.IsCompleted)
            {
                continue;
            }

            foreach (var item in turn.Items)
            {
                var mapped = Map(item, turn.Id);
                if (mapped is not null)
                {
                    history.Add(mapped);
                }
            }
        }

        return history;
    }

    private static HistoryItem? Map(Item item, string turnId) => item switch
    {
        Item.UserMessage message => new HistoryItem("UserMessage", message.text, turnId),
        Item.AgentMessage message => new HistoryItem("AgentMessage", message.text, turnId),
        Item.Reasoning reasoning => new HistoryItem("Reasoning", reasoning.text, turnId),
        Item.CommandExecution command => new HistoryItem("CommandExecution", command.command + " " + command.output, turnId),
        Item.FileChange change => new HistoryItem("FileChange", change.path + " " + change.patch, turnId),
        Item.ToolCall call => new HistoryItem("ToolCall", call.name + " " + call.arguments, turnId),
        Item.Plan plan => new HistoryItem("Plan", plan.title, turnId),
        Item.Compaction compaction => new HistoryItem("Compaction", compaction.summary, compaction.compactedThroughTurnId),
        Item.Approval => null,
        _ => null
    };
}
