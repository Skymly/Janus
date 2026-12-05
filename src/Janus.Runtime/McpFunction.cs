using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

internal sealed class McpFunction(McpBinding binding, WorkspaceTools workspace) : AIFunction
{
    public override string Name => binding.FunctionName;
    public override string Description => binding.Tool.Description;
    public override JsonElement JsonSchema => binding.Tool.InputSchema;

    internal static string Error(string message) => JsonSerializer.Serialize(new { isError = true, message });

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JsonElement payload;
        try
        {
            payload = JsonSerializer.SerializeToElement((IDictionary<string, object?>)arguments);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Error("Invalid MCP tool arguments.");
        }
        return await workspace.CallMcpAsync(binding, payload).ConfigureAwait(false);
    }
}
