using System.Text.Json;
using Janus.Runtime;

namespace Janus.Host;

internal interface IConnectionObservation
{
    McpConnectionState State { get; }
}

/// <summary>The Host owns connections; Turns own leases on immutable configurations.</summary>
internal sealed class McpConnectionPool(Func<McpStartRequest, IMcpClient?> start) : IAsyncDisposable
{
    private readonly Dictionary<(string Id, string Hash, string Workspace, string Credentials), Connection> _connections = [];
    private readonly List<Task> _cleanup = [];
    private readonly HashSet<Connection> _owned = [];

    // Called under ScopedMcpRegistry's lock. A connection's own lock also guards captured Turn handles.
    private Connection Get(McpDefinition definition, string workspace, ResolvedMcpCredentials credentials)
    {
        var key = (definition.PoolId, definition.Info.ConfigHash, workspace, credentials.Fingerprint);
        if (!_connections.TryGetValue(key, out var connection) || connection.TransportClosed)
        {
            if (connection is not null)
            {
                _connections.Remove(key);
                _cleanup.Add(connection.Retire(revoke: false));
            }
            connection = new Connection(definition, workspace, credentials, start);
            _connections.Add(key, connection);
            _owned.Add(connection);
        }
        return connection;
    }

    internal IMcpClient Acquire(McpDefinition definition, string workspace, ResolvedMcpCredentials credentials) => Get(definition, workspace, credentials).Lease();

    internal bool Prepare(McpDefinition definition, string workspace, out string? error)
    {
        try { Get(definition, workspace, ResolvedMcpCredentials.Empty).EnsureStarted(); error = null; return true; }
        catch (Exception) { error = "Could not start MCP."; return false; }
    }

    internal McpConnectionState State(string id, string hash, string workspace) =>
        _connections.LastOrDefault(pair => pair.Key.Id == id && pair.Key.Hash == hash && pair.Key.Workspace == workspace).Value?.State ?? McpConnectionState.Disconnected;

    internal bool HasHandles(string id) => _owned.Any(connection => connection.PoolId == id && !connection.Completion.IsCompleted);

    internal void RetireObsolete(string workspace, IReadOnlyList<McpDefinition> definitions, string sessionId,
        IReadOnlyDictionary<string, ResolvedMcpCredentials> credentials)
    {
        var current = definitions.ToDictionary(d => d.PoolId, StringComparer.Ordinal);
        foreach (var pair in _connections.ToArray())
        {
            if (pair.Value.SessionId is not null && pair.Value.SessionId != sessionId) continue;
            if ((current.TryGetValue(pair.Key.Id, out var definition) &&
                    (definition.Info.ConfigHash != pair.Key.Hash || definition.Info.Enabled != pair.Value.FileEnabled ||
                    !credentials.TryGetValue(pair.Key.Id, out var resolved) || resolved.Fingerprint != pair.Key.Credentials)) ||
                (pair.Key.Workspace == workspace && !current.ContainsKey(pair.Key.Id)))
            {
                _connections.Remove(pair.Key);
                _cleanup.Add(pair.Value.Retire(revoke: false));
            }
        }
        _cleanup.RemoveAll(task => task.IsCompletedSuccessfully);
        _owned.RemoveWhere(connection => connection.Completion.IsCompleted);
    }

    internal IReadOnlyList<Task> Remove(string id, bool revoke) => Remove(connection => connection.PoolId == id, revoke);

    internal void Detach(string id, string hash, string workspace)
    {
        foreach (var key in _connections.Keys.Where(k => k.Id == id && k.Hash == hash && k.Workspace == workspace).ToArray())
            if (_connections.Remove(key, out var connection)) _cleanup.Add(connection.Retire(revoke: false));
    }

    internal IReadOnlyList<Task> RemoveSession(string sessionId, string? name, bool revoke) =>
        Remove(connection => connection.SessionId == sessionId && (name is null || connection.Name == name), revoke);

    internal IReadOnlyList<Task> RevokeAll() => Remove(_ => true, revoke: true);

    private IReadOnlyList<Task> Remove(Func<Connection, bool> matches, bool revoke)
    {
        var wait = new List<Task>();
        foreach (var pair in _connections.Where(pair => matches(pair.Value)).ToArray())
        {
            _connections.Remove(pair.Key);
            _cleanup.Add(pair.Value.Retire(revoke));
            wait.Add(pair.Value.ImmediateCleanup);
        }
        // Retired connections can still have Turn leases. Revocation must reach those too.
        if (revoke)
            foreach (var connection in _owned.Where(matches)) wait.Add(connection.Retire(revoke: true));
        return wait;
    }

    public async ValueTask DisposeAsync()
    {
        var connections = _owned.ToArray();
        _connections.Clear();
        _owned.Clear();
        await Task.WhenAll(connections.Select(connection => connection.Retire(revoke: true)).Concat(_cleanup)).ConfigureAwait(false);
        _cleanup.Clear();
    }

    private sealed class Connection(McpDefinition definition, string workspace, ResolvedMcpCredentials credentials, Func<McpStartRequest, IMcpClient?> start)
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IMcpClient? _inner;
        private bool _retired;
        private bool _revoked;
        private bool _disposing;
        private bool _failed;
        private int _leases;
        private int _calls;

