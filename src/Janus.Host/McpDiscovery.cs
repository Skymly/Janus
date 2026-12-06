using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Janus.Runtime;

namespace Janus.Host;

public enum McpDefinitionSource { Global, Workspace, Environment, ThreadOverride }
public enum McpDefinitionStatus { Discovered, Configured, Pending, Trusted, Missing }
public sealed record McpDefinitionInfo(string Name, McpDefinitionSource Source, string Location, McpDefinitionStatus Status, bool IsPreferred);
public sealed record McpDiscoveryDiagnostic(McpDefinitionSource Source, string Location, string Message);
public sealed record McpDiscoveryResult(ImmutableArray<McpDefinitionInfo> Definitions, ImmutableArray<McpDiscoveryDiagnostic> Diagnostics)
{
    public static McpDiscoveryResult Empty { get; } = new([], []);
}

internal static class McpDiscovery
{
    private const int MaxBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    internal static McpDiscoveryResult Read(string dataDirectory, Janus.Ahp.Thread thread)
    {
        var candidates = new List<McpDefinitionInfo>();
        var diagnostics = new List<McpDiscoveryDiagnostic>();
        ReadDirectory(dataDirectory, "customizations/mcp", McpDefinitionSource.Global);
        var workspace = string.IsNullOrWhiteSpace(thread.Workspace) ? Modes.Resolve(thread.Mode).DefaultWorkspace : thread.Workspace;
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            ReadDirectory(workspace, ".janus/mcp", McpDefinitionSource.Workspace);
        }

        foreach (var slot in ChatClientFactory.McpEnvironmentSlots)
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(slot.CommandKey)))
            {
                candidates.Add(new(slot.Name, McpDefinitionSource.Environment, slot.CommandKey, McpDefinitionStatus.Configured, false));
            }
        }

        foreach (var binding in thread.McpBindings)
        {
            var status = binding.Trust == Janus.Ahp.McpTrust.Trusted ? McpDefinitionStatus.Trusted
                : binding.Trust == Janus.Ahp.McpTrust.Missing ? McpDefinitionStatus.Missing : McpDefinitionStatus.Pending;
            candidates.Add(new(binding.Name, McpDefinitionSource.ThreadOverride, binding.DefinitionId, status, false));
        }

        return new(
            candidates.GroupBy(x => x.Name, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .SelectMany(g => g.OrderByDescending(x => x.Source).Select((x, i) => x with { IsPreferred = i == 0 }))
                .ToImmutableArray(),
            diagnostics.OrderBy(d => d.Source).ThenBy(d => d.Location, StringComparer.Ordinal).ToImmutableArray());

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
                if (!IsValidDefinition(bytes))
                {
                    diagnostics.Add(new(source, location, "Invalid MCP definition JSON or schema."));
                    return;
                }
                candidates.Add(new(name, source, location, McpDefinitionStatus.Discovered, false));
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                diagnostics.Add(new(source, location, "MCP definition is unreadable or outside its scope."));
            }
        }
    }

    private static bool IsValidDefinition(ReadOnlySpan<byte> utf8)
    {
        if (utf8.StartsWith("\uFEFF"u8)) utf8 = utf8[3..];
        try
        {
            var definition = JsonSerializer.Deserialize<StdioDefinition>(utf8, JsonOptions);
            return definition is not null && !string.IsNullOrWhiteSpace(definition.Command) &&
                definition.Args is not null && definition.Args.All(arg => arg is not null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsUnavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException;

    private sealed class StdioDefinition
    {
        public string? Command { get; set; }
        public string?[]? Args { get; set; } = [];
    }
}
