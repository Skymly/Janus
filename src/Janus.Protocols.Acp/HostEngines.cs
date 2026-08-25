using Janus.Runtime;

namespace Janus.Protocols.Acp;

public static class HostEngines
{
    public static ITurnEngine Create(bool fake) =>
        new CompositeTurnEngine(
            ChatClientFactory.CreateEngine(fake),
            new ExternalAcpTurnEngine(LoopbackAcp.ConnectAsync));
}
