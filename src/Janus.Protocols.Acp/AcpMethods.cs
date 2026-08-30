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
    SessionList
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
    public const string SessionUpdate = "session/update";
    public const string SessionRequestPermission = "session/request_permission";

    public static readonly string[] InboundNames =
    [
        Initialize,
        SessionNew,
        SessionLoad,
        SessionPrompt,
        SessionCancel,
        SessionClose,
        SessionResume,
        SessionFork,
        SessionList
    ];

    public static bool TryMatch(string? method, out AcpInbound inbound)
    {
        switch (method)
        {
            case Initialize:
                inbound = AcpInbound.Initialize;
                return true;
            case SessionNew:
                inbound = AcpInbound.SessionNew;
                return true;
            case SessionLoad:
                inbound = AcpInbound.SessionLoad;
                return true;
            case SessionPrompt:
                inbound = AcpInbound.SessionPrompt;
                return true;
            case SessionCancel:
                inbound = AcpInbound.SessionCancel;
                return true;
            case SessionClose:
                inbound = AcpInbound.SessionClose;
                return true;
            case SessionResume:
                inbound = AcpInbound.SessionResume;
                return true;
            case SessionFork:
                inbound = AcpInbound.SessionFork;
                return true;
            case SessionList:
                inbound = AcpInbound.SessionList;
                return true;
            default:
                inbound = default;
                return false;
        }
    }

    public static bool RequiresInitialize(AcpInbound inbound) => inbound is not AcpInbound.Initialize;
}
