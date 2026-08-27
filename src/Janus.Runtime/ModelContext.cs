using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public static class ModelContext
{
    public const int DefaultCompactChars = 32000;

    public static int CompactChars()
    {
        var raw = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        return int.TryParse(raw, out var n) && n > 0 ? n : DefaultCompactChars;
    }

    public static string? InjectedSummary()
    {
        var summary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        return string.IsNullOrWhiteSpace(summary) ? null : summary;
    }

    public static (List<ChatMessage> Messages, CompactionEvent? Compaction) Build(TurnRequest request)
    {
        var history = request.Prior;
        var lastCompact = -1;
        for (var i = 0; i < history.Count; i++)
        {
            if (history[i].Kind == "Compaction")
            {
                lastCompact = i;
            }
        }

        var messages = new List<ChatMessage>();
        if (lastCompact >= 0)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, history[lastCompact].Text));
        }

        var start = lastCompact + 1;
        for (var i = start; i < history.Count; i++)
        {
            var mapped = Map(history[i]);
            if (mapped is not null)
            {
                messages.Add(mapped);
            }
        }

        var mappedChars = messages.Sum(message => (message.Text ?? "").Length);
        CompactionEvent? compaction = null;
        var summary = InjectedSummary();
        if (mappedChars > CompactChars() && summary is not null)
        {
            var through = history.Count == 0 ? request.TurnId : history[^1].TurnId;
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

    private static ChatMessage? Map(HistoryItem item) => item.Kind switch
    {
        "Approval" => null,
        "UserMessage" => new ChatMessage(ChatRole.User, item.Text),
        "AgentMessage" or "Reasoning" or "Compaction" => new ChatMessage(ChatRole.Assistant, item.Text),
        _ => new ChatMessage(ChatRole.User, item.Kind + ": " + item.Text)
    };
}
