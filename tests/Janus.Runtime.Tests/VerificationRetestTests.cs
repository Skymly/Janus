using System.Text.Json;

namespace Janus.Runtime.Tests;

public sealed class VerificationRetestTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-retest-");
    public void Dispose() => _root.Delete(true);

    private static CheckResult RoundTrip(CheckResult result) =>
        Assert.IsType<CheckResult>(CheckResult.Read(JsonSerializer.Serialize(result)));

    private static readonly InputStamp Source = new(new('A',64),new('B',64),new('C',64),new('D',64));
    private static readonly CheckResult Pass = new("suite","desktop",1,["callback"],[],true,
        Inputs:["src"], Stamp:Source, Probe:CheckResult.ProbeId("run-test",null));

    [Theory]
    [InlineData("src/view.cs", "source", false)]
    [InlineData("unrelated.cs", "source", true)]
    [InlineData("README.md", "source", true)]
    [InlineData("src/view.cs", "other-root", true)]
    [InlineData("src/view.cs", "other-probe", true)]
    [InlineData("src/view.cs", "unsafe", true)]
    [InlineData("src/view.cs", "private", true)]
    [InlineData("src/view.cs", "access", true)]
    [InlineData("src/view.cs", "interrupted", true)]
    [InlineData("src/view.cs", "unstable", true)]
    [InlineData("src/view.cs", "missing", true)]
    [InlineData("src/view.cs", "other-case", true)]
    public void MigrationNeedsAStableRetestOfTheSameCaseAfterAnAppliedRepair(string edit,string kind,bool review)
    {
        var ledger = new VerificationLedger();
        var failure = Pass with { Version=0, Passed=[], Failed=["callback"], Complete=false, Stamp=null,
            WorkspaceId=Source.Workspace, Inputs=["bin"], InputIssue="输入无法安全核对，请缩小 checkPaths",
            Problem=kind switch
            {
                "unsafe"=>InputProblem.Unsafe, "unstable"=>InputProblem.Changed,
                "private"=>InputProblem.Private, "access"=>InputProblem.Access, _=>InputProblem.Bytes
            } };
        ledger.Record(RoundTrip(failure));
        Assert.Contains("未解决 1 项",ledger.Summary);
        ledger.Edited(edit);
        var test = kind switch
        {
            "other-probe" => Pass with { Probe=CheckResult.ProbeId("echo PASS callback",null) },
            "other-root" => Pass with { Stamp=Source with { Workspace=new('E',64) }, Basis="revised" },
            "interrupted" => Pass with { Complete=false, Passed=[] },
            "other-case" => Pass with { Passed=["another"] },
            "missing" => Pass with { Stamp=null },
            _ => Pass
        };
        ledger.Record(RoundTrip(test));
        Assert.Equal(review,ledger.Open);
        if (review) Assert.Contains("desktop/callback · 失败", ledger.Summary);
        if (kind=="other-probe")
        {
            Assert.Contains("原 v0 checkPaths: bin",ledger.Summary);
            Assert.Contains("本次: src",ledger.Summary);
            Assert.Contains("原检查命令",ledger.BlockedPasses(test));
        }
    }

    [Fact]
    public void DriftDiscardsPositivePointerClaimsButKeepsTheCallbackFailureOnReplay()
    {
        var run = CheckResult.Parse("flow","window",3,null,0,null,
            "POINT:PASS target\nSTATE:PASS busy\nSTATE:FAIL previous",true,desktop:true)!;
        var after = Source with { Content=new string('F',64) };
        var lost = run.Bind(new(Source,Source.Workspace,null),new(after,after.Workspace,null));
        var ledger = new VerificationLedger();
        ledger.Record(RoundTrip(lost),replay:true);
        Assert.Equal(0,ledger.CurrentPasses);
        Assert.Contains("flow/window/previous · 失败",ledger.FinalSummary);
        Assert.Contains("输入变化",ledger.FinalSummary);
    }

    [Fact]
    public void OneSidedSamplingTimeoutExplainsTheLimitButCannotAuthorizeMigration()
    {
        var ledger = new VerificationLedger();
        var failure = Pass with { Version=0, Passed=[], Failed=["callback"], Stamp=null };
        var unstable = failure.Bind(new(Source,Source.Workspace,null),new(null,Source.Workspace,InputProblem.Time));
        ledger.Record(RoundTrip(unstable));
        ledger.Edited("src/view.cs");
        ledger.Record(Pass);
        Assert.True(ledger.NeedsReview);
        Assert.Contains("采样超过 1.5 秒",ledger.Summary);
        Assert.Contains("执行前后采样状态不一致",ledger.Summary);
        Assert.Contains("未消除旧失败",ledger.Summary);
    }

    [Fact]
    public async Task InferredLiteralIdCanRetestAcrossScopesOnlyAfterOriginalInputsChange()
    {
        var dir = _root.CreateSubdirectory("src");
        var path = Path.Combine(dir.FullName,"value");
        await File.WriteAllTextAsync(path,"before");
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),_=>Task.CompletedTask,default);
        var command = OperatingSystem.IsWindows() ? @"type src\value" : "cat src/value";
        Task<string> Check(string input) =>
            tools.RunCommandToolAsync(command,expectedStdout:"fixed",checkPaths:[input]);
        await Check("src");
        Assert.True(tools.Checks.NeedsReview);
        await File.WriteAllTextAsync(path,"fixed");
        await Check("src/value");
        Assert.False(tools.Checks.NeedsReview,tools.Checks.Summary);
        Assert.Contains("当前版本通过 1 项",tools.Checks.FinalSummary);
    }

    [Fact]
    public void ChangedProbeCannotReplaceAnExistingFailureViaAnIntermediateFailure()
    {
        var ledger = new VerificationLedger();
        var failed = Pass with { Version=0, Passed=[], Failed=["callback"] };
        ledger.Record(failed);
        var other = CheckResult.ProbeId("other-test", null);
        ledger.Record(failed with { Probe=other });
        ledger.Edited("src/view.cs");
        var repaired = Pass with { Stamp=Source with { Content=new('F',64) } };
        ledger.Record(repaired with { Probe=other });
        Assert.True(ledger.NeedsReview);
        Assert.Contains("原检查命令",ledger.Summary);
        ledger.Record(repaired);
        Assert.False(ledger.NeedsReview);
    }

    [Fact]
    public async Task ScopeChangeComparesOriginalInputsBeforeAndAfterAndReplaysTheDecision()
    {
        var dir = _root.CreateSubdirectory("src");
        var path = Path.Combine(dir.FullName,"manifest");
        await File.WriteAllTextAsync(path,"FAIL callback");
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass), new ApprovalGate(),e=> { events.Add(e); return Task.CompletedTask; }, default);
        var command = OperatingSystem.IsWindows() ? @"type src\manifest" : "cat src/manifest";
        Task<string> Run(string input,string? alternate=null) => tools.RunCommandToolAsync(alternate ?? command,
            checkId:"suite",scope:"desktop",expectedChecks:1,checkPaths:[input]);
        await Run("src");
        var fake = await Run("src/manifest","echo PASS callback");
        using var report = JsonDocument.Parse(fake);
        Assert.Contains("未消除旧失败",report.RootElement.GetProperty("verification").GetString());
        Assert.True(tools.Checks.Open);
        await File.WriteAllTextAsync(path,"PASS callback");
        await Run("src/manifest");
        Assert.False(tools.Checks.Open);
        var replay = new VerificationLedger();
        var records = events.OfType<ToolCallEvent>().Where(t=>t.Name=="Verification")
            .Select(t=>CheckResult.Read(t.Arguments)!).ToArray();
        Assert.Equal(3,records.Length);
        Assert.Single(records.Last().Compared!);
        foreach (var record in records) replay.Record(record,replay:true);
        Assert.Equal(tools.Checks.FinalSummary,replay.FinalSummary);
    }

    [Fact]
    public async Task RemindersFollowIndividualCasesAndContentEvenAfterARevert()
    {
        var dir = _root.CreateSubdirectory("src");
        var path = Path.Combine(dir.FullName,"view.cs");
        var ledger = new VerificationLedger();
        async Task<InputStamp> Write(string text)
        {
            await File.WriteAllTextAsync(path,text);
            var pass = new VerificationInputs(_root.FullName,default);
            await ledger.RefreshPendingAsync(pass);
            return (await pass.CaptureAsync(["src"]))!;
        }
        var original = await Write("A");
        var failure = Pass with { Stamp=original, Version=0,Passed=[],Failed=["first"] };
        ledger.Record(failure);
        Assert.Equal("suite/desktop/first",ledger.TakeVerificationReminder());
        ledger.Record(failure with { Failed=["second","first"] });
        ledger.Record(Pass with { Scope="independent", Version=0, Inputs=["another"] });
        Assert.Equal("suite/desktop/second",ledger.TakeVerificationReminder());
        ledger.Edited("README.md");
        Assert.Null(ledger.TakeVerificationReminder());
        ledger.Edited("src/view.cs");
        await Write("B");
        Assert.NotNull(ledger.TakeVerificationReminder());
        ledger.Edited("src/view.cs");
        await Write("A");
        Assert.Null(ledger.TakeVerificationReminder());
    }

    [Fact]
    public async Task ReconciliationExplainsWhyAPreviouslyMeasuredDependencyCannotBeChecked()
    {
        var path = Path.Combine(_root.FullName,"library");
        await File.WriteAllTextAsync(path,"small");
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode()),
            new ApprovalGate(),e => { events.Add(e); return Task.CompletedTask; },default);
        var sample = await new VerificationInputs(_root.FullName,default).CaptureAsync(["library"]);
        Assert.NotNull(sample);
        tools.Checks.Record(Pass with { Version=0,Inputs=["library"],Stamp=sample });
        using (var stream = File.Create(path)) stream.SetLength(33*1024*1024);
        await tools.RecheckAsync();
        var drift = Assert.Single(events.OfType<ToolCallEvent>(),e=>e.Name=="InputDrift");
        Assert.Contains("32 MiB",drift.Output);
        Assert.Contains("checkPaths: library",tools.Checks.Summary);
        Assert.Contains("32 MiB",tools.Checks.Summary);
        Assert.True(tools.Checks.NeedsReview);
    }

    [Theory]
    [InlineData("coordinates")]
    [InlineData("assertion")]
    [InlineData("environment")]
    [InlineData("drift")]
    [InlineData("unknown-run")]
    [InlineData("wrong-baseline")]
    public async Task OnlyStablePointerCorrectionsCanReuseTheNamedDesktopRun(string scenario)
    {
        var project = Path.Combine(_root.FullName,"App.csproj");
        File.WriteAllText(project,"<Project />");
        var events = new List<RuntimeEvent>();
        var launches = 0;
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass), new ApprovalGate(),e=> { events.Add(e); return Task.CompletedTask; },default)
        {
            // Substitute only the build and window process. The desktop journey exercises real input.
            StartProcess = start =>
            {
                var command = ++launches == 1 ? "echo FAIL callback" : "echo PASS callback";
                if (OperatingSystem.IsWindows()) start.Arguments = "/d /c " + command;
                else start.ArgumentList[1] = command;
                return System.Diagnostics.Process.Start(start);
            }
        };
        Task<string> Run(int y, string assertion, string version) =>
            tools.RunAvaloniaCheckAsync("App.csproj","net11.0",version,
                $"ClickControl(w.Board, 30, {y});\nCheck(\"callback\",{assertion});",
                "app","desktop",1,["App.csproj"]);
        await Run(100,"w.Count == 1","12.1.6");
        var report = await Run(38, scenario == "assertion" ? "true" : "w.Count == 1",
            scenario == "environment" ? "12.1.5" : "12.1.6");
        var hint = JsonSerializer.Deserialize<JsonElement>(report).GetProperty("verification").GetString()!;
        Assert.Contains("未消除旧失败", hint);
        Assert.True(tools.Checks.NeedsReview);
        if (scenario is "assertion" or "environment")
        {
            Assert.DoesNotContain("ConfirmCheckBaseline", hint);
            return;
        }
        var runId = System.Text.RegularExpressions.Regex.Match(hint, @"op:[0-9a-f]{32}").Value;
        Assert.NotEmpty(runId);
        if (scenario == "drift") File.AppendAllText(project, " ");
        await tools.ConfirmCheckBaselineAsync(scenario == "unknown-run" ? "op:other" : runId,
            scenario == "wrong-baseline" ? "v5" : "v0");
        Assert.Equal(2, launches);
        Assert.Equal(scenario != "coordinates", tools.Checks.NeedsReview);
        var replay = new VerificationLedger();
        foreach (var check in events.OfType<ToolCallEvent>().Where(t => t.Name == "Verification"))
            replay.Record(CheckResult.Read(check.Arguments)!, replay:true);
        Assert.Equal(tools.Checks.FinalSummary,replay.FinalSummary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopChecksRespectBothWriteAndCommandApproval(bool allowWrite)
    {
        await File.WriteAllTextAsync(Path.Combine(_root.FullName,"App.csproj"),"<Project />");
        var approvals = new ApprovalGate();
        var requests = new List<ApprovalKind>();
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode()),
            approvals,e =>
            {
                if (e is ApprovalRequestedEvent a)
                {
                    requests.Add(a.Kind);
                    Assert.True(approvals.TryResolve(a.ApprovalId,allowWrite && a.Kind==ApprovalKind.WriteFile));
                }
                return Task.CompletedTask;
            },default) { StartProcess = _ => throw new InvalidOperationException("Unexpected launch") };
        var result = await tools.RunAvaloniaCheckAsync("App.csproj","net11.0","12.1.6","Check(\"test\",true);",
            "app","desktop",1,["source.cs"]);
        Assert.Contains("declined",result,StringComparison.OrdinalIgnoreCase);
        Assert.Equal(allowWrite ? new[]{ApprovalKind.WriteFile,ApprovalKind.RunCommand} : [ApprovalKind.WriteFile], requests);
        Assert.True(tools.Checks.NeedsReview);
        Assert.False(tools.HasProcess);
        Assert.Single(_root.GetFileSystemInfos());
    }

    [Fact]
    public void RenewedHandoffRetainsFencesAndUsesTheCorrectedLaunchCommand()
    {
        var prior = "生成演示程序。\n```sh\ndotnet build\n```\n启动：`old`\n[文件](app.cs)";
        var text = VerificationReply.Compose("启动：`new`\n[文件](app.cs)", "未核实",prior);
        Assert.Contains("生成演示程序。\n```sh\ndotnet build\n```",text);
        Assert.DoesNotContain("`old`",text);
        Assert.Contains("启动：`new`",text);
        Assert.Equal(2,text.Split("[文件]").Length);
    }

    [Fact]
    public void UpdatedLaunchDoesNotDiscardAnAdjacentLinkOrKeepTheSupersededCommand()
    {
        const string earlier = "实现了导入。\n**启动方式**：\n```sh\ndotnet run --project Old\n```\n[使用说明](README.md)\n离线环境未验证。";
        const string current = "运行：`dotnet run --project New`";
        var text = VerificationReply.Compose(current,"尚未核实",earlier);
        Assert.DoesNotContain("Old",text);
        Assert.DoesNotContain("```",text);
        Assert.Contains("实现了导入。",text);
        Assert.Contains("[使用说明](README.md)",text);
        Assert.Contains("离线环境未验证。",text);
        Assert.Contains(current,text);
        Assert.True(text.IndexOf(current,StringComparison.Ordinal) < text.IndexOf("Janus 验证状态",StringComparison.Ordinal));
        var inline = VerificationReply.KeepHandoff(current,"启动：`old`。详见[使用说明](README.md)。键盘尚未验证。");
        Assert.DoesNotContain("`old`",inline);
        Assert.Contains("详见[使用说明](README.md)。键盘尚未验证。",inline);
    }

    [Fact]
    public void EmptyLaunchHeadingCannotReplaceInstructionsAndFencedCommandsKeepTheirArguments()
    {
        const string earlier = "实现了导入。\n启动：`dotnet run --project App`\n[使用说明](README.md)";
        var text = VerificationReply.Compose("更新了示例。\n启动：全部通过。","尚未核实",earlier);
        Assert.Contains("`dotnet run --project App`",text);
        Assert.DoesNotContain("全部通过",text);
        const string fenced = "启动：\n```sh\ndotnet run --project App -- --mode pass\n```";
        var body = VerificationReply.Delivery(fenced + "\n全部测试通过。");
        Assert.Equal(fenced,body);
    }

    [Fact]
    public void BoardAcknowledgementsDoNotHideNewDiagnosticsOrRepeatThePlan()
    {
        var progress = new ProgressMessages();
        Assert.Null(progress.Filter("任务板已确认：t5 进行中，t1–t4 已完成。", 1));
        Assert.Equal("正在复测窗口交互。", progress.Filter("任务板状态已同步。正在复测窗口交互。", 1));
        Assert.Null(progress.Filter("任务板已确认在案；现在复测窗口交互。", 1));
        Assert.Contains("FS0556", progress.Filter("任务板已确认：t5 进行中，构建失败 FS0556。", 1));
    }

    [Fact]
    public void RepeatedRetestPlanKeepsTheNewActionInTheSameMessage()
    {
        var progress = new ProgressMessages();
        const string first = "复核未刷新项：不重启窗口、不重新构建，仅以现有产物重跑导入自测，并读取进程状态。";
        const string again = "收到复核要求：不重建、不重启窗口，仅用现有产物复跑导入自测，确认导入用例的最新状态。";
        Assert.Equal(first,progress.Filter(first,1));
        Assert.Equal("确认导入用例的最新状态。",progress.Filter(again,1));
        Assert.Null(progress.Filter(again,1));
        const string finding = "导入失败：不重建、不重启窗口，仅用现有产物复跑导入自测，确认导入用例的最新状态。";
        Assert.Equal(finding,progress.Filter(finding,1));
        Assert.Equal(again,progress.Filter(again,2));
    }

    [Fact]
    public void MixedProgressOnlyDropsKnownIntentAndNeverConsumesPathsOrResults()
    {
        var progress = new ProgressMessages();
        Assert.Equal("I will verify input.",progress.Filter("I will verify input.",0));
        Assert.Null(progress.Filter("Checking input now.",0));
        Assert.Equal("Build succeeded.",progress.Filter("Build succeeded, now recheck input.",0));
        Assert.Equal("Now verify focus.",progress.Filter("Now verify focus.",0));
        foreach (var fact in new[] { "Checking input --mode fast", "Verify input /tmp/new.csv:42", "Build failed, blocked on 2 files.",
            "复测失败，需授权。", "改用键盘检查交互。", "检查缩放 1.25x。", "重新验证后发现状态未更新。" })
            Assert.Equal(fact,progress.Filter(fact,0));
        progress.Reset();
        Assert.NotNull(progress.Filter("Checking input now.",0));
    }

    [Fact]
    public void AnnouncementsPreserveNewSubjectsFindingsAndRevisions()
    {
        var progress = new ProgressMessages();
        Assert.NotNull(progress.Filter("正在复测导入、导出并做最后的启动冒烟。",1));
        Assert.Null(progress.Filter("现在复测导出三项并复启窗口冒烟，之后即可收尾。",1));
        Assert.NotNull(progress.Filter("现在复测打印并复启窗口冒烟，之后即可收尾。",1));
        Assert.NotNull(progress.Filter("导出有错误，正在复测。",1));
        Assert.NotNull(progress.Filter("运行：`dotnet run`，复测导入。",1));
        Assert.NotNull(progress.Filter("现在复测导出并复启窗口冒烟，之后即可收尾。",2));
        progress.Reset();
        Assert.NotNull(progress.Filter("现在复测导出并复启窗口冒烟，之后即可收尾。",2));
    }
}
