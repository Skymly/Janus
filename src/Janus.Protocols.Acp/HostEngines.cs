using Janus.Host;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

public static class HostEngines
{
    public static ITurnEngine Create(bool fake, CompactSettings? compact = null)
    {
        var command = fake ? null : Environment.GetEnvironmentVariable("JANUS_ACP_CLIENT_COMMAND");
        var args = string.IsNullOrWhiteSpace(command) ? null : Environment.GetEnvironmentVariable("JANUS_ACP_CLIENT_ARGS");
        var external = string.IsNullOrWhiteSpace(command)
            ? new ExternalAcpTurnEngine(LoopbackAcp.ConnectAsync, compact)
            : new ExternalAcpTurnEngine((workspace, token) => AcpProcess.ConnectAsync(command, args, workspace, token), compact);
        return new CompositeTurnEngine(
            fake ? new ScriptedTurnEngine(compact) : ChatClientFactory.CreateModelTurnEngine(compact),
            external) { IsScripted = fake };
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
            cancellationToken,
            fake ? null : () => ProviderResolution.FromProcess());

    public static Task<LocalAhpSession> ListenAsync(
        bool fake,
        string? dataDirectory = null,
        int? port = null,
        CancellationToken cancellationToken = default) =>
        LocalAhp.ListenAsync(
            dataDirectory ?? LocalAhp.DefaultDataDirectory,
            Create(fake),
            port ?? LocalAhp.ResolvePort(),
            cancellationToken,
            fake ? null : () => ProviderResolution.FromProcess());
}
