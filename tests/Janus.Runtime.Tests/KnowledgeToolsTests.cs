using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public class KnowledgeToolsTests
{
    [Fact]
    public async Task ToolLoopDisclosesKnowledgeProgressivelyAndRetainsItAfterCompaction()
    {
        using var f = new Fixture();
        var client = new LoopClient(round => round switch
        {
            0 => Call("LoadSkill", new() { ["skill"] = "workspace/review" }),
            1 => Call("ReadMemory", new() { ["id"] = "global/preferences" }),
            _ => new TextContent("done")
        });
        var engine = new CodingLiteTurnEngine(client, harness: new HarnessRuntimeSettings(5, 800, 200));
        var events = await Run(engine, f.Request);
        Assert.DoesNotContain("SKILL-BODY", client.Samples[0].Instructions);
        Assert.DoesNotContain("MEMORY-BODY", client.Samples[0].Instructions);
        Assert.Contains("SKILL-BODY", client.Samples[1].Instructions);
        Assert.DoesNotContain("MEMORY-BODY", client.Samples[1].Instructions);
        Assert.Contains("SKILL-BODY", client.Samples[2].Instructions);
        Assert.Contains("MEMORY-BODY", client.Samples[2].Instructions);
        Assert.Contains(events, ev => ev is CompactionEvent);
        Assert.DoesNotContain(client.Samples[2].Messages, message => message.Role == ChatRole.Tool);
        Assert.Contains(events, ev => ev is TurnCompletedEvent);
        Assert.Equal(new[] { "LoadSkill", "ReadMemory" }, events.OfType<CustomizationEvent>().Select(ev => ev.Operation));
        Assert.DoesNotContain("SKILL-BODY", JsonSerializer.Serialize(events.OfType<CustomizationEvent>()));
        Assert.DoesNotContain("MEMORY-BODY", JsonSerializer.Serialize(events.OfType<CustomizationEvent>()));
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("plan")]
    public async Task SelectedSkillLoadsBeforeFirstSampleAndReadOnlyToolsStayReadOnly(string mode)
    {
        using var f = new Fixture();
        var request = f.Request with { WorkMode = WorkModes.Resolve(mode), Customizations = f.Request.Customizations with { RequestedSkill = "workspace/review" } };
        var client = new LoopClient(_ => new TextContent("done"));
        var events = await Run(new CodingLiteTurnEngine(client), request);
        var sample = Assert.Single(client.Samples);
        Assert.Contains("SKILL-BODY", sample.Instructions);
        Assert.Contains("ReadFile", sample.Tools);
        Assert.Contains("LoadSkill", sample.Tools);
        Assert.Contains("ReadSkillResource", sample.Tools);
        Assert.Contains("ReadMemory", sample.Tools);
        Assert.Contains("SearchMemory", sample.Tools);
        Assert.Contains("LoadPathRules", sample.Tools);
        Assert.DoesNotContain("WriteMemory", sample.Tools);
        Assert.DoesNotContain("WriteFile", sample.Tools);
        Assert.DoesNotContain("RunCommand", sample.Tools);
        Assert.Equal("LoadSkill", Assert.Single(events.OfType<CustomizationEvent>()).Operation);
        var tools = f.Tools(request);
        Assert.Contains("unavailable", await tools.WriteMemoryAsync("global", "note", "READONLY"));
        Assert.Contains("unavailable", await tools.WriteFileAsync("a.txt", "READONLY"));
        Assert.Equal(0, f.Access.Writes);
        Assert.False(File.Exists(Path.Combine(f.Root, "a.txt")));
    }

    [Fact]
    public async Task SlashSkillInSteerLoadsBeforeTheNextSample()
    {
        using var f = new Fixture();
        var mailbox = new SteerMailbox();
        mailbox.Post("/skill workspace/review inspect");
        var client = new LoopClient(_ => new TextContent("done"));
        var engine = new CodingLiteTurnEngine(client);
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(f.Request, new ApprovalGate(), mailbox, CancellationToken.None)) events.Add(ev);
        Assert.Contains("SKILL-BODY", Assert.Single(client.Samples).Instructions);
        Assert.Equal("LoadSkill", Assert.Single(events.OfType<CustomizationEvent>()).Operation);
    }

    [Fact]
    public async Task AbsentSnapshotDoesNotAdvertiseCustomizationTools()
    {
        using var f = new Fixture();
        var client = new LoopClient(_ => new TextContent("done"));
        await Run(new CodingLiteTurnEngine(client), f.Request with { Customizations = CustomizationSnapshot.Empty });
        Assert.DoesNotContain("LoadSkill", client.Samples[0].Tools);
        Assert.DoesNotContain("WriteMemory", client.Samples[0].Tools);
    }

    [Fact]
    public async Task MemoryRequiresItsOwnApprovalEvenWithWriteFileGrantAndAutoPolicy()
    {
        using var f = new Fixture();
        var gate = new ApprovalGate();
        gate.Grant("t", ApprovalKind.WriteFile);
        var events = new List<RuntimeEvent>();
        var tools = f.Tools(f.Request with { ApprovalPolicy = ApprovalPolicyKind.Auto }, gate, ev =>
        {
            events.Add(ev);
            if (ev is ApprovalRequestedEvent approval)
            {
                Assert.Equal(0, f.Access.Writes);
                Assert.Equal(ApprovalKind.WriteMemory, approval.Kind);
                _ = gate.WaitAsync("t", approval.Kind, approval.ApprovalId, CancellationToken.None);
                Assert.True(gate.TryResolve(approval.ApprovalId, true));
            }
            return Task.CompletedTask;
        });
        var result = await tools.WriteMemoryAsync("global", "preferences", "PRIVATE-MEMORY-BODY");
        Assert.Contains("global/preferences", result);
        Assert.Equal(1, f.Access.Writes);
        Assert.Single(events.OfType<ApprovalRequestedEvent>());
        var serialized = string.Join("\n", events.Select(ev => JsonSerializer.Serialize(ev, ev.GetType())));
        Assert.DoesNotContain("PRIVATE-MEMORY-BODY", serialized);
        Assert.Contains(events, ev => ev is CustomizationEvent { Operation: "WriteMemory", Status: CommandExecutionStatus.Completed });
        Assert.Contains("PRIVATE-MEMORY-BODY", await tools.ReadMemoryAsync("global/preferences"));
    }

    [Fact]
    public async Task DeclineAndCancellationDoNotWriteMemory()
    {
        using var f = new Fixture();
        var gate = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        var tools = f.Tools(gate: gate, emit: ev =>
        {
            events.Add(ev);
            if (ev is ApprovalRequestedEvent approval)
            {
                _ = gate.WaitAsync("t", approval.Kind, approval.ApprovalId, CancellationToken.None);
                gate.TryResolve(approval.ApprovalId, false);
            }
            return Task.CompletedTask;
        });
        Assert.Contains("declined", await tools.WriteMemoryAsync("workspace", "lesson", "DECLINED"));
        Assert.Equal(0, f.Access.Writes);
        Assert.Contains(events, ev => ev is CustomizationEvent { Status: CommandExecutionStatus.Declined });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = f.Tools(f.Request with { ApprovalPolicy = ApprovalPolicyKind.Bypass }, cancellation: cancellation.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.WriteMemoryAsync("global", "lesson", "CANCELLED"));
        Assert.Equal(0, f.Access.Writes);
    }

    [Fact]
    public async Task CompletedMemoryWriteRemainsObservableWhenCancellationArrivesAfterCommit()
    {
        using var f = new Fixture();
        using var cancellation = new CancellationTokenSource();
        f.Access.AfterWrite = cancellation.Cancel;
        var client = new LoopClient(_ => Call("WriteMemory", new() { ["scope"] = "workspace", ["name"] = "lesson", ["contents"] = "COMMITTED" }));
        var events = await Run(new CodingLiteTurnEngine(client), f.Request with { ApprovalPolicy = ApprovalPolicyKind.Bypass }, cancellation.Token);
        Assert.Equal(1, f.Access.Writes);
        Assert.Contains(events, ev => ev is CustomizationEvent { Operation: "WriteMemory", Status: CommandExecutionStatus.Completed });
        Assert.IsType<TurnAbortedEvent>(events[^1]);
    }

    [Fact]
    public async Task MemoryRejectsKnownCredentialsInvalidTargetsAndOversizedTextBeforeApproval()
    {
        using var f = new Fixture();
        var events = new List<RuntimeEvent>();
        var request = f.Request with { Model = new ModelSettings("provider-private-key", "model", null), ApprovalPolicy = ApprovalPolicyKind.Bypass };
        var tools = f.Tools(request, emit: ev => { events.Add(ev); return Task.CompletedTask; }, mcp: [new SecretMcp()]);
        foreach (var body in new[] { "provider-private-key", "mcp-private-key", "api_key: unsafe", new string('x', 70_000) })
            Assert.Contains("isError", await tools.WriteMemoryAsync("workspace", "lesson", body));
        Assert.Contains("isError", await tools.WriteMemoryAsync("invalid", "lesson", "safe"));
        Assert.Contains("isError", await tools.WriteMemoryAsync("workspace", "../escape", "safe"));
        Assert.Contains("isError", await tools.WriteMemoryAsync("workspace", "provider-private-key", "safe"));
        Assert.Contains("isError", await tools.WriteMemoryAsync("workspace", "mcp-private-key", "safe"));
        var unboundKey = "sk-proj-" + new string('a', 40);
        Assert.Contains("isError", await tools.WriteMemoryAsync("workspace", unboundKey, "safe"));
        Assert.Equal(0, f.Access.Writes);
        Assert.DoesNotContain(events, ev => ev is ApprovalRequestedEvent or ApprovalEvaluatedEvent);
        Assert.All(events.OfType<CustomizationEvent>(), ev => Assert.DoesNotContain("private-key", ev.Metadata + ev.Summary));
        Assert.All(events.OfType<CustomizationEvent>(), ev => Assert.DoesNotContain(unboundKey, ev.Metadata + ev.Summary));
    }

    [Fact]
    public async Task ReadLoadsPathRulesAndWritePreflightRequiresRetryBeforeAnyMutationOrApproval()
    {
        using var f = new Fixture();
        f.Access.Rules = [new("workspace/rules/src.md", KnowledgeScope.Workspace, "v", "PATH-RULE")];
        File.WriteAllText(Path.Combine(f.Root, "a.txt"), "BEFORE");
        var events = new List<RuntimeEvent>();
        var tools = f.Tools(f.Request with { ApprovalPolicy = ApprovalPolicyKind.Bypass }, emit: ev => { events.Add(ev); return Task.CompletedTask; });
        Assert.Contains("before retrying", await tools.WriteFileAsync("a.txt", "AFTER"));
        Assert.Equal("BEFORE", File.ReadAllText(Path.Combine(f.Root, "a.txt")));
        Assert.DoesNotContain(events, ev => ev is ApprovalRequestedEvent or ApprovalEvaluatedEvent or FileChangeEvent);
        Assert.Contains("PATH-RULE", tools.ActiveCustomizationText);
        await tools.WriteFileAsync("a.txt", "AFTER");
        Assert.Equal("AFTER", File.ReadAllText(Path.Combine(f.Root, "a.txt")));
        Assert.Single(events.OfType<CustomizationEvent>());
        var reading = f.Tools();
        Assert.Contains("PATH-RULE", await reading.ReadFileAsync("a.txt"));
        Assert.DoesNotContain("PATH-RULE", await reading.ReadFileAsync("a.txt"));
        Assert.Contains("PATH-RULE", reading.ActiveCustomizationText);
    }

    [Fact]
    public async Task KnowledgeBudgetsDoNotSplitUnicodeOrDuplicateLoadedDocuments()
    {
        using var f = new Fixture();
        f.Access.SkillText = string.Concat(Enumerable.Repeat("😀", 16_000));
        var tools = f.Tools();
        using var result = JsonDocument.Parse(await tools.LoadSkillAsync("workspace/review"));
        var content = result.RootElement.GetProperty("content").GetString()!;
        Assert.True(result.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(4096 * 4, Encoding.UTF8.GetByteCount(content));
        Assert.False(char.IsHighSurrogate(content[^1]));
        Assert.Contains("alreadyLoaded", await tools.LoadSkillAsync("workspace/review"));
        await tools.ReadSkillResourceAsync("workspace/review", "a.md");
        var exhausted = await tools.ReadSkillResourceAsync("workspace/review", "b.md");
        Assert.Contains("budget is exhausted", exhausted);
        Assert.True(CustomizationText.Tokens(tools.ActiveCustomizationText) < CustomizationText.LoadedSkillTokens + 100);
    }

    [Fact]
    public async Task DynamicRulesPreferWorkspaceWithinTheirOwnBudgetAndRedactActiveCredentials()
    {
        using var f = new Fixture();
        f.Access.Rules = [
            new("global/rules/a.md", KnowledgeScope.Global, "v1", new string('g', 20_000)),
            new("workspace/rules/a.md", KnowledgeScope.Workspace, "v2", "WORKSPACE-FIRST mcp-private-key" + new string('w', 20_000))];
        var tools = f.Tools(mcp: [new SecretMcp()]);
        await tools.LoadPathRulesAsync("a.txt");
        Assert.Contains("WORKSPACE-FIRST [redacted]", tools.ActiveCustomizationText);
        Assert.DoesNotContain("gggg", tools.ActiveCustomizationText);
        Assert.True(CustomizationText.Tokens(tools.ActiveCustomizationText) <= CustomizationText.RuleTokens);
    }

    [Fact]
    public async Task MissingCustomizationIsAToolErrorAndDoesNotFailTheTurn()
    {
        using var f = new Fixture();
        var client = new LoopClient(round => round == 0 ? Call("LoadSkill", new() { ["skill"] = "missing" }) : new TextContent("done"));
        var events = await Run(new CodingLiteTurnEngine(client), f.Request);
        Assert.Contains(events, ev => ev is CustomizationEvent { Status: CommandExecutionStatus.Failed });
        Assert.IsType<TurnCompletedEvent>(events[^1]);
    }

    private static AIContent Call(string name, Dictionary<string, object?> arguments) => new FunctionCallContent(Guid.NewGuid().ToString("N"), name, arguments);
    private static async Task<List<RuntimeEvent>> Run(ITurnEngine engine, TurnRequest request, CancellationToken cancellation = default)
    {
        var events = new List<RuntimeEvent>();
        await foreach (var ev in engine.RunAsync(request, new ApprovalGate(), new SteerMailbox(), cancellation)) events.Add(ev);
        return events;
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "janus-runtime-knowledge-" + Guid.NewGuid().ToString("N"));
        internal Access Access { get; } = new();
        internal TurnRequest Request => new("t", "turn", Root, "Please use review and remember my preferences", new CodingLiteMode())
            { Customizations = new("workspace/review | Review\nglobal/preferences | Preferences", Access) };
        internal Fixture() => Directory.CreateDirectory(Root);
        internal WorkspaceTools Tools(TurnRequest? request = null, ApprovalGate? gate = null, Func<RuntimeEvent, Task>? emit = null,
            CancellationToken cancellation = default, IReadOnlyList<IMcpClient>? mcp = null) =>
            new(request ?? Request, gate ?? new(), emit ?? (_ => Task.CompletedTask), cancellation, mcp);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class Access : ICustomizationAccess
    {
        internal string SkillText = "SKILL-BODY";
        internal string MemoryText = "MEMORY-BODY";
        internal int Writes;
        internal Action? AfterWrite;
        internal KnowledgeDocument[] Rules = [];
        public KnowledgeDocument LoadSkill(string id) => id == "missing" ? throw new InvalidOperationException("Skill is missing.") : new(id, KnowledgeScope.Workspace, "skill-v", SkillText);
        public KnowledgeDocument ReadSkillResource(string id, string relativePath) => new(id + "/" + relativePath, KnowledgeScope.Workspace, "resource-v", SkillText);
        public KnowledgeDocument ReadMemory(string id) => new(id, KnowledgeScope.Global, "memory-v", MemoryText);
        public IReadOnlyList<MemoryMatch> SearchMemory(string query, string scope) => [new("global/preferences", "Preferences", KnowledgeScope.Global, "v", MemoryText)];
        public MemoryWriteResult WriteMemory(string scope, string name, string text, string? expectedVersion, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writes++;
            MemoryText = text;
            AfterWrite?.Invoke();
            return new(scope + "/" + name, scope == "global" ? KnowledgeScope.Global : KnowledgeScope.Workspace, "new-v", text.Length);
        }
        public IReadOnlyList<KnowledgeDocument> PathRules(string relativePath) => Rules;
    }

    private sealed class LoopClient(Func<int, AIContent> response) : IChatClient
    {
        internal List<(ChatMessage[] Messages, string? Instructions, string[] Tools)> Samples { get; } = [];
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Samples.Add((messages.ToArray(), options?.Instructions, options?.Tools?.OfType<AIFunction>().Select(f => f.Name).ToArray() ?? []));
            yield return new(ChatRole.Assistant, [response(Samples.Count - 1)]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class SecretMcp : IMcpClient
    {
        public string ServerName => "secret";
        public string Redact(string text) => text.Replace("mcp-private-key", "[redacted]", StringComparison.Ordinal);
        public bool ContainsSecret(string text) => text.Contains("mcp-private-key", StringComparison.Ordinal);
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpTool>>([]);
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
