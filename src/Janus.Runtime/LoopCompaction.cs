using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

internal static class LoopCompaction
{
    // A coarse token estimate: UTF-8 bytes divided by four, rounded up, plus message framing.
    private const int MessageFramingTokens = 4;
    private const int MaxHandoffTranscriptChars = 24_000;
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

    internal sealed record TrimPlan(List<ChatMessage> Kept, IReadOnlyList<ChatMessage> RemovedDialogue, string Summary);

    internal sealed record HandoffPlan(
        List<ChatMessage> SummaryRequest,
        List<ChatMessage> SystemPrefix,
        List<ChatMessage> KeptSuffix,
        IReadOnlyList<ChatMessage> RemovedDialogue,
        int RemovedCount);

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
        HashSet<ChatMessage>? dialogue = null)
    {
        var blocks = GroupAtomicBlocks(messages);
        if (blocks.Count <= 2)
        {
            return null;
        }

        var toolBatchIndices = new List<int>();
        for (var b = 0; b < blocks.Count; b++)
        {
            if (blocks[b].IsToolBatch)
            {
                toolBatchIndices.Add(b);
            }
        }

        var protectedStartBlock = toolBatchIndices.Count > keepRecentToolBatches
            ? toolBatchIndices[^keepRecentToolBatches]
            : blocks.Count;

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
        prompt.AppendLine();
        prompt.Append(transcript);

        return new HandoffPlan(
            [new ChatMessage(ChatRole.User, prompt.ToString())],
            systemPrefix,
            keptSuffix,
            removedDialogue,
            removed.Count);
    }

    internal static List<ChatMessage> ApplyHandoffSummary(HandoffPlan plan, string summary)
    {
        var result = new List<ChatMessage>(plan.SystemPrefix.Count + 1 + plan.KeptSuffix.Count);
        result.AddRange(plan.SystemPrefix);
        result.Add(new ChatMessage(ChatRole.Assistant, "[In-Loop Handoff Summary]\n" + summary.Trim()));
        result.AddRange(plan.KeptSuffix);
        return result;
    }

    private readonly record struct AtomicBlock(int Start, int End, bool IsToolBatch);

    private static List<AtomicBlock> GroupAtomicBlocks(List<ChatMessage> messages)
    {
        var blocks = new List<AtomicBlock>();
        for (int i = 0, end; i < messages.Count; i = end)
        {
            var head = messages[i];
            end = i + 1;
            var isToolBatch = head.Role == ChatRole.Assistant && head.Contents.Any(c => c is FunctionCallContent);
            if (isToolBatch)
            {
                while (end < messages.Count && messages[end].Role == ChatRole.Tool)
                {
                    end++;
                }
            }

            blocks.Add(new AtomicBlock(i, end, isToolBatch));
        }

        return blocks;
    }

    private static string FormatTranscriptForHandoff(List<ChatMessage> removed)
    {
        var sb = new StringBuilder();
        foreach (var msg in removed)
        {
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
                if (sb.Length + line.Length + 1 > MaxHandoffTranscriptChars)
                {
                    sb.AppendLine("... (earlier entries omitted)");
                    return sb.ToString();
                }

                sb.AppendLine(line);
            }
        }

        return sb.ToString();
    }

    private static string JsonPreview(IDictionary<string, object?>? args)
    {
        if (args is null || args.Count == 0) return string.Empty;
        try { return JsonSerializer.Serialize(args); }
        catch { return string.Empty; }
    }

    private static string TrimLine(string text, int max) =>
        text.Length <= max ? text : text[..max] + "...";

    internal static TrimPlan? PlanTrim(List<ChatMessage> messages, ChatMessage turnPrompt, long budget, HashSet<ChatMessage>? dialogue = null)
    {
        var costs = messages.Select(EstimateMessage).ToArray();
        var total = costs.Sum();
        if (total <= budget)
        {
            return null;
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

            // Protect system and current Turn user/Steer inputs; keep calls with results for the tool protocol.
            if (total > budget && head.Role != ChatRole.System && !(activeTurn && head.Role == ChatRole.User))
            {
                for (var j = i; j < end; j++)
                {
                    total -= costs[j];
                    if (dialogue?.Contains(messages[j]) == true) removedDialogue.Add(messages[j]);
                }

                removed += end - i;
                if (toolBatch && activeTurn && i == lastBatch)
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

        return new(kept, removedDialogue, $"Compacted {removed} earlier messages in this Turn's model context.");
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
