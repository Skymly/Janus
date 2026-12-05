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
        if (!BindMcp(client, sessionId, @params["mcpServers"], false, out var bindError))
        {
            errorCode = JsonRpcNdjson.ServerError;
            error = bindError ?? "Could not register MCP.";
            return false;
        }
        var thread = client.FindThread(sessionId);
        if (thread is null)
        {
            errorCode = JsonRpcNdjson.ServerError;
            error = "Thread not found.";
            return false;
        }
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

    internal static bool BindMcp(IAhpClient client, string threadId, JsonNode? servers, bool isNew, out string? error)
    {
        var declarations = new List<ThreadMcpDeclaration>();
        if (servers is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is not JsonObject server ||
                    server["command"] is not JsonValue commandValue ||
                    !commandValue.TryGetValue<string>(out var command) || string.IsNullOrWhiteSpace(command))
                {
                    continue;
                }
                if (server.TryGetPropertyValue("type", out var rawType) &&
                    (rawType is not JsonValue typeValue || !typeValue.TryGetValue<string>(out var type) || type != "stdio"))
                {
                    continue;
                }
                var name = "acp";
                if (server["name"] is not null)
                {
                    if (server["name"] is not JsonValue nameValue || !nameValue.TryGetValue<string>(out var suppliedName))
                    {
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(suppliedName)) name = suppliedName;
                }
                string arguments;
                if (server["args"] is JsonArray argumentsArray)
                {
                    if (argumentsArray.Any(argument => argument is not JsonValue value || !value.TryGetValue<string>(out _)))
                    {
                        continue;
                    }
                    arguments = Janus.Runtime.McpArguments.Encode(argumentsArray);
                }
                else if (server["args"] is null)
                {
                    arguments = "";
                }
                else if (server["args"] is JsonValue value && value.TryGetValue<string>(out var text) && text is not null)
                {
                    arguments = text;
                }
                else
                {
                    continue;
                }
                declarations.Add(new ThreadMcpDeclaration(name, command, arguments));
            }
        }

        if (isNew && declarations.Count == 0)
        {
            error = null;
            return true;
        }
        return client.ReconcileThreadMcp(threadId, declarations.ToArray(), out error);
    }
}
