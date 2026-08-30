namespace Janus.Runtime;

public sealed class ScriptedTurnEngine : ITurnEngine
{
    private readonly CompactSettings _compact;

    public ScriptedTurnEngine(CompactSettings? compact = null)
    {
        _compact = compact ?? CompactSettings.FromEnvironment();
    }

    public async IAsyncEnumerable<RuntimeEvent> RunAsync(
        TurnRequest request,
        ApprovalGate approvals,
        SteerMailbox mailbox,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var steered = new List<string>();
        void ConsumeSteer()
        {
            steered.AddRange(mailbox.Drain());
        }

        var readme = Path.Combine(request.Workspace, "README.md");
        var writeApprovalId = request.TurnId + ":write";
        var commandApprovalId = request.TurnId + ":cmd";
        const string relativePath = "README.md";
        const string addition = "janus-0.1";
        var planId = request.TurnId + ":plan";

        yield return new TurnStartedEvent(request.ThreadId, request.TurnId, request.UserText);
        var (_, compaction) = ModelContext.Build(request, compact: _compact);
        if (compaction is not null)
        {
            yield return compaction;
        }

        yield return new PlanUpdatedEvent(
            request.ThreadId,
            request.TurnId,
            planId,
            "Edit README",
            [
                new PlanStepState("s1", "Write README", PlanStepStatus.InProgress),
                new PlanStepState("s2", "Show git diff", PlanStepStatus.Pending)
            ]);

        if (!approvals.IsGranted(request.ThreadId, ApprovalKind.WriteFile))
        {
            yield return new ApprovalRequestedEvent(
                request.ThreadId,
                request.TurnId,
                writeApprovalId,
                writeApprovalId,
                ApprovalKind.WriteFile,
                $"Write {relativePath}");

            var writeDecision = await WaitForApproval(
                approvals, request.ThreadId, ApprovalKind.WriteFile, writeApprovalId, cancellationToken);
            ConsumeSteer();
            if (writeDecision is null)
            {
                yield return new TurnAbortedEvent(request.ThreadId, request.TurnId);
                yield break;
            }

            yield return new ApprovalResolvedEvent(
                request.ThreadId, request.TurnId, writeApprovalId, writeDecision.Value);
            if (writeDecision == ApprovalDecision.Decline)
            {
                yield return new FileChangeEvent(
                    request.ThreadId, request.TurnId, request.TurnId + ":file", relativePath, addition, FileChangeStatus.Declined);
                yield return new AgentMessageEvent(
                    request.ThreadId, request.TurnId, request.TurnId + ":agent", WithSteer("Write was declined.", steered));
                yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
                yield break;
            }
        }

        Directory.CreateDirectory(request.Workspace);
        var previous = File.Exists(readme) ? File.ReadAllText(readme) : string.Empty;
        if (previous.Length > 0 && !previous.EndsWith(Environment.NewLine))
        {
            previous += Environment.NewLine;
        }

        File.WriteAllText(readme, previous + addition + Environment.NewLine);
        yield return new FileChangeEvent(
            request.ThreadId, request.TurnId, request.TurnId + ":file", relativePath, $"+ {addition}", FileChangeStatus.Applied);
        yield return new PlanUpdatedEvent(
            request.ThreadId,
            request.TurnId,
            planId,
            "Edit README",
            [
                new PlanStepState("s1", "Write README", PlanStepStatus.Completed),
                new PlanStepState("s2", "Show git diff", PlanStepStatus.InProgress)
            ]);

        if (!approvals.IsGranted(request.ThreadId, ApprovalKind.RunCommand))
        {
            yield return new ApprovalRequestedEvent(
                request.ThreadId,
                request.TurnId,
                commandApprovalId,
                commandApprovalId,
                ApprovalKind.RunCommand,
                "git diff");

            var commandDecision = await WaitForApproval(
                approvals, request.ThreadId, ApprovalKind.RunCommand, commandApprovalId, cancellationToken);
            ConsumeSteer();
            if (commandDecision is null)
            {
                yield return new TurnAbortedEvent(request.ThreadId, request.TurnId);
                yield break;
            }

            yield return new ApprovalResolvedEvent(
                request.ThreadId, request.TurnId, commandApprovalId, commandDecision.Value);
            if (commandDecision == ApprovalDecision.Decline)
            {
                yield return new CommandExecutionEvent(
                    request.ThreadId, request.TurnId, request.TurnId + ":cmditem", "git diff", CommandExecutionStatus.Declined, string.Empty);
                yield return new AgentMessageEvent(
                    request.ThreadId,
                    request.TurnId,
                    request.TurnId + ":agent",
                    WithSteer("Command was declined after writing the file.", steered));
                yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
                yield break;
            }
        }

        yield return new CommandExecutionEvent(
            request.ThreadId, request.TurnId, request.TurnId + ":cmditem", "git diff", CommandExecutionStatus.Completed, $"+ {addition}");
        yield return new PlanUpdatedEvent(
            request.ThreadId,
            request.TurnId,
            planId,
            "Edit README",
            [
                new PlanStepState("s1", "Write README", PlanStepStatus.Completed),
                new PlanStepState("s2", "Show git diff", PlanStepStatus.Completed)
            ]);
        yield return new AgentMessageEvent(
            request.ThreadId,
            request.TurnId,
            request.TurnId + ":agent",
            WithSteer("Added janus-0.1 to README.md and showed the diff.", steered));
        yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
    }

    private static string WithSteer(string text, IReadOnlyList<string> steered)
    {
        if (steered.Count == 0)
        {
            return text;
        }

        return text + " Steered with: " + string.Join(" ", steered);
    }

    private static async Task<ApprovalDecision?> WaitForApproval(
        ApprovalGate approvals,
        string threadId,
        ApprovalKind kind,
        string approvalId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await approvals.WaitAsync(threadId, kind, approvalId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
