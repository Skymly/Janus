using System.Net;
using System.Net.Sockets;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Protocols.Acp;

namespace Janus.Host.Tests;

public class LocalAhpWebSocketTests
{
    [Fact]
    public async Task SecondAttachSeesExistingThreadOnTheSamePort()
    {
        var (data, workspace, port) = NewEndpoint("ws-attach");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.True(hostSide.OwnsHost);
        var threadId = hostSide.Client.CreateThread("Demo", workspace);

        await using var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.False(clientSide.OwnsHost);
        Assert.Null(clientSide.Host);

        var seen = await WaitFor(() => clientSide.Client.FindThread(threadId));
        Assert.Equal("Demo", seen.Title);
        Assert.Equal(workspace, seen.Workspace);
        Assert.Equal(threadId, hostSide.Client.FindThread(threadId)!.Id);
    }

    [Fact]
    public async Task DroppingTheClientDoesNotAbortAHostTurn()
    {
        var (data, workspace, port) = NewEndpoint("ws-drop-client");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var threadId = hostSide.Client.CreateThread("Demo", workspace);
        Assert.True(hostSide.Client.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(hostSide.Client, threadId, "Write"));

        var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.False(clientSide.OwnsHost);
        await WaitFor(() => HasApprovalKind(clientSide.Client, threadId, "Write"));
        await clientSide.DisposeAsync();

        await Task.Delay(200);
        Assert.NotNull(hostSide.Client.FindActiveTurn(threadId));
        Assert.True(HasApprovalKind(hostSide.Client, threadId, "Write"));
        Assert.False(hostSide.Client.FindThread(threadId)!.Turns[0].Status.IsAborted);
    }

    [Fact]
    public async Task ReconnectSubscribeSnapshotMatchesHost()
    {
        var (data, workspace, port) = NewEndpoint("ws-reconnect");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var threadId = hostSide.Client.CreateThread("Demo", workspace);
        Assert.True(hostSide.Client.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(hostSide.Client, threadId, "Write"));

        await using (var firstClient = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port))
        {
            await WaitFor(() => firstClient.Client.FindThread(threadId) is not null);
        }

        Assert.True(hostSide.Client.Steer(threadId, "also touch CHANGELOG", out _));

        await using var reconnected = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var hostThread = hostSide.Client.FindThread(threadId)!;
        var clientThread = await WaitFor(() =>
        {
            var thread = reconnected.Client.FindThread(threadId);
            return thread is not null && thread.Turns.Length == hostThread.Turns.Length ? thread : null;
        });