        internal string PoolId => definition.PoolId;
        internal string Name => definition.Info.Name;
        internal string? SessionId => definition.SessionId;
        internal bool FileEnabled => definition.Info.Enabled;
        internal Task Completion => _completion.Task;
        internal bool TransportClosed { get { lock (_gate) return _inner is McpStdioClient { Closed: true }; } }
        internal bool IsRevoked { get { lock (_gate) return _revoked; } }
        internal string Redact(string text) => credentials.Redact(text);
        internal bool ContainsSecret(string text) => credentials.ContainsSecret(text);
        internal Task ImmediateCleanup { get { lock (_gate) return _disposing ? Completion : Task.CompletedTask; } }
        internal McpConnectionState State
        {
            get { lock (_gate) return _failed || _inner is McpStdioClient { Closed: true } ? McpConnectionState.Failed : _inner is null || _disposing ? McpConnectionState.Disconnected : McpConnectionState.Connected; }
        }

        internal IMcpClient Lease()
        {
            lock (_gate) _leases++;
            return new TurnLease(this, definition.Info.Name);
        }

        internal void EnsureStarted() { lock (_gate) _ = Client(); }

        internal Task Retire(bool revoke)
        {
            lock (_gate)
            {
                _retired = true;
                _revoked |= revoke;
                TryDispose();
                return Completion;
            }
        }

        private IMcpClient Client()
        {
            if (_revoked) throw new InvalidOperationException("MCP trust was revoked.");
            if (_disposing) throw new InvalidOperationException("MCP connection was released.");
            if (_inner is not null) return _inner;
            try
            {
                _inner = start(new McpStartRequest(definition, workspace, credentials))
                    ?? throw new InvalidOperationException();
                _failed = false;
                return _inner;
            }
            catch (Exception)
            {
                _failed = true;
                throw new InvalidOperationException("Could not start MCP server.");
            }
        }

        internal Task<T> Invoke<T>(Func<IMcpClient, Task<T>> action, bool discovery = false)
        {
            lock (_gate)
            {
                var client = Client();
                _calls++;
                try { return Complete(action(client), discovery); }
                catch (Exception ex)
                {
                    _calls--; TryDispose();
                    var safe = credentials.Redact(McpCallProjection.SanitizeOutput(ex.Message));
                    if (safe != ex.Message) throw new InvalidOperationException(safe);
                    throw;
                }
            }
        }

        private async Task<T> Complete<T>(Task<T> task, bool discovery)
        {
            try
            {
                var result = await task.ConfigureAwait(false);
                if (discovery) lock (_gate) _failed = false;
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (discovery) lock (_gate) _failed = true;
                var safe = credentials.Redact(McpCallProjection.SanitizeOutput(ex.Message));
                if (safe != ex.Message) throw new InvalidOperationException(safe);
                throw;
            }
            finally { lock (_gate) { _calls--; TryDispose(); } }
        }

        internal void Release()
        {
            lock (_gate) { _leases--; TryDispose(); }
        }

        private void TryDispose()
        {
            if (_disposing || !_retired || (!_revoked && (_leases != 0 || _calls != 0))) return;
            _disposing = true;
            // Never run potentially blocking transport teardown on the Host gate.
            _ = Task.Run(async () =>
            {
                try { if (_inner is not null) await _inner.DisposeAsync().ConfigureAwait(false); }
                catch (Exception) { /* Transport failures must not prevent Host cleanup. */ }
                finally { _completion.TrySetResult(); }
            });
        }

        private sealed class TurnLease(Connection connection, string name) : IMcpClient, IConnectionObservation
        {
            public McpConnectionState State => IsAvailable ? connection.State : McpConnectionState.Disconnected;
            private int _released;
            public string ServerName => name;
            public bool IsAvailable => Volatile.Read(ref _released) == 0 && !connection.IsRevoked;
            public string Redact(string text) => connection.Redact(text);
            public bool ContainsSecret(string text) => connection.ContainsSecret(text);
            public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken)
            {
                Check(cancellationToken);
                try
                {
                    var tools = await connection.Invoke(client => client.ListToolsAsync(cancellationToken), discovery: true).ConfigureAwait(false);
                    return tools.Where(tool => tool is not null && !ContainsSecret(tool.Name))
                        .Select(tool =>
                        {
                            var rawSchema = tool.InputSchema.GetRawText();
                            var safeSchema = Redact(rawSchema);
                            return new McpTool(tool.Name, Redact(tool.Description), safeSchema == rawSchema
                                ? tool.InputSchema : JsonSerializer.Deserialize<JsonElement>(safeSchema));
                        }).ToArray();
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested && connection.IsRevoked) { return []; }
            }
            public async Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
            {
                Check(cancellationToken);
                return Redact(McpCallProjection.SanitizeOutput(await connection.Invoke(client => client.CallAsync(name, arguments, cancellationToken)).ConfigureAwait(false)));
            }
            public Task<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
            {
                Check(cancellationToken);
                return connection.Invoke(client => client.CallToolAsync(name, arguments, cancellationToken));
            }
            private void Check(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _released) != 0) throw new InvalidOperationException("MCP Turn lease was released.");
            }
            public ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) connection.Release();
                return ValueTask.CompletedTask;
            }
        }
    }
}
