using Janus.Host;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

public static class HostEngines
{
    public static ITurnEngine Create(bool fake) =>
        new CompositeTurnEngine(
            ChatClientFactory.CreateEngine(fake),
            new ExternalAcpTurnEngine(LoopbackAcp.ConnectAsync));

    public static Task<LocalAhpSession> ListenOrAttachAsync(
        bool fake,
        string? dataDirectory = null,
        int? port = null,
        CancellationToken cancellationToken = default) =>
        LocalAhp.ListenOrAttachAsync(
            dataDirectory ?? LocalAhp.DefaultDataDirectory,
            Create(fake),
            port ?? LocalAhp.ResolvePort(),
            cancellationToken);

    public static Task<LocalAhpSession> ListenAsync(
        bool fake,
        string? dataDirectory = null,
        int? port = null,
        CancellationToken cancellationToken = default) =>
        LocalAhp.ListenAsync(
            dataDirectory ?? LocalAhp.DefaultDataDirectory,
            Create(fake),
            port ?? LocalAhp.ResolvePort(),
            cancellationToken);
}
