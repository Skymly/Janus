using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;

namespace Janus.Protocols.Acp;

internal readonly record struct SessionHostOutcome(bool Ok, int Code, string? Error, JsonObject? Result = null);

internal static class SessionHostCommand
{
    public static bool Handles(AcpInbound inbound) =>
        inbound is AcpInbound.SessionSetCwd
            or AcpInbound.SessionCompact
            or AcpInbound.SessionForgetGrant
            or AcpInbound.SessionRetry
            or AcpInbound.SessionSteer
            or AcpInbound.SessionStop
            or AcpInbound.SessionClearQueue
            or AcpInbound.SessionDropQueue
            or AcpInbound.SessionDetachMcp
            or AcpInbound.SessionClearMcp
            or AcpInbound.SessionAttachMcp
            or AcpInbound.SessionSetTitle
            or AcpInbound.SessionClose
            or AcpInbound.SessionRollback;

    public static SessionHostOutcome Run(IAhpClient client, AcpInbound inbound, JsonNode? raw)
    {
        var sessionId = (raw as JsonObject)?["sessionId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Fail(JsonRpcNdjson.InvalidParams, "sessionId is required.");
        }

        return inbound switch
        {
            AcpInbound.SessionSetCwd => SetCwd(client, sessionId, raw),
            AcpInbound.SessionCompact => Host(
                client.CompactSession(sessionId, out var compactError),
                compactError,
                "Could not compact."),
            AcpInbound.SessionForgetGrant => Host(
                client.ForgetSessionGrant(sessionId, out var forgetError),
                forgetError,
                "Could not forget grant."),
            AcpInbound.SessionRetry => Retry(client, sessionId),
            AcpInbound.SessionSteer => Steer(client, sessionId, raw),
            AcpInbound.SessionStop => Stop(client, sessionId),
            AcpInbound.SessionClearQueue => ClearQueue(client, sessionId),
            AcpInbound.SessionDropQueue => DropQueue(client, sessionId),
            AcpInbound.SessionDetachMcp => DetachMcp(client, sessionId, raw),
            AcpInbound.SessionClearMcp => ClearMcp(client, sessionId),
            AcpInbound.SessionAttachMcp => AttachMcp(client, sessionId, raw),
            AcpInbound.SessionSetTitle => SetTitle(client, sessionId, raw),
            AcpInbound.SessionClose => Host(client.CloseSession(sessionId, out var closeError), closeError, "Could not close."),
            AcpInbound.SessionRollback => Host(
                client.RollbackSession(sessionId, 1, out var rollbackError),
                rollbackError,
                "Could not rollback."),
            _ => Fail(JsonRpcNdjson.ServerError, "Unsupported host command.")
        };
    }

    private static SessionHostOutcome SetTitle(IAhpClient client, string sessionId, JsonNode? raw)
    {
        var title = (raw as JsonObject)?["title"]?.GetValue<string>();
        if (title is null)
        {
            return Fail(JsonRpcNdjson.InvalidParams, "title is required.");
        }

        if (!client.SetSessionTitle(sessionId, title, out var error))
            return Host(false, error, "Could not set title.");
        var stored = client.FindSession(sessionId)?.Title;
        return stored is null ? Fail(JsonRpcNdjson.ServerError, "Thread not found.")
            : new(true, 0, null, new JsonObject { ["title"] = stored });
    }

    private static SessionHostOutcome SetCwd(IAhpClient client, string sessionId, JsonNode? raw)
    {
        var cwd = (raw as JsonObject)?["cwd"]?.GetValue<string>();
        if (cwd is null)
        {
            return Fail(JsonRpcNdjson.InvalidParams, "cwd is required.");
        }

        return Host(client.SetSessionWorkspace(sessionId, cwd, out var error), error, "Could not set workspace.");
    }






    private static SessionHostOutcome AttachMcp(IAhpClient client, string sessionId, JsonNode? raw)
    {
        var name = (raw as JsonObject)?["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            return Fail(JsonRpcNdjson.InvalidParams, "name is required.");
        }

        var command = (raw as JsonObject)?["command"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(command))
        {
            return Fail(JsonRpcNdjson.InvalidParams, "command is required.");
        }

        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(
            client.AttachSessionMcp(sessionId, name, command, JoinArgs((raw as JsonObject)?["args"]), out var error),
            error,
            "Could not attach MCP.");
    }

    private static string JoinArgs(JsonNode? args)
    {
        if (args is JsonArray array)
        {
            return Janus.Runtime.McpArguments.Encode(array);
        }

        return args?.GetValue<string>() ?? "";
    }

    private static SessionHostOutcome ClearMcp(IAhpClient client, string sessionId)
    {
        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(client.ClearSessionMcp(sessionId, out var error), error, "Could not clear MCP.");
    }

    private static SessionHostOutcome DetachMcp(IAhpClient client, string sessionId, JsonNode? raw)
    {
        var name = (raw as JsonObject)?["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            return Fail(JsonRpcNdjson.InvalidParams, "name is required.");
        }

        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(client.DetachSessionMcp(sessionId, name, out var error), error, "Could not detach MCP.");
    }

    private static SessionHostOutcome DropQueue(IAhpClient client, string sessionId)
    {
        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(client.DropQueue(sessionId, out var error), error, "Could not drop queue.");
    }

    private static SessionHostOutcome ClearQueue(IAhpClient client, string sessionId)
    {
        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(client.ClearQueue(sessionId, out var error), error, "Could not clear queue.");
    }

    private static SessionHostOutcome Stop(IAhpClient client, string sessionId)
    {
        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(client.StopTurn(sessionId, out var error), error, "Could not stop.");
    }

    private static SessionHostOutcome Steer(IAhpClient client, string sessionId, JsonNode? raw)
    {
        var text = (raw as JsonObject)?["text"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail(JsonRpcNdjson.InvalidParams, "text is required.");
        }

        if (client.FindSession(sessionId) is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        return Host(client.Steer(sessionId, text, out var error), error, "Could not steer.");
    }

    private static SessionHostOutcome Retry(IAhpClient client, string sessionId)
    {
        var session = client.FindSession(sessionId);
        if (session is null)
        {
            return Fail(JsonRpcNdjson.ServerError, "Thread not found.");
        }

        if (client.IsTurnActive(sessionId))
        {
            return Fail(JsonRpcNdjson.ServerError, "A turn is already in progress.");
        }

        if (session.Turns.Length == 0)
        {
            return Fail(JsonRpcNdjson.ServerError, "Nothing to retry.");
        }

        var last = session.Turns[^1];
        if (!(last.Status.IsCompleted || last.Status.IsFailed || last.Status.IsAborted))
        {
            return Fail(JsonRpcNdjson.ServerError, "Nothing to retry.");
        }

        var text = last.Items.OfType<Item.UserMessage>().Select(item => item.text).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail(JsonRpcNdjson.ServerError, "Nothing to retry.");
        }

        return Host(client.TryRecoverTurn(sessionId, last.Id, true, out var error), error, "Could not retry.");
    }

    private static SessionHostOutcome Host(bool ok, string? error, string fallback) =>
        ok ? new SessionHostOutcome(true, 0, null) : Fail(JsonRpcNdjson.ServerError, error ?? fallback);

    private static SessionHostOutcome Fail(int code, string error) => new(false, code, error);
}
