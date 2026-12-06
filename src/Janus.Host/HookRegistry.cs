using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Janus.Runtime;
using AhpThread = Janus.Ahp.Thread;
using ScopedPath = Janus.Runtime.WorkspacePath;

namespace Janus.Host;

internal sealed class HookRegistry(string dataDirectory)
{
    private const string StateFile = "customizations/hooks-state.json";
    private static readonly JsonSerializerOptions DefinitionJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
    private static readonly string[] StandardEnvironment =
    [
        "PATH", "PATHEXT", "SystemRoot", "WINDIR", "ComSpec", "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH",
        "TEMP", "TMP", "TMPDIR", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
        "DOTNET_ROOT", "PSModulePath", "LANG", "LC_ALL"
    ];

    private readonly object _gate = new();
    private readonly CustomizationCredentialStore _credentials = new(dataDirectory, "Hook");
    private readonly Dictionary<string, object> _launchGrants = new(StringComparer.Ordinal);
    private HookState? _state;
    private bool _stateUnreadable;

    private sealed class Configuration
    {
        public string? Event { get; set; }
        public string? Command { get; set; }
        public string[] Args { get; set; } = [];
        public string[] Modes { get; set; } = [];
        public string? Tool { get; set; }
        public bool Enabled { get; set; } = true;
        public int? TimeoutMs { get; set; }
        public int? OutputChars { get; set; }
        public Dictionary<string, McpCredentialReference> Credentials { get; set; } = [];
    }

    private sealed record Definition(HookInfo Info, Configuration Config, string? Executable)
    {
        internal CredentialBindings Bindings => new(Info.DefinitionId, Info.ConfigHash, Config.Credentials);
    }

    private sealed record HookState(Dictionary<string, string> Trusted, Dictionary<string, Dictionary<string, HookOverride>> Overrides);

    internal HookDiscovery Discover(AhpThread thread, string workspace)
    {
        var diagnostics = new List<KnowledgeDiagnostic>();
        var definitions = Scan(workspace, diagnostics);
        lock (_gate)
        {
            var rows = Select(thread, workspace, definitions).Select(item => item.Info).ToImmutableArray();
            if (_stateUnreadable) diagnostics.Add(new(KnowledgeScope.Global, StateFile, "Hook decisions are unreadable; trust must be confirmed again."));
            return new(rows, diagnostics.ToImmutableArray());
        }
    }

    internal ImmutableArray<TurnHook> Snapshot(AhpThread thread, string workspace)
    {
        if (thread.Mode is not ("coding" or "cowork") || thread.Mode == "coding" && !WorkModes.Resolve(thread.WorkModeOrNull).AllowRunCommand)
            return [];

        if (!Directory.Exists(workspace)) return [];
        string workingDirectory;
        try { workingDirectory = ScopedPath.CanonicalDirectory(workspace); }
        catch (Exception ex) when (CustomizationFiles.Unavailable(ex)) { return []; }

        var definitions = Scan(workspace, []);
        lock (_gate)
        {
            return Select(thread, workspace, definitions).Where(item => item.Info.Availability == HookAvailability.Ready)
                .Select(item => Bind(item.Definition, workingDirectory, item.Credentials!)).ToImmutableArray();
        }
    }

    private IEnumerable<(Definition Definition, HookInfo Info, ResolvedMcpCredentials? Credentials)> Select(
        AhpThread thread, string workspace, IReadOnlyList<Definition> definitions)
    {
        var state = State();
        var overrides = state.Overrides.GetValueOrDefault(thread.Id);
        foreach (var group in definitions.GroupBy(definition => definition.Info.Name, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var preferred = true;
            foreach (var definition in group.OrderByDescending(definition => definition.Info.Scope))
            {
                var info = definition.Info;
                var trustedHash = state.Trusted.GetValueOrDefault(info.DefinitionId);
                var trusted = trustedHash == info.ConfigHash;
                var preference = overrides?.GetValueOrDefault(info.Name) ?? HookOverride.Inherit;
                ResolvedMcpCredentials? credentials = null;
                var availability = !preferred ? HookAvailability.Overridden
                    : thread.Mode is not ("coding" or "cowork") ? HookAvailability.UnsupportedRuntime
                    : thread.Mode == "coding" && !WorkModes.Resolve(thread.WorkModeOrNull).AllowRunCommand ? HookAvailability.ReadOnlyWorkMode
                    : definition.Config.Modes.Length > 0 && !definition.Config.Modes.Contains(thread.Mode, StringComparer.Ordinal) ? HookAvailability.ModeExcluded
                    : preference == HookOverride.Disable || preference == HookOverride.Inherit && !info.Enabled ? HookAvailability.Disabled
                    : !trusted ? HookAvailability.TrustRequired
                    : !Directory.Exists(workspace) ? HookAvailability.WorkspaceMissing
                    : definition.Executable is null ? HookAvailability.CommandMissing
                    : !_credentials.TryResolve(definition.Bindings, out credentials) ? HookAvailability.CredentialMissing : HookAvailability.Ready;
                yield return (definition, info with { Trusted = trusted, CanRevokeTrust = trustedHash is not null, Override = preference, Availability = availability }, credentials);
                preferred = false;
            }
        }
    }

    private TurnHook Bind(Definition definition, string workingDirectory, ResolvedMcpCredentials credentials)
    {
        var info = definition.Info;
        var config = definition.Config;
        if (!_launchGrants.TryGetValue(info.DefinitionId, out var grant)) _launchGrants[info.DefinitionId] = grant = new object();
        bool HasGrant() => ReferenceEquals(_launchGrants.GetValueOrDefault(info.DefinitionId), grant);
        bool IsTrusted() { lock (_gate) return HasGrant(); }
        var start = new ProcessStartInfo(definition.Executable!)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in config.Args) start.ArgumentList.Add(arg);
        start.Environment.Clear();
        foreach (var name in StandardEnvironment)
            if (Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        foreach (var (name, value) in credentials.Environment) start.Environment[name] = value;

        Process? Start(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return HasGrant() ? Process.Start(start) ?? throw new InvalidOperationException("Hook process could not start.") : null;
            }
        }

        return new(info.DefinitionId, info.Name, info.Stage, info.Tool, config.TimeoutMs, config.OutputChars, IsTrusted, Start, credentials.ContainsSecret);
    }

