using System.Net;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Janus.Protocols.Acp;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

public class LocalAhpWebSocketTests
{
    private sealed class UsageEngine : ITurnEngine
    {
        internal readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken token)
        {
            if (request.SubagentDepth == 0)
            {
                var child = await request.Subagents!.SpawnAsync(new("explorer","inspect workspace"),token);
                await request.Subagents.WaitAsync([child.SubagentId],30000,token);
            }
            else
            {
                yield return new AgentMessageEvent(request.SessionId,request.TurnId,"answer","worker-private");
                yield return new TurnUsageEvent(request.SessionId,request.TurnId,120,10,75,120,1,1);
                await Finish.Task.WaitAsync(token);
            }
            yield return new TurnCompletedEvent(request.SessionId,request.TurnId);
        }
    }

    [Fact]
    public async Task PagedSubscriberGetsWorkerTotalsBeforeCompletionWithoutTheTranscript()
    {
        var (data, workspace, port) = NewEndpoint("paged-child-usage");
        var engine = new UsageEngine();
        try
        {
            await using var gateway = await LocalAhp.ListenAsync(data,engine,port);
            var id = gateway.Client.CreateSession("parent",workspace);
            await using var desktop = await LocalGateway.ConnectAsync(data,port,false,paged:true);
            var client = desktop.Client;
            client.SelectHistory(id);
            Assert.True(gateway.Client.TryStartTurn(id,"test",out var error),error);
            try
            {
                var snapshot = await WaitFor(() =>
                {
                    var state = client.Snapshot;
                    return state.UsageOutsidePage.Values.Any(p=>p.Totals.Input==120) ? state : null;
                });
                var worker = Assert.Single(snapshot.SubagentsFor(id));
                Assert.Empty(worker.ActiveTurnOrNull!.Items);
                Assert.Equal(75,snapshot.UsageOutsidePage[worker.Id].Totals.Cached);
                Assert.DoesNotContain("worker-private",System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(snapshot)));
            }
            finally { engine.Finish.TrySetResult(); }
            await WaitFor(() => client.FindSession(id)?.Turns.LastOrDefault(t=>t.Status.IsCompleted));
            var final = Assert.Single(client.Snapshot.UsageOutsidePage.Values);
            Assert.Equal(10,final.Totals.Output);
        }
        finally { Directory.Delete(data,true); }
    }

    [Fact]
    public async Task NonReadingSubscriberCannotBlockAnotherSession()
    {
        var (data, workspace, port) = NewEndpoint("backpressure");
        try
        {
            await using var gateway = await LocalAhp.ListenAsync(data, new BurstEngine(), port);
            var a = gateway.Client.CreateSession("burst", workspace);
            var b = gateway.Client.CreateSession("interactive", workspace);
            using var slow = new System.Net.WebSockets.ClientWebSocket();
            slow.Options.Proxy = null;
            await slow.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
            await SendTextAsync(slow, AhpJson.Request(1, "initialize", new { token = AhpToken.Read(data) }));
            await SendTextAsync(slow, AhpJson.Request(2, "session/subscribe", new { paged = true, threadId = a }));
            await using var fast = await LocalGateway.ConnectAsync(data, port, false, paged: true);
            fast.Client.SelectHistory(b);
            Assert.True(gateway.Client.TryStartTurn(a, "flood", out _));
            await WaitFor(() => gateway.Client.FindSession(a)?.Turns.LastOrDefault(t => t.Status.IsCompleted));
            Assert.True(fast.Client.TryStartTurn(b, "small", out _));
            await WaitFor(() => fast.Client.FindSession(b)?.Turns.LastOrDefault(t => t.Status.IsCompleted));
            Assert.Empty(fast.Client.FindSession(a)!.Turns.Last().Items);
            slow.Abort();
        }
        finally { Directory.Delete(data, true); }
    }

    private sealed class BurstEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals,
            SteerMailbox mailbox, [EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            if (request.UserText == "flood")
            {
                var text = new string('a', 48000);
                for (var i = 0; i < 512; i++)
                {
                    token.ThrowIfCancellationRequested();
                    yield return new AgentMessageEvent(request.SessionId, request.TurnId, "answer", text += "b");
                }
            }
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }

    [Fact]
    public async Task MentionFilesReportsPartialResultsAndCanSearchAnOmittedDirectory()
    {
        var (data, workspace, port) = NewEndpoint("mention-limit");
        try
        {
            var first = Directory.CreateDirectory(Path.Combine(workspace, "first"));
            var last = Directory.CreateDirectory(Path.Combine(workspace, "src"));
            File.WriteAllText(Path.Combine(last.FullName, "target.fs"), "");
            for (var i = 0; i < 4096; i++)
                File.WriteAllText(Path.Combine(first.FullName, $"{i}.txt"), "");

            await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
            var id = owner.Client.CreateSession("Files", workspace);
            await using var desktop = await LocalGateway.ConnectAsync(data, port, true, paged: true);
            var client = desktop.Client;
            var files = client.MentionFiles(id);
            Assert.True(files.Truncated);
            Assert.NotEmpty(files.Paths);
            Assert.DoesNotContain("src/target.fs", files.Paths);
            var narrowed = client.MentionFiles(id, "src");
            Assert.False(narrowed.Truncated);
            Assert.Equal("src/target.fs", Assert.Single(narrowed.Paths));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => owner.Client.MentionFiles(id, "src", cancelled.Token));
            Assert.Throws<OperationCanceledException>(() => client.MentionFiles(id, "src", cancelled.Token));
            Assert.False(client.MentionFiles(id, "src").Truncated);
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public async Task DirectoryOmitsBodiesAndPagesOnlySelectedHistoryAcrossUnrelatedTraffic()
    {
        var (data, workspace, port) = NewEndpoint("paged");
        try
        {
            var log = Path.Combine(data, "rollout.jsonl");
            using (var store = new RolloutStore(log))
            {
                foreach (var id in Enumerable.Range(0, 40).Select(i => $"s{i}"))
                {
                    store.Append(Janus.Ahp.Action.NewSessionCreated(id, id, workspace, "coding"));
                    for (var i = 0; i < (id == "s0" ? 47 : 1); i++)
                    {
                        store.Append(Janus.Ahp.Action.NewTurnStarted(id, $"{id}-{i}", $"private:{id}-{i}:" + new string('x', 64000)));
                        store.Append(Janus.Ahp.Action.NewTurnCompleted(id, $"{id}-{i}"));
                    }
                }
            }
            await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
            await using var desktop = await LocalGateway.ConnectAsync(data, port, true, paged: true);
            var client = desktop.Client;
            Assert.Equal(40, client.Snapshot.Sessions.Length);
            var directory = System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(client.Snapshot));
            Assert.DoesNotContain("private:", directory);
            Assert.True(directory.Length < 100000);
            Assert.Equal(["s0"], client.SearchHistory("private:s0-1:"));
            var exported = client.ReadTurns("s0");
            Assert.Equal(Enumerable.Range(0, 47).Select(i => $"s0-{i}"), exported.Select(turn => turn.Id));
            Assert.All(exported, turn => Assert.NotEmpty(turn.Items));
            Assert.Empty(client.FindSession("s0")!.Turns.Head.Items);
            client.SelectHistory("s0");
            Assert.Equal(20, client.FindSession("s0")!.Turns.Length);
            Assert.Equal(47, client.TurnCount("s0"));
            File.WriteAllText(Path.Combine(workspace, "mention me.txt"), "private file body");
            var files = client.MentionFiles("s0");
            Assert.False(files.Truncated);
            Assert.Contains("mention me.txt", files.Paths);
            var excerpt = client.MentionExcerpt("s1");
            Assert.Contains("private:s1-0:", excerpt);
            Assert.True(excerpt!.Length < 1100);
            Assert.Empty(client.FindSession("s1")!.Turns.Last().Items);
            Assert.NotEmpty(client.ReadTurns("s1").Head.Items);
            Assert.Empty(client.FindSession("s1")!.Turns.Last().Items);
            Assert.Equal(20, client.FindSession("s0")!.Turns.Length);
            var before = File.ReadAllBytes(log);
            client.LoadEarlier("s0");
            Assert.Equal("s0-7", client.FindSession("s0")!.Turns.Head.Id);
            client.LoadEarlier("s0");
            Assert.Equal(Enumerable.Range(0, 47).Select(i => $"s0-{i}"), client.FindSession("s0")!.Turns.Select(t => t.Id));
            Assert.Equal(before, File.ReadAllBytes(log));
            Assert.True(owner.Client.SetSessionWorkMode("s1", "ask", out _));
            Assert.True(owner.Client.TryStartTurn("s1", "unrelated", out _));
            await WaitFor(() => client.FindSession("s1")?.Turns.FirstOrDefault(t => t.Id != "s1-0" && t.Status.IsCompleted));
            Assert.True(owner.Client.SetSessionWorkMode("s0", "ask", out _));
            Assert.True(client.TryStartTurn("s0", "focused", out _));
            await WaitFor(() => client.FindSession("s0")?.Turns.FirstOrDefault(t => !t.Id.StartsWith("s0-") && t.Status.IsCompleted));
            Assert.Equal(48, client.FindSession("s0")!.Turns.Length);
            client.SelectHistory("s1");
            Assert.Equal(2, client.FindSession("s1")!.Turns.Length);
            Assert.Empty(client.FindSession("s0")!.Turns.Last().Items);
        }
        finally { Directory.Delete(data, true); }
    }

    [Fact]
    public async Task ClosingLocalCollectorCannotBlockOrExposeGatewayRequests()
    {
        var (data, workspace, port) = NewEndpoint("no-collector");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var collector = new TcpListener(IPAddress.Loopback, 0);
        collector.Start();
        await using var export = LocalTraceExport.Start("http://" + collector.LocalEndpoint);
        Assert.NotNull(export);
        Assert.Null(LocalTraceExport.Start("http://example.invalid:4318"));
        await using var attached = await LocalGateway.ConnectAsync(data, port, true);
        var id = attached.Client.CreateSession("private-title", workspace);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using (var connection = await collector.AcceptTcpClientAsync(timeout.Token))
        {
            var stream = connection.GetStream();
            using var buffer = new MemoryStream();
            var bytes = new byte[8192];
            string payload;
            do
            {
                var n = await stream.ReadAsync(bytes, timeout.Token);
                Assert.True(n > 0);
                buffer.Write(bytes, 0, n);
                payload = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
            } while (!payload.Contains("0\r\n\r\n", StringComparison.Ordinal));
            Assert.Contains("POST /v1/traces", payload);
            Assert.Contains("\"traceId\"", payload);
            Assert.DoesNotContain("private-title", payload);
            Assert.DoesNotContain(AhpToken.Read(data), payload);
        }
        collector.Stop();
        Assert.True(attached.Client.SetSessionWorkMode(id, "ask", out _));
        Assert.True(attached.Client.TryStartTurn(id, "private-prompt", out _));
        await WaitFor(() => owner.Client.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
    }

    [Fact]
    public async Task TokenFailureReturnsStableRedactedEvidenceWithoutReflectingInput()
    {
        var (data, _, port) = NewEndpoint("gateway-error");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.Proxy = null;
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
        var before = DateTimeOffset.UtcNow;
        var reply = await SendTextAsync(socket, AhpJson.Request(1, "initialize", new { token = "private-sentinel" }));
        Assert.DoesNotContain("private-sentinel", reply);
        Assert.DoesNotContain(AhpToken.Read(data), reply);
        var error = JsonNode.Parse(reply)!["result"]!;
        Assert.Equal("AHP_TOKEN_REJECTED", error["code"]?.ToString());
        Assert.Equal("gateway", error["source"]?.ToString());
        Assert.Equal("gateway.authentication", error["wikiId"]?.ToString());
        Assert.InRange(error["observedAt"]!.GetValue<DateTimeOffset>(), before, DateTimeOffset.UtcNow);
        Assert.True(error["requiresUserAction"]!.GetValue<bool>());
        Assert.False(error["retryable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ReadinessIsAuthenticatedAndDoesNotExposeTheDirectoryOrToken()
    {
        var (data, _, port) = NewEndpoint("gateway-ready");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(5) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("ready")).StatusCode);
        var token = AhpToken.Read(data);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.Equal("ready", await client.GetStringAsync("ready"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("admin")).StatusCode);
    }

    [Fact]
    public async Task RetryingLostTurnReplyAfterDisconnectDoesNotExecuteTwice()
    {
        var (data, workspace, port) = NewEndpoint("lost-turn");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var id = owner.Client.CreateSession("receipt", workspace);
        Assert.True(owner.Client.SetSessionWorkMode(id, "ask", out _));
        var requestKey = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            using var socket = new System.Net.WebSockets.ClientWebSocket();
            socket.Options.Proxy = null;
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
            var init = JsonNode.Parse(await SendTextAsync(socket, AhpJson.Request(1, "initialize", new { token = AhpToken.Read(data) })));
            var instanceId = init!["result"]!["instanceId"]!.GetValue<Guid>();
            var request = AhpJson.Request(2, "turn/start", new { threadId = id, text = "once", instanceId, requestKey });
            if (i == 0)
            {
                await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(request),
                    System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
                await WaitFor(() => owner.Client.FindSession(id)?.Turns.FirstOrDefault(t => t.Status.IsCompleted));
                socket.Abort();
            }
            else Assert.True(JsonNode.Parse(await SendTextAsync(socket, request))!["result"]!["ok"]!.GetValue<bool>());
        }
        Assert.Single(owner.Client.FindSession(id)!.Turns);
    }

    [Fact]
    public async Task LostCreateResponseCanBeRecoveredButKeyCannotChangeArguments()
    {
        var (data, workspace, port) = NewEndpoint("gateway-receipts");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var key = Guid.NewGuid();
        async Task<JsonNode> Submit(string title, bool loseReply = false)
        {
            using var socket = new System.Net.WebSockets.ClientWebSocket();
            socket.Options.Proxy = null;
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
            var initialized = JsonNode.Parse(await SendTextAsync(socket, AhpJson.Request(1, "initialize", new { token = AhpToken.Read(data) })));
            var instanceId = initialized!["result"]!["instanceId"]!.GetValue<Guid>();
            var request = AhpJson.Request(2, "thread/create", new { title, workspace, mode = "coding", instanceId, requestKey = key });
            if (loseReply)
            {
                await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(request),
                    System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
                await WaitFor(() => owner.Client.Snapshot.Sessions.FirstOrDefault());
                socket.Abort();
                return new JsonObject();
            }
            return JsonNode.Parse(await SendTextAsync(socket, request))!["result"]!;
        }
        _ = await Submit("once", loseReply: true);
        var recovered = await Submit("once");
        Assert.Equal(Assert.Single(owner.Client.Snapshot.Sessions).Id, recovered["threadId"]!.GetValue<string>());
        Assert.False((await Submit("different"))["ok"]!.GetValue<bool>());
        Assert.Single(owner.Client.Snapshot.Sessions);
    }

    [Fact]
    public async Task DiscoveryRejectsForeignListenerWithoutSendingAToken()
    {
        var (data, _, _) = NewEndpoint("gateway-occupied");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LocalGateway.ConnectAsync(data, port, true));
        Assert.Contains("occupied", error.Message);
        Assert.False(listener.Pending());
        Assert.False(File.Exists(AhpToken.PathFor(data)));
    }

    [Fact]
    public async Task ReconnectUsesNewTokenAndResetsSequenceAfterGatewayRestart()
    {
        var (data, workspace, port) = NewEndpoint("gateway-reconnect");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var id = owner.Client.CreateSession("before", workspace);
        await using var observer = await LocalGateway.ConnectAsync(data, port, true);
        Assert.True(observer.Client.SetSessionTitle(id, "second", out _));
        await owner.DisposeAsync();
        await using var next = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        Assert.True(next.Client.SetSessionTitle(id, "after", out _));
        await WaitFor(() => observer.Client.FindSession(id)?.Title == "after" ? id : null);
        Assert.True(observer.Client.SetSessionTitle(id, "confirmed", out _));
        Assert.Equal("confirmed", next.Client.FindSession(id)!.Title);
    }

    [Fact]
    public async Task DirectoryOwnershipPrecedesTokenRotationEvenOnAnotherPort()
    {
        var (data, workspace, port) = NewEndpoint("gateway-owner");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var token = AhpToken.Read(data);
        var alternate = FreePort();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var other = await LocalAhp.ListenAsync(Path.Combine(data, "."), new ScriptedTurnEngine(), alternate);
        });
        Assert.Contains("directory", error.Message);
        Assert.Equal(token, AhpToken.Read(data));
        var id = owner.Client.CreateSession("original", workspace);
        await using var observer = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.Equal("original", observer.Client.FindSession(id)!.Title);
    }

    [Fact]
    public async Task ConnectionCanBeReleasedByBothReceiveLoopAndServerShutdown()
    {
        var connection = new AhpWebSocketServer.Connection(new System.Net.WebSockets.ClientWebSocket());
        var disconnected = connection.Source.Closed;
        await connection.DisposeAsync();
        await connection.DisposeAsync();
        Assert.True(disconnected.IsCancellationRequested);
    }

    [Fact]
    public async Task PluginManagementRoundTripsOverAhpAndRefreshesOtherClients()
    {
        using var files = new KnowledgeFixture();
        var package = PluginTests.CreatePackage(files.Root, "source", """{"schemaVersion":1,"id":"review","version":"1.2.0","skills":["check"]}""");
        PluginTests.Write(package, "check/SKILL.md", KnowledgeCatalogTests.Skill("check", "Review package", "PRIVATE-PLUGIN-BODY"));
        var port = FreePort();
        await using var owner = await LocalAhp.ListenAsync(files.Data, new ScriptedTurnEngine(), port);
        var thread = owner.Client.CreateSession("Plugins", files.Workspace);
        await using var editor = await LocalAhp.ListenOrAttachAsync(files.Data, new ScriptedTurnEngine(), port);
        await using var observer = await LocalAhp.ListenOrAttachAsync(files.Data, new ScriptedTurnEngine(), port);
        var revisions = 0;
        observer.Client.ActionApplied += (_, action) => { if (action.IsCustomizationsChanged) Interlocked.Increment(ref revisions); };

        Assert.True(editor.Client.InstallPlugin(thread, KnowledgeScope.Workspace, package, out var error), error);
        await WaitFor(() => Volatile.Read(ref revisions) == 1);
        Assert.True(observer.Client.TryDiscoverPlugins(thread, out var catalog, out error), error);
        var installed = Assert.Single(catalog.Plugins);
        Assert.Equal(PluginAvailability.Disabled, installed.Availability);
        Assert.Equal("1.2.0", installed.Version);
        Assert.True(editor.Client.SetPluginEnabled(thread, installed.Scope, installed.Id, installed.Revision, true, out error), error);
        await WaitFor(() => Volatile.Read(ref revisions) == 2);
        Assert.True(observer.Client.TryDiscoverPlugins(thread, out catalog, out error), error);
        Assert.Equal(PluginAvailability.Ready, Assert.Single(catalog.Plugins).Availability);
        Assert.True(observer.Client.TryDiscoverKnowledge(thread, out var knowledge, out error), error);
        Assert.Equal("workspace/plugins/review/skills/check", Assert.Single(knowledge.Skills).Id);
        Assert.DoesNotContain("PRIVATE-PLUGIN-BODY", System.Text.Json.JsonSerializer.Serialize(catalog, AhpJson.Options));
        Assert.DoesNotContain("CustomizationsChanged", File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl")));
    }

    [Fact]
    public async Task HookTrustCredentialsAndExecutionRoundTripWithoutPublishingLaunchData()
    {
        using var files = new KnowledgeFixture();
        const string secret = "PRIVATE-HOOK-CREDENTIAL-TEST";
        var variable = "JANUS_TEST_HOOK_" + Guid.NewGuid().ToString("N");
        HookTestFiles.Add(files, "verify", HookStage.BeforeTurnStart,
            $"if ($env:HOOK_TOKEN -ne '{secret}' -or [Environment]::GetEnvironmentVariable('{variable}')) {{ exit 3 }}\n[Console]::Out.Write($env:HOOK_TOKEN)",
            "PRIVATE-HOOK-ARG", credentials: new { HOOK_TOKEN = new { local = "verify", env = variable } });
        var port = FreePort();
        Environment.SetEnvironmentVariable(variable, secret);
        try
        {
            await using var owner = await LocalAhp.ListenAsync(files.Data, new CodingLiteTurnEngine(new HookTurnTests.HookModel()), port);
            var thread = owner.Client.CreateSession("Hooks", files.Workspace);
            await using var attached = await LocalAhp.ListenOrAttachAsync(files.Data, new ScriptedTurnEngine(), port);
            var client = attached.Client;
            var notices = new ConcurrentQueue<string>();
            client.ActionApplied += (_, action) => notices.Enqueue(System.Text.Json.JsonSerializer.Serialize(Codec.toDto(action)));
            Assert.True(client.TryDiscoverKnowledge(thread, out var discovery, out var error), error);
            var hook = Assert.Single(discovery.Hooks.Definitions);
            Assert.False(hook.Trusted);
            Assert.True(client.TryDescribeHook(thread, hook.DefinitionId, hook.ConfigHash, out var preview, out error), error);
            Assert.Contains("PRIVATE-HOOK-ARG", preview);
            Assert.DoesNotContain(secret, preview);
            if (OperatingSystem.IsWindows())
            {
                Assert.True(client.ChangeHookCredential(thread, hook.DefinitionId, hook.ConfigHash, "HOOK_TOKEN", secret, out error), error);
                Environment.SetEnvironmentVariable(variable, "different-fallback-value");
            }
            Assert.True(client.SetHookTrust(thread, hook.DefinitionId, hook.ConfigHash, true, out error), error);
            Assert.True(client.SetHookOverride(thread, hook.Name, HookOverride.Enable, out error), error);
            Assert.True(client.SetSessionApprovalPolicy(thread, "bypass", out error), error);
            Assert.True(client.TryStartTurn(thread, "verify", out error), error);
            await WaitFor(() => client.FindSession(thread)!.Turns.Any(turn => turn.Status.IsCompleted));
            var item = Assert.Single(HookTurnTests.HookItems(client.FindSession(thread)!.Turns.Single()));
            Assert.Equal("Completed", HookTurnTests.Outcome(item));
            if (OperatingSystem.IsWindows())
            {
                Assert.True(client.ChangeHookCredential(thread, hook.DefinitionId, hook.ConfigHash, "HOOK_TOKEN", null, out error), error);
                Assert.Empty(Directory.GetFiles(Path.Combine(files.Data, "credentials/hook"), "*.bin"));
            }
            Assert.All(notices, notice => Assert.DoesNotContain("PRIVATE-HOOK-", notice));
            Assert.DoesNotContain("PRIVATE-HOOK-", System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(client.Snapshot)));
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public async Task KnowledgeDiscoveryRoundTripsMetadataOnlyOverAuthenticatedWebSocket()
    {
        var (data, workspace, port) = NewEndpoint("ws-knowledge");
        var skill = Path.Combine(workspace, ".janus/skills/review");
        var memory = Path.Combine(data, "customizations/memory");
        Directory.CreateDirectory(skill);
        Directory.CreateDirectory(memory);
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), KnowledgeCatalogTests.Skill("review", "Review locally", "PRIVATE-SKILL-BODY"));
        File.WriteAllText(Path.Combine(memory, "preferences.md"), "# Preferences\nPRIVATE-MEMORY-BODY");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var thread = owner.Client.CreateSession("Knowledge", workspace);
        await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.True(attached.Client.TryDiscoverKnowledge(thread, out var discovery, out var error), error);
        Assert.Equal("workspace/review", Assert.Single(discovery.Skills).Id);
        Assert.Equal("global/preferences", Assert.Single(discovery.Memories).Id);
        Assert.True(discovery.RuntimeSupported);
        Assert.DoesNotContain("PRIVATE-", System.Text.Json.JsonSerializer.Serialize(discovery, AhpJson.Options));
        Assert.True(attached.Client.TryGetCustomizationsDirectory(thread, true, out var directory, out error), error);
        Assert.True(Directory.Exists(Path.Combine(directory, "memory")));
        Assert.True(Directory.Exists(Path.Combine(directory, "skills")));
        Assert.False(attached.Client.TryDiscoverKnowledge("missing", out _, out error));
        Assert.Equal("Thread not found.", error);
    }

    [Fact]
    public async Task McpCredentialManagementIsPointToPointAndOnlyReferenceStatusFansOut()
    {
        var (data, workspace, port) = NewEndpoint("ws-mcp-credentials");
        var directory = Path.Combine(workspace, ".janus", "mcp");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "secure.json"), """{"command":"echo","credentials":{"API_TOKEN":{"local":"account"}}}""");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var thread = owner.Client.CreateSession("Credentials", workspace);
        await using var client = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        await using var observer = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var notices = new ConcurrentQueue<string>();
        observer.Client.ActionApplied += (_, action) => notices.Enqueue(System.Text.Json.JsonSerializer.Serialize(Codec.toDto(action)));
        Assert.True(client.Client.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
        var definition = Assert.Single(discovery.Definitions);
        var saved = client.Client.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", "PRIVATE-SOCKET-CREDENTIAL", out error);
        if (!OperatingSystem.IsWindows()) { Assert.False(saved); return; }
        Assert.True(saved, error);
        await WaitFor(() => notices.Count >= 1);
        Assert.True(observer.Client.TryDiscoverSessionMcp(thread, out discovery, out error), error);
        var row = Assert.Single(discovery.Definitions);
        Assert.True(Assert.Single(row.Credentials).Stored);
        Assert.True(Assert.Single(row.Credentials).Available);
        Assert.False(row.Trusted);
        Assert.True(client.Client.TryDescribeMcpDefinition(thread, definition.DefinitionId, definition.ConfigHash, out var preview, out error), error);
        Assert.DoesNotContain("PRIVATE-SOCKET-CREDENTIAL", preview);
        Assert.True(client.Client.ForgetMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", out error), error);
        await WaitFor(() => notices.Count >= 2);
        Assert.True(observer.Client.TryDiscoverSessionMcp(thread, out discovery, out error), error);
        Assert.False(Assert.Single(Assert.Single(discovery.Definitions).Credentials).Available);
        Assert.All(notices, notice => Assert.DoesNotContain("PRIVATE-SOCKET-CREDENTIAL", notice));
        Assert.DoesNotContain("PRIVATE-SOCKET-CREDENTIAL", System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(observer.Client.Snapshot)));
        Assert.DoesNotContain("PRIVATE-SOCKET-CREDENTIAL", File.ReadAllText(Path.Combine(data, "rollout.jsonl")));
    }

    [Fact]
    public async Task ScopedMcpControlPlaneRoundTripsAndNotifiesEveryClientWithoutPublishingLaunchData()
    {
        var (data, workspace, port) = NewEndpoint("ws-customizations");
        var directory = Path.Combine(workspace, ".janus", "mcp");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "desk.json"), """{"command":"echo","args":["SOCKET-PRIVATE"]}""");
        await using var owner = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var thread = owner.Client.CreateSession("MCP", workspace);
        await using var one = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        await using var two = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var notices = new ConcurrentQueue<string>();
        two.Client.ActionApplied += (_, action) => notices.Enqueue(System.Text.Json.JsonSerializer.Serialize(Codec.toDto(action)));
        Assert.True(one.Client.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
        var definition = Assert.Single(discovery.Definitions);
        Assert.True(one.Client.TryDescribeMcpDefinition(thread, definition.DefinitionId, definition.ConfigHash, out var preview, out error), error);
        Assert.Contains("SOCKET-PRIVATE", preview);
        Assert.True(one.Client.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, true, out error), error);
        await WaitFor(() => notices.Count >= 1);
        Assert.True(two.Client.TryDiscoverSessionMcp(thread, out discovery, out error), error);
        Assert.True(Assert.Single(discovery.Definitions).Trusted);
        Assert.True(two.Client.SetMcpDefinitionEnabled(thread, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        Assert.True(one.Client.SetMcpOverride(thread, "desk", McpOverride.Enable, out error), error);
        Assert.True(one.Client.ReloadCustomizations(thread, out error), error);
        Assert.True(one.Client.TryGetCustomizationsDirectory(thread, true, out var path, out error), error);
        Assert.Equal(Path.Combine(workspace, ".janus"), path);
        await WaitFor(() => notices.Count >= 4);
        Assert.True(two.Client.TryDiscoverSessionMcp(thread, out discovery, out error), error);
        var row = Assert.Single(discovery.Definitions);
        Assert.False(row.Enabled);
        Assert.Equal(McpOverride.Enable, row.Override);
        Assert.True(row.Effective);
        Assert.True(two.Client.SetMcpDefinitionTrust(thread, definition.DefinitionId, definition.ConfigHash, false, out error), error);
        await WaitFor(() => notices.Count >= 5);
        Assert.All(notices, notice => Assert.DoesNotContain("SOCKET-PRIVATE", notice));
        Assert.DoesNotContain("SOCKET-PRIVATE", System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(two.Client.Snapshot)));
        Assert.DoesNotContain("SOCKET-PRIVATE", File.ReadAllText(Path.Combine(data, "rollout.jsonl")));
    }

    [Fact]
    public async Task McpDiscoveryRoundTripsOverAuthenticatedWebSocket()
    {
        var (data, workspace, port) = NewEndpoint("ws-mcp-discovery");
        var directory = Path.Combine(workspace, ".janus", "mcp");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "desk.json"), """{"command":"SOCKET-PRIVATE","args":["SOCKET-ARG"]}""");
        File.WriteAllText(Path.Combine(directory, "broken.json"), """{"command":""}""");
        await using var host = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var thread = host.Client.CreateSession("Discovery", workspace);
        await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.True(attached.Client.TryDiscoverSessionMcp(thread, out var result, out var error), error);
        var desk = Assert.Single(result.Definitions, d => d.Name == "desk");
        Assert.Equal(McpDefinitionSource.Workspace, desk.Source);
        Assert.Equal(McpDefinitionStatus.Discovered, desk.Status);
        Assert.True(desk.IsPreferred);
        Assert.Contains(result.Diagnostics, d => d.Location == ".janus/mcp/broken.json");
        Assert.DoesNotContain("SOCKET-PRIVATE", System.Text.Json.JsonSerializer.Serialize(result));
        Assert.DoesNotContain("SOCKET-ARG", System.Text.Json.JsonSerializer.Serialize(result));
        Assert.False(attached.Client.TryDiscoverSessionMcp("missing", out _, out error));
        Assert.Equal("Thread not found.", error);
    }

    [Fact]
    public async Task SessionMcpTrustFansOutRedactedAndDescribeIsPointToPoint()
    {
        var (data, workspace, port) = NewEndpoint("ws-mcp-trust");
        await using var host = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var thread = host.Client.CreateSession("MCP", workspace);
        await WaitFor(() => attached.Client.FindSession(thread) is not null);
        Assert.True(host.Client.AttachSessionMcp(thread, "desk", "echo", "PRIVATE-ARGS", out var error), error);
        await WaitFor(() => attached.Client.FindSession(thread)?.McpBindings.Count() == 1);
        var binding = Assert.Single(attached.Client.FindSession(thread)!.McpBindings);
        Assert.Equal(McpTrust.Pending, binding.Trust);
        var snapshot = System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(attached.Client.Snapshot));
        Assert.DoesNotContain("PRIVATE-ARGS", snapshot);
        Assert.False(attached.Client.TryDescribeSessionMcp(thread, "desk", "old-id", out _, out _));
        Assert.True(attached.Client.TryDescribeSessionMcp(thread, "desk", binding.DefinitionId, out var preview, out error), error);
        Assert.Contains("PRIVATE-ARGS", preview);
        Assert.True(attached.Client.SetSessionMcpTrust(thread, "desk", binding.DefinitionId, true, out error), error);
        await WaitFor(() => Assert.Single(host.Client.FindSession(thread)!.McpBindings).Trust == McpTrust.Trusted);
        await WaitFor(() => Assert.Single(attached.Client.FindSession(thread)!.McpBindings).Trust == McpTrust.Trusted);
        Assert.True(attached.Client.ReconcileSessionMcp(thread, [], out error), error);
        await WaitFor(() => Assert.Single(host.Client.FindSession(thread)!.McpBindings).Trust == McpTrust.Pending);
        await WaitFor(() => Assert.Single(attached.Client.FindSession(thread)!.McpBindings).Trust == McpTrust.Pending);
        Assert.True(attached.Client.ReconcileSessionMcp(thread, [new("replacement", "echo", "REPLACEMENT-SECRET")], out error), error);
        await WaitFor(() => host.Client.FindSession(thread)!.McpBindings.Any(b => b.Name == "replacement"));
        var replacement = Assert.Single(host.Client.FindSession(thread)!.McpBindings);
        Assert.Equal(McpTrust.Pending, replacement.Trust);
        Assert.DoesNotContain("REPLACEMENT-SECRET", System.Text.Json.JsonSerializer.Serialize(Codec.hostStateToDto(host.Client.Snapshot)));
        Assert.True(host.Client.ClearSessionMcp(thread, out error), error);
        await WaitFor(() => attached.Client.FindSession(thread)!.McpBindings.IsEmpty);
    }

    [Fact]
    public async Task SecondAttachSeesExistingSessionOnTheSamePort()
    {
        var (data, workspace, port) = NewEndpoint("ws-attach");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.True(hostSide.OwnsHost);
        using var local = hostSide.Host!.Subscribe();
        Assert.Equal(JanusBuildInfo.Current, hostSide.Client.HostBuild);
        Assert.Equal(hostSide.Client.HostBuild, local.HostBuild);
        var threadId = hostSide.Client.CreateSession("Demo", workspace);

        await using var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.False(clientSide.OwnsHost);
        Assert.Null(clientSide.Host);
        Assert.Equal(hostSide.Client.HostBuild, clientSide.Client.HostBuild);

        var seen = await WaitFor(() => clientSide.Client.FindSession(threadId));
        Assert.Equal("Demo", seen.Title);
        Assert.Equal(workspace, seen.Workspace);
        Assert.Equal(threadId, hostSide.Client.FindSession(threadId)!.Id);
    }

    [Fact]
    public async Task VisionFollowsTheSelectedModelUnlessPinnedOrDisabled()
    {
        var (data, workspace, port) = NewEndpoint("ws-vision-selection");
        var path = Path.Combine(data, ProviderCatalog.DefaultFileName);
        await File.WriteAllTextAsync(path, """
            {"model":"local/text","providers":{
              "local":{"baseUrl":"http://localhost:1234/v1","models":{"text":{},"eyes":{"imageInput":true}}},
              "kilo":{"baseUrl":"https://ai-gateway.kilo.ai/api/v1","apiKey":"fixture",
                      "models":{"openai/gpt-6.3-astra":{}}}}}
            """);
        ProviderResolution Providers() => ProviderResolution.Isolated(new Dictionary<string,string?>(),
            ProviderCatalog.Load(path)) with { CatalogPath = path };
        var engine = new HeldTurnEngine();
        await using var host = await LocalAhp.ListenAsync(data, engine, port, providers: Providers);
        var client = host.Client;
        async Task<TurnRequest> Start(string model)
        {
            var id = client.CreateSession("Visual", workspace);
            Assert.True(client.SetSessionModel(id, model, out var error), error);
            Assert.True(client.TryStartTurn(id, "check", out error), error);
            return await engine.NextRequestAsync();
        }
        const string astra = "kilo/openai/gpt-6.3-astra";
        var automatic = await Start(astra);
        Assert.Equal(astra, automatic.Vision?.Target);
        Assert.False(automatic.ModelCapabilities!.ImageInput);
        using var first = automatic.Vision!.Create();
        using var second = automatic.Vision.Create();
        Assert.NotSame(first, second);
        Assert.IsType<KiloResponsesClient>(first);
        Assert.Null(ProviderCatalog.Load(path).ModelRoutes.Vision);
        Assert.Null((await Start("local/text")).Vision);
        Assert.Equal("local/eyes", (await Start("local/eyes")).Vision?.Target);
        Assert.True(client.SetModelRoute("vision", "local/eyes", out var error), error);
        Assert.Equal("local/eyes", (await Start(astra)).Vision?.Target);
        ProviderCatalog.SetModelRoute("vision", "removed/eyes", path);
        Assert.Null((await Start(astra)).Vision);
        Assert.True(client.SetModelRoute("vision", "off", out error), error);
        Assert.Equal("off", ProviderCatalog.Load(path).ModelRoutes.Vision);
        Assert.Null((await Start(astra)).Vision);
        Assert.True(client.SetModelRoute("vision", null, out error), error);
        Assert.Equal(astra, (await Start(astra)).Vision?.Target);
    }

    [Fact]
    public async Task ModelRoutesPersistAcrossClientsAndBindForEachTurn()
    {
        var (data, workspace, port) = NewEndpoint("ws-model-routes");
        var path = Path.Combine(data, ProviderCatalog.DefaultFileName);
        await File.WriteAllTextAsync(path, """
            {"model":"local/original","providers":{"local":{"baseUrl":"http://localhost:1234/v1",
              "models":{"original":{},"chat":{},"summary":{},"judge":{},"eyes":{"imageInput":true}}}}}
            """);
        ProviderResolution Providers() => ProviderResolution.Isolated(new Dictionary<string, string?>(),
            ProviderCatalog.Load(path)) with { CatalogPath = path };
        var engine = new HeldTurnEngine();
        await using var host = await LocalAhp.ListenAsync(data, engine, port, providers: Providers);
        await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var client = attached.Client;
        var thread = client.CreateSession("Routes", workspace);
        Assert.True(client.SetModelRoute("main", "local/chat", out var error), error);
        Assert.True(client.SetModelRoute("compaction", "local/summary", out error), error);
        Assert.True(client.SetModelRoute("approval", "local/judge", out error), error);
        Assert.False(client.SetModelRoute("main", "local/missing", out _));
        Assert.True(client.TryGetModelCatalog(out var catalog, out error), error);
        Assert.Equal(Path.GetFullPath(path), catalog.CatalogPath);
        Assert.Equal(new ModelRoutes("local/chat", "local/summary", "local/judge"), catalog.Routes);
        Assert.Equal(catalog.Routes, ProviderCatalog.Load(path).ModelRoutes);
        Assert.Null(catalog.Routes!.Vision);
        Assert.False(client.SetModelRoute("vision", "local/chat", out _));
        Assert.True(client.SetModelRoute("vision", "local/eyes", out error), error);
        Assert.Equal("local/eyes", ProviderCatalog.Load(path).ModelRoutes.Vision);
        Assert.True(host.Client.TryGetModelCatalog(out var updated, out error), error);
        Assert.Equal("local/eyes", updated.Routes!.Vision);
        Assert.Equal("local/chat", Assert.Single(catalog.Descriptors, d => d.IsDefault).Id);
        Assert.True(client.TryStartTurn(thread, "hold", out error), error);
        var first = await engine.NextRequestAsync();
        Assert.Equal("chat", first.Model?.Model);
        Assert.Equal("local/eyes", first.Vision?.Target);
        using var summarizer = first.CreateCompactionClient!();
        using var judge = first.CreateApprovalClient!();
        Assert.Equal("summary", summarizer.GetService<ChatClientMetadata>()?.DefaultModelId);
        Assert.Equal("judge", judge.GetService<ChatClientMetadata>()?.DefaultModelId);

        Assert.True(client.SetSessionModel(thread, "local/original", out error), error);
        Assert.True(client.SetModelRoute("compaction", null, out error), error);
        Assert.True(client.SetModelRoute("approval", null, out error), error);
        Assert.True(client.SetModelRoute("vision", null, out error), error);
        Assert.True(client.QueueTurn(thread, "next", out error), error);
        engine.Release();
        var next = await engine.NextRequestAsync();
        Assert.Equal("original", next.Model?.Model);
        Assert.Null(next.CreateCompactionClient);
        Assert.Null(next.CreateApprovalClient);
        Assert.Null(next.Vision);
        Assert.True(client.SetModelRoute("main", null, out error), error);
        Assert.True(host.Client.TryGetModelCatalog(out catalog, out error), error);
        Assert.Equal(new ModelRoutes(), catalog.Routes);
        Assert.Equal("local/original", Assert.Single(catalog.Descriptors, d => d.IsDefault).Id);
    }

    [Fact]
    public async Task SessionModelFansOutPersistsAndBindsAtTurnStart()
    {
        var (data, workspace, port) = NewEndpoint("ws-thread-model");
        var catalogPath = Path.Combine(data, ProviderCatalog.DefaultFileName);
        const string catalog = """
            {"model":"test/alpha","providers":{"test":{
                "baseUrl":"https://example.invalid/v1","env":["TEST_PROVIDER_KEY"],
                "models":{"alpha":{},"beta":{}}
            }}}
            """;
        await File.WriteAllTextAsync(catalogPath, catalog);
        ProviderResolution Providers() => ProviderResolution.Isolated(
            new Dictionary<string, string?>
            {
                ["TEST_PROVIDER_KEY"] = "test-only",
                ["JANUS_MODEL"] = "default-override",
                ["JANUS_BASE_URL"] = "https://default.example.invalid/v1"
            },
            ProviderCatalog.Load(catalogPath));

        string threadId;
        var engine = new HeldTurnEngine();
        await using (var hostSide = await LocalAhp.ListenAsync(data, engine, port, providers: Providers))
        {
            var client = hostSide.Client;
            threadId = client.CreateSession("Demo", workspace);
            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            Assert.True(attached.Client.TryListModels(out var modelIds, out var listError), listError);
            Assert.Equal(new[] { "test/alpha", "test/beta" }, modelIds);
            Assert.Null((await WaitFor(() => attached.Client.FindSession(threadId))).ModelOrNull);

            Assert.True(client.TryStartTurn(threadId, "hold", out var startError), startError);
            var first = await engine.NextRequestAsync();
            Assert.Equal("default-override", first.Model?.Model);
            Assert.Equal("https://default.example.invalid/v1", first.Model?.BaseUrl);

            Assert.True(attached.Client.SetSessionModel(threadId, "test/beta", out var setError), setError);
            Assert.Equal("test/beta", client.FindSession(threadId)!.ModelOrNull);
            await WaitFor(() => attached.Client.FindSession(threadId)?.ModelOrNull == "test/beta");
            Assert.True(client.QueueTurn(threadId, "next", out var queueError), queueError);
            Assert.Equal(first.TurnId, client.FindActiveTurn(threadId)?.Id);
            Assert.Equal("default-override", first.Model?.Model);
            engine.Release();

            var next = await engine.NextRequestAsync();
            Assert.Equal("next", next.UserText);
            Assert.Equal("beta", next.Model?.Model);
            Assert.Equal("https://example.invalid/v1", next.Model?.BaseUrl);
            await WaitFor(() => client.FindActiveTurn(threadId) is null);
            Assert.Equal(catalog, await File.ReadAllTextAsync(catalogPath));
        }

        await using (var restarted = await LocalAhp.ListenAsync(
            data, new ScriptedTurnEngine(), FreePort(), providers: Providers))
        {
            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), restarted.Port);
            Assert.Equal("test/beta", (await WaitFor(() => attached.Client.FindSession(threadId))).ModelOrNull);

            Assert.True(attached.Client.SetSessionModel(threadId, null, out var clearError), clearError);
            await WaitFor(() => attached.Client.FindSession(threadId) is { ModelOrNull: null });
        }

        await using var reopened = new JanusHost(data, new ScriptedTurnEngine(), Providers);
        Assert.Null(reopened.FindSession(threadId)!.ModelOrNull);
    }

    [Fact]
    public async Task RemovedModelFailsDirectAndQueuedStartsWithoutFallback()
    {
        var (data, workspace, _) = NewEndpoint("removed-model");
        var catalog = ProviderCatalog.Parse("""
            {"model":"test/alpha","providers":{"test":{"apiKey":"test-only","models":{"alpha":{},"beta":{}}}}}
            """);
        var engine = new HeldTurnEngine();
        await using var host = new JanusHost(data, engine, () => ProviderResolution.Isolated(
            new Dictionary<string, string?>(), catalog));
        var threadId = host.CreateSession("Demo", workspace);
        Assert.True(host.SetSessionModel(threadId, "test/beta", out var pickError), pickError);
        Assert.True(host.TryStartTurn(threadId, "hold", out var startError), startError);
        Assert.Equal("beta", (await engine.NextRequestAsync()).Model?.Model);
        Assert.True(host.QueueTurn(threadId, "queued", out _));

        catalog = ProviderCatalog.Parse("""
            {"model":"test/alpha","providers":{"test":{"apiKey":"test-only","models":{"alpha":{}}}}}
            """);
        engine.Release();
        await WaitFor(() => host.FindSession(threadId)?.Turns.Length == 2 && host.FindActiveTurn(threadId) is null);

        var thread = host.FindSession(threadId)!;
        Assert.True(thread.Turns[0].Status.IsCompleted);
        Assert.True(thread.Turns[1].Status.IsFailed);
        Assert.Contains("test/beta", thread.Turns[1].Error!.Value);
        Assert.False(host.TryStartTurn(threadId, "direct", out var modelError));
        Assert.Contains("unavailable", modelError);
        Assert.Contains("test/beta", modelError);
        Assert.Equal("test/beta", host.FindSession(threadId)!.ModelOrNull);
        Assert.False(engine.HasRequest);

        Assert.True(host.SetSessionModel(threadId, "test/alpha", out var replacementError), replacementError);
        Assert.True(host.TryStartTurn(threadId, "retry", out var retryError), retryError);
        Assert.Equal("alpha", (await engine.NextRequestAsync()).Model?.Model);
        await WaitFor(() => host.FindActiveTurn(threadId) is null);
    }

    [Fact]
    public async Task SessionMarksFanOutAndSurviveHostRestart()
    {
        var (data, _, port) = NewEndpoint("ws-thread-marks");
        const string threadId = "legacy";
        var rolloutPath = Path.Combine(data, "rollout.jsonl");
        const string legacy = """{"type":"ThreadCreated","threadId":"legacy","title":"Old","workspace":"ws"}""";
        await File.WriteAllTextAsync(rolloutPath, legacy + Environment.NewLine);

        await using (var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port))
        {
            await using var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            var before = await WaitFor(() => clientSide.Client.FindSession(threadId));
            Assert.False(before.Pinned);
            Assert.False(before.Archived);

            Assert.True(clientSide.Client.SetSessionPinned(threadId, true, out var pinError), pinError);
            Assert.True(hostSide.Client.FindSession(threadId)!.Pinned);
            Assert.True(hostSide.Client.SetSessionArchived(threadId, true, out var archiveError), archiveError);
            await WaitFor(() => clientSide.Client.FindSession(threadId) is { Pinned: true, Archived: true });

            Assert.True(clientSide.Client.SetSessionPinned(threadId, true, out var retryError), retryError);
            var rollout = await File.ReadAllLinesAsync(rolloutPath);
            Assert.Equal(legacy, rollout[0]);
            Assert.Equal(3, rollout.Length);
        }

        await using (var restarted = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), FreePort()))
        {
            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), restarted.Port);
            var restored = await WaitFor(() => attached.Client.FindSession(threadId));
            Assert.True(restored.Pinned);
            Assert.True(restored.Archived);

            Assert.True(attached.Client.SetSessionArchived(threadId, false, out var archiveError), archiveError);
            Assert.True(attached.Client.SetSessionPinned(threadId, false, out var pinError), pinError);
            await WaitFor(() => attached.Client.FindSession(threadId) is { Pinned: false, Archived: false });
            Assert.False(restarted.Client.FindSession(threadId)!.Pinned);
            Assert.False(restarted.Client.FindSession(threadId)!.Archived);
        }

        await using var reopened = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), FreePort());
        Assert.False(reopened.Client.FindSession(threadId)!.Pinned);
        Assert.False(reopened.Client.FindSession(threadId)!.Archived);
    }

    [Fact]
    public async Task SessionTimestampsSyncAcrossWebSocketAttachAndSurviveRestart()
    {
        var (data, workspace, port) = NewEndpoint("ws-timestamps");
        string threadId;

        await using (var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port))
        {
            await using var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            threadId = clientSide.Client.CreateSession("Initial", workspace);
            var onHost = await WaitFor(() => hostSide.Client.FindSession(threadId));
            var onAttach = await WaitFor(() => clientSide.Client.FindSession(threadId));
            Assert.NotNull(onHost.CreatedAtUtcOrNull);
            Assert.Equal(onHost.CreatedAtUtcOrNull, onAttach.CreatedAtUtcOrNull);
            Assert.Equal(onHost.UpdatedAtUtcOrNull, onAttach.UpdatedAtUtcOrNull);

            await Task.Delay(25);
            Assert.True(clientSide.Client.SetSessionTitle(threadId, "Updated Title", out var titleErr), titleErr);
            var updatedAttach = await WaitFor(() =>
            {
                var t = clientSide.Client.FindSession(threadId);
                return t is not null && t.Title == "Updated Title" ? t : null;
            });
            var updatedHost = hostSide.Client.FindSession(threadId)!;
            Assert.Equal(updatedHost.UpdatedAtUtcOrNull, updatedAttach.UpdatedAtUtcOrNull);
            Assert.True(updatedHost.UpdatedAtUtcOrNull > updatedHost.CreatedAtUtcOrNull);
        }

        await using (var restarted = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), FreePort()))
        {
            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), restarted.Port);
            var restored = await WaitFor(() => attached.Client.FindSession(threadId));
            var hostRestored = restarted.Client.FindSession(threadId)!;
            Assert.Equal(hostRestored.CreatedAtUtcOrNull, restored.CreatedAtUtcOrNull);
            Assert.Equal(hostRestored.UpdatedAtUtcOrNull, restored.UpdatedAtUtcOrNull);
            Assert.True(restored.UpdatedAtUtcOrNull > restored.CreatedAtUtcOrNull);
        }
    }

    [Fact]
    public async Task ArchivingKeepsTheTurnActiveAndDoesNotMarkItsFork()
    {
        var (data, workspace, port) = NewEndpoint("ws-archive-active");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        var client = hostSide.Client;
        var threadId = client.CreateSession("Demo", workspace);
        Assert.True(client.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(client, threadId, "Write"));
        var active = client.FindActiveTurn(threadId)!;

        Assert.True(client.SetSessionPinned(threadId, true, out var pinError), pinError);
        Assert.True(client.SetSessionArchived(threadId, true, out var archiveError), archiveError);
        Assert.Equal(active.Id, client.FindActiveTurn(threadId)?.Id);
        Assert.True(HasApprovalKind(client, threadId, "Write"));

        var approval = active.Items.Select(Codec.tryApproval).First(item => item is not null)!.Value;
        Assert.True(client.ResolveApproval(threadId, approval.Item1, false));
        await WaitFor(() => client.FindActiveTurn(threadId) is null);
        Assert.True(client.FindSession(threadId)!.Turns[0].Status.IsCompleted);

        var forkId = client.ForkSession(threadId, active.Id, out var forkError);
        Assert.True(forkId is not null, forkError);
        var fork = client.FindSession(forkId)!;
        Assert.False(fork.Pinned);
        Assert.False(fork.Archived);
        Assert.True(client.FindSession(threadId)!.Pinned);
        Assert.True(client.FindSession(threadId)!.Archived);
    }

    [Fact]
    public async Task DroppingTheClientDoesNotAbortAHostTurn()
    {
        var (data, workspace, port) = NewEndpoint("ws-drop-client");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var threadId = hostSide.Client.CreateSession("Demo", workspace);
        Assert.True(hostSide.Client.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(hostSide.Client, threadId, "Write"));

        var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.False(clientSide.OwnsHost);
        await WaitFor(() => HasApprovalKind(clientSide.Client, threadId, "Write"));
        await clientSide.DisposeAsync();

        await Task.Delay(200);
        Assert.NotNull(hostSide.Client.FindActiveTurn(threadId));
        Assert.True(HasApprovalKind(hostSide.Client, threadId, "Write"));
        Assert.False(hostSide.Client.FindSession(threadId)!.Turns[0].Status.IsAborted);
    }

    [Fact]
    public async Task ReconnectSubscribeSnapshotMatchesHost()
    {
        var (data, workspace, port) = NewEndpoint("ws-reconnect");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var threadId = hostSide.Client.CreateSession("Demo", workspace);
        Assert.True(hostSide.Client.TryStartTurn(threadId, "edit readme", out _));
        await WaitFor(() => HasApprovalKind(hostSide.Client, threadId, "Write"));

        await using (var firstClient = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port))
        {
            await WaitFor(() => firstClient.Client.FindSession(threadId) is not null);
        }

        Assert.True(hostSide.Client.Steer(threadId, "also touch CHANGELOG", out _));

        await using var reconnected = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var hostSession = hostSide.Client.FindSession(threadId)!;
        var clientSession = await WaitFor(() =>
        {
            var thread = reconnected.Client.FindSession(threadId);
            return thread is not null && thread.Turns.Length == hostSession.Turns.Length ? thread : null;
        });

        Assert.Equal(SnapshotItems(hostSession), SnapshotItems(clientSession));
        Assert.Equal(hostSession.Turns[0].Id, clientSession.Turns[0].Id);
        Assert.Equal(UserTexts(hostSession.Turns[0]), UserTexts(clientSession.Turns[0]));
    }

    [Fact]
    public async Task CompositionRootOpensOneFakeHost()
    {
        var (data, workspace, port) = NewEndpoint("composition-root");
        await using var session = await HostEngines.ListenAsync(fake: true, data, port);
        Assert.True(session.OwnsHost);
        Assert.NotNull(session.Host);
        Assert.Equal(port, session.Port);
        await using var attached = await HostEngines.ListenOrAttachAsync(fake: true, data, port);
        Assert.False(attached.OwnsHost);
        var threadId = attached.Client.CreateSession("Demo", workspace);
        Assert.NotNull(session.Host.FindSession(threadId));
        Assert.Equal(threadId, session.Client.FindSession(threadId)!.Id);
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
        hostSide.Client.CreateSession("Demo", workspace);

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
        socket.Options.Proxy = null;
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
        var invalid = System.Text.Json.Nodes.JsonNode.Parse(buffer.AsSpan(0, received.Count))!;
        Assert.Equal(-32700, invalid["error"]!["code"]!.GetValue<int>());
        Assert.True(invalid.AsObject().ContainsKey("id"));
        Assert.Null(invalid["id"]);
        received = await socket.ReceiveAsync(buffer, cts.Token);
        var response = System.Text.Encoding.UTF8.GetString(buffer, 0, received.Count);
        Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
        Assert.Contains("\"id\":7", response, StringComparison.Ordinal);
        Assert.Contains("sessionId", response, StringComparison.Ordinal);
        Assert.DoesNotContain(token, response, StringComparison.Ordinal);
        var missing = System.Text.Json.Nodes.JsonNode.Parse(await SendTextAsync(socket, AhpJson.Request(8,"unknown",new {})))!;
        Assert.Equal(8, missing["id"]!.GetValue<int>());
        Assert.Equal(-32601, missing["error"]!["code"]!.GetValue<int>());
        Assert.False(missing.AsObject().ContainsKey("result"));
    }

    [Fact]
    public async Task EncodedOversizeFailsLocallyAndAttachedClientRemainsUsable()
    {
        var (data, workspace, port) = NewEndpoint("ws-size");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        await using var client = await WebSocketAhpClient.ConnectAsync(port, data, CancellationToken.None);
        var thread = client.CreateSession("Size",workspace);
        Assert.False(client.TryStartTurn(thread,new string('中',700_000),out var error));
        Assert.Contains("4 MiB",error);
        Assert.True(client.SetSessionTitle(thread,"After",out error),error);
        Assert.Empty(hostSide.Client.FindSession(thread)!.Turns);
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

        var threadId = hostSide.Client.CreateSession("Demo", workspace);
        var rollout = File.ReadAllText(Path.Combine(data, "rollout.jsonl"));
        Assert.DoesNotContain(token, rollout, StringComparison.Ordinal);

        await using var clientSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        Assert.False(clientSide.OwnsHost);
        var seen = await WaitFor(() => clientSide.Client.FindSession(threadId));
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
    public async Task AttachRetriesWhileTheTokenFileIsLocked()
    {
        var (data, _, port) = NewEndpoint("ws-token-locked");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        Task<LocalAhpSession> attaching;
        using (File.Open(AhpToken.PathFor(data), FileMode.Open, FileAccess.Write, FileShare.None))
        {
            attaching = LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            Assert.False(attaching.IsCompletedSuccessfully);
        }

        await using var client = await attaching.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(client.OwnsHost);
        Assert.True(hostSide.OwnsHost);
    }

    [Fact]
    public async Task PersistentlyLockedTokenFileDoesNotImplyAnUnrelatedPortOccupant()
    {
        var (data, _, port) = NewEndpoint("ws-token-busy");
        await using var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port);
        using var writer = File.Open(AhpToken.PathFor(data), FileMode.Open, FileAccess.Write, FileShare.None);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("AHP token file is busy.", ex.Message);
        Assert.IsAssignableFrom<IOException>(ex.InnerException);
        Assert.True(hostSide.OwnsHost);
    }

    [Fact]
    public async Task MissingOrWrongTokenCannotSubscribeOrCreate()
    {
        var (data, workspace, port) = NewEndpoint("ws-token-reject");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var token = AhpToken.Read(data);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.Proxy = null;
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/"), CancellationToken.None);

        var missing = await SendTextAsync(
            socket,
            AhpJson.Request(1, AhpMethods.Initialize, new { protocolVersion = AhpJson.ProtocolVersion }));
        Assert.Contains("\"ok\":false", missing, StringComparison.Ordinal);
        Assert.Contains("AHP token rejected.", missing, StringComparison.Ordinal);
        Assert.DoesNotContain(token, missing, StringComparison.Ordinal);
        Assert.DoesNotContain("sessionId", missing, StringComparison.Ordinal);
        Assert.DoesNotContain("hostBuild", missing, StringComparison.Ordinal);

        var wrong = await SendTextAsync(socket, AhpJson.Request(2, AhpMethods.Initialize, new { token = "nope" }));
        Assert.Contains("AHP token rejected.", wrong, StringComparison.Ordinal);
        Assert.DoesNotContain("hostBuild", wrong, StringComparison.Ordinal);
        Assert.DoesNotContain(token, wrong, StringComparison.Ordinal);

        var created = await SendTextAsync(
            socket,
            AhpJson.Request(3, AhpMethods.SessionCreate, new { title = "Nope", workspace, mode = "coding" }));
        Assert.Contains("initialize first.", created, StringComparison.Ordinal);
        Assert.Empty(hostSide.Client.Snapshot.Sessions);

        var blocked = await SendTextAsync(socket, AhpJson.Request(4, AhpMethods.Subscribe, new { }));
        Assert.Contains("initialize first.", blocked, StringComparison.Ordinal);
        Assert.DoesNotContain("snapshot", blocked, StringComparison.Ordinal);

        var accepted = await SendTextAsync(
            socket,
            AhpJson.Request(5, AhpMethods.Initialize, new { protocolVersion = AhpJson.ProtocolVersion, token }));
        Assert.Contains("sessionId", accepted, StringComparison.Ordinal);
        Assert.Contains("\"hostBuild\":", accepted, StringComparison.Ordinal);
        Assert.DoesNotContain(token, accepted, StringComparison.Ordinal);
        Assert.Equal(System.Net.WebSockets.WebSocketState.Open, socket.State);
    }

    [Fact]
    public async Task RawClientWithTheFileTokenCanSubscribe()
    {
        var (data, workspace, port) = NewEndpoint("ws-token-raw");
        await using var hostSide = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
        var threadId = hostSide.Client.CreateSession("Demo", workspace);
        var token = AhpToken.Read(data);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.Proxy = null;
        await socket.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/"), CancellationToken.None);

        var initialized = await SendTextAsync(
            socket,
            AhpJson.Request(1, AhpMethods.Initialize, new { protocolVersion = AhpJson.ProtocolVersion, token }));
        var resource = JsonNode.Parse(initialized)!["result"]!["sessionId"]!.GetValue<string>();
        Assert.Equal(hostSide.Client.Snapshot.Id, resource);
        Assert.NotEqual(threadId, resource);
        Assert.DoesNotContain(token, initialized, StringComparison.Ordinal);

        var subscribed = await SendTextAsync(socket, AhpJson.Request(2, "session/subscribe", new { }));
        var snapshot = JsonNode.Parse(subscribed)!["result"]!["snapshot"]!;
        Assert.Equal(resource, snapshot["id"]!.GetValue<string>());
        Assert.Equal(threadId, snapshot["threads"]![0]!["id"]!.GetValue<string>());
        Assert.DoesNotContain(token, subscribed, StringComparison.Ordinal);

        var dropped = await SendTextAsync(socket, AhpJson.Request(3, AhpMethods.Initialize, new { token = "nope" }));
        Assert.Contains("AHP token rejected.", dropped, StringComparison.Ordinal);
        var created = await SendTextAsync(
            socket,
            AhpJson.Request(4, AhpMethods.SessionCreate, new { title = "Nope", workspace, mode = "coding" }));
        Assert.Contains("initialize first.", created, StringComparison.Ordinal);

        hostSide.Client.CreateSession("After deauth", workspace);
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

        Assert.Equal(2, hostSide.Client.Snapshot.Sessions.Length);
    }


    private static async Task<string> SendTextAsync(System.Net.WebSockets.ClientWebSocket socket, string payload)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        // Post the read immediately, without queueing the send continuation behind other tests.
        await socket.SendAsync(bytes, System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None)
            .ConfigureAwait(false);
        var buffer = new byte[65536];
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = await socket.ReceiveAsync(buffer, cts.Token).ConfigureAwait(false);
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

    private static string SnapshotItems(Janus.Ahp.Session thread) =>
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

    [Fact]
    public async Task PilotModelListsPicksStartsAndFailsAfterKeyRemoval()
    {
        var (data, workspace, port) = NewEndpoint("ws-pilot");
        const string pilotKey = "pilot-secret-key-must-not-leak";
        var savedKeys = new Dictionary<string, string?> { ["deepseek"] = pilotKey };
        ProviderResolution Providers() => new(
            _ => null,
            ProviderCatalog.Empty,
            null,
            id => savedKeys.TryGetValue(id, out var value) ? value : null);

        var engine = new HeldTurnEngine();
        string threadId;
        await using (var hostSide = await LocalAhp.ListenAsync(data, engine, port, providers: Providers))
        {
            var client = hostSide.Client;
            threadId = client.CreateSession("Demo", workspace);
            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);

            Assert.True(attached.Client.TryListModels(out var modelIds, out var listError), listError);
            Assert.Equal(new[] { "deepseek/deepseek-flash" }, modelIds);

            Assert.True(attached.Client.SetSessionModel(threadId, "deepseek/deepseek-flash", out var setError), setError);
            Assert.Equal("deepseek/deepseek-flash", client.FindSession(threadId)!.ModelOrNull);
            Assert.True(client.TryStartTurn(threadId, "hold", out var startError), startError);
            var first = await engine.NextRequestAsync();
            Assert.Equal("deepseek-flash", first.Model?.Model);
            Assert.Equal("https://api.deepseek.com", first.Model?.BaseUrl);
            Assert.Equal("deepseek", first.Model!.ProviderId);
            engine.Release();
            await WaitFor(() => client.FindActiveTurn(threadId) is null);

            savedKeys.Remove("deepseek");
            Assert.True(attached.Client.TryListModels(out var afterRemoval, out var relistError), relistError);
            Assert.Empty(afterRemoval);
            Assert.False(client.TryStartTurn(threadId, "direct", out var modelError));
            Assert.Contains("deepseek/deepseek-flash", modelError);
            Assert.DoesNotContain(pilotKey, modelError);
            Assert.False(engine.HasRequest);
        }

        var rollout = await File.ReadAllTextAsync(Path.Combine(data, "rollout.jsonl"));
        Assert.Contains("deepseek/deepseek-flash", rollout);
        Assert.DoesNotContain(pilotKey, rollout);
        Assert.DoesNotContain("api.deepseek.com", rollout.Replace("deepseek/deepseek-flash", ""));
    }

    [Fact]
    public async Task ExplicitPilotMissingKeyFailsHostDefaultInsteadOfScriptedOrUnrelatedFallback()
    {
        var (data, workspace, port) = NewEndpoint("ws-pilot-explicit-missing");
        const string unrelatedKey = "unrelated-generic-key-must-not-leak";
        var savedKeys = new Dictionary<string, string?>();
        ProviderResolution Providers() => new(
            name => name switch
            {
                "JANUS_PROVIDER" => "deepseek",
                "JANUS_API_KEY" => unrelatedKey,
                _ => null
            },
            ProviderCatalog.Empty,
            null,
            id => savedKeys.TryGetValue(id, out var value) ? value : null);

        var engine = new HeldTurnEngine();
        await using var hostSide = await LocalAhp.ListenAsync(data, engine, port, providers: Providers);
        var client = hostSide.Client;
        var threadId = client.CreateSession("Demo", workspace);

        Assert.True(client.TryListModels(out var listed, out var listError), listError);
        Assert.Empty(listed);
        Assert.False(client.TryStartTurn(threadId, "direct", out var startError));
        Assert.Contains("deepseek", startError);
        Assert.Contains("DEEPSEEK_API_KEY", startError);
        Assert.DoesNotContain(unrelatedKey, startError);
        Assert.False(engine.HasRequest);

        savedKeys["deepseek"] = "pilot-key-now-present";
        Assert.True(client.TryListModels(out var afterSave, out var relistError), relistError);
        Assert.Equal(new[] { "deepseek/deepseek-flash" }, afterSave);
        Assert.True(client.TryStartTurn(threadId, "hold", out var retryError), retryError);
        var first = await engine.NextRequestAsync();
        Assert.Equal("deepseek-flash", first.Model?.Model);
        engine.Release();
        await WaitFor(() => client.FindActiveTurn(threadId) is null);
    }

    [Fact]
    public async Task ComposerModeSwitchIsAtomicAcrossAttachAndReplay()
    {
        var (data, workspace, port) = NewEndpoint("ws-composer-mode");
        string id;
        string? next;
        await using (var server = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port))
        {
            id = server.Client.CreateSession("First", "", "cowork");
            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            var client = attached.Client;
            Assert.Null(client.SwitchSessionMode(id, "ask", "", "New", out var error));
            Assert.Equal(WorkspacePath.MissingFolder, error);
            Assert.Equal("cowork", server.Client.FindSession(id)!.Mode);
            Assert.Equal(id, client.SwitchSessionMode(id, "ask", workspace, "New", out _));
            await WaitFor(() => client.FindSession(id)?.WorkModeOrNull == "ask");
            Assert.True(server.Client.TryStartTurn(id, "question", out var failure), failure);
            await WaitFor(() => server.Client.FindActiveTurn(id) is null);
            next = client.SwitchSessionMode(id, "cowork", workspace, "New", out var switchError);
            Assert.True(next is not null && next != id, switchError);
            await WaitFor(() => client.FindSession(next!)?.Mode == "cowork");
        }
        await using var reopened = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("ask", reopened.FindSession(id)!.WorkModeOrNull);
        Assert.Single(reopened.FindSession(id)!.Turns);
        Assert.Equal("cowork", reopened.FindSession(next!)!.Mode);
        Assert.Empty(reopened.FindSession(next!)!.Turns);
    }

    [Fact]
    public async Task SessionWorkModeFansOutPersistsAndRoutesThroughTurnDirector()
    {
        var (data, workspace, port) = NewEndpoint("ws-work-mode");
        string codingId;
        string coworkId;
        await using (var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port))
        {
            var client = hostSide.Client;
            codingId = client.CreateSession("Coding", workspace, "coding");
            coworkId = client.CreateSession("CoWork", workspace, "cowork");

            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            Assert.Null((await WaitFor(() => attached.Client.FindSession(codingId))).WorkModeOrNull);

            Assert.False(attached.Client.SetSessionWorkMode(coworkId, "ask", out var coworkError));
            Assert.Contains("coding", coworkError, StringComparison.OrdinalIgnoreCase);

            Assert.False(attached.Client.SetSessionWorkMode(codingId, "bogus", out var invalidError));
            Assert.Contains("Unsupported", invalidError, StringComparison.OrdinalIgnoreCase);

            Assert.True(attached.Client.SetSessionWorkMode(codingId, "ask", out var askError), askError);
            await WaitFor(() => client.FindSession(codingId)?.WorkModeOrNull == "ask");
            Assert.True(client.TryStartTurn(codingId, "question", out var startAskError), startAskError);
            await WaitFor(() => client.FindActiveTurn(codingId) is null);
            var askTurn = client.FindSession(codingId)!.Turns[^1];
            Assert.True(askTurn.Status.IsCompleted);
            Assert.False(File.Exists(Path.Combine(workspace, "README.md")));

            Assert.True(attached.Client.SetSessionWorkMode(codingId, "plan", out var planError), planError);
            await WaitFor(() => client.FindSession(codingId)?.WorkModeOrNull == "plan");
            Assert.True(client.TryStartTurn(codingId, "plan it", out var startPlanError), startPlanError);
            await WaitFor(() => client.FindActiveTurn(codingId) is null);
            var planTurn = client.FindSession(codingId)!.Turns[^1];
            Assert.True(planTurn.Status.IsCompleted);
            Assert.Contains(planTurn.Items, item => item.IsPlan);
            Assert.False(File.Exists(Path.Combine(workspace, "README.md")));
        }

        await using var reopened = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("plan", reopened.FindSession(codingId)!.WorkModeOrNull);
        Assert.True(reopened.SetSessionWorkMode(codingId, "code", out var codeError), codeError);
        Assert.Equal("code", reopened.FindSession(codingId)!.WorkModeOrNull);
        Assert.True(reopened.TryStartTurn(codingId, "edit now", out var editError), editError);
        var writeApproval = await WaitFor(() =>
            reopened.FindActiveTurn(codingId)?.Items.FirstOrDefault(item => item.IsApproval));
        Assert.NotNull(writeApproval);
    }

    [Fact]
    public async Task SessionApprovalPolicyFansOutPersistsAndRoutesThroughTurnDirector()
    {
        var (data, workspace, port) = NewEndpoint("ws-approval-policy");
        string codingId;
        string coworkId;
        string externalId;
        await using (var hostSide = await LocalAhp.ListenAsync(data, new ScriptedTurnEngine(), port))
        {
            var client = hostSide.Client;
            codingId = client.CreateSession("Coding", workspace, "coding");
            coworkId = client.CreateSession("CoWork", workspace, "cowork");
            externalId = client.CreateSession("External", workspace, "external");

            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            Assert.Null((await WaitFor(() => attached.Client.FindSession(codingId))).ApprovalPolicyOrNull);

            Assert.False(attached.Client.SetSessionApprovalPolicy(externalId, "auto", out var extError));
            Assert.Contains("external", extError, StringComparison.OrdinalIgnoreCase);

            Assert.False(attached.Client.SetSessionApprovalPolicy(codingId, "smart", out var invalidError));
            Assert.Contains("Unsupported", invalidError, StringComparison.OrdinalIgnoreCase);

            Assert.True(attached.Client.SetSessionApprovalPolicy(coworkId, "auto", out var coworkError), coworkError);
            await WaitFor(() => client.FindSession(coworkId)?.ApprovalPolicyOrNull == "auto");

            Assert.True(attached.Client.SetSessionApprovalPolicy(codingId, "auto", out var autoError), autoError);
            await WaitFor(() => client.FindSession(codingId)?.ApprovalPolicyOrNull == "auto");
            Assert.True(client.TryStartTurn(codingId, "auto edit", out var startAutoError), startAutoError);
            await WaitFor(() => client.FindActiveTurn(codingId) is null);
            var autoTurn = client.FindSession(codingId)!.Turns[^1];
            Assert.True(autoTurn.Status.IsCompleted);
            Assert.Contains(autoTurn.Items, item => item is Item.Approval a && a.status.IsAutoApproved);
            Assert.True(File.Exists(Path.Combine(workspace, "README.md")));

            Assert.True(attached.Client.SetSessionApprovalPolicy(codingId, "bypass", out var bypassError), bypassError);
            await WaitFor(() => client.FindSession(codingId)?.ApprovalPolicyOrNull == "bypass");
            Assert.True(client.TryStartTurn(codingId, "bypass edit", out var startBypassError), startBypassError);
            await WaitFor(() => client.FindActiveTurn(codingId) is null);
            Assert.True(client.FindSession(codingId)!.Turns[^1].Status.IsCompleted);
        }

        await using var reopened = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("bypass", reopened.FindSession(codingId)!.ApprovalPolicyOrNull);
        Assert.True(reopened.SetSessionApprovalPolicy(codingId, "default", out var defaultError), defaultError);
        Assert.Equal("default", reopened.FindSession(codingId)!.ApprovalPolicyOrNull);
        Assert.True(reopened.TryStartTurn(codingId, "prompt again", out var promptError), promptError);
        var pending = await WaitFor(() =>
            reopened.FindActiveTurn(codingId)?.Items.FirstOrDefault(item => item is Item.Approval a && a.status.IsPending));
        Assert.NotNull(pending);
    }

    [Fact]
    public async Task SessionModelOptionsAndDescriptorsFanOutPersistAndBindAtTurnStart()
    {
        var (data, workspace, port) = NewEndpoint("ws-model-options");
        var catalogPath = Path.Combine(data, ProviderCatalog.DefaultFileName);
        const string catalog = """
            {
              "model": "xai/grok-4.7",
              "providers": {
                "xai": {
                  "baseUrl": "https://example.invalid/v1",
                  "env": ["TEST_XAI_KEY"],
                  "models": {
                    "grok-4.7": {}
                  }
                }
              }
            }
            """;
        await File.WriteAllTextAsync(catalogPath, catalog);
        ProviderResolution Providers() => ProviderResolution.Isolated(
            new Dictionary<string, string?> { ["TEST_XAI_KEY"] = "xai-test-key" },
            ProviderCatalog.Load(catalogPath));

        string codingId;
        string externalId;
        var engine = new HeldTurnEngine();
        await using (var hostSide = await LocalAhp.ListenAsync(data, engine, port, providers: Providers))
        {
            var client = hostSide.Client;
            codingId = client.CreateSession("Coding", workspace, "coding");
            externalId = client.CreateSession("External", workspace, "external");

            await using var attached = await LocalAhp.ListenOrAttachAsync(data, new ScriptedTurnEngine(), port);
            Assert.True(attached.Client.TryListModelDescriptors(out var descriptors, out var descError), descError);
            var grokDesc = Assert.Single(descriptors);
            Assert.Equal("xai/grok-4.7", grokDesc.Id);
            Assert.True(grokDesc.IsDefault);
            Assert.Equal([200_000, 500_000], grokDesc.Capabilities.ContextWindows.Select(w => w.Tokens).ToArray());

            Assert.False(attached.Client.SetSessionModelOptions(externalId, "high", 200_000, true, out var extError));
            Assert.Contains("external", extError, StringComparison.OrdinalIgnoreCase);

            Assert.False(attached.Client.SetSessionModelOptions(codingId, "ultra", 200_000, true, out var badThink));
            Assert.Contains("Unsupported", badThink, StringComparison.OrdinalIgnoreCase);

            Assert.False(attached.Client.SetSessionModelOptions(codingId, "high", 0, true, out var badCtx));
            Assert.Contains("positive", badCtx, StringComparison.OrdinalIgnoreCase);

            Assert.True(attached.Client.SetSessionModelOptions(codingId, "xhigh", 500_000, true, out var setError), setError);
            await WaitFor(() => client.FindSession(codingId)?.ThinkingLevelOrNull == "xhigh");

            Assert.True(client.TryStartTurn(codingId, "run options", out var startError), startError);
            var req = await engine.NextRequestAsync();
            Assert.Equal("xhigh", req.ModelOptions?.ThinkingLevel);
            Assert.Equal(500_000, req.ModelOptions?.ContextWindowTokens);
            Assert.True(req.ModelOptions?.FastMode);
            Assert.Equal(500_000, req.ModelCapabilities?.ContextWindows[1].Tokens);
            engine.Release();
            await WaitFor(() => client.FindActiveTurn(codingId) is null);
        }

        await using var reopened = new JanusHost(data, new ScriptedTurnEngine(), Providers);
        var restored = reopened.FindSession(codingId)!;
        Assert.Equal("xhigh", restored.ThinkingLevelOrNull);
        Assert.Equal(500_000, restored.ContextWindowTokensOrNull);
        Assert.True(restored.FastModeOrNull);
    }

    private sealed class HeldTurnEngine : ITurnEngine
    {
        public bool SupportsImageInput(ModelSettings model, string wireModel) => true;
        private readonly Channel<TurnRequest> _requests = Channel.CreateUnbounded<TurnRequest>();
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool HasRequest => _requests.Reader.TryPeek(out _);

        public async Task<TurnRequest> NextRequestAsync() =>
            await _requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8));

        public void Release() => _release.TrySetResult();

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(
            TurnRequest request,
            ApprovalGate approvals,
            SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _requests.Writer.TryWrite(request);
            if (request.UserText == "hold")
            {
                await _release.Task.WaitAsync(cancellationToken);
            }

            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
        }
    }
}
