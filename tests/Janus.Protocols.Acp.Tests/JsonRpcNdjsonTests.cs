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
}