    internal bool Describe(string workspace, string id, string hash, out string preview, out string? error)
    {
        var definition = Find(workspace, id, hash);
        preview = definition is null ? "" : JsonSerializer.Serialize(new
        {
            executable = definition.Executable, definition.Config.Event, definition.Config.Command, definition.Config.Args,
            definition.Config.Tool, definition.Config.Modes, definition.Config.TimeoutMs, definition.Config.OutputChars, definition.Config.Credentials
        }, DefinitionJson);
        error = definition is null ? "Hook definition changed or is missing; reload and review it again." : null;
        return definition is not null;
    }

    internal bool SetTrust(string workspace, string id, string hash, bool trusted, out string? error)
    {
        var definition = Find(workspace, id, hash);
        lock (_gate)
        {
            var state = State();
            if (definition is null && (trusted || state.Trusted.GetValueOrDefault(id) != hash))
            {
                error = "Hook definition changed or is missing; reload and review it again.";
                return false;
            }
            var next = state with { Trusted = new(state.Trusted, StringComparer.Ordinal) };
            if (trusted) next.Trusted[id] = hash;
            else next.Trusted.Remove(id);
            if (!Save(next, out error)) return false;
            if (!trusted) _launchGrants.Remove(id);
            return true;
        }
    }

    internal bool SetOverride(string threadId, string workspace, string name, HookOverride value, out string? error)
    {
        if (!Enum.IsDefined(value) || !CustomizationFiles.ValidName(name) ||
            value != HookOverride.Inherit && !Scan(workspace, []).Any(definition => definition.Info.Name == name))
        {
            error = "Hook definition or override is invalid.";
            return false;
        }
        lock (_gate)
        {
            var state = State();
            var next = state with { Overrides = new(state.Overrides, StringComparer.Ordinal) };
            var overrides = new Dictionary<string, HookOverride>(state.Overrides.GetValueOrDefault(threadId) ?? [], StringComparer.Ordinal);
            if (value == HookOverride.Inherit) overrides.Remove(name); else overrides[name] = value;
            if (overrides.Count == 0) next.Overrides.Remove(threadId); else next.Overrides[threadId] = overrides;
            return Save(next, out error);
        }
    }

    internal bool ForkOverrides(string sourceThreadId, string threadId, out string? error)
    {
        lock (_gate)
        {
            var state = State();
            error = null;
            if (!state.Overrides.TryGetValue(sourceThreadId, out var overrides) || overrides.Count == 0) return true;
            var next = state with { Overrides = new(state.Overrides, StringComparer.Ordinal) };
            next.Overrides[threadId] = new(overrides, StringComparer.Ordinal);
            return Save(next, out error);
        }
    }

    internal bool ChangeCredential(string workspace, string id, string hash, string variable, string? secret, out string? error)
    {
        var definition = Find(workspace, id, hash);
        if (definition is null) { error = "Hook definition changed or is missing; reload and review it again."; return false; }
        return secret is null ? _credentials.Forget(definition.Bindings, variable, out error)
            : _credentials.Save(definition.Bindings, variable, secret, out error);
    }

    private Definition? Find(string workspace, string id, string hash) =>
        Scan(workspace, []).FirstOrDefault(definition => definition.Info.DefinitionId == id && definition.Info.ConfigHash == hash);

