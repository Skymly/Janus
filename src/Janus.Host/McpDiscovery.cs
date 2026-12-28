using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using Janus.Runtime;

namespace Janus.Host;

public enum McpDefinitionSource
{
    Global, Workspace, Environment,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("ThreadOverride")] SessionOverride
}
public enum McpDefinitionStatus { Discovered, Configured, Pending, Trusted, Missing }
public enum McpOverride { Inherit, Disable, Enable }
public enum McpConnectionState { Disconnected, Connected, Failed }
public enum McpAvailability
{
    Ready, Overridden, UnsupportedRuntime, ReadOnlyWorkMode, ModeExcluded,
    [System.Text.Json.Serialization.JsonStringEnumMemberName("DisabledForThread")] DisabledForSession,
    DisabledAtSource, TrustRequired, Missing, CredentialMissing
}
public sealed record McpDefinitionInfo(string Name, McpDefinitionSource Source, string Location, McpDefinitionStatus Status, bool IsPreferred)
{
    public string Transport { get; init; } = "stdio";
    public string DefinitionId { get; init; } = "";
    public string ConfigHash { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public bool Trusted { get; init; }
    public bool CanRevokeTrust { get; init; }
    public bool Effective { get; init; }
    public McpAvailability Reason { get; init; } = McpAvailability.TrustRequired;
    public McpOverride Override { get; init; }
    public McpConnectionState Connection { get; init; }
    public ImmutableArray<McpCredentialInfo> Credentials { get; init; } = [];
}
public sealed record McpDiscoveryDiagnostic(McpDefinitionSource Source, string Location, string Message);
public sealed record McpDiscoveryResult(ImmutableArray<McpDefinitionInfo> Definitions, ImmutableArray<McpDiscoveryDiagnostic> Diagnostics)
{
    public static McpDiscoveryResult Empty { get; } = new([], []);
    public string GlobalDirectory { get; init; } = "";
    public string WorkspaceDirectory { get; init; } = "";
    public bool RuntimeSupported { get; init; }
    public bool ExternalMode { get; init; }
    public bool WorkModeAllowsMcp { get; init; }
    public int RuleCharacters { get; init; }
    public bool RulesTruncated { get; init; }
    public bool CanStoreCredentials { get; init; } = OperatingSystem.IsWindows();
}

internal sealed record McpDefinition(McpDefinitionInfo Info, McpTarget Target, string[] Modes)
{
    internal IReadOnlyDictionary<string, McpCredentialReference> Credentials { get; init; } = ImmutableDictionary<string, McpCredentialReference>.Empty;
    internal string? SessionId { get; init; }
    internal string PoolId => SessionId is null ? Info.DefinitionId : "thread:" + SessionId + ":" + Info.Name;
}
internal sealed record McpScan(McpDiscoveryResult View, IReadOnlyList<McpDefinition> Definitions);

internal static class McpDiscovery
{
    private const int MaxBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    internal static McpDiscoveryResult Read(string dataDirectory, Janus.Ahp.Session session) => Scan(dataDirectory, session).View;

    internal static McpScan Scan(string dataDirectory, Janus.Ahp.Session session, IReadOnlyList<PluginPackage>? plugins = null)
    {
        var candidates = new List<McpDefinitionInfo>();
        var definitions = new List<McpDefinition>();
        var diagnostics = new List<McpDiscoveryDiagnostic>();
        var workspace = WorkspacePath.Resolve(dataDirectory, session.Mode, session.Workspace);
        ReadDirectory(dataDirectory, "customizations/mcp", McpDefinitionSource.Global);
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            ReadDirectory(workspace, ".janus/mcp", McpDefinitionSource.Workspace);
        }

        foreach (var plugin in plugins ?? [])
        {
            definitions.AddRange(plugin.McpServers);
            candidates.AddRange(plugin.McpServers.Select(definition => definition.Info));
        }

