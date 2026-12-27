using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

public static class LoopbackAcp
{
    public static ConcurrentQueue<string> PromptTexts { get; } = new();

    public static Task<AcpClient> ConnectAsync(CancellationToken cancellationToken)
    {
        var toAgent = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
        var fromAgent = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.None);
        var agentIn = new AnonymousPipeClientStream(PipeDirection.In, toAgent.ClientSafePipeHandle);
        var agentOut = new AnonymousPipeClientStream(PipeDirection.Out, fromAgent.ClientSafePipeHandle);
        var agent = new LoopbackAcpAgent(agentIn, agentOut);
        _ = agent.RunAsync(cancellationToken);
        return Task.FromResult(new AcpClient(fromAgent, toAgent, () =>
        {
            fromAgent.Dispose();
            toAgent.Dispose();
            return ValueTask.CompletedTask;
        }));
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

                await HandleAsync(JsonRpcNdjson.Read(line), cancellationToken).ConfigureAwait(false);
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

    private async Task HandleAsync(JsonRpcNdjson.Envelope envelope, CancellationToken cancellationToken)
    {
        var method = envelope.Method;
        var id = envelope.Id;
        if (method == AcpMethods.Initialize)
        {
            await WriteAsync(JsonRpcNdjson.Success(id?.DeepClone(), new JsonObject
            {
                ["protocolVersion"] = AcpMethods.ProtocolVersion,
                ["agentCapabilities"] = new JsonObject { ["loadSession"] = false }
            }), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (method == AcpMethods.SessionNew)
        {
            await WriteAsync(JsonRpcNdjson.Success(id?.DeepClone(), new JsonObject { ["sessionId"] = "loopback" }), cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (method == AcpMethods.SessionPrompt)
        {
            _promptId = id?.DeepClone();
            var texts = new List<string>();
            if (envelope.Params?["prompt"] is JsonArray parts)
            {
                foreach (var part in parts)
                {
                    var text = part?["text"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        texts.Add(text);
                    }
                }
            }

            LoopbackAcp.PromptTexts.Enqueue(string.Join("\n", texts));
            await WriteAsync(JsonRpcNdjson.Request(
                9001,
                AcpMethods.SessionRequestPermission,
                new JsonObject
                {
                    ["sessionId"] = "loopback",
                    ["options"] = new JsonArray
                    {
                        new JsonObject { ["optionId"] = "loopback-deny", ["kind"] = "reject_once", ["name"] = "Decline" },
                        new JsonObject { ["optionId"] = "loopback-ok", ["kind"] = "allow_once", ["name"] = "Allow once" }
                    },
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

        if (method == AcpMethods.SessionCancel)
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
            var option = envelope.Message["result"]?["outcome"]?["optionId"]?.GetValue<string>() ?? "";
            if (option == "loopback-ok")
            {
                await WriteAsync(JsonRpcNdjson.Notification(
                    AcpMethods.SessionUpdate,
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
                    new JsonObject { ["stopReason"] = option != "loopback-ok" ? "cancelled" : "end_turn" }), cancellationToken)
                    .ConfigureAwait(false);
                _promptId = null;
            }
        }
    }

    private Task WriteAsync(JsonObject message, CancellationToken cancellationToken) =>
        _output.WriteLineAsync(JsonRpcNdjson.Encode(message));
}
