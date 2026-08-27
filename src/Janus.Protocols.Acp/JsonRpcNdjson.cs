using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

public static class JsonRpcNdjson
{
    public const string Version = "2.0";
    public const int ParseError = -32700;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    public const int ServerError = -32000;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public readonly record struct Envelope(JsonObject Message, JsonNode? Id, string? Method, JsonNode? Params)
    {
        public bool HasMethod => !string.IsNullOrWhiteSpace(Method);
    }

    public static Envelope Read(string line)
    {
        var message = Parse(line);
        return new Envelope(message, message["id"], message["method"]?.GetValue<string>(), message["params"]);
    }

    public static JsonObject Request(int id, string method, JsonNode? @params) =>
        Request(JsonValue.Create(id), method, @params);

    public static JsonObject Request(JsonNode? id, string method, JsonNode? @params)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = Version,
            ["method"] = method
        };
        if (id is not null)
        {
            message["id"] = id.DeepClone();
        }

        if (@params is not null)
        {
            message["params"] = @params.DeepClone();
        }

        return message;
    }

    public static JsonObject Notification(string method, JsonNode? @params)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = Version,
            ["method"] = method
        };
        if (@params is not null)
        {
            message["params"] = @params.DeepClone();
        }

        return message;
    }

    public static JsonObject Success(JsonNode? id, JsonNode? result) => new()
    {
        ["jsonrpc"] = Version,
        ["id"] = id?.DeepClone(),
        ["result"] = result?.DeepClone()
    };

    public static JsonObject Failure(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = Version,
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };

    public static string Encode(JsonObject message)
    {
        message["jsonrpc"] = Version;
        var json = message.ToJsonString(Options);
        if (json.Contains('\n') || json.Contains('\r'))
        {
            throw new InvalidOperationException("ACP JSON-RPC messages must not contain embedded newlines.");
        }

        return json;
    }

    public static JsonObject Parse(string line)
    {
        if (JsonNode.Parse(line) is not JsonObject message)
        {
            throw new InvalidOperationException("ACP message must be a JSON object.");
        }

        return message;
    }

    public static bool TryGetIntId(JsonNode? id, out int value)
    {
        if (id is JsonValue json && json.TryGetValue(out value))
        {
            return true;
        }

        value = default;
        return false;
    }
}
