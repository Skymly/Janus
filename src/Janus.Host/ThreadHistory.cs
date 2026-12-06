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
        Item.UserMessage message => HistoryItem.User(turnId, message.text),
        Item.AgentMessage message => HistoryItem.Agent(turnId, message.text),
        Item.Reasoning reasoning => HistoryItem.Reasoning(turnId, reasoning.text),
        Item.CommandExecution command => HistoryItem.Command(turnId, command.command + " " + command.output),
        Item.FileChange change => HistoryItem.FileChange(turnId, change.path + " " + change.patch),
        Item.ToolCall call when call.server == HookRunEvent.ItemServer && call.id.StartsWith(HookRunEvent.ItemPrefix, StringComparison.Ordinal) => null,
        Item.ToolCall call => HistoryItem.ToolCall(turnId, call.name + " " + call.arguments),
        Item.Plan plan => HistoryItem.Plan(turnId, plan.title),
        Item.Compaction compaction => HistoryItem.Compaction(turnId, compaction.summary, compaction.compactedThroughTurnId),
        Item.Approval => null,
        _ => null
    };
}
