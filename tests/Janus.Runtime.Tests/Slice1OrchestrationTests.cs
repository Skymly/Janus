using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class Slice1OrchestrationTests
{
    [Fact]
    public async Task ReadFileRangeListDirGlobAndGrepRespectWorkspaceAndIgnoreNoise()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-explore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(workspace, "src", "Core"));
        Directory.CreateDirectory(Path.Combine(workspace, "bin", "Debug"));
        Directory.CreateDirectory(Path.Combine(workspace, ".git"));
        try
        {
            File.WriteAllText(Path.Combine(workspace, "src", "Core", "Alpha.cs"), "line1\nline2 target\nline3\nline4 target\nline5");
            File.WriteAllText(Path.Combine(workspace, "src", "Beta.txt"), "hello world");
            File.WriteAllText(Path.Combine(workspace, "bin", "Debug", "ignored.cs"), "target should be skipped");
            File.WriteAllText(Path.Combine(workspace, ".git", "config"), "target in git");

            var tools = CreateApprovedTools(workspace, out _);

            var ranged = await tools.ReadFileAsync("src/Core/Alpha.cs", startLine: 2, endLine: 4);
            Assert.Contains("2|line2 target", ranged);
            Assert.Contains("4|line4 target", ranged);
            Assert.DoesNotContain("1|line1", ranged);
            Assert.Contains("showing lines 2-4 of 5", ranged);

            var listed = await tools.ListDirAsync(".", maxDepth: 3);
            Assert.Contains("src/Core/Alpha.cs", listed);
            Assert.Contains("src/Beta.txt", listed);
            Assert.DoesNotContain("bin/", listed);
            Assert.DoesNotContain(".git/", listed);

            var globbed = await tools.GlobAsync("**/*.cs");
            Assert.Equal("src/Core/Alpha.cs", globbed);

            var grepped = await tools.GrepAsync("target", glob: "*.cs");
            Assert.Contains("src/Core/Alpha.cs:2:line2 target", grepped);
            Assert.Contains("src/Core/Alpha.cs:4:line4 target", grepped);
            Assert.DoesNotContain("ignored.cs", grepped);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task EditFileAppliesExactPatchEmitsUnifiedDiffAndValidatesAmbiguity()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var file = Path.Combine(workspace, "sample.txt");
            File.WriteAllText(file, "alpha\nbeta\ngamma\nbeta\ndelta");

            var tools = CreateApprovedTools(workspace, out var events);

            var ambiguous = await tools.EditFileAsync("sample.txt", "beta", "BETA");
            Assert.Contains("matched 2 occurrences", ambiguous);
            Assert.Empty(events.OfType<FileChangeEvent>());

            var missing = await tools.EditFileAsync("sample.txt", "does-not-exist", "x");
            Assert.Contains("not found", missing);

            var ok = await tools.EditFileAsync("sample.txt", "alpha\nbeta\ngamma", "alpha\nBETA\ngamma");
            Assert.Contains("Edited sample.txt (+1 -1)", ok);
            Assert.Equal("alpha\nBETA\ngamma\nbeta\ndelta", File.ReadAllText(file));

            var change = Assert.Single(events.OfType<FileChangeEvent>());
            Assert.Equal(FileChangeStatus.Applied, change.Status);
            Assert.Contains("--- a/sample.txt", change.Patch);
            Assert.Contains("+++ b/sample.txt", change.Patch);
            Assert.Contains("-beta", change.Patch);
            Assert.Contains("+BETA", change.Patch);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task LiveTaskBoardPersistsThroughRequestsAndCarriesInitialTasks()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-taskboard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var seenInstructions = new List<string>();
            var client = new TwoStepTaskClient(seenInstructions);
            await using var engine = new CodingLiteTurnEngine(client);
            var request = new TurnRequest("t1", "turn1", workspace, "orchestrate", new CodingLiteMode())
            {
                InitialTaskTitle = "工程重构",
                InitialTasks = [new PlanStepState("t0", "前期盘点", PlanStepStatus.Completed, Note: "已完成")]
            };

            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            Assert.True(seenInstructions.Count >= 2);
            Assert.Contains("[completed] t0: 前期盘点", seenInstructions[0]);
            Assert.Contains("[in_progress] t1: 生成逻辑类存根", seenInstructions[1]);
            Assert.Contains("blockedBy: t0", seenInstructions[1]);

            var latestPlan = events.OfType<PlanUpdatedEvent>().Last();
            Assert.Equal(2, latestPlan.Steps.Count);
            Assert.Equal(PlanStepStatus.InProgress, latestPlan.Steps[1].Status);
            Assert.Equal("worker-1", latestPlan.Steps[1].Owner);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task ReadBatchOverlapsUpToSixAndReturnsInRequestOrder()
    {
        using var workspace = new TempWorkspace();
        var request = new TurnRequest("t","u",workspace.FullName,"read",new CodingLiteMode());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ctx = new WorkspaceTools(request,new ApprovalGate(),_ => Task.CompletedTask,timeout.Token);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new ConcurrentQueue<int>();
        var running = 0;
        var peak = 0;
        async Task<string> Read(string path)
        {
            var index = int.Parse(path);
            var active = Interlocked.Increment(ref running);
            lock (finished) peak = Math.Max(peak,active);
            if (active == 6) ready.TrySetResult();
            try
            {
                await ready.Task.WaitAsync(timeout.Token);
                // Keep all six slots occupied while the remaining work is scheduled.
                if (finished.IsEmpty) await Task.Delay(100, timeout.Token);
                if (index == 0) await releaseFirst.Task.WaitAsync(timeout.Token);
                finished.Enqueue(index);
                releaseFirst.TrySetResult();
                return "result-" + index;
            }
            finally { Interlocked.Decrement(ref running); }
        }
        var calls = Enumerable.Range(0,12).Select(i => new FunctionCallContent("r"+i,"ReadFile",
            new Dictionary<string,object?> { ["path"]=i.ToString() })).ToArray();
        var tools = new Dictionary<string,AIFunction> { ["ReadFile"] = AIFunctionFactory.Create(Read, "ReadFile") };
        var batch = await CodingLiteTurnEngine.InvokeToolBatchAsync(request,ctx,tools,calls,
            new ToolResultBudget(new WorkspaceToolLimits(5000,32768,262144),calls.Length),
            System.Threading.Channels.Channel.CreateUnbounded<RuntimeEvent>().Writer,timeout.Token);
        Assert.Equal(6,peak);
        Assert.Equal(12,finished.Count);
        Assert.NotEqual(0,finished.First());
        Assert.Equal(Enumerable.Range(0,12).Select(i => "result-" + i),batch.Visible.Select(v=>v?.ToString()));
    }

    [Fact]
    public async Task ReadOnlyToolBatchExecutesAndPreservesToolResultOrder()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            File.WriteAllText(Path.Combine(workspace, "a.txt"), "AAA");
            File.WriteAllText(Path.Combine(workspace, "b.txt"), "BBB");
            File.WriteAllText(Path.Combine(workspace, "c.txt"), "CCC");

            var client = new MultiReadToolClient();
            await using var engine = new CodingLiteTurnEngine(client);
            var request = new TurnRequest("t1", "turn1", workspace, "read all", new CodingLiteMode());

            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }

            Assert.Contains(events, ev => ev is TurnCompletedEvent);
            Assert.Equal(["call-a:AAA", "call-b:BBB", "call-c:CCC"], client.ReceivedToolResults);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static WorkspaceTools CreateApprovedTools(string workspace, out ConcurrentQueue<RuntimeEvent> events)
    {
        var queue = new ConcurrentQueue<RuntimeEvent>();
        events = queue;
        var request = new TurnRequest("t1", "turn1", workspace, "task", new CodingLiteMode());
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        approvals.Grant("t1", ApprovalKind.RunCommand);
        return new WorkspaceTools(request, approvals, ev =>
        {
            queue.Enqueue(ev);
            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    private sealed class TwoStepTaskClient(List<string> seenInstructions) : IChatClient
    {
        private int _turn;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var state = messages.SelectMany(m=>m.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!;
            Assert.DoesNotContain("前期盘点",options?.Instructions);
            Assert.DoesNotContain("生成逻辑类存根",options?.Instructions);
            seenInstructions.Add(state);
            _turn++;
            if (_turn == 1)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("c1", "TaskCreate", new Dictionary<string, object?>
                    {
                        ["id"] = "t1",
                        ["label"] = "生成逻辑类存根",
                        ["blockedBy"] = new[] { "t0" },
                        ["owner"] = "worker-1"
                    }),
                    new FunctionCallContent("c2", "TaskUpdate", new Dictionary<string, object?>
                    {
                        ["id"] = "t1",
                        ["status"] = "in_progress"
                    })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "done");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class MultiReadToolClient : IChatClient
    {
        private int _turn;
        public List<string> ReceivedToolResults { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            _turn++;
            if (_turn == 1)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("call-a", "ReadFile", new Dictionary<string, object?> { ["path"] = "a.txt" }),
                    new FunctionCallContent("call-b", "ReadFile", new Dictionary<string, object?> { ["path"] = "b.txt" }),
                    new FunctionCallContent("call-c", "ReadFile", new Dictionary<string, object?> { ["path"] = "c.txt" })
                ]);
            }
            else
            {
                foreach (var msg in messages.Where(m => m.Role == ChatRole.Tool))
                {
                    foreach (var result in msg.Contents.OfType<FunctionResultContent>())
                    {
                        ReceivedToolResults.Add($"{result.CallId}:{result.Result}");
                    }
                }

                yield return new ChatResponseUpdate(ChatRole.Assistant, "all read");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
