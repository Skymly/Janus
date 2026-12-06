using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using Janus.Runtime;

namespace Janus.Host;

public enum McpDefinitionSource { Global, Workspace, Environment, ThreadOverride }
public enum McpDefinitionStatus { Discovered, Configured, Pending, Trusted, Missing }
public enum McpOverride { Inherit, Disable, Enable }
public enum McpConnectionState { Disconnected, Connected, Failed }
public enum McpAvailability { Ready, Overridden, UnsupportedRuntime, ReadOnlyWorkMode, ModeExcluded, DisabledForThread, DisabledAtSource, TrustRequired, Missing, CredentialMissing }
public sealed record McpDefinitionInfo(string Name, McpDefinitionSource Source, string Location, McpDefinitionStatus Status, bool IsPreferred)
{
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
    public bool WorkModeAllowsMcp { get; init; }
    public int RuleCharacters { get; init; }
    public bool RulesTruncated { get; init; }
    public bool CanStoreCredentials { get; init; } = OperatingSystem.IsWindows();
}

internal sealed record McpDefinition(McpDefinitionInfo Info, McpLaunch Launch, string[] Modes)
{
    internal IReadOnlyDictionary<string, McpCredentialReference> Credentials { get; init; } = ImmutableDictionary<string, McpCredentialReference>.Empty;
    internal string? ThreadId { get; init; }
    internal string PoolId => ThreadId is null ? Info.DefinitionId : "thread:" + ThreadId + ":" + Info.Name;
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

    internal static McpDiscoveryResult Read(string dataDirectory, Janus.Ahp.Thread thread) => Scan(dataDirectory, thread).View;

    internal static McpScan Scan(string dataDirectory, Janus.Ahp.Thread thread)
    {
        var candidates = new List<McpDefinitionInfo>();
        var definitions = new List<McpDefinition>();
        var diagnostics = new List<McpDiscoveryDiagnostic>();
        var workspace = string.IsNullOrWhiteSpace(thread.Workspace) ? Modes.Resolve(thread.Mode).DefaultWorkspace : thread.Workspace;
        ReadDirectory(dataDirectory, "customizations/mcp", McpDefinitionSource.Global);
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            ReadDirectory(workspace, ".janus/mcp", McpDefinitionSource.Workspace);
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

        foreach (var binding in thread.McpBindings)
        {
            var status = binding.Trust == Janus.Ahp.McpTrust.Trusted ? McpDefinitionStatus.Trusted
                : binding.Trust == Janus.Ahp.McpTrust.Missing ? McpDefinitionStatus.Missing : McpDefinitionStatus.Pending;
            candidates.Add(new(binding.Name, McpDefinitionSource.ThreadOverride, binding.DefinitionId, status, false)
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
            RuntimeSupported = thread.Mode is "coding" or "cowork",
            WorkModeAllowsMcp = thread.Mode != "coding" || WorkModes.Resolve(thread.WorkModeOrNull).AllowMcpTools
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
                var definition = ParseDefinition(bytes);
                if (definition is null)
                {
                    diagnostics.Add(new(source, location, "Invalid MCP definition JSON or schema."));
                    return;
                }
                var launch = new McpLaunch(definition.Command!, JsonSerializer.Serialize(definition.Args));
                var root = source == McpDefinitionSource.Global ? dataDirectory : workspace;
                var credentials = definition.Credentials!.ToImmutableDictionary(StringComparer.Ordinal);
                var info = Identify(new(name, source, location, McpDefinitionStatus.Discovered, false), root, launch, definition.Modes!, credentials)
                    with { Enabled = definition.Enabled };
                candidates.Add(info);
                definitions.Add(new(info, launch, definition.Modes!) { Credentials = credentials });
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                diagnostics.Add(new(source, location, "MCP definition is unreadable or outside its scope."));
            }
        }
    }

    private static StdioDefinition? ParseDefinition(ReadOnlySpan<byte> utf8)
    {
        if (utf8.StartsWith("\uFEFF"u8)) utf8 = utf8[3..];
        try
        {
            var definition = JsonSerializer.Deserialize<StdioDefinition>(utf8, JsonOptions);
            return definition is not null && !string.IsNullOrWhiteSpace(definition.Command) &&
                definition.Args is not null && definition.Args.All(arg => arg is not null) &&
                definition.Modes is not null && definition.Modes.All(mode => mode is "coding" or "cowork") &&
                definition.Credentials is not null && definition.Credentials.Count <= 32 &&
                definition.Credentials.All(pair => CustomizationCredentialStore.ValidVariable(pair.Key) && CustomizationCredentialStore.ValidReference(pair.Value)) &&
                definition.Credentials.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == definition.Credentials.Count
                ? definition : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsUnavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;

    private sealed class StdioDefinition
    {
        public string? Command { get; set; }
        public string?[]? Args { get; set; } = [];
        public bool Enabled { get; set; } = true;
        public string[]? Modes { get; set; } = [];
        public Dictionary<string, McpCredentialReference>? Credentials { get; set; } = [];
    }

    private static McpDefinitionInfo Identify(McpDefinitionInfo info, string root, McpLaunch launch, string[] modes,
        IReadOnlyDictionary<string, McpCredentialReference>? credentials = null)
    {
        var config = credentials is { Count: > 0 }
            ? JsonSerializer.Serialize(new { launch.Command, launch.Arguments, Modes = modes.Order(StringComparer.Ordinal).ToArray(),
                Credentials = credentials.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray() })
            : JsonSerializer.Serialize(new { launch.Command, launch.Arguments, Modes = modes.Order(StringComparer.Ordinal).ToArray() });
        return info with
        {
            DefinitionId = Hash(JsonSerializer.Serialize(new[] { info.Source.ToString(), Scope(root), info.Name })),
            ConfigHash = Hash(config)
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
