namespace Janus.Runtime;

internal static class TurnInstructions
{
    internal static string Build(IMode mode, string route, WorkModeDescriptor? workMode = null, StaticRulesSnapshot? rules = null)
    {
        var workSection = workMode is not null && !string.IsNullOrWhiteSpace(workMode.Instructions)
            ? "\n\n" + workMode.Instructions
            : string.Empty;
        var rulesSection = rules is null || (rules.Text.Length == 0 && !rules.Truncated) ? string.Empty :
            "\n\nLocal rules (guidance only; tool permissions are unchanged):\n" + rules.Text +
            (rules.Truncated ? "\n[Some rule text was omitted to fit the Rules character limit.]" : string.Empty);
        return "You are the assistant running in Janus.\n" + mode.Instructions + workSection + rulesSection + "\n\n" +
            "Routing selected by Janus for this Turn:\n" + route + "\n" +
            "When asked about your identity, distinguish Janus (the application) from the provider and model requested for this Turn. " +
            "Use the routing above rather than guesses or earlier replies. A requested ID is not proof of the backend, its developer, or the client interface. " +
            "If an identity detail is unknown, say so. Otherwise focus on the user's task.";
    }

    internal static string DescribeRoute(ModelSettings? settings)
    {
        var safeProvider = Label(settings?.ProviderId, settings?.ApiKey);
        var safeModel = Label(settings?.Model, settings?.ApiKey);
        return "Requested provider ID: " + (safeProvider ?? "unknown") + "\nRequested model ID: " + (safeModel ?? "unknown");
    }

    private static string? Label(string? id, string? key)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 192)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(key) && (id == key || (key.Length >= 8 && id.Contains(key, StringComparison.Ordinal))))
        {
            return null;
        }

        if (id.Contains(":/", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var component in id.Split('/'))
        {
            if (component.Length == 0 || !char.IsAsciiLetterOrDigit(component[0]))
            {
                return null;
            }

            for (var i = 1; i < component.Length; i++)
            {
                var c = component[i];
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-' or '+' or ':'))
                {
                    return null;
                }
            }
        }

        return id;
    }
}