        Assert.Equal(SnapshotItems(hostThread), SnapshotItems(clientThread));
        Assert.Equal(hostThread.Turns[0].Id, clientThread.Turns[0].Id);
        Assert.Equal(UserTexts(hostThread.Turns[0]), UserTexts(clientThread.Turns[0]));
    }

    [Fact]
    public async Task CompositionRootOpensOneFakeHost()
    {
        var (data, workspace, port) = NewEndpoint("composition-root");
        await using var session = await HostEngines.ListenOrAttachAsync(fake: true, data, port);
        Assert.True(session.OwnsHost);
        Assert.NotNull(session.Host);
        Assert.Equal(port, session.Port);
        var threadId = session.Client.CreateThread("Demo", workspace);
        Assert.NotNull(session.Host.FindThread(threadId));
        Assert.Equal(threadId, session.Client.FindThread(threadId)!.Id);
    }

    [Fact]
    public async Task BrowserOriginHandshakeIsRejected()
    {
        var (data, _, port) = NewEndpoint("ws-origin");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var stream = tcp.GetStream();
        var key = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        var request =
            "GET / HTTP/1.1\r\n" +
            "Host: 127.0.0.1:" + port + "\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Version: 13\r\n" +
            "Sec-WebSocket-Key: " + key + "\r\n" +
            "Origin: https://evil.example\r\n\r\n";
        var bytes = System.Text.Encoding.ASCII.GetBytes(request);
        await stream.WriteAsync(bytes);

        var buffer = new byte[256];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var read = await stream.ReadAsync(buffer, cts.Token);
        var response = System.Text.Encoding.ASCII.GetString(buffer, 0, read);
        Assert.StartsWith("HTTP/1.1 403", response, StringComparison.Ordinal);
        Assert.DoesNotContain("101", response.Split('\n')[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostWritesJanusRolloutAndNeverAcpPath()
    {
        var (data, workspace, port) = NewEndpoint("ws-rollout-path");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        hostSide.Client.CreateThread("Demo", workspace);

        Assert.True(File.Exists(Path.Combine(data, "rollout.jsonl")));
        Assert.False(File.Exists(Path.Combine(data, "acp", "rollout.jsonl")));
        Assert.False(Directory.Exists(Path.Combine(data, "acp")));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Janus"),
            LocalAhp.DefaultDataDirectory);
        Assert.DoesNotContain("acp", LocalAhp.DefaultDataDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MalformedJsonDoesNotDropTheConnection()
    {
        var (data, _, port) = NewEndpoint("ws-bad-json");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/"), CancellationToken.None);
        var bad = System.Text.Encoding.UTF8.GetBytes("{");
        await socket.SendAsync(bad, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
        var token = AhpToken.Read(data);
        var request = System.Text.Encoding.UTF8.GetBytes(AhpJson.Request(
            7,
            AhpMethods.Initialize,
            new { protocolVersion = AhpJson.ProtocolVersion, token }));
        await socket.SendAsync(request, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);

        var buffer = new byte[4096];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = await socket.ReceiveAsync(buffer, cts.Token);
        var response = System.Text.Encoding.UTF8.GetString(buffer, 0, received.Count);
        Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
        Assert.Contains("\"id\":7", response, StringComparison.Ordinal);
        Assert.Contains("sessionId", response, StringComparison.Ordinal);
        Assert.DoesNotContain(token, response, StringComparison.Ordinal);
    }

    [Fact]
    public void TokenCompareRejectsEmptyAndDifferentLengths()
    {
        Assert.False(AhpToken.Matches("ABCDEF", null));
        Assert.False(AhpToken.Matches("ABCDEF", ""));
        Assert.False(AhpToken.Matches("ABCDEF", "ABCDE"));
        Assert.False(AhpToken.Matches("ABCDEF", "ABCDEFG"));
        Assert.True(AhpToken.Matches("ABCDEF", "ABCDEF"));
    }

    [Fact]
    public async Task HostWritesTokenAndSecondClientReadsIt()
    {
        var (data, workspace, port) = NewEndpoint("ws-token");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var token = AhpToken.Read(data);
        Assert.Equal(64, token.Length);
        Assert.Matches("^[0-9A-F]{64}$", token);
        Assert.Equal(Path.Combine(data, "ahp-token"), AhpToken.PathFor(data));

        var threadId = hostSide.Client.CreateThread("Demo", workspace);
        var rollout = File.ReadAllText(Path.Combine(data, "rollout.jsonl"));
        Assert.DoesNotContain(token, rollout, StringComparison.Ordinal);

        await using var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.False(clientSide.OwnsHost);
        var seen = await WaitFor(() => clientSide.Client.FindThread(threadId));
        Assert.Equal("Demo", seen.Title);
    }

    [Fact]
    public async Task MissingTokenFileDoesNotAttach()
    {
        var (data, _, port) = NewEndpoint("ws-token-missing");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var other = Path.Combine(Path.GetTempPath(), "janus-host-other-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LocalAhp.ListenOrAttachAsync(other, new ScriptedTurnEngine(), port));
        Assert.Equal("AHP token file is missing.", ex.Message);
        Assert.True(hostSide.OwnsHost);
    }

    [Fact]
    public async Task ReplacedTokenFileIsRejected()
    {
        var (data, _, port) = NewEndpoint("ws-token-replaced");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        File.WriteAllText(AhpToken.PathFor(data), new string('a', 64) + "\n");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port));
        Assert.Equal("AHP token rejected.", ex.Message);
        Assert.True(hostSide.OwnsHost);
    }

    [Fact]
    public async Task NewHostReplacesTheToken()
    {
        var (data, _, port) = NewEndpoint("ws-token-rotate");
        string first;
        await using (var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port))
        {
            first = AhpToken.Read(data);
            Assert.True(hostSide.OwnsHost);
        }

        await using var restarted = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), FreePort());
        var second = AhpToken.Read(data);
        Assert.NotEqual(first, second);
        await using var client = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), restarted.Port);
        Assert.False(client.OwnsHost);
    }

    [Fact]
    public async Task AttachWaitsForTheTokenFile()
    {
        var (data, _, port) = NewEndpoint("ws-token-wait");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var token = AhpToken.Read(data);
        File.Delete(AhpToken.PathFor(data));

        var attaching = LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        await Task.Delay(150);
        Assert.False(attaching.IsCompleted);
        File.WriteAllText(AhpToken.PathFor(data), token + "\n");

        await using var client = await attaching.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(client.OwnsHost);
        Assert.True(hostSide.OwnsHost);
    }

    [Fact]
    public async Task MissingOrWrongTokenCannotSubscribeOrCreate()
    {
        var (data, workspace, port) = NewEndpoint("ws-token-reject");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var token = AhpToken.Read(data);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/"), CancellationToken.None);

        var missing = await SendTextAsync(
            socket,
            AhpJson.Request(1, AhpMethods.Initialize, new { protocolVersion = AhpJson.ProtocolVersion }));
        Assert.Contains("\"ok\":false", missing, StringComparison.Ordinal);
        Assert.Contains("AHP token rejected.", missing, StringComparison.Ordinal);
        Assert.DoesNotContain(token, missing, StringComparison.Ordinal);
        Assert.DoesNotContain("sessionId", missing, StringComparison.Ordinal);

        var wrong = await SendTextAsync(socket, AhpJson.Request(2, AhpMethods.Initialize, new { token = "nope" }));
        Assert.Contains("AHP token rejected.", wrong, StringComparison.Ordinal);
        Assert.DoesNotContain(token, wrong, StringComparison.Ordinal);

        var created = await SendTextAsync(
            socket,
            AhpJson.Request(3, AhpMethods.ThreadCreate, new { title = "Nope", workspace, mode = "coding" }));
        Assert.Contains("initialize first.", created, StringComparison.Ordinal);
        Assert.Empty(hostSide.Client.Snapshot.Threads);

        var blocked = await SendTextAsync(socket, AhpJson.Request(4, AhpMethods.Subscribe, new { }));
        Assert.Contains("initialize first.", blocked, StringComparison.Ordinal);
        Assert.DoesNotContain("snapshot", blocked, StringComparison.Ordinal);

        var accepted = await SendTextAsync(
            socket,
            AhpJson.Request(5, AhpMethods.Initialize, new { protocolVersion = AhpJson.ProtocolVersion, token }));
        Assert.Contains("sessionId", accepted, StringComparison.Ordinal);
        Assert.DoesNotContain(token, accepted, StringComparison.Ordinal);
        Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
    }

    [Fact]
    public async Task RawClientWithTheFileTokenCanSubscribe()
    {
        var (data, workspace, port) = NewEndpoint("ws-token-raw");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var threadId = hostSide.Client.CreateThread("Demo", workspace);
        var token = AhpToken.Read(data);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/"), CancellationToken.None);

        var initialized = await SendTextAsync(
            socket,
            AhpJson.Request(1, AhpMethods.Initialize, new { protocolVersion = AhpJson.ProtocolVersion, token }));
        Assert.Contains("sessionId", initialized, StringComparison.Ordinal);
        Assert.DoesNotContain(token, initialized, StringComparison.Ordinal);

        var subscribed = await SendTextAsync(socket, AhpJson.Request(2, AhpMethods.Subscribe, new { }));
        Assert.Contains(threadId, subscribed, StringComparison.Ordinal);
        Assert.DoesNotContain(token, subscribed, StringComparison.Ordinal);

        var dropped = await SendTextAsync(socket, AhpJson.Request(3, AhpMethods.Initialize, new { token = "nope" }));
        Assert.Contains("AHP token rejected.", dropped, StringComparison.Ordinal);
        var created = await SendTextAsync(
            socket,
            AhpJson.Request(4, AhpMethods.ThreadCreate, new { title = "Nope", workspace, mode = "coding" }));
        Assert.Contains("initialize first.", created, StringComparison.Ordinal);

        hostSide.Client.CreateThread("After deauth", workspace);
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(400)))
        {
            try
            {
                var leaked = await socket.ReceiveAsync(new byte[4096], quiet.Token);
                throw new InvalidOperationException(
                    "Deauthenticated client still received " + leaked.Count + " bytes.");
            }
            catch (OperationCanceledException)
            {
            }
        }

        Assert.Equal(2, hostSide.Client.Snapshot.Threads.Length);
    }


    private static async Task<string> SendTextAsync(System.Net.WebSockets.ClientWebSocket socket, string payload)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        await socket.SendAsync(bytes, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[65536];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = await socket.ReceiveAsync(buffer, cts.Token);
        if (!received.EndOfMessage)
        {
            throw new InvalidOperationException("Test response exceeded one frame.");
        }

        return System.Text.Encoding.UTF8.GetString(buffer, 0, received.Count);
    }

    private static (string Data, string Workspace, int Port) NewEndpoint(string label)
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-host-" + label + "-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(data, "ws");
        Directory.CreateDirectory(workspace);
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

    private static string SnapshotItems(Janus.Ahp.Thread thread) =>
        string.Join("|", thread.Turns.SelectMany(turn => turn.Items.Select(item => item.ToString())));

    private static IReadOnlyList<string> UserTexts(Turn turn) =>
        turn.Items.OfType<Item.UserMessage>().Select(item => item.text).ToList();

    private static bool HasApprovalKind(IAhpClient client, string threadId, string kindPart)
    {
        var turn = client.FindActiveTurn(threadId);
        if (turn is null)
        {
            return false;
        }

        foreach (var item in turn.Items)
        {
            var approval = Codec.tryApproval(item);
            if (approval != null)
            {
                var (_, kind, _) = approval.Value;
                if (kind.Contains(kindPart, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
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

    private static async Task WaitFor(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(8))
            {
                throw new TimeoutException("Condition not met.");
            }

            await Task.Delay(30);
        }
    }
}

