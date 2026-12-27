using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Janus.Runtime.Tests;

public sealed class TurnFileTests : IDisposable
{
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("janus-scratch-test-");
    private readonly ApprovalGate _gate = new();
    private readonly List<RuntimeEvent> _events = [];
    private TurnRequest Request => new("thread", "turn", _workspace.FullName, "verify",
        new CodingLiteMode(), ApprovalPolicy: ApprovalPolicyKind.Bypass);

    public void Dispose() => _workspace.Delete(recursive: true);

    private WorkspaceTools Tools(Action<RuntimeEvent>? onEvent = null, CancellationToken token = default,
        TurnRequest? request = null) => new(request ?? Request, _gate, ev =>
    {
        _events.Add(ev);
        onEvent?.Invoke(ev);
        return Task.CompletedTask;
    }, token);

    [Fact]
    public async Task RetriesAreIdempotentAndUpdatesAreExplicitAndApproved()
    {
        using var tools = Tools(ev =>
        {
            if (ev is ApprovalRequestedEvent ask) Assert.True(_gate.TryResolve(ask.ApprovalId, true));
        }, request: Request with { ApprovalPolicy = ApprovalPolicyKind.Default });
        const string name = "probe.py";
        var path = Path.Combine(tools.ScratchRoot, name);
        Assert.StartsWith("Created", await tools.WriteTurnFileAsync(name, "初始内容"));
        var original = File.GetLastWriteTimeUtc(path);
        Assert.StartsWith("Unchanged", await tools.WriteTurnFileAsync(name, "初始内容"));
        Assert.Equal(original, File.GetLastWriteTimeUtc(path));
        Assert.Contains("overwrite=true", await tools.WriteTurnFileAsync(name, "新"));
        Assert.Equal("初始内容", await tools.ReadTurnFileAsync(name));
        Assert.StartsWith("Updated", await tools.WriteTurnFileAsync(name, "新", overwrite: true));
        Assert.Equal("新", File.ReadAllText(path));
        Assert.Equal("新", await tools.ReadTurnFileAsync(name));
        var approvals = _events.OfType<ApprovalRequestedEvent>().ToArray();
        Assert.Equal(2, approvals.Length);
        Assert.Contains("Update Turn temp probe.py (3 bytes)", approvals[1].Summary);
        Assert.DoesNotContain("初始内容", approvals[1].Summary);
        Assert.Equal(0, tools.DeliverableVersion);
        Assert.Empty(_events.OfType<FileChangeEvent>());
    }

