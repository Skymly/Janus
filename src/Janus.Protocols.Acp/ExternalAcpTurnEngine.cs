using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.AI;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

public sealed class ExternalAcpTurnEngine : ITurnEngine
{
    private readonly Func<string, CancellationToken, Task<AcpClient>> _connect;
    private readonly CompactSettings _compact;
    private readonly IChatClient? _summarize;

    public ExternalAcpTurnEngine(
        Func<CancellationToken, Task<AcpClient>> connect,
        CompactSettings? compact = null,
        IChatClient? summarize = null) : this((_, token) => connect(token), compact, summarize)
    {
    }

    internal ExternalAcpTurnEngine(Func<string, CancellationToken, Task<AcpClient>> connect, CompactSettings? compact = null,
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
        yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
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
                            ? ChatClientFactory.CreateChatClient(model, request.SessionId) : null)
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

        // The agent can wait on a forwarded tool while Janus publishes and resolves its approval.
        var events = Channel.CreateUnbounded<RuntimeEvent>(new UnboundedChannelOptions { SingleReader = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = RunAcpAsync(request, approvals, prompt, events.Writer, stop.Token);
        try
        {
            await foreach (var ev in events.Reader.ReadAllAsync().ConfigureAwait(false)) yield return ev;
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await running.ConfigureAwait(false);
        }
    }

    private async Task RunAcpAsync(TurnRequest request, ApprovalGate approvals, string prompt, ChannelWriter<RuntimeEvent> events,
        CancellationToken cancellationToken)
    {
        try
        {
            var completed = await PromptAsync(request, approvals, prompt, events, cancellationToken).ConfigureAwait(false);
            events.TryWrite(completed ? new TurnCompletedEvent(request.SessionId, request.TurnId)
                : new TurnAbortedEvent(request.SessionId, request.TurnId));
            events.TryComplete();
        }
        catch (Exception ex) { events.TryComplete(ex); }
    }

    private async Task<bool> PromptAsync(TurnRequest request, ApprovalGate approvals, string prompt, ChannelWriter<RuntimeEvent> events,
        CancellationToken cancellationToken)
    {
        await using var client = await _connect(request.Workspace, cancellationToken).ConfigureAwait(false);
        var initialized = await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
        await using var relay = await OutboundMcpRelay.StartAsync(initialized, request, approvals,
            ev => events.WriteAsync(ev).AsTask(), cancellationToken).ConfigureAwait(false);
        var sessionId = await client.SessionNewAsync(request.Workspace, relay?.ServerList() ?? [], cancellationToken).ConfigureAwait(false);

        relay?.BeginPrompt();
        var promptTask = client.PromptAsync(sessionId, prompt, cancellationToken);
        using var cancel = cancellationToken.Register(() =>
        {
            _ = NotifyCancelAsync(client, sessionId);
        });

        var messages = new Dictionary<(bool Thought, string Id), System.Text.StringBuilder>();
        void AppendUpdate(JsonObject notice)
        {
            if (notice["params"] is not JsonObject parameters || parameters["update"] is not JsonObject update ||
                update["sessionUpdate"]?.GetValue<string>() is not ("agent_message_chunk" or "agent_thought_chunk") ||
                update["content"] is not JsonObject content || content["text"] is not JsonValue value ||
                !value.TryGetValue<string>(out var chunk) || chunk.Length == 0) return;
            if (parameters["sessionId"] is JsonValue sid && sid.GetValue<string>() != sessionId) return;
            var thought = update["sessionUpdate"]!.GetValue<string>() == "agent_thought_chunk";
            var message = update["messageId"]?.GetValue<string>() ?? "";
            var key = (thought, message);
            if (!messages.TryGetValue(key, out var buffer)) messages[key] = buffer = new();
            var text = buffer.Append(chunk).ToString();
            text = relay?.Redact(text) ?? text;
            var id = request.TurnId + (thought ? ":ext-thought" : ":ext-msg") + (message.Length == 0 ? "" : ":" + message);
            events.TryWrite(thought ? new ReasoningEvent(request.SessionId, request.TurnId, id, text)
                : new AgentMessageEvent(request.SessionId, request.TurnId, id, text));
        }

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
                var title = notice["params"]?["toolCall"]?["title"]?.GetValue<string>() ?? "external";
                var singleUse = request.ApprovalPolicy != ApprovalPolicyKind.Bypass &&
                    ApprovalRules.IsCatastrophic(new(ApprovalKind.RunCommand, title, request.Workspace, Command: title), out _);
                ApprovalDecision? decision;
                if (!singleUse && approvals.Source(request.SessionId, ApprovalKind.RunCommand) is { } source)
                {
                    events.TryWrite(new ApprovalEvaluatedEvent(request.SessionId, request.TurnId, approvalId, approvalId,
                        ApprovalKind.RunCommand, "External ACP", source));
                    decision = ApprovalDecision.Accept;
                }
                else
                {
                    var pending = approvals.WaitAsync(request.SessionId, ApprovalKind.RunCommand, approvalId,
                        cancellationToken, singleUse, requirePrompt: true);
                    events.TryWrite(new ApprovalRequestedEvent(request.SessionId, request.TurnId, approvalId, approvalId,
                        ApprovalKind.RunCommand, (singleUse ? "[仅本次] " : "") + (relay?.Redact(title) ?? title), singleUse));
                    try { decision = await pending.ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        await CancelPermissionAsync(client, notice).ConfigureAwait(false);
                        return false;
                    }
                    events.TryWrite(new ApprovalResolvedEvent(request.SessionId, request.TurnId, approvalId, decision.Value));
                }
                var resultOption = PermissionResponse(notice["params"]?["options"] as JsonArray, decision.Value);
                using var reply = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if (cancellationToken.IsCancellationRequested) resultOption = Cancelled();
                await client.RespondAsync(notice["id"], resultOption, reply.Token).ConfigureAwait(false);
            }
            else if (method == AcpMethods.SessionUpdate)
            {
                AppendUpdate(notice);
            }
        }

