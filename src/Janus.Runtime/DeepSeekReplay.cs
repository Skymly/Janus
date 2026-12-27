using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

// Owned by the turn's client. Keep provider-only reasoning out of the transcript and rollout.
internal sealed class DeepSeekReplay
{
    // A local message identity survives MEAI's text coalescing and in-loop
    // compaction. Provider response IDs and tool IDs can both be reused.
    private readonly ConditionalWeakTable<string, string> _byMessage = new();
    private readonly AsyncLocal<string?[]?> _request = new();

    public void Remember(string messageId, string reasoning) => _byMessage.Add(messageId, reasoning);

    public IEnumerable<ChatMessage> Prepare(IEnumerable<ChatMessage> messages)
    {
        var input = messages as IReadOnlyList<ChatMessage> ?? messages.ToArray();
        _request.Value = input.Where(m => m.Role == ChatRole.Assistant)
            // Local observations have no model reasoning. Use the same empty
            // field as for a completed tool call with no reasoning deltas.
            .Select(m => m.MessageId == LiveTurnState.LocalObservationId ? string.Empty :
                m.MessageId is { } id && _byMessage.TryGetValue(id, out var value) ? value : null).ToArray();
        return input;
    }

    public void Restore(JsonObject body)
    {
        if (_request.Value is not { } reasoning || body["messages"] is not JsonArray messages) return;
        var assistants = messages.OfType<JsonObject>().Where(m => m["role"]?.GetValue<string>() == "assistant").ToArray();
        if (assistants.Length != reasoning.Length)
            throw new InvalidOperationException("Could not match the assistant messages for reasoning replay.");
        for (int i = 0; i < assistants.Length; i++)
        {
            var assistant = assistants[i];
            if (reasoning[i] is { } value)
                assistant["reasoning_content"] = value;
            else if (body["tools"] is JsonArray { Count: > 0 })
            {
                // A prior Turn or a summary has no replay identity. Carry its text
                // as quoted history, never as a fabricated reasoning/tool exchange.
                if (assistant["tool_calls"] is JsonArray { Count: > 0 })
                    throw new InvalidOperationException("Missing reasoning for an active tool exchange.");
                assistant["role"] = "user";
                assistant["content"] = "[Quoted prior assistant context]\n" + assistant["content"]?.ToString();
            }
        }
    }
}