    [Theory]
    [InlineData("modified")]
    [InlineData("replaced")]
    [InlineData("removed")]
    [InlineData("hardlink")]
    public async Task RevalidateAfterApprovalAndNeverAdoptAnExternalFile(string mutation)
    {
        string? path = null;
        var alias = Path.Combine(_workspace.FullName, "alias");
        using var tools = Tools(ev =>
        {
            if (path == null || ev is not ApprovalEvaluatedEvent) return;
            switch (mutation)
            {
                case "modified": File.WriteAllText(path, "bad"); break;
                case "replaced":
                    File.WriteAllText(path + ".tmp", "old");
                    File.Move(path + ".tmp", path, overwrite: true);
                    break;
                case "removed": File.Delete(path); break;
                case "hardlink":
                    if (OperatingSystem.IsWindows()) Assert.True(CreateHardLinkW(alias, path, IntPtr.Zero));
                    else WorkspaceFileIdentity.PublishNewUnix(path, alias);
                    break;
            }
        });
        await tools.WriteTurnFileAsync("probe", "old");
        path = Path.Combine(tools.ScratchRoot, "probe");
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "new", overwrite: true));
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "old"));
        Assert.Contains("unavailable or changed", await tools.RunTurnFileAsync("probe", "python"));
        if (mutation == "removed") Assert.False(File.Exists(path));
        else Assert.Equal(mutation == "modified" ? "bad" : "old", File.ReadAllText(path));
        if (mutation == "hardlink") Assert.Equal("old", File.ReadAllText(alias));
        Assert.Single(_events.OfType<ToolCallEvent>(), e => e.Name == "WriteTurnFile");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

    [Fact]
    public async Task AModifiedScriptCannotBeReapprovedOrRetried()
    {
        using var tools = Tools();
        await tools.WriteTurnFileAsync("probe", "old");
        var path = Path.Combine(tools.ScratchRoot, "probe");
        File.WriteAllText(path, "bad");
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "new"));
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "new", overwrite: true));
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "old"));
        Assert.Single(_events.OfType<ApprovalEvaluatedEvent>());
        Assert.Equal("bad", File.ReadAllText(path));
    }

    [Fact]
    public async Task UnknownNamesAndFilesCreatedDuringApprovalCannotBeOverwritten()
    {
        string? path = null;
        using var tools = Tools(ev =>
        {
            if (ev is ApprovalEvaluatedEvent) File.WriteAllText(path!, "external");
        });
        path = Path.Combine(tools.ScratchRoot, "probe");
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "first", overwrite: true));
        Assert.False(File.Exists(path));
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "first"));
        Assert.Contains("new name", await tools.WriteTurnFileAsync("probe", "second", overwrite: true));
        Assert.Equal("external", File.ReadAllText(path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ReadTurnFileAsync("probe"));
        Assert.Single(_events.OfType<ApprovalEvaluatedEvent>());
        Assert.Empty(_events.OfType<ToolCallEvent>());
    }

    [Fact]
    public async Task OverwriteCannotFollowLinksOrEscapeTheTurnDirectory()
    {
        using var tools = Tools();
        var path = Path.Combine(tools.ScratchRoot, "probe");
        var other = Path.Combine(_workspace.FullName, "other");
        File.WriteAllText(other, "old");
        await tools.WriteTurnFileAsync("probe", "old");
        File.Delete(path);
        File.CreateSymbolicLink(path, other);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteTurnFileAsync("probe", "bad", overwrite: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteTurnFileAsync("../other", "bad", overwrite: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ReadTurnFileAsync("probe"));
        Assert.Equal("old", File.ReadAllText(other));
    }

    [Theory]
    [InlineData("declined")]
    [InlineData("cancelled")]
    [InlineData("locked")]
    public async Task InterruptedUpdateLeavesTheOldVersionIntact(string reason)
    {
        using var stop = new CancellationTokenSource();
        var updating = false;
        using var tools = Tools(ev =>
        {
            if (ev is ApprovalRequestedEvent approval)
                Assert.True(_gate.TryResolve(approval.ApprovalId, !updating || reason != "declined"));
            if (updating && reason == "cancelled" && ev is ApprovalResolvedEvent) stop.Cancel();
        }, stop.Token, Request with { ApprovalPolicy = ApprovalPolicyKind.Default });
        await tools.WriteTurnFileAsync("probe", "original");
        updating = true;
        var path = Path.Combine(tools.ScratchRoot, "probe");
        using (var held = reason == "locked" ? File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None) : null)
        {
            var update = tools.WriteTurnFileAsync("probe", "new", overwrite: true);
            if (reason == "cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update);
            else Assert.Contains(reason == "locked" ? "new name" : "Declined", await update);
        }
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Single(_events.OfType<ToolCallEvent>(), e => e.Name == "WriteTurnFile");
        if (!stop.IsCancellationRequested) Assert.Equal("original", await tools.ReadTurnFileAsync("probe"));
    }

    [Fact]
    public async Task FullDirectoryAllowsRevisionsButEnforcesUtf8ByteAndNameLimits()
    {
        using var tools = Tools();
        for (var i = 0; i < 64; i++)
            Assert.StartsWith("Created", await tools.WriteTurnFileAsync($"p{i}", ""));
        Assert.Contains("limit", await tools.WriteTurnFileAsync("extra", "x"));
        var maximum = new string('中', 21845) + "x";
        var name = OperatingSystem.IsWindows() ? "P0" : "p0";
        Assert.StartsWith("Updated", await tools.WriteTurnFileAsync(name, maximum, overwrite: true));
        Assert.StartsWith("Unchanged", await tools.WriteTurnFileAsync("p0", maximum));
        Assert.Contains("limit", await tools.WriteTurnFileAsync(name, maximum + "x", overwrite: true));
        Assert.Equal(maximum, await tools.ReadTurnFileAsync("p0"));
        Assert.StartsWith("Updated", await tools.WriteTurnFileAsync("p0", "", overwrite: true));
        Assert.Empty(await tools.ReadTurnFileAsync(name));
        Assert.False(File.Exists(Path.Combine(tools.ScratchRoot, "extra")));
    }

    [Fact]
    public async Task ConcurrentCreatesCannotUseTheLastSlotTwice()
    {
        using var tools = Tools();
        for (var i = 0; i < 63; i++) await tools.WriteTurnFileAsync($"p{i}", "");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => tools.WriteTurnFileAsync($"last{i}", "one")));
        Assert.Single(results, r => r.StartsWith("Created"));
        Assert.Single(Directory.GetFiles(tools.ScratchRoot, "last*"));
    }

    [Fact]
    public async Task OverwriteHonorsWorkModeAndRestrictedPaths()
    {
        foreach (var request in new[] { Request with { WorkMode = WorkModes.Ask },
                     Request with { AllowedWritePaths = ["only.txt"] } })
        {
            using var tools = Tools(request: request);
            Assert.Contains("unavailable", await tools.WriteTurnFileAsync("probe", "x", overwrite: true));
            Assert.Empty(_events);
        }
    }

    [Fact]
    public async Task OnlyManagedPythonScriptsOptIntoUtf8()
    {
        var launches = new List<string[]>();
        using var tools = new WorkspaceTools(Request, _gate, _ => Task.CompletedTask, default)
        {
            EnvironmentInfo = new CommandEnvironment(shell => shell == "python" ? "python" : null),
            StartProcess = start => { launches.Add(start.ArgumentList.ToArray()); return null; }
        };
        const string script = "print('中文')";
        await tools.RunScriptAsync("python", script);
        await tools.WriteTurnFileAsync("probe.py", script);
        await tools.RunTurnFileAsync("probe.py", "python");
        await tools.RunProcessAsync("python", ["-c", script]);
        Assert.Equal(3, launches.Count);
        Assert.Equal(new[] { "-X", "utf8", "-c", script }, launches[0]);
        Assert.Equal(launches[0], launches[1]);
        Assert.Equal(new[] { "-c", script }, launches[2]);
    }

    private sealed class PythonFactAttribute : FactAttribute
    {
        public PythonFactAttribute()
        {
            if (new CommandEnvironment().Interpreter("python") == null)
                Skip = "Requires the Python interpreter used by RunScript.";
        }
    }

    [PythonFact]
    public async Task PythonProbeCanReadUtf8SubprocessOutputWithTextMode()
    {
        using var tools = new WorkspaceTools(Request, _gate, _ => Task.CompletedTask, default)
        {
            StartProcess = start =>
            {
                // Reproduce a non-UTF-8 default without changing the test runner's locale.
                start.Environment["PYTHONUTF8"] = "0";
                start.Environment["LC_ALL"] = "C";
                return Process.Start(start);
            }
        };
        const string script = """
            import subprocess, sys
            child = "import sys; sys.stdout.buffer.write(" + repr('  正在确定要还原的项目…'.encode('utf-8')) + ")"
            p = subprocess.run([sys.executable, '-c', child], stdout=subprocess.PIPE, text=True, check=True)
            assert sys.flags.utf8_mode and p.stdout == '  正在确定要还原的项目…'
            sys.stderr.write(p.stdout)
            print('PASS build')
            """;
        await tools.WriteTurnFileAsync("buildprobe.py", script);
        var result = await tools.RunTurnFileAsync("buildprobe.py", "python", checkId: "xiangqi", scope: "build", expectedChecks: 1);
        using var json = JsonDocument.Parse(result);
        Assert.True(json.RootElement.GetProperty("exitCode").GetInt32() == 0, result);
        Assert.Equal("PASS build", json.RootElement.GetProperty("stdout").GetString()?.Trim());
        Assert.Contains("正在确定要还原的项目", json.RootElement.GetProperty("stderr").GetString());
    }
}
