using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public static class ModelContext
{
    public const int DefaultCompactChars = CompactSettings.DefaultChars;
    public const string SummarizeMarker = "Summarize the following conversation for later turns:";

    public static (List<ChatMessage> Messages, CompactionEvent? Compaction) Build(
        TurnRequest request,
        string? summaryOverride = null,
        CompactSettings? compact = null) => Build(request, summaryOverride, compact ?? CompactSettings.FromEnvironment(), null);

    internal static (List<ChatMessage> Messages, CompactionEvent? Compaction) Build(
        TurnRequest request, string? summaryOverride, CompactSettings compact, List<ChatMessage>? dialogue)
    {
        dialogue?.Clear();
        var prefix = PrefixMessages(request, dialogue);
        var mappedChars = prefix.Sum(message => (message.Text ?? "").Length);
        CompactionEvent? compaction = null;
        var summary = compact.Summary ?? summaryOverride;
        var messages = prefix;
        if ((request.ForceCompact || mappedChars > compact.Chars) && summary is not null)
        {
            var history = request.Prior;
            var through = history.Count == 0 ? request.TurnId : ThroughTurnId(history[^1]);
            if (string.IsNullOrEmpty(through))
            {
                through = request.TurnId;
            }

            compaction = new CompactionEvent(
                request.ThreadId,
                request.TurnId,
                request.TurnId + ":compaction",
                summary,
                through);
            messages =
            [
                new ChatMessage(ChatRole.Assistant, summary)
            ];
        }

        messages.Add(new ChatMessage(ChatRole.User, request.UserText));
        return (messages, compaction);
    }

    public static bool ShouldAttemptModelSummary(TurnRequest request, CompactSettings? compact = null)
    {
        compact ??= CompactSettings.FromEnvironment();
        if (compact.Summary is not null)
        {
            return false;
        }

        var prefix = PrefixMessages(request);
        var mappedChars = prefix.Sum(message => (message.Text ?? "").Length);
        return request.ForceCompact || mappedChars > compact.Chars;
    }

    public static List<ChatMessage> SummarizeRequest(TurnRequest request)
    {
        var body = string.Join("\n", PrefixMessages(request).Select(message =>
            (message.Role == ChatRole.Assistant ? "Assistant: " : "User: ") + (message.Text ?? "")));
        return [new ChatMessage(ChatRole.User, SummarizeMarker + "\n" + body)];
    }

    public static List<ChatMessage> PrefixMessages(TurnRequest request) => PrefixMessages(request, null);

    private static List<ChatMessage> PrefixMessages(TurnRequest request, List<ChatMessage>? dialogue)
    {
        var history = request.Prior;
        var lastCompact = -1;
        for (var i = 0; i < history.Count; i++)
        {
            if (history[i] is CompactionHistory)
            {
                lastCompact = i;
            }
        }

        var messages = new List<ChatMessage>();
        if (lastCompact >= 0 && history[lastCompact] is CompactionHistory compacted)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, compacted.Summary));
        }

        for (var i = lastCompact + 1; i < history.Count; i++)
        {
            var mapped = Map(history[i]);
            if (mapped is not null)
            {
                messages.Add(mapped);
                if (history[i] is UserMessageHistory or AgentMessageHistory) dialogue?.Add(mapped);
            }
        }

        return messages;
    }

    private static string ThroughTurnId(HistoryItem item) =>
        item is CompactionHistory compaction ? compaction.CompactedThroughTurnId : item.TurnId;

    private static ChatMessage? Map(HistoryItem item) => item switch
    {
        UserMessageHistory user => new ChatMessage(ChatRole.User, user.Text),
        AgentMessageHistory agent => new ChatMessage(ChatRole.Assistant, agent.Text),
        ReasoningHistory reasoning => new ChatMessage(ChatRole.Assistant, reasoning.Text),
        CompactionHistory compaction => new ChatMessage(ChatRole.Assistant, compaction.Summary),
        CommandExecutionHistory command => new ChatMessage(ChatRole.User, "CommandExecution: " + command.Text),
        FileChangeHistory file => new ChatMessage(ChatRole.User, "FileChange: " + file.Text),
        ToolCallHistory call => new ChatMessage(ChatRole.User, "ToolCall: " + call.Text),
        PlanHistory plan => new ChatMessage(ChatRole.User, "Plan: " + plan.Text),
        _ => null
    };
}
