using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using System.Net.Sockets;
using System.Text.Json;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Protocols.Acp.Tests;

public class AcpAttachTests
{
    [Fact]
    public async Task ConcurrentColdStartSharesIndependentGatewayAndOutlivesClients()
    {
        var (data, workspace, port) = NewEndpoint("cold-start");
        try
        {
            var clients = await Task.WhenAll(Enumerable.Range(0, 2)
                .Select(_ => Task.Run(() => HostEngines.ListenOrAttachAsync(true, data, port))));
            await using var first = clients[0];
            await using var second = clients[1];
            Assert.False(first.OwnsHost || second.OwnsHost);
            var owner = GatewayLease.Read(data)!;
            Assert.NotEqual(Environment.ProcessId, owner.Pid);
            Assert.True(owner.Scripted);
            Assert.Equal(port, owner.Port);
            await Assert.ThrowsAsync<InvalidOperationException>(() => HostEngines.ListenOrAttachAsync(true, data, FreePort()));
            await Assert.ThrowsAsync<InvalidOperationException>(() => HostEngines.ListenOrAttachAsync(false, data, port));
            var id = first.Client.CreateSession("shared", workspace);
            Assert.True(first.Client.TryStartTurn(id, "edit", out var error), error);
            await first.DisposeAsync();
            var approval = await WaitFor(() => second.Client.FindActiveTurn(id)?.Items
                .OfType<Janus.Ahp.Item.Approval>().FirstOrDefault(a => a.status.IsPending));
            await using (var editor = await AcpPipeFixture.AttachAsync(data, workspace, port))
            {
                await editor.RequestAsync("initialize", new { protocolVersion = 1 });
                await editor.RequestAsync("session/load", new { sessionId = id, cwd = workspace });
                Assert.Equal("shared", editor.Client.FindSession(id)!.Title);
            }
            await second.DisposeAsync();
            await using (var returning = await HostEngines.ListenOrAttachAsync(true, data, port))
            {
                Assert.True(returning.Client.ResolveApproval(id, approval.approvalId, true));
                var command = await WaitFor(() => returning.Client.FindActiveTurn(id)?.Items
                    .OfType<Janus.Ahp.Item.Approval>().FirstOrDefault(a => a.status.IsPending && a.approvalId != approval.approvalId));
                Assert.True(returning.Client.ResolveApproval(id, command.approvalId, true));
            }
            await WaitFor(() =>
            {
                using var input = File.Open(Path.Combine(data, "rollout.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(input);
                return reader.ReadToEnd().Contains("TurnCompleted") ? id : null;
            });
            await using var reopened = await HostEngines.ListenOrAttachAsync(true, data, port);
            Assert.True(Assert.Single(reopened.Client.FindSession(id)!.Turns).Status.IsCompleted);
            Assert.Equal(owner, GatewayLease.Read(data));
        }
        finally
        {
            if (GatewayLease.Read(data) is { } info && info.Pid != Environment.ProcessId)
            {
                using var child = Process.GetProcessById(info.Pid);
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
            Directory.Delete(data, true);
        }
    }

    [Fact]
    public async Task LegacyRolloutKeepsResourceAndConversationIdentitiesAcrossAttachLoadAndAppend()
    {
        var (data, workspace, port) = NewEndpoint("legacy");
        var path = Path.Combine(data, "rollout.jsonl");
        var ws = JsonSerializer.Serialize(workspace);
        var original = $$"""
            {"type":"ThreadCreated","threadId":"a","title":"Alpha","workspace":{{ws}},"mode":"coding"}
            {"type":"ThreadCreated","threadId":"b","title":"Beta","workspace":{{ws}},"mode":"coding"}
            {"type":"TurnStarted","threadId":"b","turnId":"b1","text":"unrelated"}
            {"type":"TurnCompleted","threadId":"b","turnId":"b1"}
            {"type":"TurnStarted","threadId":"a","turnId":"a1","text":"first"}
            {"type":"ItemUpserted","threadId":"a","turnId":"a1","itemKind":"AgentMessage","itemId":"reply","itemText":"one"}
            {"type":"StreamDelta","threadId":"a","turnId":"a1","itemKind":"AgentMessage","itemId":"reply","count":3,"itemText":" two"}
            {"type":"SubagentThreadCreated","threadId":"c","title":"Child","workspace":{{ws}},"mode":"coding","parent":{"parentThreadId":"a","parentTurnId":"a1","role":"worker"} }
            {"type":"TurnStarted","threadId":"c","turnId":"c1","text":"child-only"}
            {"type":"ItemUpserted","threadId":"c","turnId":"c1","itemKind":"FileChange","itemId":"edit","path":"test.txt","patch":"+test","status":"Applied"}
            {"type":"TurnCompleted","threadId":"c","turnId":"c1"}
            {"type":"TurnCompleted","threadId":"a","turnId":"a1"}
            """ + Environment.NewLine;
        File.WriteAllText(path, original);
        static ProviderResolution Providers() => ProviderResolution.Isolated(new Dictionary<string, string?>());
        await using (var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port, providers: Providers))
        {
            await using var editor = await AcpPipeFixture.AttachAsync(data, workspace, port);
            var state = editor.Client.Snapshot;
            Assert.Equal("default", state.Id);
            Assert.Equal(3, state.Sessions.Length);
            Assert.DoesNotContain(state.Sessions, t => t.Id == state.Id);
            Assert.Equal("a", state.FocusedSessionId!.Value);
            var parent = editor.Client.FindSession("c")!.Parent!.Value;
            Assert.Equal(("a", "a1"), (parent.ParentSessionId, parent.ParentTurnId));
            var changes = Assert.Single(state.Changesets);
            Assert.Equal(("c", "c1"), (changes.SessionId, changes.TurnId));
            Assert.Equal(new[] { "UserMessage", "AgentMessage" }, ItemKinds(editor.Client.FindSession("a")!));
            Assert.True(editor.Client.SetSessionTitle("b", "Renamed", out var error), error);
            await editor.RequestAsync("initialize", new { protocolVersion = 1 });
            await editor.RequestAsync("session/load", new { sessionId = "a", cwd = workspace, mcpServers = Array.Empty<object>() });
            var replay = editor.TakeInbox(m => m["method"]?.GetValue<string>() == "session/update");
            Assert.All(replay, m => Assert.Equal("a", m["params"]!["sessionId"]!.GetValue<string>()));
            Assert.Contains(replay, m => m.ToJsonString().Contains("one two"));
            Assert.DoesNotContain(replay, m => m.ToJsonString().Contains("unrelated") || m.ToJsonString().Contains("child-only"));
            var prompt = await editor.PromptUntilDoneAsync("a", [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        }
        var appended = File.ReadAllText(path);
        Assert.StartsWith(original, appended);
        Assert.Contains("\"threadId\":\"a\"", appended[original.Length..]);
        await using var restarted = new JanusHost(data, new ScriptedTurnEngine(), Providers);
        Assert.Equal("Renamed", restarted.FindSession("b")!.Title);
        Assert.Single(restarted.FindSession("b")!.Turns);
        Assert.Single(restarted.FindSession("c")!.Turns);
        var turns = restarted.FindSession("a")!.Turns;
        Assert.Equal(2, turns.Length);
        Assert.Equal("a1", turns[0].Id);
        Assert.True(turns[1].Status.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FakeAttachmentRequiresConfirmedScriptedHost(bool fake)
    {
        var (data, _, port) = NewEndpoint("janus-fake-attach");
        await using var host = await LocalAhp.ListenAsync(data, HostEngines.Create(fake), port);
        if (!fake)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => HostEngines.ListenOrAttachAsync(true, data, port));
            Assert.Contains("scripted mode", ex.Message);
            Assert.Empty(host.Client.Snapshot.Sessions);
            return;
        }
        await using var client = await HostEngines.ListenOrAttachAsync(true, data, port);
        Assert.False(client.OwnsHost);
    }

    [Fact]
    public async Task UnconfiguredCoWorkFailsBeforeAnyFileChange()
    {
        var (data, workspace, _) = NewEndpoint("janus-no-model");
        var readme = Path.Combine(workspace, "README.md");
        File.WriteAllText(readme, "existing");
        await using var host = new JanusHost(data, HostEngines.Create(false),
            () => ProviderResolution.Isolated(new Dictionary<string, string?>()));
        var id = host.CreateSession("No model", workspace, "cowork");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SnapshotChanged += (_, _) =>
        {
            if (host.FindSession(id)!.Turns.Any(t => t.Status == Janus.Ahp.TurnStatus.Failed)) done.TrySetResult();
        };
        Assert.True(host.TryStartTurn(id, "How are you?", out var error), error);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var turn = Assert.Single(host.FindSession(id)!.Turns);
        Assert.Contains("No model configured", turn.Error!.Value);
        Assert.DoesNotContain(turn.Items, item => item is Janus.Ahp.Item.Approval or Janus.Ahp.Item.FileChange);
        Assert.Equal("existing", File.ReadAllText(readme));
    }

    [Fact]
    public async Task AttachToExistingHostSharesSessionItemsAndEndsTurn()
    {
        var (data, workspace, port) = NewEndpoint("acp-attach");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var observer = hostSide.Host!.Subscribe();
        await using var fixture = await AcpPipeFixture.AttachAsync(data, workspace, port);

        Assert.False(fixture.OwnsHost);
        Assert.NotSame(hostSide.Client, fixture.Client);

        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionId = created["sessionId"]!.GetValue<string>();
        Assert.Equal("coding", created["modes"]!["currentModeId"]!.GetValue<string>());

        var prompt = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
        Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        Assert.True(prompt.Permissions >= 1);

        var hostSession = await WaitFor(() => hostSide.Client.FindSession(sessionId));
        var observerSession = await WaitFor(() => observer.FindSession(sessionId));
        Assert.Equal(hostSession.Id, observerSession.Id);
        Assert.Equal(workspace, observerSession.Workspace);
        Assert.Equal(ItemKinds(hostSession), ItemKinds(observerSession));
        Assert.Contains("UserMessage", ItemKinds(observerSession));
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(workspace, "README.md")));
        Assert.True(File.Exists(Path.Combine(data, "rollout.jsonl")));
        Assert.False(Directory.Exists(Path.Combine(data, "acp")));
    }

    [Fact]
    public async Task AttachCancelReturnsCancelled()
    {
        var (data, workspace, port) = NewEndpoint("acp-attach-cancel");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var observer = hostSide.Host!.Subscribe();
        await using var fixture = await AcpPipeFixture.AttachAsync(data, workspace, port);

        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var promptTask = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });

        await fixture.WaitForAsync(message =>
            message["method"]?.GetValue<string>() == "session/request_permission");
        await fixture.NotifyAsync("session/cancel", new { sessionId });
        var prompt = await promptTask;
        Assert.Equal("cancelled", prompt["stopReason"]!.GetValue<string>());
        await WaitFor(() => observer.FindSession(sessionId)?.Turns[0].Status.IsAborted == true ? observer : null);
    }

    private static IReadOnlyList<string> ItemKinds(Janus.Ahp.Session thread) =>
        thread.Turns.SelectMany(turn => turn.Items).Select(item => item.GetType().Name).ToList();

    private static (string Data, string Workspace, int Port) NewEndpoint(string label)
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-" + label + "-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello" + Environment.NewLine);
        return (data, workspace, FreePort());
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<T> WaitFor<T>(Func<T?> condition)
        where T : class
    {
        var start = DateTime.UtcNow;
        while (true)
        {
            var value = condition();
            if (value is not null)
            {
                return value;
            }

            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }
}
