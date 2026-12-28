namespace Janus.Runtime;

public sealed class ScriptedExternalTurnEngine : ITurnEngine
{
    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
        var approvalId = request.TurnId + ":ext";
        if (!approvals.IsGranted(request.SessionId, ApprovalKind.RunCommand))
        {
            yield return new ApprovalRequestedEvent(
                request.SessionId, request.TurnId, approvalId, approvalId, ApprovalKind.RunCommand, "external write");
            var decision = await approvals.WaitAsync(
                request.SessionId, ApprovalKind.RunCommand, approvalId, cancellationToken);
            yield return new ApprovalResolvedEvent(request.SessionId, request.TurnId, approvalId, decision);
            if (decision == ApprovalDecision.Decline)
            {
                yield return new AgentMessageEvent(
                    request.SessionId, request.TurnId, request.TurnId + ":ext-msg", "External write declined.");
                yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                yield break;
            }
        }

        yield return new AgentMessageEvent(
            request.SessionId, request.TurnId, request.TurnId + ":ext-msg", "janus-0.6");
        yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
    }
}
