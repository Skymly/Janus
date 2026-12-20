using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class Slice4ParallelSubagentHostTests
{
    [Fact]
    public async Task SpawnSubagentsRunsResearcherAndVerifierConcurrentlyAndJoinsStructuredSummary()
    {
        var (dataDir, workspace) = NewTempDirs("janus-fanout-rv-");
        try
        {
            File.WriteAllText(Path.Combine(workspace, "service.txt"), "SERVICE_CONTRACT_V2");
            File.WriteAllText(Path.Combine(workspace, "checks.txt"), "CHECK_PASSED_100");

            var client = new ResearcherAndVerifierClient();
            await using var engine = new CodingLiteTurnEngine(client, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateThread("Parallel Fan-out", workspace, "coding");
            Assert.True(host.SetThreadApprovalPolicy(parentId, "bypass", out var apErr), apErr);
            Assert.True(host.TryStartTurn(parentId, "research and verify in parallel", out var err), err);

            await WaitForAsync(() => host.Snapshot.TryThreadOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted);

            Assert.True(client.BothRanConcurrently, "researcher and verifier should overlap in execution");

            var subagents = host.Snapshot.SubagentsFor(parentId);
            Assert.Equal(2, subagents.Length);

            var researcher = Assert.Single(subagents, s => s.ParentOrNull?.Role == "researcher");
            var verifier = Assert.Single(subagents, s => s.ParentOrNull?.Role == "verifier");
            Assert.Equal("ask", researcher.WorkModeOrNull);
            Assert.Equal("code", verifier.WorkModeOrNull);
            Assert.True(researcher.Turns[0].Status.IsCompleted);
            Assert.True(verifier.Turns[0].Status.IsCompleted);

            Assert.DoesNotContain("WriteFile", client.ToolsByRole["researcher"]);
            Assert.DoesNotContain("EditFile", client.ToolsByRole["researcher"]);
            Assert.DoesNotContain("RunCommand", client.ToolsByRole["researcher"]);
            Assert.DoesNotContain("SpawnSubagent", client.ToolsByRole["researcher"]);
            Assert.Contains("ReadFile", client.ToolsByRole["researcher"]);

            Assert.Contains("RunCommand", client.ToolsByRole["verifier"]);
            Assert.DoesNotContain("SpawnSubagent", client.ToolsByRole["verifier"]);

            using var waitDoc = JsonDocument.Parse(client.WaitSummaryJson);
            Assert.True(waitDoc.RootElement.GetProperty("allCompleted").GetBoolean());
            Assert.Equal(2, waitDoc.RootElement.GetProperty("counts").GetProperty("completed").GetInt32());
            Assert.Contains("SERVICE_CONTRACT_V2", client.WaitSummaryJson);
            Assert.Contains("CHECK_PASSED_100", client.WaitSummaryJson);

            // Task board automatically recorded both subagent summaries into Notes.
            var parentTurn = host.Snapshot.TryThreadOrNull(parentId)!.Turns[0];
            var latestPlan = parentTurn.Items.OfType<Item.Plan>().Last();
            var t1 = Assert.Single(latestPlan.steps, s => s.Id == "t1");
            var t2 = Assert.Single(latestPlan.steps, s => s.Id == "t2");
            Assert.Contains("SERVICE_CONTRACT_V2", t1.NoteOrNull ?? "");
            Assert.Contains("CHECK_PASSED_100", t2.NoteOrNull ?? "");
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Fact]
    public async Task BoundedConcurrencyQueuesExcessSubagentsAndNeverExceedsMaxConcurrentLimit()
    {
        var (dataDir, workspace) = NewTempDirs("janus-bounded-");
        try
        {
            var settings = new HarnessRuntimeSettings(
                MaxIterations: 30,
                ContextWindowTokens: null,
                MaxOutputTokens: null,
                MaxCompletionNudges: 0,
                StallThreshold: 0,
                MaxSubagentDepth: 1,
                MaxConcurrentSubagents: 2);

            var client = new BoundedQueueClient();
            await using var engine = new CodingLiteTurnEngine(client, new CodingLiteMode(), harness: settings);
            await using var host = new JanusHost(dataDir, engine, settings);

            var parentId = host.CreateThread("Bounded Fan-out", workspace, "coding");
            Assert.True(host.TryStartTurn(parentId, "fan out 4 researchers with cap 2", out var err), err);

            await WaitForAsync(() => host.Snapshot.TryThreadOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted, timeoutSeconds: 20);

            Assert.Equal(2, client.PeakConcurrentChildren);
            Assert.Equal(4, client.CompletedChildrenCount);

            using var spawnDoc = JsonDocument.Parse(client.SpawnBatchJson);
            Assert.Equal(2, spawnDoc.RootElement.GetProperty("maxConcurrency").GetInt32());
            Assert.Equal(2, spawnDoc.RootElement.GetProperty("runningCount").GetInt32());
            Assert.Equal(2, spawnDoc.RootElement.GetProperty("queuedCount").GetInt32());

            using var waitDoc = JsonDocument.Parse(client.WaitBatchJson);
            Assert.True(waitDoc.RootElement.GetProperty("allCompleted").GetBoolean());
            Assert.Equal(4, waitDoc.RootElement.GetProperty("counts").GetProperty("completed").GetInt32());
            for (var i = 1; i <= 4; i++)
            {
                Assert.Contains($"RESULT_T{i}", client.WaitBatchJson);
            }
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Fact]
    public async Task ScopedWorkersEnforceIsolatedWritablePathsAndWorkspacePathLockSerializesSharedEdits()
    {
        var (dataDir, workspace) = NewTempDirs("janus-scoped-workers-");
        try
        {
            Directory.CreateDirectory(Path.Combine(workspace, "dirA"));
            Directory.CreateDirectory(Path.Combine(workspace, "dirB"));
            File.WriteAllText(Path.Combine(workspace, "shared.txt"), "lineA=old\nlineB=old\n");

            var client = new ScopedAndSharedWorkerClient();
            await using var engine = new CodingLiteTurnEngine(client, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateThread("Scoped Workers", workspace, "coding");
            Assert.True(host.SetThreadApprovalPolicy(parentId, "bypass", out var apErr), apErr);
            Assert.True(host.TryStartTurn(parentId, "run isolated and shared workers", out var err), err);

            await WaitForAsync(() => host.Snapshot.TryThreadOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted);

            Assert.Equal("A_OK", File.ReadAllText(Path.Combine(workspace, "dirA", "outA.txt")));
            Assert.Equal("B_OK", File.ReadAllText(Path.Combine(workspace, "dirB", "outB.txt")));
            Assert.False(File.Exists(Path.Combine(workspace, "dirB", "escape.txt")));
            Assert.Contains("Write denied", client.EscapeResult);

            // Both concurrent workers edited different lines of shared.txt without lost updates.
            var shared = File.ReadAllText(Path.Combine(workspace, "shared.txt"));
            Assert.Contains("lineA=newA", shared);
            Assert.Contains("lineB=newB", shared);
            Assert.Equal(3, host.ReviewWorkspace(parentId, existingOnly: true).ExistingRecorded);
            Assert.Equal(3, host.ReviewWorkspace(parentId).ExistingRecorded);
            foreach (var child in host.Snapshot.SubagentsFor(parentId))
                Assert.Equal(2, host.ReviewWorkspace(child.Id, existingOnly: true).ExistingRecorded);
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Fact]
    public async Task InterruptingParentTurnCascadesCancellationToRunningAndQueuedSubagentsWithoutGhostStarts()
    {
        var (dataDir, workspace) = NewTempDirs("janus-cascade-cancel-");
        try
        {
            var settings = new HarnessRuntimeSettings(
                MaxIterations: 20,
                ContextWindowTokens: null,
                MaxOutputTokens: null,
                MaxCompletionNudges: 0,
                StallThreshold: 0,
                MaxSubagentDepth: 1,
                MaxConcurrentSubagents: 2);

            var twoRunning = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var client = new FourBlockingSubagentsClient(twoRunning);
            await using var engine = new CodingLiteTurnEngine(client, new CodingLiteMode(), harness: settings);
            await using var host = new JanusHost(dataDir, engine, settings);

            var parentId = host.CreateThread("Parent Cascade Cancel", workspace, "coding");
            Assert.True(host.TryStartTurn(parentId, "spawn 4 blocking subagents", out var err), err);

            await twoRunning.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(host.Interrupt(parentId, out var intErr), intErr);

            await WaitForAsync(() =>
            {
                var parentTurn = host.Snapshot.TryThreadOrNull(parentId)?.Turns.FirstOrDefault();
                var children = host.Snapshot.SubagentsFor(parentId);
                return parentTurn is not null
                    && parentTurn.Status.IsAborted
                    && children.Length == 4
                    && children.All(c => c.Turns.Length == 1 && c.Turns[0].Status.IsAborted);
            });

            // Brief pause to confirm no queued subagent was started after cancellation.
            await Task.Delay(150);
            Assert.Equal(2, client.ChildrenEnteredModel);
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    private static (string DataDir, string Workspace) NewTempDirs(string prefix)
    {
        var id = Guid.NewGuid().ToString("N");
        var data = Path.Combine(Path.GetTempPath(), prefix + "data-" + id);
        var ws = Path.Combine(Path.GetTempPath(), prefix + "ws-" + id);
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(ws);
        return (data, ws);
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static async Task WaitForAsync(Func<bool> predicate, int timeoutSeconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition not met within timeout.");
            await Task.Delay(25);
        }
    }

    private sealed class ResearcherAndVerifierClient : IChatClient
    {
        private int _arrived;
        private readonly TaskCompletionSource<bool> _bothArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentDictionary<string, string[]> ToolsByRole { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool BothRanConcurrently { get; private set; }
        public string WaitSummaryJson { get; private set; } = string.Empty;

        private async Task<bool> WaitForPeerAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrived) >= 2)
            {
                _bothArrived.TrySetResult(true);
                return true;
            }

            try
            {
                await _bothArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var toolNames = options?.Tools?.OfType<AIFunction>().Select(f => f.Name).ToArray() ?? [];
            var firstUser = list.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            var toolResults = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();

            if (firstUser.StartsWith("[Subagent Role: Researcher", StringComparison.Ordinal))
            {
                ToolsByRole["researcher"] = toolNames;
                if (toolResults.Count == 0)
                {
                    if (await WaitForPeerAsync(cancellationToken).ConfigureAwait(false))
                    {
                        BothRanConcurrently = true;
                    }

                    yield return new ChatResponseUpdate(ChatRole.Assistant, [
                        new FunctionCallContent("r1", "ReadFile", new Dictionary<string, object?> { ["path"] = "service.txt" })
                    ]);
                }
                else
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "Researcher found: " + toolResults[^1].Result);
                }

                yield break;
            }

            if (firstUser.StartsWith("[Subagent Role: Verifier", StringComparison.Ordinal))
            {
                ToolsByRole["verifier"] = toolNames;
                if (toolResults.Count == 0)
                {
                    if (await WaitForPeerAsync(cancellationToken).ConfigureAwait(false))
                    {
                        BothRanConcurrently = true;
                    }

                    yield return new ChatResponseUpdate(ChatRole.Assistant, [
                        new FunctionCallContent("v1", "ReadFile", new Dictionary<string, object?> { ["path"] = "checks.txt" })
                    ]);
                }
                else
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "Verifier confirmed: " + toolResults[^1].Result);
                }

                yield break;
            }

            if (toolResults.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("tc1", "TaskCreate", new Dictionary<string, object?> { ["id"] = "t1", ["label"] = "Research service contract" }),
                    new FunctionCallContent("tc2", "TaskCreate", new Dictionary<string, object?> { ["id"] = "t2", ["label"] = "Verify checks" }),
                    new FunctionCallContent("sp1", "SpawnSubagents", new Dictionary<string, object?>
                    {
                        ["tasks"] = new[]
                        {
                            new SubagentSpawnItem("researcher", "Read service.txt", TaskId: "t1"),
                            new SubagentSpawnItem("verifier", "Read checks.txt", TaskId: "t2")
                        },
                        ["wait"] = false
                    })
                ]);
            }
            else if (toolResults.Count == 3)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("w1", "WaitSubagents", new Dictionary<string, object?>())
                ]);
            }
            else if (toolResults.Count == 4)
            {
                WaitSummaryJson = toolResults[^1].Result?.ToString() ?? string.Empty;
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("tu1", "TaskUpdate", new Dictionary<string, object?> { ["id"] = "t1", ["status"] = "completed" }),
                    new FunctionCallContent("tu2", "TaskUpdate", new Dictionary<string, object?> { ["id"] = "t2", ["status"] = "completed" })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Combined researcher and verifier reports.");
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class BoundedQueueClient : IChatClient
    {
        private int _active;
        private int _peak;
        private int _completed;

        public int PeakConcurrentChildren => Volatile.Read(ref _peak);
        public int CompletedChildrenCount => Volatile.Read(ref _completed);
        public string SpawnBatchJson { get; private set; } = string.Empty;
        public string WaitBatchJson { get; private set; } = string.Empty;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var firstUser = list.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            if (firstUser.StartsWith("[Subagent Role:", StringComparison.Ordinal))
            {
                var now = Interlocked.Increment(ref _active);
                UpdatePeak(now);
                try
                {
                    await Task.Delay(180, cancellationToken);
                    var tag = firstUser.Contains("T1") ? "RESULT_T1"
                        : firstUser.Contains("T2") ? "RESULT_T2"
                        : firstUser.Contains("T3") ? "RESULT_T3"
                        : "RESULT_T4";
                    Interlocked.Increment(ref _completed);
                    yield return new ChatResponseUpdate(ChatRole.Assistant, tag);
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                }

                yield break;
            }

            var toolResults = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
            if (toolResults.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("sp1", "SpawnSubagents", new Dictionary<string, object?>
                    {
                        ["tasks"] = new[]
                        {
                            new SubagentSpawnItem("researcher", "Work on T1", TaskId: "t1"),
                            new SubagentSpawnItem("researcher", "Work on T2", TaskId: "t2"),
                            new SubagentSpawnItem("researcher", "Work on T3", TaskId: "t3"),
                            new SubagentSpawnItem("researcher", "Work on T4", TaskId: "t4")
                        },
                        ["wait"] = false
                    })
                ]);
            }
            else if (toolResults.Count == 1)
            {
                SpawnBatchJson = toolResults[0].Result?.ToString() ?? string.Empty;
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("w1", "WaitSubagents", new Dictionary<string, object?>())
                ]);
            }
            else
            {
                WaitBatchJson = toolResults[^1].Result?.ToString() ?? string.Empty;
                yield return new ChatResponseUpdate(ChatRole.Assistant, "All 4 queued researchers finished.");
            }
        }

        private void UpdatePeak(int value)
        {
            while (true)
            {
                var current = Volatile.Read(ref _peak);
                if (value <= current) return;
                if (Interlocked.CompareExchange(ref _peak, value, current) == current) return;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ScopedAndSharedWorkerClient : IChatClient
    {
        public string EscapeResult { get; private set; } = string.Empty;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var firstUser = list.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            var toolResults = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();

            if (firstUser.StartsWith("[Subagent Role: Worker", StringComparison.Ordinal))
            {
                if (firstUser.Contains("WORKER_A", StringComparison.Ordinal))
                {
                    if (toolResults.Count == 0)
                    {
                        yield return new ChatResponseUpdate(ChatRole.Assistant, [
                            new FunctionCallContent("wa1", "WriteFile", new Dictionary<string, object?> { ["path"] = "dirA/outA.txt", ["contents"] = "A_OK" }),
                            new FunctionCallContent("wa2", "WriteFile", new Dictionary<string, object?> { ["path"] = "dirB/escape.txt", ["contents"] = "BAD" }),
                            new FunctionCallContent("wa3", "EditFile", new Dictionary<string, object?> { ["path"] = "shared.txt", ["oldText"] = "lineA=old", ["newText"] = "lineA=newA" })
                        ]);
                    }
                    else
                    {
                        EscapeResult = toolResults.ElementAtOrDefault(1)?.Result?.ToString() ?? string.Empty;
                        yield return new ChatResponseUpdate(ChatRole.Assistant, "Worker A done.");
                    }
                }
                else
                {
                    if (toolResults.Count == 0)
                    {
                        yield return new ChatResponseUpdate(ChatRole.Assistant, [
                            new FunctionCallContent("wb1", "WriteFile", new Dictionary<string, object?> { ["path"] = "dirB/outB.txt", ["contents"] = "B_OK" }),
                            new FunctionCallContent("wb2", "EditFile", new Dictionary<string, object?> { ["path"] = "shared.txt", ["oldText"] = "lineB=old", ["newText"] = "lineB=newB" })
                        ]);
                    }
                    else
                    {
                        yield return new ChatResponseUpdate(ChatRole.Assistant, "Worker B done.");
                    }
                }

                yield break;
            }

            if (toolResults.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("sp1", "SpawnSubagents", new Dictionary<string, object?>
                    {
                        ["tasks"] = new[]
                        {
                            new SubagentSpawnItem("worker", "WORKER_A update dirA and shared", TaskId: "tA", WritablePaths: ["dirA", "shared.txt"]),
                            new SubagentSpawnItem("worker", "WORKER_B update dirB and shared", TaskId: "tB", WritablePaths: ["dirB", "shared.txt"])
                        },
                        ["wait"] = true
                    })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Both scoped workers finished cleanly.");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class FourBlockingSubagentsClient(TaskCompletionSource<bool> twoRunning) : IChatClient
    {
        private int _entered;
        public int ChildrenEnteredModel => Volatile.Read(ref _entered);

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var firstUser = list.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            if (firstUser.StartsWith("[Subagent Role:", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _entered) >= 2)
                {
                    twoRunning.TrySetResult(true);
                }

                await Task.Delay(Timeout.Infinite, cancellationToken);
                yield break;
            }

            var toolResults = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
            if (toolResults.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("sp1", "SpawnSubagents", new Dictionary<string, object?>
                    {
                        ["tasks"] = new[]
                        {
                            new SubagentSpawnItem("researcher", "Block 1", TaskId: "t1"),
                            new SubagentSpawnItem("researcher", "Block 2", TaskId: "t2"),
                            new SubagentSpawnItem("researcher", "Block 3", TaskId: "t3"),
                            new SubagentSpawnItem("researcher", "Block 4", TaskId: "t4")
                        },
                        ["wait"] = true
                    })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Unreachable after interrupt.");
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
