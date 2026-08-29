using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class WorkspaceToolsTests
{
    [Fact]
    public async Task WriteRequestsApprovalThenApplies()
    {
        var (workspace, request, approvals, events, tools) = Create();
        var write = tools.WriteFileAsync("README.md", "janus-0.10");
        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any());
        var approval = events.OfType<ApprovalRequestedEvent>().Single();
        Assert.Equal(ApprovalKind.WriteFile, approval.Kind);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        Assert.Equal("Wrote README.md", await write);
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
        Assert.Equal("janus-0.10", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }

    [Fact]
    public async Task DeclinedWriteDoesNotTouchDisk()
    {
        var (workspace, _, approvals, events, tools) = Create();
        var write = tools.WriteFileAsync("README.md", "nope");
        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any());
        Assert.True(approvals.TryResolve(events.OfType<ApprovalRequestedEvent>().Single().ApprovalId, false));
        Assert.Equal("User declined the write.", await write);
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Declined);
        Assert.False(File.Exists(Path.Combine(workspace, "README.md")));
    }

    [Fact]
    public async Task PathEscapeIsRejected()
    {
        var (_, _, approvals, _, tools) = Create();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteFileAsync("..\\escape.txt", "x"));
    }

    [Fact]
    public async Task McpEchoProducesToolCallAfterApproval()
    {
        var (_, request, approvals, events, _) = Create();
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, [new EchoMcpClient()]);
        var call = tools.CallMcpAsync("env", "echo", "janus-0.5");
        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any());
        Assert.Equal(ApprovalKind.McpTool, events.OfType<ApprovalRequestedEvent>().Single().Kind);
        Assert.True(approvals.TryResolve(events.OfType<ApprovalRequestedEvent>().Single().ApprovalId, true));
        Assert.Equal("janus-0.5", await call);
        var tool = Assert.Single(events.OfType<ToolCallEvent>());
        Assert.Equal("env", tool.Server);
        Assert.Equal("echo", tool.Name);
        Assert.Equal(CommandExecutionStatus.Completed, tool.Status);
        Assert.Equal("janus-0.5", tool.Output);
    }

    [Fact]
    public async Task DeclinedCommandDoesNotRun()
    {
        var (_, _, approvals, events, tools) = Create();
        var run = tools.RunCommandAsync("echo should-not-run");
        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any());
        Assert.True(approvals.TryResolve(events.OfType<ApprovalRequestedEvent>().Single().ApprovalId, false));
        Assert.Equal("User declined the command.", await run);
        Assert.Contains(events, e => e is CommandExecutionEvent cmd && cmd.Status == CommandExecutionStatus.Declined);
    }

    private static (string Workspace, TurnRequest Request, ApprovalGate Approvals, List<RuntimeEvent> Events, WorkspaceTools Tools) Create()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var request = new TurnRequest("t1", "turn1", workspace, "task", new CodingLiteMode());
        var approvals = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None);
        return (workspace, request, approvals, events, tools);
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

            await Task.Delay(10);
        }
    }
}