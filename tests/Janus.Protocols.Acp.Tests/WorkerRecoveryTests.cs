using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp.Tests;

public partial class AcpAttachTests
{
    private sealed class OfflineModel(Func<int, AIContent> next, bool partial = false) : IChatClient
    {
        public int Calls { get; private set; }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (partial && Calls == 0) yield return new ChatResponseUpdate(ChatRole.Assistant, "interrupted draft");
            var content = next(++Calls);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content])
                { FinishReason = content is FunctionCallContent ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop };
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    // A fresh worker includes process startup plus model and shell roundtrips.
    // Return any terminal state immediately so failures surface with their actual diagnostics.
    private static async Task<Turn> WorkerTurn(JanusHost host, string id, int index = 0)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            if (host.FindSession(id)?.Turns.ElementAtOrDefault(index) is { Status.IsInProgress: false } turn)
                return turn;
            await Task.Delay(30, timeout.Token);
        }
    }

    private static async Task WithWorker(IChatClient model, Func<JanusHost, string, Task> run, bool responses = false,
        string? vision = null)
    {
        var (data, workspace, port) = NewEndpoint("worker-recovery");
        try
        {
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => model);
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "test-only",
                ["JANUS_MODEL"] = responses ? "openai/gpt-6.3-astra" : "offline-model",
                ["JANUS_BASE_URL"] = responses ? "https://ai-gateway.kilo.ai/api/v1" : $"http://127.0.0.1:{port}/never-connect"
            }, ProviderCatalog.Empty with { ModelRoutes = new(Vision:vision) });
            await using var gateway = await LocalAhp.ListenAsync(data, engine, port, providers: () => providers);
            var host = gateway.Host!;
            var id = host.CreateSession("recovery", workspace);
            Assert.True(host.SetSessionApprovalPolicy(id, "bypass", out var error), error);
            Assert.True(host.TryStartTurn(id, "verify", out error), error);
            await run(host, id);
            Assert.DoesNotContain("private-detail", await File.ReadAllTextAsync(Path.Combine(data, "rollout.jsonl")));
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public async Task WorkerReceivesResponsesCapabilityAndReportsAppendOnlyProgress()
    {
        var model = new OfflineModel(i => i switch
        {
            1 => new FunctionCallContent("plan", "TaskCreate", new Dictionary<string, object?>
                { ["id"]="a", ["label"]="task-note-private" }),
            2 => new FunctionCallContent("read", "ListDir", new Dictionary<string,object?>()),
            3 => new FunctionCallContent("update", "TaskUpdate", new Dictionary<string,object?>
                { ["id"]="a", ["status"]="completed" }),
            _ => new TextContent("done")
        });
        await WithWorker(model, async (host,id) =>
        {
            var turn = await WorkerTurn(host,id);
            Assert.True(turn.Status.IsCompleted, turn.ErrorOrNull);
            var attempts = turn.Items.OfType<Item.ModelAttempt>().ToArray();
            Assert.Equal(4,attempts.Length);
            foreach (var attempt in attempts.Skip(1))
            {
                Assert.DoesNotContain("task-note-private",attempt.metadata);
                var prefix = JsonSerializer.Deserialize<JsonElement>(attempt.metadata).GetProperty("Prefix");
                Assert.Equal("append",prefix.GetProperty("Change").GetString());
                Assert.Equal(prefix.GetProperty("PreviousMessages").GetInt32(),prefix.GetProperty("SharedMessages").GetInt32());
                Assert.Equal(JsonValueKind.Null,prefix.GetProperty("FirstChangedMessage").ValueKind);
            }
        }, responses:true);
    }

    [Theory]
    [InlineData(null,"当前模型")]
    [InlineData("off","已关闭")]
    [InlineData("missing/eyes","imageInput")]
    public async Task WorkerPreservesVisionAvailabilityAndDoesNotReopenFinishedChecks(string? vision,string reason)
    {
        var model = new OfflineModel(i => i switch
        {
            1 => new FunctionCallContent("plan","TaskCreate",new Dictionary<string,object?>
                { ["id"]="v", ["label"]="验证功能" }),
            2 => new FunctionCallContent("look","DeclareBehavior",new Dictionary<string,object?>
                { ["id"]="board", ["kind"]="visual", ["behavior"]="Board visible", ["checkId"]="vision-board",
                  ["scope"]="desktop", ["caseName"]="board" }),
            3 => new FunctionCallContent("run","RunCommand",new Dictionary<string,object?>
                { ["command"]="echo PASS legal", ["checkId"]="moves", ["scope"]="rules", ["expectedChecks"]=1 }),
            4 => new FunctionCallContent("close","TaskUpdate",new Dictionary<string,object?>
                { ["id"]="v", ["status"]="completed" }),
            _ => new TextContent("运行：dotnet run")
        });
        await WithWorker(model,async (host,id) =>
        {
            var turn=await WorkerTurn(host,id);
            Assert.True(turn.Status.IsCompleted,turn.ErrorOrNull);
            Assert.Equal(5,model.Calls);
            var review=Assert.Single(turn.Items.OfType<Item.ToolCall>(),t=>t.name=="ReviewNeeded");
            Assert.Equal(vision=="off" ? "visual-pending" : "visual-pending,environment",review.arguments);
            Assert.Contains(reason,review.output);
            Assert.True(GoalProgress.current(host.FindSession(id)!).ReviewOnly);
            var status = GoalProgress.deliveryStatus(host.FindSession(id)!);
            Assert.NotNull(status);
            Assert.Contains("视觉待验收",status.Value);
        },vision:vision);
    }

    private sealed class RejectingGateway(int status, string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal("https://ai-gateway.kilo.ai/api/v1/responses", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    [Theory]
    [InlineData(403, """{"error":"Request not allowed","error_type":"account_restricted","message":"private-detail"}""", "account_restricted")]
    [InlineData(401, """{"error":"invalid_token","success":false,"message":"private-detail"}""", "invalid_token")]
    [InlineData(403, """{"error":"invalid_token","message":"account_restricted private-detail"}""", null)]
    [InlineData(401, """{"message":"invalid_token private-detail"}""", null)]
    [InlineData(403, "private-detail", null)]
    public async Task WorkerPreservesOnlyRecognizedKiloRejections(int status, string body, string? code)
    {
        using var handler = new RejectingGateway(status, body);
        using var http = new HttpClient(handler);
        var settings = new ModelSettings("test-only", "openai/gpt-6.3-astra", "https://ai-gateway.kilo.ai/api/v1", "kilo-gateway");
        using var client = ChatClientFactory.CreateChatClient(settings, "session", http);
        await WithWorker(client, async (host, id) =>
        {
            var turn = await WorkerTurn(host, id);
            Assert.Equal(1, handler.Calls);
            Assert.Contains($"HTTP {status}", turn.ErrorOrNull);
            if (code == null) Assert.Equal($"模型请求失败（HTTP {status}）。", turn.ErrorOrNull);
            else Assert.Contains(code, turn.ErrorOrNull);
        }, responses: true);
    }

    [Theory]
    [InlineData(503, true)]
    [InlineData(429, true)]
    [InlineData(0, true)]
    [InlineData(403, false)]
    public async Task WorkerPreservesModelFailureCategory(int status, bool retry)
    {
        var model = new OfflineModel(i => i > 1 ? new TextContent("done") : status == 0
            ? throw new IOException("private-detail")
            : throw new HttpRequestException("private-detail", null, (HttpStatusCode)status), partial: status == 0);
        await WithWorker(model, async (host, id) =>
        {
            var turn = await WorkerTurn(host, id);
            Assert.DoesNotContain(turn.Items.OfType<Item.AgentMessage>(), a => a.text.Contains("interrupted draft"));
            Assert.Equal(retry ? 2 : 1, model.Calls);
            Assert.Equal(retry, turn.Status.IsCompleted);
            if (retry) Assert.Contains(turn.Items.OfType<Item.ModelAttempt>(), a => a.phase == "Recovered");
            else Assert.Contains("HTTP 403", turn.ErrorOrNull);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkerRecoveryRetainsFailedChecksAndEdits(bool retry)
    {
        var model = new OfflineModel(i => i switch
        {
            1 => new FunctionCallContent("write", "WriteFile", new Dictionary<string, object?>
                { ["path"] = "app.cs", ["contents"] = "original" }),
            2 => new FunctionCallContent("declare", "DeclareBehavior", new Dictionary<string, object?>
                { ["id"] = "response", ["kind"] = "interaction", ["behavior"] = "Automatic reply",
                    ["checkId"] = "flow", ["scope"] = "desktop", ["caseName"] = "reply" }),
            3 => new FunctionCallContent("fail", "RunCommand", new Dictionary<string, object?>
                { ["command"] = "echo FAIL reply", ["checkId"] = "flow", ["scope"] = "desktop", ["expectedChecks"] = 1 }),
            4 => throw new InvalidOperationException("private-detail"),
            5 => new FunctionCallContent("run", "RunCommand", new Dictionary<string, object?>
                { ["command"] = "echo PASS unrelated", ["checkId"] = "unit", ["scope"] = "rules", ["expectedChecks"] = 1 }),
            _ => new TextContent("done")
        });
        await WithWorker(model, async (host, id) =>
        {
            var first = await WorkerTurn(host, id);
            Assert.True(first.Status.IsFailed);
            Assert.Contains(first.Items.OfType<Item.ToolCall>(), t => t.name == "Verification" && t.output.Contains("flow/desktop v1"));
            if (retry) File.WriteAllText(Path.Combine(host.FindSession(id)!.Workspace, "app.cs"), "external");
            Assert.True(host.TryRecoverTurn(id, first.Id, retry, out var problem), problem);
            var turn = await WorkerTurn(host, id, 1);
            Assert.True(turn.Status.IsCompleted, turn.ErrorOrNull);
            var evidence = Assert.Single(turn.Items.OfType<Item.ToolCall>(), t => t.name == "Evidence");
            Assert.Contains(turn.Items.OfType<Item.ToolCall>(), t => t.name == "Verification" && t.output.Contains("unit/rules v1"));
            Assert.Contains("Automatic reply", evidence.output);
            Assert.Contains("flow/desktop/reply · 失败", evidence.output);
            Assert.Equal("review", evidence.arguments);
            Assert.Contains(retry ? "app.cs · 编辑后内容已变" : "app.cs · 与末次编辑一致", evidence.output);
        });
    }
}