    private IReadOnlyList<Definition> Scan(string workspace, List<KnowledgeDiagnostic> diagnostics)
    {
        var definitions = new List<Definition>();
        ReadScope(dataDirectory, "customizations/hooks", KnowledgeScope.Global);
        if (!string.IsNullOrWhiteSpace(workspace)) ReadScope(workspace, ".janus/hooks", KnowledgeScope.Workspace);
        return definitions;

        void ReadScope(string root, string relative, KnowledgeScope scope)
        {
            try
            {
                var directory = ScopedPath.Resolve(root, relative);
                if (!Directory.Exists(directory)) return;
                var filenames = Directory.EnumerateFiles(directory, "*.json").Select(Path.GetFileName)
                    .OfType<string>().Where(name => name.EndsWith(".json", StringComparison.Ordinal)).Take(CustomizationFiles.MaxEntries + 1).ToArray();
                if (filenames.Length > CustomizationFiles.MaxEntries)
                {
                    diagnostics.Add(new(scope, relative, "Hook directory exceeds 128 entries and was skipped."));
                    return;
                }
                foreach (var filename in filenames.Order(StringComparer.Ordinal))
                {
                    var location = relative + "/" + filename;
                    try { definitions.Add(Parse(root, directory, filename, location, scope)); }
                    catch (Exception ex) when (ex is JsonException || CustomizationFiles.Unavailable(ex))
                    { diagnostics.Add(new(scope, location, "Hook is unreadable, invalid, oversized, or outside its scope.")); }
                }
            }
            catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
            { diagnostics.Add(new(scope, relative, "Hook directory is inaccessible or outside its scope.")); }
        }
    }

    private static Definition Parse(string root, string directory, string filename, string location, KnowledgeScope scope)
    {
        var name = Path.GetFileNameWithoutExtension(filename);
        var config = JsonSerializer.Deserialize<Configuration>(CustomizationFiles.Read(directory, filename), DefinitionJson) ?? throw new JsonException();
        if (!CustomizationFiles.ValidName(name) || !CustomizationText.MayStoreMemory(name) ||
            !Enum.TryParse<HookStage>(config.Event, out var stage) || stage.ToString() != config.Event ||
            string.IsNullOrWhiteSpace(config.Command) || config.Command.Contains('\0') ||
            config.Args is null || config.Args.Length > 128 || config.Args.Any(arg => arg is null || arg.Contains('\0')) ||
            config.Modes is null || config.Modes.Any(mode => mode is not ("coding" or "cowork")) ||
            config.Tool is not null && (stage is not (HookStage.PreToolUse or HookStage.PostToolUse) ||
                string.IsNullOrWhiteSpace(config.Tool) || config.Tool.Length > 256 || !CustomizationText.MayStoreMemory(config.Tool)) ||
            config.TimeoutMs is <= 0 || config.OutputChars is <= 0 ||
            config.Credentials is null || config.Credentials.Count > 32 ||
            config.Credentials.Any(pair => !CustomizationCredentialStore.ValidVariable(pair.Key) || !CustomizationCredentialStore.ValidReference(pair.Value)) ||
            config.Credentials.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != config.Credentials.Count) throw new JsonException();

        var executable = ResolveExecutable(root, config.Command);
        var canonicalScope = Path.TrimEndingDirectorySeparator(ScopedPath.CanonicalDirectory(root));
        if (OperatingSystem.IsWindows()) canonicalScope = canonicalScope.ToUpperInvariant();
        var id = CustomizationText.Hash(JsonSerializer.Serialize(new[] { "hook", scope.ToString(), canonicalScope, name }));
        var hash = CustomizationText.Hash(JsonSerializer.Serialize(new
        {
            executable, config.Command, config.Args, config.Event, config.Tool, config.TimeoutMs, config.OutputChars,
            modes = config.Modes.Order(StringComparer.Ordinal), credentials = config.Credentials.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        }));
        return new(new(id, hash, name, scope, location, stage, config.Tool, config.Enabled), config, executable);
    }

    private static string? ResolveExecutable(string root, string command)
    {
        if (OperatingSystem.IsWindows() && !Path.HasExtension(command)) command += ".exe";
        if (Path.IsPathFullyQualified(command)) return Existing(command);
        if (command.IndexOfAny(['/', '\\']) >= 0 || Path.IsPathRooted(command)) return Existing(ScopedPath.Resolve(root, command));

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            if (Existing(Path.Combine(directory, command)) is { } executable) return executable;
        }
        return null;

        static string? Existing(string candidate) => File.Exists(candidate) ? ScopedPath.CanonicalDirectory(candidate) : null;
    }

    private HookState State()
    {
        if (_state is not null) return _state;
        try
        {
            var path = ScopedPath.Resolve(dataDirectory, StateFile);
            _state = File.Exists(path) ? JsonSerializer.Deserialize<HookState>(File.ReadAllText(path)) : new([], []);
            if (_state?.Trusted is null || _state.Overrides is null || _state.Overrides.Values.Any(value => value is null)) throw new JsonException();
        }
        catch (Exception ex) when (ex is JsonException || CustomizationFiles.Unavailable(ex))
        {
            _stateUnreadable = true;
            _state = new([], []);
        }
        return _state;
    }

    private bool Save(HookState state, out string? error)
    {
        string? temporary = null;
        try
        {
            var path = ScopedPath.Resolve(dataDirectory, StateFile);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = ScopedPath.Resolve(dataDirectory, StateFile + "." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, path, overwrite: true);
            _state = state;
            _stateUnreadable = false;
            error = null;
            return true;
        }
        catch (Exception ex) when (CustomizationFiles.Unavailable(ex)) { error = "Could not save Hook decisions."; return false; }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
