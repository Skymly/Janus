namespace Janus.Runtime;

public sealed record McpTool(string Name, string Description);

public interface IMcpClient : IAsyncDisposable
{
    string ServerName { get; }

    Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken);

    Task<string> CallAsync(string name, string text, CancellationToken cancellationToken);
}

public sealed class EchoMcpClient : IMcpClient
{
    public EchoMcpClient(string serverName = "env")
    {
        ServerName = string.IsNullOrWhiteSpace(serverName) ? "env" : serverName;
    }

    public string ServerName { get; }

    public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<McpTool>>([new McpTool("echo", "Echo the given text back unchanged.")]);

    public Task<string> CallAsync(string name, string text, CancellationToken cancellationToken)
    {
        if (!string.Equals(name, "echo", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unknown MCP tool " + name);
        }

        return Task.FromResult(text ?? "");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
