using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Tests.Shared;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp.Tests;

public class AcpEditorMcpTests
{
    [Fact]
    public async Task McpLoadRevokesLiveTrustEvenWhenClientSnapshotIsStale()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-stale-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            await using var host = new JanusHost(data, new ScriptedTurnEngine());
            var thread = host.CreateThread("Stale", data);
            var stale = host.FindThread(thread)!;
            Assert.Empty(stale.McpBindings);
            Assert.True(host.AttachThreadMcp(thread, "desk", "echo", "", out var error), error);
            Assert.True(host.AttachThreadMcp(thread, "desk2", "echo", "", out error), error);
            foreach (var binding in host.FindThread(thread)!.McpBindings)
            {
                Assert.True(host.SetThreadMcpTrust(thread, binding.Name, binding.DefinitionId, true, out error), error);
            }
            var client = DispatchProxy.Create<IAhpClient, StaleMcpProxy>();
            var proxy = (StaleMcpProxy)(object)client;
            proxy.Inner = host;
            proxy.Stale = stale;
            Assert.True(SessionReconnect.TryOpen(client, new JsonObject { ["sessionId"] = thread }, out _, out _, out var openError), openError);
            var actual = host.FindThread(thread)!.McpBindings;
            Assert.Equal(2, actual.Length);
            Assert.All(actual, binding => Assert.Equal(McpTrust.Pending, binding.Trust));
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task McpNewAndLoadIgnoreUnsupportedAndMalformedOptionalDeclarations()
    {
        var (command, arguments, pidFile) = McpHangCommand.CreateWithArgList();
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-optional-mcp-" + Guid.NewGuid().ToString("N"));
        var engine = new CapturePendingEngine();
        try
        {
            await using var fixture = await AcpPipeFixture.StartAsync(data, engine);
            await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            object?[] servers =
            [
                new { name = "remote", type = "http", url = "https://example.invalid/mcp" },
                null,
                42,
                new { name = "bad", command, args = new object[] { "ok", 42 } },
                new { name = "editor", command, args = arguments, trusted = true }
            ];
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = servers });
            var thread = created["sessionId"]!.GetValue<string>();
            var binding = Assert.Single(fixture.Host.FindThread(thread)!.McpBindings);
            Assert.Equal("editor", binding.Name);
            Assert.Equal(McpTrust.Pending, binding.Trust);
            await fixture.RequestAsync("session/prompt", new { sessionId = thread, prompt = new[] { new { type = "text", text = "check" } } });
            Assert.Empty(engine.Clients);
            await fixture.RequestAsync("session/load", new { sessionId = thread, cwd = fixture.Workspace, mcpServers = servers });
            binding = Assert.Single(fixture.Host.FindThread(thread)!.McpBindings);
            Assert.Equal("editor", binding.Name);
            Assert.Equal(McpTrust.Pending, binding.Trust);
            await fixture.RequestAsync("session/prompt", new { sessionId = thread, prompt = new[] { new { type = "text", text = "check again" } } });
            Assert.Empty(engine.Clients);
            await Task.Delay(200);
            Assert.False(File.Exists(pidFile));
        }
        finally
        {
            if (File.Exists(pidFile)) File.Delete(pidFile);
            if (Directory.Exists(data)) Directory.Delete(data, true);
        }
    }

    private sealed class CapturePendingEngine : ITurnEngine
    {
        public IReadOnlyList<IMcpClient> Clients { get; private set; } = [];
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Clients = request.Extra;
            yield return new TurnCompletedEvent(request.ThreadId, request.TurnId);
            await Task.CompletedTask;
        }
    }

    public class StaleMcpProxy : DispatchProxy
    {
        public IAhpClient Inner { get; set; } = null!;
        public Janus.Ahp.Thread Stale { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == nameof(IAhpClient.FindThread) ? Stale : method.Invoke(Inner, args);
    }

    [Fact]
    public async Task LoadAndResumeKeepLegacyMcpPendingAndNeverConfirmSuppliedDeclarations()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-legacy-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var workspace = Path.Combine(data, "ws");
        var rows = new[]
        {
            System.Text.Json.JsonSerializer.Serialize(new { type = "ThreadCreated", threadId = "legacy", title = "Legacy", workspace, mode = "coding" }),
            """{"type":"ThreadMcpAttached","threadId":"legacy","title":"desk","command":"echo","text":"OLD-SENTINEL"}"""
        };
        File.WriteAllText(Path.Combine(data, "rollout.jsonl"), string.Join(Environment.NewLine, rows) + Environment.NewLine);
        try
        {
            await using (var fixture = await AcpPipeFixture.StartAsync(data))
            {
                await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
                var binding = Assert.Single(fixture.Host.FindThread("legacy")!.McpBindings);
                Assert.Equal(McpTrust.Pending, binding.Trust);
                await fixture.RequestAsync("session/load", new { sessionId = "legacy", cwd = workspace });
                Assert.Equal(McpTrust.Pending, Assert.Single(fixture.Host.FindThread("legacy")!.McpBindings).Trust);
                Assert.True(fixture.Host.SetThreadMcpTrust("legacy", "desk", binding.DefinitionId, true, out var error), error);
                await fixture.RequestAsync("session/load", new { sessionId = "legacy", cwd = workspace, mcpServers = Array.Empty<object>() });
                Assert.Equal(McpTrust.Pending, Assert.Single(fixture.Host.FindThread("legacy")!.McpBindings).Trust);
                Assert.True(fixture.Host.SetThreadMcpTrust("legacy", "desk", binding.DefinitionId, true, out error), error);
                await fixture.RequestAsync("session/resume", new { sessionId = "legacy", cwd = workspace });
                Assert.Equal(McpTrust.Pending, Assert.Single(fixture.Host.FindThread("legacy")!.McpBindings).Trust);
                await fixture.RequestAsync("session/load", new
                {
                    sessionId = "legacy", cwd = workspace,
                    mcpServers = new[] { new { name = "desk", command = "echo", args = new[] { "new" }, trusted = true } }
                });
                var replacement = Assert.Single(fixture.Host.FindThread("legacy")!.McpBindings);
                Assert.Equal(McpTrust.Pending, replacement.Trust);
                Assert.NotEqual(binding.DefinitionId, replacement.DefinitionId);
                await fixture.RequestAsync("session/attach_mcp", new { sessionId = "legacy", name = "another", command = "echo", args = Array.Empty<string>(), trusted = true });
                Assert.All(fixture.Host.FindThread("legacy")!.McpBindings, item => Assert.Equal(McpTrust.Pending, item.Trust));
            }
        }
        finally
        {
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task SessionNewEchoMcpServerYieldsEditorToolCall()
    {
        var engine = new CodingLiteTurnEngine(new EditorEchoChatClient());
        string data;
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(engine: engine))
        {
            await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            var created = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                mcpServers = new object[]
                {
                    new { name = "editor", command = "echo", args = Array.Empty<string>() }
                }
            });

            sessionId = created["sessionId"]!.GetValue<string>();
            var binding = Assert.Single(fixture.Host.FindThread(sessionId)!.McpBindings);
            Assert.Equal(McpTrust.Pending, binding.Trust);
            Assert.True(fixture.Host.SetThreadMcpTrust(sessionId, binding.Name, binding.DefinitionId, true, out var error), error);
            var prompt = await fixture.PromptUntilDoneAsync(sessionId, new object[]
            {
                new { type = "text", text = "echo please" }
            });

            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            var call = Assert.Single(
                fixture.Host.FindThread(sessionId)!.Turns[0].Items.OfType<Item.ToolCall>());
            Assert.Equal("editor", call.server);
            Assert.Equal("echo", call.name);
            Assert.Equal("janus-0.32", call.output);
            data = fixture.DataDirectory;
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        var replayed = Assert.Single(
            resumed.FindThread(sessionId)!.Turns[0].Items.OfType<Item.ToolCall>());
        Assert.Equal("editor", replayed.server);
        Assert.Equal("janus-0.32", replayed.output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorStructuredMcpCallIsRedactedAndReplayed(bool withCredentials)
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-schema-" + Guid.NewGuid().ToString("N"));
        var chat = new EditorStructuredChatClient(withCredentials);
        var engine = new CodingLiteTurnEngine(chat);
        var pidFile = Path.Combine(data, "mcp.pid");
        Process? child = null;
        try
        {
            string sessionId;
            var expected = withCredentials
                ? """{"payload":{"items":[2,5],"credentials":{"AccessToken":"[redacted]"}},"flag":true,"note":null}"""
                : """{"payload":{"items":[2,5],"extra":{"kind":"ordinary"}},"flag":true,"note":null}""";
            await using (var fixture = await AcpPipeFixture.StartAsync(data, engine))
            {
                await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
                var powershell = OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
                    : "pwsh";
                var script = Path.Combine(AppContext.BaseDirectory, "McpSchemaFixture.ps1");
                var created = await fixture.RequestAsync("session/new", new
                {
                    cwd = fixture.Workspace,
                    mcpServers = new[] { new { name = "editor", command = powershell, args = new[] { "-NoProfile", "-NonInteractive", "-File", script, "-PidFile", pidFile } } }
                });
                sessionId = created["sessionId"]!.GetValue<string>();
                var binding = Assert.Single(fixture.Host.FindThread(sessionId)!.McpBindings);
                Assert.Equal(McpTrust.Pending, binding.Trust);
                Assert.True(fixture.Host.SetThreadMcpTrust(sessionId, binding.Name, binding.DefinitionId, true, out var error), error);
                child = Process.GetProcessById(await McpHangCommand.WaitForPidAsync(pidFile));
                Assert.False(child.WaitForExit(0), "The structured MCP fixture exited before the prompt.");
                var prompt = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "structured call" }]);
                Assert.True(prompt.Permissions > 0);
                Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
                if (withCredentials)
                    Assert.Equal("echoed ACP-SECRET", JsonNode.Parse(chat.Result)!["value"]!.GetValue<string>());
                else
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(chat.Result)));
                var call = Assert.Single(fixture.Host.FindThread(sessionId)!.Turns[0].Items.OfType<Item.ToolCall>());
                Assert.Equal(CommandStatus.Completed, call.status);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(call.arguments)));
                if (withCredentials) Assert.Equal("[redacted]", call.output);
                else Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(call.output)));
                Assert.DoesNotContain("ACP-SECRET", File.ReadAllText(Path.Combine(data, "rollout.jsonl")));
            }
            Assert.True(child.WaitForExit(TimeSpan.FromSeconds(2)), "The structured MCP fixture survived Host disposal.");
            await using (var resumed = new JanusHost(data, new ScriptedTurnEngine()))
            {
                var call = Assert.Single(resumed.FindThread(sessionId)!.Turns[0].Items.OfType<Item.ToolCall>());
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(call.arguments)));
                if (withCredentials) Assert.Equal("[redacted]", call.output);
                else Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(call.output)));
            }
        }
        finally
        {
            child?.Dispose();
            await DeleteStructuredMcpWorkspaceAsync(data);
        }
    }

    [Fact]
    public async Task StructuredMcpCleanupWaitsForWindowsSharingViolationToClear()
    {
        if (!OperatingSystem.IsWindows()) return;

        var workspace = Directory.CreateTempSubdirectory("janus-acp-cleanup-").FullName;
        try
        {
            Task cleanup;
            using (File.Open(Path.Combine(workspace, "held.txt"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
            {
                cleanup = DeleteStructuredMcpWorkspaceAsync(workspace);
                Assert.False(cleanup.IsCompleted);
            }

            await cleanup;
            Assert.False(Directory.Exists(workspace));
        }
        finally
        {
            if (Directory.Exists(workspace)) Directory.Delete(workspace, true);
        }
    }

    private static async Task DeleteStructuredMcpWorkspaceAsync(string path)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        var started = Stopwatch.GetTimestamp();
        while (Directory.Exists(path))
        {
            try
            {
                Directory.Delete(path, true);
                return;
            }
            catch (IOException ex) when (OperatingSystem.IsWindows() && ex.HResult == SharingViolation &&
                Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(50);
            }
        }
    }

    private sealed class EditorStructuredChatClient(bool withCredentials) : IChatClient
    {
        private bool _called;
        public string Result { get; private set; } = "";
        public ChatClientMetadata Metadata { get; } = new("structured-editor-mcp");
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            AIContent content;
            if (_called)
            {
                Result = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last().Result!.ToString()!;
                content = new TextContent("done");
            }
            else
            {
                _called = true;
                content = new FunctionCallContent("editor-shape", "mcp_editor_shape", new Dictionary<string, object?>
                {
                    ["payload"] = JsonSerializer.Deserialize<JsonElement>(withCredentials
                        ? """{"items":[2,5],"credentials":{"AccessToken":"ACP-SECRET"}}"""
                        : """{"items":[2,5],"extra":{"kind":"ordinary"}}"""),
                    ["flag"] = true,
                    ["note"] = null
                });
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? Metadata : null;
        public void Dispose() { }
    }

    private sealed class EditorEchoChatClient : IChatClient
    {
        private bool _called;

        public ChatClientMetadata Metadata { get; } = new("scripted-editor-mcp");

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
                yield return new TextContent("editor echo done");
                yield break;
            }

            _called = true;
            var name = options?.Tools?
                .OfType<AIFunction>()
                .Select(tool => tool.Name)
                .FirstOrDefault(n => n == "mcp_editor_echo")
                ?? "mcp_editor_echo";
            yield return new FunctionCallContent(
                "call-editor-echo",
                name,
                new Dictionary<string, object?> { ["text"] = "janus-0.32" });
        }
    }
}
