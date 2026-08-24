using System.ClientModel;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Janus.Runtime;

public sealed record ModelSettings(string ApiKey, string Model, string? BaseUrl);

public static class ChatClientFactory
{
    public static ModelSettings? FromEnvironment()
    {
        var key = Environment.GetEnvironmentVariable("JANUS_API_KEY")
            ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var model = Environment.GetEnvironmentVariable("JANUS_MODEL") ?? "gpt-4.1-mini";
        var baseUrl = Environment.GetEnvironmentVariable("JANUS_BASE_URL");
        return new ModelSettings(key, model, baseUrl);
    }

    public static ITurnEngine CreateEngine(bool forceFake = false)
    {
        if (!forceFake)
        {
            var settings = FromEnvironment();
            if (settings is not null)
            {
                var options = new OpenAIClientOptions();
                if (!string.IsNullOrWhiteSpace(settings.BaseUrl))
                {
                    options.Endpoint = new Uri(settings.BaseUrl);
                }

                var client = new OpenAIClient(new ApiKeyCredential(settings.ApiKey), options)
                    .GetChatClient(settings.Model)
                    .AsIChatClient();
                return new CodingLiteTurnEngine(client, new CodingLiteMode());
            }
        }

        return new ScriptedTurnEngine();
    }
}
