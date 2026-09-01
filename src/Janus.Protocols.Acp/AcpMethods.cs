namespace Janus.Protocols.Acp;

internal enum AcpInbound
{
    Initialize,
    SessionNew,
    SessionLoad,
    SessionPrompt,
    SessionCancel,
    SessionClose,
    SessionResume,
    SessionFork,
    SessionList,
    SessionRollback,
    SessionSetTitle,
    SessionSetCwd,
    SessionCompact,
    SessionForgetGrant,
    SessionRetry,
    SessionSteer,
    SessionStop,
    SessionClearQueue,
    SessionDropQueue,
    SessionDetachMcp,
    SessionClearMcp,
    SessionAttachMcp
}

internal static class AcpMethods
{
    public const int ProtocolVersion = 1;
    public const string Initialize = "initialize";
    public const string SessionNew = "session/new";
    public const string SessionLoad = "session/load";
    public const string SessionPrompt = "session/prompt";
    public const string SessionCancel = "session/cancel";
    public const string SessionClose = "session/close";
    public const string SessionResume = "session/resume";
    public const string SessionFork = "session/fork";
    public const string SessionList = "session/list";
    public const string SessionRollback = "session/rollback";
    public const string SessionSetTitle = "session/set_title";
    public const string SessionSetCwd = "session/set_cwd";
    public const string SessionCompact = "session/compact";
    public const string SessionForgetGrant = "session/forget_grant";
    public const string SessionRetry = "session/retry";
    public const string SessionSteer = "session/steer";
    public const string SessionStop = "session/stop";
    public const string SessionClearQueue = "session/clear_queue";
    public const string SessionDropQueue = "session/drop_queue";
    public const string SessionDetachMcp = "session/detach_mcp";
    public const string SessionClearMcp = "session/clear_mcp";
    public const string SessionAttachMcp = "session/attach_mcp";
    public const string SessionUpdate = "session/update";
    public const string SessionRequestPermission = "session/request_permission";

    public static string[] InboundNames => SessionInbound.Names();

    public static bool TryMatch(string? method, out AcpInbound inbound) =>
        SessionInbound.TryMatch(method, out inbound);

    public static bool RequiresInitialize(AcpInbound inbound) => inbound is not AcpInbound.Initialize;
}
