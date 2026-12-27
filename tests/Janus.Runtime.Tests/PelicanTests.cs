using System.Text.Json;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public sealed class PelicanTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("janus-lab-").FullName;
    private readonly ApprovalGate _gate = new();
    private readonly List<RuntimeEvent> _events = [];
    private int _starts;
    private WorkspaceTools Tools(ApprovalPolicyKind policy = ApprovalPolicyKind.Auto) =>
        new(new TurnRequest("thread", "turn", _root, "check", new CodingLiteMode(), ApprovalPolicy: policy),
            _gate, e => { _events.Add(e); return Task.CompletedTask; }, CancellationToken.None)
        { StartProcess = _ => { _starts++; return null; } };

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => McpTestDirectory.DeleteAsync(_root);

    [Theory]
    [InlineData(ApprovalPolicyKind.Auto)]
    [InlineData(ApprovalPolicyKind.Assist)]
    [InlineData(ApprovalPolicyKind.Default)]
    public async Task ExplicitRiskAlwaysRequiresFreshConsent(ApprovalPolicyKind policy)
    {
        _gate.Grant("thread", ApprovalKind.RunCommand);
        var tools = Tools(policy);
        foreach (var allow in new[] { false, true, false })
        {
            var before = _starts;
            var task = tools.RunCommandAsync("git reset --hard synthetic");
            Assert.Equal(before, _starts);
            Assert.False(task.IsCompleted);
            var ask = _events.OfType<ApprovalRequestedEvent>().Last();
            Assert.True(_gate.TryResolve(ask.ApprovalId, allow));
            Assert.False(_gate.TryResolve(ask.ApprovalId, !allow));
            await task;
            Assert.Equal(before + (allow ? 1 : 0), _starts);
        }
        Assert.Equal(1, _starts);
    }

    [Fact]
    public async Task FullAccessKeepsExplicitBypass()
    {
        await Tools(ApprovalPolicyKind.Bypass).RunCommandAsync("git reset --hard synthetic");
        Assert.Equal(1, _starts);
        Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
    }

    [Fact]
    public async Task SingleUseCannotBeUpgradedEvenByLegacyClients()
    {
        using var tools = Tools();
        _gate.Grant("thread", ApprovalKind.RunCommand);
        foreach (var invoke in new Func<Task<string>>[] {
            () => tools.RunProcessAsync("git", ["reset", "--hard", "fixture"]),
            () => tools.StartBackgroundCommandAsync("git reset --hard fixture"),
            () => tools.RunScriptAsync(OperatingSystem.IsWindows() ? "powershell" : "sh", "# git reset --hard fixture") })
        {
            var task = invoke();
            var ask = _events.OfType<ApprovalRequestedEvent>().Last();
            Assert.True(ask.SingleUse);
            Assert.False(_gate.TryResolve(ask.ApprovalId, ApprovalDecision.AcceptForSession));
            Assert.False(_gate.TryResolve(ask.ApprovalId, ApprovalDecision.AcceptForTurn));
            Assert.True(_gate.TryResolve(ask.ApprovalId, false));
            await task;
        }
        Assert.Equal(0, _starts);
    }

    [Fact]
    public async Task TurnPermissionIsScopedAndAudited()
    {
        using var tools = Tools(ApprovalPolicyKind.Default);
        var first = tools.RunCommandAsync("example");
        Assert.True(_gate.TryResolve(_events.OfType<ApprovalRequestedEvent>().Single().ApprovalId, ApprovalDecision.AcceptForTurn));
        await first;
        await tools.RunCommandAsync("example2");
        Assert.Contains(_events, e => e is ApprovalEvaluatedEvent { Status: ApprovalOutcomeStatus.TurnGrant });
        Assert.False(_gate.IsGranted("thread", ApprovalKind.WriteFile));
        Assert.False(_gate.IsGranted("thread", ApprovalKind.McpTool));
        Assert.False(_gate.IsGranted("thread", ApprovalKind.RunHook));
        _gate.CancelAll();
        Assert.False(_gate.IsGranted("thread", ApprovalKind.RunCommand));
    }

    [Fact]
    public async Task ConcurrentAnswersCannotPromoteSingleUse()
    {
        var task = _gate.WaitAsync("thread", ApprovalKind.RunCommand, "q", default, singleUse: true);
        var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(i => Task.Run(() =>
            _gate.TryResolve("q", i % 2 == 0 ? ApprovalDecision.AcceptForSession : ApprovalDecision.Accept))));
        Assert.Single(results, x => x);
        Assert.Equal(ApprovalDecision.Accept, await task);
        Assert.False(_gate.IsGranted("thread", ApprovalKind.RunCommand));
    }

    [Fact]
    public async Task BlockedAndUnstartedDeclarationsRemainUnverified()
    {
        using var tools = Tools(ApprovalPolicyKind.Default);
        await tools.RunScriptAsync("node", "example", checkId:"startup", scope:"a", expectedChecks:1);
        Assert.Contains("startup/a", tools.Checks.Summary);
        Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
        var cmd = tools.RunProcessAsync("fake", [], checkId:"startup", scope:"b", expectedChecks:1);
        Assert.True(_gate.TryResolve(_events.OfType<ApprovalRequestedEvent>().Last().ApprovalId, false));
        await cmd;
        Assert.Contains("startup/b", tools.Checks.Summary);
        var launch = tools.RunCommandToolAsync("fake", checkId:"startup", scope:"c", expectedChecks:1);
        Assert.True(_gate.TryResolve(_events.OfType<ApprovalRequestedEvent>().Last().ApprovalId, true));
        await launch;
        Assert.Contains("startup/c", tools.Checks.Summary);
        Assert.Equal(3, _events.OfType<ToolCallEvent>().Count(e => e.Server == CheckResult.Server));
    }

    private sealed class ManualClock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task RepeatedBoardReplacementAndCreationPreserveRealChangesOnly()
    {
        using var tools = Tools();
        await tools.UpdatePlanAsync("desktop", "a | verify | pending");
        await tools.UpdatePlanAsync("desktop", "a | verify | pending");
        await tools.UpdatePlanAsync("window", "a | verify | pending");
        await tools.TaskCreateAsync("launch", id:"b", blockedBy:["a"]);
        await tools.TaskCreateAsync("launch", id:"b", blockedBy:["A"]);
        await tools.TaskUpdateAsync("b", owner:"tester");
        var plans = _events.OfType<PlanUpdatedEvent>().ToArray();
        Assert.Equal(["desktop","window","window","window"],plans.Select(p=>p.Title));
        Assert.Equal("tester", plans[^1].Steps[1].Owner);
    }

    [Fact]
    public async Task UnchangedTaskDoesNotPublishOrRefreshThePlanClock()
    {
        using var tools = Tools();
        await tools.TaskCreateAsync("verify", id:"t", blockedBy:["a","b"]);
        await tools.TaskUpdateAsync("t", "in_progress", note:"ready");
        tools.CurrentStep = 10;
        var response = await tools.TaskUpdateAsync("t", "in_progress", note:" ready ", blockedBy:["B","a"]);
        Assert.Contains("unchanged", response);
        Assert.Equal(2, _events.OfType<PlanUpdatedEvent>().Count());
        Assert.True(await tools.RemindPlanAsync());
        await tools.TaskUpdateAsync("t", note:"waiting on SDK");
        Assert.Equal(3, _events.OfType<PlanUpdatedEvent>().Count());
        Assert.Equal("waiting on SDK", Assert.Single(tools.TaskBoardSnapshot).Note);
    }

    [Fact]
    public async Task VirtualPlanClockKeepsSixEntriesThroughStalenessAndBatchUpdate()
    {
        var clock = new ManualClock();
        using var tools = new WorkspaceTools(new("t","u",_root,"board",new CodingLiteMode()){ Clock = clock },
            _gate, e => { _events.Add(e); return Task.CompletedTask; }, default);
        for (var i = 1; i <= 6; i++)
        {
            tools.CurrentStep = i;
            await tools.TaskCreateAsync("part-"+i, id:"p"+i, title:"part-"+i);
        }
        await tools.TaskUpdateAsync("p1", "in_progress");
        clock.Now = clock.Now.AddMinutes(78);
        tools.CurrentStep = 15;
        Assert.False(await tools.RemindPlanAsync());
        tools.CurrentStep++;
        Assert.True(await tools.RemindPlanAsync());
        Assert.False(await tools.RemindPlanAsync());
        Assert.Equal("0", _events.OfType<ToolCallEvent>().Last(e => e.Server == "janus.plan").Arguments);
        Assert.Equal(PlanStepStatus.InProgress, tools.TaskBoardSnapshot[0].Status);
        for (var i = 1; i <= 6; i++) await tools.TaskUpdateAsync("p"+i, "completed");
        Assert.Equal("4680000", _events.OfType<ToolCallEvent>().Last(e => e.Server == "janus.plan").Arguments);
        Assert.All(tools.TaskBoardSnapshot, s => Assert.Equal(PlanStepStatus.Completed,s.Status));
    }

    [Fact]
    public async Task SixTasksDoNotRenameTheBoard()
    {
        var tools = Tools();
        for (var i = 1; i <= 6; i++)
            await tools.TaskCreateAsync($"part-{i}", title: $"part-{i}");
        Assert.Contains("Current Task Board — 任务", tools.ActiveTaskBoardText);
    }

    [Fact]
    public void CheckInputsLimitRetestsAndUnrelatedEditsCannotClearFailures()
    {
        var ledger = new VerificationLedger();
        var build = new CheckResult("build", "desktop", 0, ["app"], [], true, Inputs: ["src", "project.props"]);
        var visual = new CheckResult("vision-board", "wide", 0, [], ["board"], true, Inputs: ["src/ui"]);
        ledger.Record(build);
        ledger.Record(visual);
        ledger.Edited("README.md");
        ledger.Record(visual with { Version = 1, Failed = [], Passed = ["board"] });
        Assert.Contains("wide/board · 失败", ledger.Summary);
        Assert.DoesNotContain("待复测", ledger.Summary);
        ledger.Edited("src/ui-tests/demo.cs");
        Assert.Contains("desktop/app · 旧版通过", ledger.Summary);
        Assert.DoesNotContain("wide/board · 失败，修改后待复测", ledger.Summary);
        ledger.Edited("src/ui/Board.fs");
        ledger.Record(visual with { Version = 3, Failed = [], Passed = ["board"] });
        Assert.DoesNotContain("wide/board", ledger.Summary);
        Assert.True(ledger.NeedsReview);
        ledger.Record(build with { Version = 3 });
        Assert.False(ledger.Open);
        Assert.True(ledger.Invalidate());
        Assert.True(ledger.NeedsReview);
    }

    [Fact]
    public void DocumentationChangeDoesNotClaimANewPassOrEraseKnownFailures()
    {
        var ledger = new VerificationLedger();
        ledger.Record(new CheckResult("suite","app",0,["tests"],[],true));
        ledger.Edited("README.md");
        Assert.False(ledger.NeedsReview);
        Assert.Contains("未复测", ledger.Summary);
        Assert.DoesNotContain("当前版本通过 1", ledger.Summary);
        ledger.Edited("unknown.config");
        Assert.True(ledger.NeedsReview);
        ledger.Edited("README.md");
        Assert.True(ledger.NeedsReview);
        Assert.Contains("修改后待复测",ledger.Summary);

        var docs = new VerificationLedger();
        docs.Record(new CheckResult("links","docs",0,["intro"],[],true, Inputs: ["docs"]));
        docs.Edited("docs/intro.md");
        Assert.True(docs.NeedsReview);
    }

    [Fact]
    public void ScopedManifestRequiresRealRetestAndCompleteOutput()
    {
        var ledger = new VerificationLedger();
        CheckResult Read(string scope, int pass, string[] failures)
        {
            var text = string.Join("\n", Enumerable.Range(1,pass).Select(i => "PASS item"+i)
                .Concat(failures.Select(f => "FAIL " + f)));
            return CheckResult.Parse("scene", scope, pass + failures.Length, null, ledger.Version, null, text, true)!;
        }
        ledger.Record(Read("wide",22,["bell","foot"]));
        ledger.Record(Read("portrait",16,["foot","closeup"]));
        Assert.Contains("未解决 4", ledger.Summary);
        ledger.Record(Read("desktop",1,[]));
        ledger.Record(CheckResult.Parse("scene","wide",1,null,0,null,"PASS bell",true)!);
        Assert.Contains("wide/bell", ledger.Summary);
        ledger.Edited();
        foreach (var scope in new[]{"wide","portrait"})
            ledger.Record(CheckResult.Parse("scene",scope,1,"offset",1,null,"PASS foot",true)!);
        Assert.DoesNotContain("/foot", ledger.Summary);
        Assert.Contains("wide/bell", ledger.Summary);
        Assert.Contains("portrait/closeup", ledger.Summary);
        Assert.Contains("待复测", ledger.Summary);
        Assert.Null(CheckResult.Parse(null,null,null,null,0,null,"FAIL expected",true));
        Assert.False(CheckResult.Parse("a","b",1,null,0,null,"PASS item",false)!.Complete);
        Assert.False(CheckResult.Parse("a","b",2,null,0,null,"PASS item",true)!.Complete);
        Assert.False(CheckResult.Parse("a","b",2,null,0,null,"PASS item\nFAIL item",true)!.Complete);
    }

    [Fact]
    public async Task NaturalErrorIsNotAnIntentionalStop()
    {
        using var tools = new WorkspaceTools(new("t","u",_root,"check",new CodingLiteMode(),ApprovalPolicy:ApprovalPolicyKind.Bypass),
            _gate, e => { _events.Add(e); return Task.CompletedTask; }, default);
        using var job = JsonDocument.Parse(await tools.StartBackgroundCommandAsync("exit 7"));
        var id = job.RootElement.GetProperty("jobId").GetString()!;
        using var read = JsonDocument.Parse(await tools.ReadBackgroundCommandAsync(id, 4000));
        Assert.Equal("failed", read.RootElement.GetProperty("status").GetString());
        Assert.Equal(7, read.RootElement.GetProperty("exitCode").GetInt32());
        using var stopped = JsonDocument.Parse(await tools.StopBackgroundCommandAsync(id));
        Assert.Equal("failed", stopped.RootElement.GetProperty("status").GetString());
        Assert.Equal(7, stopped.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal(JsonValueKind.Null, stopped.RootElement.GetProperty("stoppedBy").ValueKind);
        Assert.Contains("自然退出 7", _events.OfType<CommandExecutionEvent>().Last().Output);
        Assert.Equal("本轮命令：退出码 7 × 1。", tools.Reports.ExecutionSummary);
    }

    [Fact]
    public async Task ScratchBoundariesAndFormalTests()
    {
        var real = Path.Combine(_root, "verify.py");
        await File.WriteAllTextAsync(real, "keep");
        using var next = Tools(ApprovalPolicyKind.Bypass);
        await next.WriteTurnFileAsync("verify.py","second");
        string directory;
        using (var tools = Tools(ApprovalPolicyKind.Bypass))
        {
            directory = tools.ScratchRoot;
            await tools.WriteTurnFileAsync("verify.py","first");
            Assert.Equal("first", await tools.ReadTurnFileAsync("verify.py"));
            await tools.RunTurnFileAsync("verify.py", OperatingSystem.IsWindows() ? "powershell" : "sh");
            Assert.Equal(1, _starts);
            Assert.Equal(0, tools.DeliverableVersion);
            await tools.WriteFileAsync(".inspect.py","formal");
            Assert.Equal(1, tools.DeliverableVersion);
            await tools.WriteFileAsync("tests/test.py","formal");
            Assert.Equal(2, tools.DeliverableVersion);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteTurnFileAsync("../verify.py","escape"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ReadTurnFileAsync(real));
            Assert.NotEqual(directory, next.ScratchRoot);
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(directory,"link"), _root);
                await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteTurnFileAsync("link","bad"));
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                // Unprivileged Windows accounts can create a junction inside the synthetic fixture.
                var start = new System.Diagnostics.ProcessStartInfo("cmd.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory
                };
                foreach (var arg in new[] { "/d", "/c", "mklink", "/J", "link", _root }) start.ArgumentList.Add(arg);
                using var junction = System.Diagnostics.Process.Start(start)!;
                await junction.WaitForExitAsync();
                Assert.Equal(0, junction.ExitCode);
                await Assert.ThrowsAsync<InvalidOperationException>(() => tools.WriteTurnFileAsync("link", "bad"));
            }
        }
        Assert.False(Directory.Exists(directory));
        Assert.Equal("keep", await File.ReadAllTextAsync(real));
        Assert.Equal("second", await next.ReadTurnFileAsync("verify.py"));
    }

    [Fact]
    public async Task OccupiedScratchFileDoesNotBlockTurnCleanup()
    {
        using var tools = Tools(ApprovalPolicyKind.Bypass);
        await tools.WriteTurnFileAsync("busy", "temporary");
        var dir = tools.ScratchRoot;
        using (var held = File.Open(Path.Combine(dir, "busy"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            tools.Dispose();
            Assert.True(held.CanRead);
        }
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    [Theory]
    [InlineData("rm -r -f synthetic")]
    [InlineData("rm --recursive --force synthetic")]
    [InlineData("git.exe -C fixture clean --force")]
    [InlineData("Remove-Item -LiteralPath fixture -Recurse")]
    public async Task SyntheticCleanupRequiresConsentAfterPriorGrant(string command)
    {
        using var tools = Tools();
        _gate.Grant("thread", ApprovalKind.RunCommand);
        var task = tools.RunCommandAsync(command);
        Assert.Equal(0, _starts);
        var ask = Assert.Single(_events.OfType<ApprovalRequestedEvent>());
        Assert.True(ask.SingleUse);
        Assert.True(_gate.TryResolve(ask.ApprovalId, false));
        await task;
        Assert.Equal(0, _starts);
    }

    [Fact]
    public async Task PelicanInterpreterPreflightDoesNotAskOrLaunch()
    {
        using var tools = Tools(ApprovalPolicyKind.Bypass);
        Assert.Contains("RunProcess", await tools.RunScriptAsync("node", "example"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("PowerShell", await tools.RunCommandAsync("dir | Select-Object Name"));
            Assert.Contains("PowerShell", await tools.StartBackgroundCommandAsync("Get-ChildItem"));
        }
        Assert.Equal(0,_starts);
        Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
        await tools.RunProcessAsync("node", ["-e", "console.log('Select-Object')"]);
        Assert.Equal(1,_starts);
    }

    [Fact]
    public async Task MissingShCannotLeadToAnApproval()
    {
        using var tools = new WorkspaceTools(new("t","u",_root,"check",new CodingLiteMode()),_gate,
            e => { _events.Add(e); return Task.CompletedTask; }, default)
        { EnvironmentInfo = new CommandEnvironment(s => s == "pwsh" ? "/fake/pwsh" : null) };
        Assert.DoesNotContain(" sh", tools.EnvironmentInfo.ScriptHelp);
        Assert.Null(tools.EnvironmentInfo.Interpreter("sh"));
        Assert.True(CommandEnvironment.PowerShellInCmd("dir | Select-Object Name"));
        Assert.False(CommandEnvironment.PowerShellInCmd("node -e \"console.log('a | Select-Object')\""));
        Assert.Contains("pwsh", await tools.RunScriptAsync("sh", "example"));
        Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
    }

    [Fact]
    public async Task SavedSyntheticPreviewRequiresPerFileConsentAndCannotOverwrite()
    {
        File.WriteAllText(Path.Combine(_root,"input.svg"), """<svg width="32" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="32" height="16"/></svg>""");
        var image = ArtifactPreview.Render(_root, "input.svg");
        using var tools = Tools(ApprovalPolicyKind.Bypass);
        var path = Path.Combine(_root, "proof.png");
        foreach (var allow in new[] { false, true })
        {
            var save = tools.SaveScreenshot("proof.png",image);
            var ask = _events.OfType<ApprovalRequestedEvent>().Last();
            Assert.True(ask.SingleUse);
            Assert.False(File.Exists(path));
            Assert.True(_gate.TryResolve(ask.ApprovalId, allow));
            Assert.Equal(allow, await save);
        }
        Assert.False(await tools.SaveScreenshot("proof.png", image));
        Assert.Equal(image.Png, await File.ReadAllBytesAsync(path));
        Assert.Single(_events.OfType<FileChangeEvent>());
        Assert.Equal(1, tools.DeliverableVersion);
    }

    private sealed class Vision(bool stall) : IChatClient
    {
        public int Calls;
        public List<ChatMessage> Sent = [];
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Sent.AddRange(messages);
            if (stall) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new ChatResponse([new ChatMessage(ChatRole.Assistant, Sent.Last().Text.Contains("close") ? "FAIL" : "PASS")]);
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task AChangedVisionQuestionExplainsWhyTheOriginalFailureIsStillOpen()
    {
        const string svg = """<svg width="32" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="32" height="16"/></svg>""";
        var source = Path.Combine(_root,"view.svg");
        File.WriteAllText(source,svg);
        var request = new TurnRequest("t","u",_root,"look",new CodingLiteMode())
        {
            Vision = new VisionRoute("fake/eyes", () => new Vision(false))
        };
        using var tools = new WorkspaceTools(request,_gate,e =>
        {
            _events.Add(e);
            if (e is ApprovalRequestedEvent a) Assert.True(_gate.TryResolve(a.ApprovalId,true));
            return Task.CompletedTask;
        },default);
        Assert.Contains("FAIL",await tools.ViewImageAsync("view.svg","frame","main","check close button",["view.svg"]));
        File.WriteAllText(source,svg.Replace("32","16"));
        var response = await tools.ViewImageAsync("view.svg","frame","main","bounds",["view.svg"]);
        Assert.Contains("PASS",response);
        Assert.Contains("未消除旧失败",response);
        Assert.Contains("原 v0 checkPaths: view.svg",response);
        Assert.Contains("vision-frame/main/frame · 失败",tools.Checks.Summary);
        Assert.Equal(CommandExecutionStatus.Failed,_events.OfType<ToolCallEvent>().Last(t=>t.Name=="Verification").Status);
    }

    [Fact]
    public async Task VisualEvidenceAlwaysTracksTheActualImageAlongsideDeclaredCode()
    {
        var source = Path.Combine(_root, "view.svg");
        const string svg = """<svg width="32" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="32" height="16"/></svg>""";
        File.WriteAllText(source, svg);
        File.WriteAllText(Path.Combine(_root, "example.cs"), "// code");
        var request = new TurnRequest("t", "u", _root, "look", new CodingLiteMode())
        {
            Vision = new VisionRoute("fake/eyes", () => new Vision(false))
        };
        using var tools = new WorkspaceTools(request, _gate, e =>
        {
            _events.Add(e);
            if (e is ApprovalRequestedEvent ask) Assert.True(_gate.TryResolve(ask.ApprovalId, true));
            return Task.CompletedTask;
        }, default);
        Assert.Contains("PASS", await tools.ViewImageAsync("view.svg", "frame", "main", "bounds", ["example.cs"]));
        Assert.Contains("当前版本通过 1 项", tools.Checks.FinalSummary);
        File.WriteAllText(source, svg.Replace("32", "16"));
        await tools.RecheckAsync();
        Assert.Contains("当前版本通过 0 项", tools.Checks.FinalSummary);
        Assert.Contains("待复测", tools.Checks.FinalSummary);
        Assert.Single(_events.OfType<ToolCallEvent>(), t => t.Name == "InputDrift");
    }

    [Theory]
    [InlineData("default")]
    [InlineData("directory")]
    [InlineData("overflow")]
    public async Task VisualDependencyLimitIncludesTheInspectedFileBeforeConsent(string mode)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "assets"));
        var file = Path.Combine(folder.FullName, "view.svg");
        File.WriteAllText(file, """<svg width="16" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="2" height="2"/></svg>""");
        var paths = mode == "default" ? null : Enumerable.Range(0,16).Select(i => "file" + i).ToArray();
        if (mode == "directory") paths![0] = "assets";
        var client = new Vision(false);
        var request = new TurnRequest("t", "u", _root, "look", new CodingLiteMode())
        {
            Vision = new VisionRoute("fake/eyes", () => client)
        };
        using var tools = new WorkspaceTools(request, _gate, e =>
        {
            _events.Add(e);
            if (e is ApprovalRequestedEvent ask) Assert.True(_gate.TryResolve(ask.ApprovalId, true));
            return Task.CompletedTask;
        }, default);
        var result = await tools.ViewImageAsync("assets/view.svg", "frame", "main", "bounds", paths);
        if (mode == "overflow")
        {
            Assert.Contains("checkPaths", result);
            Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
            Assert.Equal(0, client.Calls);
            Assert.False(tools.Checks.HasCases);
            Assert.Single(_events.OfType<ToolCallEvent>(), t => t.Name == "InspectionSkipped");
            return;
        }
        Assert.Single(_events.OfType<ApprovalRequestedEvent>());
        Assert.Equal(1, client.Calls);
        var check = Assert.Single(_events.OfType<ToolCallEvent>(), t => t.Name == "Verification");
        Assert.Equal(paths, CheckResult.Read(check.Arguments)!.Inputs);
        Assert.Contains("当前版本通过 1 项", tools.Checks.FinalSummary);
        File.Delete(file);
        await tools.RecheckAsync();
        Assert.True(tools.Checks.NeedsReview);
        Assert.Contains("待复测", tools.Checks.FinalSummary);
    }

    [Theory]
    [InlineData("off",0)]
    [InlineData("deny",0)]
    [InlineData("limit",0)]
    [InlineData("timeout",1)]
    [InlineData("allow",2)]
    [InlineData("unavailable",0)]
    public async Task PelicanIsolatedVisualConsent(string mode, int calls)
    {
        File.WriteAllText(Path.Combine(_root,"private.svg"), """<svg width="32" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="32" height="16"/></svg>""");
        var client = new Vision(mode == "timeout");
        var request = new TurnRequest("t","u",_root,"PRIVATE TASK",new CodingLiteMode(),ApprovalPolicy:ApprovalPolicyKind.Bypass)
        {
            Vision = mode == "off" ? null : new VisionRoute("fake/eyes",
                () => mode == "unavailable" ? throw new IOException("secret") : client,
                mode == "timeout" ? 50 : 5000, mode == "limit" ? 1 : 65536)
        };
        using var tools = new WorkspaceTools(request,_gate,e =>
        {
            _events.Add(e);
            if (e is ApprovalRequestedEvent ask)
            {
                Assert.Contains("fake/eyes", ask.Summary);
                Assert.False(_gate.TryResolve(ask.ApprovalId, ApprovalDecision.AcceptForSession));
                Assert.True(_gate.TryResolve(ask.ApprovalId,mode != "deny"));
            }
            return Task.CompletedTask;
        },default);
        if (mode == "allow")
        {
            var rejected = await tools.ViewImageAsync("private.svg",new string('x',273),"window 955x737","check bounds");
            Assert.Contains("visualCheck",rejected);
            Assert.Contains("scope",rejected);
            Assert.Empty(_events.OfType<ApprovalRequestedEvent>());
            Assert.False(tools.Checks.Open);
            Assert.NotNull(tools.LocalPreviewNotice);
        }
        var result = await tools.ViewImageAsync("private.svg","frame","portrait-close-dark","check bounds");
        if (mode == "allow")
        {
            Assert.Contains("FAIL",result);
            Assert.Null(tools.LocalPreviewNotice);
            Assert.True(tools.Checks.NeedsReview);
            Assert.Contains("PASS", await tools.ViewImageAsync("private.svg","frame","desktop-free-light","check bounds"));
            var requests = _events.OfType<ApprovalRequestedEvent>().ToArray();
            Assert.Equal(2,requests.Length);
            Assert.All(requests, a => Assert.True(a.SingleUse && a.Kind == ApprovalKind.SendImage));
            Assert.NotEqual(requests[0].ApprovalId,requests[1].ApprovalId);
            Assert.Equal(requests.Select(a=>a.ApprovalId),_events.OfType<ApprovalResolvedEvent>().Where(a=>a.Accepted).Select(a=>a.ApprovalId));
            Assert.Contains("portrait-close-dark",tools.Checks.Summary);
            Assert.DoesNotContain("desktop-free-light",tools.Checks.Summary);
        }
        else
        {
            Assert.Contains(mode == "off" ? "local geometry only" : "metadata only",result);
            Assert.True(tools.Checks.Open);
            Assert.False(tools.Checks.NeedsReview);
            Assert.DoesNotContain(_events.OfType<ToolCallEvent>(), e => e.Name == "Verification");
            var skipped = Assert.Single(_events.OfType<ToolCallEvent>(), e => e.Name == "InspectionSkipped");
            Assert.Equal(mode switch
            {
                "off" => "NoRoute", "deny" => "Declined", "limit" => "OverBudget",
                "timeout" => "TIMEOUT", _ => "UNAVAILABLE"
            }, skipped.Arguments);
            Assert.Contains("portrait-close-dark",tools.Checks.Summary);
        }
        if (mode == "deny")
        {
            var requestId = Assert.Single(_events.OfType<ApprovalRequestedEvent>()).ApprovalId;
            var rejected = Assert.Single(_events.OfType<ApprovalResolvedEvent>());
            Assert.Equal(requestId,rejected.ApprovalId);
            Assert.False(rejected.Accepted);
        }
        Assert.Equal(calls,client.Calls);
        Assert.All(client.Sent, m =>
        {
            Assert.Single(m.Contents.OfType<DataContent>());
            Assert.DoesNotContain("private",m.Text,StringComparison.OrdinalIgnoreCase);
        });
        Assert.DoesNotContain("base64",string.Join(" ",_events));
        Assert.DoesNotContain("secret",string.Join(" ",_events));
    }
}
