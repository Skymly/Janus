using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

internal static class SessionInbound
{
    private readonly record struct Kind(string Method, AcpInbound Inbound, string? Capability);

    private static readonly Kind[] Kinds =
    [
        new(AcpMethods.Initialize, AcpInbound.Initialize, null),
        new(AcpMethods.SessionNew, AcpInbound.SessionNew, null),
        new(AcpMethods.SessionLoad, AcpInbound.SessionLoad, null),
        new(AcpMethods.SessionPrompt, AcpInbound.SessionPrompt, null),
        new(AcpMethods.SessionCancel, AcpInbound.SessionCancel, null),
        new(AcpMethods.SessionClose, AcpInbound.SessionClose, "close"),
        new(AcpMethods.SessionResume, AcpInbound.SessionResume, "resume"),
        new(AcpMethods.SessionFork, AcpInbound.SessionFork, "fork"),
        new(AcpMethods.SessionList, AcpInbound.SessionList, "list"),
        new(AcpMethods.SessionRollback, AcpInbound.SessionRollback, "rollback"),
        new(AcpMethods.SessionSetTitle, AcpInbound.SessionSetTitle, "title"),
        new(AcpMethods.SessionSetCwd, AcpInbound.SessionSetCwd, "setCwd"),
        new(AcpMethods.SessionCompact, AcpInbound.SessionCompact, "compact"),
        new(AcpMethods.SessionForgetGrant, AcpInbound.SessionForgetGrant, "forgetGrant"),
        new(AcpMethods.SessionRetry, AcpInbound.SessionRetry, "retry"),
        new(AcpMethods.SessionSteer, AcpInbound.SessionSteer, "steer"),
        new(AcpMethods.SessionStop, AcpInbound.SessionStop, "stop"),
        new(AcpMethods.SessionClearQueue, AcpInbound.SessionClearQueue, "clearQueue"),
        new(AcpMethods.SessionDropQueue, AcpInbound.SessionDropQueue, "dropQueue"),
        new(AcpMethods.SessionDetachMcp, AcpInbound.SessionDetachMcp, "detachMcp"),
        new(AcpMethods.SessionClearMcp, AcpInbound.SessionClearMcp, "clearMcp"),
        new(AcpMethods.SessionAttachMcp, AcpInbound.SessionAttachMcp, "attachMcp")
    ];

    public static string[] Names()
    {
        var names = new string[Kinds.Length];
        for (var i = 0; i < Kinds.Length; i++)
        {
            names[i] = Kinds[i].Method;
        }

        return names;
    }

    public static JsonObject Capabilities()
    {
        var capabilities = new JsonObject { ["setTitle"] = new JsonObject() }; // Older Janus clients.
        foreach (var kind in Kinds)
        {
            if (kind.Capability is { } name)
            {
                capabilities[name] = new JsonObject();
            }
        }

        return capabilities;
    }

    public static bool TryMatch(string? method, out AcpInbound inbound)
    {
        foreach (var kind in Kinds)
        {
            if (kind.Method == method)
            {
                inbound = kind.Inbound;
                return true;
            }
        }

        inbound = default;
        return false;
    }
}
