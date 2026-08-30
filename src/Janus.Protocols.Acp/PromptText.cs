using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

public static class PromptText
{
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

            switch (content["type"]?.GetValue<string>())
            {
                case "text":
                    var text = content["text"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(text))
                    {
                        parts.Add(text);
                    }

                    break;
                case "resource":
                    var embedded = content["resource"]?["text"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(embedded))
                    {
                        parts.Add(embedded);
                    }

                    break;
                case "audio":
                    var audioMime = content["mimeType"]?.GetValue<string>();
                    parts.Add(string.IsNullOrWhiteSpace(audioMime) ? "audio" : audioMime);
                    break;
                case "image":
                    var mime = content["mimeType"]?.GetValue<string>();
                    parts.Add(string.IsNullOrWhiteSpace(mime) ? "image" : mime);
                    break;
                case "resource_link":
                    var name = content["name"]?.GetValue<string>();
                    var uri = content["uri"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(uri))
                    {
                        parts.Add(name + " (" + uri + ")");
                    }
                    else if (!string.IsNullOrWhiteSpace(uri))
                    {
                        parts.Add(uri);
                    }

                    break;
            }
        }

        return string.Join("\n", parts);
    }
}
