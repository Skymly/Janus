using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Janus.Runtime;

namespace Janus.Host;

public sealed record McpCredentialReference(string? Local = null, string? Env = null);
public sealed record McpCredentialInfo(string Variable, string? Local, string? Env, bool Available, bool Stored);

internal sealed class McpStartRequest(McpDefinition definition, string workspace, ResolvedMcpCredentials credentials)
{
    internal string Command => ((McpLaunch)definition.Target).Command;
    internal string Arguments => ((McpLaunch)definition.Target).Arguments;
    internal McpRemoteTarget? Remote => definition.Target as McpRemoteTarget;
    internal string Name => definition.Info.Name;
    internal string Workspace => workspace;
    internal IReadOnlyDictionary<string, string> Environment => credentials.Environment;
}

internal sealed class ResolvedMcpCredentials(IReadOnlyDictionary<string, string> environment, bool httpHeaders = false)
{
    internal static ResolvedMcpCredentials Empty { get; } = new(ImmutableDictionary<string, string>.Empty);
    internal IReadOnlyDictionary<string, string> Environment { get; } = environment.ToImmutableDictionary(StringComparer.Ordinal);
    internal string Fingerprint { get; } = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        environment.OrderBy(pair => pair.Key, StringComparer.Ordinal))));
    private readonly string[] _secrets = SecretValues(environment, httpHeaders).Where(value => value.Length > 0)
        .SelectMany(value => new[] { value, JsonSerializer.Serialize(value)[1..^1] }).Distinct(StringComparer.Ordinal)
        .OrderByDescending(value => value.Length).ToArray();

    private static IEnumerable<string> SecretValues(IReadOnlyDictionary<string, string> values, bool httpHeaders)
    {
        foreach (var (key, value) in values)
        {
            yield return value;
            if (httpHeaders && key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                var separator = value.IndexOf(' ');
                if (separator > 0) yield return value[(separator + 1)..].Trim();
            }
        }
    }

    internal string Redact(string text)
    {
        if (_secrets.Length == 0) return text;
        string Replace(string value)
        {
            foreach (var secret in _secrets) value = value.Replace(secret, "[redacted]", StringComparison.Ordinal);
            return value;
        }
        if (_secrets.Contains(text, StringComparer.Ordinal)) return "[redacted]";
        try
        {
            if (text.AsSpan().TrimStart() is var prefix && !prefix.IsEmpty && prefix[0] is '{' or '[')
            {
                using var document = JsonDocument.Parse(text);
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream)) Write(document.RootElement, writer);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }
        catch (JsonException) { }
        return Replace(text);

        void Write(JsonElement element, Utf8JsonWriter writer)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject()) { writer.WritePropertyName(Replace(property.Name)); Write(property.Value, writer); }
                writer.WriteEndObject();
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var value in element.EnumerateArray()) Write(value, writer);
                writer.WriteEndArray();
            }
            else if (element.ValueKind == JsonValueKind.String) writer.WriteStringValue(Replace(element.GetString()!));
            else if (Replace(element.GetRawText()) != element.GetRawText()) writer.WriteStringValue("[redacted]");
            else element.WriteTo(writer);
        }
    }

    internal bool ContainsSecret(string text) => _secrets.Any(secret => text.Contains(secret, StringComparison.Ordinal));
}

internal sealed class McpCredentialStore(string dataDirectory)
{
    private readonly CustomizationCredentialStore _store = new(dataDirectory, "Mcp");

    internal ImmutableArray<McpCredentialInfo> Describe(McpDefinition definition) => definition.Credentials
        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair =>
        {
            var identity = Identity(definition);
            return new McpCredentialInfo(pair.Key, pair.Value.Local, pair.Value.Env,
                _store.Read(identity, pair.Key, pair.Value) is { } value &&
                    (definition.Target is not McpRemoteTarget || McpHttpClient.ValidHeaderValue(value)),
                _store.ReadLocal(identity, pair.Key, pair.Value) is not null);
        }).ToImmutableArray();

    internal bool TryResolve(McpDefinition definition, out ResolvedMcpCredentials credentials) =>
        _store.TryResolve(Identity(definition), out credentials, httpHeaders: definition.Target is McpRemoteTarget);
    internal bool Save(McpDefinition definition, string variable, string secret, out string? error)
    {
        if (definition.Target is McpRemoteTarget && !McpHttpClient.ValidHeaderValue(secret))
        {
            error = "MCP HTTP credential values must contain 1 to 16384 printable ASCII characters.";
            return false;
        }
        return _store.Save(Identity(definition), variable, secret, out error);
    }
    internal bool Forget(McpDefinition definition, string variable, out string? error) => _store.Forget(Identity(definition), variable, out error);

    private static CredentialBindings Identity(McpDefinition definition) => new(definition.Info.DefinitionId, definition.Info.ConfigHash, definition.Credentials);
}

