using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

// These journeys verify real disk snapshots under the production sampling
// deadline. Keep unrelated file and child-process fixtures off the same worker.
[CollectionDefinition("Host recovery", DisableParallelization = true)]
public sealed class HostRecoveryCollection;

[Collection("Host recovery")]
public sealed class RecoveryTests
{
    private const string Goal = "Build an offline reader with search and selectable fonts";

    [Fact]
    public async Task RemovedNewBuildIsHistoricalAfterRestartButNotAnExistingProjectOrFailure()
    {
        using var files=new KnowledgeFixture();
        var engine=new Capture();
        string id,summary;
        await using (var host=new JanusHost(files.Data,engine))
        {
            id=host.CreateSession("test",files.Workspace);
            Assert.True(host.TryStartTurn(id,Goal,out _));
            var request=await engine.Next();
            using var tools=new WorkspaceTools(request with { ApprovalPolicy=ApprovalPolicyKind.Bypass },new ApprovalGate(),
                e=> { engine.Events.Writer.TryWrite(e); return Task.CompletedTask; },default);
            const string project="<Project><Target Name=\"Build\" /></Project>";
            File.WriteAllText(Path.Combine(files.Workspace,"existing.csproj"),project);
            await tools.WriteFileAsync("scratch.csproj",project);
            await tools.WriteFileAsync("broken.csproj","<Project />");
            foreach (var name in new[]{"existing","scratch","broken"})
            {
                var target=name+".csproj";
                await tools.RunProcessAsync("dotnet",["build",target,"--no-restore"],build:true,
                    checkId:name,scope:"probe",checkPaths:[target]);
                File.Delete(Path.Combine(files.Workspace,target));
            }
            await tools.RecheckAsync(forCompletion:true);
            summary=tools.Checks.FinalSummary;
            Assert.Contains("已移除本轮新建目标",summary);
            Assert.Contains("未解决 2 项",summary);
            Assert.Contains("broken/probe/build · 失败",summary);
            Assert.Contains("existing/probe/build · 旧版通过",summary);
            Assert.Equal(0,tools.Checks.CurrentPasses);
            Assert.DoesNotContain("scratch",tools.Checks.TakeVerificationReminder());
            await engine.Finish(host,new TurnCompletedEvent(id,request.TurnId));
        }
        await using var restarted=new JanusHost(files.Data,engine);
        Assert.Equal(summary,TurnRecovery.Checks(restarted.FindSession(id)!).FinalSummary);
    }

    private sealed class Capture : ITurnEngine
    {
        public Channel<TurnRequest> Received { get; } = Channel.CreateUnbounded<TurnRequest>();
        public Channel<RuntimeEvent> Events { get; } = Channel.CreateUnbounded<RuntimeEvent>();

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Received.Writer.TryWrite(request);
            await foreach (var e in Events.Reader.ReadAllAsync(cancellationToken))
            {
                yield return e;
                if (e is TurnFailedEvent or TurnCompletedEvent or TurnAbortedEvent) yield break;
            }
        }

