using System.Net;
using System.Runtime.CompilerServices;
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

    private static async Task WithWorker(OfflineModel model, Func<JanusHost, string, Task> run)
    {
        var (data, workspace, port) = NewEndpoint("worker-recovery");
        try
        {
            var engine = HostEngines.Create(false, isolateSessions: true, modelClient: () => model);
            var providers = ProviderResolution.Isolated(new Dictionary<string, string?>
            {
                ["JANUS_API_KEY"] = "test-only", ["JANUS_MODEL"] = "offline-model",
                ["JANUS_BASE_URL"] = $"http://127.0.0.1:{port}/never-connect"
            });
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
