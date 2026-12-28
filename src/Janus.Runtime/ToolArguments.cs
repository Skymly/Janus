using System.Text.Json;

namespace Janus.Runtime;

// Check the declared JSON shape before binding or running any call. In
// particular, MCP tools have no CLR method whose parameters can be inspected.
// Share static argument checks with the tools. Filesystem checks stay at execution time.
internal static class ToolArguments
{
    // Only completed JSON calls reach this path. Use the same options as
    // MEAI, and report schema field names only, never invalid payloads.
    internal static string? Correction(string name,JsonElement schema,JsonElement args,JsonSerializerOptions options)
    {
        bool Has(string key) => args.TryGetProperty(key,out var value) && value.ValueKind!=JsonValueKind.Null;
        T? Read<T>(string key) => Has(key) ? args.GetProperty(key).Deserialize<T>(options) : default;
        if (schema.TryGetProperty("required",out var required))
            foreach (var field in required.EnumerateArray())
                if (!Has(field.GetString()!)) return field.GetString()+": required for "+name;
        var properties=schema.GetProperty("properties");
        foreach (var field in args.EnumerateObject())
            if (!properties.TryGetProperty(field.Name,out _)) return "fields: unexpected parameter for "+name+". Use only its declared fields.";
        if (!Matches(schema,args))
        {
            foreach (var field in args.EnumerateObject())
                if (!Matches(properties.GetProperty(field.Name),field.Value))
                    return field.Name+": invalid shape. "+(field.Name=="actions" ? DesktopAction.Example : "Check the declared JSON type.");
            return "fields: invalid "+name+" arguments; check required types.";
        }
        try
        {
            var scope=Read<string>("scope");
            var paths=Read<string[]>("checkPaths");
            var check=new CheckDeclaration(Read<string>("expectedStdout"),Read<string>("checkId"),scope,
                Read<int?>("expectedChecks"),Read<string>("baseline"),paths,Roles:Read<string[]>("checkRoles"),
                Progress:Read<ProgressContract>("progress"));
            if (name=="RunProcess")
            {
                var build=Read<bool>("build");
                var artifact=Read<string>("artifact");
                if (BuildEvidence.Options(check,build,artifact,Read<bool>("reuseBuild")) is { } error) return error;
                var executable=Read<string>("executable");
                var argv=Read<string[]>("arguments");
                if (string.IsNullOrWhiteSpace(executable) || argv==null || argv.Any(a=>a==null))
                    return "executable/arguments: supply a program and an array of strings.";
                if (check.Count != null && (executable == "dotnet" || executable == BuildEvidence.Dotnet) &&
                    argv is ["restore" or "build", ..])
                    return argv[0] == "restore"
                        ? "dotnet restore: omit expectedChecks, checkId, scope and checkPaths. Restore is not a PASS/FAIL manifest. For compile verification use " + BuildEvidence.Example
                        : "dotnet build: omit expectedChecks. For compile verification use " + BuildEvidence.Example;
                return build && BuildEvidence.Parse(executable,argv,artifact)==null
                    ? "executable/arguments or artifact: invalid build target or flags. "+BuildEvidence.Help : null;
            }
            if (name is "RunCommand" or "RunScript" or "RunTurnFile") return check.Error;
            var actions=Read<DesktopAction[]>("actions");
            var app=Read<string>("appType");
            var type=Read<string>("windowType");
            var body=Read<string>("body");
            var issue=name=="RunAvaloniaCheck"
                ? check.Error ?? WorkspaceTools.ModeError(body,app,type,actions,Read<int>("expectedChecks"))
                : WorkspaceTools.FrameError(app!,type!,Read<string>("target")!,Read<string>("visualCheck")!,scope!,
                    Read<string>("purpose")!,Read<string>("stateId"),Read<int?>("width"),Read<int?>("height"),
                    Read<string[]>("visible"),actions);
            return issue ?? WorkspaceTools.DesktopError(Read<string>("project")!,Read<string>("framework")!,
                Read<string>("avaloniaVersion")!,Read<string>("headlessVersion"),paths,body);
        }
        catch (JsonException) { return "fields: invalid value or number outside supported range for "+name; }
    }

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