        public Task<TurnRequest> Next() => Received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public async Task Finish(IAhpClient client, RuntimeEvent end)
        {
            var finished = new TaskCompletionSource<Janus.Ahp.TurnStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Observe(object? sender, EventArgs args)
            {
                var last = client.FindSession(end.SessionId)?.Turns.LastOrDefault();
                if (last?.Id == end.TurnId && !last.Status.IsInProgress)
                    finished.TrySetResult(last.Status);
            }

            // Subscribe before releasing the engine. Wait for the actual client
            // snapshot, including when it arrives over the WebSocket.
            client.SnapshotChanged += Observe;
            try
            {
                Assert.True(Events.Writer.TryWrite(end));
                var status = await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Equal(end switch
                {
                    TurnCompletedEvent => Janus.Ahp.TurnStatus.Completed,
                    TurnFailedEvent => Janus.Ahp.TurnStatus.Failed,
                    TurnAbortedEvent => Janus.Ahp.TurnStatus.Aborted,
                    _ => throw new ArgumentException("Expected a terminal event.", nameof(end))
                }, status);
            }
            finally { client.SnapshotChanged -= Observe; }
        }
    }

    [Fact]
    public async Task ContinueAfterRestartCanCorrectMissingBehaviorByItsOriginalId()
    {
        using var files = new KnowledgeFixture();
        const string key = "input-47";
        static FunctionCallContent Call(string name, object args) => new(Guid.NewGuid().ToString("N"),name,
            JsonSerializer.Deserialize<Dictionary<string,object?>>(JsonSerializer.Serialize(args))!);
        static FunctionCallContent Link(string id, string scope) => Call("DeclareBehavior",new
            { id, kind="interaction", behavior="第二次点击", checkId="flow", scope, caseNames=new[]{"second"} });
        // Earlier declarations exceed the request's coverage budget.
        var model = new HookTurnTests.HookModel((round,_) => round switch
        {
            0 => [.. Enumerable.Range(1,4).Select(n => Call("DeclareBehavior", new
                { id="other"+n, kind="build", behavior="other", reason=new string('待',180) })), Link(key,"typo")],
            1 => [Call("RunCommand",new {command="echo PASS second",checkId="flow",scope="desktop",expectedChecks=1})],
            _ => [new TextContent("交付。")]
        });
        string id, turn;
        await using (var engine = new CodingLiteTurnEngine(model))
        await using (var host = new JanusHost(files.Data,engine))
        {
            id = host.CreateSession("recovery",files.Workspace);
            Assert.True(host.SetSessionApprovalPolicy(id,"bypass",out var error),error);
            Assert.True(host.TryStartTurn(id,Goal,out error),error);
            await HostTurns.WaitFor(() => !host.IsTurnActive(id));
            var thread = host.FindSession(id)!;
            turn = Assert.Single(thread.Turns).Id;
            Assert.True(JanusHost.CanContinue(thread));
            Assert.Equal(1,TurnRecovery.Checks(thread).CurrentPasses);
        }

        string? state = null;
        var repair = new HookTurnTests.HookModel((round,messages) =>
        {
            if (round != 0) return [new TextContent("已复核。")];
            state = messages.SelectMany(m=>m.Contents).OfType<FunctionResultContent>().Last().Result?.ToString();
            var match = System.Text.RegularExpressions.Regex.Match(state ?? "",@"id=([\w.-]+)[^\n]*flow/typo/second");
            return match.Success ? [Link(match.Groups[1].Value,"desktop")] : [new TextContent("缺少行为标识。")];
        });
        await using var resumedEngine = new CodingLiteTurnEngine(repair);
        await using var restarted = new JanusHost(files.Data,resumedEngine);
        Assert.True(restarted.TryRecoverTurn(id,turn,false,out var problem),problem);
        await HostTurns.WaitFor(() => !restarted.IsTurnActive(id));
        Assert.Contains("id="+key,state);
        Assert.Contains("flow/typo/second · 未核实",state);
        Assert.Contains("flow/desktop",state);
        var updated = restarted.FindSession(id)!;
        Assert.True(updated.Turns.Last().Status.IsCompleted);
        Assert.DoesNotContain(updated.Turns.Last().Items,i=>i.IsCommandExecution);
        var checks = TurnRecovery.Checks(updated);
        Assert.Contains("第二次点击 → flow/desktop/second · 关联断言通过",checks.Coverage);
        Assert.DoesNotContain("typo",checks.Coverage);
        Assert.Equal(1,checks.CurrentPasses);
        Assert.False(JanusHost.CanContinue(updated));
    }

    [Fact]
    public async Task ContinueAfterRestartKeepsTheOtherFailedVisualTarget()
    {
        using var files = new KnowledgeFixture();
        var engine = new Capture();
        var stamp = new InputStamp(new('A',64),new('B',64),new('C',64),new('D',64));
        CheckResult Inspect(string target,bool pass) => new("vision-view","light",0,
            pass ? ["view"] : [],pass ? [] : ["view"],true,Inputs:["src"],
            Stamp:pass ? stamp with { Content=new('E',64) } : stamp,
            Probe:CheckResult.ProbeId(target,"Visible?"))
            { Visual=new("avalonia",new string(pass ? 'F' : 'A',64),"Visible?","Avalonia:"+target) };
        string id,turn;
        await using (var host = new JanusHost(files.Data,engine))
        {
            id = host.CreateSession("test",files.Workspace);
            Assert.True(host.TryStartTurn(id,Goal,out _));
            turn = (await engine.Next()).TurnId;
            foreach (var check in new[] { Inspect("Header",false),Inspect("Footer",false),Inspect("Header",true) })
                engine.Events.Writer.TryWrite(new ToolCallEvent(id,turn,WorkspaceTools.NewOperation()+":check",
                    CheckResult.Server,"Verification",JsonSerializer.Serialize(check),
                    check.Failed.Length>0 ? CommandExecutionStatus.Failed : CommandExecutionStatus.Completed,check.Summary));
            engine.Events.Writer.TryWrite(new ToolCallEvent(id,turn,turn+":review",CheckResult.Server,
                "ReviewNeeded","",CommandExecutionStatus.Failed,"存在失败或待复测项"));
            await engine.Finish(host,new TurnCompletedEvent(id,turn));
        }
        await using (var restarted = new JanusHost(files.Data,engine))
        {
            var thread = restarted.FindSession(id)!;
            Assert.True(JanusHost.CanContinue(thread));
            Assert.False(engine.Received.Reader.TryRead(out _));
            Assert.True(restarted.TryRecoverTurn(id,turn,false,out var error),error);
            var continuation = await engine.Next();
            var ledger = Assert.IsType<VerificationLedger>(continuation.InitialChecks);
            Assert.True(ledger.NeedsReview,ledger.FinalSummary);
            Assert.Contains("Avalonia:Footer",ledger.FinalSummary);
            Assert.DoesNotContain("Avalonia:Header",ledger.FinalSummary);
            var passed = Inspect("Footer",true);
            engine.Events.Writer.TryWrite(new ToolCallEvent(id,continuation.TurnId,WorkspaceTools.NewOperation()+":check",
                CheckResult.Server,"Verification",JsonSerializer.Serialize(passed),CommandExecutionStatus.Completed,passed.Summary));
            await engine.Finish(restarted,new TurnCompletedEvent(id,continuation.TurnId));
        }
        await using var final = new JanusHost(files.Data,engine);
        var restored = final.FindSession(id)!;
        var checks = TurnRecovery.Checks(restored);
        Assert.False(checks.NeedsReview,checks.FinalSummary);
        Assert.False(JanusHost.CanContinue(restored));
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("changed", false)]
    [InlineData("command", true)]
    [InlineData("workspace", true)]
    [InlineData("unlinked", true)]
    [InlineData("docs", true)]
    [InlineData("partial", false)]
    public async Task LegacyUnmeasuredFailureRequiresCorroboratedSourceRetestsAfterRestart(string scenario,bool open)
    {
        using var files = new KnowledgeFixture();
        var engine = new Capture();
        string id;
        await using (var host = new JanusHost(files.Data,engine))
        {
            id = host.CreateSession("test",files.Workspace);
            Assert.True(host.TryStartTurn(id,Goal,out _));
            var turn = (await engine.Next()).TurnId;
            void Manifest(CheckResult result, string command)
            {
                var key = WorkspaceTools.NewOperation();
                engine.Events.Writer.TryWrite(new CommandExecutionEvent(id,turn,key+":cmd",command,
                    result.Complete ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed,""));
                // Deliberately omit all post-upgrade fields.
                var json = JsonSerializer.Serialize(new {result.Id,result.Scope,result.Version,result.Passed,result.Failed,
                    result.Complete,result.Inputs,result.Stamp,result.InputIssue});
                if (scenario=="unlinked") key = WorkspaceTools.NewOperation();
                engine.Events.Writer.TryWrite(new ToolCallEvent(id,turn,key+":check",CheckResult.Server,"Verification",
                    json,result.Complete ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed,result.Summary));
            }
            var partial = scenario=="partial";
            Manifest(new("suite","rules",0,[],partial ? ["action","other"] : ["action"],false,
                Inputs:["bin"],InputIssue:"输入无法安全核对，请缩小 checkPaths"),"run-test");
            engine.Events.Writer.TryWrite(new FileChangeEvent(id,turn,"f1","src/app.cs","+new",FileChangeStatus.Applied));
            var stamp = new InputStamp(new('A',64),new('B',64),new('C',64),new('D',64));
            var pass = new CheckResult("suite","rules",1,partial ? ["action","other"] : ["action"],[],true,Inputs:["src"],Stamp:stamp);
            Manifest(partial ? pass with { Passed=[],Failed=["other"],Complete=false } : pass,"run-test");
            engine.Events.Writer.TryWrite(new FileChangeEvent(id,turn,"f2",scenario=="docs"?"README.md":"src/app.cs","+fix",FileChangeStatus.Applied));
            var current = stamp with { Workspace = scenario=="workspace" ? new('1',64) : stamp.Workspace,
                Content = scenario=="same" ? stamp.Content : new('2',64) };
            Manifest(pass with { Version = 2,Stamp = current },scenario=="command"?"echo PASS action":"run-test");
            engine.Events.Writer.TryWrite(new ToolCallEvent(id,turn,turn+":review",CheckResult.Server,
                "ReviewNeeded","",CommandExecutionStatus.Failed,"存在失败或待复测项"));
            await engine.Finish(host,new TurnCompletedEvent(id,turn));
        }
        await using var restarted = new JanusHost(files.Data,engine);
        var thread = restarted.FindSession(id)!;
        var checks = TurnRecovery.Checks(thread);
        Assert.Equal(open,checks.NeedsReview);
        Assert.Equal(open,JanusHost.CanContinue(thread));
        var note = JanusHost.VerificationReconciliation(thread);
        if (open) Assert.Null(note);
        else Assert.Contains($"该轮结束时通过 {(scenario == "partial" ? 2 : 1)} 项，未解决 0 项",note);
        Assert.Contains(open ? "suite/rules/action · 失败" : "未解决 0 项", checks.FinalSummary);
        Assert.DoesNotContain("run-test",checks.FinalSummary);
        Assert.False(engine.Received.Reader.TryRead(out _));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public async Task LegacyInspectionPreflightsAndReadmeEditsDoNotKeepCompletedWorkOpen(
        bool realFailure, bool pendingTask, bool legacyInspection)
    {
        using var files = new KnowledgeFixture();
        var engine = new Capture();
        string id, turn;
        await using (var host = new JanusHost(files.Data, engine))
        {
            id = host.CreateSession("test", files.Workspace);
            Assert.True(host.TryStartTurn(id, Goal, out _));
            turn = (await engine.Next()).TurnId;
            engine.Events.Writer.TryWrite(new PlanUpdatedEvent(id, turn, "plan", "reader",
                [new("a", "reader", pendingTask ? PlanStepStatus.Blocked : PlanStepStatus.Completed)]));
            void Record(string key, CheckResult result, string detail = "") =>
                engine.Events.Writer.TryWrite(new ToolCallEvent(id, turn, key + ":check", CheckResult.Server, "Verification",
                    JsonSerializer.Serialize(result), result.Complete && result.Failed.Length == 0
                        ? CommandExecutionStatus.Completed : CommandExecutionStatus.Failed, result.Summary + detail));
            if (legacyInspection)
            {
                foreach (var (suite,scope) in new[] { ("vision-unknown","viewport"), ("vision-unknown","default"), ("vision-board","default") })
                    Record(suite + scope, new(suite, scope, 0, [], [], false),
                        " · Independent check off, unavailable or missing scope/purpose.");
            }
            Record("build", new("build", "desktop", 0, ["core"], [], true, Inputs: legacyInspection ? ["src"] : null));
            if (realFailure) Record("bad", new("vision-board", "default", 0, [], ["board"], true), " · FAIL");
            engine.Events.Writer.TryWrite(new FileChangeEvent(id,turn,"readme:file","README.md","+run",FileChangeStatus.Applied));
            engine.Events.Writer.TryWrite(new ToolCallEvent(id, turn, turn + ":review", CheckResult.Server,
                "ReviewNeeded", "", CommandExecutionStatus.Failed, "存在失败或待复测项"));
            await engine.Finish(host, new TurnCompletedEvent(id, turn));
        }
        await using var restarted = new JanusHost(files.Data, engine);
        var thread = restarted.FindSession(id)!;
        var checks = TurnRecovery.Checks(thread);
        Assert.Equal(1, checks.Version);
        Assert.DoesNotContain("vision-unknown", checks.FinalSummary);
        Assert.Contains("build/desktop", checks.FinalSummary);
        Assert.Contains("旧记录无输入快照", checks.FinalSummary);
        Assert.Contains("当前版本通过 0 项", checks.FinalSummary);
        Assert.Equal(realFailure, checks.Open);
        if (realFailure) Assert.Contains("vision-board/default/board · 失败", checks.Summary);
        Assert.Equal(realFailure || pendingTask, JanusHost.CanContinue(thread));
        Assert.Null(JanusHost.VerificationReconciliation(thread));
        Assert.Equal(realFailure || pendingTask, restarted.TryRecoverTurn(id, turn, false, out _));
        if (realFailure || pendingTask)
        {
            var next = await engine.Next();
            Assert.Equal(checks.FinalSummary, next.InitialChecks!.FinalSummary);
            await engine.Finish(restarted, new TurnCompletedEvent(id, next.TurnId));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryAfterRestartPreservesScopeWithoutReplayingFailedTools(bool remote)
    {
        using var files = new KnowledgeFixture();
        var engine = new Capture();
        string id;
        TurnRequest first;
        await using (var host = new JanusHost(files.Data, engine))
        {
            id = host.CreateSession("test", files.Workspace);
            Assert.True(host.TryStartTurn(id, Goal, out _));
            first = await engine.Next();
            Assert.True(host.Steer(id, "Use only local fonts", out _));
            engine.Events.Writer.TryWrite(new PlanUpdatedEvent(id, first.TurnId, "plan", "reader",
            [
                new("a", "index", PlanStepStatus.Completed, Note: "unit tests passed"),
                new("b", "fonts", PlanStepStatus.Pending, ["a"], "worker")
            ]));
            engine.Events.Writer.TryWrite(new CommandExecutionEvent(id, first.TurnId, "c", "PRIVATE_COMMAND",
                CommandExecutionStatus.Completed, "PRIVATE_OUTPUT"));
            await engine.Finish(host, new TurnFailedEvent(id, first.TurnId, "ResponseEnded"));
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await using var owner = await LocalAhp.ListenAsync(files.Data, engine, port);
        await using var attached = remote ? await LocalAhp.ListenOrAttachAsync(files.Data, new ScriptedTurnEngine(), port) : null;
        var client = attached?.Client ?? owner.Client;
        Assert.True(client.TryRecoverTurn(id, first.TurnId, false, out var error), error);
        Assert.False(owner.Client.TryRecoverTurn(id, first.TurnId, false, out _));
        var next = await engine.Next();
        Assert.Empty(next.Prior);
        Assert.Contains(Goal, next.UserText);
        Assert.Contains("Use only local fonts", next.UserText);
        Assert.Contains("ResponseEnded", next.UserText);
        Assert.DoesNotContain("PRIVATE_", next.UserText);
        Assert.Equal(first.ApprovalPolicy, next.ApprovalPolicy);
        Assert.Collection(next.InitialTasks!,
            a => { Assert.Equal(PlanStepStatus.Completed, a.Status); Assert.Equal("unit tests passed", a.Note); },
            b => { Assert.Equal("a", Assert.Single(b.BlockedBy!)); Assert.Equal("worker", b.Owner); });
        await engine.Finish(client, new TurnFailedEvent(id, next.TurnId, "budget exhausted"));
        Assert.False(client.TryRecoverTurn(id, first.TurnId, false, out _));
        Assert.True(client.CompactSession(id, out error), error);
        var compact = await engine.Next();
        engine.Events.Writer.TryWrite(new CompactionEvent(id, compact.TurnId, "sum", "short", first.TurnId));
        await engine.Finish(client, new TurnCompletedEvent(id, compact.TurnId));
        Assert.True(client.TryRecoverTurn(id, compact.TurnId, false, out error), error);
        var resumed = await engine.Next();
        Assert.Equal(2, resumed.InitialTasks!.Count);
        var prompt = ModelContext.Build(resumed with { ForceCompact = true }, "compressed").Messages.Last().Text;
        Assert.Contains(Goal, prompt);
        Assert.Contains("budget exhausted", prompt);
        Assert.DoesNotContain("PRIVATE_", prompt);
        Assert.True(client.StopTurn(id, out error), error);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!client.FindSession(id)!.Turns.Last().Status.IsAborted) await Task.Delay(10, timeout.Token);
        Assert.True(client.TryRecoverTurn(id, resumed.TurnId, true, out error), error);
        var retry = await engine.Next();
        Assert.Contains(Goal, retry.UserText);
        Assert.Equal(Goal, retry.UserText);
        Assert.NotEqual(resumed.UserText, retry.UserText);
        Assert.Null(retry.InitialTasks);
        await engine.Finish(client, new TurnCompletedEvent(id, retry.TurnId));
        Assert.True(client.TryStartTurn(id, "Independent new task", out error), error);
        var fresh = await engine.Next();
        Assert.Null(fresh.InitialTasks);
        Assert.DoesNotContain("PRIVATE_", string.Join(" ", fresh.Prior));
        await engine.Finish(client, new TurnFailedEvent(id, fresh.TurnId, "cancelled"));
        Assert.True(client.TryRecoverTurn(id, fresh.TurnId, false, out error), error);
        var unrelated = await engine.Next();
        Assert.DoesNotContain(Goal, unrelated.UserText);
        Assert.Null(unrelated.InitialTasks);
        await engine.Finish(client, new TurnCompletedEvent(id, unrelated.TurnId));
    }

    [Fact]
    public async Task ConcurrentRecoveryCanStartOnlyOneForegroundTurnAndDoesNotChangeOtherSessions()
    {
        using var files = new KnowledgeFixture();
        var engine = new Capture();
        await using var host = new JanusHost(files.Data, engine);
        var id = host.CreateSession("one", files.Workspace);
        var other = host.CreateSession("other", files.Workspace);
        Assert.True(host.TryStartTurn(id, Goal, out _));
        var first = await engine.Next();
        await engine.Finish(host, new TurnFailedEvent(id, first.TurnId, "ResponseEnded"));
        Assert.False(host.TryRecoverTurn(other, first.TurnId, false, out _));
        using var client = host.Subscribe();
        var contenders = new IAhpClient[] { host, client };
        var replies = await Task.WhenAll(contenders.Select(c =>
            Task.Run(() => c.TryRecoverTurn(id, first.TurnId, false, out _))));
        Assert.Single(replies, success => success);
        var next = await engine.Next();
        Assert.Contains(Goal, next.UserText);
        Assert.Empty(host.FindSession(other)!.Turns);
        await engine.Finish(host, new TurnCompletedEvent(id, next.TurnId));
        Assert.False(host.TryRecoverTurn(id, next.TurnId, false, out _));
    }
}
