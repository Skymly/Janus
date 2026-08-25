using System.Text;
using System.Text.Json.Nodes;
using Janus.Protocols.Acp;

namespace Janus.Protocols.Acp.Tests;

internal sealed class FakeAcpServer : IAsyncDisposable
{
    private readonly StreamReader _input;
    private readonly StreamWriter _output;
    private readonly Task _run;
    private JsonNode? _promptId;

    public FakeAcpServer(Stream input, Stream output)
    {
        _input = new StreamReader(input, new UTF8Encoding(false), false, 1024, leaveOpen: true);
        _output = new StreamWriter(output, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        _run = Task.Run(RunAsync);
    }

    public string LastPrompt { get; private set; } = "";
    public string PermissionOption { get; private set; } = "";

    private async Task RunAsync()
    {
        while (await _input.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var message = JsonRpcNdjson.Parse(line);
            var method = message["method"]?.GetValue<string>();
            var id = message["id"];
            if (method == "initialize")
            {
                await WriteAsync(JsonRpcNdjson.Success(id?.DeepClone(), new JsonObject
                {
                    ["protocolVersion"] = 1,
                    ["agentCapabilities"] = new JsonObject { ["loadSession"] = false }
                })).ConfigureAwait(false);
            }
            else if (method == "session/new")
            {
                await WriteAsync(JsonRpcNdjson.Success(id?.DeepClone(), new JsonObject { ["sessionId"] = "ext-1" }))
                    .ConfigureAwait(false);
            }
            else if (method == "session/prompt")
            {
                _promptId = id?.DeepClone();
                LastPrompt = message["params"]?["prompt"]?[0]?["text"]?.GetValue<string>() ?? "";
                await WriteAsync(JsonRpcNdjson.Request(
                    9001,
                    "session/request_permission",
                    new JsonObject
                    {
                        ["sessionId"] = "ext-1",
                        ["toolCall"] = new JsonObject
                        {
                            ["toolCallId"] = "ext-tool",
                            ["title"] = "external write",
                            ["kind"] = "edit",
                            ["status"] = "pending"
                        }
                    })).ConfigureAwait(false);
            }
            else if (id is JsonValue value && value.TryGetValue<int>(out var inbound) && inbound == 9001)
            {
                PermissionOption = message["result"]?["outcome"]?["optionId"]?.GetValue<string>() ?? "";
                await WriteAsync(JsonRpcNdjson.Notification(
                    "session/update",
                    new JsonObject
                    {
                        ["sessionId"] = "ext-1",
                        ["update"] = new JsonObject
                        {
                            ["sessionUpdate"] = "agent_message_chunk",
                            ["content"] = new JsonObject { ["type"] = "text", ["text"] = "janus-0.6" }
                        }
                    })).ConfigureAwait(false);
                if (_promptId is not null)
                {
                    await WriteAsync(JsonRpcNdjson.Success(
                        _promptId,
                        new JsonObject { ["stopReason"] = PermissionOption == "reject_once" ? "cancelled" : "end_turn" }))
                        .ConfigureAwait(false);
                }
            }
        }
    }

    private Task WriteAsync(JsonObject message) => _output.WriteLineAsync(JsonRpcNdjson.Encode(message));

    public async ValueTask DisposeAsync()
    {
        try { _input.Dispose(); } catch { }
        try { _output.Dispose(); } catch { }
        try { await _run.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
    }
}
