using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class Slice3SubagentHostTests
{
    [Fact]
    public async Task ParentSpawnsConcurrentExplorersCollectsSummariesAndBlocksRecursion()
    {
        var (dataDir, workspace) = NewTempDirs("janus-sub-conc-");
        try
        {
            File.WriteAllText(Path.Combine(workspace, "alpha.txt"), "ALPHA_FACT");
            File.WriteAllText(Path.Combine(workspace, "beta.txt"), "BETA_FACT");

            var chatClient = new ConcurrentExplorerClient();
            await using var engine = new CodingLiteTurnEngine(chatClient, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateSession("Parent", workspace, "coding");
            Assert.True(host.TryStartTurn(parentId, "investigate alpha and beta", out var err), err);

            await WaitForAsync(() => host.Snapshot.TrySessionOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted);

            var subagents = host.Snapshot.SubagentsFor(parentId);
            Assert.Equal(2, subagents.Length);
            Assert.All(subagents, s =>
            {
                Assert.Equal("explorer", s.ParentOrNull?.Role);
                Assert.True(s.Turns[0].Status.IsCompleted);
            });
            Assert.All(chatClient.ChildToolLists, tools =>
            {
                Assert.DoesNotContain("SpawnSubagent", tools);
                Assert.DoesNotContain("WriteFile", tools);
                Assert.DoesNotContain("EditFile", tools);
                Assert.DoesNotContain("RunCommand", tools);
                Assert.Contains("ReadFile", tools);
            });
            Assert.Contains("ALPHA_FACT", chatClient.ParentReceivedWaitJson);
            Assert.Contains("BETA_FACT", chatClient.ParentReceivedWaitJson);
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Fact]
    public async Task SubagentPermissionsNeverEscalateBeyondParentPlanMode()
    {
        var (dataDir, workspace) = NewTempDirs("janus-sub-perm-");
        try
        {
            var chatClient = new EscalationAttemptClient();
            await using var engine = new CodingLiteTurnEngine(chatClient, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateSession("Parent Plan", workspace, "coding");
            Assert.True(host.SetSessionWorkMode(parentId, "plan", out var wmErr), wmErr);
            Assert.True(host.TryStartTurn(parentId, "try spawning worker", out var err), err);

            await WaitForAsync(() => host.Snapshot.TrySessionOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted);

            var child = Assert.Single(host.Snapshot.SubagentsFor(parentId));
            Assert.Equal("plan", child.WorkModeOrNull);
            Assert.NotEmpty(chatClient.ChildTools);
            Assert.DoesNotContain("WriteFile", chatClient.ChildTools);
            Assert.DoesNotContain("EditFile", chatClient.ChildTools);
            Assert.DoesNotContain("RunCommand", chatClient.ChildTools);
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChildApprovalForwardsToParentSessionAndResumesChildOnAccept(bool durable)
    {
        var (dataDir, workspace) = NewTempDirs("janus-sub-approve-");
        try
        {
            File.WriteAllText(Path.Combine(workspace, "note.txt"), "before");
            var chatClient = new WorkerApprovalClient();
            await using var engine = new CodingLiteTurnEngine(chatClient, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateSession("Parent Approve", workspace, "coding");
            Assert.True(host.TryStartTurn(parentId, "delegate edit", out var err), err);

            Item.Approval? forwarded = null;
            await WaitForAsync(() =>
            {
                var turn = host.Snapshot.TrySessionOrNull(parentId)?.ActiveTurnOrNull;
                forwarded = turn?.Items.OfType<Item.Approval>().FirstOrDefault(a => a.status.IsPending);
                return forwarded is not null;
            });

            Assert.NotNull(forwarded);
            Assert.StartsWith("[Subagent: worker]", forwarded!.summary, StringComparison.Ordinal);

            Assert.True(host.ResolveApproval(parentId, forwarded.approvalId, durable
                ? Janus.Runtime.ApprovalDecision.AcceptForSession : Janus.Runtime.ApprovalDecision.Accept));

            await WaitForAsync(() => host.Snapshot.TrySessionOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted);
            Assert.Equal("after", File.ReadAllText(Path.Combine(workspace, "note.txt")));
            if (durable)
            {
                Assert.Contains("WriteFile", SessionGrants.live(host.FindSession(parentId)!));
                Assert.True(host.ForgetGrantKind(parentId, "WriteFile", out var error), error);
                Assert.True(host.Snapshot.Sessions.Length > 1);
                Assert.All(host.Snapshot.Sessions, thread => Assert.Empty(SessionGrants.effective(thread)));
            }
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Fact]
    public async Task PelicanChildRiskCannotUpgradeForwardedDecision()
    {
        var (dataDir, workspace) = NewTempDirs("janus-sub-approve-");
        try
        {
            File.WriteAllText(Path.Combine(workspace, ".env"), "before");
            var chatClient = new WorkerApprovalClient(".env");
            await using var engine = new CodingLiteTurnEngine(chatClient, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateSession("Parent Approve", workspace, "coding");
            Assert.True(host.TryStartTurn(parentId, "delegate edit", out var err), err);

            Item.Approval? forwarded = null;
            await WaitForAsync(() =>
            {
                var turn = host.Snapshot.TrySessionOrNull(parentId)?.ActiveTurnOrNull;
                forwarded = turn?.Items.OfType<Item.Approval>().FirstOrDefault(a => a.status.IsPending);
                return forwarded is not null;
            });

            Assert.NotNull(forwarded);
            Assert.Contains("[仅本次]", forwarded!.summary);
            Assert.False(host.ResolveApproval(parentId, forwarded.approvalId, Janus.Runtime.ApprovalDecision.AcceptForSession));
            Assert.False(host.ResolveApproval(parentId, forwarded.approvalId, Janus.Runtime.ApprovalDecision.AcceptForTurn));
            Assert.Empty(SessionGrants.live(host.Snapshot.TrySessionOrNull(parentId)!));

            Assert.True(host.ResolveApproval(parentId, forwarded.approvalId, accept: true));

            await WaitForAsync(() => host.Snapshot.TrySessionOrNull(parentId)?.Turns is { Length: 1 } t && t[0].Status.IsCompleted);
            Assert.Equal("after", File.ReadAllText(Path.Combine(workspace, ".env")));
        }
        finally
        {
            TryDelete(dataDir);
            TryDelete(workspace);
        }
    }

    [Fact]
    public async Task InterruptingParentTurnCascadesCancellationToRunningSubagent()
    {
        var (dataDir, workspace) = NewTempDirs("janus-sub-cancel-");
        try
        {
            var childStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var chatClient = new BlockingChildClient(childStarted);
            await using var engine = new CodingLiteTurnEngine(chatClient, new CodingLiteMode());
            await using var host = new JanusHost(dataDir, engine);

            var parentId = host.CreateSession("Parent Cancel", workspace, "coding");
            Assert.True(host.TryStartTurn(parentId, "spawn long child", out var err), err);

            await childStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(host.Interrupt(parentId, out var intErr), intErr);

            await WaitForAsync(() =>
            {
                var parentTurn = host.Snapshot.TrySessionOrNull(parentId)?.Turns.FirstOrDefault();
                var childTurn = host.Snapshot.SubagentsFor(parentId).FirstOrDefault()?.Turns.FirstOrDefault();
                return parentTurn is not null && parentTurn.Status.IsAborted
                    && childTurn is not null && childTurn.Status.IsAborted;
            });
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

    private sealed class ConcurrentExplorerClient : IChatClient
    {
        private readonly object _lock = new();
        public List<string[]> ChildToolLists { get; } = [];
        public string ParentReceivedWaitJson { get; private set; } = string.Empty;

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

            if (firstUser.StartsWith("[Subagent Role: Explorer", StringComparison.Ordinal))
            {
                lock (_lock) ChildToolLists.Add(toolNames);
                var toolResults = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
                if (toolResults.Count == 0)
                {
                    var file = firstUser.Contains("alpha.txt", StringComparison.Ordinal) ? "alpha.txt" : "beta.txt";
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [
                        new FunctionCallContent("r1", "ReadFile", new Dictionary<string, object?> { ["path"] = file })
                    ]);
                }
                else
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "Found: " + toolResults[^1].Result);
                }
                yield break;
            }

            var parentToolResults = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
            if (parentToolResults.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("s1", "SpawnSubagent", new Dictionary<string, object?>
                    {
                        ["role"] = "explorer",
                        ["taskId"] = "t1",
                        ["prompt"] = "Read alpha.txt and report"
                    }),
                    new FunctionCallContent("s2", "SpawnSubagent", new Dictionary<string, object?>
                    {
                        ["role"] = "explorer",
                        ["taskId"] = "t2",
                        ["prompt"] = "Read beta.txt and report"
                    })
                ]);
            }
            else if (parentToolResults.Count == 2)
            {
                var ids = parentToolResults
                    .Select(r => JsonDocument.Parse(r.Result?.ToString() ?? "{}").RootElement.GetProperty("subagentId").GetString()!)
                    .ToArray();
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("w1", "WaitSubagents", new Dictionary<string, object?> { ["subagentIds"] = ids })
                ]);
            }
            else
            {
                ParentReceivedWaitJson = parentToolResults[^1].Result?.ToString() ?? string.Empty;
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Synthesized both explorations.");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class EscalationAttemptClient : IChatClient
    {
        public string[] ChildTools { get; private set; } = [];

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
                ChildTools = options?.Tools?.OfType<AIFunction>().Select(f => f.Name).ToArray() ?? [];
                yield return new ChatResponseUpdate(ChatRole.Assistant, "inspected read-only");
                yield break;
            }

            var results = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
            if (results.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("s1", "SpawnSubagent", new Dictionary<string, object?>
                    {
                        ["role"] = "worker",
                        ["workMode"] = "code",
                        ["prompt"] = "Try to edit"
                    })
                ]);
            }
            else if (results.Count == 1)
            {
                var id = JsonDocument.Parse(results[0].Result?.ToString() ?? "{}").RootElement.GetProperty("subagentId").GetString()!;
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("w1", "WaitSubagents", new Dictionary<string, object?> { ["subagentIds"] = new[] { id } })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Plan complete.");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class WorkerApprovalClient(string path = "note.txt") : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "ok")]));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var firstUser = list.FirstOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            var results = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();

            if (firstUser.StartsWith("[Subagent Role: Worker", StringComparison.Ordinal))
            {
                if (results.Count == 0)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [
                        new FunctionCallContent("e1", "EditFile", new Dictionary<string, object?>
                        {
                            ["path"] = path,
                            ["oldText"] = "before",
                            ["newText"] = "after"
                        })
                    ]);
                }
                else
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "Edited note.txt");
                }
                yield break;
            }

            if (results.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("s1", "SpawnSubagent", new Dictionary<string, object?>
                    {
                        ["role"] = "worker",
                        ["prompt"] = "Update note.txt"
                    })
                ]);
            }
            else if (results.Count == 1)
            {
                var id = JsonDocument.Parse(results[0].Result?.ToString() ?? "{}").RootElement.GetProperty("subagentId").GetString()!;
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("w1", "WaitSubagents", new Dictionary<string, object?> { ["subagentIds"] = new[] { id } })
                ]);
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Delegation finished.");
            }

            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class BlockingChildClient(TaskCompletionSource<bool> childStarted) : IChatClient
    {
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
                childStarted.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                yield break;
            }

            var results = list.Where(m => m.Role == ChatRole.Tool).SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();
            if (results.Count == 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("s1", "SpawnSubagent", new Dictionary<string, object?>
                    {
                        ["role"] = "explorer",
                        ["prompt"] = "Wait forever"
                    })
                ]);
            }
            else
            {
                var id = JsonDocument.Parse(results[0].Result?.ToString() ?? "{}").RootElement.GetProperty("subagentId").GetString()!;
                yield return new ChatResponseUpdate(ChatRole.Assistant, [
                    new FunctionCallContent("w1", "WaitSubagents", new Dictionary<string, object?> { ["subagentIds"] = new[] { id } })
                ]);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
