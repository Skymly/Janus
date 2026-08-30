using System.Text.Json.Nodes;

namespace Janus.Protocols.Acp;

public static class PromptText
{
    public static string Flatten(JsonNode? prompt) => PromptContent.Flatten(prompt);
}
