using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

internal static class LoopCompaction
{
    // A coarse token estimate: UTF-8 bytes divided by four, rounded up, plus message framing.
    private const int MessageFramingTokens = 4;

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
                TextReasoningContent reasoning => Bytes(reasoning.Text) + Bytes(reasoning.ProtectedData),
                FunctionCallContent call => Bytes(call.CallId) + Bytes(call.Name) + JsonBytes(call.Arguments),
                FunctionResultContent result => Bytes(result.CallId) + JsonBytes(result.Result),
                _ => Bytes(content.ToString())
            };
        }

        return (bytes + 3) / 4 + MessageFramingTokens;
    }

    private static long Bytes(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);

    private static long JsonBytes(object? value) => value switch
    {
        null => 0,
        string text => Bytes(text),
        JsonElement element => Bytes(element.GetRawText()),
        _ => JsonSerializer.SerializeToUtf8Bytes(value).LongLength
    };
}
