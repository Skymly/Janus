using Janus.Host;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

public static class HostEngines
{
    public static ITurnEngine Create(bool fake, CompactSettings? compact = null, bool isolateSessions = false,
        Func<Microsoft.Extensions.AI.IChatClient>? modelClient = null)
    {
        var command = fake ? null : Environment.GetEnvironmentVariable("JANUS_ACP_CLIENT_COMMAND");
        var args = string.IsNullOrWhiteSpace(command) ? null : Environment.GetEnvironmentVariable("JANUS_ACP_CLIENT_ARGS");
        var external = string.IsNullOrWhiteSpace(command)
            ? new ExternalAcpTurnEngine(LoopbackAcp.ConnectAsync, compact)
            : new ExternalAcpTurnEngine((workspace, token) => AcpProcess.ConnectAsync(command, args, workspace, token), compact);
        return new CompositeTurnEngine(
            fake ? new ScriptedTurnEngine(compact) : ChatClientFactory.CreateModelTurnEngine(compact),
            external) { IsScripted = fake, IsolateSessions = isolateSessions, ModelClient = modelClient };
    }

    public static Task<LocalAhpSession> ListenOrAttachAsync(
        bool fake,
        string? dataDirectory = null,
        int? port = null,
        CancellationToken cancellationToken = default) =>
        LocalGateway.ConnectAsync(
            dataDirectory ?? LocalAhp.DefaultDataDirectory,
            port ?? LocalAhp.ResolvePort(),
            fake, cancellationToken);

    public static Task<LocalAhpSession> ListenAsync(
        bool fake,
        string? dataDirectory = null,
        int? port = null,
        CancellationToken cancellationToken = default) =>
        LocalAhp.ListenAsync(
            dataDirectory ?? LocalAhp.DefaultDataDirectory,
            Create(fake, isolateSessions: true),
            port ?? LocalAhp.ResolvePort(),
            cancellationToken,
            fake ? null : () => ProviderResolution.FromProcess());
}
