using System.Text.Json.Nodes;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

internal static class PromptContent
{
    public static JsonObject Capabilities(bool images)
    {
        var capabilities = new JsonObject { ["embeddedContext"] = true };
        if (images) capabilities["image"] = true;
        return capabilities;
    }

    // ACP v1: text and resource_link are baseline. Resource contents are
    // provided by the client; never dereference a URI or invent text for data.
    public static (string Text, ImagePrompt? Images) Parse(JsonNode? prompt, bool images)
    {
        if (prompt is not JsonArray blocks) throw new InvalidDataException("Expected an array of prompt blocks.");
        var parts = new List<ImagePrompt.Part>();
        int bytes = 0;
        foreach (var block in blocks)
        {
            if (block is not JsonObject content) throw new InvalidDataException("Invalid prompt block.");
            var type = StringField(content, "type");
            if (type == "image")
            {
                if (!images) throw new InvalidDataException("Image input is not enabled on this Host or model.");
                if (blocks.Count > ImagePrompt.PartLimit) throw new InvalidDataException("Invalid image prompt block count.");
                if (!string.Equals(StringField(content, "mimeType"), "image/png", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Only image/png input is supported.");
                var data = StringField(content, "data");
                if (string.IsNullOrEmpty(data) || data.Length > ((ImagePrompt.ByteLimit - bytes + 2) / 3) * 4)
                    throw new InvalidDataException("Missing or oversized image data (2 MiB total).");
                byte[] png;
                try { png = Convert.FromBase64String(data); }
                catch (FormatException) { throw new InvalidDataException("Invalid Base64 image data."); }
                bytes += png.Length;
                if (png.Length == 0 || bytes > ImagePrompt.ByteLimit)
                    throw new InvalidDataException("Missing or oversized image data (2 MiB total).");
                parts.Add(new(Png: png));
                continue;
            }

            var text = type switch
            {
                "text" => StringField(content, "text"),
                "resource_link" => ResourceLinkText(content),
                "resource" when content["resource"] is JsonObject resource && !resource.ContainsKey("blob") =>
                    StringField(resource, "text"),
                "resource" => throw new InvalidDataException("Only embedded text resources are supported; binary blobs are not."),
                "audio" => throw new InvalidDataException("Audio input is not supported."),
                _ => throw new InvalidDataException("Unsupported prompt block.")
            };
            if (text == null) throw new InvalidDataException("Missing prompt text or resource link.");
            if (text.Length != 0) parts.Add(new(Text: text));
        }

        if (bytes > 0)
        {
            var input = new ImagePrompt(parts.ToArray());
            return (input.Description, input);
        }
        return (string.Join("\n", parts.Select(p => p.Text)), null);
    }

    private static string? StringField(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? ResourceLinkText(JsonObject content)
    {
        var name = StringField(content, "name");
        var uri = StringField(content, "uri");
        if (uri?.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidDataException("Inline data URIs are not supported as resource links. Use an image block for PNG data.");
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(uri))
        {
            return name + " (" + uri + ")";
        }

        return string.IsNullOrWhiteSpace(uri) ? null : uri;
    }
}
