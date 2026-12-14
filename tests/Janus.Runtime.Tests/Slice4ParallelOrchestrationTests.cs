using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class Slice4ParallelOrchestrationTests
{
    [Fact]
    public async Task LocalPlanCompletionGetsOneScopeCheckWithoutInfiniteContinuation()
    {
        var tools = CreateApprovedTools(Path.GetTempPath(), out _);
        await tools.TaskCreateAsync("deliver report", id: "r");
        await tools.TaskCreateAsync("verify sources", id: "v");
        await tools.TaskUpdateAsync("v", status: "completed");
        await tools.UpdatePlanAsync("local", "- [x] verify: links; footnotes");
        Assert.Equal("verify: links; footnotes", Assert.Single(tools.TaskBoardSnapshot).Label);
        Assert.True(tools.HasDisplacedTasks);
        Assert.Contains("Scope Check", CompletionGate.CheckOpenTasks(tools.TaskBoardSnapshot, true, true, 0, 2, tools.HasDisplacedTasks));
        Assert.Null(CompletionGate.CheckOpenTasks(tools.TaskBoardSnapshot, true, true, 1, 2, tools.HasDisplacedTasks));
        await tools.TaskCreateAsync("deliver report", id: "r");
        await tools.TaskUpdateAsync("r", status: "completed");
        Assert.False(tools.HasDisplacedTasks);
    }

    [Fact]
    public async Task TaskBoardGraphEvaluatesBlockedByUnlocksDownstreamAndHandlesFailedOrMissingDeps()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-dag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var tools = CreateApprovedTools(workspace, out _);
            await tools.TaskCreateAsync("盘点代码结构", id: "t1");
            await tools.TaskCreateAsync("分析核心接口", id: "t2", blockedBy: ["t1"]);
            await tools.TaskCreateAsync("运行基准测试", id: "t3", blockedBy: ["t1"]);
            await tools.TaskCreateAsync("汇总报告", id: "t4", blockedBy: ["t2", "t3"]);
            await tools.TaskCreateAsync("等待未创建前置", id: "t5", blockedBy: ["t99"]);
            var selfJson = await tools.TaskCreateAsync("自依赖保护", id: "t6", blockedBy: ["t6"]);

            using (var doc = JsonDocument.Parse(selfJson))
            {
                var ready = doc.RootElement.GetProperty("readyTaskIds").EnumerateArray().Select(e => e.GetString()!).ToArray();
                Assert.Equal(["t1"], ready);
            }

            var boardText = await tools.TaskListAsync();
            Assert.Contains("[pending] t1: 盘点代码结构 [ready]", boardText);
            Assert.Contains("[pending] t2: 分析核心接口 (blockedBy: t1) [waiting: t1]", boardText);
            Assert.Contains("[pending] t6: 自依赖保护 (blockedBy: t6) [blocked-by-dep: t6]", boardText);
            Assert.Contains("Ready tasks (all dependencies satisfied): t1", boardText);

            var afterT1 = await tools.TaskUpdateAsync("t1", status: "completed");
            using (var doc = JsonDocument.Parse(afterT1))
            {
                var ready = doc.RootElement.GetProperty("readyTaskIds").EnumerateArray().Select(e => e.GetString()!).ToArray();
                Assert.Equal(["t2", "t3"], ready);
            }

            // Marking t2 failed must block t4 rather than treating it as ready, while t3 remains ready.
            var afterFail = await tools.TaskUpdateAsync("t2", status: "failed");
            using (var doc = JsonDocument.Parse(afterFail))
            {
                var ready = doc.RootElement.GetProperty("readyTaskIds").EnumerateArray().Select(e => e.GetString()!).ToArray();
                Assert.Equal(["t3"], ready);
            }

            var evals = TaskBoardGraph.Evaluate(tools.TaskBoardSnapshot);
            var t4Eval = Assert.Single(evals, e => e.Step.Id == "t4");
            Assert.Equal(TaskSchedulingState.BlockedByDependency, t4Eval.State);
            Assert.Equal(["t2"], t4Eval.BlockedDependencies);

            // CompletionGate only nudges ready/in_progress tasks, never dependency-blocked ones.
            await tools.TaskUpdateAsync("t3", status: "completed");
            var nudge = CompletionGate.CheckOpenTasks(tools.TaskBoardSnapshot, allowWriteMode: true, structuredTasksActive: true, nudgesUsed: 0, maxNudges: 2);
            Assert.Null(nudge);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task AllowedWritePathsBlocksOutOfScopeWriteAndEditWhileAllowingScopedSubtree()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(workspace, "src", "allowed"));
        Directory.CreateDirectory(Path.Combine(workspace, "src", "other"));
        Directory.CreateDirectory(Path.Combine(workspace, "docs"));
        try
        {
            File.WriteAllText(Path.Combine(workspace, "src", "allowed", "a.txt"), "old-a");
            File.WriteAllText(Path.Combine(workspace, "src", "other", "b.txt"), "old-b");
            File.WriteAllText(Path.Combine(workspace, "docs", "readme.md"), "old-doc");

            var tools = CreateApprovedTools(workspace, out _, allowedWritePaths: ["src/allowed", "docs/readme.md"]);

            var okEdit = await tools.EditFileAsync("src/allowed/a.txt", "old-a", "new-a");
            Assert.Contains("Edited src/allowed/a.txt", okEdit);
            Assert.Equal("new-a", File.ReadAllText(Path.Combine(workspace, "src", "allowed", "a.txt")));

            var okNewFile = await tools.WriteFileAsync("src/allowed/sub/created.txt", "fresh");
            Assert.Contains("Wrote src/allowed/sub/created.txt", okNewFile);
            Assert.Equal("fresh", File.ReadAllText(Path.Combine(workspace, "src", "allowed", "sub", "created.txt")));

            var okDoc = await tools.EditFileAsync("docs/readme.md", "old-doc", "new-doc");
            Assert.Contains("Edited docs/readme.md", okDoc);

            var deniedEdit = await tools.EditFileAsync("src/other/b.txt", "old-b", "hacked");
            Assert.Contains("Edit denied", deniedEdit);
            Assert.Equal("old-b", File.ReadAllText(Path.Combine(workspace, "src", "other", "b.txt")));

            var deniedWrite = await tools.WriteFileAsync("docs/other.md", "nope");
            Assert.Contains("Write denied", deniedWrite);
            Assert.False(File.Exists(Path.Combine(workspace, "docs", "other.md")));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspacePathLockSerializesConcurrentSubagentEditsWithoutLostUpdates()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-pathlock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            const int workerCount = 8;
            var initialLines = Enumerable.Range(0, workerCount).Select(i => $"slot-{i}:BEFORE").ToArray();
            var sharedPath = Path.Combine(workspace, "shared.txt");
            File.WriteAllText(sharedPath, string.Join('\n', initialLines) + "\n");

            var tasks = Enumerable.Range(0, workerCount).Select(i => Task.Run(async () =>
            {
                var tools = CreateApprovedTools(workspace, out _);
                var result = await tools.EditFileAsync("shared.txt", $"slot-{i}:BEFORE", $"slot-{i}:AFTER");
                Assert.Contains("Edited shared.txt", result);
            })).ToArray();

            await Task.WhenAll(tasks);

            var finalContent = File.ReadAllText(sharedPath);
            for (var i = 0; i < workerCount; i++)
            {
                Assert.Contains($"slot-{i}:AFTER", finalContent);
                Assert.DoesNotContain($"slot-{i}:BEFORE", finalContent);
            }
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task SpawnSubagentsViaAiFunctionSchemaLinksTaskBoardDetectsOverlapAndSummarizesBatch()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-fanout-tool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(workspace, "src"));
        try
        {
            var fake = new FakeBatchOrchestrator(maxConcurrency: 2);
            var tools = CreateApprovedTools(workspace, out var events, subagents: fake);

            await tools.TaskCreateAsync("研究模块接口", id: "t1");
            await tools.TaskCreateAsync("修改 src 模块 A", id: "t2");
            await tools.TaskCreateAsync("修改 src 模块 B", id: "t3");

            var spawnFn = AIFunctionFactory.Create(tools.SpawnSubagentsAsync, "SpawnSubagents");
            var tasksJson = JsonDocument.Parse("""
            [
              { "role": "researcher", "taskId": "t1", "prompt": "Inspect public APIs" },
              { "role": "worker", "taskId": "t2", "prompt": "Update A", "writablePaths": ["src"] },
              { "role": "worker", "taskId": "t3", "prompt": "Update B", "writablePaths": ["src/sub"] }
            ]
            """).RootElement;

            var spawnResultObj = await spawnFn.InvokeAsync(new AIFunctionArguments
            {
                ["tasks"] = tasksJson,
                ["wait"] = false
            });
            var spawnJson = spawnResultObj?.ToString() ?? string.Empty;

            using (var doc = JsonDocument.Parse(spawnJson))
            {
                Assert.Equal(2, doc.RootElement.GetProperty("maxConcurrency").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("runningCount").GetInt32());
                Assert.Equal(1, doc.RootElement.GetProperty("queuedCount").GetInt32());
                var warnings = doc.RootElement.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToArray();
                Assert.Contains(warnings, w => w is not null && w.Contains("WorkspacePathLock", StringComparison.Ordinal));
            }

            // Task board automatically transitions running tasks to in_progress and links owners.
            var afterSpawnBoard = tools.TaskBoardSnapshot;
            Assert.Equal(PlanStepStatus.InProgress, afterSpawnBoard.Single(t => t.Id == "t1").Status);
            Assert.Equal(PlanStepStatus.InProgress, afterSpawnBoard.Single(t => t.Id == "t2").Status);
            Assert.Equal(PlanStepStatus.Pending, afterSpawnBoard.Single(t => t.Id == "t3").Status);
            Assert.StartsWith("researcher:sub-1", afterSpawnBoard.Single(t => t.Id == "t1").Owner);

            // Wait without explicit subagentIds joins all spawned subagents and syncs outcomes to Task Board notes.
            var waitJson = await tools.WaitSubagentsAsync();
            using (var doc = JsonDocument.Parse(waitJson))
            {
                Assert.True(doc.RootElement.GetProperty("allCompleted").GetBoolean());
                Assert.Equal(3, doc.RootElement.GetProperty("counts").GetProperty("completed").GetInt32());
                Assert.Equal(3, doc.RootElement.GetProperty("results").GetArrayLength());
            }

            var afterWaitBoard = tools.TaskBoardSnapshot;
            Assert.Contains("researcher 已完成", afterWaitBoard.Single(t => t.Id == "t1").Note);
            Assert.Contains("API findings ready", afterWaitBoard.Single(t => t.Id == "t1").Note);
            Assert.Contains(events, e => e is ToolCallEvent tc && tc.Name == "SpawnSubagents");
            Assert.Contains(events, e => e is ToolCallEvent tc && tc.Name == "WaitSubagents");
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static WorkspaceTools CreateApprovedTools(
        string workspace,
        out ConcurrentQueue<RuntimeEvent> events,
        IReadOnlyList<string>? allowedWritePaths = null,
        ISubagentOrchestrator? subagents = null)
    {
        var queue = new ConcurrentQueue<RuntimeEvent>();
        events = queue;
        var request = new TurnRequest("t1", "turn1", workspace, "task", new CodingLiteMode())
        {
            AllowedWritePaths = allowedWritePaths,
            Subagents = subagents
        };
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        approvals.Grant("t1", ApprovalKind.RunCommand);
        return new WorkspaceTools(request, approvals, ev =>
        {
            queue.Enqueue(ev);
            return Task.CompletedTask;
        }, CancellationToken.None);
    }

    private sealed class FakeBatchOrchestrator(int maxConcurrency) : ISubagentOrchestrator
    {
        private readonly List<SubagentStatus> _items = [];

        public int MaxConcurrency => maxConcurrency;

        public Task<SubagentStatus> SpawnAsync(SubagentSpec spec, CancellationToken cancellationToken)
        {
            var id = "sub-" + (_items.Count + 1);
            var running = _items.Count < maxConcurrency;
            var status = new SubagentStatus(
                id,
                spec.Role,
                spec.TaskId,
                running ? "running" : "queued",
                running ? null : "Queued waiting for slot.",
                0,
                0,
                spec.WritablePaths,
                running ? null : (_items.Count - maxConcurrency + 1));
            _items.Add(status);
            return Task.FromResult(status);
        }

        public Task<IReadOnlyList<SubagentStatus>> WaitAsync(IReadOnlyList<string> subagentIds, int? timeoutMs, CancellationToken cancellationToken)
        {
            var completed = _items
                .Where(s => subagentIds.Contains(s.SubagentId, StringComparer.Ordinal))
                .Select(s => s with
                {
                    State = "completed",
                    ResultSummary = s.Role == "researcher" ? "API findings ready" : $"Finished {s.TaskId}",
                    StepCount = 2,
                    ElapsedMs = 350,
                    QueuePosition = null
                })
                .ToArray();
            return Task.FromResult<IReadOnlyList<SubagentStatus>>(completed);
        }

        public Task<SubagentStatus> SteerAsync(string subagentId, string message, CancellationToken cancellationToken) =>
            Task.FromResult(_items.First(s => s.SubagentId == subagentId));

        public Task CancelAsync(string subagentId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<SubagentStatus>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SubagentStatus>>(_items.ToArray());
    }
}
