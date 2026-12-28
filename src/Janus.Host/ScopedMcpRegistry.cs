using System.Collections.Immutable;
using System.Text.Json;
using Janus.Runtime;
using Janus.Ahp;

namespace Janus.Host;

/// <summary>Only the Host reads definitions, persists decisions, and owns executable connections.</summary>
internal sealed class ScopedMcpRegistry(string dataDirectory, SessionMcpDefinitions sessionDefinitions, Func<McpStartRequest, IMcpClient?> start,
    PluginCatalog plugins) : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly string _statePath = Path.Combine(dataDirectory, "customizations", "mcp-state.json");
    private readonly McpConnectionPool _pool = new(start);
    private readonly McpCredentialStore _credentials = new(dataDirectory);
    private readonly List<Task> _cleanup = [];
    private RegistryState? _state;

    internal McpDiscoveryResult Discover(Session session, IReadOnlyList<PluginPackage>? packages = null)
    {
        var workspace = Workspace(session);
        packages ??= plugins.Active(workspace);
        var scan = Scan(session, packages);
        var rules = scan.View.RuntimeSupported ? StaticRuleLoader.Load(dataDirectory, workspace, plugins: packages) : StaticRulesSnapshot.Empty;
        lock (_gate) return Project(scan, session) with { RuleCharacters = rules.Text.Length, RulesTruncated = rules.Truncated };
    }

    private McpDiscoveryResult Project(McpScan scan, Session session)
    {
        var state = State();
        var workspace = McpDiscovery.Scope(Workspace(session));
        var definitions = scan.Definitions.ToDictionary(d => d.Info.DefinitionId, StringComparer.Ordinal);
        var supportsMcp = scan.View.RuntimeSupported || scan.View.ExternalMode;
        return scan.View with
        {
            Definitions = scan.View.Definitions.Select(info =>
            {
                if (info.Source == McpDefinitionSource.SessionOverride)
                {
                    var bindingReason = !supportsMcp ? McpAvailability.UnsupportedRuntime
                        : !scan.View.WorkModeAllowsMcp ? McpAvailability.ReadOnlyWorkMode
                        : info.Status == McpDefinitionStatus.Missing ? McpAvailability.Missing
                        : !info.Trusted ? McpAvailability.TrustRequired : McpAvailability.Ready;
                    return info with
                    {
                        Effective = bindingReason == McpAvailability.Ready, Reason = bindingReason,
                        CanRevokeTrust = info.Trusted || _pool.HasHandles("thread:" + session.Id + ":" + info.Name),
                        Connection = _pool.State("thread:" + session.Id + ":" + info.Name, info.ConfigHash, workspace)
                    };
                }
                var preference = state.Definitions.GetValueOrDefault(info.DefinitionId);
                var enabled = preference?.Enabled ?? info.Enabled;
                var trusted = preference?.TrustedHash == info.ConfigHash || !state.RequireExplicitTrust && info.Source == McpDefinitionSource.Environment && preference is null;
                var over = GetOverride(state, session.Id, info.Name);
                var modes = definitions[info.DefinitionId].Modes;
                var credentials = _credentials.Describe(definitions[info.DefinitionId]);
                var reason = !info.IsPreferred ? McpAvailability.Overridden
                    : !supportsMcp ? McpAvailability.UnsupportedRuntime
                    : !scan.View.WorkModeAllowsMcp ? McpAvailability.ReadOnlyWorkMode
                    : modes.Length > 0 && !modes.Contains(session.Mode, StringComparer.Ordinal) ? McpAvailability.ModeExcluded
                    : over == McpOverride.Disable ? McpAvailability.DisabledForSession
                    : !enabled && over != McpOverride.Enable ? McpAvailability.DisabledAtSource
                    : !trusted ? McpAvailability.TrustRequired
                    : credentials.Any(c => !c.Available) ? McpAvailability.CredentialMissing : McpAvailability.Ready;
                return info with
                {
                    Enabled = enabled, Trusted = trusted, CanRevokeTrust = trusted || preference?.TrustedHash is not null, Override = over, Reason = reason,
                    Effective = reason == McpAvailability.Ready,
                    Credentials = credentials,
                    Status = trusted && info.Source != McpDefinitionSource.Environment ? McpDefinitionStatus.Trusted : info.Status,
                    Connection = _pool.State(info.DefinitionId, info.ConfigHash, workspace)
                };
            }).ToImmutableArray(),
            Diagnostics = state.RequireExplicitTrust
                ? scan.View.Diagnostics.Add(new(McpDefinitionSource.Global, "customizations/mcp-state.json", "MCP decisions could not be recovered. Confirm each definition explicitly."))
                : scan.View.Diagnostics
        };
    }

    internal IReadOnlyList<IMcpClient> Snapshot(Session session, IReadOnlyList<PluginPackage> packages)
    {
        var scan = Scan(session, packages);
        lock (_gate)
        {
            var view = Project(scan, session);
            var workspace = McpDiscovery.Scope(Workspace(session));
            var credentials = new Dictionary<string, ResolvedMcpCredentials>(StringComparer.Ordinal);
            foreach (var definition in scan.Definitions)
                if (_credentials.TryResolve(definition, out var resolved)) credentials[definition.PoolId] = resolved;
            _pool.RetireObsolete(workspace, scan.Definitions, session.Id, credentials);
            var selected = view.Definitions.Where(info => info.Effective)
                .ToDictionary(info => info.DefinitionId, StringComparer.Ordinal);
            return scan.Definitions.Where(d => selected.ContainsKey(d.Info.DefinitionId) && credentials.ContainsKey(d.PoolId))
                .Select(d => _pool.Acquire(d, workspace, credentials[d.PoolId])).ToArray();
        }
    }

    internal IMcpClient? Reconnect(Session session, string id, string hash)
    {
        var scan = Scan(session);
        lock (_gate)
        {
            var row = Project(scan, session).Definitions.FirstOrDefault(d => d.DefinitionId == id && d.ConfigHash == hash);
            if (row is not { Effective: true, Trusted: true, Connection: not McpConnectionState.Connected }) return null;
            var definition = scan.Definitions.Single(d => d.Info.DefinitionId == id);
            if (!_credentials.TryResolve(definition, out var credentials)) return null;
            var workspace = McpDiscovery.Scope(Workspace(session));
            _pool.Detach(definition.PoolId, hash, workspace);
            return _pool.Acquire(definition, workspace, credentials);
        }
    }

    internal bool Describe(Session session, string id, string hash, out string preview, out string? error)
    {
        preview = "";
        if (!Find(session, id, hash, out var found, out error)) return false;
        var definition = found!;
        preview = definition.Target switch
        {
            McpRemoteTarget remote => JsonSerializer.Serialize(new { transport = remote.Transport, url = remote.Url.OriginalString, modes = definition.Modes, credentials = definition.Credentials }),
            McpLaunch launch => JsonSerializer.Serialize(new { command = launch.Command, arguments = launch.Arguments, modes = definition.Modes, credentials = definition.Credentials }),
            _ => throw new InvalidOperationException("Unknown MCP transport.")
        };
        return true;
    }

    internal bool SetTrust(Session session, string id, string hash, bool trusted, out string? error) =>
        Update(session, id, hash, trusted, null, out error);

    internal bool SetEnabled(Session session, string id, string hash, bool enabled, out string? error) =>
        Update(session, id, hash, null, enabled, out error);

    private bool Update(Session session, string id, string hash, bool? trust, bool? enabled, out string? error)
    {
        // Re-read and compare the exact reviewed configuration before saving a decision.
        var found = Find(session, id, hash, out var definition, out error);
        if (definition?.SessionId is not null) { error = "Use the Thread binding controls for this definition."; return false; }
        lock (_gate)
        {
            var state = State();
            // Revocation also reaches a reviewed configuration that has since been edited or deleted.
            if (!found && !(trust == false && state.Definitions.GetValueOrDefault(id)?.TrustedHash == hash)) return false;
            var current = state.Definitions.GetValueOrDefault(id)
                ?? new Preference(definition?.Info.Source == McpDefinitionSource.Environment ? hash : null, null);
            var next = state with { Definitions = new(state.Definitions, StringComparer.Ordinal) };
            next.Definitions[id] = new(trust.HasValue ? trust.Value ? hash : null : current.TrustedHash, enabled ?? current.Enabled);
            if (!Save(next, out error)) return false;
            if (trust == false) _cleanup.AddRange(_pool.Remove(id, revoke: true));
            else if (enabled == false) _cleanup.AddRange(_pool.Remove(id, revoke: false));
            return true;
        }
    }

    internal bool SetOverride(Session session, string name, McpOverride value, out string? error)
    {
        if (!Enum.IsDefined(value) || string.IsNullOrWhiteSpace(name) ||
            value != McpOverride.Inherit && !Scan(session).Definitions.Any(d => d.Info.Name == name))
        {
            error = "MCP definition or override is invalid.";
            return false;
        }
        lock (_gate)
        {
            var state = State();
            var next = state with { Overrides = new(state.Overrides, StringComparer.Ordinal) };
            var overrides = new Dictionary<string, McpOverride>(state.Overrides.GetValueOrDefault(session.Id) ?? [], StringComparer.Ordinal);
            if (value == McpOverride.Inherit) overrides.Remove(name); else overrides[name] = value;
            next.Overrides[session.Id] = overrides;
            return Save(next, out error);
        }
    }

    internal bool ForkOverrides(string sourceSessionId, string sessionId, out string? error)
    {
        lock (_gate)
        {
            var state = State();
            if (!state.Overrides.TryGetValue(sourceSessionId, out var overrides) || overrides.Count == 0)
            {
                error = null;
                return true;
            }
            var next = state with { Overrides = new(state.Overrides, StringComparer.Ordinal) };
            next.Overrides[sessionId] = new(overrides, StringComparer.Ordinal);
            return Save(next, out error);
        }
    }

    private bool Find(Session session, string id, string hash, out McpDefinition? definition, out string? error)
    {
        definition = Scan(session).Definitions.FirstOrDefault(d => d.Info.DefinitionId == id && d.Info.ConfigHash == hash);
        error = definition is null ? "MCP definition changed or is missing; reload and review it again." : null;
        return definition is not null;
    }

    private RegistryState State()
    {
        if (_state is not null) return _state;
        try
        {
            _state = File.Exists(_statePath) ? JsonSerializer.Deserialize<RegistryState>(File.ReadAllText(_statePath)) : new([], []);
            if (_state?.Definitions is null || _state.Overrides is null || _state.Definitions.Values.Any(v => v is null) ||
                _state.Overrides.Values.Any(v => v is null)) throw new JsonException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _state = new([], [], RequireExplicitTrust: true);
        }
        return _state;
    }

    private bool Save(RegistryState state, out string? error)
    {
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            temporary = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, _statePath, overwrite: true);
            _state = state;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = "Could not save MCP decisions.";
            return false;
        }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static McpOverride GetOverride(RegistryState state, string sessionId, string name) =>
        state.Overrides.GetValueOrDefault(sessionId)?.GetValueOrDefault(name) ?? McpOverride.Inherit;

    private string Workspace(Session session) => WorkspacePath.Resolve(dataDirectory, session.Mode, session.Workspace);

    private McpScan Scan(Session session, IReadOnlyList<PluginPackage>? packages = null)
    {
        var scan = McpDiscovery.Scan(dataDirectory, session, packages ?? plugins.Active(Workspace(session)));
        var definitions = scan.Definitions.ToList();
        var rows = scan.View.Definitions.Select(info =>
        {
            if (info.Source != McpDefinitionSource.SessionOverride) return info;
            var launch = sessionDefinitions.Find(info.Name, info.DefinitionId);
            if (launch is null) return info with { Status = McpDefinitionStatus.Missing, Trusted = false };
            definitions.Add(new(info, launch, []) { SessionId = session.Id });
            return info;
        }).ToImmutableArray();
        return new(scan.View with { Definitions = rows }, definitions);
    }

    internal bool PrepareSession(Session session, string name, string id, out string? error)
    {
        var definition = Scan(session).Definitions.FirstOrDefault(d => d.SessionId == session.Id && d.Info.Name == name && d.Info.DefinitionId == id);
        if (definition is null) { error = "MCP definition is missing; register it again."; return false; }
        lock (_gate) return _pool.Prepare(definition, McpDiscovery.Scope(Workspace(session)), out error);
    }

    internal IReadOnlyList<Task> RemoveSession(string sessionId, string? name = null, bool revoke = true)
    {
        lock (_gate) return _pool.RemoveSession(sessionId, name, revoke);
    }

    internal void RetirePlugin(PluginPackage package)
    {
        lock (_gate)
            foreach (var server in package.McpServers) _cleanup.AddRange(_pool.Remove(server.PoolId, revoke: false));
    }

    internal IReadOnlyList<Task> RevokeAll()
    {
        lock (_gate) return _pool.RevokeAll();
    }

    internal IReadOnlyList<Task> TakeCleanup()
    {
        lock (_gate) { var tasks = _cleanup.ToArray(); _cleanup.Clear(); return tasks; }
    }

    internal bool SaveCredential(Session session, string id, string hash, string variable, string secret, out string? error)
    {
        if (!Find(session, id, hash, out var definition, out error)) return false;
        lock (_gate)
        {
            if (!_credentials.Save(definition!, variable, secret, out error)) return false;
            _cleanup.AddRange(_pool.Remove(definition!.PoolId, revoke: false));
            return true;
        }
    }

    internal bool ForgetCredential(Session session, string id, string hash, string variable, out string? error)
    {
        if (!Find(session, id, hash, out var definition, out error)) return false;
        lock (_gate)
        {
            if (!_credentials.Forget(definition!, variable, out error)) return false;
            _cleanup.AddRange(_pool.Remove(definition!.PoolId, revoke: false));
            return true;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate) return _pool.DisposeAsync();
    }

    private sealed record Preference(string? TrustedHash, bool? Enabled);
    private sealed record RegistryState(Dictionary<string, Preference> Definitions, Dictionary<string, Dictionary<string, McpOverride>> Overrides, bool RequireExplicitTrust = false);
}
