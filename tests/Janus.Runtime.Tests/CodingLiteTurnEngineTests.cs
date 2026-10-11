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
        var engine = new CodingLiteTurnEngine(new WriteThenDoneChatClient());
        var request = new TurnRequest("t1", "turn1", workspace, "write readme", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        var run = Task.Run(async () =>
        {
            await foreach (var ev in engine.RunAsync(request, approvals, mailbox, CancellationToken.None))
            {
                events.Add(ev);
            }
        });

        await WaitFor(() => events.OfType<ApprovalRequestedEvent>().Any(e => e.Kind == ApprovalKind.WriteFile));
        mailbox.Post("please mention STEER-TOKEN");
        var approval = events.OfType<ApprovalRequestedEvent>().First(e => e.Kind == ApprovalKind.WriteFile);
        Assert.True(approvals.TryResolve(approval.ApprovalId, true));
        await run;

        Assert.Contains(events, e => e is AgentMessageEvent message && message.Text.Contains("STEER-TOKEN"));
    }

    [Fact]
    public async Task HarnessAgentRunsMultipleToolRoundsInOneTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-harness-loop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "hello");
        var approvals = new ApprovalGate();
        approvals.Grant("t1", ApprovalKind.WriteFile);
        var client = new ReadThenWriteChatClient();
        var engine = new CodingLiteTurnEngine(client);
        var request = new TurnRequest("t1", "turn1", workspace, "read then write", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, approvals, new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.True(client.SampleCount >= 2);
        Assert.Contains(client.Stacks, stack => stack.Contains("HarnessAgent", StringComparison.Ordinal));
        Assert.Single(events.OfType<TurnStartedEvent>());
        Assert.Single(events.OfType<TurnCompletedEvent>());
        Assert.All(events, ev => Assert.Equal("turn1", ev.TurnId));
        Assert.Contains(events, e => e is FileChangeEvent file && file.Status == FileChangeStatus.Applied);
    }

    [Fact]
    public async Task MaxIterationsFailsTheTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-harness-max-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "hello");
        var engine = new CodingLiteTurnEngine(
            new AlwaysReadChatClient(),
            harness: new HarnessRuntimeSettings(2, null, null));
        var request = new TurnRequest("t1", "turn1", workspace, "loop", new CodingLiteMode());
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        var failed = Assert.Single(events.OfType<TurnFailedEvent>());
        Assert.Contains("max iterations", failed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(events, e => e is TurnCompletedEvent);
    }

    [Fact]
    public async Task CommandTimeoutFailsCommandAndFinishesTurn()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "janus-harness-timeout-" + Guid.NewGuid().ToString("N"));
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
        Assert.Contains(events, e => e is TurnCompletedEvent or TurnFailedEvent);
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
        var engine = new CodingLiteTurnEngine(
            new RecordingTextChatClient("done"),
            compact: new CompactSettings(999999, null),
            harness: new HarnessRuntimeSettings(40, 80, 20));
        var request = new TurnRequest("t1", "turn3", workspace, "what was that?", new CodingLiteMode(), history);
        var events = new List<RuntimeEvent>();

        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), CancellationToken.None))
        {
            events.Add(ev);
        }

        Assert.Contains(events, e => e is CompactionEvent);
        Assert.Contains(events, e => e is TurnCompletedEvent);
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


    private sealed class ReadThenWriteChatClient : IChatClient
    {
        private int _calls;

        public int SampleCount => _calls;
        public List<string> Stacks { get; } = [];
        public ChatClientMetadata Metadata { get; } = new("harness-loop");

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
            Stacks.Add(Environment.StackTrace);
            var call = _calls++;
            if (call == 0)
            {
                var read = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Read", StringComparison.OrdinalIgnoreCase)) ?? "ReadFile";
                yield return new FunctionCallContent("call-read", read, new Dictionary<string, object?> { ["path"] = "notes.txt" });
                yield break;
            }

            if (call == 1)
            {
                var write = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Write", StringComparison.OrdinalIgnoreCase)) ?? "WriteFileAsync";
                yield return new FunctionCallContent("call-write", write, new Dictionary<string, object?> { ["path"] = "README.md", ["contents"] = "janus-0.1\n" });
                yield break;
            }

            yield return new TextContent("read then wrote");
        }
    }

    private sealed class AlwaysReadChatClient : IChatClient
    {
        public ChatClientMetadata Metadata { get; } = new("always-read");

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

        private static IEnumerable<AIContent> Collect(ChatOptions? options)
        {
            var read = options?.Tools?.OfType<AIFunction>().Select(tool => tool.Name).FirstOrDefault(n => n.Contains("Read", StringComparison.OrdinalIgnoreCase)) ?? "ReadFile";
            yield return new FunctionCallContent("call-read-" + Guid.NewGuid().ToString("N"), read, new Dictionary<string, object?> { ["path"] = "notes.txt" });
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

    private sealed class RecordingTextChatClient : IChatClient
    {
        private readonly string _reply;

        public RecordingTextChatClient(string reply) => _reply = reply;

        public ChatClientMetadata Metadata { get; } = new("recording-text");

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, _reply)]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, _reply);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceType == typeof(ChatClientMetadata) ? Metadata : null;

        public void Dispose()
        {
        }
    }

    private sealed class WriteThenDoneChatClient : IChatClient
    {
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
