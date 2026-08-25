using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

public static class LoopbackAcp
{
    public static Task<AcpClient> ConnectAsync(CancellationToken cancellationToken)
    {
        var toAgent = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
        var fromAgent = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.None);
        var agentIn = new AnonymousPipeClientStream(PipeDirection.In, toAgent.ClientSafePipeHandle);
        var agentOut = new AnonymousPipeClientStream(PipeDirection.Out, fromAgent.ClientSafePipeHandle);
        var agent = new LoopbackAcpAgent(agentIn, agentOut);
        _ = agent.RunAsync(cancellationToken);
        return Task.FromResult(new AcpClient(fromAgent, toAgent));
    }
}

internal sealed class LoopbackAcpAgent
{
    private readonly StreamReader _input;
    private readonly StreamWriter _output;
    private JsonNode? _promptId;

    public LoopbackAcpAgent(Stream input, Stream output)
    {
        _input = new StreamReader(input, new UTF8Encoding(false), false, 1024, leaveOpen: false);
        _output = new StreamWriter(output, new UTF8Encoding(false), 1024, leaveOpen: false)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                await HandleAsync(JsonRpcNdjson.Parse(line), cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
        }
        finally
        {
            try { _input.Dispose(); } catch { }
            try { _output.Dispose(); } catch { }
        }
    }

    private async Task HandleAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var method = message["method"]?.GetValue<string>();
        var id = message["id"];
        if (method == "initialize")
        {
            await WriteAsync(JsonRpcNdjson.Success(id?.DeepClone(), new JsonObject
            {
                ["protocolVersion"] = 1,
                ["agentCapabilities"] = new JsonObject { ["loadSession"] = false }
            }), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (method == "session/new")
        {
            await WriteAsync(JsonRpcNdjson.Success(id?.DeepClone(), new JsonObject { ["sessionId"] = "loopback" }), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (method == "session/prompt")
        {
            _promptId = id?.DeepClone();
            await WriteAsync(JsonRpcNdjson.Request(
                9001,
                "session/request_permission",
                new JsonObject
                {
                    ["sessionId"] = "loopback",
                    ["toolCall"] = new JsonObject
                    {
                        ["toolCallId"] = "ext-tool",
                        ["title"] = "external write",
                        ["kind"] = "edit",
                        ["status"] = "pending"
                    }
                }), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (method == "session/cancel")
        {
            if (_promptId is not null)
            {
                await WriteAsync(JsonRpcNdjson.Success(_promptId, new JsonObject { ["stopReason"] = "cancelled" }), cancellationToken)
                    .ConfigureAwait(false);
                _promptId = null;
            }

            return;
        }

        if (id is JsonValue value && value.TryGetValue<int>(out var inbound) && inbound == 9001)
        {
            var option = message["result"]?["outcome"]?["optionId"]?.GetValue<string>() ?? "";
            if (option != "reject_once")
            {
                await WriteAsync(JsonRpcNdjson.Notification(
                    "session/update",
                    new JsonObject
                    {
                        ["sessionId"] = "loopback",
                        ["update"] = new JsonObject
                        {
                            ["sessionUpdate"] = "agent_message_chunk",
                            ["content"] = new JsonObject { ["type"] = "text", ["text"] = "janus-0.6" }
                        }
                    }), cancellationToken).ConfigureAwait(false);
            }

            if (_promptId is not null)
            {
                await WriteAsync(JsonRpcNdjson.Success(
                    _promptId,
                    new JsonObject { ["stopReason"] = option == "reject_once" ? "cancelled" : "end_turn" }), cancellationToken)
                    .ConfigureAwait(false);
                _promptId = null;
            }
        }
    }

    private Task WriteAsync(JsonObject message, CancellationToken cancellationToken) =>
        _output.WriteLineAsync(JsonRpcNdjson.Encode(message));
}
