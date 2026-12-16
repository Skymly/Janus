using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public sealed class ArtifactTurnTests : IDisposable
{
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("janus-artifact-");
    private TurnRequest Request => new("thread", "turn", _workspace.FullName, "draw", new CodingLiteMode(),
        ApprovalPolicy: ApprovalPolicyKind.Bypass);
    private string FileName(string name) => Path.Combine(_workspace.FullName, name);
    public void Dispose() => _workspace.Delete(true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BudgetExhaustionStopsUnexecutedTools(bool time)
    {
        var model = new Model(_ => [new FunctionCallContent("s", "WriteFile",
            new Dictionary<string, object?> { ["path"]="never.txt", ["contents"]="never" }),
            new UsageContent(new UsageDetails { InputTokenCount = 400, OutputTokenCount = 90 })], time);
        await using var engine = new CodingLiteTurnEngine(model, harness: new HarnessRuntimeSettings(
            6, null, null, MaxTurnMs: time ? 100 : 0, MaxTurnOutputTokens: time ? 0 : 50));
        var events = new List<RuntimeEvent>();
        await foreach (var e in engine.RunAsync(Request, new ApprovalGate(), new SteerMailbox(), default)) events.Add(e);
        Assert.Contains(time ? "time budget" : "output budget", Assert.IsType<TurnFailedEvent>(events.Last()).Error);
        Assert.False(File.Exists(FileName("never.txt")));
        Assert.DoesNotContain(events, e => e is TurnCompletedEvent);
    }

    [Fact]
    public async Task ContextJumpAndReadOnlyStallAreVisibleWithoutToolPayloads()
    {
        var model = new Model(i => i < 3 ? [new FunctionCallContent("c" + i, "ListDir", new Dictionary<string, object?>()),
            new UsageContent(new UsageDetails { InputTokenCount = i == 1 ? 1000 : 80000 })] : [new TextContent("done")]);
        var events = await Run(model, settings: new HarnessRuntimeSettings(6, null, null, NoProgressIterations: 2));
        Assert.Contains(model.Calls.Last(), m => m.Text.Contains("[Loop Guard]"));
        Assert.Contains(model.Calls.Last(), m => m.Text.Contains("[Context]"));
        Assert.Equal(79000, events.OfType<TurnUsageEvent>().Last().Growth);
        Assert.Equal(2, events.OfType<TurnUsageEvent>().Last().GrowthStep);
    }

    [Fact]
    public async Task BurstStreamingKeepsFinalOrderedTextWithoutThousandsOfFullSnapshots()
    {
        var model = new Model(_ => [], burst: true);
        var events = await Run(model);
        var thoughts = events.OfType<ReasoningEvent>().ToList();
        var replies = events.OfType<AgentMessageEvent>().ToList();
        Assert.InRange(thoughts.Count, 2, 100);
        Assert.InRange(replies.Count, 2, 100);
        Assert.Equal(new string('x', 2000), thoughts.Last().Text);
        Assert.Equal(new string('y', 2000), replies.Last().Text);
        Assert.True(events.IndexOf(thoughts.Last()) < events.IndexOf(replies.First()));
    }

    private sealed class Model(Func<int, AIContent[]> respond, bool stall = false, bool burst = false) : IChatClient
    {
        public List<ChatMessage[]> Calls { get; } = [];
        public List<string[]> Tools { get; } = [];
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (stall) await Task.Delay(5000, cancellationToken);
            Calls.Add(messages.ToArray());
            Tools.Add(options?.Tools?.OfType<AIFunction>().Select(f => f.Name).ToArray() ?? []);
            if (burst)
            {
                for (int i = 0; i < 2000; i++)
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent("x")]);
                for (int i = 0; i < 2000; i++)
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "y");
                yield break;
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, respond(Calls.Count));
            await Task.CompletedTask;
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private async Task<List<RuntimeEvent>> Run(Model model, TurnRequest? request = null, HarnessRuntimeSettings? settings = null)
    {
        await using var engine = new CodingLiteTurnEngine(model, harness: settings);
        var events = new List<RuntimeEvent>();
        var approvals = new ApprovalGate();
        await foreach (var e in engine.RunAsync(request ?? Request, approvals, new SteerMailbox(), default))
        {
            if (e is ApprovalRequestedEvent ask)
            {
                Assert.Equal(ApprovalKind.SendImage, ask.Kind);
                Assert.True(ask.SingleUse);
                Assert.True(approvals.TryResolve(ask.ApprovalId, true));
            }
            events.Add(e);
        }
        Assert.IsType<TurnCompletedEvent>(events.Last());
        return events;
    }

    [Fact]
    public async Task BatchBudgetBoundsTheActualNextRequestAndTracesOnlyReadMetadata()
    {
        File.WriteAllText(FileName("long"), "PRIVATE-FILE-" + new string('中', 100_000));
        File.WriteAllBytes(FileName("image"), [137,80,78,71,13,10,26,10,0,0]);
        var model = new Model(i => i == 1
            ? Enumerable.Range(0, 6).Select(n => (AIContent)new FunctionCallContent($"c{n}", "ReadFile",
                new Dictionary<string, object?> { ["path"] = n == 5 ? "image" : "long" })).ToArray()
            : [new TextContent("done")]);
        var events = await Run(model);
        var sent = model.Calls[1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(c => c.Result!.ToString()!).ToArray();
        Assert.Equal(6, sent.Length);
        Assert.Contains("image/png", sent[5]);
        Assert.All(sent.Take(5), s => Assert.Contains("truncated; startChar=", s));
        Assert.True(sent.Sum(s => Encoding.UTF8.GetByteCount(s)) <= 48 * 1024);
        var reads = events.OfType<ToolCallEvent>().Where(e => e.Name == "ReadFile").ToArray();
        Assert.Equal(6, reads.Length);
        Assert.All(reads, e => Assert.DoesNotContain("PRIVATE-FILE-", e.ToString()));
    }

    [Fact]
    public async Task RenamedPngAndInvalidTextAreNotReturnedAsCode()
    {
        File.WriteAllBytes(FileName("picture.cs"), [137,80,78,71,13,10,26,10,0,0,0,0,65]);
        File.WriteAllBytes(FileName("bad"), [65,66,255,254]);
        File.WriteAllText(FileName("good"), "零\n中文", Encoding.Unicode);
        File.WriteAllText(FileName("long"), new string('x', 3_000_000));
        using var tools = new WorkspaceTools(Request, new ApprovalGate(), _ => Task.CompletedTask, default,
            limits: new WorkspaceToolLimits(1000, 500, 200));
        foreach (var result in new[] { tools.ReadFile("picture.cs"), await tools.ReadFileAsync("picture.cs", 1, 1) })
        {
            Assert.Contains("image/png", result);
            Assert.Contains("13 bytes", result);
            Assert.DoesNotContain('\uFFFD', result);
        }
        Assert.Contains("binary", tools.ReadFile("bad"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2|中文", await tools.ReadFileAsync("good", 2, 2));
        Assert.Contains("1|xxx", await tools.ReadFileAsync("long", 1, 1));
        Assert.Contains("truncated", await tools.ReadFileAsync("long", 1, 1));
    }
}
