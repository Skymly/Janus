using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using AhpThread = Janus.Ahp.Thread;

namespace Janus.Protocols.Acp;

internal static class SessionReconnect
{
    internal readonly record struct Opened(AhpThread Thread);

    internal static bool TryOpen(
        IAhpClient client,
        JsonNode? raw,
        out Opened opened,
        out int errorCode,
        out string error)
    {
        opened = default;
        if (raw is not JsonObject @params || string.IsNullOrWhiteSpace(@params["sessionId"]?.GetValue<string>()))
        {
            errorCode = JsonRpcNdjson.InvalidParams;
            error = "sessionId is required.";
            return false;
        }

        var sessionId = @params["sessionId"]!.GetValue<string>();
        var thread = client.FindThread(sessionId);
        if (thread is null)
        {
            errorCode = JsonRpcNdjson.ServerError;
            error = "Thread not found.";
            return false;
        }

        BindMcp(client, sessionId, @params["mcpServers"]);
        opened = new Opened(thread);
        errorCode = 0;
        error = "";
        return true;
    }

    internal static IEnumerable<JsonObject> Replay(AhpThread thread)
    {
        foreach (var turn in thread.Turns)
        {
            foreach (var item in turn.Items)
            {
                if (ActionProjector.ToSessionUpdate(thread.Id, item, thread.Workspace) is { } update)
                {
                    yield return update;
                }
            }
        }
    }

    internal static void BindMcp(IAhpClient client, string threadId, JsonNode? servers)
    {
        client.ClearThreadMcp(threadId, out _);
        if (servers is not JsonArray array)
        {
            return;
        }

        foreach (var item in array)
        {
            var name = item?["name"]?.GetValue<string>();
            var command = item?["command"]?.GetValue<string>();
            client.AttachThreadMcp(
                threadId,
                string.IsNullOrWhiteSpace(name) ? "acp" : name,
                command ?? "",
                JoinArgs(item?["args"]),
                out _);
        }
    }

    private static string JoinArgs(JsonNode? args)
    {
        if (args is JsonArray array)
        {
            return string.Join(" ", array.Select(node => node?.GetValue<string>()).Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        return args?.GetValue<string>() ?? "";
    }
}
