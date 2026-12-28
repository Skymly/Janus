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

        yield return new TurnStartedEvent(request.SessionId, request.TurnId, request.UserText);
        if (request.Customizations.Access is not null)
        {
            var knowledgeEvents = new List<RuntimeEvent>();
            var tools = new WorkspaceTools(request, approvals, ev => { knowledgeEvents.Add(ev); return Task.CompletedTask; }, cancellationToken);
            if (request.Customizations.RequestedSkill is { } selected) await tools.LoadSkillAsync(selected);
            await tools.LoadPathRulesAsync(relativePath);
            foreach (var ev in knowledgeEvents) yield return ev;
        }
        var (_, compaction) = ModelContext.Build(request, compact: _compact);
        if (compaction is not null)
        {
            yield return compaction;
        }

        if (request.Mode.Name.Equals("coding", StringComparison.OrdinalIgnoreCase) && request.WorkMode is { Id: "ask" })
        {
            ConsumeSteer();
            yield return new AgentMessageEvent(
                request.SessionId,
                request.TurnId,
                request.TurnId + ":agent",
                WithSteer("Ask mode (read-only): inspected workspace without modifying files.", steered));
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
            yield break;
        }

        if (request.Mode.Name.Equals("coding", StringComparison.OrdinalIgnoreCase) && request.WorkMode is { Id: "plan" })
        {
            ConsumeSteer();
            yield return new PlanUpdatedEvent(
                request.SessionId,
                request.TurnId,
                planId,
                "Implementation Plan",
                [
                    new PlanStepState("s1", "Inspect workspace", PlanStepStatus.Pending),
                    new PlanStepState("s2", "Implement requested changes", PlanStepStatus.Pending)
                ]);
            yield return new AgentMessageEvent(
                request.SessionId,
                request.TurnId,
                request.TurnId + ":agent",
                WithSteer("Plan mode (read-only): drafted plan without modifying files.", steered));
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
            yield break;
        }

        yield return new PlanUpdatedEvent(
            request.SessionId,
            request.TurnId,
            planId,
            "Edit README",
            [
                new PlanStepState("s1", "Write README", PlanStepStatus.InProgress),
                new PlanStepState("s2", "Show git diff", PlanStepStatus.Pending)
            ]);

        if (!approvals.IsGranted(request.SessionId, ApprovalKind.WriteFile)
            && request.ApprovalPolicy != ApprovalPolicyKind.Bypass)
        {
            var writeCtx = new ApprovalContext(ApprovalKind.WriteFile, $"Write {relativePath}", request.Workspace, Path: relativePath);
            var (evaluated, evalEvent, promptSummary, judgeDeclined) = await TryEvaluatePolicyAsync(request, writeCtx, writeApprovalId, cancellationToken);
            if (evalEvent is not null)
            {
                yield return evalEvent;
            }

            if (judgeDeclined)
            {
                yield return new FileChangeEvent(
                    request.SessionId, request.TurnId, request.TurnId + ":file", relativePath, addition, FileChangeStatus.Declined);
                yield return new AgentMessageEvent(
                    request.SessionId, request.TurnId, request.TurnId + ":agent", WithSteer("Write was declined.", steered));
                yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                yield break;
            }

            if (!evaluated)
            {
                yield return new ApprovalRequestedEvent(
                    request.SessionId,
                    request.TurnId,
                    writeApprovalId,
                    writeApprovalId,
                    ApprovalKind.WriteFile,
                    promptSummary);

                var writeDecision = await WaitForApproval(
                    approvals, request.SessionId, ApprovalKind.WriteFile, writeApprovalId, cancellationToken);
                ConsumeSteer();
                if (writeDecision is null)
                {
                    yield return new TurnAbortedEvent(request.SessionId, request.TurnId);
                    yield break;
                }

                yield return new ApprovalResolvedEvent(
                    request.SessionId, request.TurnId, writeApprovalId, writeDecision.Value);
                if (writeDecision == ApprovalDecision.Decline)
                {
                    yield return new FileChangeEvent(
                        request.SessionId, request.TurnId, request.TurnId + ":file", relativePath, addition, FileChangeStatus.Declined);
                    yield return new AgentMessageEvent(
                        request.SessionId, request.TurnId, request.TurnId + ":agent", WithSteer("Write was declined.", steered));
                    yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                    yield break;
                }
            }
        }

        using (await WorkspaceCoordinator.Current.AcquireAsync(readme, cancellationToken).ConfigureAwait(false))
        {
            Directory.CreateDirectory(request.Workspace);
            var previous = File.Exists(readme) ? File.ReadAllText(readme) : string.Empty;
            if (previous.Length > 0 && !previous.EndsWith(Environment.NewLine))
                previous += Environment.NewLine;
            File.WriteAllText(readme, previous + addition + Environment.NewLine);
        }
        yield return new FileChangeEvent(
            request.SessionId, request.TurnId, request.TurnId + ":file", relativePath, $"+ {addition}", FileChangeStatus.Applied);
        yield return new PlanUpdatedEvent(
            request.SessionId,
            request.TurnId,
            planId,
            "Edit README",
            [
                new PlanStepState("s1", "Write README", PlanStepStatus.Completed),
                new PlanStepState("s2", "Show git diff", PlanStepStatus.InProgress)
            ]);

        if (!approvals.IsGranted(request.SessionId, ApprovalKind.RunCommand)
            && request.ApprovalPolicy != ApprovalPolicyKind.Bypass)
        {
            var cmdCtx = new ApprovalContext(ApprovalKind.RunCommand, "git diff", request.Workspace, Command: "git diff");
            var (evaluated, evalEvent, promptSummary, judgeDeclined) = await TryEvaluatePolicyAsync(request, cmdCtx, commandApprovalId, cancellationToken);
            if (evalEvent is not null)
            {
                yield return evalEvent;
            }

            if (judgeDeclined)
            {
                yield return new CommandExecutionEvent(
                    request.SessionId, request.TurnId, request.TurnId + ":cmditem", "git diff", CommandExecutionStatus.Declined, string.Empty);
                yield return new AgentMessageEvent(
                    request.SessionId,
                    request.TurnId,
                    request.TurnId + ":agent",
                    WithSteer("Command was declined after writing the file.", steered));
                yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                yield break;
            }

            if (!evaluated)
            {
                yield return new ApprovalRequestedEvent(
                    request.SessionId,
                    request.TurnId,
                    commandApprovalId,
                    commandApprovalId,
                    ApprovalKind.RunCommand,
                    promptSummary);

                var commandDecision = await WaitForApproval(
                    approvals, request.SessionId, ApprovalKind.RunCommand, commandApprovalId, cancellationToken);
                ConsumeSteer();
                if (commandDecision is null)
                {
                    yield return new TurnAbortedEvent(request.SessionId, request.TurnId);
                    yield break;
                }

                yield return new ApprovalResolvedEvent(
                    request.SessionId, request.TurnId, commandApprovalId, commandDecision.Value);
                if (commandDecision == ApprovalDecision.Decline)
                {
                    yield return new CommandExecutionEvent(
                        request.SessionId, request.TurnId, request.TurnId + ":cmditem", "git diff", CommandExecutionStatus.Declined, string.Empty);
                    yield return new AgentMessageEvent(
                        request.SessionId,
                        request.TurnId,
                        request.TurnId + ":agent",
                        WithSteer("Command was declined after writing the file.", steered));
                    yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
                    yield break;
                }
            }
        }

        yield return new CommandExecutionEvent(
            request.SessionId, request.TurnId, request.TurnId + ":cmditem", "git diff", CommandExecutionStatus.Completed, $"+ {addition}");
        yield return new PlanUpdatedEvent(
            request.SessionId,
            request.TurnId,
            planId,
            "Edit README",
            [
                new PlanStepState("s1", "Write README", PlanStepStatus.Completed),
                new PlanStepState("s2", "Show git diff", PlanStepStatus.Completed)
            ]);
        yield return new AgentMessageEvent(
            request.SessionId,
            request.TurnId,
            request.TurnId + ":agent",
            WithSteer("Added janus-0.1 to README.md and showed the diff.", steered));
        yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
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
        string sessionId,
        ApprovalKind kind,
        string approvalId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await approvals.WaitAsync(sessionId, kind, approvalId, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<(bool AutoApproved, RuntimeEvent? Event, string PromptSummary, bool JudgeDeclined)> TryEvaluatePolicyAsync(
        TurnRequest request,
        ApprovalContext ctx,
        string approvalId,
        CancellationToken cancellationToken)
    {
        if (request.ApprovalPolicy == ApprovalPolicyKind.Auto)
        {
            var evaluation = ApprovalRules.EvaluateAuto(ctx);
            if (evaluation.Verdict == ApprovalVerdictKind.Allow)
            {
                var ev = new ApprovalEvaluatedEvent(
                    request.SessionId,
                    request.TurnId,
                    approvalId + ":approval",
                    approvalId,
                    ctx.Kind,
                    $"{ctx.Summary} ({evaluation.Reason})",
                    ApprovalOutcomeStatus.AutoApproved);
                return (true, ev, ctx.Summary, false);
            }

            return (false, null, $"{ctx.Summary}\n[自动审批] {evaluation.Reason}", false);
        }

        if (request.ApprovalPolicy == ApprovalPolicyKind.Assist)
        {
            if (request.ApprovalJudge is null)
            {
                return (false, null, $"{ctx.Summary}\n[辅助审批] No auxiliary approval model configured.", false);
            }

            var evaluation = await request.ApprovalJudge.EvaluateAsync(ctx, cancellationToken).ConfigureAwait(false);
            if (evaluation.Verdict == ApprovalVerdictKind.Allow)
            {
                var ev = new ApprovalEvaluatedEvent(
                    request.SessionId,
                    request.TurnId,
                    approvalId + ":approval",
                    approvalId,
                    ctx.Kind,
                    $"{ctx.Summary} ({evaluation.Reason})",
                    ApprovalOutcomeStatus.AssistApproved);
                return (true, ev, ctx.Summary, false);
            }

            if (evaluation.Verdict == ApprovalVerdictKind.Deny)
            {
                var ev = new ApprovalEvaluatedEvent(
                    request.SessionId,
                    request.TurnId,
                    approvalId + ":approval",
                    approvalId,
                    ctx.Kind,
                    $"{ctx.Summary} ({evaluation.Reason})",
                    ApprovalOutcomeStatus.Declined);
                return (false, ev, ctx.Summary, true);
            }

            return (false, null, $"{ctx.Summary}\n[辅助审批] {evaluation.Reason}", false);
        }

        return (false, null, ctx.Summary, false);
    }
}
