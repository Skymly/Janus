using System.Net;
using System.Text.Json.Nodes;
using System.Net.Sockets;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Protocols.Acp.Tests;

public class AcpAttachTests
{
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
            Assert.Empty(host.Client.Snapshot.Threads);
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
        var id = host.CreateThread("No model", workspace, "cowork");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SnapshotChanged += (_, _) =>
        {
            if (host.FindThread(id)!.Turns.Any(t => t.Status == Janus.Ahp.TurnStatus.Failed)) done.TrySetResult();
        };
        Assert.True(host.TryStartTurn(id, "How are you?", out var error), error);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var turn = Assert.Single(host.FindThread(id)!.Turns);
        Assert.Contains("No model configured", turn.Error!.Value);
        Assert.DoesNotContain(turn.Items, item => item is Janus.Ahp.Item.Approval or Janus.Ahp.Item.FileChange);
        Assert.Equal("existing", File.ReadAllText(readme));
    }

    [Fact]
    public async Task AttachToExistingHostSharesThreadItemsAndEndsTurn()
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

        var hostThread = await WaitFor(() => hostSide.Client.FindThread(sessionId));
        var observerThread = await WaitFor(() => observer.FindThread(sessionId));
        Assert.Equal(hostThread.Id, observerThread.Id);
        Assert.Equal(workspace, observerThread.Workspace);
        Assert.Equal(ItemKinds(hostThread), ItemKinds(observerThread));
        Assert.Contains("UserMessage", ItemKinds(observerThread));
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
        await WaitFor(() => observer.FindThread(sessionId)?.Turns[0].Status.IsAborted == true ? observer : null);
    }

    private static IReadOnlyList<string> ItemKinds(Janus.Ahp.Thread thread) =>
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
