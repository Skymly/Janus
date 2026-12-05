using System.Text.Json;
using Janus.Runtime;

namespace Janus.Host;

internal sealed class RevocableMcpClient(IMcpClient inner) : IMcpClient
{
    private readonly object _gate = new();
    private bool _revoked;
    private int _disposed;

    public string ServerName => inner.ServerName;

    internal void Revoke()
    {
        lock (_gate)
        {
            _revoked = true;
        }
    }

    public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_revoked)
            {
                return Task.FromResult<IReadOnlyList<McpTool>>([]);
            }

            return CompleteListAsync(inner.ListToolsAsync(cancellationToken), cancellationToken);
        }
    }

    private async Task<IReadOnlyList<McpTool>> CompleteListAsync(Task<IReadOnlyList<McpTool>> task, CancellationToken cancellationToken)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested && IsRevoked())
        {
            return [];
        }
    }

    private bool IsRevoked()
    {
        lock (_gate)
        {
            return _revoked;
        }
    }

    public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_revoked)
            {
                throw new InvalidOperationException("MCP trust was revoked.");
            }

            return inner.CallAsync(name, arguments, cancellationToken);
        }
    }

    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 ? inner.DisposeAsync() : ValueTask.CompletedTask;
}
