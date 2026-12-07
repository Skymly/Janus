using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Janus.Runtime;
using ScopedPath = Janus.Runtime.WorkspacePath;

namespace Janus.Host;

public enum PluginAvailability { Disabled, Changed, Overridden, Ready }
public enum PluginMemberKind { Rule, Skill, McpServer, Hook }
public sealed record PluginMember(PluginMemberKind Kind, string Name, string Location);
public sealed record PluginInfo(string Id, string Version, string? Name, string? Description, KnowledgeScope Scope, string Location, string Revision,
    ImmutableArray<PluginMember> Members)
{
    public PluginAvailability Availability { get; init; }
    public bool Enabled => Availability is PluginAvailability.Overridden or PluginAvailability.Ready;
}
public sealed record PluginConflict(string Kind, string Name, ImmutableArray<string> Locations);
public sealed record PluginDiscovery(ImmutableArray<PluginInfo> Plugins, ImmutableArray<PluginConflict> Conflicts, ImmutableArray<KnowledgeDiagnostic> Diagnostics)
{
    public static PluginDiscovery Empty { get; } = new([], [], []);
}

internal sealed record PluginRule(string Path, string Text, CustomizationMetadata? Metadata);
internal sealed record PluginSkill(string Path, string Version, CustomizationMetadata Metadata);

internal sealed record PluginPackage(PluginInfo Info, string ScopeRoot, string Key, ImmutableArray<PluginRule> Rules, ImmutableArray<PluginSkill> Skills,
    ImmutableArray<McpDefinition> McpServers, ImmutableArray<HookRegistry.Definition> Hooks)
{
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    private sealed class Manifest
    {
        public int SchemaVersion { get; init; }
        public string? Id { get; init; }
        public string? Version { get; init; }
        public string? Name { get; init; }
        public string? Description { get; init; }
        public string[] Rules { get; init; } = [];
        public string[] Skills { get; init; } = [];
        public string[] McpServers { get; init; } = [];
        public string[] Hooks { get; init; } = [];
    }

    internal static PluginPackage Parse(string directory, string scopeRoot, string prefix, KnowledgeScope scope,
        IReadOnlyDictionary<string, PluginFile> files)
    {
        if (!files.ContainsKey("plugin.json")) throw new InvalidDataException("Plugin package must contain plugin.json at its root.");
        Manifest manifest;
        try { manifest = JsonSerializer.Deserialize<Manifest>(PluginPackageFiles.ReadDocument(files, "plugin.json"), ManifestJson) ?? throw new JsonException(); }
        catch (JsonException) { throw new InvalidDataException("plugin.json does not match the Plugin manifest schema."); }

        if (manifest.SchemaVersion != 1) throw new InvalidDataException("Plugin manifest requires schemaVersion 1.");
        if (manifest.Id is not { } id || !CustomizationFiles.ValidName(id) || !PluginPackageFiles.ValidPart(id) || id != id.ToLowerInvariant())
            throw new InvalidDataException("Plugin id must be a portable, lowercase name.");
        if (manifest.Version is not { Length: > 0 and <= 80 } version || !char.IsAsciiLetterOrDigit(version[0]) ||
            version.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_' or '+')))
            throw new InvalidDataException("Plugin version must be a nonempty version label.");
        if (!ValidLabel(manifest.Name, 80) || !ValidLabel(manifest.Description, 240))
            throw new InvalidDataException("Plugin name or description is invalid or oversized.");
        if (manifest.Rules is null || manifest.Skills is null || manifest.McpServers is null || manifest.Hooks is null ||
            manifest.Rules.Length + manifest.Skills.Length + manifest.McpServers.Length + manifest.Hooks.Length is < 1 or > CustomizationFiles.MaxEntries)
            throw new InvalidDataException("Plugin manifest must declare between 1 and 128 members.");

        var location = prefix + "/" + id;
        var key = StorageKey(scopeRoot, location, scope);
        var info = new PluginInfo(id, version, manifest.Name, manifest.Description, scope, location, Revision(key, files), []);
        var members = ImmutableArray.CreateBuilder<PluginMember>();
        var rules = ReadMembers(manifest.Rules, PluginMemberKind.Rule, ".md", (path, _, _) =>
        {
            var text = PluginPackageFiles.ReadDocument(files, path);
            return new PluginRule(path, text, CustomizationMarkdown.HasPathsInText(text) ? CustomizationMarkdown.Parse(text, skill: false) : null);
        });
        var skills = ReadMembers(manifest.Skills, PluginMemberKind.Skill, "", (path, _, _) =>
        {
            var text = PluginPackageFiles.ReadDocument(files, path + "/SKILL.md");
            return new PluginSkill(path, CustomizationText.Hash(text), CustomizationMarkdown.Parse(text, skill: true));
        });
        var mcpSource = scope == KnowledgeScope.Global ? McpDefinitionSource.Global : McpDefinitionSource.Workspace;
        var mcp = ReadMembers(manifest.McpServers, PluginMemberKind.McpServer, ".json", (path, name, source) =>
        {
            var text = PluginPackageFiles.ReadDocument(files, path);
            return McpDiscovery.ParseFile(Encoding.UTF8.GetBytes(text), name, mcpSource, source, scopeRoot, info)
                ?? throw new InvalidDataException("Invalid MCP definition.");
        });
        var hooks = ReadMembers(manifest.Hooks, PluginMemberKind.Hook, ".json", (path, name, source) =>
            HookRegistry.Parse(PluginPackageFiles.ReadDocument(files, path), name, directory, source, scope, info));

        return new(info with { Members = members.ToImmutable() }, scopeRoot, key, rules, skills, mcp, hooks);

        ImmutableArray<T> ReadMembers<T>(string[] paths, PluginMemberKind kind, string extension, Func<string, string, string, T> parse)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = ImmutableArray.CreateBuilder<T>();
            foreach (var path in paths)
            {
                if (path is null || !PluginPackageFiles.ValidPath(path) || !path.EndsWith(extension, StringComparison.Ordinal))
                    throw new InvalidDataException($"Plugin manifest contains an invalid {kind} path.");
                var filename = Path.GetFileName(path);
                var name = filename[..(filename.Length - extension.Length)];
                if (!CustomizationFiles.ValidName(name) || !names.Add(name))
                    throw new InvalidDataException($"Plugin manifest contains an invalid or duplicate {kind} name.");
                var source = location + "/" + path;
                try
                {
                    var item = parse(path, name, source);
                    result.Add(item);
                    members.Add(item is PluginSkill skill ? new(kind, skill.Metadata.Name!, source + "/SKILL.md") : new(kind, name, source));
                }
                catch (Exception ex) when (ex is JsonException || CustomizationFiles.Unavailable(ex))
                {
                    throw new InvalidDataException($"Declared {kind} '{path}' is missing, unreadable, oversized, or invalid.", ex);
                }
            }
            return result.ToImmutable();
        }
    }

    internal static string StorageKey(string scopeRoot, string location, KnowledgeScope scope) =>
        CustomizationText.Hash($"{scope}\n{McpDiscovery.Scope(ScopedPath.CanonicalDirectory(scopeRoot))}\n{location}");

    private static string Revision(string key, IReadOnlyDictionary<string, PluginFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(key));
        foreach (var (path, file) in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path + "\0"));
            hash.AppendData(SHA256.HashData(file.Contents));
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static bool ValidLabel(string? value, int maxLength) => value is null ||
        value.Length <= maxLength && !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl) && CustomizationText.MayStoreMemory(value);
}
