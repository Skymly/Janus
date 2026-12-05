using System.Diagnostics;
using System.Text.Json;

namespace Janus.Runtime;

public sealed record McpBinding(IMcpClient Client, McpTool Tool, string FunctionName)
{
    public string Server => Client.ServerName;

    public string Name => Tool.Name;
}

public static class McpCatalog
{
    public static string FunctionName(IMcpClient client, McpTool tool)
    {
        var natural = NaturalName(client, tool);
        var safe = new string(natural.Select(ch =>
            char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_').ToArray());
        return safe[..Math.Min(safe.Length, 64)];
    }

    private static string NaturalName(IMcpClient client, McpTool tool) =>
        client.ServerName == "env" ? "mcp_" + tool.Name : "mcp_" + client.ServerName + "_" + tool.Name;

    private sealed record Candidate(IMcpClient Client, McpTool Tool, string Base, string Natural);

    public static async Task<IReadOnlyList<McpBinding>> BindAsync(
        IReadOnlyList<IMcpClient> clients,
        CancellationToken cancellationToken,
        Action<string>? warn = null)
    {
        warn ??= message => Trace.TraceWarning("{0}", message);
        var candidates = new List<Candidate>();
        var selected = new Dictionary<string, IMcpClient>(StringComparer.Ordinal);
        foreach (var client in clients)
        {
            selected[client.ServerName] = client;
        }

        foreach (var client in selected.Values.OrderBy(client => client.ServerName, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<McpTool> tools;
            try
            {
                tools = await client.ListToolsAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                warn("MCP discovery failed: " + client.ServerName);
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tool in tools)
            {
                if (tool is null || string.IsNullOrWhiteSpace(tool.Name)) continue;
                if (!seen.Add(tool.Name))
                {
                    warn("MCP duplicate tool: " + client.ServerName + "/" + tool.Name);
                    continue;
                }
                candidates.Add(new Candidate(client, tool, FunctionName(client, tool), NaturalName(client, tool)));
            }
        }

        var reserved = candidates.Select(candidate => candidate.Base).ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var bindings = new List<McpBinding>();
        foreach (var group in candidates.GroupBy(candidate => candidate.Base, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var index = 2;
            foreach (var candidate in group
                .OrderBy(candidate => candidate.Natural == candidate.Base ? 0 : 1)
                .ThenBy(candidate => candidate.Client.ServerName == "env" ? 0 : 1)
                .ThenBy(candidate => candidate.Client.ServerName, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Tool.Name, StringComparer.Ordinal))
            {
                var name = candidate.Base;
                if (used.Contains(name))
                {
                    do
                    {
                        var suffix = "__" + index++;
                        name = candidate.Base[..Math.Min(candidate.Base.Length, 64 - suffix.Length)] + suffix;
                    }
                    while (reserved.Contains(name) || used.Contains(name));
                    warn("MCP tool name collision: " + candidate.Client.ServerName + "/" + candidate.Tool.Name);
                }
                used.Add(name);
                bindings.Add(new McpBinding(candidate.Client, candidate.Tool, name));
            }
        }

        return bindings;
    }

    public static Task<string> CallAsync(
        IReadOnlyList<IMcpClient> clients,
        string server,
        string name,
        string text,
        CancellationToken cancellationToken) =>
        CallAsync(clients, server, name, JsonSerializer.SerializeToElement(new { text }), cancellationToken);

    public static Task<string> CallAsync(
        IReadOnlyList<IMcpClient> clients,
        string server,
        string name,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var client = clients.LastOrDefault(item => item.ServerName == server)
            ?? throw new InvalidOperationException("MCP server not configured: " + server);
        return client.CallAsync(name, arguments, cancellationToken);
    }
}
