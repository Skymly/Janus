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
        var prefix = PrefixMessages(request, dialogue, out var mappedChars);
        CompactionEvent? compaction = null;
        var summary = compact.Summary ?? summaryOverride;
        var messages = prefix;
        if ((request.ForceCompact || mappedChars > compact.Chars) && summary is not null)
        {
            var displaySummary = Clip(summary, 16_000);
            var contextSummary = WithRetention(displaySummary, request.ContextRetention);
            var history = request.Prior;
            var through = history.Count == 0 ? request.TurnId : ThroughTurnId(history[^1]);
            if (string.IsNullOrEmpty(through))
            {
                through = request.TurnId;
            }

            compaction = new CompactionEvent(
                request.SessionId,
                request.TurnId,
                request.TurnId + ":compaction",
                displaySummary,
                through);
            messages =
            [
                new ChatMessage(ChatRole.Assistant, contextSummary)
            ];
        }

        messages.Add(request.ImagePrompt?.ToMessage() ?? new ChatMessage(ChatRole.User, request.UserText));
        return (messages, compaction);
    }

    public static bool ShouldAttemptModelSummary(TurnRequest request, CompactSettings? compact = null)
    {
        compact ??= CompactSettings.FromEnvironment();
        if (compact.Summary is not null)
        {
            return false;
        }

        PrefixMessages(request, null, out var mappedChars);
        return request.ForceCompact || mappedChars > compact.Chars;
    }

    public static List<ChatMessage> SummarizeRequest(TurnRequest request)
    {
        var body = string.Join("\n", PrefixMessages(request).Select(message =>
            (message.Role == ChatRole.Assistant ? "Assistant: " : "User: ") + (message.Text ?? "")));
        var retention = request.ContextRetention.IsEmpty
            ? ""
            : "\n\n" + request.ContextRetention.Render();
        return [new ChatMessage(ChatRole.User, SummarizeMarker + "\n" + body + retention)];
    }

    internal static string WithRetention(string summary, TurnContextRetention retention) =>
        retention.IsEmpty ? summary : summary.TrimEnd() + "\n\n" + retention.Render();

    public static List<ChatMessage> PrefixMessages(TurnRequest request) => PrefixMessages(request, null, out _);

    private static List<ChatMessage> PrefixMessages(TurnRequest request, List<ChatMessage>? dialogue, out long mappedChars)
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

        // Bound the input to the summarizer as well as the prefix used if summarization fails.
        // Count pre-trim text for the configured trigger. Only genuine dialogue goes to hooks.
        var start = Math.Max(0, lastCompact);
        var selected = new SortedDictionary<int, ChatMessage>();
        var required = new Dictionary<Type, int>();
        mappedChars = 0;
        for (int i = start; i < history.Count; i++)
        {
            if (Map(history[i]) is not { } message) continue;
            mappedChars += message.Text.Length;
            required[history[i].GetType()] = i;
        }
        int left = 30_000;
        void Keep(int index, int limit)
        {
            if (left < 128 || selected.ContainsKey(index) || Map(history[index]) is not { } message) return;
            var item = history[index];
            var isDialogue = item is UserMessageHistory or AgentMessageHistory;
            var cap = Math.Min(Math.Min(limit, left - 32), isDialogue || item is CompactionHistory ? 8192 : 1024);
            selected[index] = new ChatMessage(message.Role, Clip(message.Text, cap));
            left -= selected[index].Text.Length + 32;
        }
        if (start < history.Count) Keep(start, 4096);
        foreach (var index in required.Values.OrderDescending()) Keep(index, 8192);
        for (int i = history.Count - 1; i >= start && left >= 128; i--) Keep(i, 4096);
        if (dialogue is not null)
            foreach (var (index, msg) in selected)
                if (history[index] is UserMessageHistory or AgentMessageHistory) dialogue.Add(msg);
        return selected.Values.ToList();
    }

    private static string Clip(string text, int limit)
    {
        if (text.Length <= limit) return text;
        const string gap = "\n[…omitted…]\n";
        var keep = (limit - gap.Length) / 2;
        var end = text.Length - keep;
        if (char.IsLowSurrogate(text[end])) end++;
        if (char.IsHighSurrogate(text[keep - 1])) keep--;
        return text[..keep] + gap + text[end..];
    }

    private static string ThroughTurnId(HistoryItem item) =>
        item is CompactionHistory compaction ? compaction.CompactedThroughTurnId : item.TurnId;

    private static ChatMessage? Map(HistoryItem item) => item switch
    {
        UserMessageHistory user => new ChatMessage(ChatRole.User, user.Text),
        AgentMessageHistory agent => new ChatMessage(ChatRole.Assistant, agent.Text),
        ReasoningHistory => null,
        CompactionHistory compaction => new ChatMessage(ChatRole.Assistant, compaction.Summary),
        CommandExecutionHistory command => new ChatMessage(ChatRole.Assistant, "CommandExecution: " + command.Text),
        FileChangeHistory file => new ChatMessage(ChatRole.Assistant, "FileChange: " + file.Text),
        ToolCallHistory call => new ChatMessage(ChatRole.Assistant, "ToolCall: " + call.Text),
        PlanHistory plan => new ChatMessage(ChatRole.Assistant, "Plan: " + plan.Text),
        _ => null
    };
}
