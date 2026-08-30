using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp;

public static class HostEngines
{
    public static ITurnEngine Create(bool fake, CompactSettings? compact = null)
    {
        IChatClient? summarize = null;
        if (!fake)
        {
            var settings = ChatClientFactory.FromEnvironment();
            if (settings is not null)
            {
                summarize = ChatClientFactory.CreateChatClient(settings);
            }
        }

        return new CompositeTurnEngine(
            ChatClientFactory.CreateEngine(fake, compact),
            new ExternalAcpTurnEngine(LoopbackAcp.ConnectAsync, compact, summarize));
    }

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