internal sealed record CredentialBindings(string DefinitionId, string ConfigHash, IReadOnlyDictionary<string, McpCredentialReference> References);

internal sealed class CustomizationCredentialStore(string dataDirectory, string kind)
{
    private static bool ValidSecret(string? value) => value is { Length: > 0 and <= 16 * 1024 } && !value.Contains('\0');
    internal static bool ValidVariable(string name) => name.Length is > 0 and <= 128 &&
        (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

    internal static bool ValidReference(McpCredentialReference? reference) => reference is not null &&
        (reference.Local is not null || reference.Env is not null) &&
        (reference.Local is null || reference.Local.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(reference.Local[0]) &&
            reference.Local.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')) &&
        (reference.Env is null || ValidVariable(reference.Env));

    internal bool TryResolve(CredentialBindings definition, out ResolvedMcpCredentials credentials, bool httpHeaders = false)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (variable, reference) in definition.References)
        {
            var value = Read(definition, variable, reference);
            if (value is null || httpHeaders && !McpHttpClient.ValidHeaderValue(value))
            {
                credentials = ResolvedMcpCredentials.Empty;
                return false;
            }
            environment.Add(variable, value);
        }
        credentials = environment.Count == 0 ? ResolvedMcpCredentials.Empty : new(environment, httpHeaders);
        return true;
    }

    internal bool Save(CredentialBindings definition, string variable, string secret, out string? error)
    {
        if (!definition.References.TryGetValue(variable, out var reference) || reference.Local is null)
        {
            error = $"This {Label} variable has no local credential reference.";
            return false;
        }
        try
        {
            return PilotKeyStore.TrySaveProtected(PathFor(definition, variable, reference), Entropy(definition, variable, reference), secret, out error, ValidSecret);
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            error = $"Could not securely save {Label} credential.";
            return false;
        }
    }

    internal bool Forget(CredentialBindings definition, string variable, out string? error)
    {
        if (!definition.References.TryGetValue(variable, out var reference) || reference.Local is null)
        {
            error = $"This {Label} variable has no local credential reference.";
            return false;
        }
        try { return PilotKeyStore.TryForgetProtected(PathFor(definition, variable, reference), out error); }
        catch (Exception ex) when (Unavailable(ex)) { error = $"Could not remove {Label} credential."; return false; }
    }

    internal string? Read(CredentialBindings definition, string variable, McpCredentialReference reference) =>
        ReadLocal(definition, variable, reference) ??
        (reference.Env is null ? null : Environment.GetEnvironmentVariable(reference.Env) is { Length: > 0 } value && !value.Contains('\0') ? value : null);

    internal string? ReadLocal(CredentialBindings definition, string variable, McpCredentialReference reference)
    {
        if (reference.Local is null || !OperatingSystem.IsWindows()) return null;
        try
        {
            var path = PathFor(definition, variable, reference);
            if (File.Exists(path) && new FileInfo(path).Length > 128 * 1024) return null;
            return PilotKeyStore.ReadProtected(path, Entropy(definition, variable, reference), ValidSecret);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private string PathFor(CredentialBindings definition, string variable, McpCredentialReference reference)
    {
        var slot = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { definition.DefinitionId, variable, reference.Local! })));
        return Janus.Runtime.WorkspacePath.Resolve(dataDirectory, $"credentials/{kind.ToLowerInvariant()}/{slot}.bin");
    }

    // Bind secrets to the reviewed executable configuration as well as the reference and target variable.
    private byte[] Entropy(CredentialBindings definition, string variable, McpCredentialReference reference) =>
        Encoding.UTF8.GetBytes($"Janus.{kind}Credential/v1/" + JsonSerializer.Serialize(new[]
        { definition.DefinitionId, definition.ConfigHash, variable, reference.Local! }));

    private string Label => kind == "Mcp" ? "MCP" : kind;

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException;
}
