using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

internal sealed class McpCallProjection
{
    private const string Redacted = "[redacted]";
    private readonly bool _sensitive;
    private readonly Func<string, string> _redact;

    private McpCallProjection(string arguments, bool sensitive, Func<string, string> redact)
    {
        Arguments = arguments;
        _sensitive = sensitive;
        _redact = redact;
    }

    public string Arguments { get; }

    public static McpCallProjection Create(JsonElement arguments, Func<string, string>? redact = null)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("MCP tool arguments must be an object.", nameof(arguments));
        }

        redact ??= text => text;
        var projected = Project(arguments, out var sensitive);
        if (projected != Redacted)
        {
            using var safeArguments = new MemoryStream();
            using var source = JsonDocument.Parse(projected);
            using (var writer = new Utf8JsonWriter(safeArguments)) WriteRedacted(writer, source.RootElement, redact);
            projected = Encoding.UTF8.GetString(safeArguments.ToArray());
        }
        if (!sensitive && arguments.EnumerateObject().Count() == 1 &&
            arguments.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
        {
            projected = redact(text.GetString()!);
            if (TryProjectJson(projected, out var safeText, out var textSensitive) && textSensitive)
            {
                projected = safeText;
                sensitive = true;
            }
        }
        return new McpCallProjection(projected, sensitive, redact);
    }

    public string Output(string text)
    {
        if (_sensitive) return Redacted;
        return _redact(SanitizeOutput(text));
    }

    internal static string SanitizeOutput(string text) => TryProjectJson(text, out var projected, out var sensitive) && sensitive ? projected : text;

    public string ErrorForModel(string text) => _sensitive ? "MCP tool failed; details withheld." : Output(text);

    public McpToolResult Result(McpToolResult result)
    {
        var safe = Output(result.Payload.GetRawText());
        if (safe == Redacted)
            return McpToolResult.Text(result.IsError ? ErrorForModel(result.Output) : Redacted, result.IsError);

        var payload = JsonNode.Parse(safe)!.AsObject();
        payload.Remove("_meta");
        if (payload["content"] is JsonArray content)
        {
            foreach (var item in content)
                if (item is JsonObject part && part["text"] is JsonValue value && value.TryGetValue<string>(out var text))
                    part["text"] = Output(text);
        }
        return new McpToolResult(JsonSerializer.SerializeToElement(payload));
    }

    private static void WriteRedacted(Utf8JsonWriter writer, JsonElement value, Func<string, string> redact)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject())
            {
                writer.WritePropertyName(redact(property.Name));
                WriteRedacted(writer, property.Value, redact);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteRedacted(writer, item, redact);
            writer.WriteEndArray();
        }
        else if (value.ValueKind == JsonValueKind.String) writer.WriteStringValue(redact(value.GetString()!));
        else if (redact(value.GetRawText()) != value.GetRawText()) writer.WriteStringValue(Redacted);
        else value.WriteTo(writer);
    }

    private static bool TryProjectJson(string text, out string projected, out bool sensitive)
    {
        projected = text;
        sensitive = false;
        var prefix = text.AsSpan().TrimStart();
        if (prefix.IsEmpty || prefix[0] is not ('{' or '[')) return false;
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                projected = Project(document.RootElement, out sensitive);
                return true;
            }
        }
        catch (JsonException)
        {
        }
        return false;
    }

    private static string Project(JsonElement value, out bool sensitive)
    {
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        sensitive = false;
        CollectSecrets(value, false, secrets, ref sensitive);
        if (sensitive && ContainsVisibleSecret(value, secrets)) return Redacted;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, value);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void CollectSecrets(JsonElement value, bool hidden, HashSet<string> secrets, ref bool sensitive)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                var isSecret = IsSensitive(property.Name);
                sensitive |= isSecret;
                CollectSecrets(property.Value, hidden || isSecret, secrets, ref sensitive);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) CollectSecrets(item, hidden, secrets, ref sensitive);
        }
        else if (hidden && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } secret)
        {
            secrets.Add(secret);
        }
        else if (hidden && value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
        {
            secrets.Add(value.GetRawText());
        }
    }

    private static bool ContainsVisibleSecret(JsonElement value, HashSet<string> secrets)
    {
        bool Contains(string text) => secrets.Any(secret => text.Contains(secret, StringComparison.Ordinal));
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                if (Contains(property.Name)) return true;
                if (!IsSensitive(property.Name) && ContainsVisibleSecret(property.Value, secrets)) return true;
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                if (ContainsVisibleSecret(item, secrets)) return true;
        }
        else if (value.ValueKind == JsonValueKind.String ? Contains(value.GetString()!) : Contains(value.GetRawText()))
        {
            return true;
        }
        return false;
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject())
            {
                writer.WritePropertyName(property.Name);
                if (IsSensitive(property.Name))
                {
                    writer.WriteStringValue(Redacted);
                }
                else
                {
                    Write(writer, property.Value);
                }
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) Write(writer, item);
            writer.WriteEndArray();
        }
        else
        {
            value.WriteTo(writer);
        }
    }

    private static bool IsSensitive(string key)
    {
        var normalized = new string(key.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return normalized is "apikey" or "token" or "accesstoken" or "refreshtoken" or "secret" or
            "clientsecret" or "password" or "privatekey" or "authorization" or "cookie";
    }
}
