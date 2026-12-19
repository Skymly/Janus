using System.Runtime.CompilerServices;

namespace Janus.Runtime;

internal sealed class ModelTurnEngine(CompactSettings? compact, ModelSettings? defaultSettings = null) : ITurnEngine, IAsyncDisposable
{
    private readonly ScriptedTurnEngine _scripted = new(compact);
    private readonly Lazy<IReadOnlyList<IMcpClient>> _mcp = new(ChatClientFactory.CreateMcpClients);
    public bool SupportsImageInput(ModelSettings model, string wireModel) => true;

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var chosen = request.Model ?? defaultSettings;
        if (chosen is null)
        {
            if (request.ImagePrompt != null)
            {
                yield return new TurnFailedEvent(request.ThreadId, request.TurnId, "No image input model configured.");
                yield break;
            }
            await foreach (var ev in _scripted.RunAsync(request, approvals, mailbox, cancellationToken).ConfigureAwait(false))
            {
                yield return ev;
            }

            yield break;
        }

        var caps = request.ModelCapabilities ?? ModelCapabilityRegistry.Resolve(chosen.ProviderId, chosen.Model, null, chosen.BaseUrl);
        var effective = ModelCapabilityRegistry.ResolveEffective(request.ModelOptions, caps);
        using var client = ChatClientFactory.CreateChatClient(chosen, request.ThreadId, effective);
        await using var engine = new CodingLiteTurnEngine(client, compact: compact) { BoundRoute = TurnInstructions.DescribeRoute(chosen) };
        var modelRequest = request with
        {
            Model = chosen,
            ModelCapabilities = caps,
            ExtraMcp = request.HostManagesMcp ? request.Extra : _mcp.Value.Concat(request.Extra).ToArray()
        };
        await foreach (var ev in engine.RunAsync(modelRequest, approvals, mailbox, cancellationToken).ConfigureAwait(false))
        {
            yield return ev;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_mcp.IsValueCreated)
        {
            foreach (var client in _mcp.Value)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
