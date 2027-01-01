using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Runtime;
using Xunit;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Host.Tests;

public class StreamRecoveryTests(Xunit.Abstractions.ITestOutputHelper log)
{
    [Theory]
    [InlineData("Waiting")]
    [InlineData("Streaming")]
    [InlineData("Retry")]
    public async Task RestartSettlesOnlyTheUnfinishedModelAttempt(string phase)
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Data, "rollout.jsonl");
        var pending = new ModelAttemptEvent("t", "u", 2, 1, phase, 1234);
        var completed = Assert.IsType<AhpAction.ItemUpserted>(
            ActionMapper.FromEvent(pending with { Step = 1, Name = "Completed" }));
        var started = Assert.IsType<AhpAction.ItemUpserted>(ActionMapper.FromEvent(pending));
        using (var store = new RolloutStore(path))
        {
            store.Append(AhpAction.NewSessionCreated("t", "name", files.Workspace, "coding"));
            store.Append(ActionMapper.StartTurn("t", "u", "task"));
            store.Append(completed);
            store.Append(started);
        }

        var turn = await RecoverTwice(files);
        var attempts = turn.Items.OfType<Item.ModelAttempt>().ToArray();
        Assert.Equal(2, attempts.Length);
        Assert.True(attempts[0].status.IsCompleted);
        Assert.Equal(completed.item, attempts[0]);
        var recovered = attempts[1];
        Assert.Equal(pending.ItemId, recovered.id);
        Assert.Equal(CommandStatus.Unknown, recovered.status);
        Assert.Equal("Unknown", recovered.phase);
        Assert.Equal(Assert.IsType<Item.ModelAttempt>(started.item).metadata, recovered.metadata);
        Assert.NotEqual(pending.Summary, recovered.summary);
        var metadata = JsonSerializer.Deserialize<JsonElement>(recovered.metadata);
        Assert.Equal(1234, metadata.GetProperty("LastActivityUtcMs").GetInt64());
    }

    [Fact]
    public async Task RestartDiscardsOnlyPendingApprovalsBeforeAbortingTheTurn()
    {
        using var files = new KnowledgeFixture();
        var path = Path.Combine(files.Data, "rollout.jsonl");
        var accepted = Item.NewApproval("a", "granted", "WriteFile", "write", ApprovalStatus.AcceptedForSession);
        var declined = Item.NewApproval("b", "denied", "RunCommand", "run", ApprovalStatus.Declined);
        Item[] approvals =
        [
            accepted, declined,
            Item.NewApproval("c", "pending", "WriteFile", "edit", ApprovalStatus.Pending),
            Item.NewApproval("sub:c", "pending", "WriteFile", "forwarded", ApprovalStatus.Pending),
            Item.NewApproval("d", "other", "RunCommand", "build", ApprovalStatus.Pending)
        ];
        using (var store = new RolloutStore(path))
        {
            store.Append(AhpAction.NewSessionCreated("t", "name", files.Workspace, "coding"));
            store.Append(ActionMapper.StartTurn("t", "u", "task"));
            foreach (var approval in approvals)
                store.Append(AhpAction.NewItemUpserted("t", "u", approval));
        }

        var turn = await RecoverTwice(files);
        Assert.Equal(new[]
        {
            accepted, declined,
            Item.NewApproval("c", "pending", "WriteFile", "edit", ApprovalStatus.Declined),
            Item.NewApproval("sub:c", "pending", "WriteFile", "forwarded", ApprovalStatus.Declined),
            Item.NewApproval("d", "other", "RunCommand", "build", ApprovalStatus.Declined)
        }, turn.Items.OfType<Item.Approval>());

        using var reader = new RolloutStore(path);
        Assert.Equal(new[]
        {
            AhpAction.NewApprovalDiscarded("t", "u", "pending"),
            AhpAction.NewApprovalDiscarded("t", "u", "other"),
            AhpAction.NewTurnAborted("t", "u", "leftover")
        }, reader.ReadAllStamped().Select(e => e.Action).Skip(2 + approvals.Length));
    }

    private static async Task<Turn> RecoverTwice(KnowledgeFixture files)
    {
        async Task<Turn> Restart()
        {
            await using var host = new JanusHost(files.Data, new ScriptedTurnEngine());
            var turn = Assert.Single(host.FindSession("t")!.Turns);
            Assert.True(turn.Status.IsAborted);
            Assert.Equal("leftover", turn.ErrorOrNull);
            foreach (var approval in turn.Items.OfType<Item.Approval>())
                Assert.False(host.ResolveApproval("t", approval.approvalId, true));
            return turn;
        }

        var path = Path.Combine(files.Data, "rollout.jsonl");
        var recovered = await Restart();
        var firstRestart = File.ReadAllBytes(path);
        Assert.Equal(recovered, await Restart());
        Assert.Equal(firstRestart, File.ReadAllBytes(path));
        return recovered;
    }

    [Fact]
    public void StartupReplaysOnlyAdjacentAttemptSnapshotsAndPreservesItemOrderAndTimestamps()
    {
        using var files=new KnowledgeFixture();
        var path=Path.Combine(files.Data,"rollout.jsonl");
        using var store=new RolloutStore(path);
        store.Append(Janus.Ahp.Action.NewSessionCreated("t","name",files.Workspace,"coding"));
        store.Append(ActionMapper.StartTurn("t","u","task"));
        for (var step=1;step<=119;step++)
        {
            for (var update=0;update<8;update++)
            {
                if (update==4)
                    store.Append(Janus.Ahp.Action.NewItemUpserted("t","u",Item.NewAgentMessage($"a{step}","progress")));
                var attempt=new ModelAttemptEvent("t","u",step,1,update==7 ? "Completed" : "Streaming",step*100+update)
                    { ArgumentDeltas=new(update,0,update,1) };
                store.Append(ActionMapper.FromEvent(attempt)!,update==7 ? null : attempt.LastActivityUtcMs);
            }
        }
        store.Append(Janus.Ahp.Action.NewTurnCompleted("t","u"));

        HostState Replay(bool startup)
        {
            using var reader=File.OpenText(path);
            var entries=startup ? store.ReadAllStamped() : RolloutStore.Decode(reader,strict:true,merge:false);
            var start=GC.GetAllocatedBytesForCurrentThread();
            var clock=Stopwatch.StartNew();
            var result=HostResume.ReplayStamped(entries);
            log.WriteLine($"Startup={startup}, elapsed={clock.ElapsedMilliseconds}ms, allocated={GC.GetAllocatedBytesForCurrentThread()-start}B");
            return result;
        }
        var baseline=Replay(false);
        Assert.Equal(baseline,Replay(true));
        Assert.Equal(11906,baseline.Sessions.Head.UpdatedAtUtc!.Value);
        Assert.Equal(238,store.ReadAllStamped().Count(e=>e.Action is Janus.Ahp.Action.ItemUpserted { item:Item.ModelAttempt }));
    }

    [Fact]
    public async Task AttemptLayersRoundTripAsOneTerminalItemWithoutReplayingTheRequest()
    {
        using var files = new KnowledgeFixture();
        using var store = new RolloutStore(Path.Combine(files.Data,"rollout.jsonl"));
        var attempt = new ModelAttemptEvent("t","u",1,1,"Waiting",1000);
        store.Append(Janus.Ahp.Action.NewSessionCreated("t","name",files.Workspace,"coding"));
        store.Append(ActionMapper.StartTurn("t","u","task"));
        store.Append(ActionMapper.FromEvent(attempt)!);
        store.Append(ActionMapper.FromEvent(attempt with
        {
            Name="Completed", Body=new(180,910,98551,97641),Sse=new(2,910,98551,97641),
            Input=66619, Cached=5105, Prefix=new(17,16,17,"tool_result"),
            Sdk=new(1,98551,98551,0),Text=new(0,null,null,0), Frames=2,Updates=1,ElapsedMs=112611
        })!);
        store.Append(Janus.Ahp.Action.NewTurnCompleted("t","u"));
        await using var host = new JanusHost(files.Data,new ScriptedTurnEngine());
        var item = Assert.Single(host.FindSession("t")!.Turns.Single().Items.OfType<Item.ModelAttempt>());
        var data = JsonSerializer.Deserialize<JsonElement>(item.metadata);
        Assert.Equal("Completed",item.phase);
        Assert.Equal(7.7m,data.GetProperty("CacheHitPercent").GetDecimal());
        Assert.Equal(17,data.GetProperty("Prefix").GetProperty("FirstChangedMessage").GetInt32());
        Assert.Contains("7.7%",item.summary);
        Assert.Equal(97641,data.GetProperty("Sse").GetProperty("MaxGapMs").GetInt64());
        Assert.Equal(180,data.GetProperty("Body").GetProperty("Count").GetInt64());
        Assert.Equal(0,data.GetProperty("Text").GetProperty("Count").GetInt64());
        Assert.Equal(JsonValueKind.Null,data.GetProperty("Output").ValueKind);
    }

    [Fact]
    public async Task OfflineExportPreservesLegacyHistoryAndRejectsTornInput()
    {
        var root = Directory.CreateTempSubdirectory("janus-export-");
        try
        {
            string old = Path.Combine(root.FullName, "rollout.jsonl");
            string compact = root.CreateSubdirectory("out").FullName;
            string target = Path.Combine(compact, "rollout.jsonl");
            string[] lines =
            [
                """{"type":"ThreadCreated","threadId":"t","title":"test","workspace":"ws","mode":"coding"}""",
                """{"type":"TurnStarted","threadId":"t","turnId":"u","text":"task"}""",
                """{"type":"ItemUpserted","threadId":"t","turnId":"u","itemKind":"Reasoning","itemId":"r","itemText":"a"}""",
                """{"type":"ItemUpserted","threadId":"t","turnId":"u","itemKind":"Reasoning","itemId":"r","itemText":"abc"}""",
                """{"type":"TurnCompleted","threadId":"t","turnId":"u"}"""
            ];
            File.WriteAllLines(old, lines);
            RolloutArchive.Export(old, target);
            Assert.Equal(lines, File.ReadAllLines(old));
            Assert.Equal(4, File.ReadLines(target).Count());
            Assert.Throws<IOException>(() => RolloutArchive.Export(old, target));
            await using var recovered = new JanusHost(compact, new ScriptedTurnEngine());
            Assert.Equal("abc", recovered.Snapshot.Sessions.Head.Turns.Head.Items.OfType<Item.Reasoning>().Single().text);
            File.AppendAllText(old, "{");
            Assert.ThrowsAny<Exception>(() => RolloutArchive.Export(old, target + ".bad"));
            Assert.False(File.Exists(target + ".bad"));
            await using (var host = new JanusHost(root.FullName, new ScriptedTurnEngine()))
                host.CreateSession("after", root.FullName);
            await using var again = new JanusHost(root.FullName, new ScriptedTurnEngine());
            Assert.Equal(2, again.Snapshot.Sessions.Length);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task InterleavedStreamsStaySmallAndReplayExactly()
    {
        var root = Directory.CreateTempSubdirectory("janus-rollout-");
        try
        {
            var engine = new Streams();
            string id;
            HostState expected;
            await using (var host = new JanusHost(root.FullName, engine))
            {
                id = host.CreateSession("streams", root.CreateSubdirectory("ws").FullName, "coding");
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.ActionApplied += (_, a) => { if (a.IsTurnCompleted) done.TrySetResult(); };
                Assert.True(host.TryStartTurn(id, "draw", out _));
                await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
                expected = host.Snapshot;
            }
            var file = Path.Combine(root.FullName, "rollout.jsonl");
            var size = new FileInfo(file).Length;
            Assert.True(size < 600_000, $"Stored {size} bytes for 48 KiB of stream content");
            await using var resumed = new JanusHost(root.FullName, engine);
            Assert.Equal(expected, resumed.Snapshot);
            var items = resumed.FindSession(id)!.Turns.Single().Items;
            Assert.Equal(new string('x', 16384), items.OfType<Item.Reasoning>().Single().text);
            Assert.Equal("done", items.OfType<Item.AgentMessage>().Single().text);
            Assert.Equal(new string('x', 16384), items.OfType<Item.CommandExecution>().Single().output);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CrashCopyRetainsIdleDeltaBeforeExitAndSkipsTornTail()
    {
        var root = Directory.CreateTempSubdirectory("janus-idle-");
        try
        {
            var live = Path.Combine(root.FullName, "live.jsonl");
            using var store = new RolloutStore(live);
            store.Append(Janus.Ahp.Action.NewSessionCreated("t", "idle", root.FullName, "coding"));
            store.Append(Janus.Ahp.Action.NewTurnStarted("t", "u", "go"));
            store.Append(Janus.Ahp.Action.NewItemUpserted("t", "u", Item.NewAgentMessage("a", "start")));
            store.Append(Janus.Ahp.Action.NewItemUpserted("t", "u", Item.NewAgentMessage("a", "start 🐦")));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            string snapshot;
            do
            {
                await Task.Delay(50, timeout.Token);
                using var reader = new StreamReader(new FileStream(live, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                snapshot = await reader.ReadToEndAsync();
            } while (!snapshot.Contains("StreamDelta") || !snapshot.EndsWith('\n'));
            var crash = root.CreateSubdirectory("crash").FullName;
            File.WriteAllText(Path.Combine(crash, "rollout.jsonl"), snapshot + "{\"type\":\"StreamDelta\"");
            await using var resumed = new JanusHost(crash, new ScriptedTurnEngine());
            var turn = resumed.FindSession("t")!.Turns.Head;
            Assert.True(turn.Status.IsAborted);
            Assert.Equal("start 🐦", turn.Items.OfType<Item.AgentMessage>().Single().text);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task NextTurnCarriesOnlyCurrentVerificationFactsAndNoScriptBodies()
    {
        var root = Directory.CreateTempSubdirectory("janus-evidence-");
        try
        {
            var engine = new EvidenceEngine();
            await using var host = new JanusHost(root.FullName, engine);
            var workspace = root.CreateSubdirectory("ws").FullName;
            string id = host.CreateSession("draw", workspace, "coding");
            foreach (var prompt in new[] { "blue bike", "make it red" })
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnAction(object? _, Janus.Ahp.Action a) { if (a.IsTurnCompleted) done.TrySetResult(); }
                host.ActionApplied += OnAction;
                Assert.True(host.TryStartTurn(id, prompt, out _));
                await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
                host.ActionApplied -= OnAction;
            }
            var input = string.Join("\n", ModelContext.PrefixMessages(engine.Last!).Select(m => m.Text));
            foreach (var term in new[] { "blue bike", "bike.svg", workspace, "ValidateSvg", "metadata only" })
                Assert.Contains(term, input);
            foreach (var term in new[] { "private", ".inspect.py", "stale", "RenderSvg", "script-body", "raw-patch" })
                Assert.DoesNotContain(term, input);
            Assert.Single(host.FindSession(id)!.Turns.Head.Items.OfType<Item.Reasoning>());
            Assert.Equal(3, host.FindSession(id)!.Turns.Head.Items.OfType<Item.FileChange>().Count());
        }
        finally { root.Delete(true); }
    }

    private sealed class EvidenceEngine : ITurnEngine
    {
        public TurnRequest? Last;
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Last = request;
            var (t, u) = (request.SessionId, request.TurnId);
            yield return new TurnStartedEvent(t, u, request.UserText);
            await Task.Yield();
            yield return new ReasoningEvent(t, u, "r", "private");
            yield return new FileChangeEvent(t, u, "f", "bike.svg", "raw-patch", Runtime.FileChangeStatus.Applied);
            yield return new ToolCallEvent(t, u, "v1", "janus.tools", "RenderSvg", "bike.svg", CommandExecutionStatus.Completed, "stale");
            yield return new FileChangeEvent(t, u, "f2", "bike.svg", "raw-patch", Runtime.FileChangeStatus.Applied);
            yield return new FileChangeEvent(t, u, "h", ".inspect.py", "script-body", Runtime.FileChangeStatus.Applied);
            yield return new CommandExecutionEvent(t, u, "c", "python .inspect.py", CommandExecutionStatus.Completed, "private");
            yield return new ToolCallEvent(t, u, "v2", "janus.tools", "ValidateSvg", "bike.svg", CommandExecutionStatus.Completed, "image/svg+xml · 64 × 32 · rasterized · metadata only, no visual inspection by the model.");
            yield return new AgentMessageEvent(t, u, "a", "Done");
            yield return new TurnCompletedEvent(t, u);
        }
    }

    private sealed class Streams : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var (t, u) = (request.SessionId, request.TurnId);
            yield return new TurnStartedEvent(t, u, request.UserText);
            await Task.Yield();
            for (int i = 1; i <= 512; i++)
            {
                var text = new string('x', i * 32);
                yield return new ReasoningEvent(t, u, "r", text);
                yield return new AgentMessageEvent(t, u, "a", text);
                yield return new CommandExecutionEvent(t, u, "c", "run", CommandExecutionStatus.Running, text);
            }
            yield return new AgentMessageEvent(t, u, "a", "done");
            yield return new CommandExecutionEvent(t, u, "c", "run", CommandExecutionStatus.Completed, new string('x', 16384));
            yield return new TurnCompletedEvent(t, u);
        }
    }
}
