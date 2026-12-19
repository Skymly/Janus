using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class CodingLiteTurnEngineTests
{
    [Fact]
    public async Task WriteToolRequestsApprovalBeforeWaiting()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.WriteFile));
        var approval = events.OfType<ApprovalRequestedEvent>().First(e => e.Kind == ApprovalKind.WriteFile);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        await run;

        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }

    [Fact]
    public async Task ConsumesSteerBetweenModelSamples()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-steer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        var mailbox = new SteerMailbox();
        var client = new WriteThenDoneChatClient();
        var engine = new CodingLiteTurnEngine(client);
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();
        mailbox.Post("first addition");

        await foreach (var ev in engine.RunAsync(request, approvals, mailbox, CancellationToken.None))
        {
            events.Add(ev);
            if (ev is ApprovalRequestedEvent approval && approval.Kind == ApprovalKind.WriteFile)
            {
                mailbox.Post("please mention STEER-TOKEN");
                await WaitFor(() => approvals.TryResolve(approval.ApprovalId, true));
            }
        }

        Assert.Equal(2, client.Samples.Count);
        Assert.Equal(ChatRole.User, client.Samples[0][^1].Role);
        Assert.Equal("first addition", client.Samples[0][^1].Text);
        Assert.All(client.Samples, sample =>
            Assert.Single(sample, message => message.Role == ChatRole.User && message.Text == "first addition"));
        Assert.Equal(ChatRole.Tool, client.Samples[1][^2].Role);
        Assert.Equal(ChatRole.User, client.Samples[1][^1].Role);
        Assert.Equal("please mention STEER-TOKEN", client.Samples[1][^1].Text);
        Assert.Contains(events, e => e is AgentMessageEvent message && message.Text.Contains("STEER-TOKEN"));
    }

    [Fact]
    public async Task RunsMultipleToolRoundsWithOnlyTurnInstructions()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-tool-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "hello");
        var approvals = new ApprovalGate();
        var client = new RecordingLoopClient(ReadWriteCommandResponse);
        var engine = new CodingLiteTurnEngine(client, harness: new HarnessRuntimeSettings(4, null, null));
        var request = new TurnRequest("t1", "turn1", workspace, "read, write, then run", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
            if (ev is ApprovalRequestedEvent approval)
            {
                await WaitFor(() => approvals.TryResolve(approval.ApprovalId, true));
            }
        }

        Assert.Equal(4, client.Samples.Count);
        Assert.Equal(new[] { ApprovalKind.WriteFile, ApprovalKind.RunCommand },
            events.OfType<ApprovalRequestedEvent>().Select(approval => approval.Kind));
        var instructions = TurnInstructions.Build(request.Mode, TurnInstructions.DescribeRoute(request.Model), WorkModes.Default);
        Assert.All(client.Samples, sample =>
        {
            Assert.Equal(instructions, sample.Instructions);
            Assert.DoesNotContain(sample.Messages, message => message.Role == ChatRole.System);
        });
        var second = client.Samples[1].Messages;
        Assert.Equal(ChatRole.Assistant, second[^2].Role);
        Assert.Equal("checking", Assert.Single(second[^2].Contents.OfType<TextReasoningContent>()).Text);
        Assert.Equal("Reading. ", Assert.Single(second[^2].Contents.OfType<TextContent>()).Text);
        Assert.Equal("call-read", Assert.Single(second[^2].Contents.OfType<FunctionCallContent>()).CallId);
        Assert.Equal(ChatRole.Tool, second[^1].Role);
        var readResult = Assert.Single(second[^1].Contents.OfType<FunctionResultContent>());
        Assert.Equal("call-read", readResult.CallId);
        Assert.Equal("hello", readResult.Result?.ToString());
        var third = client.Samples[2].Messages;
        Assert.Equal(ChatRole.Assistant, third[^2].Role);
        Assert.Equal("call-write", Assert.Single(third[^2].Contents.OfType<FunctionCallContent>()).CallId);
        Assert.Equal(ChatRole.Tool, third[^1].Role);
        Assert.Equal("call-write", Assert.Single(third[^1].Contents.OfType<FunctionResultContent>()).CallId);
        var fourth = client.Samples[3].Messages;
        Assert.Equal(ChatRole.Assistant, fourth[^2].Role);
        Assert.Equal("call-command", Assert.Single(fourth[^2].Contents.OfType<FunctionCallContent>()).CallId);
        Assert.Equal(ChatRole.Tool, fourth[^1].Role);
        var commandResult = Assert.Single(fourth[^1].Contents.OfType<FunctionResultContent>());
        Assert.Equal("call-command", commandResult.CallId);
        Assert.Contains("loop-ok", commandResult.Result?.ToString());
        Assert.Single(events.OfType<TurnStartedEvent>());
        Assert.Single(events.OfType<TurnCompletedEvent>());
        Assert.All(events, ev => Assert.Equal("turn1", ev.TurnId));
        Assert.Contains(events, e => e is ReasoningEvent { Text: "checking" });
        var agentMessages = events.OfType<AgentMessageEvent>().ToList();
        Assert.Contains(agentMessages, e => e.ItemId == "turn1:agent" && e.Text == "Reading. ");
        Assert.Contains(agentMessages, e => e.ItemId == "turn1:agent:1" && e.Text == "Finished.");
        var firstAgentIdx = events.FindIndex(e => e is AgentMessageEvent { ItemId: "turn1:agent", Text: "Reading. " });
        var fileChangeIdx = events.FindIndex(e => e is FileChangeEvent { Status: FileChangeStatus.Applied });
        var finalAgentIdx = events.FindIndex(e => e is AgentMessageEvent { ItemId: "turn1:agent:1", Text: "Finished." });
        Assert.True(firstAgentIdx >= 0 && firstAgentIdx < fileChangeIdx && fileChangeIdx < finalAgentIdx,
            $"Expected chronological interleaving agent({firstAgentIdx}) < file({fileChangeIdx}) < finalAgent({finalAgentIdx}).");
    }

    [Fact]
    public async Task MaxIterationsFailsTheTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-loop-max-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "hello");
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var client = new RecordingLoopClient(ReadWriteCommandResponse);
        var engine = new CodingLiteTurnEngine(client, harness: new HarnessRuntimeSettings(2, null, null));
        var request = new TurnRequest("t1", "turn1", workspace, "loop", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var failed = Assert.Single(events.OfType<TurnFailedEvent>());
        Assert.Equal(2, client.Samples.Count);
        Assert.False(File.Exists(Path.Combine(workspace, "README.md")));
        Assert.Empty(events.OfType<FileChangeEvent>());
        Assert.Contains("max iterations", failed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(events, e => e is TurnCompletedEvent);
    }

    [Fact]
    public async Task CommandTimeoutFailsCommandAndFinishesTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-loop-timeout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.RunCommand);
        var engine = new CodingLiteTurnEngine(
            new CommandThenDoneChatClient(OperatingSystem.IsWindows() ? "ping -n 20 127.0.0.1" : "sleep 20"),
            tools: new WorkspaceToolLimits(400, 32 * 1024, 256 * 1024));
        var request = new TurnRequest("t1", "turn1", workspace, "hang", new CodingLiteMode());
        var events = new List<RuntimeEvent>();
        var started = DateTime.UtcNow;

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(8));
        Assert.Contains(events, e => e is CommandExecutionEvent cmd && cmd.Status == CommandExecutionStatus.Failed && cmd.Output.Contains("timed out", StringComparison.OrdinalIgnoreCase));
        Assert.Single(events.OfType<TurnCompletedEvent>());
        Assert.Empty(events.OfType<TurnFailedEvent>());
    }

    [Fact]
    public async Task ToolErrorsAreReturnedToModelAndEmptyResponseFinishesTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-loop-errors-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var client = new RecordingLoopClient((sample, options) =>
        {
            if (sample != 0)
            {
                return [];
            }

            var read = options!.Tools!.OfType<AIFunction>().First(tool => tool.Name.Contains("Read", StringComparison.OrdinalIgnoreCase)).Name;
            return
            [
                new FunctionCallContent("unknown", "missing_tool", new Dictionary<string, object?>()),
                new FunctionCallContent("outside", read, new Dictionary<string, object?> { ["path"] = "../outside.txt" })
            ];
        });
        var engine = new CodingLiteTurnEngine(client);
        var request = new TurnRequest("t1", "turn1", workspace, "test errors", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.Equal(2, client.Samples.Count);
        var results = client.Samples[1].Messages.Where(message => message.Role == ChatRole.Tool)
            .Select(message => Assert.Single(message.Contents.OfType<FunctionResultContent>())).ToArray();
        Assert.Equal(new[] { "unknown", "outside" }, results.Select(result => result.CallId));
        Assert.StartsWith("Error calling missing_tool:", Assert.IsType<string>(results[0].Result));
        Assert.Contains("Unknown function", Assert.IsType<string>(results[0].Result));
        Assert.StartsWith("Error calling ", Assert.IsType<string>(results[1].Result));
        Assert.Contains("Path escapes the workspace", Assert.IsType<string>(results[1].Result));
        Assert.Equal("Turn finished.", Assert.Single(events.OfType<AgentMessageEvent>()).Text);
        Assert.Single(events.OfType<TurnCompletedEvent>());
        Assert.Empty(events.OfType<TurnFailedEvent>());
    }

    [Fact]
    public async Task CancellationAtWriteApprovalAbortsTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-loop-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        using var cancellation = new CancellationTokenSource();
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), cancellation.Token))
        {
            events.Add(ev);
            if (ev is ApprovalRequestedEvent { Kind: ApprovalKind.WriteFile })
            {
                cancellation.Cancel();
            }
        }

        Assert.IsType<TurnStartedEvent>(events[0]);
        Assert.IsType<TurnAbortedEvent>(events[^1]);
        Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.Single(events.OfType<TurnAbortedEvent>());
        Assert.Empty(events.OfType<TurnCompletedEvent>());
        Assert.Empty(events.OfType<TurnFailedEvent>());
        Assert.Empty(events.OfType<FileChangeEvent>());
        Assert.False(File.Exists(Path.Combine(workspace, "README.md")));
    }

    [Fact]
    public async Task InLoopCompactionEmitsCompactionEvent()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-harness-compact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        HistoryItem[] history =
        {
            HistoryItem.User("turn1", new string('x', 4000)),
            HistoryItem.Agent("turn1", new string('y', 4000)),
            HistoryItem.User("turn2", new string('z', 4000)),
            HistoryItem.Agent("turn2", new string('w', 4000))
        };
        var client = new RecordingLoopClient((_, _) => [new TextContent("done")]);
        var engine = new CodingLiteTurnEngine(
            client,
            compact: new CompactSettings(999999, null),
            harness: new HarnessRuntimeSettings(40, 80, 20));
        var request = new TurnRequest("t1", "turn3", workspace, "what was that?", new CodingLiteMode(), history);
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var sample = Assert.Single(client.Samples).Messages;
        var prompt = Assert.Single(sample);
        Assert.Equal(ChatRole.User, prompt.Role);
        Assert.Equal(request.UserText, prompt.Text);
        Assert.Equal("turn3:compaction-loop", Assert.Single(events.OfType<CompactionEvent>()).ItemId);
        Assert.Contains(events, e => e is TurnCompletedEvent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InLoopCompactionKeepsOrDropsWholeToolBatches(bool tight)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-loop-batches-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "small.txt"), new string('a', 6000));
        File.WriteAllText(Path.Combine(workspace, "large.txt"), new string('b', 12000));

        static IEnumerable<AIContent> Respond(int sample, ChatOptions? options)
        {
            var read = options!.Tools!.OfType<AIFunction>().First(tool => tool.Name.Contains("Read", StringComparison.OrdinalIgnoreCase)).Name;
            if (sample == 0)
            {
                yield return new FunctionCallContent("a", read, new Dictionary<string, object?> { ["path"] = "small.txt" });
                yield return new FunctionCallContent("b", read, new Dictionary<string, object?> { ["path"] = "small.txt" });
            }
            else if (sample == 1)
            {
                yield return new FunctionCallContent("c", read, new Dictionary<string, object?> { ["path"] = "large.txt" });
            }
            else
            {
                yield return new TextContent("done");
            }
        }

        var client = new RecordingLoopClient(Respond);
        var engine = new CodingLiteTurnEngine(
            client,
            compact: new CompactSettings(999999, null),
            harness: new HarnessRuntimeSettings(40, null, null));
        var capabilities = ModelCapabilityRegistry.Resolve(
            "custom",
            "unknown",
            new ModelCapabilityOverrides(DefaultContextWindowTokens: tight ? 6000 : 21000, MaxOutputTokens: 1000));
        var request = new TurnRequest("t1", "turn1", workspace, "read files", new CodingLiteMode(), ModelCapabilities: capabilities);
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.Equal(3, client.Samples.Count);
        Assert.All(client.Samples, sample =>
            Assert.Contains(sample.Messages, message => message.Role == ChatRole.User && message.Text == request.UserText));
        var second = client.Samples[1].Messages;
        var assistant = Assert.Single(second, message => message.Role == ChatRole.Assistant);
        Assert.Equal(new[] { "a", "b" }, assistant.Contents.OfType<FunctionCallContent>().Select(call => call.CallId));
        var secondResults = second.Where(message => message.Role == ChatRole.Tool).ToArray();
        Assert.Equal(2, secondResults.Length);
        Assert.Equal(new[] { "a", "b" }, secondResults.Select(message => Assert.Single(message.Contents.OfType<FunctionResultContent>()).CallId));
        var third = client.Samples[2].Messages;
        var expected = tight ? new[] { "c" } : new[] { "a", "b", "c" };
        Assert.Equal(expected, third.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Select(call => call.CallId));
        Assert.Equal(expected, third.Where(message => message.Role == ChatRole.Tool)
            .Select(message => Assert.Single(message.Contents.OfType<FunctionResultContent>()).CallId));
        if (tight)
        {
            Assert.Equal("turn1:compaction-loop", Assert.Single(events.OfType<CompactionEvent>()).ItemId);
        }
        else
        {
            Assert.Empty(events.OfType<CompactionEvent>());
        }

        Assert.Contains(events, e => e is TurnCompletedEvent);
    }

    [Fact]
    public void InLoopCompactionProtectsInputsAndFoldsNewestToolBatchWhenItFits()
    {
        var system = new ChatMessage(ChatRole.System, "system");
        var prompt = new ChatMessage(ChatRole.User, "current request");
        var steer = new ChatMessage(ChatRole.User, "important steer");
        var call = new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("a", "ReadFile", new Dictionary<string, object?> { ["path"] = "notes.txt" })]);
        var result = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("a", new string('x', 6000))]);

        var messages = new List<ChatMessage> { system, prompt, call, result, steer };
        messages = Assert.IsType<LoopCompaction.TrimPlan>(LoopCompaction.PlanTrim(messages, prompt, 80)).Kept;
        Assert.Equal(4, messages.Count);
        Assert.Same(system, messages[0]);
        Assert.Same(prompt, messages[1]);
        Assert.Equal(ChatRole.Assistant, messages[2].Role);
        Assert.Contains("tool results", messages[2].Text);
        Assert.DoesNotContain(new string('x', 20), messages[2].Text);
        Assert.True(messages[2].Text.Length <= 256);
        Assert.DoesNotContain(messages[2].Contents, content => content is FunctionCallContent or FunctionResultContent);
        Assert.Same(steer, messages[3]);

        messages = [system, prompt, call, result, steer];
        messages = Assert.IsType<LoopCompaction.TrimPlan>(LoopCompaction.PlanTrim(messages, prompt, 0)).Kept;
        Assert.Equal(new[] { system, prompt, steer }, messages);
        Assert.Null(LoopCompaction.PlanTrim(messages, prompt, 0));

        messages = [system, call, result, prompt, steer];
        messages = Assert.IsType<LoopCompaction.TrimPlan>(LoopCompaction.PlanTrim(messages, prompt, 80)).Kept;
        Assert.Equal(new[] { system, prompt, steer }, messages);
    }

    [Fact]
    public void DeterministicTrimAddsDurableStateAfterRemovingDialogue()
    {
        var prompt = new ChatMessage(ChatRole.User, "current request");
        var old = new ChatMessage(ChatRole.User, new string('x', 500));
        var retention = new TurnContextRetention(
            "original target",
            ["unresolved steer"],
            ["safety rule"],
            "structured task state",
            "anchor-turn");

        var plan = Assert.IsType<LoopCompaction.TrimPlan>(
            LoopCompaction.PlanTrim([old, prompt], prompt, 40, retention: retention));

        Assert.Contains(plan.Kept, message => message.Text!.Contains("original target"));
        Assert.Contains(plan.Kept, message => message.Text!.Contains("unresolved steer"));
        Assert.Contains(plan.Kept, message => message.Text!.Contains("safety rule"));
        Assert.Contains(plan.Kept, message => message.Text!.Contains("structured task state"));
        Assert.Contains(plan.Kept, message => message.Text!.Contains("anchor-turn"));
    }

    [Fact]
    public void FakeFactoryStillReturnsScriptedTurnEngine()
    {
        Assert.IsType<ScriptedTurnEngine>(ChatClientFactory.CreateEngine(forceFake: true));
    }



    [Fact]
    public async Task GrantedWriteDoesNotRequestApproval()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-grant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.DoesNotContain(events, ev => ev is ApprovalRequestedEvent);
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
    }

    [Fact]
    public async Task UpdatePlanToolEmitsPlanUpdatedEvent()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var engine = new CodingLiteTurnEngine(new PlanThenWriteChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var plan = Assert.Single(events.OfType<PlanUpdatedEvent>());
        Assert.Equal("Ship the edit", plan.Title);
        Assert.Equal("Write README", plan.Steps[0].Label);
        Assert.Equal(PlanStepStatus.InProgress, plan.Steps[0].Status);
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
    }
    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(20);
        }
    }


    private static IEnumerable<AIContent> ReadWriteCommandResponse(int sample, ChatOptions? options)
    {
        if (sample == 0)
        {
            var read = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Read", StringComparison.OrdinalIgnoreCase)) ?? "ReadFile";
            yield return new TextReasoningContent("checking");
            yield return new TextContent("Reading. ");
            yield return new FunctionCallContent("call-read", read, new Dictionary<string, object?> { ["path"] = "notes.txt" });
            yield break;
        }

        if (sample == 1)
        {
            var write = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Write", StringComparison.OrdinalIgnoreCase)) ?? "WriteFileAsync";
            yield return new FunctionCallContent("call-write", write, new Dictionary<string, object?> { ["path"] = "README.md", ["contents"] = "janus-0.1\n" });
            yield break;
        }

        if (sample == 2)
        {
            var command = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Command", StringComparison.OrdinalIgnoreCase)) ?? "RunCommandAsync";
            yield return new FunctionCallContent("call-command", command, new Dictionary<string, object?> { ["command"] = "echo loop-ok" });
            yield break;
        }

        yield return new TextContent("Finished.");
    }

    [Fact]
    public void TurnInstructionsIncludesPlatformShellEnvironmentGuidance()
    {
        var instructions = TurnInstructions.Build(new CodingLiteMode(), "Requested provider ID: fake\nRequested model ID: test", WorkModes.Default);
        Assert.Contains("ListDir, Glob, Grep, and ReadFile", instructions, StringComparison.Ordinal);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("cmd.exe /c", instructions, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("/bin/sh -lc", instructions, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SoftIterationBudgetWarningInjectsNudgeBeforeMaxIterations()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-budget-nudge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "hello");
        var approvals = new ApprovalGate();
        var sawBudgetWarning = false;
        RecordingLoopClient? client = null;
        client = new RecordingLoopClient((round, options) =>
        {
            var latestMessages = client!.Samples[^1].Messages;
            if (latestMessages.Any(m => m.Role == ChatRole.User && (m.Text ?? "").Contains("remaining in this Turn's budget", StringComparison.Ordinal)))
            {
                sawBudgetWarning = true;
                return [new TextContent("Wrapped up cleanly before budget exhaustion.")];
            }

            var readTool = options?.Tools?
                .OfType<AIFunction>()
                .Select(t => t.Name)
                .FirstOrDefault(n => n.Contains("ReadFile", StringComparison.OrdinalIgnoreCase))
                ?? "ReadFile";
            return
            [
                new FunctionCallContent(
                    $"call-read-{round}",
                    readTool,
                    new Dictionary<string, object?> { ["path"] = "notes.txt" })
            ];
        });

        var engine = new CodingLiteTurnEngine(client, harness: new HarnessRuntimeSettings(12, null, null, StallThreshold: 0));
        var request = new TurnRequest("t1", "turn-budget", workspace, "inspect", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.True(sawBudgetWarning, "Expected engine to inject a soft iteration budget warning before hitting MaxIterations.");
        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.DoesNotContain(events, e => e is TurnFailedEvent);
        Assert.Contains(events, e => e is AgentMessageEvent { Text: "Wrapped up cleanly before budget exhaustion." });
    }

    [Fact]
    public async Task RepeatedFileEditsEmitCumulativeNetTurnDiff()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-net-diff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var events = new List<RuntimeEvent>();
        var request = new TurnRequest("t1", "turn-diff", workspace, "build file", new CodingLiteMode());
        var tools = new WorkspaceTools(request, approvals, ev =>
        {
            events.Add(ev);
            return Task.CompletedTask;
        }, CancellationToken.None);

        var writeResult = await tools.WriteFileAsync("engine.js", "const a = 1;\nconst b = 2;\nconst c = 3;\nconst d = 4;");
        Assert.Equal("Wrote engine.js", writeResult);

        var editResult = await tools.EditFileAsync("engine.js", "const b = 2;", "const b = 20;");
        Assert.Equal("Edited engine.js (+1 -1)", editResult);

        var applied = events.OfType<FileChangeEvent>().Where(e => e.Status == FileChangeStatus.Applied).ToList();
        Assert.Equal(2, applied.Count);
        var latestPatch = applied[^1].Patch;
        Assert.Contains("--- /dev/null", latestPatch, StringComparison.Ordinal);
        Assert.Contains("+const a = 1;", latestPatch, StringComparison.Ordinal);
        Assert.Contains("+const b = 20;", latestPatch, StringComparison.Ordinal);
        Assert.Contains("+const d = 4;", latestPatch, StringComparison.Ordinal);
        Assert.DoesNotContain("-const b = 2;", latestPatch, StringComparison.Ordinal);
    }

    [Fact]
    public void ParsePlanStepsSupportsMarkdownChecklistsAndPreservesColons()
    {
        var input = string.Join('\n',
            "- [x] 运行现有测试，记录 7 项失败",
            "- [~] 正在修复马蹩腿逻辑",
            "- [!] 等待外部依赖",
            "- [ ] 修改 js/xiangqi.js: 视角走法, FEN 构造与回合",
            "in_progress: Write README",
            "t6 | Final verification | completed");

        var steps = WorkspaceTools.ParsePlanSteps(input);
        Assert.Equal(6, steps.Count);
        Assert.Equal((PlanStepStatus.Completed, "运行现有测试，记录 7 项失败"), (steps[0].Status, steps[0].Label));
        Assert.Equal((PlanStepStatus.InProgress, "正在修复马蹩腿逻辑"), (steps[1].Status, steps[1].Label));
        Assert.Equal((PlanStepStatus.Blocked, "等待外部依赖"), (steps[2].Status, steps[2].Label));
        Assert.Equal((PlanStepStatus.Pending, "修改 js/xiangqi.js: 视角走法, FEN 构造与回合"), (steps[3].Status, steps[3].Label));
        Assert.Equal((PlanStepStatus.InProgress, "Write README"), (steps[4].Status, steps[4].Label));
        Assert.Equal(("t6", PlanStepStatus.Completed, "Final verification"), (steps[5].Id, steps[5].Status, steps[5].Label));
    }

    [Fact]
    public async Task MultiEditFileAppliesMultipleEditsAtomicallyAndRollsBackOnError()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-multiedit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var filePath = Path.Combine(workspace, "game.js");
        await File.WriteAllTextAsync(filePath, "const a = 1;\nconst b = 2;\nconst c = 3;");
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var events = new List<RuntimeEvent>();
        var request = new TurnRequest("t1", "turn-multi", workspace, "batch edit", new CodingLiteMode());
        var tools = new WorkspaceTools(request, approvals, ev =>
        {
            events.Add(ev);
            return Task.CompletedTask;
        }, CancellationToken.None);

        var failResult = await tools.MultiEditFileAsync("game.js",
        [
            new FileEditReplacement("const a = 1;", "const a = 10;"),
            new FileEditReplacement("const missing = 99;", "const missing = 0;")
        ]);
        Assert.Contains("MultiEdit failed at edit #2/2", failResult, StringComparison.Ordinal);
        Assert.Equal("const a = 1;\nconst b = 2;\nconst c = 3;", await File.ReadAllTextAsync(filePath));
        Assert.Empty(events.OfType<FileChangeEvent>());

        var okResult = await tools.MultiEditFileAsync("game.js",
        [
            new FileEditReplacement("const a = 1;", "const a = 10;"),
            new FileEditReplacement("const b = 2;", "const b = 20;"),
            new FileEditReplacement("const c = 3;", "const c = 30;")
        ]);
        Assert.Contains("3 edits", okResult, StringComparison.Ordinal);
        Assert.Equal("const a = 10;\nconst b = 20;\nconst c = 30;", await File.ReadAllTextAsync(filePath));
        Assert.Single(events.OfType<FileChangeEvent>());
    }

    [Fact]
    public async Task FinalIterationDisablesToolsForGracefulWrapUp()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-final-wrapup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "hello");
        var approvals = new ApprovalGate();
        var sawFinalWrapUpNotice = false;
        var finalToolsCount = -1;
        RecordingLoopClient? client = null;
        client = new RecordingLoopClient((round, options) =>
        {
            var latestMessages = client!.Samples[^1].Messages;
            if (latestMessages.Any(m => m.Role == ChatRole.User && (m.Text ?? "").Contains("final wrap-up iteration", StringComparison.OrdinalIgnoreCase)))
            {
                sawFinalWrapUpNotice = true;
                finalToolsCount = options?.Tools?.Count ?? -1;
                return [new TextContent("Summary of completed work and remaining steps.")];
            }

            var readTool = options?.Tools?
                .OfType<AIFunction>()
                .Select(t => t.Name)
                .FirstOrDefault(n => n.Contains("ReadFile", StringComparison.OrdinalIgnoreCase))
                ?? "ReadFile";
            return
            [
                new FunctionCallContent(
                    $"call-read-{round}",
                    readTool,
                    new Dictionary<string, object?> { ["path"] = "notes.txt" })
            ];
        });

        var engine = new CodingLiteTurnEngine(client, harness: new HarnessRuntimeSettings(12, null, null, StallThreshold: 0));
        var request = new TurnRequest("t1", "turn-wrapup", workspace, "long task", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.True(sawFinalWrapUpNotice);
        Assert.Equal(0, finalToolsCount);
        Assert.Equal(12, client.Samples.Count);
        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.DoesNotContain(events, e => e is TurnFailedEvent);
        Assert.Contains(events, e => e is AgentMessageEvent { Text: "Summary of completed work and remaining steps." });
    }

    [Fact]
    public async Task TransientStreamDropRetriesAutomaticallyAndCompletesTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-stream-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        var client = new FlakyStreamChatClient();
        var engine = new CodingLiteTurnEngine(client);
        var request = new TurnRequest("t1", "turn-retry", workspace, "hello", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.Equal(2, client.Attempts);
        Assert.Contains(events, e => e is TurnCompletedEvent);
        Assert.DoesNotContain(events, e => e is TurnFailedEvent);
        var agentMessages = events.OfType<AgentMessageEvent>().ToList();
        Assert.Equal("turn-retry:agent", agentMessages[^1].ItemId);
        Assert.Equal("Recovered cleanly after stream drop.", agentMessages[^1].Text);
    }

    [Fact]
    public void IsTransientStreamExceptionClassifiesTransientVsFatalErrors()
    {
        using var cts = new CancellationTokenSource();
        Assert.True(CodingLiteTurnEngine.IsTransientStreamException(
            new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely."), cts.Token));
        Assert.True(CodingLiteTurnEngine.IsTransientStreamException(
            new HttpRequestException("Bad gateway", null, System.Net.HttpStatusCode.BadGateway), cts.Token));
        Assert.True(CodingLiteTurnEngine.IsTransientStreamException(
            new HttpRequestException("Rate limited", null, System.Net.HttpStatusCode.TooManyRequests), cts.Token));
        Assert.True(CodingLiteTurnEngine.IsTransientStreamException(new IOException("Connection reset"), cts.Token));

        Assert.False(CodingLiteTurnEngine.IsTransientStreamException(
            new HttpRequestException("Unauthorized", null, System.Net.HttpStatusCode.Unauthorized), cts.Token));
        Assert.False(CodingLiteTurnEngine.IsTransientStreamException(
            new HttpRequestException("Bad request", null, System.Net.HttpStatusCode.BadRequest), cts.Token));
        Assert.False(CodingLiteTurnEngine.IsTransientStreamException(new InvalidOperationException("bug"), cts.Token));

        cts.Cancel();
        Assert.False(CodingLiteTurnEngine.IsTransientStreamException(
            new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely."), cts.Token));
    }

    [Theory]
    [InlineData("recover",3)]
    [InlineData("exhaust",3)]
    [InlineData("cancel",1)]
    [InlineData("fatal",1)]
    public async Task PelicanPartialToolNeverDispatched(string mode, int attempts)
    {
        var dir = Directory.CreateTempSubdirectory("attempt-");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var model = new BrokenBatch(mode);
            await using var engine = new CodingLiteTurnEngine(model);
            var events = new List<RuntimeEvent>();
            var request = new TurnRequest("t","u",dir.FullName,"fix",new CodingLiteMode(),ApprovalPolicy: ApprovalPolicyKind.Bypass);
            await foreach (var ev in engine.RunAsync(request,new ApprovalGate(),new SteerMailbox(),cts.Token))
            {
                events.Add(ev);
                if (mode == "cancel" && ev is ModelAttemptEvent { Name: "Retry" }) cts.Cancel();
            }
            Assert.Equal(attempts, model.Count);
            Assert.Equal(mode == "recover" ? 1 : 0, events.OfType<FileChangeEvent>().Count(e => e.Status == FileChangeStatus.Applied));
            var traces = events.OfType<ModelAttemptEvent>().ToArray();
            Assert.Equal(attempts, traces.Select(t => t.ItemId).Distinct().Count());
            Assert.DoesNotContain("secret", string.Join(" ", traces.Select(e => e.Summary)));
            Assert.DoesNotContain(events.OfType<AgentMessageEvent>().GroupBy(t => t.ItemId), g => g.Last().Text.Contains("partial"));
            Assert.DoesNotContain(events.OfType<ReasoningEvent>().GroupBy(t => t.ItemId), g => g.Last().Text.Contains("partial"));
            if (mode == "recover")
            {
                Assert.IsType<TurnCompletedEvent>(events.Last());
                Assert.Contains(traces, t => t.Name == "Recovered");
                Assert.Equal(2, events.OfType<TurnUsageEvent>().Last().Iterations);
            }
            else if (mode == "cancel") Assert.IsType<TurnAbortedEvent>(events.Last());
            else Assert.IsType<TurnFailedEvent>(events.Last());
        }
        finally { dir.Delete(true); }
    }

    private sealed class BrokenBatch(string mode) : IChatClient
    {
        public int Count;
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Count++;
            if (Count == 1 || mode != "recover")
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent("partial"), new TextReasoningContent("partial"),
                    new FunctionCallContent("write", "WriteFile", new Dictionary<string,object?> { ["path"]="half" })]);
                await Task.Yield();
                if (mode == "fatal") throw new HttpRequestException("secret",null,System.Net.HttpStatusCode.BadRequest);
                throw new HttpIOException(HttpRequestError.ResponseEnded,"secret");
            }
            if (Count == 2)
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("write","WriteFile",
                    new Dictionary<string,object?> { ["path"]="ok", ["contents"]="ok" })]);
            else yield return new ChatResponseUpdate(ChatRole.Assistant,"done");
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class FlakyStreamChatClient : IChatClient
    {
        public int Attempts { get; private set; }
        public ChatClientMetadata Metadata { get; } = new("flaky-stream");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Attempts == 1)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Partial dropped...");
                await Task.Yield();
                throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
            }

            yield return new ChatResponseUpdate(ChatRole.Assistant, "Recovered cleanly after stream drop.");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose() { }
    }

    private sealed class RecordingLoopClient(Func<int, ChatOptions?, IEnumerable<AIContent>> respond) : IChatClient
    {
        public List<(ChatMessage[] Messages, string? Instructions)> Samples { get; } = [];
        public ChatClientMetadata Metadata { get; } = new("tool-loop");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Samples.Add((messages.ToArray(), options?.Instructions));
            foreach (var content in respond(Samples.Count - 1, options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }

    private sealed class CommandThenDoneChatClient : IChatClient
    {
        private readonly string _command;
        private bool _called;

        public CommandThenDoneChatClient(string command) => _command = command;

        public ChatClientMetadata Metadata { get; } = new("command-then-done");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(options).ToList())]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private IEnumerable<AIContent> Collect(ChatOptions? options)
        {
            if (_called)
            {
                yield return new TextContent("command finished");
                yield break;
            }

            _called = true;
            var name = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Command", StringComparison.OrdinalIgnoreCase) || n.Contains("Run", StringComparison.OrdinalIgnoreCase)) ?? "RunCommandAsync";
            yield return new FunctionCallContent("call-cmd", name, new Dictionary<string, object?> { ["command"] = _command });
        }
    }

    private sealed class WriteThenDoneChatClient : IChatClient
    {
        public List<ChatMessage[]> Samples { get; } = [];
        public ChatClientMetadata Metadata { get; } = new("scripted");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(messages, options).ToList())]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Samples.Add(messages.ToArray());
            foreach (var content in Collect(messages, options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private static IEnumerable<AIContent> Collect(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            var steered = messages
                .Where(message => message.Role == ChatRole.User)
                .Select(message => message.Text)
                .FirstOrDefault(text => text.Contains("STEER-TOKEN", StringComparison.Ordinal));
            if (steered is not null)
            {
                yield return new TextContent("Heard " + steered);
                yield break;
            }

            if (messages.Any(message => message.Role == ChatRole.Tool))
            {
                yield return new TextContent("Wrote README.md");
                yield break;
            }

            var name = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n.Contains("Write", StringComparison.OrdinalIgnoreCase))
                ?? "WriteFileAsync";

            yield return new FunctionCallContent(
                "call-write",
                name,
                new Dictionary<string, object?>
                {
                    ["path"] = "README.md",
                    ["contents"] = "janus-0.1\n"
                });
        }
    }

    private sealed class PlanThenWriteChatClient : IChatClient
    {
        private bool _planned;
        private bool _wrote;

        public ChatClientMetadata Metadata { get; } = new("scripted-plan");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(messages, options).ToList())]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(messages, options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private IEnumerable<AIContent> Collect(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            if (_wrote)
            {
                yield return new TextContent("Wrote README.md");
                yield break;
            }

            if (!_planned)
            {
                _planned = true;
                var name = options?.Tools?
                    .OfType<AIFunction>()
                    .Select(tool => tool.Name)
                    .FirstOrDefault(n => n.Contains("UpdatePlan", StringComparison.OrdinalIgnoreCase))
                    ?? "UpdatePlanAsync";
                yield return new FunctionCallContent(
                    "call-plan",
                    name,
                    new Dictionary<string, object?>
                    {
                        ["title"] = "Ship the edit",
                        ["steps"] = "in_progress: Write README"
                    });
                yield break;
            }

            _wrote = true;
            var write = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n.Contains("Write", StringComparison.OrdinalIgnoreCase))
                ?? "WriteFileAsync";
            yield return new FunctionCallContent(
                "call-write",
                write,
                new Dictionary<string, object?>
                {
                    ["path"] = "README.md",
                    ["contents"] = "janus-0.1\n"
                });
        }
    }

    [Fact]
    public async Task EchoMcpToolEmitsToolCallAfterApproval()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        await using var mcp = new EchoMcpClient();
        var engine = new CodingLiteTurnEngine(new EchoMcpChatClient(), new CodingLiteMode(), mcp);
        var request = new TurnRequest("t1", "turn1", workspace, "echo janus-0.5", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.McpTool));
        var approval = events.OfType<ApprovalRequestedEvent>().First(e => e.Kind == ApprovalKind.McpTool);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        await run;

        var call = Assert.Single(events.OfType<ToolCallEvent>());
        Assert.Equal("env", call.Server);
        Assert.Equal("echo", call.Name);
        Assert.Equal("janus-0.5", call.Arguments);
        Assert.Equal(CommandExecutionStatus.Completed, call.Status);
        Assert.Equal("janus-0.5", call.Output);
    }

    [Fact]
    public async Task GrantedMcpToolSkipsApproval()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-mcp-grant-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.McpTool);
        await using var mcp = new EchoMcpClient();
        var engine = new CodingLiteTurnEngine(new EchoMcpChatClient(), new CodingLiteMode(), mcp);
        var request = new TurnRequest("t1", "turn1", workspace, "echo janus-0.5", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.DoesNotContain(events, ev => ev is ApprovalRequestedEvent);
        Assert.Contains(events, e => e is ToolCallEvent call && call.Output == "janus-0.5");
    }

    [Fact]
    public async Task TwoEchoMcpServersEmitDistinctToolCalls()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-coding-mcp-two-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.McpTool);
        var engine = new CodingLiteTurnEngine(
            new TwoEchoMcpChatClient(),
            new CodingLiteMode(),
            [new EchoMcpClient("env"), new EchoMcpClient("env2")]);
        var request = new TurnRequest("t1", "turn1", workspace, "echo both", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var calls = events.OfType<ToolCallEvent>().ToList();
        Assert.Contains(calls, call => call.Server == "env" && call.Name == "echo" && call.Output == "from-env");
        Assert.Contains(calls, call => call.Server == "env2" && call.Name == "echo" && call.Output == "from-env2");
        Assert.Equal(2, calls.Count);
    }

    private sealed class EchoMcpChatClient : IChatClient
    {
        private bool _called;

        public ChatClientMetadata Metadata { get; } = new("scripted-mcp");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(messages, options).ToList())]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(messages, options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private IEnumerable<AIContent> Collect(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            if (_called)
            {
                yield return new TextContent("Echoed janus-0.5");
                yield break;
            }

            _called = true;
            var name = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n.Contains("echo", StringComparison.OrdinalIgnoreCase))
                ?? "mcp_echo";
            yield return new FunctionCallContent(
                "call-echo",
                name,
                new Dictionary<string, object?> { ["text"] = "janus-0.5" });
        }
    }

    private sealed class TwoEchoMcpChatClient : IChatClient
    {
        private int _calls;

        public ChatClientMetadata Metadata { get; } = new("scripted-mcp-two");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, Collect(options).ToList())]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var content in Collect(options))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }

        private IEnumerable<AIContent> Collect(ChatOptions? options)
        {
            var names = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).ToList() ?? [];
            Assert.Contains("mcp_echo", names);
            Assert.Contains("mcp_env2_echo", names);
            Assert.DoesNotContain(names, name => name != "mcp_echo" && name.EndsWith("mcp_echo", StringComparison.Ordinal));
            if (_calls == 0)
            {
                _calls++;
                yield return new FunctionCallContent(
                    "call-echo-env",
                    "mcp_echo",
                    new Dictionary<string, object?> { ["text"] = "from-env" });
                yield break;
            }

            if (_calls == 1)
            {
                _calls++;
                yield return new FunctionCallContent(
                    "call-echo-env2",
                    "mcp_env2_echo",
                    new Dictionary<string, object?> { ["text"] = "from-env2" });
                yield break;
            }

            yield return new TextContent("echoed both");
        }
    }
}
