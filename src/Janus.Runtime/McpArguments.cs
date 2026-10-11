using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Janus.Runtime;

public static class McpArguments
{
    public static string Encode(JsonArray? args)
    {
        if (args is null || args.Count == 0)
        {
            return "";
        }

        var values = new List<string>(args.Count);
        foreach (var item in args)
        {
            values.Add(item?.GetValue<string>() ?? "");
        }

        return JsonSerializer.Serialize(values);
    }

    public static void Apply(ProcessStartInfo start, string? arguments)
    {
        if (TryReadList(arguments, out var args))
        {
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(arguments))
        {
            start.Arguments = arguments;
        }
    }

    public static bool TryReadList(string? arguments, out IReadOnlyList<string> args)
    {
        args = [];
        if (string.IsNullOrWhiteSpace(arguments) || !arguments.TrimStart().StartsWith('['))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<List<string>>(arguments);
            if (parsed is null)
            {
                return false;
            }

            args = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
