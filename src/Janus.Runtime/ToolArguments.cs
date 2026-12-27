using System.Text.Json;

namespace Janus.Runtime;

// Check the declared JSON shape before binding or running any call. In
// particular, MCP tools have no CLR method whose parameters can be inspected.
// Value-level and workspace-dependent business rules remain with the tool.
internal static class ToolArguments
{
    internal static bool Matches(JsonElement schema, JsonElement args)
    {
        var remaining = 65536;
        return Check(schema, args, 0);

        bool Check(JsonElement rule, JsonElement value, int depth)
        {
            if (--remaining < 0 || depth > 64) return false;
            if (rule.ValueKind != JsonValueKind.Object) return rule.ValueKind == JsonValueKind.True;
            if (rule.TryGetProperty("$ref", out var reference))
            {
                // Local schema definitions only. Never fetch external references.
                var path = reference.GetString();
                var target = schema;
                if (path == null || !path.StartsWith("#/", StringComparison.Ordinal)) return false;
                foreach (var segment in path[2..].Split('/'))
                    if (!target.TryGetProperty(segment.Replace("~1", "/").Replace("~0", "~"), out target)) return false;
                if (!Check(target, value, depth + 1)) return false;
            }
            if (rule.TryGetProperty("type", out var type) && !(type.ValueKind == JsonValueKind.Array
                ? type.EnumerateArray().Any(t => IsType(t.GetString(), value)) : IsType(type.GetString(), value))) return false;
            if (rule.TryGetProperty("enum", out var options) &&
                !options.EnumerateArray().Any(item => JsonElement.DeepEquals(value, item))) return false;
            if (rule.TryGetProperty("const", out var expected) && !JsonElement.DeepEquals(value, expected)) return false;
            if (rule.TryGetProperty("anyOf", out var any) &&
                !any.EnumerateArray().Any(item => Check(item, value, depth + 1))) return false;
            if (rule.TryGetProperty("allOf", out var all) &&
                !all.EnumerateArray().All(item => Check(item, value, depth + 1))) return false;
            if (rule.TryGetProperty("oneOf", out var one) &&
                one.EnumerateArray().Count(item => Check(item, value, depth + 1)) != 1) return false;

            if (value.ValueKind == JsonValueKind.Number)
            {
                int Compare(JsonElement bound) => value.TryGetDecimal(out var n) && bound.TryGetDecimal(out var b)
                    ? n.CompareTo(b) : value.GetDouble().CompareTo(bound.GetDouble());
                if (rule.TryGetProperty("minimum", out var lower) && Compare(lower) < 0 ||
                    rule.TryGetProperty("maximum", out var upper) && Compare(upper) > 0 ||
                    rule.TryGetProperty("exclusiveMinimum", out lower) && lower.ValueKind == JsonValueKind.Number && Compare(lower) <= 0 ||
                    rule.TryGetProperty("exclusiveMaximum", out upper) && upper.ValueKind == JsonValueKind.Number && Compare(upper) >= 0)
                    return false;
            }
            if (value.ValueKind == JsonValueKind.Array)
            {
                if (rule.TryGetProperty("minItems", out var min) && value.GetArrayLength() < min.GetInt32()) return false;
                if (rule.TryGetProperty("maxItems", out var max) && value.GetArrayLength() > max.GetInt32()) return false;
                if (rule.TryGetProperty("items", out var items))
                    foreach (var item in value.EnumerateArray())
                        if (!Check(items, item, depth + 1)) return false;
            }
            if (value.ValueKind == JsonValueKind.Object)
            {
                if (rule.TryGetProperty("required", out var required) &&
                    required.EnumerateArray().Any(key => !value.TryGetProperty(key.GetString()!, out _))) return false;
                var hasProperties = rule.TryGetProperty("properties", out var properties);
                var hasExtras = rule.TryGetProperty("additionalProperties", out var extra) &&
                    !rule.TryGetProperty("patternProperties", out _);
                foreach (var property in value.EnumerateObject())
                {
                    if (hasProperties && properties.TryGetProperty(property.Name, out var member))
                    {
                        if (!Check(member, property.Value, depth + 1)) return false;
                    }
                    else if (hasExtras && !Check(extra, property.Value, depth + 1)) return false;
                }
            }
            return true;
        }
    }

    private static bool IsType(string? type, JsonElement value) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var n) && decimal.IsInteger(n),
        "number" => value.ValueKind == JsonValueKind.Number,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "string" => value.ValueKind == JsonValueKind.String,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => false
    };
}
