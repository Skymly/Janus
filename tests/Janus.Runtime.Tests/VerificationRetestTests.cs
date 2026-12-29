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
    [InlineData("PASS one\nPASS two\nTOTAL 2", "extra-output", 3, 2, 3)]
    [InlineData("PASS one\nPASS two\nPASS three", "count", 3, 3, 3)]
    [InlineData("PASS one", "count", 1, 1, 0)]
    [InlineData("PASS one\nPASS one", "duplicate", 2, 1, 2)]
    [InlineData("BAD private-value\nPASS two", "invalid", 2, 1, 1)]
    public async Task ManifestReportsActionableCountsWithoutAcceptingPartialEvidence(
        string stdout, string issue, int actual, int valid, int line)
    {
        File.WriteAllText(Path.Combine(_root.FullName,"cases"),stdout);
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),e=> { events.Add(e); return Task.CompletedTask; },default);
        var json = await tools.RunCommandToolAsync(OperatingSystem.IsWindows() ? "type cases" : "cat cases",
            checkId:"suite",scope:"desktop",expectedChecks:2);
        var report = JsonSerializer.Deserialize<JsonElement>(json).GetProperty("manifest");
        Assert.Equal(2,report.GetProperty("expected").GetInt32());
        Assert.Equal(actual,report.GetProperty("actual").GetInt32());
        Assert.Equal(valid,report.GetProperty("valid").GetInt32());
        Assert.Equal(line,report.GetProperty("line").GetInt32());
        Assert.Equal(issue,report.GetProperty("issue").GetString());
        Assert.Contains(issue=="extra-output" ? "stderr" : "expectedChecks",report.GetProperty("fix").GetString());
        var recorded=Assert.Single(events.OfType<ToolCallEvent>(),e=>e.Name=="Verification");
        Assert.DoesNotContain("private-value",recorded.Arguments);
        var recovered=new VerificationLedger();
        recovered.Record(CheckResult.Read(recorded.Arguments)!,replay:true);
        Assert.Contains("预期 2",recovered.FinalSummary);
        Assert.Equal(0,recovered.CurrentPasses);
        Assert.True(recovered.NeedsReview);
        File.WriteAllText(Path.Combine(_root.FullName,"cases"),"PASS one\nPASS two");
        await tools.RunCommandToolAsync(OperatingSystem.IsWindows() ? "type cases" : "cat cases",
            checkId:"suite",scope:"desktop",expectedChecks:2);
        Assert.False(tools.Checks.Open);
        Assert.DoesNotContain("预期 2",tools.Checks.FinalSummary);
    }

    [Fact]
    public void AnExtraFailureSurvivesADeclarationMistakeAndNeedsARealRepair()
    {
        var malformed=CheckResult.Parse("suite","desktop",1,null,1,null,"PASS first\nFAIL callback",true)!;
        Assert.Equal(["callback"],malformed.Failed);
        Assert.Empty(malformed.Passed);
        var ledger=new VerificationLedger();
        ledger.Edited("src");
        ledger.Record(RoundTrip(malformed with { Stamp=Source, Probe=Pass.Probe, Inputs=Pass.Inputs }));
        ledger.Record(Pass with { Basis="v1" });
        Assert.Contains("输入内容未改变",ledger.Summary);
        ledger.Edited("src");
        ledger.Record(Pass with { Version=2, Stamp=Source with { Content=new('F',64) } });
        Assert.False(ledger.Open);
    }

    [Theory]
    [InlineData("~~~")]
    [InlineData("```")]
    public void DeliveryPreservesFencedSourceAndFiltersSurroundingClaims(string fence)
    {
        var source = $"{fence}python\nclass Event(Exception):\n    pass\n{fence}";
        var body = VerificationReply.Compose(source + "\nTests passed.", "unverified", "");
        Assert.Contains(source,body);
        Assert.DoesNotContain("Tests passed",body);
    }

    [Fact]
    public async Task TimeoutOnlyRetainsTerminatedFailureIds()
    {
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),e=> { events.Add(e); return Task.CompletedTask; },default);
        var windows = OperatingSystem.IsWindows();
        var json = await tools.RunProcessAsync(windows ? "powershell.exe" : "sh",
            windows ? ["-NoProfile","-NonInteractive","-Command",
                "[Console]::WriteLine('FAIL x'); [Console]::WriteLine('PASS y'); [Console]::Write('FAIL par'); [Console]::Out.Flush(); Start-Sleep 15"]
                : ["-c","printf 'FAIL x\\nPASS y\\nFAIL par'; sleep 15"],
            timeoutMs:2500,checkId:"suite",scope:"desktop",expectedChecks:3);
        Assert.True(JsonSerializer.Deserialize<JsonElement>(json).GetProperty("timedOut").GetBoolean());
        var check = CheckResult.Read(Assert.Single(events.OfType<ToolCallEvent>(),e=>e.Name=="Verification").Arguments)!;
        Assert.Equal(["x"],check.Failed);
        Assert.Empty(check.Passed);
        Assert.False(check.Complete);
        tools.Checks.Record(Pass with { Version=0, Passed=["y"] });
        Assert.True(tools.Checks.NeedsReview);
    }

    [Fact]
    public void FailureOnDifferentInputsDoesNotEraseOriginalScope()
    {
        var ledger = new VerificationLedger();
        ledger.Edited("src");
        var other = Source with { Scope=new('E',64) };
        var fail = Pass with { Passed=[], Failed=["callback"] };
        ledger.Record(RoundTrip(fail));
        ledger.Record(RoundTrip(fail with { Inputs=["other"], Stamp=other, Compared=[Source] }));
        var retry = Pass with { Inputs=["other"], Stamp=other with { Content=new('F',64) }, Compared=[Source] };
        ledger.Record(RoundTrip(retry));
        Assert.True(ledger.NeedsReview);
        Assert.Contains("未确认原输入有修改",ledger.Summary);
        ledger.Record(RoundTrip(retry with { Compared=[Source with { Content=new('F',64) }] }));
        Assert.False(ledger.Open);
    }

    [Theory]
    [InlineData(512)]
    [InlineData(WorkspaceToolLimits.DefaultCommandOutputChars)]
    public async Task TruncatedManifestKeepsWholeFailuresOnlyAndConvergesOnRetest(int limit)
    {
        var file = Path.Combine(_root.FullName,"cases");
        // A diagnostic precedes two failures. Only "FAIL sec" fits from the last line.
        File.WriteAllText(file, "diagnostic".PadRight(limit-20,'!')+"\nFAIL first\nFAIL secondCase\n");
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),e => { events.Add(e); return Task.CompletedTask; },
            default,limits:WorkspaceToolLimits.Default with { CommandOutputChars=limit });
        Task<string> Run() => tools.RunProcessAsync(OperatingSystem.IsWindows() ? "powershell.exe" : "cat",
            OperatingSystem.IsWindows() ? ["-NoProfile","-NonInteractive","-Command",
                "$b=[IO.File]::ReadAllBytes((Join-Path $PWD 'cases')); [Console]::OpenStandardOutput().Write($b,0,$b.Length)"]
                : ["cases"], checkId:"suite",scope:"desktop",expectedChecks:2,checkPaths:["cases"]);
        var report = JsonSerializer.Deserialize<JsonElement>(await Run());
        Assert.False(report.GetProperty("captureComplete").GetBoolean());
        var ev = Assert.Single(events.OfType<ToolCallEvent>(), e=>e.Name=="Verification");
        Assert.Equal(ev.Output, report.GetProperty("verification").GetString());
        var check = CheckResult.Read(ev.Arguments)!;
        Assert.Equal(["first"],check.Failed);
        Assert.Empty(check.Passed);
        Assert.False(check.Complete);
        File.WriteAllText(file,"PASS first\nPASS secondCase");
        await Run();
        Assert.False(tools.Checks.Open,tools.Checks.Summary);
        Assert.Equal(2,tools.Checks.CurrentPasses);
        var replay = new VerificationLedger();
        foreach (var result in events.OfType<ToolCallEvent>().Where(e=>e.Name=="Verification"))
            replay.Record(CheckResult.Read(result.Arguments)!,replay:true);
        Assert.Equal(tools.Checks.FinalSummary,replay.FinalSummary);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteStdoutWithoutNewlineStillIdentifiesFailure(bool nonzeroExit)
    {
        using var tools = new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),_ => Task.CompletedTask,
            default,limits:WorkspaceToolLimits.Default with { CommandOutputChars=48 });
        var result = await tools.RunScriptAsync(OperatingSystem.IsWindows() ? "powershell" : "sh",
            OperatingSystem.IsWindows()
                ? "[Console]::Write('FAIL secondCase'); " + (nonzeroExit ? "exit 1" : "[Console]::Error.Write('z'*100)")
                : "printf 'FAIL secondCase'; " + (nonzeroExit ? "exit 1" : "printf '%100s' z >&2"),
            checkId:"suite",scope:"desktop",expectedChecks:1);
        var report = JsonSerializer.Deserialize<JsonElement>(result);
        Assert.Equal(nonzeroExit,report.GetProperty("captureComplete").GetBoolean());
        Assert.Equal(nonzeroExit ? 1 : 0,report.GetProperty("exitCode").GetInt32());
        Assert.Contains("suite/desktop/secondCase · 失败",tools.Checks.Summary);
    }

    [Fact]
    public void ReusedVersionNeedsTheExactFailedProbeReferenceForAnotherCorrection()
    {
        var ledger=new VerificationLedger();
        ledger.Edited("src");
        var failed=Pass with { Passed=[],Failed=["callback"],Basis="v1" };
        var changed=Pass with { Probe=CheckResult.ProbeId("corrected-script",null),Basis="v1" };
        ledger.Record(RoundTrip(failed));
        ledger.Record(RoundTrip(changed));
        var hint=ledger.BlockedPasses(changed);
        Assert.Contains("基准已使用",hint);
        var match=System.Text.RegularExpressions.Regex.Match(hint,@"baseline=(v1-[A-F0-9]+)");
        Assert.True(match.Success,hint);
        ledger.Record(changed with { Basis="v1-0000" });
        Assert.True(ledger.Open);
        ledger.Record(changed with { Basis=match.Groups[1].Value, Stamp=Source with { Scope=new('E',64) } });
        Assert.True(ledger.Open);
        ledger.Record(RoundTrip(changed with { Basis=match.Groups[1].Value }),replay:true);
        Assert.False(ledger.Open,ledger.Summary);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "unrelated")]
    public void RepeatingAFailedCorrectionCannotResetItsBaseline(bool replay, string? retryBasis)
    {
        var ledger = new VerificationLedger();
        ledger.Edited("src");
        void Record(CheckResult run) => ledger.Record(replay ? RoundTrip(run) : run, replay);
        var original = Pass with { Passed = [], Failed = ["callback"] };
        var corrected = original with { Probe = CheckResult.ProbeId("test-b",null), Basis = "v1" };
        var next = Pass with { Probe = CheckResult.ProbeId("test-c",null), Basis = "v1" };
        Record(original);
        Record(corrected);
        var hint = ledger.RetestHint(corrected);
        var reference = System.Text.RegularExpressions.Regex.Match(hint, @"baseline=(v1-[A-F0-9]+)");
        Assert.True(reference.Success, hint);
        var retry = corrected with { Basis = retryBasis };
        Record(retry);
        Assert.Equal(hint, ledger.RetestHint(retry));
        Record(next);
        Assert.True(ledger.NeedsReview, ledger.Summary);
        Assert.Contains(reference.Value, ledger.BlockedPasses(next));
        Record(next with { Basis = reference.Groups[1].Value });
        Assert.False(ledger.Open, ledger.Summary);
        Assert.Equal(1, ledger.CurrentPasses);
    }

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
    public void DescribedLinksAndDetachedRunFragmentsDoNotSurviveACompleteReplacement()
    {
        const string old="实现了排序。\n也可以先构建后运行：\n\n**主要文件**\n- [源码](src/app.cs)：旧解释。\n- [帮助](help.md)：仅离线。\n**限制**\n无法访问网络。";
        const string latest="**交付物**\n- [应用](src/app.cs)：新解释。\n**运行方式**\n```sh\nrun --flag\n```\n修改配置后，测试全部通过。";
        var text=VerificationReply.Compose(latest,"功能未核实",old);
        Assert.Equal(2,text.Split("](src/app.cs)").Length);
        Assert.Contains("新解释",text);
        Assert.Contains("[帮助](help.md)：仅离线。",text);
        Assert.Contains("无法访问网络。",text);
        Assert.DoesNotContain("先构建后运行：",text);
        Assert.DoesNotContain("修改配置后。",text);
        Assert.Contains("```sh\nrun --flag\n```",text);
    }

    [Fact]
    public void ReplacementHandoffDoesNotDuplicateCommandsOrLeaveOrphanedVerdicts()
    {
        const string launch="### 运行方式\n```sh\ndotnet run --project Demo\n```";
        const string draft="### 交付物\n[程序](app.cs)\n未验证缩放。\n";
        var text=VerificationReply.Compose("**交付物（不变）**\n[程序](app.cs)\n"+launch+
            "\n### 验证\n`round-trip` 测试通过（示例，未重置前的坐标）。\n自测 31 项已全绿。", "未解决 2 项",
            draft+launch+"\n引擎自测 31/31 通过。");
        Assert.Equal(2,text.Split("dotnet run").Length);
        Assert.Equal(2,text.Split("交付物").Length);
        Assert.Contains("未验证缩放",text);
        Assert.Contains("未解决 2 项",text);
        Assert.DoesNotContain("### 验证",text);
        Assert.DoesNotContain("31/31",text);
        Assert.DoesNotContain("全绿",text);
        Assert.DoesNotContain("round-trip",text);
        Assert.DoesNotContain("坐标）",text);
    }

    [Theory]
    [InlineData("测试通过，执行 `dotnet run` 启动程序。","执行 `dotnet run` 启动程序。")]
    [InlineData("测试通过，修正了序列化丢字段的问题。","修正了序列化丢字段的问题。")]
    [InlineData("测试通过。\n**限制：暂不支持 macOS**","**限制：暂不支持 macOS**")]
    [InlineData("测试通过。\n**[运行说明](README.md)**","**[运行说明](README.md)**")]
    [InlineData("验证通过。\n# 交付\n## 文件\n[代码](App.cs)","# 交付\n## 文件\n[代码](App.cs)")]
    [InlineData("自测 31/31 通过，覆盖初始状态，启动程序需 .NET 11。","启动程序需 .NET 11。")]
    [InlineData("文件已保存。\n**验证结果**\n全部通过。","文件已保存。")]
    public void FilteringVerdictsKeepsIndependentDeliveryFacts(string text,string expected) =>
        Assert.Equal(expected,VerificationReply.Delivery(text));

    [Fact]
    public void RecoveryHandoffUnifiesEquivalentSectionsWithoutDroppingUniqueFilesOrCaveats()
    {
        const string draft = "**文件**\n- [App](App.fs) — 包含 `Mode`\n- [Model](Model.fs) — 数据\n" +
            "- [Demo](Demo.fsproj)38 — 项目\n\n无头规则自测：`demo --test`\n\n**局限**：未验证打印。";
        const string latest = "**相对链接**\n- [App](App.fs) — 界面\n- [Demo](Demo.fsproj) — 项目\n\n" +
            "**无头自测命令**\n```sh\ndemo --test\n```\n\n**剩余限制**\n- 未验证导出。";
        var reply = VerificationReply.Compose(latest, "待复核", draft, review: true);
        foreach (var text in new[] { "](App.fs)", "](Model.fs)", "](Demo.fsproj)", "demo --test", "未验证打印", "未验证导出" })
            Assert.Equal(2, reply.Split(text).Length);
        Assert.DoesNotContain(")38", reply);
        Assert.DoesNotContain("**文件**", reply);
        Assert.DoesNotContain("**局限**", reply);
        Assert.Contains("[App](App.fs) — 界面", reply);
    }

    [Fact]
    public void ReplacementKeepsUniqueFactsAndRestrictionsFromDraft()
    {
        const string draft = "### 交付物\n支持自动保存。\n只支持 Windows。\n[程序](app.cs)\n运行：`old`";
        const string latest = "**交付物（不变）**\n[程序](app.cs)\n运行：`new`";
        var reply = VerificationReply.Compose(latest,"未核实",draft);
        Assert.Contains("支持自动保存。",reply);
        Assert.Contains("只支持 Windows。",reply);
        Assert.DoesNotContain("`old`",reply);
        Assert.Contains(latest,reply);
        Assert.Equal(2,reply.Split("交付物").Length);
        Assert.Equal(2,reply.Split("[程序]").Length);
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