        return await FinishPromptAsync(client, promptTask, AppendUpdate, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CancelPermissionAsync(AcpClient client, JsonObject notice)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await client.RespondAsync(notice["id"], Cancelled(), timeout.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    internal static async Task<bool> FinishPromptAsync(AcpClient client, Task<JsonObject> promptTask,
        Action<JsonObject> appendUpdate, CancellationToken cancellationToken)
    {
        JsonObject? result = null;
        try
        {
            result = await promptTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        while (client.TryTakeNotification(out var late) && late is not null)
        {
            var method = late["method"]?.GetValue<string>();
            if (method == AcpMethods.SessionRequestPermission)
                await CancelPermissionAsync(client, late).ConfigureAwait(false);
            else if (method == AcpMethods.SessionUpdate && result != null)
                appendUpdate(late);
        }
        if (result is null) return false;

        return !cancellationToken.IsCancellationRequested && result["stopReason"]?.GetValue<string>() != "cancelled";
    }

    private static async Task NotifyCancelAsync(AcpClient client, string sessionId)
    {
        try { await client.CancelAsync(sessionId, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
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

    internal static JsonObject PermissionResponse(JsonArray? options, ApprovalDecision decision)
    {
        // Janus remembers grants locally. Do not extend a local grant to a
        // persistent external permission, even if the peer offers one.
        var kind = decision == ApprovalDecision.Decline ? "reject_once" : "allow_once";
        string? selected = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options ?? [])
        {
            if (option is not JsonObject entry || entry["optionId"] is not JsonValue id ||
                !id.TryGetValue<string>(out var value) || string.IsNullOrWhiteSpace(value) || !seen.Add(value))
                return Cancelled();
            if (entry["kind"] is JsonValue k && k.TryGetValue<string>(out var name) && name == kind)
                selected ??= value;
        }
        return selected == null ? Cancelled() : new JsonObject
        {
            ["outcome"] = new JsonObject { ["outcome"] = "selected", ["optionId"] = selected }
        };
    }

    private static JsonObject Cancelled() => new() { ["outcome"] = new JsonObject { ["outcome"] = "cancelled" } };
}
