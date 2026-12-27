using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

internal static class LoopCompaction
{
    // A coarse token estimate: UTF-8 bytes divided by four, rounded up, plus message framing.
    private const int MessageFramingTokens = 4;
    private const int MaxHandoffTranscriptChars = 24_000;
    private const string TrimSuffix = " earlier messages in this Turn's model context.";
    private const string OverBudget = " Protected messages still exceed the estimated input budget.";

    // Both versions are notifications, never replacement history on replay.
    internal static bool IsTrimNotice(string summary)
    {
        const string prefix = "Compacted ";
        if (!summary.StartsWith(prefix, StringComparison.Ordinal)) return false;
        if (summary.EndsWith(OverBudget, StringComparison.Ordinal)) summary = summary[..^OverBudget.Length];
        return summary.Length > prefix.Length + TrimSuffix.Length && summary.EndsWith(TrimSuffix, StringComparison.Ordinal) &&
            int.TryParse(summary.AsSpan(prefix.Length, summary.Length - prefix.Length - TrimSuffix.Length), out var count) && count > 0;
    }

    internal const string HandoffSummarizeMarker = "Create a concise structured handoff summary of earlier work in this Turn so execution can continue seamlessly without losing progress.";

    internal static long EstimateOptions(ChatOptions options)
    {
        var bytes = Bytes(options.Instructions);
        if (options.Tools is not null)
        {
            foreach (var function in options.Tools.OfType<AIFunction>())
            {
                bytes += Bytes(function.Name) + Bytes(function.Description) + Bytes(function.JsonSchema.GetRawText());
            }
        }

        return (bytes + 3) / 4;
    }

    internal sealed record TrimPlan(List<ChatMessage> Kept, IReadOnlyList<ChatMessage> RemovedDialogue, string Summary, bool ExceedsBudget);

    internal sealed record HandoffPlan(
        List<ChatMessage> SummaryRequest,
        List<ChatMessage> SystemPrefix,
        List<ChatMessage> KeptSuffix,
        IReadOnlyList<ChatMessage> RemovedDialogue,
        int RemovedCount,
        TurnContextRetention Retention);

    internal static long EstimateMessages(IEnumerable<ChatMessage> messages) =>
        messages.Sum(EstimateMessage);

    internal static bool ShouldTriggerCompaction(long estimatedMessageTokens, long fixedOptionTokens, long lastReportedContextTokens, long inputBudget)
    {
        if (inputBudget <= 0) return false;
        var estimatedTotal = estimatedMessageTokens + fixedOptionTokens;
        if (estimatedTotal > inputBudget) return true;
        return lastReportedContextTokens > 0 && lastReportedContextTokens >= inputBudget * 85 / 100;
    }

    internal static HandoffPlan? BuildHandoffPlan(
        List<ChatMessage> messages,
        ChatMessage turnPrompt,
        int keepRecentToolBatches = 2,
        HashSet<ChatMessage>? dialogue = null,
        TurnContextRetention? retention = null)
    {
        var blocks = GroupAtomicBlocks(messages);
        if (blocks.Count <= 2)
        {
            return null;
        }

        var toolBatchIndices = new List<int>();
        for (var b = 0; b < blocks.Count; b++)
        {
            if (blocks[b].IsCompleteToolBatch)
            {
                toolBatchIndices.Add(b);
            }
        }

        var protectedStartBlock = toolBatchIndices.Count == 0
            ? blocks.Count
            : toolBatchIndices[Math.Max(0, toolBatchIndices.Count - Math.Max(1, keepRecentToolBatches))];

        var systemPrefix = new List<ChatMessage>();
        var keptSuffix = new List<ChatMessage>();
        var removed = new List<ChatMessage>();
        var removedDialogue = new List<ChatMessage>();
        var activeTurn = false;

        for (var b = 0; b < blocks.Count; b++)
        {
            var block = blocks[b];
            var head = messages[block.Start];
            activeTurn |= ReferenceEquals(head, turnPrompt);

            if (head.Role == ChatRole.System)
            {
                for (var j = block.Start; j < block.End; j++) systemPrefix.Add(messages[j]);
                continue;
            }

            var protect = ReferenceEquals(head, turnPrompt)
                || (activeTurn && head.Role == ChatRole.User)
                || b >= protectedStartBlock;

            if (protect)
            {
                for (var j = block.Start; j < block.End; j++) keptSuffix.Add(messages[j]);
            }
            else
            {
                for (var j = block.Start; j < block.End; j++)
                {
                    removed.Add(messages[j]);
                    if (dialogue?.Contains(messages[j]) == true) removedDialogue.Add(messages[j]);
                }
            }
        }

        if (removed.Count == 0)
        {
            return null;
        }

        var transcript = FormatTranscriptForHandoff(removed);
        var prompt = new StringBuilder();
        prompt.AppendLine(HandoffSummarizeMarker);
        prompt.AppendLine("Include three short sections:");
        prompt.AppendLine("1. Completed work and verified facts");
        prompt.AppendLine("2. Key file paths, symbols, and edits already made");
        prompt.AppendLine("3. Open errors, constraints, and immediate next steps");
        if (retention is { IsEmpty: false })
        {
            prompt.AppendLine("Durable state for reference only. The Runtime retains it separately; do not repeat it.");
            prompt.AppendLine(retention.Render());
        }
        prompt.AppendLine();
        prompt.Append(transcript);

        return new HandoffPlan(
            [new ChatMessage(ChatRole.User, prompt.ToString())],
            systemPrefix,
            keptSuffix,
            removedDialogue,
            removed.Count,
            retention ?? TurnContextRetention.Empty);
    }

