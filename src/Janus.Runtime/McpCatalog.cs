namespace Janus.Runtime;

public sealed record McpBinding(IMcpClient Client, McpTool Tool, string FunctionName)
{
    public string Server => Client.ServerName;

    public string Name => Tool.Name;
}

public static class McpCatalog
{
    public static string FunctionName(IMcpClient client, McpTool tool) =>
        client.ServerName == "env" ? "mcp_" + tool.Name : "mcp_" + client.ServerName + "_" + tool.Name;

    public static async Task<IReadOnlyList<McpBinding>> BindAsync(
        IReadOnlyList<IMcpClient> clients,
        CancellationToken cancellationToken)
    {
        var bindings = new List<McpBinding>();
        foreach (var client in clients)
        {
            foreach (var tool in await client.ListToolsAsync(cancellationToken).ConfigureAwait(false))
            {
                bindings.Add(new McpBinding(client, tool, FunctionName(client, tool)));
            }
        }

        return bindings;
    }

    public static Task<string> CallAsync(
        IReadOnlyList<IMcpClient> clients,
        string server,
        string name,
        string text,
        CancellationToken cancellationToken)
    {
        var client = clients.FirstOrDefault(item => item.ServerName == server)
            ?? throw new InvalidOperationException("MCP server not configured: " + server);
        return client.CallAsync(name, text, cancellationToken);
    }
}
