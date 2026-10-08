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
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteFileAsync(Path.Combine("..", "escape.txt"), "x"));
    }

    [Fact]
    public async Task SiblingPrefixPathIsRejected()
    {
        var parent = Path.Combine(Path.GetTempPath(), "janus-prefix-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(parent, "ws");
        var sibling = workspace + "-evil";
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(sibling, "secret.txt"), "secret");

        var request = new TurnRequest("t1", "turn1", workspace, "task", new CodingLiteMode());
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var tools = new WorkspaceTools(request, approvals, _ => Task.CompletedTask, CancellationToken.None);
        var relative = Path.Combine("..", Path.GetFileName(sibling), "pwned.txt");

        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteFileAsync(relative, "pwned"));
        Assert.False(File.Exists(Path.Combine(sibling, "pwned.txt")));
        Assert.Throws<InvalidOperationException>(() => tools.ReadFile(Path.Combine("..", Path.GetFileName(sibling), "secret.txt")));
    }

    [Fact]
    public void DriveRootKeepsItsChildrenInside()
    {
        Assert.True(WorkspacePath.IsInside(@"C:\", @"C:\readme.txt"));
        Assert.False(WorkspacePath.IsInside(@"C:\", @"D:\readme.txt"));
        Assert.True(WorkspacePath.IsInside(@"\\?\C:\", @"\\?\C:\readme.txt"));
        Assert.False(WorkspacePath.IsInside(@"\\server\share", @"\\server\share-evil\secret.txt"));
        Assert.True(WorkspacePath.IsInside(@"\\server\share", @"\\server\share\secret.txt"));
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
    public void ReadFileRejectsDirectory()
    {
        var (workspace, _, _, _, tools) = Create();
        Directory.CreateDirectory(Path.Combine(workspace, "subdir"));
        Assert.Contains("directory", tools.ReadFile("subdir"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadFileTruncatesLargeContent()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-tools-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var request = new TurnRequest("t1", "turn1", workspace, "task", new CodingLiteMode());
        var tools = new WorkspaceTools(request, new ApprovalGate(), _ => Task.CompletedTask, CancellationToken.None, limits: new WorkspaceToolLimits(1000, 1000, 32));
        File.WriteAllText(Path.Combine(workspace, "big.txt"), new string('x', 80));
        var text = tools.ReadFile("big.txt");
        Assert.StartsWith(new string('x', 32), text);
        Assert.Contains("truncated", text, StringComparison.OrdinalIgnoreCase);
        Assert.True(text.Length < 80);
    }

    [Fact]
    public async Task CommandTimeoutKillsProcessAndFails()
    {
        var (_, request, approvals, events, _) = Create();
        approvals.Grant("t1", ApprovalKind.RunCommand);
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, limits: new WorkspaceToolLimits(400, 32 * 1024, 256 * 1024));
        var started = DateTime.UtcNow;
        var output = await tools.RunCommandAsync(OperatingSystem.IsWindows() ? "ping -n 20 127.0.0.1" : "sleep 20");
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));
        Assert.Contains("timed out", output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(events, e => e is CommandExecutionEvent cmd && cmd.Status == CommandExecutionStatus.Failed);
    }

    [Fact]
    public async Task CommandOutputIsTruncated()
    {
        var (workspace, request, approvals, events, _) = Create();
        approvals.Grant("t1", ApprovalKind.RunCommand);
        File.WriteAllText(Path.Combine(workspace, "big.txt"), new string('x', 200));
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; }, CancellationToken.None, limits: new WorkspaceToolLimits(5000, 40, 256 * 1024));
        var output = await tools.RunCommandAsync(OperatingSystem.IsWindows() ? "type big.txt" : "cat big.txt");
        Assert.Contains("truncated", output, StringComparison.OrdinalIgnoreCase);
        Assert.True(output.Length < 200);
        Assert.Contains(events, e => e is CommandExecutionEvent cmd && cmd.Status == CommandExecutionStatus.Completed && cmd.Output.Contains("truncated", StringComparison.OrdinalIgnoreCase));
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