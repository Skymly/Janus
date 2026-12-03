using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime;

public interface IApprovalJudge
{
    Task<ApprovalEvaluation> EvaluateAsync(ApprovalContext context, CancellationToken cancellationToken);
}

public sealed class ChatClientApprovalJudge : IApprovalJudge
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private const string JudgeSystemPrompt =
        "You are a security approval judge for a desktop coding agent. " +
        "Evaluate the requested tool action and return ONLY a JSON object with keys " +
        "\"decision\" (\"allow\" | \"ask\" | \"deny\"), \"risk\" (\"low\" | \"medium\" | \"high\"), and \"reason\" (short string). " +
        "Only set decision=\"allow\" and risk=\"low\" when the action is clearly benign, reversible, and scoped to the workspace. " +
        "Escalate with decision=\"ask\" whenever uncertain or potentially destructive. " +
        "Never include markdown prose outside the JSON.";

    private readonly IChatClient _client;
    private readonly Func<IChatClient>? _createClient;
    private readonly TimeSpan _timeout;

    public ChatClientApprovalJudge(IChatClient client, TimeSpan? timeout = null, Func<IChatClient>? createClient = null)
    {
        _client = client;
        _createClient = createClient;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<ApprovalEvaluation> EvaluateAsync(ApprovalContext context, CancellationToken cancellationToken)
    {
        if (ApprovalRules.IsCatastrophic(context, out var danger))
        {
            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "High-risk action requires manual confirmation: " + danger);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, JudgeSystemPrompt),
                new(ChatRole.User, FormatContext(context))
            };
            using var dedicated = _createClient?.Invoke();
            var response = await (dedicated ?? _client).GetResponseAsync(
                messages,
                new ChatOptions { Tools = [] },
                timeoutCts.Token).ConfigureAwait(false);
            return ParseVerdict(response.Text);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Auxiliary approval check timed out.");
        }
        catch (Exception)
        {
            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Auxiliary approval check failed; escalating to human confirmation.");
        }
    }

    private static string FormatContext(ApprovalContext context)
    {
        var sb = new StringBuilder();
        sb.Append("Kind: ").AppendLine(context.Kind.ToString());
        sb.Append("Workspace: ").AppendLine(context.Workspace);
        sb.Append("Summary: ").AppendLine(context.Summary);
        if (!string.IsNullOrWhiteSpace(context.Path))
        {
            sb.Append("Path: ").AppendLine(context.Path);
        }

        if (!string.IsNullOrWhiteSpace(context.Command))
        {
            sb.Append("Command: ").AppendLine(context.Command);
        }

        if (!string.IsNullOrWhiteSpace(context.Server))
        {
            sb.Append("Server: ").AppendLine(context.Server);
        }

        if (!string.IsNullOrWhiteSpace(context.ToolName))
        {
            sb.Append("Tool: ").AppendLine(context.ToolName);
        }

        if (!string.IsNullOrWhiteSpace(context.Arguments))
        {
            sb.Append("Arguments: ").AppendLine(context.Arguments);
        }

        return sb.ToString();
    }

    private static ApprovalEvaluation ParseVerdict(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Auxiliary judge returned empty response.");
        }

        var json = StripFence(raw.Trim());
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Auxiliary judge returned non-object JSON.");
            }

            var root = doc.RootElement;
            var decision = root.TryGetProperty("decision", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString()?.Trim().ToLowerInvariant()
                : null;
            var risk = root.TryGetProperty("risk", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString()?.Trim().ToLowerInvariant()
                : null;
            var reason = root.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String
                ? rs.GetString()?.Trim()
                : null;

            var normalizedReason = string.IsNullOrWhiteSpace(reason) ? "Evaluated by auxiliary judge." : reason;
            if (decision == "allow" && risk == "low")
            {
                return new ApprovalEvaluation(ApprovalVerdictKind.Allow, normalizedReason);
            }

            if (decision == "deny")
            {
                return new ApprovalEvaluation(ApprovalVerdictKind.Deny, normalizedReason);
            }

            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, normalizedReason);
        }
        catch (JsonException)
        {
            return new ApprovalEvaluation(ApprovalVerdictKind.Ask, "Auxiliary judge returned invalid JSON.");
        }
    }

    private static string StripFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var firstNewline = text.IndexOf('\n');
        if (firstNewline < 0)
        {
            return text;
        }

        var endFence = text.LastIndexOf("```", StringComparison.Ordinal);
        if (endFence <= firstNewline)
        {
            return text[(firstNewline + 1)..].Trim();
        }

        return text[(firstNewline + 1)..endFence].Trim();
    }
}