    internal static List<ChatMessage> ApplyHandoffSummary(HandoffPlan plan, string summary)
    {
        var result = new List<ChatMessage>(plan.SystemPrefix.Count + 1 + plan.KeptSuffix.Count);
        result.AddRange(plan.SystemPrefix);
        var text = "[In-Loop Handoff Summary]\n" + summary.Trim();
        if (!plan.Retention.IsEmpty)
        {
            var state=plan.Retention.Render();
            if (text.EndsWith("\n"+state,StringComparison.Ordinal))
                text=text[..^state.Length].TrimEnd();
            // An earlier deterministic trim may already own the system slot.
            // Refresh that slot rather than appending a second, conflicting copy.
            var slot=result.FindIndex(IsDurableState);
            if (slot>=0) result[slot]=new ChatMessage(ChatRole.System,state);
            else text+="\n\n"+state;
        }
        result.Add(new ChatMessage(ChatRole.Assistant, text));
        result.AddRange(plan.KeptSuffix);
        return result;
    }

    private static bool IsDurableState(ChatMessage message) => message.Role==ChatRole.System &&
        message.Text.StartsWith("[Durable Turn State]\n",StringComparison.Ordinal);

    private readonly record struct AtomicBlock(int Start, int End, bool IsCompleteToolBatch);

    private static List<AtomicBlock> GroupAtomicBlocks(List<ChatMessage> messages)
    {
        var blocks = new List<AtomicBlock>();
        for (int i = 0, end; i < messages.Count; i = end)
        {
            var head = messages[i];
            end = i + 1;
            var hasToolCalls = head.Role == ChatRole.Assistant && head.Contents.Any(c => c is FunctionCallContent);
            if (hasToolCalls)
            {
                while (end < messages.Count && messages[end].Role == ChatRole.Tool)
                {
                    end++;
                }
            }

            blocks.Add(new AtomicBlock(i, end, hasToolCalls && IsCompleteToolBatch(messages, i, end)));
        }

        return blocks;
    }

