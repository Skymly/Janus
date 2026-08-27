using System.Runtime.CompilerServices;

namespace Janus.Runtime;

public sealed class FailingTurnEngine : ITurnEngine
{
    public const string Message = "boom janus-0.12";

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
        yield return new TurnFailedEvent(request.ThreadId, request.TurnId, Message);
        await Task.CompletedTask;
    }
}
