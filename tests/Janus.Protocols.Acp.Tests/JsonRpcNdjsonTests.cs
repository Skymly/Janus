using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp.Tests;

public class JsonRpcNdjsonTests
{
    [Fact]
    public void EncodedMessageHasJsonRpc20AndNoEmbeddedNewlines()
    {
        var message = JsonRpcNdjson.Request(1, "initialize", new JsonObject
        {
            ["protocolVersion"] = 1,
            ["note"] = "line1\nline2"
        });

        var line = JsonRpcNdjson.Encode(message);

        Assert.Contains("\"jsonrpc\":\"2.0\"", line.Replace(" ", ""));
        Assert.DoesNotContain("\n", line);
        Assert.DoesNotContain("\r", line);

        var parsed = JsonRpcNdjson.Parse(line);
        Assert.Equal("2.0", parsed["jsonrpc"]!.GetValue<string>());
        Assert.Equal("initialize", parsed["method"]!.GetValue<string>());
        Assert.Equal("line1\nline2", parsed["params"]!["note"]!.GetValue<string>());
    }

    [Fact]
    public void ReadSplitsRequestFromReply()
    {
        var request = JsonRpcNdjson.Read(JsonRpcNdjson.Encode(JsonRpcNdjson.Request(
            1,
            "initialize",
            new JsonObject { ["protocolVersion"] = 1 })));
        Assert.True(request.HasMethod);
        Assert.Equal("initialize", request.Method);
        Assert.Equal(1, request.Params!["protocolVersion"]!.GetValue<int>());
        Assert.True(JsonRpcNdjson.TryGetIntId(request.Id, out var requestId));
        Assert.Equal(1, requestId);

        var reply = JsonRpcNdjson.Read(JsonRpcNdjson.Encode(JsonRpcNdjson.Success(
            JsonValue.Create(7),
            new JsonObject { ["ok"] = true })));
        Assert.False(reply.HasMethod);
        Assert.True(JsonRpcNdjson.TryGetIntId(reply.Id, out var replyId));
        Assert.Equal(7, replyId);
        Assert.True(reply.Message["result"]!["ok"]!.GetValue<bool>());
    }
}
