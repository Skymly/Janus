using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;

namespace Janus.Host;

internal abstract record McpTarget;
internal sealed record McpLaunch(string Command, string Arguments) : McpTarget;
internal sealed record McpRemoteTarget(string Transport, Uri Url) : McpTarget;

internal sealed class SessionMcpDefinitions(string dataDirectory)
{
    private readonly string _directory = Path.Combine(Path.GetFullPath(dataDirectory), "customizations", "mcp-bindings");
    private readonly ConcurrentDictionary<string, McpLaunch> _definitions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _protected = new(StringComparer.Ordinal);

    internal string RememberLegacy(string name, string command, string arguments)
    {
        var id = Janus.Ahp.SessionMcp.definitionId(name, command, arguments);
        if (!_protected.ContainsKey(id))
        {
            _definitions[id] = new McpLaunch(command, arguments);
        }
        return id;
    }

    internal void RememberProtected(string id)
    {
        if (OperatingSystem.IsWindows())
        {
            _protected.TryAdd(id, 0);
            _definitions.TryRemove(id, out _);
        }
    }

    internal bool TryRegister(string name, string command, string arguments, out string id, out string? error)
    {
        id = Janus.Ahp.SessionMcp.definitionId(name, command, arguments);
        var launch = new McpLaunch(command, arguments);
        if (OperatingSystem.IsWindows())
        {
            string? temporary = null;
            byte[]? plaintext = null;
            try
            {
                plaintext = JsonSerializer.SerializeToUtf8Bytes(launch);
                var encrypted = ProtectedData.Protect(plaintext, Entropy(id), DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(_directory);
                temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, Path.Combine(_directory, id + ".bin"), overwrite: true);
                RememberProtected(id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException)
            {
                if (temporary is not null)
                {
                    try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                error = "Could not securely save MCP definition.";
                return false;
            }
            finally
            {
                if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        else
        {
            _definitions[id] = launch;
        }

        error = null;
        return true;
    }

    internal McpLaunch? Find(string name, string id)
    {
        if (id.Length != 64 || id.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
        {
            return null;
        }

        if (_definitions.TryGetValue(id, out var cached))
        {
            return Janus.Ahp.SessionMcp.definitionId(name, cached.Command, cached.Arguments) == id ? cached : null;
        }

        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        byte[]? plaintext = null;
        try
        {
            var encrypted = File.ReadAllBytes(Path.Combine(_directory, id + ".bin"));
            plaintext = ProtectedData.Unprotect(encrypted, Entropy(id), DataProtectionScope.CurrentUser);
            var launch = JsonSerializer.Deserialize<McpLaunch>(plaintext);
            if (launch is null || launch.Command is null || launch.Arguments is null ||
                Janus.Ahp.SessionMcp.definitionId(name, launch.Command, launch.Arguments) != id)
            {
                return null;
            }

            return launch;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static byte[] Entropy(string id) => Encoding.UTF8.GetBytes("Janus.ThreadMcp/v1/" + id);
}