        foreach (var slot in ChatClientFactory.McpEnvironmentSlots)
        {
            var command = Environment.GetEnvironmentVariable(slot.CommandKey);
            if (!string.IsNullOrWhiteSpace(command))
            {
                var launch = new McpLaunch(command, Environment.GetEnvironmentVariable(slot.ArgsKey) ?? "");
                var info = Identify(new(slot.Name, McpDefinitionSource.Environment, slot.CommandKey, McpDefinitionStatus.Configured, false),
                    dataDirectory, launch, []);
                candidates.Add(info);
                definitions.Add(new(info, launch, []));
            }
        }

        foreach (var binding in session.McpBindings)
        {
            var status = binding.Trust == Janus.Ahp.McpTrust.Trusted ? McpDefinitionStatus.Trusted
                : binding.Trust == Janus.Ahp.McpTrust.Missing ? McpDefinitionStatus.Missing : McpDefinitionStatus.Pending;
            candidates.Add(new(binding.Name, McpDefinitionSource.SessionOverride, binding.DefinitionId, status, false)
            {
                DefinitionId = binding.DefinitionId, ConfigHash = binding.DefinitionId,
                Trusted = binding.Trust == Janus.Ahp.McpTrust.Trusted
            });
        }

        var view = new McpDiscoveryResult(
            candidates.GroupBy(x => x.Name, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .SelectMany(g => g.OrderByDescending(x => x.Source).Select((x, i) => x with { IsPreferred = i == 0 }))
                .ToImmutableArray(),
            diagnostics.OrderBy(d => d.Source).ThenBy(d => d.Location, StringComparer.Ordinal).ToImmutableArray())
        {
            GlobalDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "customizations"),
            WorkspaceDirectory = string.IsNullOrWhiteSpace(workspace) ? "" : SafeWorkspaceDirectory(workspace),
            RuntimeSupported = session.Mode is "coding" or "cowork",
            ExternalMode = session.Mode == "external",
            WorkModeAllowsMcp = session.Mode != "coding" || WorkModes.Resolve(session.WorkModeOrNull).AllowMcpTools
        };
        return new(view, definitions);

        void ReadDirectory(string root, string relative, McpDefinitionSource source)
        {
            try
            {
                var directory = Janus.Runtime.WorkspacePath.Resolve(root, relative);
                if (File.Exists(root) || File.Exists(directory))
                {
                    diagnostics.Add(new(source, relative, "MCP directory is inaccessible or outside its scope."));
                    return;
                }
                foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    var filename = Path.GetFileName(path);
                    if (filename.EndsWith(".json", StringComparison.Ordinal))
                    {
                        ReadFile(directory, relative, filename, source);
                    }
                }
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                diagnostics.Add(new(source, relative, "MCP directory is inaccessible or outside its scope."));
            }
        }

        void ReadFile(string directory, string relative, string filename, McpDefinitionSource source)
        {
            var location = relative + "/" + filename;
            var name = Path.GetFileNameWithoutExtension(filename);
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim())
            {
                diagnostics.Add(new(source, location, "Invalid MCP definition name."));
                return;
            }

