using System.Text.Json;

namespace Janus.Runtime;

public sealed record McpTool(string Name, string Description, JsonElement InputSchema)
{
    public JsonElement InputSchema { get; } = InputSchema.Clone();
    private static readonly JsonElement TextSchema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}""");
    public McpTool(string name, string description) : this(name, description, TextSchema) { }
}

public interface IMcpClient : IAsyncDisposable
{
    string ServerName { get; }

    string Redact(string text) => text;
    bool ContainsSecret(string text) => false;

    Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken);

    Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken);
    Task<string> CallAsync(string name, string text, CancellationToken cancellationToken) =>
        CallAsync(name, JsonSerializer.SerializeToElement(new { text }), cancellationToken);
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

    public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!string.Equals(name, "echo", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unknown MCP tool " + name);
        }

        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("MCP echo requires a string text argument.");
        }

        return Task.FromResult(text.GetString()!);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
