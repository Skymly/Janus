using System.Text.Json;

namespace Janus.Runtime.Tests;

public sealed class EvidenceChainTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-chain-");
    private readonly List<RuntimeEvent> _events = [];
    private WorkspaceTools Tools() => new(new("t","u",_root.FullName,"check",new CodingLiteMode(),
        ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),e=> { _events.Add(e); return Task.CompletedTask; },default);
    public void Dispose() => _root.Delete(true);
    private void Put(string path,string text) => File.WriteAllText(Path.Combine(_root.FullName,path),text);
    private static string ReadCases => OperatingSystem.IsWindows() ? "type cases" : "cat cases";
    private CheckResult Last => CheckResult.Read(_events.OfType<ToolCallEvent>().Last(e=>e.Name=="Verification").Arguments)!;

    [Fact]
    public async Task DirectRetestCannotRunAnOldBinaryAgainstEditedTestSources()
    {
        var approvals=new ApprovalGate();
        var accept=false;
        using var tools=new WorkspaceTools(new("t","u",_root.FullName,"test",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),approvals,e=>
        {
            _events.Add(e);
            if (e is ApprovalRequestedEvent prompt) approvals.TryResolve(prompt.ApprovalId,accept);
            return Task.CompletedTask;
        },default);
        Put("Probe.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        Put("Logic.cs","static class Logic { public const int Count=2; }");
        void Test(int expected) => Put("Probe.cs",$"System.Console.WriteLine(Logic.Count=={expected} ? \"PASS total\" : \"FAIL total\");");
        Test(1);
        const string dll="bin/Debug/net11.0/Probe.dll";
        Task<string> Build()=>tools.RunProcessAsync("dotnet",["build","Probe.csproj"],build:true,artifact:dll,
            checkId:"compile",scope:"checks",checkPaths:["Probe.cs","Logic.cs"]);
        Task<string> Run(string id="probe")=>tools.RunProcessAsync("dotnet",["./"+dll],checkId:id,scope:"unit",
            expectedChecks:1,checkPaths:["Probe.cs","Logic.cs"],checkRoles:["test","product"]);
        await Build();
        Assert.NotNull(Last.Build?.Output);
        await Run();
        var failure=Last;
        Assert.Equal(["total"],failure.Failed);
        Test(2);
        var launches=_events.OfType<CommandExecutionEvent>().Count(e=>e.Status==CommandExecutionStatus.Running);
        var approvalsBefore=_events.OfType<ApprovalEvaluatedEvent>().Count();
        Assert.Contains("rebuild",await Run());
        Assert.Equal(launches,_events.OfType<CommandExecutionEvent>().Count(e=>e.Status==CommandExecutionStatus.Running));
        Assert.Equal(approvalsBefore,_events.OfType<ApprovalEvaluatedEvent>().Count());
        Assert.Equal(failure.Run,Last.Run);
        await Build();
        Assert.Contains("probe/unit",await Run("alias"));
        Assert.True(tools.Checks.NeedsReview);
        Assert.Equal(1,tools.Checks.CurrentPasses);
        await Run();
        Assert.Contains("仅测试修订",tools.Checks.Summary);
        await tools.ConfirmCheckRevisionAsync("probe","unit",failure.Run!,"total",Last.Run!,"total","weakened assertion");
        Assert.True(tools.Checks.NeedsReview);
        accept=true;
        await tools.ConfirmCheckRevisionAsync("probe","unit",failure.Run!,"total",Last.Run!,"total","corrected expected count");
        Assert.False(tools.Checks.NeedsReview,tools.Checks.FinalSummary);
        Assert.Equal(2,tools.Checks.CurrentPasses);
        Put(dll,"replacement");
        await tools.RecheckAsync();
        Assert.Equal(0,tools.Checks.CurrentPasses);
        Assert.Contains("rebuild",await Run());
    }

    [Fact]
    public async Task UnregisteredWorkspaceDllCannotClaimSourceVerification()
    {
        Put("app.cs","System.Console.WriteLine(42);");
        Put("app.dll","unregistered");
        using var tools=Tools();
        var result=await tools.RunProcessAsync("dotnet",["exec","app.dll"],expectedStdout:"42",
            checkId:"job",scope:"run",checkPaths:["app.cs"]);
        Assert.Contains("artifact",result);
        Assert.DoesNotContain(_events,e=>e is CommandExecutionEvent { Status: CommandExecutionStatus.Running });
        Assert.False(tools.HasProcess);
        Assert.True(tools.Checks.NeedsReview);
        Assert.Equal(0,tools.Checks.CurrentPasses);
    }

    [Fact]
    public async Task FailedAliasCannotLeaveTheSameTargetGreenOrDuplicateItsFailure()
    {
        using var tools=Tools();
        Put("cases","PASS start\nPASS finish");
        Task<string> Run(string id)=>tools.RunCommandToolAsync(ReadCases,checkId:id,scope:"flow",
            expectedChecks:2,checkPaths:["cases"]);
        await Run("original");
        Put("cases","PASS start\nFAIL finish");
        Assert.Contains("original/flow",await Run("alias"));
        await Run("another");
        Assert.Contains("original/flow/finish · 失败",tools.Checks.FinalSummary);
        Assert.Equal(1,tools.Checks.CurrentPasses);
        Assert.Contains("未解决 1 项",tools.Checks.FinalSummary);
        Put("cases","PASS start\nPASS finish");
        using var alias=JsonDocument.Parse(await Run("alias"));
        Assert.Equal(2,alias.RootElement.GetProperty("observed").GetInt32());
        Assert.Equal(0,alias.RootElement.GetProperty("accepted").GetInt32());
        Assert.True(tools.Checks.NeedsReview);
        await Run("original");
        Assert.False(tools.Checks.NeedsReview,tools.Checks.FinalSummary);
        Assert.Equal(2,tools.Checks.CurrentPasses);
        var replay=new VerificationLedger();
        foreach (var item in _events.OfType<ToolCallEvent>().Where(e=>e.Name=="Verification"))
            replay.Record(CheckResult.Read(item.Arguments)!,replay:true);
        Assert.Equal(tools.Checks.FinalSummary,replay.FinalSummary);
    }

    [Fact]
    public async Task DeletedDeclaredTestCannotBeReplacedByAWeakerManifest()
    {
        using var tools=Tools();
        Put("test","assert actual == expected");
        Put("cases","FAIL first\nPASS second");
        Task<string> Run(int count)=>tools.RunCommandToolAsync(ReadCases,checkId:"suite",scope:"unit",
            expectedChecks:count,checkPaths:["test","cases"],checkRoles:["test","fixture"]);
        await Run(2);
        var original=Last;
        File.Delete(Path.Combine(_root.FullName,"test"));
        Put("cases","PASS first");
        await Run(1);
        var retest=Last;
        Assert.Contains("未确认",await tools.ConfirmCheckRevisionAsync("suite","unit",original.Run!,"first",retest.Run!,"first","corrected"));
        Assert.Contains("suite/unit/first · 失败",tools.Checks.FinalSummary);
        Assert.Equal(0,tools.Checks.CurrentPasses);
    }

    [Fact]
    public async Task InvalidOutputKeepsObservedIdsAndPrioritizesExecution()
    {
        using var tools=Tools();
        await tools.DeclareBehaviorAsync(new("all","other","queue","q","set",null,null,["a","b","c"]));
        Put("cases","PASS a\nFAIL b\nPASS c\nsummary");
        await tools.RunCommandToolAsync(ReadCases,checkId:"q",scope:"set",expectedChecks:3);
        Assert.Equal(0,tools.Checks.CurrentPasses);
        Assert.Equal(["b"],Last.Failed);
        Assert.DoesNotContain("未找到断言",tools.Checks.Coverage);
        Assert.Contains("已观察 3",tools.Checks.Coverage);
        Assert.False(tools.Checks.MissingLinks);
        var restored=new VerificationLedger();
        restored.Record(Last,true);
        Assert.Equal(tools.Checks.Summary,restored.Summary);
        Put("cases","PASS a\nFAIL b\nPASS c");
        await tools.RunCommandToolAsync(ReadCases,checkId:"q",scope:"set",expectedChecks:3);
        Assert.Contains("失败",tools.Checks.Coverage);
        Assert.DoesNotContain("输出无效",tools.Checks.Coverage);
        await tools.RunProcessAsync("missing-"+Guid.NewGuid().ToString("N"),[],checkId:"q",scope:"set",expectedChecks:3);
        Assert.Contains("未启动",tools.Checks.Coverage);
        Assert.False(tools.Checks.MissingLinks);
    }

    [Fact]
    public async Task DroppedDependencyCannotEraseThreeFailures()
    {
        using var tools=Tools();
        Put("implementation","broken");
        Put("fixture","three");
        Put("cases","FAIL one\nFAIL two\nFAIL three");
        Task<string> Run(bool narrow,string? basis=null) => tools.RunCommandToolAsync(ReadCases,
            checkId:"queue",scope:"finite",expectedChecks:3,baseline:basis,
            checkPaths:narrow ? ["implementation","cases"] : ["implementation","cases","fixture"]);
        await Run(false);
        Put("cases","PASS one\nPASS next\nPASS last");
        await Run(true);
        await Run(true,"v0");
        Assert.Contains("未解决 3 项",tools.Checks.Summary);
        Assert.Contains("fixture",tools.Checks.Summary);
        Assert.Contains("two",tools.Checks.Summary);
        Assert.Contains("three",tools.Checks.Summary);
    }

    [Theory]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(true,false)]
    public async Task MeasuredChangesNeedOneFreshRevisionPerCase(bool product,bool tests)
    {
        using var tools=Tools();
        Put("component","bad");
        Put("checks","old");
        Put("cases","FAIL one\nFAIL two");
        Task<string> Run() => tools.RunCommandToolAsync(ReadCases,checkId:"queue",scope:"finite",expectedChecks:2,
            checkPaths:["component","checks"],checkRoles:["product","test"]);
        await Run();
        var failure=Last;
        if (product) Put("component","good");
        if (tests) Put("checks","changed");
        Put("cases",tests ? "PASS one\nPASS renamed" : "PASS one\nPASS two");
        await Run();
        var retest=Last;
        Assert.Equal(tests,tools.Checks.NeedsReview);
        if (tests)
        {
            Assert.Contains(product ? "同时变化" : "仅测试修订",tools.Checks.Summary);
            async Task<string> Confirm(string reference,string oldName,string newName) =>
                await tools.ConfirmCheckRevisionAsync("queue","finite",reference,oldName,retest.Run!,newName,"corrected independent expected data");
            Assert.Contains("failure="+failure.Run,await Confirm("other","two","renamed"));
            Put("checks","external change");
            Assert.Contains("输入已变化",await Confirm(failure.Run!,"one","one"));
            Put("checks","changed");
            await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Confirm(failure.Run!,"one","one")));
            Assert.True(tools.Checks.NeedsReview);
            await Confirm(failure.Run!,"two","renamed");
            var replay=new VerificationLedger();
            replay.Record(failure,true);
            replay.Record(retest,true);
            var links=_events.OfType<ToolCallEvent>().Where(e=>e.Name=="Revision").ToList();
            Assert.Equal(2,links.Count);
            foreach (var e in links)
            {
                var link=JsonSerializer.Deserialize<CheckRevision>(e.Arguments)!;
                Assert.True(replay.ConfirmRevision(link));
                Assert.False(replay.ConfirmRevision(link));
            }
            Assert.Equal(tools.Checks.FinalSummary,replay.FinalSummary);
        }
        else Assert.Contains("仅声明的实现输入变化",tools.Checks.FinalSummary);
        Assert.Equal(2,tools.Checks.CurrentPasses);
        Assert.False(tools.Checks.NeedsReview);
    }

    [Fact]
    public async Task VerificationConflictNamesTheActualFailureAndKeepsTheRequiredObservation()
    {
        using var tools=Tools();
        await tools.TaskCreateAsync("验证对局","verify");
        tools.Checks.Record(new CheckResult("game","ui",0,[],["blackReply"],true));
        var binding = new Acceptance("move","interaction","reply","game","ui","blackReply",null,null,"settled","Board","RoundText");
        await tools.DeclareBehaviorAsync(binding);
        var conflict=await tools.TaskUpdateAsync("verify","completed");
        Assert.Contains("game/ui/blackReply",conflict);
        Assert.Contains("功能检查失败",conflict);
        Assert.Contains("status=blocked",conflict);
        Assert.Contains("new id",await tools.DeclareBehaviorAsync(binding with { Observe="Turn" }));
        var error=DesktopAction.Error("App","Window",[new("move","Board","Turn","Red",Signal:"Turn",Until:"Red")]);
        Assert.Contains("actions[0].signal",error);
        Assert.Contains("observe",error);
        Assert.Contains("until",error);
    }

    [Fact]
    public async Task PrintedTagsCannotVerifyInputEffects()
    {
        using var tools=Tools();
        Put("cases","PASS select\nPASS compute");
        await tools.RunCommandToolAsync(ReadCases,checkId:"q",scope:"set",expectedChecks:2);
        await tools.DeclareBehaviorAsync(new("flow","interaction","run twice","q","set",null,null,["select","compute"]));
        Assert.Contains("业务效果未核实",tools.Checks.Coverage);
        Assert.Equal("review", tools.Checks.DeliveryState);
        Assert.Contains("flow", tools.Checks.TakeVerificationReminder());
        Assert.Null(tools.Checks.TakeVerificationReminder());
    }

    [Theory]
    [InlineData("running 0|running 1|paused 1|running 2|done 3|done 3","done",0,true)]
    [InlineData("running 0|running 1|running 1|running 1","done",4,false)]
    [InlineData("running 0|paused 1|paused 2","done",2,false)]
    [InlineData("running 0|paused 0|running 0|running 0","done",4,false)]
    [InlineData("running 0|running 1|cancelled 1|cancelled 2","cancelled",4,false)]
    [InlineData("running 0|running 1|cancelled 1|cancelled 1","cancelled",0,true)]
    [InlineData("running 0|running 1|running 2","done",0,false)]
    [InlineData("running 0|running 1|running 2","running",0,true)]
    [InlineData("running 0|heartbeat 0|heartbeat 0","heartbeat",0,true)]
    public async Task BoundedQueueReportsFirstViolationOrUnknown(string trace,string end,int violation,bool success)
    {
        Put("trace",trace.Replace('|','\n'));
        using var tools=Tools();
        await tools.RunProcessAsync(OperatingSystem.IsWindows() ? "cmd.exe":"cat",
            OperatingSystem.IsWindows()? ["/d","/c","type trace"]:["trace"],checkId:"sample",scope:"queue",
            checkPaths:["trace"],progress:new("work",end,1,3));
        Assert.Equal(success?1:0,tools.Checks.CurrentPasses);
        Assert.Equal(violation,Last.Deviation);
        Assert.Equal(violation>0,Last.Failed.Length==1);
        Assert.Equal(!success && violation==0,Last.Unobserved?.Length==1);
    }

    [Fact]
    public async Task DirectBuildRegistersARealTarget()
    {
        using var tools=Tools();
        Put("空间 demo.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        Put("Source.cs","#warning controlled\npublic class Value {}");
        var report=await tools.RunProcessAsync("dotnet",["build","空间 demo.csproj","--nologo","-c","Release"],
            checkId:"compile",scope:"release",checkPaths:["Source.cs"],build:true,artifact:"bin/Release/net11.0/空间 demo.dll");
        Assert.NotNull(Last.Build!.Output);
        Assert.Equal(1,tools.Checks.CurrentPasses);
        Assert.Contains("Release",tools.Checks.FinalSummary);
    }

    [Fact]
    public async Task BuildReuseRequiresUnchangedProjectOutputAndConfiguration()
    {
        using var tools=Tools();
        Put("Unit.csproj","<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        Put("Unit.cs","public class Value {}");
        Task<string> Run(bool reuse=false,string config="Debug")=>tools.RunProcessAsync("dotnet",["build","Unit.csproj","-c",config],
            checkId:"compile",scope:"lib",checkPaths:["Unit.cs"],build:true,artifact:"bin/Debug/net11.0/Unit.dll",reuseBuild:reuse);
        await Run();
        var output=Last.Build!.Output;
        Assert.NotNull(output);
        Assert.Contains("复用",await Run(true));
        Assert.Contains("No identical",await Run(true,"Release"));
        Assert.Single(_events.OfType<CommandExecutionEvent>(),e=>e.Status==CommandExecutionStatus.Completed);
        await Run();
        Assert.Null(Last.Build!.Output);
        Put("Unit.cs","public ???");
        Assert.Contains("No identical",await Run(true));
        await Run();
        Assert.Equal(["build"],Last.Failed);
        Assert.Null(Last.Build!.Output);
        Put("Unit.cs","public class Fixed {}");
        await Run();
        Assert.False(tools.Checks.NeedsReview,tools.Checks.Summary);
        Assert.NotEqual(output,Last.Build!.Output);
        File.Delete(Path.Combine(_root.FullName,"bin/Debug/net11.0/Unit.dll"));
        await tools.RecheckAsync();
        Assert.Equal(0,tools.Checks.CurrentPasses);
        Assert.Contains("Invalid command",await tools.RunProcessAsync("cmd",["/c","exit 0"],build:true,checkId:"a",scope:"b",checkPaths:["Unit.cs"]));
        Assert.Contains("Invalid command",await tools.RunProcessAsync("dotnet",["build","Unit.csproj"],build:true,expectedChecks:1,checkId:"a",scope:"b",checkPaths:["Unit.cs"]));
    }

    [Fact]
    public async Task ReorderKeepsTaskIdentityAndRemovedIdsStayRetired()
    {
        using var tools=Tools();
        await tools.TaskCreateAsync("parse","p",owner:"worker",note:"source");
        await tools.TaskCreateAsync("export","q",blockedBy:["p"]);
        await tools.TaskUpdateAsync("p","completed");
        await tools.UpdatePlanAsync("convert","export\nparse");
        var plan=_events.OfType<PlanUpdatedEvent>().Last().Steps;
        Assert.Equal(["q","p"],plan.Select(x=>x.Id));
        Assert.Equal("worker",plan[1].Owner);
        Assert.Equal("source",plan[1].Note);
        Assert.Equal(PlanStepStatus.Completed,plan[1].Status);
        Assert.Equal(["p"],plan[0].BlockedBy);
        var count=_events.Count;
        await tools.UpdatePlanAsync("convert","p|parse|failed\nP|export|pending");
        await tools.UpdatePlanAsync("convert","parse\nparse");
        Assert.Equal(count,_events.Count);
        var result=await tools.UpdatePlanAsync("convert","parse\nindex");
        Assert.Contains("retired",result);
        Assert.Contains("valid",await tools.TaskUpdateAsync("q","completed"));
        Assert.Contains("retired",await tools.TaskCreateAsync("different","q"));
        Assert.True(tools.HasDisplacedTasks);
    }

    [Fact]
    public void HandoffMergesChildrenUnderTheirParentAndKeepsLiteralQuotes()
    {
        var draft="## Files\n- [App](app.cs)\n  - Requires local data\n  - Use `--offline`\nRun: `old`";
        var latest="## Files\n- [App](app.cs)\n  - Use `--offline`\nRun: `new`\n> 全部通过。\n全部解决。";
        var text=VerificationReply.Compose(latest,"仍有失败",draft);
        Assert.Equal(2,text.Split("[App]").Length);
        Assert.Contains("- [App](app.cs)\n  -",text);
        Assert.True(text.IndexOf("Requires",StringComparison.Ordinal)>text.IndexOf("[App]",StringComparison.Ordinal));
        Assert.Equal(2,text.Split("--offline").Length);
        Assert.Contains("> 全部通过。",text);
        Assert.DoesNotContain("全部解决",text);
        Assert.DoesNotContain("`old`",text);
    }

    [Fact]
    public async Task TitleOnlyAndStaleBoardUpdateAreAtomic()
    {
        using var tools=Tools();
        var revision=JsonSerializer.Deserialize<JsonElement>(await tools.UpdatePlanAsync("first","a|download|pending\nb|parse|pending"))
            .GetProperty("revision").GetString();
        await tools.UpdatePlanAsync("new",expectedRevision:revision);
        Assert.Equal("new",_events.OfType<PlanUpdatedEvent>().Last().Title);
        Assert.Contains("Stale",await tools.TaskUpdateAsync("a","completed",expectedRevision:revision));
        Assert.All(tools.TaskBoardSnapshot,t=>Assert.Equal(PlanStepStatus.Pending,t.Status));
        await tools.UpdatePlanAsync("new");
        Assert.Equal(2,_events.OfType<PlanUpdatedEvent>().Count());
    }


    [Fact]
    public async Task FSharpBuildAndChangedOutputsAreScopedToOneTarget()
    {
        using var tools=Tools();
        Put("NuGet.Config","<configuration><packageSources><clear/></packageSources></configuration>");
        Put("Records.fsproj","""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup><Compile Include="Text.fs" /></ItemGroup>
            </Project>
            """);
        Put("Text.fs","module Text\nlet value = 27");
        const string artifact="bin/Debug/net11.0/Records.dll";
        var raw=await tools.RunProcessAsync("dotnet",["build","Records.fsproj","--nologo"],
            checkId:"records",scope:"compile",checkPaths:["Text.fs"],build:true,artifact:artifact);
        Assert.True(Last.Build?.Output!=null,raw);
        var run=Last.Run;
        await tools.RunCommandToolAsync(OperatingSystem.IsWindows()?"type Text.fs":"cat Text.fs",
            checkId:"source",scope:"read",expectedStdout:"27",checkPaths:["Text.fs","Records.fsproj"]);
        Assert.Equal(2,tools.Checks.CurrentPasses);
        Put(artifact,"not an assembly");
        await tools.RecheckAsync();
        Assert.Null(tools.Checks.Build(run));
        Assert.Equal(1,tools.Checks.CurrentPasses);
        Assert.Contains("source/read",tools.Checks.FinalSummary);
        Assert.Contains("产物变化或缺失",tools.Checks.Summary);
        Assert.DoesNotContain("records/compile/build · 旧版通过，修改后待复测 · 输入变化",tools.Checks.Summary);
    }


    [Fact]
    public async Task ReplayingANewNameCannotResolveTwoDifferentFailures()
    {
        using var tools=Tools();
        Put("code","1");
        Put("cases","FAIL old\nFAIL different");
        Task<string> Run(int count)=>tools.RunCommandToolAsync(ReadCases,checkId:"flow",scope:"test",expectedChecks:count,
            checkPaths:["code","cases"],checkRoles:["product","test"]);
        await Run(2);
        var original=Last.Run!;
        Put("cases","PASS updated");
        await Run(1);
        async Task<string> Link(string name)=>await tools.ConfirmCheckRevisionAsync("flow","test",original,
            name,Last.Run!,"updated","renamed test input");
        await Link("old");
        Assert.Contains("未解决 1 项",tools.Checks.Summary);
        await Run(1);
        Assert.Contains("未确认",await Link("different"));
        Assert.Contains("flow/test/different",tools.Checks.Summary);
        Put("cases","PASS updated\nPASS independent");
        await Run(2);
        await tools.ConfirmCheckRevisionAsync("flow","test",original,"different",Last.Run!,"independent","second replacement");
        Assert.False(tools.Checks.NeedsReview);
    }

    [Fact]
    public async Task ConcurrentBoardWritersCannotBothConsumeOneRevision()
    {
        using var tools=Tools();
        await tools.TaskCreateAsync("collect",owner:"worker");
        Assert.Contains("unchanged",await tools.TaskCreateAsync("collect",owner:"worker"));
        Assert.Single(_events.OfType<PlanUpdatedEvent>());
        var revision=JsonSerializer.Deserialize<JsonElement>(await tools.UpdatePlanAsync("sort")).GetProperty("revision").GetString();
        var id=Assert.Single(tools.TaskBoardSnapshot).Id;
        var replies=await Task.WhenAll(new[]{"first","last"}.Select(note=>
            Task.Run(()=>tools.TaskUpdateAsync(id,note:note,expectedRevision:revision))));
        Assert.Single(replies,r=>r.Contains("Stale"));
        Assert.Equal(3,_events.OfType<PlanUpdatedEvent>().Count());
        Assert.Equal(_events.OfType<PlanUpdatedEvent>().Last().Steps[0].Note,tools.TaskBoardSnapshot[0].Note);
        Assert.Contains("Invalid dependency",await tools.TaskUpdateAsync(id,blockedBy:["bad|id"]));
        Assert.Empty(tools.TaskBoardSnapshot[0].BlockedBy??[]);
    }

    [Fact]
    public void NestedLaunchIsSupersededWithoutDuplicatingTheParentOrItsOtherCommands()
    {
        var prior="- [Program](app)\n  - Run: `program --old`\n  - Export\n    ~~~sh\n    program --export\n    ~~~\n  - Local data required";
        var next="- [New label](app)\n  - Run: `program --safe`";
        var merged=VerificationReply.KeepHandoff(next,prior);
        Assert.DoesNotContain("--old",merged);
        Assert.StartsWith(next,merged);
        Assert.Equal(2,merged.Split("](app)").Length);
        Assert.Contains("  - Export\n    ~~~sh\n    program --export\n    ~~~",merged);
        Assert.Contains("  - Local data required",merged);
        Assert.Equal(merged,VerificationReply.KeepHandoff(merged,prior));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedDirectBuildNeverClaimsAnArtifactOrLeavesItsProcess(bool cancel)
    {
        var delay=OperatingSystem.IsWindows()?"ping -n 8 127.0.0.1":"sleep 8";
        Put("Task.csproj",$"""<Project><Target Name="Build"><Exec Command="{delay}" /></Target></Project>""");
        Put("old.dll","stale");
        int launched=0;
        using var stop=new CancellationTokenSource();
        using var tools=new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),e=>{
                _events.Add(e);
                if (cancel && e is CommandExecutionEvent {Status:CommandExecutionStatus.Running}) stop.Cancel();
                return Task.CompletedTask;
            },stop.Token)
        {
            StartProcess=info=>{
                var p=System.Diagnostics.Process.Start(info)!;
                launched=p.Id;
                return p;
            }
        };
        Task<string> Build()=>tools.RunProcessAsync("dotnet",["build","Task.csproj","--no-restore","--disable-build-servers"],
            build:true,checkId:"job",scope:"unit",checkPaths:["Task.csproj"],artifact:"old.dll",timeoutMs:250);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(Build);
        else
        {
            using var result=JsonDocument.Parse(await Build());
            Assert.True(result.RootElement.GetProperty("timedOut").GetBoolean());
        }
        Assert.True(launched>0);
        Assert.Equal(cancel?"取消":"超时",Last.Execution);
        Assert.Empty(Last.Passed);
        Assert.Null(Last.Build!.Output);
        Assert.Null(tools.Checks.Build());
        Assert.Equal(cancel?CommandExecutionStatus.Aborted:CommandExecutionStatus.Failed,
            Assert.Single(_events.OfType<CommandExecutionEvent>(),c=>c.Status!=CommandExecutionStatus.Running).Status);
        try
        {
            using var instance=System.Diagnostics.Process.GetProcessById(launched);
            Assert.True(instance.WaitForExit(2000));
        }
        catch (ArgumentException) { } // Instance already gone.
    }

    [Fact]
    public async Task MissingBuildTargetPreservesPagedDiagnosticWithoutInferringCompilerFailure()
    {
        int launches=0;
        using var tools=new WorkspaceTools(new("t","u",_root.FullName,"check",new CodingLiteMode(),
            ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),e=>{_events.Add(e);return Task.CompletedTask;},default)
        {
            StartProcess=info=>{ launches++; return System.Diagnostics.Process.Start(info); }
        };
        Put("Input.cs","public class Value {}");
        var raw=await tools.RunProcessAsync("dotnet",["build","Missing.csproj","--nologo"],build:true,
            checkId:"compile",scope:"missing",checkPaths:["Input.cs"]);
        Assert.Equal("构建失败",Last.Execution);
        Assert.Equal(["build"],Last.Failed);
        Assert.Null(Last.Build!.Output);
        var budget=new ToolResultBudget(WorkspaceToolLimits.Default with { ResultBytes=384 },1,tools.Reports);
        var visible=budget.Take(new Microsoft.Extensions.AI.FunctionCallContent("build","RunProcess",new Dictionary<string,object?>()),raw);
        Assert.True(visible.Truncated);
        using var header=JsonDocument.Parse(visible.Value!.ToString()!);
        var handle=header.RootElement.GetProperty("outputId").GetString()!;
        Assert.Contains("MSB1009",header.RootElement.GetProperty("diagnostic").GetString());
        Assert.Contains("Missing.csproj",tools.ReadCommandOutput(handle)+tools.ReadCommandOutput(handle,"stderr"));
        Assert.Single(_events.OfType<CommandExecutionEvent>().Where(c=>c.Status==CommandExecutionStatus.Running).Select(c=>c.ItemId).Distinct());
        Assert.Equal(1,launches);
        Assert.Contains("Invalid command",await tools.RunProcessAsync("dotnet",["build","Missing.csproj","-c","--version"],
            build:true,checkId:"compile",scope:"missing",checkPaths:["Input.cs"]));
        Assert.Single(_events.OfType<CommandExecutionEvent>().Where(c=>c.Status==CommandExecutionStatus.Running).Select(c=>c.ItemId).Distinct());
        Assert.Equal(1,launches);
    }
}
