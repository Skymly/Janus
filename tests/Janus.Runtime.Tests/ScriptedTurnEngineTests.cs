using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class ScriptedTurnEngineTests
{
    [Fact]
    public async Task WriteThenCommandRequiresApprovals()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var engine = new ScriptedTurnEngine();
        var approvals = new ApprovalGate();
        var request = new TurnRequest("t1", "turn1", workspace, "edit readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var mailbox = new SteerMailbox();
        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, mailbox, CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.WriteFile));
        Assert.True(approvals.TryResolve("turn1:write", true));

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.RunCommand));
        Assert.True(approvals.TryResolve("turn1:cmd", true));

        await run;
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
        Assert.Contains(events, e => e is CommandExecutionEvent cmd && cmd.Status == CommandExecutionStatus.Completed);
        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }


    [Fact]
    public async Task ConsumesSteerBetweenApprovals()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-runtime-steer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var engine = new ScriptedTurnEngine();
        var approvals = new ApprovalGate();
        var mailbox = new SteerMailbox();
        var request = new TurnRequest("t1", "turn1", workspace, "edit readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, mailbox, CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.WriteFile));
        mailbox.Post("please mention STEER-TOKEN");
        Assert.True(approvals.TryResolve("turn1:write", true));

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.RunCommand));
        Assert.True(approvals.TryResolve("turn1:cmd", true));

        await run;
        Assert.Contains(events, e => e is AgentMessageEvent message && message.Text.Contains("STEER-TOKEN"));
    }

    [Fact]
    public async Task GrantedWriteSkipsWriteApproval()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-runtime-grant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var engine = new ScriptedTurnEngine();
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var request = new TurnRequest("t1", "turn1", workspace, "edit readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.RunCommand));
        Assert.DoesNotContain(events, ev => ev is ApprovalRequestedEvent requested && requested.Kind == ApprovalKind.WriteFile);
        Assert.True(approvals.TryResolve("turn1:cmd", true));

        await run;
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }
    [Fact]
    public async Task EmitsPlanBeforeAndAfterFileChange()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-runtime-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var engine = new ScriptedTurnEngine();
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        approvals.Grant("t1", ApprovalKind.RunCommand);
        var request = new TurnRequest("t1", "turn1", workspace, "edit readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var plans = events.OfType<PlanUpdatedEvent>().ToList();
        Assert.Equal(3, plans.Count);
        Assert.Equal("Edit README", plans[0].Title);
        Assert.Equal(PlanStepStatus.InProgress, plans[0].Steps[0].Status);
        Assert.Equal(PlanStepStatus.Pending, plans[0].Steps[1].Status);
        Assert.Equal(PlanStepStatus.Completed, plans[1].Steps[0].Status);
        Assert.Equal(PlanStepStatus.InProgress, plans[1].Steps[1].Status);
        Assert.Equal(PlanStepStatus.Completed, plans[2].Steps[0].Status);
        Assert.Equal(PlanStepStatus.Completed, plans[2].Steps[1].Status);

        var firstPlan = events.FindIndex(e => e is PlanUpdatedEvent);
        var file = events.FindIndex(e => e is FileChangeEvent);
        var secondPlan = events.FindIndex(file + 1, e => e is PlanUpdatedEvent);
        Assert.True(firstPlan >= 0 && firstPlan < file && file < secondPlan);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(5))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(20);
        }
    }
}