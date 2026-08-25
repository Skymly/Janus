using System.Text.Json.Nodes;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

public sealed class ExternalAcpTurnEngine : ITurnEngine
{
    private readonly Func<CancellationToken, Task<AcpClient>> _connect;

    public ExternalAcpTurnEngine(Func<CancellationToken, Task<AcpClient>> connect)
    {
        _connect = connect;
    }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
        await using var client = await _connect(cancellationToken).ConfigureAwait(false);
        await client.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var sessionId = await client.SessionNewAsync(request.Workspace, cancellationToken).ConfigureAwait(false);

        var promptTask = client.PromptAsync(sessionId, request.UserText, cancellationToken);
        while (!promptTask.IsCompleted)
        {
            JsonObject? notice;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromMilliseconds(200));
                notice = await client.TryReadNotificationAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                continue;
            }

            if (notice is null)
            {
                continue;
            }

            var method = notice["method"]?.GetValue<string>();
            if (method == "session/request_permission")
            {
                var approvalId = request.TurnId + ":ext";
                yield return new ApprovalRequestedEvent(
                    request.ThreadId,
                    request.TurnId,
                    approvalId,
                    approvalId,
                    ApprovalKind.RunCommand,
                    notice["params"]?["toolCall"]?["title"]?.GetValue<string>() ?? "external");
                var decision = await approvals.WaitAsync(
                    request.ThreadId, ApprovalKind.RunCommand, approvalId, cancellationToken).ConfigureAwait(false);
                yield return new ApprovalResolvedEvent(request.ThreadId, request.TurnId, approvalId, decision);
                var option = decision == ApprovalDecision.Decline ? "reject_once" : "allow_once";
                await client.RespondAsync(
                    notice["id"],
                    new { outcome = new { outcome = "selected", optionId = option } },
                    cancellationToken).ConfigureAwait(false);
            }
            else if (method == "session/update")
            {
                var title = notice["params"]?["update"]?["title"]?.GetValue<string>();
                var text = notice["params"]?["update"]?["content"]?["text"]?.GetValue<string>()
                    ?? notice["params"]?["update"]?["content"]?[0]?["content"]?["text"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(text))
                {
                    yield return new AgentMessageEvent(
                        request.ThreadId,
                        request.TurnId,
                        request.TurnId + ":ext-msg",
                        title ?? text ?? "");
                }
            }
        }

        var result = await promptTask.ConfigureAwait(false);
        var stop = result["stopReason"]?.GetValue<string>();
        if (stop == "cancelled")
        {
            yield return new TurnAbortedEvent(request.ThreadId, request.TurnId);
            yield break;
        }

        yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
    }
}
