using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

internal static class PromptContent
{
    private readonly record struct Kind(string Type, string Capability, Func<JsonObject, string?> Text);

    private static readonly Kind[] Kinds =
    [
        new("image", "image", ImageText),
        new("audio", "audio", AudioText),
        new("resource", "embeddedContext", ResourceText)
    ];

    public static JsonObject Capabilities()
    {
        var capabilities = new JsonObject();
        foreach (var kind in Kinds)
        {
            capabilities[kind.Capability] = true;
        }

        return capabilities;
    }

    public static string Flatten(JsonNode? prompt)
    {
        if (prompt is not JsonArray blocks)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (var block in blocks)
        {
            if (block is not JsonObject content)
            {
                continue;
            }

            var type = content["type"]?.GetValue<string>();
            var text = type switch
            {
                "text" => content["text"]?.GetValue<string>(),
                "resource_link" => ResourceLinkText(content),
                _ => KindText(type, content)
            };
            if (!string.IsNullOrEmpty(text))
            {
                parts.Add(text);
            }
        }

        return string.Join("\n", parts);
    }

    private static string? KindText(string? type, JsonObject content)
    {
        foreach (var kind in Kinds)
        {
            if (kind.Type == type)
            {
                return kind.Text(content);
            }
        }

        return null;
    }

    private static string? ImageText(JsonObject content)
    {
        var mime = content["mimeType"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(mime) ? "image" : mime;
    }

    private static string? AudioText(JsonObject content)
    {
        var mime = content["mimeType"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(mime) ? "audio" : mime;
    }

    private static string? ResourceText(JsonObject content) =>
        content["resource"]?["text"]?.GetValue<string>();

    private static string? ResourceLinkText(JsonObject content)
    {
        var name = content["name"]?.GetValue<string>();
        var uri = content["uri"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(uri))
        {
            return name + " (" + uri + ")";
        }

        return string.IsNullOrWhiteSpace(uri) ? null : uri;
    }
}
