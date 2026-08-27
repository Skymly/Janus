namespace Janus.Protocols.Acp;

internal enum AcpInbound
{
    Initialize,
    SessionNew,
    SessionLoad,
    SessionPrompt,
    SessionCancel
}

internal static class AcpMethods
{
    public const int ProtocolVersion = 1;
    public const string Initialize = "initialize";
    public const string SessionNew = "session/new";
    public const string SessionLoad = "session/load";
    public const string SessionPrompt = "session/prompt";
    public const string SessionCancel = "session/cancel";
    public const string SessionUpdate = "session/update";
    public const string SessionRequestPermission = "session/request_permission";

    public static readonly string[] InboundNames =
    [
        Initialize,
        SessionNew,
        SessionLoad,
        SessionPrompt,
        SessionCancel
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
            default:
                inbound = default;
                return false;
        }
    }

    public static bool RequiresInitialize(AcpInbound inbound) => inbound is not AcpInbound.Initialize;
}
