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

    private readonly int _version;
    public bool Opened { get; private set; }
    public TaskCompletionSource<string> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeAcpServer(Stream input, Stream output, int version = 1)
    {
        _version = version;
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
                    ["protocolVersion"] = _version,
                    ["agentCapabilities"] = new JsonObject { ["loadSession"] = false }
                })).ConfigureAwait(false);
            }
            else if (method == "session/new")
            {
                Opened = true;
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
                        ["options"] = new JsonArray
                        {
                            new JsonObject { ["optionId"] = "fixture-deny", ["kind"] = "reject_once", ["name"] = "Decline" },
                            new JsonObject { ["optionId"] = "fixture-ok", ["kind"] = "allow_once", ["name"] = "Allow once" }
                        },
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
                var outcome = message["result"]?["outcome"]?["outcome"]?.GetValue<string>() ?? "";
                Outcome.TrySetResult(outcome);
                if (outcome == "cancelled") return;
                PermissionOption = message["result"]?["outcome"]?["optionId"]?.GetValue<string>() ?? "";
                foreach (var chunk in new[] { "janus", " ", "0.6" })
                    await WriteAsync(JsonRpcNdjson.Notification(
                    "session/update",
                    new JsonObject
                    {
                        ["sessionId"] = "ext-1",
                        ["update"] = new JsonObject
                        {
                            ["sessionUpdate"] = "agent_message_chunk",
                            ["content"] = new JsonObject { ["type"] = "text", ["text"] = chunk }
                        }
                    })).ConfigureAwait(false);
                if (_promptId is not null)
                {
                    await WriteAsync(JsonRpcNdjson.Success(
                        _promptId,
                        new JsonObject { ["stopReason"] = PermissionOption != "fixture-ok" ? "cancelled" : "end_turn" }))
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
