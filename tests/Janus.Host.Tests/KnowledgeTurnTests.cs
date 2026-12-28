using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class KnowledgeTurnTests
{
    [Theory]
    [InlineData("coding")]
    [InlineData("cowork")]
    [InlineData("external")]
    public async Task HostFreezesKnowledgePerTurnAndReloadsChangedFilesOnTheNextTurn(string mode)
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Review", "SKILL-BEFORE"));
        f.Local("memory/note.md", "MEMORY-BEFORE");
        f.Local("rules/path.md", "---\npaths: [\"*.md\"]\n---\nRULE-BEFORE");
        var capture = new CapturingEngine();
        await using var host = new JanusHost(f.Data, capture);
        var thread = host.CreateSession("Knowledge", f.Workspace, mode);
        Assert.True(host.TryStartTurn(thread, "first", out var error), error);
        await WaitFor(() => capture.Requests.Count == 1 && !host.IsTurnActive(thread));
        var first = capture.Requests.First().Customizations;
        f.Local("skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Changed", "SKILL-AFTER"));
        f.Local("memory/note.md", "MEMORY-AFTER");
        f.Local("rules/path.md", "---\npaths: [\"*.md\"]\n---\nRULE-AFTER");
        Assert.True(host.TryStartTurn(thread, "second", out error), error);
        await WaitFor(() => capture.Requests.Count == 2 && !host.IsTurnActive(thread));
        var second = capture.Requests.Last().Customizations;
        if (mode == "external")
        {
            Assert.Null(first.Access);
            Assert.Null(second.Access);
        }
        else
        {
            Assert.Equal("SKILL-BEFORE", first.Access!.LoadSkill("review").Text);
            Assert.Equal("MEMORY-BEFORE", first.Access.ReadMemory("workspace/note").Text);
            Assert.Equal("RULE-BEFORE", Assert.Single(first.Access.PathRules("README.md")).Text);
            Assert.Equal("SKILL-AFTER", second.Access!.LoadSkill("review").Text);
            Assert.Equal("MEMORY-AFTER", second.Access.ReadMemory("workspace/note").Text);
            Assert.Equal("RULE-AFTER", Assert.Single(second.Access.PathRules("README.md")).Text);
        }
        Assert.DoesNotContain("BEFORE", File.ReadAllText(Path.Combine(f.Data, "rollout.jsonl")));
        Assert.DoesNotContain("AFTER", File.ReadAllText(Path.Combine(f.Data, "rollout.jsonl")));
    }

    [Fact]
    public async Task SlashSkillResolvesQualifiedOrPreferredNamesAndRejectsInvalidSelectionBeforeStarting()
    {
        using var f = new KnowledgeFixture();
        f.Global("skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Global", "GLOBAL"));
        f.Local("skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Workspace", "WORKSPACE"));
        var capture = new CapturingEngine();
        await using var host = new JanusHost(f.Data, capture);
        var thread = host.CreateSession("Skills", f.Workspace);
        foreach (var invalid in new[] { "/skill", "/skill missing", "/skill workspace/../escape" })
        {
            Assert.False(host.TryStartTurn(thread, invalid, out _));
            Assert.False(host.IsTurnActive(thread));
            Assert.Empty(host.FindSession(thread)!.Turns);
        }
        Assert.True(host.TryStartTurn(thread, "/skill review\nReview the code", out var error), error);
        await WaitFor(() => capture.Requests.Count == 1 && !host.IsTurnActive(thread));
        Assert.Equal("workspace/review", capture.Requests.Last().Customizations.RequestedSkill);
        Assert.Equal("/skill review\nReview the code", capture.Requests.Last().UserText);
        Assert.True(host.TryStartTurn(thread, "/skill\tglobal/review prompt", out error), error);
        await WaitFor(() => capture.Requests.Count == 2 && !host.IsTurnActive(thread));
        Assert.Equal("global/review", capture.Requests.Last().Customizations.RequestedSkill);
        var external = host.CreateSession("External", f.Workspace, "external");
        Assert.True(host.TryStartTurn(external, "/skill external-command", out error), error);
        await WaitFor(() => capture.Requests.Count == 3);
        Assert.Null(capture.Requests.Last().Customizations.RequestedSkill);
    }

    [Fact]
    public async Task QueuedTurnsRebuildTheirSnapshotAtExecution()
    {
        using var f = new KnowledgeFixture();
        f.Local("memory/note.md", "BEFORE");
        var capture = new CapturingEngine(hold: true);
        await using var host = new JanusHost(f.Data, capture);
        var thread = host.CreateSession("Queued", f.Workspace);
        Assert.True(host.TryStartTurn(thread, "first", out var error), error);
        await WaitFor(() => capture.Requests.Count == 1);
        Assert.True(host.QueueTurn(thread, "queued", out error), error);
        var items = host.FindActiveTurn(thread)!.Items.Length;
        Assert.False(host.Steer(thread, "/skill missing", out error));
        Assert.Equal(items, host.FindActiveTurn(thread)!.Items.Length);
        f.Local("memory/note.md", "AFTER");
        capture.Release.TrySetResult();
        await WaitFor(() => capture.Requests.Count == 2 && !host.IsTurnActive(thread));
        Assert.Equal("BEFORE", capture.Requests.First().Customizations.Access!.ReadMemory("workspace/note").Text);
        Assert.Equal("AFTER", capture.Requests.Last().Customizations.Access!.ReadMemory("workspace/note").Text);
    }

    [Fact]
    public async Task MemoryIsSharedAcrossSessionsWithWorkspaceIsolationAndHostRestart()
    {
        using var f = new KnowledgeFixture();
        var capture = new CapturingEngine();
        await using (var host = new JanusHost(f.Data, capture))
        {
            var first = host.CreateSession("First", f.Workspace);
            Assert.True(host.TryStartTurn(first, "first", out var error), error);
            await WaitFor(() => capture.Requests.Count == 1 && !host.IsTurnActive(first));
            var access = capture.Requests.Last().Customizations.Access!;
            access.WriteMemory("global", "preference", "GLOBAL-CROSS-THREAD", null, CancellationToken.None);
            access.WriteMemory("workspace", "lesson", "PROJECT-CROSS-THREAD", null, CancellationToken.None);
            var second = host.CreateSession("Second", f.Workspace);
            Assert.True(host.TryDiscoverKnowledge(second, out var discovery, out error), error);
            Assert.Equal(2, discovery.Memories.Length);
            var other = Path.Combine(f.Root, "other-workspace");
            Directory.CreateDirectory(other);
            var third = host.CreateSession("Other", other);
            Assert.True(host.TryDiscoverKnowledge(third, out discovery, out error), error);
            Assert.Equal("global/preference", Assert.Single(discovery.Memories).Id);
        }
        await using var reopened = new JanusHost(f.Data, new ScriptedTurnEngine());
        var restored = reopened.Snapshot.Sessions.First();
        Assert.True(reopened.TryDiscoverKnowledge(restored.Id, out var after, out _));
        Assert.Equal(2, after.Memories.Length);
        Assert.DoesNotContain("CROSS-THREAD", File.ReadAllText(Path.Combine(f.Data, "rollout.jsonl")));
    }

    [Fact]
    public async Task RealToolLoopProjectsOnlyKnowledgeMetadataIntoAhpAndRollout()
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Review", "PRIVATE-SKILL-BODY"));
        await using var host = new JanusHost(f.Data, new CodingLiteTurnEngine(new KnowledgeClient()));
        var thread = host.CreateSession("Knowledge", f.Workspace);
        Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out var error), error);
        Assert.True(host.TryStartTurn(thread, "Use review and remember the project lesson", out error), error);
        await WaitFor(() => !host.IsTurnActive(thread));
        var completed = host.FindSession(thread)!.Turns.Single();
        Assert.True(completed.Status.IsCompleted);
        var calls = completed.Items.OfType<Item.ToolCall>().ToArray();
        Assert.Equal(2, calls.Length);
        Assert.All(calls, call => Assert.Equal("customizations", call.server));
        var wire = JsonSerializer.Serialize(Codec.hostStateToDto(host.Snapshot));
        var rollout = File.ReadAllText(Path.Combine(f.Data, "rollout.jsonl"));
        foreach (var text in new[] { wire, rollout })
        {
            Assert.DoesNotContain("PRIVATE-SKILL-BODY", text);
            Assert.DoesNotContain("PRIVATE-MEMORY-BODY", text);
            Assert.Contains("WriteMemory", text);
        }
        Assert.Equal("PRIVATE-MEMORY-BODY", File.ReadAllText(Path.Combine(f.Workspace, ".janus/memory/lesson.md")));
    }

    [Fact]
    public async Task ScriptedEngineSupportsExplicitSkillAndPathRuleObservationInReadOnlyMode()
    {
        using var f = new KnowledgeFixture();
        f.Local("skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Review", "SCRIPTED-PRIVATE-BODY"));
        f.Local("rules/readme.md", "---\npaths: [\"README.md\"]\n---\nSCRIPTED-PRIVATE-RULE");
        await using var host = new JanusHost(f.Data, new ScriptedTurnEngine());
        var thread = host.CreateSession("Fake", f.Workspace);
        Assert.True(host.SetSessionWorkMode(thread, "ask", out var error), error);
        Assert.True(host.TryStartTurn(thread, "/skill review inspect", out error), error);
        await WaitFor(() => !host.IsTurnActive(thread));
        var calls = host.FindSession(thread)!.Turns.Single().Items.OfType<Item.ToolCall>().ToArray();
        Assert.Equal(new[] { "LoadSkill", "LoadPathRules" }, calls.Select(call => call.name));
        Assert.False(File.Exists(Path.Combine(f.Workspace, "README.md")));
        Assert.DoesNotContain("SCRIPTED-PRIVATE", File.ReadAllText(Path.Combine(f.Data, "rollout.jsonl")));
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    internal sealed class CapturingEngine(bool hold = false) : ITurnEngine
    {
        internal ConcurrentQueue<TurnRequest> Requests { get; } = new();
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            if (hold) await Release.Task.WaitAsync(cancellationToken);
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }

    private sealed class KnowledgeClient : IChatClient
    {
        private int _round;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            AIContent result = _round++ switch
            {
                0 => new FunctionCallContent("load", "LoadSkill", new Dictionary<string, object?> { ["skill"] = "workspace/review" }),
                1 => new FunctionCallContent("write", "WriteMemory", new Dictionary<string, object?> { ["scope"] = "workspace", ["name"] = "lesson", ["contents"] = "PRIVATE-MEMORY-BODY" }),
                _ => new TextContent("done")
            };
            yield return new(ChatRole.Assistant, [result]);
            await Task.CompletedTask;
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
