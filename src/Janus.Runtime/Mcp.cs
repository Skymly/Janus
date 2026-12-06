using System.Text.Json;

namespace Janus.Runtime;

public sealed record McpTool(string Name, string Description, JsonElement InputSchema)
{
    public JsonElement InputSchema { get; } = InputSchema.Clone();
    private static readonly JsonElement TextSchema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}""");
    public McpTool(string name, string description) : this(name, description, TextSchema) { }
}

public sealed class McpToolResult
{
    public McpToolResult(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !(payload.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array) &&
            !(payload.TryGetProperty("structuredContent", out var structured) && structured.ValueKind == JsonValueKind.Object))
        {
            throw new InvalidOperationException("Invalid MCP tools/call result.");
        }

        if (payload.TryGetProperty("isError", out var isError))
        {
            if (isError.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidOperationException("Invalid MCP tools/call result.");
            IsError = isError.GetBoolean();
        }

        Payload = payload.Clone();
        var text = content.ValueKind == JsonValueKind.Array
            ? string.Concat(content.EnumerateArray().Select(item =>
                item.ValueKind == JsonValueKind.Object && item.TryGetProperty("text", out var part) &&
                part.ValueKind == JsonValueKind.String ? part.GetString() : null))
            : "";
        Output = text.Length > 0 ? text : IsError ? "MCP tool failed." : payload.GetRawText();
    }

    public JsonElement Payload { get; }
    public string Output { get; private init; }
    public bool IsError { get; }

    public static McpToolResult Text(string text, bool isError = false) => new(JsonSerializer.SerializeToElement(new
    {
        content = new[] { new { type = "text", text } }, isError
    })) { Output = text };

    internal string TextOrThrow() => IsError ? throw new InvalidOperationException(Output) : Output;
}

public interface IMcpClient : IAsyncDisposable
{
    string ServerName { get; }
    bool IsAvailable => true;

    string Redact(string text) => text;
    bool ContainsSecret(string text) => false;

    Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken);

    Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken);
    Task<string> CallAsync(string name, string text, CancellationToken cancellationToken) =>
        CallAsync(name, JsonSerializer.SerializeToElement(new { text }), cancellationToken);

    async Task<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken) =>
        McpToolResult.Text(await CallAsync(name, arguments, cancellationToken).ConfigureAwait(false));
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
