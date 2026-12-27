using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class WorkspaceToolsTests
{
    private sealed class OutputClock : TimeProvider
    {
        private long _tick;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Add(ref _tick, 300);
    }

    [Fact]
    public async Task StderrBetweenStdoutReadsDoesNotSplitTheDiagnostic()
    {
        using var workspace = new TempWorkspace();
        var request = new TurnRequest("t", "u", workspace.FullName, "test", new CodingLiteMode(),
            ApprovalPolicy: ApprovalPolicyKind.Bypass) { Clock = new OutputClock() };
        var events = new System.Collections.Concurrent.ConcurrentQueue<CommandExecutionEvent>();
        using var tools = new WorkspaceTools(request, new ApprovalGate(), e =>
        {
            if (e is CommandExecutionEvent command)
            {
                events.Enqueue(command);
                // Acknowledge each read before letting the child write to the other pipe.
                if (command.Status == CommandExecutionStatus.Running)
                {
                    if (command.Output.Contains("left-")) File.WriteAllText(Path.Combine(workspace.FullName, "out.ok"), "");
                    if (command.Output.Contains("warning")) File.WriteAllText(Path.Combine(workspace.FullName, "err.ok"), "");
                }
            }
            return Task.CompletedTask;
        }, CancellationToken.None);
        var result = OperatingSystem.IsWindows()
            ? await tools.RunProcessAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                "[Console]::Out.Write('left-'); while (!(Test-Path out.ok)) { Start-Sleep -Milliseconds 10 }; " +
                "[Console]::Error.WriteLine('warning'); while (!(Test-Path err.ok)) { Start-Sleep -Milliseconds 10 }; " +
                "[Console]::Out.WriteLine('right'); exit 9"], timeoutMs: 15000)
            : await tools.RunProcessAsync("/bin/sh", ["-c",
                "printf left-; until test -f out.ok; do sleep 0.01; done; " +
                "echo warning >&2; until test -f err.ok; do sleep 0.01; done; echo right; exit 9"], timeoutMs: 15000);
        using var report = JsonDocument.Parse(result);
        Assert.Equal(9, report.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal("left-right", report.RootElement.GetProperty("stdout").GetString()!.TrimEnd());
        Assert.Equal("warning", report.RootElement.GetProperty("stderr").GetString()!.TrimEnd());
        var failed = Assert.Single(events, e => e.Status == CommandExecutionStatus.Failed);
        Assert.Contains("warning", failed.Output);
        Assert.Contains("left-right", failed.Output);
    }

    [Fact]
    public async Task RunProcessLaunchesRelativeExecutableFromWorkspaceNotHostDirectory()
    {
        var root = Directory.CreateTempSubdirectory("janus-launch-");
        try
        {
            using var tools = ToolsFor(root.FullName);
            var windows = OperatingSystem.IsWindows();
            var relative = Path.Combine("nested bin", windows ? "fixture.exe" : "fixture");
            root.CreateSubdirectory("nested bin");
            File.Copy(windows ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : "/bin/sh",
                Path.Combine(root.FullName, relative));
            var report = await tools.RunProcessAsync(relative, windows ? ["/d","/c","echo fixture-ok"] : ["-c","echo fixture-ok"]);
            Assert.Contains("fixture-ok", report);
            Assert.Contains("\"exitCode\":0", report);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task WindowsCommandDecodesUtf8AndLegacyPipesIndependently()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("janus-encoding-");
        try
        {
            var legacy = CodePagesEncodingProvider.Instance.GetEncoding(936)!;
            File.WriteAllBytes(Path.Combine(root.FullName,"out.txt"), Encoding.UTF8.GetBytes("正在还原项目"));
            File.WriteAllBytes(Path.Combine(root.FullName,"err.txt"), legacy.GetBytes("编译错误"));
            using var tools = new WorkspaceTools(new("t","u",root.FullName,"task",new CodingLiteMode(),
                ApprovalPolicy: ApprovalPolicyKind.Bypass), new ApprovalGate(), _ => Task.CompletedTask, default)
            {
                StartProcess = start =>
                {
                    // Simulate a desktop host using the Chinese Windows console code page.
                    start.StandardOutputEncoding ??= legacy;
                    start.StandardErrorEncoding ??= legacy;
                    return Process.Start(start);
                }
            };
            using var report = JsonDocument.Parse(await tools.RunCommandToolAsync("type out.txt & type err.txt 1>&2"));
            Assert.Equal("正在还原项目", report.RootElement.GetProperty("stdout").GetString());
            Assert.Equal("编译错误", report.RootElement.GetProperty("stderr").GetString());
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CapturedMcpBindingDoesNotDispatchToSameNamedEarlierClient()
    {
        var first = new NamedMcpClient("same", "first");
        var captured = new NamedMcpClient("same", "captured");
        var request = new TurnRequest("t", "u", "", "task", new CodingLiteMode());
        var approvals = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = new WorkspaceTools(request, approvals, ev => { events.Add(ev); return Task.CompletedTask; },
            CancellationToken.None, [first, captured]);
        var result = tools.CallMcpAsync(new McpBinding(captured, new McpTool("echo", "echo"), "mcp_same_echo"), JsonSerializer.SerializeToElement(new { nested = new { value = 1 } }));
        var approval = Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        Assert.Equal("captured", await result);
        Assert.Equal(0, first.Calls);
        Assert.Equal(1, captured.Calls);
        Assert.Equal("""{"nested":{"value":1}}""", captured.Arguments);
    }

    private sealed class NamedMcpClient(string name, string result) : IMcpClient
    {
        public string ServerName => name;
        public int Calls { get; private set; }
        public string? Arguments { get; private set; }
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<McpTool>>([]);
        public Task<string> CallAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
        {
            Calls++;
            Arguments = arguments.GetRawText();
            return Task.FromResult(result);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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
    public async Task ApprovedCommandRedirectsOutputToQuotedWorkspaceFile()
    {
        var workspace = Directory.CreateTempSubdirectory("janus-command-");
        try
        {
            var tools = ToolsFor(workspace.FullName);
            var output = await tools.RunCommandAsync("echo shell-ok>\"file with spaces.txt\"");

            Assert.Equal("Completed", output);
            Assert.Equal(["shell-ok"], File.ReadAllLines(Path.Combine(workspace.FullName, "file with spaces.txt")));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CommandTimeoutKillsProcessAndFails()
    {
        var (workspace, request, approvals, events, _) = Create();
        approvals.Grant("t1", ApprovalKind.RunCommand);
        var signal = Path.Combine(workspace, "pids");
        var started = DateTime.UtcNow;
        using var tools = new WorkspaceTools(request, approvals, async ev =>
        {
            events.Add(ev);
            if (ev is not CommandExecutionEvent { Status: CommandExecutionStatus.Running }) return;
            // The execution clock starts after publishing Running. Synchronize fixture startup here.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(signal)) await Task.Delay(20,deadline.Token);
            started = DateTime.UtcNow;
        }, CancellationToken.None, limits: new WorkspaceToolLimits(600, 32 * 1024, 256 * 1024));
        var output = OperatingSystem.IsWindows()
            ? await tools.RunProcessAsync("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                "$p=Start-Process ping.exe -ArgumentList '-n 25 127.0.0.1' -WindowStyle Hidden -PassThru; Set-Content -Path pids -Value ($PID,$p.Id); $p.WaitForExit()"])
            : await tools.RunProcessAsync("/bin/sh", ["-c", "sleep 25 & echo $$ > pids; echo $! >> pids; wait"]);
        var pids = File.ReadAllLines(Path.Combine(workspace, "pids")).Select(int.Parse).ToArray();
        Assert.Equal(2, pids.Length);
        foreach (int pid in pids)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                Assert.True(process.WaitForExit(1500), $"Process {pid} survived timeout");
            }
            catch (ArgumentException) { } // Already reaped.
        }
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));
        using var result = JsonDocument.Parse(output);
        Assert.True(result.RootElement.GetProperty("timedOut").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("exitCode").ValueKind);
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

    [Fact]
    public async Task JunctionInsideWorkspaceIsRejected()
    {
        var parent = TempParent();
        var workspace = Path.Combine(parent, "ws");
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        var link = Path.Combine(workspace, "link");
        CreateJunction(link, outside);
        try
        {
            var tools = ToolsFor(workspace);
            Assert.Throws<InvalidOperationException>(() => tools.ReadFile(Path.Combine("link", "secret.txt")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteFileAsync(Path.Combine("link", "pwned.txt"), "pwned"));
            Assert.False(File.Exists(Path.Combine(outside, "pwned.txt")));
        }
        finally
        {
            DeleteLink(link);
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task SymlinkInsideWorkspaceIsRejected()
    {
        var parent = TempParent();
        var workspace = Path.Combine(parent, "ws");
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        var link = Path.Combine(workspace, "link");
        Directory.CreateSymbolicLink(link, outside);
        var fileLink = Path.Combine(workspace, "secret.txt");
        File.CreateSymbolicLink(fileLink, Path.Combine(outside, "secret.txt"));
        try
        {
            var tools = ToolsFor(workspace);
            Assert.Throws<InvalidOperationException>(() => tools.ReadFile(Path.Combine("link", "secret.txt")));
            Assert.Throws<InvalidOperationException>(() => tools.ReadFile("secret.txt"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteFileAsync(Path.Combine("link", "pwned.txt"), "pwned"));
            Assert.False(File.Exists(Path.Combine(outside, "pwned.txt")));
        }
        finally
        {
            DeleteLink(link);
            File.Delete(fileLink);
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task CommandCwdIsCanonicalWorkspace()
    {
        var parent = TempParent();
        var workspace = Path.Combine(parent, "ws");
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(outside);
        var link = Path.Combine(workspace, "link");
        CreateJunction(link, outside);
        try
        {
            var tools = ToolsFor(workspace);
            var output = await tools.RunCommandAsync("cd");
            Assert.Equal(WorkspacePath.CanonicalDirectory(workspace), output.Trim(), StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual(WorkspacePath.CanonicalDirectory(outside), output.Trim(), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteLink(link);
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task JunctionWorkspaceUsesItsTargetAsTheBoundary()
    {
        var parent = TempParent();
        var outside = Path.Combine(parent, "outside");
        var sibling = Path.Combine(parent, "sibling");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(outside, "inside.txt"), "inside");
        File.WriteAllText(Path.Combine(sibling, "nope.txt"), "nope");
        var link = Path.Combine(parent, "link");
        CreateJunction(link, outside);
        try
        {
            var tools = ToolsFor(link);
            Assert.Equal(WorkspacePath.CanonicalDirectory(outside), WorkspacePath.CanonicalDirectory(link), StringComparer.OrdinalIgnoreCase);
            Assert.Contains("inside", tools.ReadFile("inside.txt"));
            Assert.Throws<InvalidOperationException>(() => tools.ReadFile(Path.Combine("..", "sibling", "nope.txt")));
            var output = await tools.RunCommandAsync("cd");
            Assert.Equal(WorkspacePath.CanonicalDirectory(outside), output.Trim(), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteLink(link);
            Directory.Delete(parent, recursive: true);
        }
    }

    private static WorkspaceTools ToolsFor(string workspace)
    {
        var request = new TurnRequest("t1", "turn1", workspace, "task", new CodingLiteMode());
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        approvals.Grant("t1", ApprovalKind.RunCommand);
        return new WorkspaceTools(request, approvals, _ => Task.CompletedTask, CancellationToken.None);
    }

    private static string TempParent() =>
        Path.Combine(Path.GetTempPath(), "janus-link-" + Guid.NewGuid().ToString("N"));

    private static void CreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start mklink.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(stdout + stderr);
        }
    }

    private static void DeleteLink(string link)
    {
        if (Directory.Exists(link))
        {
            Directory.Delete(link, recursive: false);
        }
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