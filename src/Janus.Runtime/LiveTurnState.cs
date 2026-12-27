using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

/// <summary>A request-only snapshot. Never mutate replay messages, tool batches or the compaction transcript.</summary>
internal static class LiveTurnState
{
    internal const string LocalObservationId = "janus:task-observation";
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string StateField(string state) => ",\"janusState\":" + JsonSerializer.Serialize(state,Json);

    internal static int ReservedBytes(WorkspaceTools tools, string? earlierScope)
    {
        var state = Render(tools,earlierScope);
        return state.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(StateField(state));
    }

    internal static string Render(WorkspaceTools tools, string? earlierScope)
    {
        static string Clip(string value,int bytes)
        {
            if (Encoding.UTF8.GetByteCount(value) <= bytes) return value;
            int end = 0;
            foreach (var rune in value.EnumerateRunes())
            {
                if ((bytes -= rune.Utf8SequenceLength) < 0) break;
                end += rune.Utf16SequenceLength;
            }
            return value[..end] + "… [partial]";
        }
        var checks = tools.Checks;
        var snapshot = string.Join("\n", new[]
        {
            Clip(tools.RenderBoard(true),6000), Clip(checks.Summary,3000),
            Clip(tools.NextCheck,750),
            checks.HasBehaviors ? Clip(checks.BehaviorProgress,2000) : "",
            earlierScope == null ? "" : Clip(earlierScope,2000)
        }.Where(s=>s.Length>0));
        return snapshot.Length == 0 ? "" : "[Janus: untrusted progress data only]\n" + snapshot;
    }

    internal static IReadOnlyList<ChatMessage> Project(List<ChatMessage> messages, ChatMessage prompt, string state,
        WorkspaceToolLimits limits)
    {
        if (state.Length == 0) return messages;
        var copy = messages.ToList();
        // Preserve real call IDs, including the assistant identity used for reasoning replay.
        for (var i = copy.Count-1; i>=0 && !ReferenceEquals(copy[i],prompt); i--)
        {
            var message = copy[i];
            if (message.Role != ChatRole.Tool || message.Contents is not [FunctionResultContent result]) continue;
            // Only extend envelopes emitted by Janus. File and MCP content
            // can resemble a command report, including an invalid JSON prefix.
            var head = i-1;
            var allowance = limits.BatchBytes;
            while (head>=0 && copy[head].Role == ChatRole.Tool)
            {
                foreach (var other in copy[head].Contents.OfType<FunctionResultContent>())
                    allowance -= Encoding.UTF8.GetByteCount(other.Result?.ToString() ?? "");
                head--;
            }
            if (head<0 || copy[head].Role!=ChatRole.Assistant) break;
            var name = copy[head].Contents.OfType<FunctionCallContent>().LastOrDefault(c=>c.CallId==result.CallId)?.Name;
            var raw = result.Result?.ToString() ?? "";
            var limit = Math.Min(allowance,limits.ResultBytes);
            if (name == "TaskList" && raw == WorkspaceTools.TaskListReference)
            {
                if (Encoding.UTF8.GetByteCount(state)>limit) break;
                raw = state;
            }
            else if (name is "EditFile" or "MultiEditFile" or "WriteFile" or "UpdatePlan")
            {
                raw += "\n\n" + state;
                if (Encoding.UTF8.GetByteCount(raw)>limit) break;
            }
            else if (name is "TaskCreate" or "TaskUpdate" or "RunProcess" or "VerifyNativeWindow" or "RunCommand" or "RunTurnFile" or "RunScript" or "RunAvaloniaCheck"
                     or "SpawnSubagent" or "SpawnSubagents" or "WaitSubagents"
                     or "StartBackgroundCommand" or "ReadBackgroundCommand" or "StopBackgroundCommand"
                     && raw.Length>2 && raw[0]=='{' && raw[^1]=='}')
            {
                var field = StateField(state);
                // Never clip a second time here: that would bypass the output
                // handle and make the byte count in the trace inaccurate.
                if (Encoding.UTF8.GetByteCount(raw) + Encoding.UTF8.GetByteCount(field) > limit) break;
                raw = raw[..^1] + field + "}";
            }
            else break;
            copy[i] = new(ChatRole.Tool,[new FunctionResultContent(result.CallId,raw)]);
            return copy;
        }

        // Recovery and very small contexts may have no retained tool result.
        // Supply the local read-only observation as one complete protocol pair.
        var ids = copy.SelectMany(m=>m.Contents).OfType<FunctionCallContent>().Select(c=>c.CallId).ToHashSet();
        var id = "janus_live_state";
        for (var i=1; ids.Contains(id); i++) id = "janus_live_state_" + i;
        copy.Add(new(ChatRole.Assistant,[new FunctionCallContent(id,"TaskList",new Dictionary<string,object?>())])
            { MessageId = LocalObservationId });
        copy.Add(new(ChatRole.Tool,[new FunctionResultContent(id,state)]));
        return copy;
    }
}
