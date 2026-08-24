namespace Janus.Runtime;

public sealed class ScriptedTurnEngine : ITurnEngine
{
    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var readme = Path.Combine(request.Workspace, "README.md");
        var writeApprovalId = request.TurnId + ":write";
        var commandApprovalId = request.TurnId + ":cmd";
        const string relativePath = "README.md";
        const string addition = "janus-0.1";

        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
        yield return new ApprovalRequestedEvent(
            request.ThreadId,
            request.TurnId,
            writeApprovalId,
            writeApprovalId,
            ApprovalKind.WriteFile,
            $"Write {relativePath}");

        var writeDecision = await WaitForApproval(approvals, writeApprovalId, cancellationToken);
        if (writeDecision is null)
        {
            yield return new TurnFailedEvent(request.ThreadId, request.TurnId, "Turn cancelled.");
            yield break;
        }

        var writeAccepted = writeDecision.Value;
        yield return new ApprovalResolvedEvent(request.ThreadId, request.TurnId, writeApprovalId, writeAccepted);
        if (!writeAccepted)
        {
            yield return new FileChangeEvent(
                request.ThreadId, request.TurnId, request.TurnId + ":file", relativePath, addition, "Declined");
            yield return new AgentMessageEvent(
                request.ThreadId, request.TurnId, request.TurnId + ":agent", "Write was declined.");
            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
            yield break;
        }

        Directory.CreateDirectory(request.Workspace);
        var previous = File.Exists(readme) ? File.ReadAllText(readme) : string.Empty;
        if (previous.Length > 0 && !previous.EndsWith(Environment.NewLine))
        {
            previous += Environment.NewLine;
        }

        File.WriteAllText(readme, previous + addition + Environment.NewLine);
        yield return new FileChangeEvent(
            request.ThreadId, request.TurnId, request.TurnId + ":file", relativePath, $"+ {addition}", "Applied");

        yield return new ApprovalRequestedEvent(
            request.ThreadId,
            request.TurnId,
            commandApprovalId,
            commandApprovalId,
            ApprovalKind.RunCommand,
            "git diff");

        var commandDecision = await WaitForApproval(approvals, commandApprovalId, cancellationToken);
        if (commandDecision is null)
        {
            yield return new TurnFailedEvent(request.ThreadId, request.TurnId, "Turn cancelled.");
            yield break;
        }

        var commandAccepted = commandDecision.Value;
        yield return new ApprovalResolvedEvent(request.ThreadId, request.TurnId, commandApprovalId, commandAccepted);
        if (!commandAccepted)
        {
            yield return new CommandExecutionEvent(
                request.ThreadId, request.TurnId, request.TurnId + ":cmditem", "git diff", "Declined", string.Empty);
            yield return new AgentMessageEvent(
                request.ThreadId,
                request.TurnId,
                request.TurnId + ":agent",
                "Command was declined after writing the file.");
            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
            yield break;
        }

        yield return new CommandExecutionEvent(
            request.ThreadId, request.TurnId, request.TurnId + ":cmditem", "git diff", "Completed", $"+ {addition}");
        yield return new AgentMessageEvent(
            request.ThreadId,
            request.TurnId,
            request.TurnId + ":agent",
            "Added janus-0.1 to README.md and showed the diff.");
        yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
    }

    private static async Task<bool?> WaitForApproval(
        ApprovalGate approvals,
        string approvalId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await approvals.WaitAsync(approvalId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
