using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class Slice2LongRunTests
{
    [Fact]
    public async Task TurnUsageEventsAccumulateInputOutputCachedAndContextTokens()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            File.WriteAllText(Path.Combine(workspace, "a.txt"), "hello");
            var client = new UsageReportingClient();
            await using var engine = new CodingLiteTurnEngine(client);
            var request = new TurnRequest("t1", "turn1", workspace, "read a.txt", new CodingLiteMode());

            var events = await DrainAsync(engine, request);
            var usages = events.OfType<TurnUsageEvent>().ToList();
            Assert.Equal(2, usages.Count);
            Assert.Equal(1000, usages[0].InputTokens);
            Assert.Equal(120, usages[0].OutputTokens);
            Assert.Equal(600, usages[0].CachedInputTokens);
            Assert.Equal(1000, usages[0].ContextTokens);
            Assert.Equal(1, usages[0].Iterations);

            Assert.Equal(2400, usages[1].InputTokens);
            Assert.Equal(320, usages[1].OutputTokens);
            Assert.Equal(1600, usages[1].CachedInputTokens);
            Assert.Equal(1400, usages[1].ContextTokens);
            Assert.Equal(2, usages[1].Iterations);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task InLoopHandoffSummarizationUsesDedicatedCompactionClientAndKeepsTaskBoard()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-handoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            File.WriteAllText(Path.Combine(workspace, "chunk.txt"), new string('a', 5000));
            var mainClient = new HandoffTriggerClient();
            var compactionCalls = 0;
            await using var engine = new CodingLiteTurnEngine(
                mainClient,
                compact: new CompactSettings(999_999, null),
                harness: new HarnessRuntimeSettings(20, 6000, 1000, MaxCompletionNudges: 0, StallThreshold: 0));
            var request = new TurnRequest("t1", "turn1", workspace, "analyze project", new CodingLiteMode())
            {
                InitialTaskTitle = "大任务",
                InitialTasks = [new PlanStepState("t1", "持续推进核心模块", PlanStepStatus.InProgress)],
                CreateCompactionClient = () => new FakeSummaryClient(() =>
                {
                    compactionCalls++;
                    return "Completed: read earlier chunks. Next: finish analysis.";
                })
            };

            var events = await DrainAsync(engine, request);
            Assert.True(compactionCalls >= 1);
            var compact = Assert.Single(events.OfType<CompactionEvent>());
            Assert.Contains("Completed: read earlier chunks", compact.Summary);
            Assert.Contains("[In-Loop Handoff Summary]", mainClient.LastMessageDump);
            Assert.DoesNotContain("持续推进核心模块", mainClient.LastInstructions);
            Assert.Contains("[in_progress] t1: 持续推进核心模块", mainClient.LastState);
            Assert.Contains(events, ev => ev is TurnCompletedEvent);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task StallDetectorNudgesAfterThreeIdenticalFailures()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-stall-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            File.WriteAllText(Path.Combine(workspace, "target.txt"), "actual content");
            var client = new RepeatedBadEditClient();
            await using var engine = new CodingLiteTurnEngine(
                client,
                harness: new HarnessRuntimeSettings(20, null, null, MaxCompletionNudges: 0, StallThreshold: 3));
            var approvals = new ApprovalGate();
            approvals.Grant("t1", ApprovalKind.WriteFile);
            var request = new TurnRequest("t1", "turn1", workspace, "edit target", new CodingLiteMode());

            var events = await DrainAsync(engine, request, approvals);
            Assert.True(client.SawLoopGuard);
            Assert.Contains(events, ev => ev is TurnCompletedEvent);
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task CompletionGateNudgesOpenStructuredTasksInCodeModeButNotPlanMode()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-gate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var codeClient = new EarlyStopTaskClient();
            await using (var engine = new CodingLiteTurnEngine(codeClient))
            {
                var request = new TurnRequest("t1", "turn-code", workspace, "do tasks", new CodingLiteMode(), WorkMode: WorkModes.Code);
                var events = await DrainAsync(engine, request);
                Assert.True(codeClient.SawCompletionCheck);
                var finalPlan = events.OfType<PlanUpdatedEvent>().Last();
                Assert.Equal(PlanStepStatus.Completed, finalPlan.Steps[0].Status);
                Assert.Contains(events, ev => ev is TurnCompletedEvent);
            }

            var planClient = new EarlyStopTaskClient();
            await using (var engine = new CodingLiteTurnEngine(planClient))
            {
                var request = new TurnRequest("t1", "turn-plan", workspace, "plan tasks", new CodingLiteMode(), WorkMode: WorkModes.Plan);
                var events = await DrainAsync(engine, request);
                Assert.False(planClient.SawCompletionCheck);
                Assert.Contains(events, ev => ev is TurnCompletedEvent);
            }
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Fact]
    public async Task RunCommandEmitsRunningBeforeCompletedAndBackgroundJobsStartReadStopCleanly()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-bg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var events = new List<RuntimeEvent>();
            var approvals = new ApprovalGate();
            approvals.Grant("t1", ApprovalKind.RunCommand);
            var request = new TurnRequest("t1", "turn1", workspace, "run", new CodingLiteMode());
            using var tools = new WorkspaceTools(request, approvals, ev =>
            {
                lock (events) events.Add(ev);
                return Task.CompletedTask;
            }, CancellationToken.None);

            var runOut = await tools.RunCommandAsync("echo streaming-ok");
            Assert.Contains("streaming-ok", runOut);
            var cmdEvents = events.OfType<CommandExecutionEvent>().ToList();
            Assert.True(cmdEvents.Count >= 2);
            Assert.Equal(CommandExecutionStatus.Running, cmdEvents[0].Status);
            Assert.Equal(CommandExecutionStatus.Completed, cmdEvents[^1].Status);

            var startedJson = await tools.StartBackgroundCommandAsync(OperatingSystem.IsWindows()
                ? "echo bg-hello && ping -n 10 127.0.0.1 >nul"
                : "echo bg-hello && sleep 10");
            using var startedDoc = JsonDocument.Parse(startedJson);
            var jobId = startedDoc.RootElement.GetProperty("jobId").GetString()!;
            Assert.Equal("running", startedDoc.RootElement.GetProperty("status").GetString());

            var readJson = await tools.ReadBackgroundCommandAsync(jobId, waitMs: 2000);
            using var readDoc = JsonDocument.Parse(readJson);
            Assert.Contains("bg-hello", readDoc.RootElement.GetProperty("output").GetString());

            var stopJson = await tools.StopBackgroundCommandAsync(jobId);
            using var stopDoc = JsonDocument.Parse(stopJson);
            Assert.Equal("stopped", stopDoc.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static async Task<List<RuntimeEvent>> DrainAsync(ITurnEngine engine, TurnRequest request, ApprovalGate? approvals = null)
    {
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, approvals ?? new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        return events;
    }

    private sealed class UsageReportingClient : IChatClient
    {
        private int _step;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            _step++;
            if (_step == 1)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("c1", "ReadFile", new Dictionary<string, object?> { ["path"] = "a.txt" }),
                    new UsageContent(new UsageDetails { InputTokenCount = 1000, OutputTokenCount = 120, CachedInputTokenCount = 600 })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new TextContent("done"),
                    new UsageContent(new UsageDetails { InputTokenCount = 1400, OutputTokenCount = 200, CachedInputTokenCount = 1000 })
                ]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class HandoffTriggerClient : IChatClient
    {
        private int _step;
        public string LastMessageDump { get; private set; } = string.Empty;
        public string LastInstructions { get; private set; } = string.Empty;
        public string LastState { get; private set; } = string.Empty;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            _step++;
            LastInstructions = options?.Instructions ?? string.Empty;
            LastState = messages.SelectMany(m=>m.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!;
            LastMessageDump = string.Join("\n", messages.Select(m => m.Text ?? string.Empty));

            if (_step <= 3)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("c" + _step, "ReadFile", new Dictionary<string, object?> { ["path"] = "chunk.txt" }),
                    new UsageContent(new UsageDetails { InputTokenCount = _step == 3 ? 4500 : 1200, OutputTokenCount = 50 })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "finished");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class FakeSummaryClient(Func<string> summarize) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, summarize())]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, summarize());
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class RepeatedBadEditClient : IChatClient
    {
        private int _step;
        public bool SawLoopGuard { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (messages.Any(m => (m.Text ?? string.Empty).Contains("[Loop Guard]", StringComparison.Ordinal)))
            {
                SawLoopGuard = true;
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Recovered after loop guard.");
                yield break;
            }

            _step++;
            if (_step <= 3)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("bad-" + _step, "EditFile", new Dictionary<string, object?>
                    {
                        ["path"] = "target.txt",
                        ["oldText"] = "missing-needle",
                        ["newText"] = "replacement"
                    })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "giving up");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class EarlyStopTaskClient : IChatClient
    {
        private int _step;
        public bool SawCompletionCheck { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (!SawCompletionCheck && messages.Any(m => (m.Text ?? string.Empty).Contains("[Task Board Check]", StringComparison.Ordinal)))
            {
                SawCompletionCheck = true;
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("finish-1", "TaskUpdate", new Dictionary<string, object?>
                    {
                        ["id"] = "t1",
                        ["status"] = "completed"
                    })
                ]);
                yield break;
            }

            _step++;
            if (_step == 1)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("create-1", "TaskCreate", new Dictionary<string, object?>
                    {
                        ["id"] = "t1",
                        ["label"] = "Implement feature"
                    }),
                    new FunctionCallContent("start-1", "TaskUpdate", new Dictionary<string, object?>
                    {
                        ["id"] = "t1",
                        ["status"] = "in_progress"
                    })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "All done.");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
