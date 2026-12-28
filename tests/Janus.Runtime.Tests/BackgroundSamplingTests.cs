using System.Diagnostics;
using System.Text.Json;

namespace Janus.Runtime.Tests;

public sealed class BackgroundSamplingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-coordination-");
    private readonly List<RuntimeEvent> _events = [];
    private string Root => _root.FullName;
    private string FileAt(string name) => Path.Combine(Root, name);
    public void Dispose() => _root.Delete(true);

    private WorkspaceTools Tools(string? directory = null, CancellationToken token = default,
        Func<ProcessStartInfo,Process?>? launch = null) =>
        new(new("t", "turn", directory ?? Root, "check", new CodingLiteMode(),
            ApprovalPolicy: ApprovalPolicyKind.Bypass), new ApprovalGate(),
            e => { _events.Add(e); return Task.CompletedTask; }, token) { StartProcess = launch ?? Process.Start };

    private static string Writer(string action) => action switch
    {
        "exclusive" => Shell("$f=[IO.File]::Open('item','Open','Write','None'); try { $f.WriteByte(88) } finally { $f.Dispose() }"),
        "move" => Shell("[IO.File]::Move('next','item',$true)"),
        _ => "echo new>item"
    };

    private static string Shell(string script) =>
        "pwsh.exe -NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; " + script + "\"";

    private static string JobId(string response)
    {
        using var json = JsonDocument.Parse(response);
        return json.RootElement.GetProperty("jobId").GetString()!;
    }

    private static async Task Completed(WorkspaceTools tools, string response)
    {
        var id = JobId(response);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            deadline.Token.ThrowIfCancellationRequested();
            var text = await tools.ReadBackgroundCommandAsync(id, 5000);
            using var read = JsonDocument.Parse(text);
            if (read.RootElement.GetProperty("status").GetString() == "running") continue;
            Assert.True(read.RootElement.GetProperty("exitCode").GetInt32() == 0, text);
            Assert.Equal("completed", read.RootElement.GetProperty("status").GetString());
            return;
        }
    }

    [Theory]
    [InlineData("exclusive", "Xld")]
    [InlineData("move", "new")]
    [InlineData("redirect", "new\r\n")]
    public async Task WriterArrivingDuringRecheckCannotCollideOrLeaveOldPass(string action, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(FileAt("item"), "old");
        File.WriteAllText(FileAt("next"), "new");
        using var reader = Tools();
        await reader.RunCommandToolAsync("type item", expectedStdout: "old", checkPaths: ["item"]);
        Assert.Equal(1, reader.Checks.CurrentPasses);

        bool insideRead = false, collision = false;
        using var writer = Tools(launch: start =>
        {
            var child = Process.Start(start)!;
            if (insideRead)
            {
                collision = true;
                // Keep the real sample handle open until the conflicting operation
                // returns, even on a slow machine. Never retry the operation.
                Assert.True(child.WaitForExit(15000));
            }
            return child;
        });
        Task<string>? launch = null;
        await reader.RecheckAsync(whileReading: () =>
        {
            Assert.Null(launch);
            // A separate writer requesting exclusivity still collides at
            // this point. This proves the observation is inside the open.
            var conflict = Assert.Throws<IOException>(() =>
            {
                using var file = File.OpenHandle(FileAt("item"), FileMode.Open, FileAccess.Write, FileShare.None);
            });
            Assert.Equal(unchecked((int)0x80070020), conflict.HResult);
            insideRead = true;
            try { launch = writer.StartBackgroundCommandAsync(Writer(action)); }
            finally { insideRead = false; }
            return ValueTask.CompletedTask;
        });
        Assert.NotNull(launch);
        await Completed(writer, await launch.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.False(collision);
        Assert.Equal(expected, File.ReadAllText(FileAt("item")));
        if (action == "move") Assert.False(File.Exists(FileAt("next")));
        Assert.Equal(0, reader.Checks.CurrentPasses);
        Assert.True(reader.Checks.NeedsReview);
        var drift = Assert.Single(_events.OfType<ToolCallEvent>(), e => e.Name == "InputDrift");
        Assert.Equal(InputProblem.Background, JsonSerializer.Deserialize<InputDrift>(drift.Arguments)!.Problem);
        Assert.NotNull(await new VerificationInputs(Root, default).CaptureAsync(["item"]));
    }

    // No timing assumptions: the child cannot exit until the test signals it.
    private sealed class HeldCommand : IDisposable
    {
        private readonly string _name = "janus-" + Guid.NewGuid().ToString("N");
        private readonly EventWaitHandle _release;
        public HeldCommand() => _release = new(false, EventResetMode.ManualReset, _name);
        public string Command => Shell($"if (-not [Threading.EventWaitHandle]::OpenExisting('{_name}').WaitOne(30000)) {{ exit 2 }}");
        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    [Fact]
    public async Task ActiveJobsBlockCachedAndNewMeasurementsUntilTheLastExit()
    {
        if (!OperatingSystem.IsWindows()) return;
        var nested = Directory.CreateDirectory(FileAt("area")).FullName;
        var other = Directory.CreateDirectory(FileAt("area-two")).FullName;
        File.WriteAllText(Path.Combine(nested, "item"), "old");
        using var reader = Tools(nested);
        await reader.RunCommandToolAsync("type item", expectedStdout: "old", checkPaths: ["item"]);
        Assert.Equal(1, reader.Checks.CurrentPasses);
        var pass = new VerificationInputs(nested, default);
        var before = await pass.CaptureAsync(["item"]);
        Assert.NotNull(before);

        using var one = new HeldCommand();
        using var two = new HeldCommand();
        using var parent = Tools();
        using var child = Tools(nested.ToUpperInvariant());
        var first = await parent.StartBackgroundCommandAsync(one.Command);
        var second = await child.StartBackgroundCommandAsync(two.Command);
        Assert.Equal(InputProblem.Background, (await pass.SampleAsync(["item"])).Problem);
        await reader.RecheckAsync(forCompletion: true);
        Assert.Equal(0, reader.Checks.CurrentPasses);
        Assert.True(reader.Checks.NeedsReview);
        Assert.Contains(_events.OfType<ToolCallEvent>(), e => e.Name == "InputDrift" && e.Output.Contains("后台命令"));
        one.Release();
        await Completed(parent, first);
        int reads = 0;
        var blocked = await new VerificationInputs(Root, default)
        {
            WhileReading = () => { reads++; return ValueTask.CompletedTask; }
        }.SampleAsync(["area/item"]);
        Assert.Equal(0, reads);
        Assert.Null(blocked.Stamp);
        Assert.Null(blocked.Parts);
        Assert.Equal(InputProblem.Background, blocked.Problem);
        Assert.NotNull(await new VerificationInputs(other, default).CaptureAsync(null));
        await reader.RunCommandToolAsync("type item", expectedStdout: "old", checkPaths: ["item"]);
        Assert.Equal(0, reader.Checks.CurrentPasses);
        Assert.True(reader.Checks.NeedsReview);
        two.Release();
        await Completed(child, second);
        var refreshed = await new VerificationInputs(nested, default).CaptureAsync(["item"]);
        Assert.Equal(before, refreshed);
        Assert.Equal(0, reader.Checks.CurrentPasses);
        await reader.RunCommandToolAsync("type item", expectedStdout: "old", checkPaths: ["item"]);
        Assert.Equal(1, reader.Checks.CurrentPasses);
    }

    [Fact]
    public async Task CompletedCommandCannotLeaveCachedContentInTheSamePass()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(FileAt("item"), "old");
        var pass = new VerificationInputs(Root, default);
        var old = await pass.CaptureAsync(["item"]);
        Assert.NotNull(old);
        using var tools = Tools();
        await Completed(tools, await tools.StartBackgroundCommandAsync("echo new>item"));
        var current = await pass.CaptureAsync(["item"]);
        Assert.NotNull(current);
        Assert.NotEqual(old, current);
        Assert.Equal(await new VerificationInputs(Root, default).CaptureAsync(["item"]), current);
    }

    [Fact]
    public async Task CancelledWaitDoesNotStartAProcessOrStrandTheWorkspace()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(FileAt("item"), "old");
        using var stop = new CancellationTokenSource();
        int starts = 0;
        using var tools = Tools(token: stop.Token, launch: _ => { starts++; return null; });
        var result = await new VerificationInputs(Root, default)
        {
            WhileReading = async () =>
            {
                var pending = tools.StartBackgroundCommandAsync("echo new>item");
                Assert.False(pending.IsCompleted);
                Assert.Equal(InputProblem.Background, (await new VerificationInputs(Root, default).SampleAsync(["item"])).Problem);
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            }
        }.SampleAsync(["item"]);
        Assert.Equal(InputProblem.Background, result.Problem);
        Assert.Null(result.Stamp);
        Assert.Equal(0, starts);
        Assert.NotNull(await new VerificationInputs(Root, default).CaptureAsync(["item"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedLaunchReleasesReservation(bool throws)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var tools = Tools(launch: _ => throws ? throw new InvalidOperationException("fixture") : null);
        Assert.Contains("Failed to start", await tools.StartBackgroundCommandAsync("exit 0"));
        Assert.NotNull(await new VerificationInputs(Root, default).CaptureAsync(null));
    }

    [Fact]
    public async Task ExplicitStopReleasesReservation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var held = new HeldCommand();
        using var tools = Tools();
        var response = await tools.StartBackgroundCommandAsync(held.Command);
        Assert.Equal(InputProblem.Background, (await new VerificationInputs(Root, default).SampleAsync(null)).Problem);
        Assert.Contains("stopped", await tools.StopBackgroundCommandAsync(JobId(response)));
        Assert.NotNull(await new VerificationInputs(Root, default).CaptureAsync(null));
    }

    [Fact]
    public async Task UnrelatedCommandDoesNotConsumeThePassBudgetAgain()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = Directory.CreateDirectory(FileAt("a")).FullName;
        var b = Directory.CreateDirectory(FileAt("a2")).FullName;
        File.WriteAllText(Path.Combine(a, "item"), "old");
        int reads = 0;
        var pass = new VerificationInputs(a, default)
        {
            WhileReading = () => { reads++; return ValueTask.CompletedTask; }
        };
        var before = await pass.CaptureAsync(["item"]);
        Assert.NotNull(before);
        using var tools = Tools(b);
        await Completed(tools, await tools.StartBackgroundCommandAsync("echo new>item"));
        Assert.Equal(before, await pass.CaptureAsync(["item"]));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task AllOverlappingReadersMustDrainBeforeTheLaunch()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(FileAt("item"), "old");
        using var tools = Tools();
        Task<string>? launch = null;
        var inner = new VerificationInputs(Root, default)
        {
            WhileReading = () =>
            {
                launch = tools.StartBackgroundCommandAsync(Writer("exclusive"));
                Assert.False(launch.IsCompleted);
                return ValueTask.CompletedTask;
            }
        };
        var outer = new VerificationInputs(Root, default)
        {
            WhileReading = async () =>
            {
                var result = await inner.SampleAsync(["item"]);
                Assert.Equal(InputProblem.Background, result.Problem);
                Assert.Null(result.Stamp);
                Assert.Null(result.Parts);
                Assert.NotNull(launch);
                Assert.False(launch.IsCompleted);
                Assert.Equal(InputProblem.Background, (await new VerificationInputs(Root, default).SampleAsync(["item"])).Problem);
            }
        };
        var observed = await outer.SampleAsync(["item"]);
        Assert.Null(observed.Stamp);
        Assert.Null(observed.Parts);
        Assert.Equal(InputProblem.Background, observed.Problem);
        Assert.NotNull(launch);
        await Completed(tools, await launch.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Equal("Xld", File.ReadAllText(FileAt("item")));
    }

    [Fact]
    public async Task UnpolledNaturalExitUnblocksNewScans()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var held = new HeldCommand();
        Process? child = null;
        using var tools = Tools(launch: start => child = Process.Start(start));
        _ = JobId(await tools.StartBackgroundCommandAsync(held.Command));
        Assert.NotNull(child);
        Assert.Null(WorkspaceCoordinator.Local.TryScan(Root));
        held.Release();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, child.ExitCode);
        // Wait only for the exit notification. No Job read, stop, second launch
        // or sample can drive the completion of the unobserved command.
        Assert.True(SpinWait.SpinUntil(() =>
        {
            using var scan = WorkspaceCoordinator.Local.TryScan(Root);
            return scan != null;
        }, TimeSpan.FromSeconds(5)));
        Assert.NotNull(await new VerificationInputs(Root, default).CaptureAsync(null));
    }

    [Fact]
    public async Task DisposingWhileWaitingCannotLaunchAnOrphan()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllText(FileAt("item"), "old");
        int starts = 0;
        using var tools = Tools(launch: _ => { starts++; return null; });
        Task<string>? task = null;
        var result = await new VerificationInputs(Root, default)
        {
            WhileReading = () =>
            {
                task = tools.StartBackgroundCommandAsync("echo new>item");
                Assert.False(task.IsCompleted);
                tools.Dispose();
                return ValueTask.CompletedTask;
            }
        }.SampleAsync(["item"]);
        Assert.Equal(InputProblem.Background, result.Problem);
        Assert.NotNull(task);
        Assert.Contains("Failed to start", await task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, starts);
        Assert.NotNull(await new VerificationInputs(Root, default).CaptureAsync(["item"]));
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("changed")]
    [InlineData("unreadable")]
    public async Task OwnJobSuspendsEvidenceUntilARealPostExitMeasurement(string state)
    {
        if (!OperatingSystem.IsWindows()) return;
        var item = FileAt("item");
        File.WriteAllText(item, "old");
        using var tools = Tools();
        await tools.RunCommandToolAsync("type item", expectedStdout: "old", checkPaths: ["item"]);
        Assert.Equal(1, tools.Checks.CurrentPasses);
        using var held = new HeldCommand();
        var command = held.Command + (state == "changed" ? " && " + Writer("exclusive") : "");
        var job = await tools.StartBackgroundCommandAsync(command);
        await tools.RecheckAsync(forCompletion: true);
        Assert.Equal(0, tools.Checks.CurrentPasses);
        Assert.True(tools.Checks.NeedsReview);
        Assert.Contains("后台命令", tools.Checks.Summary);
        Assert.DoesNotContain(_events.OfType<ToolCallEvent>(), e => e.Name == "InputDrift");
        held.Release();
        await Completed(tools, job);
        Assert.Equal(0, tools.Checks.CurrentPasses);
        Assert.Equal(state == "changed" ? "Xld" : "old", File.ReadAllText(item));
        using var blocked = state == "unreadable"
            ? File.OpenHandle(item, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        int reads = 0;
        await tools.RecheckAsync(whileReading: () => { reads++; return ValueTask.CompletedTask; });
        Assert.Equal(state == "unreadable" ? 0 : 1, reads);
        Assert.Equal(state == "unchanged" ? 1 : 0, tools.Checks.CurrentPasses);
        Assert.Equal(state != "unchanged", tools.Checks.NeedsReview);
        var changes = _events.OfType<ToolCallEvent>().Where(e => e.Name == "InputDrift").ToArray();
        if (state == "unchanged") Assert.Empty(changes);
        else Assert.Equal(state == "changed" ? "输入变化" : "无法核对输入",
            JsonSerializer.Deserialize<InputDrift>(Assert.Single(changes).Arguments)!.Reason);
    }
}
