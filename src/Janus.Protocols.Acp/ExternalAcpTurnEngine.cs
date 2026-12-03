using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

public sealed class ExternalAcpTurnEngine : ITurnEngine
{
    private readonly Func<CancellationToken, Task<AcpClient>> _connect;
    private readonly CompactSettings _compact;
    private readonly IChatClient? _summarize;

    public ExternalAcpTurnEngine(
        Func<CancellationToken, Task<AcpClient>> connect,
        CompactSettings? compact = null,
        IChatClient? summarize = null)
    {
        _connect = connect;
        _compact = compact ?? CompactSettings.FromEnvironment();
        _summarize = summarize;
    }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
        string prompt;
        if (request.ForceCompact)
        {
            var (messages, compaction) = ModelContext.Build(request, compact: _compact);
            if (compaction is null && ModelContext.ShouldAttemptModelSummary(request, _compact))
            {
                try
                {
                    using var modelClient = _summarize is null
                        ? request.CreateCompactionClient?.Invoke() ?? (request.Model is { } model
                            ? ChatClientFactory.CreateChatClient(model, request.ThreadId) : null)
                        : null;
                    if ((_summarize ?? modelClient) is { } summarizer)
                    {
                        var summarized = await summarizer.GetResponseAsync(
                            ModelContext.SummarizeRequest(request),
                            new ChatOptions { Tools = [] },
                            cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(summarized.Text))
                        {
                            (messages, compaction) = ModelContext.Build(request, summarized.Text, _compact);
                        }
                    }
                }
                catch (Exception)
                {
                    // Keep full prefix; do not compact.
                }
            }

            if (compaction is not null)
            {
                yield return compaction;
            }

            prompt = Join(messages);
        }
        else
        {
            prompt = BuildPrompt(request, _compact);
        }

        await using var client = await _connect(cancellationToken).ConfigureAwait(false);
        await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var sessionId = await client.SessionNewAsync(request.Workspace, cancellationToken).ConfigureAwait(false);

        var promptTask = client.PromptAsync(sessionId, prompt, cancellationToken);
        using var cancel = cancellationToken.Register(() =>
        {
            _ = client.CancelAsync(sessionId, CancellationToken.None);
        });

        while (!promptTask.IsCompleted)
        {
            JsonObject? notice = null;
            if (!client.TryTakeNotification(out notice))
            {
                using var waitCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                try
                {
                    var ready = client.WaitForNotificationAsync(waitCancel.Token);
                    var finished = await Task.WhenAny(promptTask, ready).ConfigureAwait(false);
                    if (ReferenceEquals(finished, promptTask))
                    {
                        waitCancel.Cancel();
                        try
                        {
                            await ready.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }

                        break;
                    }

                    if (!await ready.ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                client.TryTakeNotification(out notice);
            }

            if (notice is null)
            {
                continue;
            }

            var method = notice["method"]?.GetValue<string>();
            if (method == AcpMethods.SessionRequestPermission)
            {
                var approvalId = request.TurnId + ":ext:" + Guid.NewGuid().ToString("N");
                yield return new ApprovalRequestedEvent(
                    request.ThreadId,
                    request.TurnId,
                    approvalId,
                    approvalId,
                    ApprovalKind.RunCommand,
                    notice["params"]?["toolCall"]?["title"]?.GetValue<string>() ?? "external");
                ApprovalDecision? decision = null;
                try
                {
                    decision = await approvals.WaitAsync(
                        request.ThreadId, ApprovalKind.RunCommand, approvalId, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }

                if (decision is null)
                {
                    yield return new TurnAbortedEvent(request.ThreadId, request.TurnId);
                    yield break;
                }

                yield return new ApprovalResolvedEvent(request.ThreadId, request.TurnId, approvalId, decision.Value);
                var option = decision.Value == ApprovalDecision.Decline ? "reject_once" : "allow_once";
                await client.RespondAsync(
                    notice["id"],
                    new { outcome = new { outcome = "selected", optionId = option } },
                    cancellationToken).ConfigureAwait(false);
            }
            else if (method == AcpMethods.SessionUpdate)
            {
                var text = ReadUpdateText(notice);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return new AgentMessageEvent(
                        request.ThreadId,
                        request.TurnId,
                        request.TurnId + ":ext-msg",
                        text);
                }
            }
        }

        JsonObject? result = null;
        try
        {
            result = await promptTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        if (result is null)
        {
            yield return new TurnAbortedEvent(request.ThreadId, request.TurnId);
            yield break;
        }

        while (client.TryTakeNotification(out var late) && late is not null)
        {
            if (late["method"]?.GetValue<string>() != AcpMethods.SessionUpdate)
            {
                continue;
            }

            var text = ReadUpdateText(late);
            if (!string.IsNullOrWhiteSpace(text))
            {
                yield return new AgentMessageEvent(
                    request.ThreadId, request.TurnId, request.TurnId + ":ext-msg", text);
            }
        }

        if (result["stopReason"]?.GetValue<string>() == "cancelled")
        {
            yield return new TurnAbortedEvent(request.ThreadId, request.TurnId);
            yield break;
        }

        yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
    }

    public static string BuildPrompt(TurnRequest request, CompactSettings? compact = null)
    {
        if (request.ForceCompact)
        {
            var (messages, _) = ModelContext.Build(request, compact: compact);
            return Join(messages);
        }

        var parts = new List<string>();
        string? summary = null;
        foreach (var item in request.Prior)
        {
            if (item is CompactionHistory compacted)
            {
                summary = compacted.Summary;
                parts.Clear();
                continue;
            }

            var text = item switch
            {
                UserMessageHistory user => user.Text,
                AgentMessageHistory agent => agent.Text,
                _ => null
            };
            if (!string.IsNullOrEmpty(text))
            {
                parts.Add(text);
            }
        }

        if (summary is not null)
        {
            parts.Insert(0, summary);
        }

        parts.Add(request.UserText);
        return string.Join("\n", parts);
    }

    private static string Join(IReadOnlyList<ChatMessage> messages)
    {
        var parts = messages.Select(message => message.Text ?? "").Where(text => text.Length > 0).ToList();
        return string.Join("\n", parts);
    }

    private static string? ReadUpdateText(JsonObject notice) =>
        notice["params"]?["update"]?["content"]?["text"]?.GetValue<string>()
        ?? notice["params"]?["update"]?["content"]?[0]?["content"]?["text"]?.GetValue<string>()
        ?? notice["params"]?["update"]?["title"]?.GetValue<string>();
}
