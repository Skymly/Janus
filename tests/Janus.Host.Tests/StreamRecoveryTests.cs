using System.Runtime.CompilerServices;
using Janus.Ahp;
using Janus.Runtime;
using Xunit;

namespace Janus.Host.Tests;

public class StreamRecoveryTests
{
    [Fact]
    public async Task OfflineExportPreservesLegacyHistoryAndRejectsTornInput()
    {
        var root = Directory.CreateTempSubdirectory("janus-export-");
        try
        {
            string old = Path.Combine(root.FullName, "rollout.jsonl");
            string compact = root.CreateSubdirectory("out").FullName;
            string target = Path.Combine(compact, "rollout.jsonl");
            string[] lines =
            [
                """{"type":"ThreadCreated","threadId":"t","title":"test","workspace":"ws","mode":"coding"}""",
                """{"type":"TurnStarted","threadId":"t","turnId":"u","text":"task"}""",
                """{"type":"ItemUpserted","threadId":"t","turnId":"u","itemKind":"Reasoning","itemId":"r","itemText":"a"}""",
                """{"type":"ItemUpserted","threadId":"t","turnId":"u","itemKind":"Reasoning","itemId":"r","itemText":"abc"}""",
                """{"type":"TurnCompleted","threadId":"t","turnId":"u"}"""
            ];
            File.WriteAllLines(old, lines);
            RolloutArchive.Export(old, target);
            Assert.Equal(lines, File.ReadAllLines(old));
            Assert.Equal(4, File.ReadLines(target).Count());
            Assert.Throws<IOException>(() => RolloutArchive.Export(old, target));
            await using var recovered = new JanusHost(compact, new ScriptedTurnEngine());
            Assert.Equal("abc", recovered.Snapshot.Threads.Head.Turns.Head.Items.OfType<Item.Reasoning>().Single().text);
            File.AppendAllText(old, "{");
            Assert.ThrowsAny<Exception>(() => RolloutArchive.Export(old, target + ".bad"));
            Assert.False(File.Exists(target + ".bad"));
            await using (var host = new JanusHost(root.FullName, new ScriptedTurnEngine()))
                host.CreateThread("after", root.FullName);
            await using var again = new JanusHost(root.FullName, new ScriptedTurnEngine());
            Assert.Equal(2, again.Snapshot.Threads.Length);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task InterleavedStreamsStaySmallAndReplayExactly()
    {
        var root = Directory.CreateTempSubdirectory("janus-rollout-");
        try
        {
            var engine = new Streams();
            string id;
            Session expected;
            await using (var host = new JanusHost(root.FullName, engine))
            {
                id = host.CreateThread("streams", root.CreateSubdirectory("ws").FullName, "coding");
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.ActionApplied += (_, a) => { if (a.IsTurnCompleted) done.TrySetResult(); };
                Assert.True(host.TryStartTurn(id, "draw", out _));
                await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
                expected = host.Snapshot;
            }
            var file = Path.Combine(root.FullName, "rollout.jsonl");
            var size = new FileInfo(file).Length;
            Assert.True(size < 600_000, $"Stored {size} bytes for 48 KiB of stream content");
            await using var resumed = new JanusHost(root.FullName, engine);
            Assert.Equal(expected, resumed.Snapshot);
            var items = resumed.FindThread(id)!.Turns.Single().Items;
            Assert.Equal(new string('x', 16384), items.OfType<Item.Reasoning>().Single().text);
            Assert.Equal("done", items.OfType<Item.AgentMessage>().Single().text);
            Assert.Equal(new string('x', 16384), items.OfType<Item.CommandExecution>().Single().output);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CrashCopyRetainsIdleDeltaBeforeExitAndSkipsTornTail()
    {
        var root = Directory.CreateTempSubdirectory("janus-idle-");
        try
        {
            var live = Path.Combine(root.FullName, "live.jsonl");
            using var store = new RolloutStore(live);
            store.Append(Janus.Ahp.Action.NewThreadCreated("t", "idle", root.FullName, "coding"));
            store.Append(Janus.Ahp.Action.NewTurnStarted("t", "u", "go"));
            store.Append(Janus.Ahp.Action.NewItemUpserted("t", "u", Item.NewAgentMessage("a", "start")));
            store.Append(Janus.Ahp.Action.NewItemUpserted("t", "u", Item.NewAgentMessage("a", "start 🐦")));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            string snapshot;
            do
            {
                await Task.Delay(50, timeout.Token);
                using var reader = new StreamReader(new FileStream(live, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                snapshot = await reader.ReadToEndAsync();
            } while (!snapshot.Contains("StreamDelta") || !snapshot.EndsWith('\n'));
            var crash = root.CreateSubdirectory("crash").FullName;
            File.WriteAllText(Path.Combine(crash, "rollout.jsonl"), snapshot + "{\"type\":\"StreamDelta\"");
            await using var resumed = new JanusHost(crash, new ScriptedTurnEngine());
            var turn = resumed.FindThread("t")!.Turns.Head;
            Assert.True(turn.Status.IsAborted);
            Assert.Equal("start 🐦", turn.Items.OfType<Item.AgentMessage>().Single().text);
        }
        finally { root.Delete(true); }
    }

    private sealed class Streams : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var (t, u) = (request.ThreadId, request.TurnId);
            yield return new TurnStartedEvent(t, u, request.UserText);
            await Task.Yield();
            for (int i = 1; i <= 512; i++)
            {
                var text = new string('x', i * 32);
                yield return new ReasoningEvent(t, u, "r", text);
                yield return new AgentMessageEvent(t, u, "a", text);
                yield return new CommandExecutionEvent(t, u, "c", "run", CommandExecutionStatus.Running, text);
            }
            yield return new AgentMessageEvent(t, u, "a", "done");
            yield return new CommandExecutionEvent(t, u, "c", "run", CommandExecutionStatus.Completed, new string('x', 16384));
            yield return new TurnCompletedEvent(t, u);
        }
    }
}
