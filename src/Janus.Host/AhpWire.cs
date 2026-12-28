using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Janus.Ahp;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host;

internal static class AhpJson
{
    public const string ProtocolVersion = "janus-ahp/1";

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Request(long id, string method, object? @params) =>
        JsonSerializer.Serialize(new JsonRpcRequest
        {
            Jsonrpc = "2.0",
            Id = id,
            Method = method,
            Params = @params
        }, Options);

    public static string Failure(object? id, int code, string message) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } });

    public static string Response(object? id, object result) =>
        JsonSerializer.Serialize(new JsonRpcResponse
        {
            Jsonrpc = "2.0",
            Id = id,
            Result = result
        }, Options);

    public static string Notification(string method, object @params) =>
        JsonSerializer.Serialize(new JsonRpcRequest
        {
            Jsonrpc = "2.0",
            Method = method,
            Params = @params
        }, Options);

    public static object? ReadId(JsonNode? message)
    {
        if (message?["id"] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<long>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        return null;
    }
}

internal sealed class JsonRpcRequest
{
    public string Jsonrpc { get; set; } = "2.0";
    public object? Id { get; set; }
    public string Method { get; set; } = "";
    public object? Params { get; set; }
}

internal sealed class JsonRpcResponse
{
    public string Jsonrpc { get; set; } = "2.0";
    public object? Id { get; set; }
    public object? Result { get; set; }
}

internal sealed class InitializeResult
{
    public Guid InstanceId { get; init; }
    public string ProtocolVersion { get; set; } = AhpJson.ProtocolVersion;
    public string SessionId { get; set; } = "";
    public bool ImagePrompts { get; set; }
    public bool Scripted { get; init; }
    public string? DefaultCoworkWorkspace { get; init; }
    public JanusBuild? HostBuild { get; init; }
}

internal sealed class SubscribeResult
{
    public long Seq { get; set; }
    public Codec.SessionDto Snapshot { get; set; } = Codec.emptySessionDto;
}

internal sealed class ActionNotice
{
    public long Seq { get; set; }
    public Codec.ActionDto Action { get; set; } = Codec.emptyDto;
}

internal sealed class ThreadIdResult
{
    public string? ThreadId { get; set; }
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
}

internal sealed class OkResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string Code { get; set; } = "";
    public bool Retryable { get; set; }

    public static OkResult Success() => new() { Ok = true };

    public static OkResult Fail(string? error, string code = "request_rejected", bool retryable = false) =>
        new() { Ok = false, Error = error, Code = code, Retryable = retryable };
}

internal static class AhpSnapshot
{
    public static Codec.SessionDto Write(HostState hostState) => Codec.hostStateToDto(hostState);

    public static HostState Read(Codec.SessionDto dto) => Codec.hostStateFromDto(dto);

    public static AhpAction ReadAction(JsonNode? node)
    {
        var dto = node.Deserialize<Codec.ActionDto>(AhpJson.Options) ?? throw new InvalidOperationException("Missing action.");
        return Codec.ofDto(dto);
    }

    public static (AhpAction Action, long? TimestampUtc) ReadActionStamped(JsonNode? node)
    {
        var dto = node.Deserialize<Codec.ActionDto>(AhpJson.Options) ?? throw new InvalidOperationException("Missing action.");
        return (Codec.ofDto(dto), dto.TimestampUtc);
    }
}