            try
            {
                var path = Janus.Runtime.WorkspacePath.Resolve(directory, filename);
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var length = stream.Length;
                if (length > MaxBytes)
                {
                    diagnostics.Add(new(source, location, "MCP definition exceeds 64 KiB."));
                    return;
                }
                var bytes = new byte[(int)length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1)
                {
                    diagnostics.Add(new(source, location, "MCP definition exceeds its initial size."));
                    return;
                }
                var root = source == McpDefinitionSource.Global ? dataDirectory : workspace;
                var parsed = ParseFile(bytes, name, source, location, root);
                if (parsed is null)
                {
                    diagnostics.Add(new(source, location, "Invalid MCP definition JSON or schema."));
                    return;
                }
                candidates.Add(parsed.Info);
                definitions.Add(parsed);
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                diagnostics.Add(new(source, location, "MCP definition is unreadable or outside its scope."));
            }
        }
    }

    internal static McpDefinition? ParseFile(ReadOnlySpan<byte> utf8, string name, McpDefinitionSource source, string location, string root,
        PluginInfo? plugin = null)
    {
        var definition = ParseDefinition(utf8);
        if (definition is null || ReadTarget(definition) is not { } target || !ValidMetadata(definition, target)) return null;
        var credentials = definition.Credentials!.ToImmutableDictionary(StringComparer.Ordinal);
        var info = Identify(new(name, source, location, McpDefinitionStatus.Discovered, false), root, target, definition.Modes!, credentials, plugin)
            with { Enabled = definition.Enabled };
        return new(info, target, definition.Modes!) { Credentials = credentials };
    }

    private static FileDefinition? ParseDefinition(ReadOnlySpan<byte> utf8)
    {
        if (utf8.StartsWith("\uFEFF"u8)) utf8 = utf8[3..];
        try
        {
            return JsonSerializer.Deserialize<FileDefinition>(utf8, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static McpTarget? ReadTarget(FileDefinition definition) => definition.Transport switch
    {
        "stdio" when !string.IsNullOrWhiteSpace(definition.Command) && definition.Url is null &&
            definition.Args is not null && definition.Args.All(arg => arg is not null) =>
            new McpLaunch(definition.Command, JsonSerializer.Serialize(definition.Args)),
        "http" or "sse" when definition.Command is null && definition.Args is { Length: 0 } &&
            Uri.TryCreate(definition.Url, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme is "https" or "http" && endpoint.UserInfo.Length == 0 && endpoint.Fragment.Length == 0 =>
            new McpRemoteTarget(definition.Transport, endpoint),
        _ => null
    };

    private static bool ValidMetadata(FileDefinition definition, McpTarget target) =>
        definition.Modes is not null && definition.Modes.All(mode => mode is "coding" or "cowork" or "external") &&
        definition.Credentials is not null && definition.Credentials.Count <= 32 &&
        definition.Credentials.All(pair => CustomizationCredentialStore.ValidReference(pair.Value) &&
            (target is McpRemoteTarget ? McpHttpClient.ValidHeaderName(pair.Key) : CustomizationCredentialStore.ValidVariable(pair.Key))) &&
        definition.Credentials.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == definition.Credentials.Count;

    private static bool IsUnavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;

    private sealed class FileDefinition
    {
        public string Transport { get; set; } = "stdio";
        public string? Command { get; set; }
        public string?[]? Args { get; set; } = [];
        public string? Url { get; set; }
        public bool Enabled { get; set; } = true;
        public string[]? Modes { get; set; } = [];
        public Dictionary<string, McpCredentialReference>? Credentials { get; set; } = [];
    }

    private static McpDefinitionInfo Identify(McpDefinitionInfo info, string root, McpTarget target, string[] modes,
        IReadOnlyDictionary<string, McpCredentialReference>? credentials = null, PluginInfo? plugin = null)
    {
        var orderedModes = modes.Order(StringComparer.Ordinal).ToArray();
        var orderedCredentials = credentials?.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray() ?? [];
        // Keep the existing stdio hash so saved trust and protected credentials still resolve.
        var config = target switch
        {
            McpRemoteTarget remote => JsonSerializer.Serialize(new { remote.Transport, Url = remote.Url.OriginalString, Modes = orderedModes, Credentials = orderedCredentials }),
            McpLaunch launch when orderedCredentials.Length != 0 =>
                JsonSerializer.Serialize(new { launch.Command, launch.Arguments, Modes = orderedModes, Credentials = orderedCredentials }),
            McpLaunch launch => JsonSerializer.Serialize(new { launch.Command, launch.Arguments, Modes = orderedModes }),
            _ => throw new InvalidOperationException("Unknown MCP transport.")
        };
        var identity = new[] { info.Source.ToString(), Scope(root), info.Name };
        return info with
        {
            Transport = target is McpRemoteTarget endpoint ? endpoint.Transport : "stdio",
            DefinitionId = Hash(JsonSerializer.Serialize(plugin is null ? identity : [.. identity, "plugin", plugin.Id])),
            ConfigHash = Hash(plugin is null ? config : config + "\n" + plugin.Revision)
        };
    }

    internal static string Scope(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    private static string SafeWorkspaceDirectory(string workspace)
    {
        try { return Janus.Runtime.WorkspacePath.Resolve(workspace, ".janus"); }
        catch (Exception ex) when (IsUnavailable(ex)) { return ""; }
    }
}