    private static bool IsCompleteToolBatch(List<ChatMessage> messages, int start, int end)
    {
        var calls = messages[start].Contents
            .OfType<FunctionCallContent>()
            .Select(call => call.CallId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        if (calls.Count == 0)
        {
            return false;
        }

        var results = new HashSet<string>(StringComparer.Ordinal);
        for (var i = start + 1; i < end; i++)
        {
            foreach (var result in messages[i].Contents.OfType<FunctionResultContent>())
            {
                if (!string.IsNullOrWhiteSpace(result.CallId))
                {
                    results.Add(result.CallId);
                }
            }
        }

        return calls.SetEquals(results);
    }

    private static string FormatTranscriptForHandoff(List<ChatMessage> removed)
    {
        const string omitted = "... (earlier entries omitted)\n";
        var chunks = new Stack<string>();
        var remaining = MaxHandoffTranscriptChars;
        foreach (var block in GroupAtomicBlocks(removed).AsEnumerable().Reverse())
        {
            var sb = new StringBuilder();
            for (var i = block.Start; i < block.End; i++)
            {
                var msg = removed[i];
                var role = msg.Role.Value;
                foreach (var content in msg.Contents)
                {
                    var line = content switch
                    {
                        TextContent text when !string.IsNullOrWhiteSpace(text.Text) => $"{role}: {TrimLine(text.Text, 1200)}",
                        FunctionCallContent call => $"tool_call {call.Name}({TrimLine(JsonPreview(call.Arguments), 300)})",
                        FunctionResultContent res => $"tool_result {TrimLine(res.Result?.ToString() ?? string.Empty, 800)}",
                        _ => null
                    };
                    if (line is null) continue;
                    sb.Append(line).Append('\n');
                }
            }
            if (sb.Length + (block.Start > 0 ? omitted.Length : 0) > remaining)
            {
                chunks.Push(omitted);
                break;
            }
            remaining -= sb.Length;
            chunks.Push(sb.ToString());
        }
        return string.Concat(chunks);
    }

    private static string JsonPreview(IDictionary<string, object?>? args)
    {
        if (args is null || args.Count == 0) return string.Empty;
        try { return JsonSerializer.Serialize(args); }
        catch { return string.Empty; }
    }

    private static string TrimLine(string text, int max) =>
        text.Length <= max ? text : text[..max] + "...";

    internal static TrimPlan? PlanTrim(
        List<ChatMessage> messages,
        ChatMessage turnPrompt,
        long budget,
        HashSet<ChatMessage>? dialogue = null,
        TurnContextRetention? retention = null)
    {
        var costs = messages.Select(EstimateMessage).ToArray();
        var total = costs.Sum();
        if (total <= budget)
        {
            return null;
        }

        if (retention is { IsEmpty: false })
        {
            // Charge exactly one current snapshot before choosing what can fit.
            messages = messages.Where(m => !IsDurableState(m)).ToList();
            var first = messages.FindIndex(m => m.Role != ChatRole.System);
            messages.Insert(first < 0 ? messages.Count : first, new ChatMessage(ChatRole.System, retention.Render()));
            costs = messages.Select(EstimateMessage).ToArray();
            total = costs.Sum();
        }

        var lastBatch = messages.Count - 1;
        while (lastBatch >= 0 && messages[lastBatch].Role == ChatRole.User)
        {
            lastBatch--;
        }

        while (lastBatch >= 0 && messages[lastBatch].Role == ChatRole.Tool)
        {
            lastBatch--;
        }

        var kept = new List<ChatMessage>();
        var removedDialogue = new List<ChatMessage>();
        var removed = 0;
        var activeTurn = false;
        for (int i = 0, end; i < messages.Count; i = end)
        {
            var head = messages[i];
            activeTurn |= ReferenceEquals(head, turnPrompt);
            end = i + 1;
            var toolBatch = head.Role == ChatRole.Assistant && head.Contents.Any(content => content is FunctionCallContent);
            if (toolBatch)
            {
                while (end < messages.Count && messages[end].Role == ChatRole.Tool)
                {
                    end++;
                }
            }
            var completeToolBatch = toolBatch && IsCompleteToolBatch(messages, i, end);

            // Protect system and current Turn user/Steer inputs; keep calls with results for the tool protocol.
            if (total > budget && head.Role != ChatRole.System && !(activeTurn && head.Role == ChatRole.User))
            {
                for (var j = i; j < end; j++)
                {
                    total -= costs[j];
                    if (dialogue?.Contains(messages[j]) == true) removedDialogue.Add(messages[j]);
                }

                removed += end - i;
                if (completeToolBatch && activeTurn && i == lastBatch)
                {
                    var note = new ChatMessage(ChatRole.Assistant, $"[Compacted a batch of {end - i - 1} tool results.]");
                    var noteCost = EstimateMessage(note);
                    if (total + noteCost <= budget)
                    {
                        kept.Add(note);
                        total += noteCost;
                    }
                }
            }
            else
            {
                for (var j = i; j < end; j++)
                {
                    kept.Add(messages[j]);
                }
            }
        }

        if (removed == 0)
        {
            return null;
        }

        var over = EstimateMessages(kept) > budget;
        return new(kept, removedDialogue, $"Compacted {removed}{TrimSuffix}" + (over ? OverBudget : ""), over);
    }

    private static long EstimateMessage(ChatMessage message)
    {
        long bytes = 0;
        foreach (var content in message.Contents)
        {
            bytes += content switch
            {
                TextContent text => Bytes(text.Text),
                DataContent data => data.Data.Length,
                TextReasoningContent reasoning => Bytes(reasoning.Text) + Bytes(reasoning.ProtectedData),
                FunctionCallContent call => Bytes(call.CallId) + Bytes(call.Name) + JsonBytes(call.Arguments),
                FunctionResultContent result => Bytes(result.CallId) + JsonBytes(result.Result),
                _ => Bytes(content.ToString())
            };
        }

        return (bytes + 3) / 4 + MessageFramingTokens;
    }

    private static long Bytes(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);

    private static long JsonBytes(object? value)
    {
        try
        {
            return value switch
            {
                null => 0,
                string text => Bytes(text),
                JsonElement element => Bytes(element.GetRawText()),
                _ => JsonSerializer.SerializeToUtf8Bytes(value).LongLength
            };
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Malformed arguments are reported by tool validation. Estimation must not terminate the Turn.
            return 256;
        }
    }
}
