using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

public static class JsonRpcNdjson
{
    internal sealed class OversizedFrame(JsonNode? id) : Exception("ACP message exceeds the transport limit.")
    {
        internal JsonNode? Id => id;
    }

    // Preserve a bounded outer JSON-RPC object when draining an oversized
    // request. The id can follow params. Never use a nested id or echo params.
    private sealed class EnvelopeOutline
    {
        private readonly StringBuilder _outer = new();
        private int _depth;
        private bool _quoted, _escaped;

        internal void Append(ReadOnlySpan<char> input)
        {
            foreach (char c in input)
            {
                if (_outer.Length >= 16384) return;
                var before = _depth;
                if (_escaped) _escaped = false;
                else if (_quoted && c == '\\') _escaped = true;
                else if (c == '"') _quoted = !_quoted;
                else if (!_quoted)
                {
                    if (c is '[' or '{') _depth++;
                    else if (c is ']' or '}') _depth--;
                }
                if (before <= 1 || _depth <= 1) _outer.Append(c);
            }
        }

        internal JsonNode? Id()
        {
            try
            {
                if (JsonNode.Parse(_outer.ToString()) is JsonObject obj && obj["id"] is JsonValue id &&
                    (id.TryGetValue<long>(out _) || id.TryGetValue<string>(out _))) return id.DeepClone();
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException) { }
            return null;
        }
    }

    // Bound the transport before ReadLineAsync/JSON parsing could allocate for
    // an arbitrarily long base64 value. Drain the rejected frame to resync.
    internal sealed class LineReader(StreamReader reader)
    {
        private const int MaxChars = 4 * 1024 * 1024;
        private readonly char[] _buffer = new char[8192];
        private int _start, _end;

        internal async ValueTask<string?> ReadAsync(CancellationToken token)
        {
            var line = new StringBuilder();
            EnvelopeOutline? outline = null;
            while (true)
            {
                if (_start == _end)
                {
                    _start = 0;
                    _end = await reader.ReadAsync(_buffer.AsMemory(), token).ConfigureAwait(false);
                    if (_end == 0) break;
                }
                int length = _buffer.AsSpan(_start, _end - _start).IndexOfAny('\r', '\n');
                int take = length < 0 ? _end - _start : length;
                if (outline == null && line.Length + take > MaxChars)
                {
                    outline = new EnvelopeOutline();
                    foreach (var chunk in line.GetChunks()) outline.Append(chunk.Span);
                    line = new StringBuilder();
                }
                if (outline != null) outline.Append(_buffer.AsSpan(_start, take));
                else line.Append(_buffer, _start, take);
                _start += take;
                if (length >= 0)
                {
                    _start++;
                    break;
                }
            }
            if (outline != null) throw new OversizedFrame(outline.Id());
            return _end == 0 && line.Length == 0 ? null : line.ToString();
        }
    }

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
