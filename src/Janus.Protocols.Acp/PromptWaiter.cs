using System.Text.Json.Nodes;
using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Protocols.Acp;

internal static class PromptWaiter
{
    public static Task AfterHostCommand(AcpInbound inbound, JsonNode? raw, Func<string, Task> completeFirstUnbound)
    {
        if (inbound is not AcpInbound.SessionDropQueue)
        {
            return Task.CompletedTask;
        }

        var sessionId = (raw as JsonObject)?["sessionId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Task.CompletedTask;
        }

        return completeFirstUnbound(sessionId);
    }

    public static Task AfterAction(AhpAction action, Func<string, Task> completeUnboundAll)
    {
        if (action is not AhpAction.SessionPromptCleared cleared)
        {
            return Task.CompletedTask;
        }

        return completeUnboundAll(cleared.sessionId);
    }
}
