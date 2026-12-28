using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Host;
using Janus.Protocols.Acp;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp.Tests;

public class AcpAgentPipeTests
{
    [Fact]
    public async Task HookCompletionUpdatesItsOriginalToolCall()
    {
        await using var fixture = await AcpPipeFixture.StartAsync(engine: new HookEventEngine());
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var prompt = fixture.RequestAsync("session/prompt", new { sessionId, prompt = new[] { new { type = "text", text = "check" } } });
        var first = await fixture.WaitForAsync(message => Update(message)?["status"]?.GetValue<string>() == "in_progress");
        var final = await fixture.WaitForAsync(message => Update(message)?["status"]?.GetValue<string>() == "completed");
        Assert.Equal("tool_call", Update(first)!["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("tool_call_update", Update(final)!["sessionUpdate"]!.GetValue<string>());
        Assert.Equal(HookRunEvent.ItemPrefix + "fixture", Update(final)!["toolCallId"]!.GetValue<string>());
        Assert.Equal("end_turn", (await prompt)["stopReason"]!.GetValue<string>());

        static JsonNode? Update(JsonObject message)
        {
            var update = message["params"]?["update"];
            return update?["toolCallId"]?.GetValue<string>() == HookRunEvent.ItemPrefix + "fixture" ? update : null;
        }
    }

    private sealed class HookEventEngine : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var hook = new HookRunEvent(request.SessionId, request.TurnId, HookRunEvent.ItemPrefix + "fixture", "definition", "check",
                HookStage.BeforeTurnStart, null, HookOutcome.Running);
            yield return hook;
            yield return hook with { Outcome = HookOutcome.Completed, ExitCode = 0 };
            yield return new TurnCompletedEvent(request.SessionId, request.TurnId);
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task InitializeDeclaresProtocolV1TextOnlyAndLoadSession()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var result = await fixture.RequestAsync("initialize", new
        {
            protocolVersion = 1,
            clientInfo = new { name = "janus-test", version = "0" }
        });

        Assert.Equal(1, result["protocolVersion"]!.GetValue<int>());
        var agent = result["agentInfo"]!.AsObject();
        Assert.Equal("janus", agent["name"]!.GetValue<string>());
        Assert.Equal("Janus", agent["title"]!.GetValue<string>());
        Assert.Equal(JanusProduct.Version, agent["version"]!.GetValue<string>());
        Assert.DoesNotContain('+', JanusProduct.Version);
        var capabilities = result["agentCapabilities"]!.AsObject();
        Assert.True(capabilities["loadSession"]!.GetValue<bool>());

        var prompt = capabilities["promptCapabilities"]?.AsObject();
        Assert.False(prompt!.ContainsKey("image")); // The scripted engine cannot see images.
        Assert.False(prompt.ContainsKey("audio"));
        Assert.True(prompt!["embeddedContext"]!.GetValue<bool>());

        Assert.False(capabilities.ContainsKey("fs"));
        Assert.False(capabilities.ContainsKey("terminal"));
        Assert.False(capabilities.ContainsKey("mcp"));
        Assert.False(capabilities.ContainsKey("mcpCapabilities"));
        Assert.False(capabilities.ContainsKey("auth"));
        Assert.False(capabilities.ContainsKey("queue"));
        Assert.False(HasDeclaredAuth(result));
        Assert.NotNull(capabilities["sessionCapabilities"]!["resume"]);
        Assert.NotNull(capabilities["sessionCapabilities"]!["fork"]);
        Assert.NotNull(capabilities["sessionCapabilities"]!["list"]);
        Assert.NotNull(capabilities["sessionCapabilities"]!["rollback"]);
        Assert.NotNull(capabilities["sessionCapabilities"]!["setTitle"]);

        var modeIds = capabilities["sessionModes"]!.AsArray()
            .Select(mode => mode!["id"]!.GetValue<string>())
            .ToList();
        Assert.Contains("coding", modeIds);
        Assert.Contains("cowork", modeIds);
        Assert.Contains("external", modeIds);
        Assert.Equal(3, modeIds.Count);
    }

    [Fact]
    public async Task WaitForAsyncSkipsNullInboundWithoutNre()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        fixture.InjectNullInbound();
        var again = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, again["protocolVersion"]!.GetValue<int>());
    }

    [Fact]
    public async Task SessionNewDefaultsToCodingAndAcceptsMode()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });

        var defaulted = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal("coding", defaulted["modes"]!["currentModeId"]!.GetValue<string>());

        var cowork = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mode = "cowork",
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal("cowork", cowork["modes"]!["currentModeId"]!.GetValue<string>());

        var setMode = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.RequestAsync("session/set_mode", new
            {
                sessionId = defaulted["sessionId"]!.GetValue<string>(),
                modeId = "cowork"
            }));
        Assert.Contains("not found", setMode.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SessionNewUsesOptionalTitleAndFallsBackToFolder()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-title-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            var named = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                title = "janus-0.51",
                mcpServers = Array.Empty<object>()
            });
            sessionId = named["sessionId"]!.GetValue<string>();
            Assert.Equal("janus-0.51", fixture.Host.FindSession(sessionId)!.Title);
            using var observer = fixture.Host.Subscribe();
            Assert.Equal("janus-0.51", observer.FindSession(sessionId)!.Title);

            var defaulted = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                mcpServers = Array.Empty<object>()
            });
            var folder = Path.GetFileName(fixture.Workspace.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Assert.Equal(folder, fixture.Host.FindSession(defaulted["sessionId"]!.GetValue<string>())!.Title);
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Equal("janus-0.51", resumed.FindSession(sessionId)!.Title);
    }

    [Fact]
    public async Task SessionLoadReturnsSessionTitle()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-load-title-" + Guid.NewGuid().ToString("N"));
        string namedId;
        string folderId;
        string folder;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            var named = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                title = "janus-0.53",
                mcpServers = Array.Empty<object>()
            });
            namedId = named["sessionId"]!.GetValue<string>();
            var loaded = await fixture.RequestAsync("session/load", new
            {
                sessionId = namedId,
                cwd = fixture.Workspace,
                mcpServers = Array.Empty<object>()
            });
            Assert.Equal("janus-0.53", loaded["title"]!.GetValue<string>());

            var defaulted = await fixture.RequestAsync("session/new", new
            {
                cwd = fixture.Workspace,
                mcpServers = Array.Empty<object>()
            });
            folderId = defaulted["sessionId"]!.GetValue<string>();
            folder = Path.GetFileName(fixture.Workspace.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var loadedFolder = await fixture.RequestAsync("session/load", new
            {
                sessionId = folderId,
                cwd = fixture.Workspace,
                mcpServers = Array.Empty<object>()
            });
            Assert.Equal(folder, loadedFolder["title"]!.GetValue<string>());
        }

        await using var resumed = await AcpPipeFixture.StartAsync(data);
        await resumed.RequestAsync("initialize", new { protocolVersion = 1 });
        var again = await resumed.RequestAsync("session/load", new
        {
            sessionId = namedId,
            cwd = resumed.Workspace,
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal("janus-0.53", again["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task SessionResumeReconnectsWithoutReplayingHistory()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-resume-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["resume"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            Assert.Single(first.Host.FindSession(sessionId)!.Turns);

            first.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update");
            var resumed = await first.RequestAsync("session/resume", new
            {
                sessionId,
                cwd = first.Workspace,
                mcpServers = Array.Empty<object>()
            });
            Assert.Empty(resumed);
            var replayed = first.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update");
            Assert.Empty(replayed);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/resume", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/resume", new
                {
                    sessionId = "missing",
                    cwd = first.Workspace,
                    mcpServers = Array.Empty<object>()
                }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);

            var loaded = await first.RequestAsync("session/load", new
            {
                sessionId,
                cwd = first.Workspace,
                mcpServers = Array.Empty<object>()
            });
            Assert.Equal(first.Host.FindSession(sessionId)!.Title, loaded["title"]!.GetValue<string>());
            var loadReplay = first.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update")
                .Select(message => message["params"]!["update"]!["sessionUpdate"]!.GetValue<string>())
                .ToList();
            Assert.Contains("user_message_chunk", loadReplay);

            var next = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "remember janus-0.54" }]);
            Assert.Equal("end_turn", next.Result["stopReason"]!.GetValue<string>());
            Assert.Equal(2, first.Host.FindSession(sessionId)!.Turns.Length);
            using var observer = first.Host.Subscribe();
            Assert.Equal(2, observer.FindSession(sessionId)!.Turns.Length);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        await restarted.RequestAsync("session/resume", new
        {
            sessionId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var afterRestart = restarted.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update");
        Assert.Empty(afterRestart);
        var continued = await restarted.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "still there" }]);
        Assert.Equal("end_turn", continued.Result["stopReason"]!.GetValue<string>());
        Assert.Equal(3, restarted.Host.FindSession(sessionId)!.Turns.Length);
    }

    [Fact]
    public async Task SessionForkCopiesIdleSessionAtLastCompletedTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-fork-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        string forkedId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["fork"]);

            var empty = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            var emptyId = empty["sessionId"]!.GetValue<string>();
            var emptyFork = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/fork", new { sessionId = emptyId }));
            Assert.Contains("completed", emptyFork.Message, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(first.Host.FindSession(emptyId));

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            Assert.Single(first.Host.FindSession(sessionId)!.Turns);

            var forked = await first.RequestAsync("session/fork", new { sessionId });
            forkedId = forked["sessionId"]!.GetValue<string>();
            Assert.False(string.IsNullOrWhiteSpace(forkedId));
            Assert.NotEqual(sessionId, forkedId);

            var source = first.Host.FindSession(sessionId)!;
            var copy = first.Host.FindSession(forkedId)!;
            Assert.Equal(sessionId, copy.ForkedFromOrNull);
            Assert.Equal(source.Turns.Length, copy.Turns.Length);
            Assert.Equal(
                source.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text,
                copy.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
            Assert.True(source.Turns[0].Status.IsCompleted);
            using var observer = first.Host.Subscribe();
            Assert.Equal(sessionId, observer.FindSession(forkedId)!.ForkedFromOrNull);
            Assert.NotNull(observer.FindSession(sessionId));

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/fork", new { cwd = first.Workspace }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/fork", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);

            var busyPrompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "second turn" } }
            });
            await WaitForHost(() => first.Host.IsTurnActive(sessionId));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/fork", new { sessionId }));
            Assert.Contains("progress", busy.Message, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(first.Host.FindSession(sessionId));
            Assert.NotNull(first.Host.FindSession(forkedId));
            await first.NotifyAsync("session/cancel", new { sessionId });
            var cancelled = await busyPrompt;
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.NotNull(restarted.Host.FindSession(sessionId));
        Assert.NotNull(restarted.Host.FindSession(forkedId));
        Assert.Equal(sessionId, restarted.Host.FindSession(forkedId)!.ForkedFromOrNull);
        Assert.Single(restarted.Host.FindSession(forkedId)!.Turns);
        var continued = await restarted.PromptUntilDoneAsync(forkedId, [new { type = "text", text = "on fork" }]);
        Assert.Equal("end_turn", continued.Result["stopReason"]!.GetValue<string>());
        Assert.Equal(2, restarted.Host.FindSession(forkedId)!.Turns.Length);
        Assert.Equal(2, restarted.Host.FindSession(sessionId)!.Turns.Length);
    }

    [Fact]
    public async Task SessionListReturnsDesktopAndAcpSessions()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-list-" + Guid.NewGuid().ToString("N"));
        string desktopId;
        string acpId;
        const string desktopTitle = "janus-0.62";
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["list"]);

            desktopId = first.Host.CreateSession(desktopTitle, first.Workspace);
            var listed = await first.RequestAsync("session/list", new { });
            var sessions = listed["sessions"]!.AsArray();
            var desktop = sessions.Single(session => session!["sessionId"]!.GetValue<string>() == desktopId)!.AsObject();
            Assert.Equal(desktopTitle, desktop["title"]!.GetValue<string>());
            Assert.Equal(first.Workspace, desktop["cwd"]!.GetValue<string>());

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            acpId = created["sessionId"]!.GetValue<string>();
            var again = await first.RequestAsync("session/list", new { });
            var ids = again["sessions"]!.AsArray().Select(session => session!["sessionId"]!.GetValue<string>()).ToList();
            Assert.Contains(desktopId, ids);
            Assert.Contains(acpId, ids);
            using var observer = first.Host.Subscribe();
            Assert.NotNull(observer.FindSession(desktopId));
            Assert.NotNull(observer.FindSession(acpId));
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        var resumed = await restarted.RequestAsync("session/list", new { });
        var resumedIds = resumed["sessions"]!.AsArray().Select(session => session!["sessionId"]!.GetValue<string>()).ToList();
        Assert.Contains(desktopId, resumedIds);
        Assert.Contains(acpId, resumedIds);
        Assert.Equal(desktopTitle, resumed["sessions"]!.AsArray().Single(session => session!["sessionId"]!.GetValue<string>() == desktopId)!["title"]!.GetValue<string>());
    }
    [Fact]
    public async Task SessionRollbackCutsLastCompletedTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-rollback-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["rollback"]);

            var empty = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            var emptyId = empty["sessionId"]!.GetValue<string>();
            var emptyRollback = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/rollback", new { sessionId = emptyId }));
            Assert.Contains("start", emptyRollback.Message, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(first.Host.FindSession(emptyId));

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            Assert.Single(first.Host.FindSession(sessionId)!.Turns);

            var rolled = await first.RequestAsync("session/rollback", new { sessionId });
            Assert.Empty(rolled);
            Assert.Empty(first.Host.FindSession(sessionId)!.Turns);
            using var observer = first.Host.Subscribe();
            Assert.Empty(observer.FindSession(sessionId)!.Turns);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/rollback", new { cwd = first.Workspace }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/rollback", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);

            var again = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "second" }]);
            Assert.Equal("end_turn", again.Result["stopReason"]!.GetValue<string>());
            var busyPrompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "busy" } }
            });
            await WaitForHost(() => first.Host.IsTurnActive(sessionId));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/rollback", new { sessionId }));
            Assert.Contains("progress", busy.Message, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(first.Host.FindSession(sessionId));
            await first.NotifyAsync("session/cancel", new { sessionId });
            var cancelled = await busyPrompt;
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        var resumed = restarted.Host.FindSession(sessionId)!;
        Assert.NotNull(resumed);
        var userTexts = resumed.Turns.SelectMany(turn => turn.Items.OfType<Janus.Ahp.Item.UserMessage>()).Select(item => item.text).ToList();
        Assert.DoesNotContain("edit readme", userTexts);
        Assert.Contains("second", userTexts);
    }
    [Fact]
    public async Task SessionSetTitleRenamesExistingSession()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-set-title-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        const string renamed = "janus-0.64";
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["setTitle"]);
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["title"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var original = first.Host.FindSession(sessionId)!.Title;

            var blank = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_title", new { sessionId, title = "  " }));
            Assert.Contains("title", blank.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, first.Host.FindSession(sessionId)!.Title);

            var set = await first.RequestAsync("session/set_title", new { sessionId, title = "  " + renamed + "  " });
            Assert.Equal(renamed, set["title"]!.GetValue<string>());
            Assert.Equal(renamed, first.Host.FindSession(sessionId)!.Title);

            var listed = await first.RequestAsync("session/list", new { });
            var row = listed["sessions"]!.AsArray().Single(session => session!["sessionId"]!.GetValue<string>() == sessionId)!;
            Assert.Equal(renamed, row["title"]!.GetValue<string>());

            var loaded = await first.RequestAsync("session/load", new { sessionId, cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            Assert.Equal(renamed, loaded["title"]!.GetValue<string>());
            using var observer = first.Host.Subscribe();
            Assert.Equal(renamed, observer.FindSession(sessionId)!.Title);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_title", new { title = renamed }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_title", new { sessionId = "missing", title = renamed }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(renamed, restarted.Host.FindSession(sessionId)!.Title);
    }
    [Fact]
    public async Task SessionSetCwdChangesExistingSessionWorkspace()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-set-cwd-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        string folderA;
        string folderB;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["setCwd"]);

            folderA = first.Workspace;
            folderB = Path.Combine(data, "ws-b");
            Directory.CreateDirectory(folderB);
            File.WriteAllText(Path.Combine(folderB, "README.md"), "other" + Environment.NewLine);

            var created = await first.RequestAsync("session/new", new { cwd = folderA, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            Assert.Equal(folderA, first.Host.FindSession(sessionId)!.Workspace);

            var blank = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_cwd", new { sessionId, cwd = "  " }));
            Assert.Contains("workspace", blank.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(folderA, first.Host.FindSession(sessionId)!.Workspace);

            var missingFolder = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_cwd", new { sessionId, cwd = Path.Combine(data, "missing-ws") }));
            Assert.Contains("workspace", missingFolder.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(folderA, first.Host.FindSession(sessionId)!.Workspace);

            var set = await first.RequestAsync("session/set_cwd", new { sessionId, cwd = folderB });
            Assert.Empty(set);
            Assert.Equal(folderB, first.Host.FindSession(sessionId)!.Workspace);

            var listed = await first.RequestAsync("session/list", new { });
            var row = listed["sessions"]!.AsArray().Single(session => session!["sessionId"]!.GetValue<string>() == sessionId)!;
            Assert.Equal(folderB, row["cwd"]!.GetValue<string>());

            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            Assert.DoesNotContain("janus-0.1", File.ReadAllText(Path.Combine(folderA, "README.md")));
            Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(folderB, "README.md")));

            var busyPrompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await WaitForHost(() => first.Host.IsTurnActive(sessionId));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_cwd", new { sessionId, cwd = folderA }));
            Assert.Contains("progress", busy.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(folderB, first.Host.FindSession(sessionId)!.Workspace);
            await first.NotifyAsync("session/cancel", new { sessionId });
            var cancelled = await busyPrompt;
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());

            using var observer = first.Host.Subscribe();
            Assert.Equal(folderB, observer.FindSession(sessionId)!.Workspace);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_cwd", new { cwd = folderA }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/set_cwd", new { sessionId = "missing", cwd = folderA }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(folderB, restarted.Host.FindSession(sessionId)!.Workspace);
    }

    [Fact]
    public async Task SessionCompactStartsCompactTurnWithCompactionItem()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-set-compact-" + Guid.NewGuid().ToString("N"));
        var engine = new ScriptedTurnEngine(new CompactSettings(CompactSettings.DefaultChars, "summary janus-0.67"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data, engine))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["compact"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var empty = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/compact", new { sessionId }));
            Assert.Contains("Nothing to compact", empty.Message, StringComparison.OrdinalIgnoreCase);

            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());

            var busyPrompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await WaitForHost(() => first.Host.IsTurnActive(sessionId));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/compact", new { sessionId }));
            Assert.Contains("progress", busy.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(first.Host.IsTurnActive(sessionId));
            await first.NotifyAsync("session/cancel", new { sessionId });
            var cancelled = await busyPrompt;
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());

            var compact = await first.RequestAsync("session/compact", new { sessionId });
            Assert.Empty(compact);
            await DrainUntilAsync(
                first,
                () => first.Host.FindSession(sessionId)!.Turns.SelectMany(turn => turn.Items).OfType<Janus.Ahp.Item.Compaction>().Any()
                    && first.Host.FindActiveTurn(sessionId) is null,
                Task.Delay(TimeSpan.FromSeconds(20)));
            var compaction = first.Host.FindSession(sessionId)!.Turns.SelectMany(turn => turn.Items).OfType<Janus.Ahp.Item.Compaction>().Single();
            Assert.Equal("summary janus-0.67", compaction.summary);
            Assert.Contains("edit readme", first.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().Select(item => item.text));

            using var observer = first.Host.Subscribe();
            Assert.Contains(observer.FindSession(sessionId)!.Turns.SelectMany(turn => turn.Items), item => item is Janus.Ahp.Item.Compaction);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/compact", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/compact", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Contains(restarted.Host.FindSession(sessionId)!.Turns.SelectMany(turn => turn.Items), item => item is Janus.Ahp.Item.Compaction);
    }

    [Fact]
    public async Task SessionForgetGrantRevokesAllowAlways()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-forget-grant-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["forgetGrant"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var none = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/forget_grant", new { sessionId }));
            Assert.Contains("Nothing to forget", none.Message, StringComparison.OrdinalIgnoreCase);

            var granted = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }], optionId: "allow_always");
            Assert.Equal("end_turn", granted.Result["stopReason"]!.GetValue<string>());
            Assert.True(granted.Permissions > 0);

            var skipped = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", skipped.Result["stopReason"]!.GetValue<string>());
            Assert.Equal(0, skipped.Permissions);

            var forgot = await first.RequestAsync("session/forget_grant", new { sessionId });
            Assert.Empty(forgot);

            using var observer = first.Host.Subscribe();
            Assert.Empty(Janus.Ahp.SessionGrants.live(observer.FindSession(sessionId)!));

            var asked = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", asked.Result["stopReason"]!.GetValue<string>());
            Assert.True(asked.Permissions > 0);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/forget_grant", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/forget_grant", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        var again = await restarted.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
        Assert.Equal("end_turn", again.Result["stopReason"]!.GetValue<string>());
        Assert.True(again.Permissions > 0);
    }

    [Fact]
    public async Task SessionRetryStartsTurnWithLastUserMessage()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-retry-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["retry"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var empty = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/retry", new { sessionId }));
            Assert.Contains("retry", empty.Message, StringComparison.OrdinalIgnoreCase);

            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            var original = first.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text;

            var retry = await first.RequestAsync("session/retry", new { sessionId });
            Assert.Empty(retry);
            await DrainUntilAsync(
                first,
                () => first.Host.FindSession(sessionId)!.Turns.Length == 2 && first.Host.FindActiveTurn(sessionId) is null,
                Task.Delay(TimeSpan.FromSeconds(20)));
            var retried = first.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text;
            Assert.Equal(original, retried);

            using var observer = first.Host.Subscribe();
            Assert.Equal(2, observer.FindSession(sessionId)!.Turns.Length);

            var busyPrompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await WaitForHost(() => first.Host.IsTurnActive(sessionId));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/retry", new { sessionId }));
            Assert.Contains("progress", busy.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(first.Host.IsTurnActive(sessionId));
            await first.NotifyAsync("session/cancel", new { sessionId });
            var cancelled = await busyPrompt;
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/retry", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/retry", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.True(restarted.Host.FindSession(sessionId)!.Turns.Length >= 2);
        Assert.Equal(
            restarted.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text,
            restarted.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task SessionSteerAppendsToInProgressTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-steer-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["steer"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var idle = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/steer", new { sessionId, text = "janus-0.71" }));
            Assert.Contains("active", idle.Message, StringComparison.OrdinalIgnoreCase);

            var prompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await WaitForHost(() => first.Host.IsTurnActive(sessionId));

            var blank = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/steer", new { sessionId, text = "" }));
            Assert.Contains("text", blank.Message, StringComparison.OrdinalIgnoreCase);
            Assert.True(first.Host.IsTurnActive(sessionId));

            var steered = await first.RequestAsync("session/steer", new { sessionId, text = "janus-0.71" });
            Assert.Empty(steered);
            Assert.Equal(1, first.Host.FindSession(sessionId)!.Turns.Length);

            var done = await DrainPromptAsync(first, prompt);
            Assert.Equal("end_turn", done["stopReason"]!.GetValue<string>());
            Assert.Equal(1, first.Host.FindSession(sessionId)!.Turns.Length);
            var agent = first.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.AgentMessage>().Last();
            Assert.Contains("janus-0.71", agent.text, StringComparison.Ordinal);

            using var observer = first.Host.Subscribe();
            Assert.Equal(1, observer.FindSession(sessionId)!.Turns.Length);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/steer", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/steer", new { sessionId = "missing", text = "janus-0.71" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, restarted.Host.FindSession(sessionId)!.Turns.Length);
        var resumed = restarted.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.AgentMessage>().Last();
        Assert.Contains("janus-0.71", resumed.text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionStopAbortsLiveTurnAndKeepsQueue()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-stop-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["stop"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var idle = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/stop", new { sessionId }));
            Assert.Contains("active", idle.Message, StringComparison.OrdinalIgnoreCase);

            var prompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await first.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
            var queued = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "janus-0.72" } }
            });
            await WaitForHost(() => first.Host.FindSession(sessionId)!.QueuedTextOrNull == "janus-0.72");

            var stopped = await first.RequestAsync("session/stop", new { sessionId });
            Assert.Empty(stopped);
            var cancelled = await prompt.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());

            var next = await DrainPromptAsync(first, queued);
            Assert.Equal("end_turn", next["stopReason"]!.GetValue<string>());
            var thread = first.Host.FindSession(sessionId)!;
            Assert.Equal(2, thread.Turns.Length);
            Assert.True(thread.Turns[0].Status.IsAborted);
            Assert.True(thread.Turns[1].Status.IsCompleted);
            Assert.Equal("janus-0.72", thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);

            using var observer = first.Host.Subscribe();
            Assert.Equal(2, observer.FindSession(sessionId)!.Turns.Length);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/stop", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/stop", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.True(restarted.Host.FindSession(sessionId)!.Turns.Length >= 2);
        Assert.True(restarted.Host.FindSession(sessionId)!.Turns[0].Status.IsAborted);
        Assert.Equal(
            "janus-0.72",
            restarted.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task SessionClearQueueDropsQueuedPromptAndKeepsLiveTurn()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-clear-queue-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["clearQueue"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var prompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            var permission = await first.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
            var queued = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "janus-0.73" } }
            });
            await WaitForHost(() => first.Host.FindSession(sessionId)!.QueuedTextOrNull == "janus-0.73");
            Assert.False(queued.IsCompleted);

            var cleared = await first.RequestAsync("session/clear_queue", new { sessionId });
            Assert.Empty(cleared);
            var dropped = await queued.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("cancelled", dropped["stopReason"]!.GetValue<string>());
            Assert.Null(first.Host.FindSession(sessionId)!.QueuedTextOrNull);
            Assert.True(first.Host.IsTurnActive(sessionId));
            Assert.False(prompt.IsCompleted);

            await first.RespondAsync(permission["id"]!, new
            {
                outcome = new { outcome = "selected", optionId = "allow_once" }
            });
            var done = await DrainPromptAsync(first, prompt);
            Assert.Equal("end_turn", done["stopReason"]!.GetValue<string>());
            Assert.Equal(1, first.Host.FindSession(sessionId)!.Turns.Length);

            using var observer = first.Host.Subscribe();
            Assert.Null(observer.FindSession(sessionId)!.QueuedTextOrNull);
            Assert.Equal(1, observer.FindSession(sessionId)!.Turns.Length);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/clear_queue", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/clear_queue", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, restarted.Host.FindSession(sessionId)!.Turns.Length);
        Assert.Null(restarted.Host.FindSession(sessionId)!.QueuedTextOrNull);
    }

    [Fact]
    public async Task SessionDropQueueDropsHeadAndKeepsTheRest()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-drop-queue-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["dropQueue"]);

            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();

            var prompt = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            var permission = await first.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
            var head = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "janus-0.74-a" } }
            });
            await WaitForHost(() => first.Host.FindSession(sessionId)!.QueuedTextOrNull == "janus-0.74-a");
            var rest = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "janus-0.74-b" } }
            });
            await WaitForHost(() => first.Host.FindSession(sessionId)!.QueuedText.Length == 2);

            var dropped = await first.RequestAsync("session/drop_queue", new { sessionId });
            Assert.Empty(dropped);
            var cancelled = await head.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
            Assert.Equal("janus-0.74-b", first.Host.FindSession(sessionId)!.QueuedTextOrNull);
            Assert.True(first.Host.IsTurnActive(sessionId));
            Assert.False(prompt.IsCompleted);
            Assert.False(rest.IsCompleted);

            await first.RespondAsync(permission["id"]!, new
            {
                outcome = new { outcome = "selected", optionId = "allow_once" }
            });
            var done = await DrainPromptAsync(first, prompt);
            Assert.Equal("end_turn", done["stopReason"]!.GetValue<string>());
            var next = await DrainPromptAsync(first, rest);
            Assert.Equal("end_turn", next["stopReason"]!.GetValue<string>());
            var thread = first.Host.FindSession(sessionId)!;
            Assert.Equal(2, thread.Turns.Length);
            Assert.Equal("janus-0.74-b", thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);

            using var observer = first.Host.Subscribe();
            Assert.Equal(2, observer.FindSession(sessionId)!.Turns.Length);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/drop_queue", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/drop_queue", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(2, restarted.Host.FindSession(sessionId)!.Turns.Length);
        Assert.Equal(
            "janus-0.74-b",
            restarted.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task SessionDetachMcpDropsOneBindingByName()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-detach-mcp-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["detachMcp"]);

            var created = await first.RequestAsync("session/new", new
            {
                cwd = first.Workspace,
                mcpServers = new object[]
                {
                    new { name = "desk", command = "echo", args = Array.Empty<string>() },
                    new { name = "desk2", command = "echo", args = Array.Empty<string>() }
                }
            });
            sessionId = created["sessionId"]!.GetValue<string>();
            Assert.Equal(
                new[] { "desk", "desk2" },
                first.Host.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());

            var blank = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/detach_mcp", new { sessionId, name = "" }));
            Assert.Contains("name", blank.Message, StringComparison.OrdinalIgnoreCase);

            var detached = await first.RequestAsync("session/detach_mcp", new { sessionId, name = "desk2" });
            Assert.Empty(detached);
            Assert.Equal(
                new[] { "desk" },
                first.Host.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());

            using var observer = first.Host.Subscribe();
            Assert.Equal(
                new[] { "desk" },
                observer.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/detach_mcp", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/detach_mcp", new { sessionId = "missing", name = "desk" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(
            new[] { "desk" },
            restarted.Host.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());
    }

    [Fact]
    public async Task SessionClearMcpClearsAllBindings()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-clear-mcp-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["clearMcp"]);

            var created = await first.RequestAsync("session/new", new
            {
                cwd = first.Workspace,
                mcpServers = new object[]
                {
                    new { name = "desk", command = "echo", args = Array.Empty<string>() },
                    new { name = "desk2", command = "echo", args = Array.Empty<string>() }
                }
            });
            sessionId = created["sessionId"]!.GetValue<string>();
            Assert.Equal(2, first.Host.FindSession(sessionId)!.McpBindings.Length);

            var cleared = await first.RequestAsync("session/clear_mcp", new { sessionId });
            Assert.Empty(cleared);
            Assert.Empty(first.Host.FindSession(sessionId)!.McpBindings);

            using var observer = first.Host.Subscribe();
            Assert.Empty(observer.FindSession(sessionId)!.McpBindings);

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/clear_mcp", new { }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/clear_mcp", new { sessionId = "missing" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Empty(restarted.Host.FindSession(sessionId)!.McpBindings);
    }

    [Fact]
    public async Task SessionAttachMcpAddsBindingToExistingSession()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-attach-mcp-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.NotNull(initialized["agentCapabilities"]!["sessionCapabilities"]?["attachMcp"]);

            var created = await first.RequestAsync("session/new", new
            {
                cwd = first.Workspace,
                mcpServers = Array.Empty<object>()
            });
            sessionId = created["sessionId"]!.GetValue<string>();
            Assert.Empty(first.Host.FindSession(sessionId)!.McpBindings);

            var blankName = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/attach_mcp", new { sessionId, name = "", command = "echo" }));
            Assert.Contains("name", blankName.Message, StringComparison.OrdinalIgnoreCase);

            var blankCommand = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/attach_mcp", new { sessionId, name = "desk", command = "" }));
            Assert.Contains("command", blankCommand.Message, StringComparison.OrdinalIgnoreCase);

            var attached = await first.RequestAsync("session/attach_mcp", new
            {
                sessionId,
                name = "desk",
                command = "echo"
            });
            Assert.Empty(attached);
            Assert.Equal(
                new[] { "desk" },
                first.Host.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());

            using var observer = first.Host.Subscribe();
            Assert.Equal(
                new[] { "desk" },
                observer.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());

            var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/attach_mcp", new { name = "desk", command = "echo" }));
            Assert.Contains("sessionId", missing.Message, StringComparison.OrdinalIgnoreCase);

            var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.RequestAsync("session/attach_mcp", new { sessionId = "missing", name = "desk", command = "echo" }));
            Assert.Contains("not found", unknown.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(
            new[] { "desk" },
            restarted.Host.FindSession(sessionId)!.McpBindings.Select(binding => binding.Name).ToArray());
    }

    [Fact]
    public async Task SessionCloseDetachesAndKeepsSessionAcrossRestart()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-close-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        string otherId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var kept = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            otherId = kept["sessionId"]!.GetValue<string>();
            Assert.NotNull(fixture.Host.FindSession(sessionId));

            var closed = await fixture.RequestAsync("session/close", new { sessionId });
            Assert.Empty(closed);
            Assert.NotNull(fixture.Host.FindSession(sessionId));
            Assert.NotNull(fixture.Host.FindSession(otherId));
            await fixture.RequestAsync("session/resume", new { sessionId });
            using var observer = fixture.Host.Subscribe();
            Assert.NotNull(observer.FindSession(sessionId));
            Assert.NotNull(observer.FindSession(otherId));
        }

        await using var resumed = new JanusHost(data, new ScriptedTurnEngine());
        Assert.NotNull(resumed.FindSession(sessionId));
        Assert.NotNull(resumed.FindSession(otherId));
    }

    [Fact]
    public async Task SessionCloseFailsWhileTurnInProgress()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var prompt = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        await WaitForHost(() => fixture.Host.IsTurnActive(sessionId));

        var close = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.RequestAsync("session/close", new { sessionId }));
        Assert.Contains("progress", close.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(fixture.Host.FindSession(sessionId));
        Assert.True(fixture.Host.IsTurnActive(sessionId));

        await fixture.NotifyAsync("session/cancel", new { sessionId });
        var cancelled = await prompt;
        Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
        Assert.NotNull(fixture.Host.FindSession(sessionId));
    }

    [Fact]
    public async Task SessionNewExternalCreatesExternalSession()
    {
        await using var fixture = await AcpPipeFixture.StartAsync(engine: HostEngines.Create(fake: true));
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mode = "external",
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal("external", created["modes"]!["currentModeId"]!.GetValue<string>());
        var sessionId = created["sessionId"]!.GetValue<string>();
        Assert.Equal("external", fixture.Host.FindSession(sessionId)!.Mode);

        var prompt = await fixture.PromptUntilDoneAsync(sessionId, new object[]
        {
            new { type = "text", text = "do 0.6" }
        });
        Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        var agent = fixture.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.AgentMessage>().Last();
        Assert.Equal("janus-0.6", agent.text);
    }

    [Fact]
    public async Task SessionNewReturnsSessionIdNotTitle()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var thread = fixture.Host.FindSession(sessionId)!;
        Assert.Equal(thread.Id, sessionId);
        Assert.NotEqual(thread.Title, sessionId);

        await fixture.PromptUntilDoneAsync(sessionId, new object[]
        {
            new { type = "text", text = "remember janus-0.11" }
        });
        var after = fixture.Host.FindSession(sessionId)!;
        Assert.Equal(sessionId, after.Id);
        Assert.NotEqual(after.Title, after.Id);
    }

    [Fact]
    public async Task FocusDoesNotBumpAcpProtocolOrRenameSessionId()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        Assert.False(initialized.ContainsKey("focusedThreadId"));
        Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("focusedThreadId"));

        var first = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = Array.Empty<object>()
        });
        Assert.False(first.ContainsKey("focusedThreadId"));
        var sessionA = first["sessionId"]!.GetValue<string>();
        Assert.Equal(sessionA, fixture.Host.FindSession(sessionA)!.Id);

        await fixture.PromptUntilDoneAsync(sessionA, [new { type = "text", text = "hello" }]);
        Assert.Equal(sessionA, fixture.Host.FindSession(sessionA)!.Id);

        var second = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionB = second["sessionId"]!.GetValue<string>();
        Assert.Equal(sessionB, fixture.Host.FindSession(sessionB)!.Id);
        Assert.NotEqual(sessionA, sessionB);
        Assert.False(second.ContainsKey("focusedThreadId"));

        var again = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, again["protocolVersion"]!.GetValue<int>());
    }

    [Fact]
    public async Task SessionPromptDoesNotAdvertiseOrSubstituteAudio()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-audio-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.Null(initialized["agentCapabilities"]!["promptCapabilities"]!["audio"]);
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.RequestAsync("session/prompt",
                new { sessionId, prompt = new[] { new { type = "audio", mimeType = "audio/wav", data = "aa" } } }));
            Assert.Contains("-32602", rejected.Message);
            Assert.Empty(fixture.Host.FindSession(sessionId)!.Turns);
            using var observer = fixture.Host.Subscribe();
            Assert.Empty(observer.FindSession(sessionId)!.Turns);
        }

        await using var restarted = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Empty(restarted.FindSession(sessionId)!.Turns);
    }

    [Fact]
    public async Task SessionPromptAcceptsResourceBlock()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-resource-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.True(initialized["agentCapabilities"]!["promptCapabilities"]!["embeddedContext"]!.GetValue<bool>());
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "resource", resource = new { uri = "file:///note.txt", mimeType = "text/plain", text = "janus-0.57" } }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            var userText = fixture.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text;
            Assert.Contains("janus-0.57", userText);
            using var observer = fixture.Host.Subscribe();
            Assert.Contains("janus-0.57", observer.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
        }

        await using var restarted = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Contains("janus-0.57", restarted.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task SessionPromptDoesNotSubstituteImageOnScriptedEngine()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-image-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.Null(initialized["agentCapabilities"]!["promptCapabilities"]!["image"]);
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.RequestAsync("session/prompt",
                new { sessionId, prompt = new[] { new { type = "image", mimeType = "image/png", data = "aa" } } }));
            Assert.Contains("-32602", rejected.Message);
            Assert.Empty(fixture.Host.FindSession(sessionId)!.Turns);
            using var observer = fixture.Host.Subscribe();
            Assert.Empty(observer.FindSession(sessionId)!.Turns);
        }

        await using var restarted = new JanusHost(data, new ScriptedTurnEngine());
        Assert.Empty(restarted.FindSession(sessionId)!.Turns);
    }

    [Fact]
    public async Task PromptApprovesOnceAndEndsTurn()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = new object[]
            {
                new { name = "unused", command = "false", args = Array.Empty<string>(), env = Array.Empty<object>() }
            }
        });

        var sessionId = created["sessionId"]!.GetValue<string>();
        Assert.False(string.IsNullOrWhiteSpace(sessionId));
        Assert.Equal(fixture.Workspace, fixture.Host.FindSession(sessionId)!.Workspace);

        var prompt = await fixture.PromptUntilDoneAsync(sessionId, new object[]
        {
            new { type = "text", text = "edit readme" },
            new { type = "resource_link", uri = "file:///README.md", name = "README.md" },
            new { type = "resource", resource = new { uri = "file:///note", text = "embedded note" } }
        });

        Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        Assert.True(prompt.Permissions >= 1);
        Assert.Contains("user_message_chunk", prompt.Updates);
        Assert.Contains(prompt.Updates, kind => kind is "tool_call" or "tool_call_update");
        var userText = fixture.Host.FindSession(sessionId)!.Turns[0].Items
            .OfType<Janus.Ahp.Item.UserMessage>()
            .First()
            .text;
        Assert.Contains("edit readme", userText);
        Assert.Contains("README.md", userText);
        Assert.Contains("file:///README.md", userText);
        Assert.Contains("embedded note", userText);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(fixture.Workspace, "README.md")));
    }

    [Fact]
    public async Task PromptQueuesWhenForegroundTurnExists()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("queue"));
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });

        await fixture.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
        var second = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "second" } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedTextOrNull == "second");
        using var observer = fixture.Host.Subscribe();
        Assert.Equal("second", observer.FindSession(sessionId)!.QueuedTextOrNull);
        Assert.Equal(1, fixture.Host.FindSession(sessionId)!.Turns.Length);
        Assert.False(second.IsCompleted);

        await fixture.NotifyAsync("session/cancel", new { sessionId });
        var cancelled = await first;
        Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
        var queuedRpc = await second;
        Assert.Equal("cancelled", queuedRpc["stopReason"]!.GetValue<string>());
        Assert.Null(fixture.Host.FindSession(sessionId)!.QueuedTextOrNull);
        Assert.Equal(1, fixture.Host.FindSession(sessionId)!.Turns.Length);
    }

    [Fact]
    public async Task ClearQueueCancelsQueuedAcpWaitersWhileTurnContinues()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        var permission = await fixture.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
        var second = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "queued-for-clear" } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedTextOrNull == "queued-for-clear");
        Assert.False(second.IsCompleted);

        Assert.True(fixture.Host.ClearQueue(sessionId, out _));
        var cleared = await second.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("cancelled", cleared["stopReason"]!.GetValue<string>());
        Assert.Null(fixture.Host.FindSession(sessionId)!.QueuedTextOrNull);
        Assert.True(fixture.Host.IsTurnActive(sessionId));
        Assert.False(first.IsCompleted);

        await fixture.RespondAsync(permission["id"]!, new
        {
            outcome = new { outcome = "selected", optionId = "allow_once" }
        });
        var firstResult = await DrainPromptAsync(fixture, first);
        Assert.Equal("end_turn", firstResult["stopReason"]!.GetValue<string>());
        Assert.Equal(1, fixture.Host.FindSession(sessionId)!.Turns.Length);
    }

    [Fact]
    public async Task DesktopDropImmediatelyCompletesOnlyTheMatchingAcpWaiter()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        var permission = await fixture.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
        var stranded = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "stranded-idle" } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedTextOrNull == "stranded-idle");

        Assert.True(fixture.Host.DropQueue(sessionId, out _));
        Assert.Null(fixture.Host.FindSession(sessionId)!.QueuedTextOrNull);
        var cancelled = await stranded.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
        Assert.False(first.IsCompleted);

        await fixture.RespondAsync(permission["id"]!, new
        {
            outcome = new { outcome = "selected", optionId = "allow_once" }
        });
        var firstResult = await DrainPromptAsync(fixture, first);
        Assert.Equal("end_turn", firstResult["stopReason"]!.GetValue<string>());
        Assert.False(fixture.Host.IsTurnActive(sessionId));
        Assert.False(fixture.Host.Interrupt(sessionId, out _));
        Assert.Equal(1, fixture.Host.FindSession(sessionId)!.Turns.Length);
    }

    [Fact]
    public async Task AppQueueTurnDoesNotCompleteAcpWaiterForDifferentTurn()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        var permission = await fixture.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
        Assert.True(fixture.Host.QueueTurn(sessionId, "app-only-queue", out _));
        var acpQueued = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "acp-queued" } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedText.Length == 2);
        Assert.False(acpQueued.IsCompleted);

        await fixture.RespondAsync(permission["id"]!, new
        {
            outcome = new { outcome = "selected", optionId = "allow_once" }
        });
        var firstResult = await DrainPromptAsync(fixture, first);
        Assert.Equal("end_turn", firstResult["stopReason"]!.GetValue<string>());

        await DrainUntilAsync(
            fixture,
            () => fixture.Host.FindSession(sessionId)!.Turns.Any(turn =>
                turn.Status.IsCompleted
                && turn.Items.OfType<Janus.Ahp.Item.UserMessage>().Any(item => item.text == "app-only-queue")),
            until: acpQueued);
        Assert.False(acpQueued.IsCompleted);

        var acpResult = await DrainPromptAsync(fixture, acpQueued);
        Assert.Equal("end_turn", acpResult["stopReason"]!.GetValue<string>());
        var thread = fixture.Host.FindSession(sessionId)!;
        Assert.Equal(3, thread.Turns.Length);
        Assert.Equal("app-only-queue", thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
        Assert.Equal("acp-queued", thread.Turns[2].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task AppQueueTurnWithSameTextDoesNotCompleteAcpWaiter()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        const string same = "same-queue-text";
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        var permission = await fixture.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
        Assert.True(fixture.Host.QueueTurn(sessionId, same, out _));
        var acpQueued = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = same } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedText.Length == 2);
        Assert.Equal(same, fixture.Host.FindSession(sessionId)!.QueuedText[0]);
        Assert.Equal(same, fixture.Host.FindSession(sessionId)!.QueuedText[1]);
        Assert.False(acpQueued.IsCompleted);

        await fixture.RespondAsync(permission["id"]!, new
        {
            outcome = new { outcome = "selected", optionId = "allow_once" }
        });
        var firstResult = await DrainPromptAsync(fixture, first);
        Assert.Equal("end_turn", firstResult["stopReason"]!.GetValue<string>());

        await DrainUntilAsync(
            fixture,
            () => fixture.Host.FindSession(sessionId)!.Turns.Count(turn =>
                turn.Status.IsCompleted
                && turn.Items.OfType<Janus.Ahp.Item.UserMessage>().Any(item => item.text == same)) >= 1,
            until: acpQueued);
        Assert.False(acpQueued.IsCompleted);

        var acpResult = await DrainPromptAsync(fixture, acpQueued);
        Assert.Equal("end_turn", acpResult["stopReason"]!.GetValue<string>());
        var thread = fixture.Host.FindSession(sessionId)!;
        Assert.Equal(3, thread.Turns.Length);
        Assert.Equal(same, thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
        Assert.Equal(same, thread.Turns[2].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task QueuedAcpPromptCompletesAfterConsumeQueueWithoutBindActivePrompt()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        await WaitForHost(() => fixture.Host.IsTurnActive(sessionId));
        var queued = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "queued-via-consume" } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedTextOrNull == "queued-via-consume");
        Assert.False(queued.IsCompleted);

        var firstResult = await DrainPromptAsync(fixture, first);
        Assert.Equal("end_turn", firstResult["stopReason"]!.GetValue<string>());

        var queuedResult = await DrainPromptAsync(fixture, queued);
        Assert.Equal("end_turn", queuedResult["stopReason"]!.GetValue<string>());
        var thread = fixture.Host.FindSession(sessionId)!;
        Assert.Equal(2, thread.Turns.Length);
        Assert.Equal("queued-via-consume", thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
        Assert.True(thread.Turns[1].Status.IsCompleted);
    }

    [Fact]
    public async Task StopTurnCancelsOnlyLiveAcpWaiterNotQueued()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var first = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });
        await fixture.WaitForAsync(message => message["method"]?.GetValue<string>() == "session/request_permission");
        var second = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "queue-survives-stop" } }
        });
        await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedTextOrNull == "queue-survives-stop");

        Assert.True(fixture.Host.StopTurn(sessionId, out _));
        var cancelled = await first.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());

        var secondResult = await DrainPromptAsync(fixture, second);
        Assert.Equal("end_turn", secondResult["stopReason"]!.GetValue<string>());
        var thread = fixture.Host.FindSession(sessionId)!;
        Assert.Equal(2, thread.Turns.Length);
        Assert.True(thread.Turns[0].Status.IsAborted);
        Assert.True(thread.Turns[1].Status.IsCompleted);
        Assert.Equal("queue-survives-stop", thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task PromptQueueRunsFifoThenResumes()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-queue-fifo-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("queue"));
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var first = fixture.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await WaitForHost(() => fixture.Host.IsTurnActive(sessionId));
            var second = fixture.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "queue-second" } }
            });
            await WaitForHost(() => fixture.Host.FindSession(sessionId)!.QueuedTextOrNull == "queue-second");

            var firstResult = await DrainPromptAsync(fixture, first);
            Assert.Equal("end_turn", firstResult["stopReason"]!.GetValue<string>());
            var secondResult = await DrainPromptAsync(fixture, second);
            Assert.Equal("end_turn", secondResult["stopReason"]!.GetValue<string>());

            var thread = fixture.Host.FindSession(sessionId)!;
            Assert.Equal(2, thread.Turns.Length);
            Assert.Null(thread.QueuedTextOrNull);
            var firstUser = thread.Turns[0].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text;
            var secondUser = thread.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text;
            Assert.Contains("edit readme", firstUser);
            Assert.Equal("queue-second", secondUser);
        }

        await using var resumed = await AcpPipeFixture.StartAsync(data);
        await resumed.RequestAsync("initialize", new { protocolVersion = 1 });
        await resumed.RequestAsync("session/load", new
        {
            sessionId,
            cwd = resumed.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var replayed = resumed.Host.FindSession(sessionId)!;
        Assert.Equal(2, replayed.Turns.Length);
        Assert.Equal("queue-second", replayed.Turns[1].Items.OfType<Janus.Ahp.Item.UserMessage>().First().text);
    }

    [Fact]
    public async Task PermissionCancelledDeclinesAndFinishesTurn()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var promptTask = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });

        var permission = await fixture.WaitForAsync(message =>
            message["method"]?.GetValue<string>() == "session/request_permission");
        await fixture.RespondAsync(permission["id"]!, new
        {
            outcome = new { outcome = "cancelled" }
        });

        var prompt = await promptTask.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("end_turn", prompt["stopReason"]!.GetValue<string>());
        Assert.DoesNotContain("janus-0.1", File.ReadAllText(Path.Combine(fixture.Workspace, "README.md")));
        Assert.Null(fixture.Host.FindActiveTurn(sessionId));
        var turn = fixture.Host.FindSession(sessionId)!.Turns[0];
        Assert.True(turn.Status.IsCompleted);
        Assert.Contains(
            turn.Items,
            item => item is Janus.Ahp.Item.FileChange change && change.status.IsDeclined);
    }

    [Fact]
    public async Task CancelReturnsCancelledAndDiscardsLateApproval()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var promptTask = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "edit readme" } }
        });

        var permission = await fixture.WaitForAsync(message =>
            message["method"]?.GetValue<string>() == "session/request_permission");
        await fixture.NotifyAsync("session/cancel", new { sessionId });
        var prompt = await promptTask;
        Assert.Equal("cancelled", prompt["stopReason"]!.GetValue<string>());

        await fixture.RespondAsync(permission["id"]!, new
        {
            outcome = new { outcome = "selected", optionId = "allow_once" }
        });
        await Task.Delay(100);
        Assert.Contains(permission["params"]!["toolCall"]!["toolCallId"]!.GetValue<string>(), fixture.Host.DiscardedApprovals);
        Assert.DoesNotContain("janus-0.1", File.ReadAllText(Path.Combine(fixture.Workspace, "README.md")));
        Assert.Null(fixture.Host.FindActiveTurn(sessionId));
        var cancelled = fixture.Host.FindSession(sessionId)!.Turns[0];
        Assert.True(cancelled.Status.IsAborted);
        Assert.Equal("interrupted", cancelled.ErrorOrNull);
    }

    [Fact]
    public async Task LoadAfterCancelKeepsSessionIdAndProtocolV1()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-abort-load-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            Assert.Equal(sessionId, first.Host.FindSession(sessionId)!.Id);
            var promptTask = first.RequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new object[] { new { type = "text", text = "edit readme" } }
            });
            await first.WaitForAsync(message =>
                message["method"]?.GetValue<string>() == "session/request_permission");
            await first.NotifyAsync("session/cancel", new { sessionId });
            var prompt = await promptTask;
            Assert.Equal("cancelled", prompt["stopReason"]!.GetValue<string>());
            Assert.True(first.Host.FindSession(sessionId)!.Turns[0].Status.IsAborted);
            Assert.Equal("interrupted", first.Host.FindSession(sessionId)!.Turns[0].ErrorOrNull);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        var again = await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, again["protocolVersion"]!.GetValue<int>());
        await restarted.RequestAsync("session/load", new
        {
            sessionId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal(sessionId, restarted.Host.FindSession(sessionId)!.Id);
        Assert.True(restarted.Host.FindSession(sessionId)!.Turns[0].Status.IsAborted);
        Assert.Equal("interrupted", restarted.Host.FindSession(sessionId)!.Turns[0].ErrorOrNull);
        Assert.Null(restarted.Host.FindActiveTurn(sessionId));
    }

    [Fact]
    public async Task SessionLoadReplaysFinalItemsAfterRestart()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-load-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        IReadOnlyList<string> firstItems;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            await first.RequestAsync("initialize", new { protocolVersion = 1 });
            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            firstItems = ItemKinds(first.Host, sessionId);
            Assert.Contains("UserMessage", firstItems);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        await restarted.RequestAsync("session/load", new
        {
            sessionId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var replayed = restarted.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update")
            .Select(message => message["params"]!["update"]!["sessionUpdate"]!.GetValue<string>())
            .ToList();
        Assert.Equal(firstItems, ItemKinds(restarted.Host, sessionId));
        Assert.DoesNotContain("usage_update", replayed);
        Assert.Contains("user_message_chunk", replayed);
        Assert.Contains(replayed, kind => kind is "tool_call" or "tool_call_update" or "agent_message_chunk");
        Assert.Equal(firstItems.Count, replayed.Count);
    }

    [Fact]
    public async Task LoadAfterForkKeepsSessionIdAndProtocolV1()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-fork-load-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        string forkedId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            var created = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await first.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            var turnId = first.Host.FindSession(sessionId)!.Turns[0].Id;
            forkedId = first.Host.ForkSession(sessionId, turnId, out _)!;
            Assert.Equal(sessionId, first.Host.FindSession(forkedId)!.ForkedFromOrNull);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        var again = await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, again["protocolVersion"]!.GetValue<int>());
        await restarted.RequestAsync("session/load", new
        {
            sessionId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal(sessionId, restarted.Host.FindSession(sessionId)!.Id);
        Assert.Equal(sessionId, restarted.Host.FindSession(forkedId)!.ForkedFromOrNull);
        Assert.Null(restarted.Host.FindActiveTurn(sessionId));
    }

    [Fact]
    public async Task LoadAfterCodingAndCoworkKeepsSessionIdAndProtocolV1()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-mode-load-" + Guid.NewGuid().ToString("N"));
        string codingId;
        string coworkId;
        await using (var first = await AcpPipeFixture.StartAsync(data))
        {
            var initialized = await first.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.Equal(1, initialized["protocolVersion"]!.GetValue<int>());
            var coding = await first.RequestAsync("session/new", new { cwd = first.Workspace, mcpServers = Array.Empty<object>() });
            codingId = coding["sessionId"]!.GetValue<string>();
            var cowork = await first.RequestAsync("session/new", new { cwd = first.Workspace, mode = "cowork", mcpServers = Array.Empty<object>() });
            coworkId = cowork["sessionId"]!.GetValue<string>();
            Assert.Equal("coding", first.Host.FindSession(codingId)!.Mode);
            Assert.Equal("cowork", first.Host.FindSession(coworkId)!.Mode);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        var again = await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, again["protocolVersion"]!.GetValue<int>());
        await restarted.RequestAsync("session/load", new
        {
            sessionId = codingId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        await restarted.RequestAsync("session/load", new
        {
            sessionId = coworkId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        Assert.Equal(codingId, restarted.Host.FindSession(codingId)!.Id);
        Assert.Equal("coding", restarted.Host.FindSession(codingId)!.Mode);
        Assert.Equal(coworkId, restarted.Host.FindSession(coworkId)!.Id);
        Assert.Equal("cowork", restarted.Host.FindSession(coworkId)!.Mode);
    }

    [Fact]
    public async Task PromptAndLoadProjectPlanToolCall()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-plan-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data))
        {
            await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
            var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
            sessionId = created["sessionId"]!.GetValue<string>();
            var prompt = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
            Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
            Assert.Contains("tool_call", prompt.Updates);
            var plan = fixture.Host.FindSession(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.Plan>().Single();
            Assert.Equal("Edit README", plan.title);
        }

        await using var restarted = await AcpPipeFixture.StartAsync(data);
        await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
        await restarted.RequestAsync("session/load", new
        {
            sessionId,
            cwd = restarted.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var titles = restarted.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update")
            .Select(message => message["params"]!["update"]?["title"]?.GetValue<string>())
            .Where(title => !string.IsNullOrWhiteSpace(title))
            .ToList();
        Assert.Contains("Edit README", titles);
    }
    [Fact]
    public async Task SessionLoadReplaysToolCallTitle()
    {
        // Covered structurally: ActionProjector maps ToolCall to tool_call.
        var update = ActionProjector.ToSessionUpdate(
            "t1",
            Janus.Ahp.Item.NewToolCall("id1", "env", "echo", "janus-0.5", Janus.Ahp.CommandStatus.Completed, "janus-0.5"),
            "ws");
        Assert.NotNull(update);
        Assert.Equal("tool_call", update["update"]!["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("env/echo", update["update"]!["title"]!.GetValue<string>());
    }

    [Fact]
    public void PelicanPermissionOptionsRestrictSingleUse()
    {
        var pending = Janus.Ahp.Item.NewApproval("i","id","RunCommand","[仅本次] 测试", Janus.Ahp.ApprovalStatus.Pending);
        var request = ActionProjector.ToPermissionParams(Janus.Ahp.Action.NewItemUpserted("t","u",pending));
        Assert.Equal(2, request!["options"]!.AsArray().Count);
        Assert.DoesNotContain("allow_always", request.ToJsonString());
        Assert.DoesNotContain("allow_turn", request.ToJsonString());
        Assert.Equal(Janus.Runtime.ApprovalDecision.AcceptForTurn, ActionProjector.ToDecision("allow_turn"));
        Assert.Equal(Janus.Runtime.ApprovalDecision.AcceptForSession, ActionProjector.ToDecision("allow_always"));
    }

    [Fact]
    public void CompactionProjectsAsOtherToolCall()
    {
        var update = ActionProjector.ToSessionUpdate(
            "t1",
            Janus.Ahp.Item.NewCompaction("k1", "summary janus-0.7", "turn1"),
            "ws");
        Assert.NotNull(update);
        Assert.Equal("tool_call", update["update"]!["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("Compaction", update["update"]!["title"]!.GetValue<string>());
        Assert.Equal("other", update["update"]!["kind"]!.GetValue<string>());
        var text = update["update"]!["content"]![0]!["content"]!["text"]!.GetValue<string>();
        Assert.Equal("summary janus-0.7", text);
    }

    [Fact]
    public async Task PromptAndLoadProjectCompactionToolCall()
    {
        var compact = new CompactSettings(10, "summary janus-0.7");
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-compact-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        await using (var fixture = await AcpPipeFixture.StartAsync(data, new ScriptedTurnEngine(compact)))
            {
                await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
                var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
                sessionId = created["sessionId"]!.GetValue<string>();
                var first = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
                Assert.Equal("end_turn", first.Result["stopReason"]!.GetValue<string>());
                var second = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "continue" }]);
                Assert.Equal("end_turn", second.Result["stopReason"]!.GetValue<string>());
                Assert.Contains("tool_call", second.Updates);
                var compaction = fixture.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.Compaction>().Single();
                Assert.Equal("summary janus-0.7", compaction.summary);
            }

            await using var restarted = await AcpPipeFixture.StartAsync(data);
            var initialized = await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
            Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("mcp"));
            Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("fs"));
            Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("terminal"));
            await restarted.RequestAsync("session/load", new
            {
                sessionId,
                cwd = restarted.Workspace,
                mcpServers = Array.Empty<object>()
            });
            var loaded = restarted.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update");
            var titles = loaded
                .Select(message => message["params"]!["update"]?["title"]?.GetValue<string>())
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .ToList();
            Assert.Contains("Compaction", titles);
            var replayed = restarted.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.Compaction>().Single();
            Assert.Equal("summary janus-0.7", replayed.summary);
    }


    [Fact]
    public async Task LoadProjectsCompactionFromModelSummary()
    {
        var data = Path.Combine(Path.GetTempPath(), "janus-acp-summarize-" + Guid.NewGuid().ToString("N"));
        string sessionId;
        var engine = new CodingLiteTurnEngine(new AcpSummarizingChatClient(), compact: new CompactSettings(10, null));
            await using (var fixture = await AcpPipeFixture.StartAsync(data, engine))
            {
                var initialized = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
                Assert.False(initialized["agentCapabilities"]!.AsObject().ContainsKey("queue"));
                var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
                sessionId = created["sessionId"]!.GetValue<string>();
                var first = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "remember janus-0.9 " + new string('x', 40) }]);
                Assert.Equal("end_turn", first.Result["stopReason"]!.GetValue<string>());
                var second = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "continue" }]);
                Assert.Equal("end_turn", second.Result["stopReason"]!.GetValue<string>());
                var compaction = fixture.Host.FindSession(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.Compaction>().Single();
                Assert.Equal("summary janus-0.9", compaction.summary);
            }

            await using var restarted = await AcpPipeFixture.StartAsync(data);
            await restarted.RequestAsync("initialize", new { protocolVersion = 1 });
            await restarted.RequestAsync("session/load", new
            {
                sessionId,
                cwd = restarted.Workspace,
                mcpServers = Array.Empty<object>()
            });
            var titles = restarted.TakeInbox(message => message["method"]?.GetValue<string>() == "session/update")
                .Select(message => message["params"]!["update"]?["title"]?.GetValue<string>())
                .Where(title => !string.IsNullOrWhiteSpace(title))
                .ToList();
            Assert.Contains("Compaction", titles);
    }

    private static async Task WaitForHost(Func<bool> ready)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(8))
        {
            if (ready())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Host state not reached.");
    }

    private static async Task DrainUntilAsync(AcpPipeFixture fixture, Func<bool> ready, Task until)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(8))
        {
            if (ready())
            {
                return;
            }

            if (until.IsCompleted)
            {
                throw new InvalidOperationException("ACP waiter completed before the unrelated Host turn finished.");
            }

            JsonObject message;
            try
            {
                message = await fixture.WaitForAsync(
                    m => m["method"]?.GetValue<string>() is "session/update" or "session/request_permission",
                    TimeSpan.FromMilliseconds(200));
            }
            catch (TimeoutException)
            {
                continue;
            }

            if (message["method"]?.GetValue<string>() == "session/request_permission")
            {
                await fixture.RespondAsync(message["id"]!, new
                {
                    outcome = new { outcome = "selected", optionId = "allow_once" }
                });
            }
        }

        throw new TimeoutException("Host state not reached while draining ACP traffic.");
    }

    private static async Task<JsonObject> DrainPromptAsync(AcpPipeFixture fixture, Task<JsonObject> prompt)
    {
        while (!prompt.IsCompleted)
        {
            JsonObject message;
            try
            {
                message = await fixture.WaitForAsync(
                    m => m["method"]?.GetValue<string>() is "session/update" or "session/request_permission",
                    TimeSpan.FromMilliseconds(200));
            }
            catch (TimeoutException)
            {
                continue;
            }

            if (message["method"]?.GetValue<string>() == "session/request_permission")
            {
                await fixture.RespondAsync(message["id"]!, new
                {
                    outcome = new { outcome = "selected", optionId = "allow_once" }
                });
            }
        }

        return await prompt;
    }

    private static IReadOnlyList<string> ItemKinds(JanusHost host, string sessionId)
    {
        var thread = host.FindSession(sessionId) ?? throw new InvalidOperationException("Thread missing.");
        return thread.Turns.SelectMany(turn => turn.Items).Select(item => item.GetType().Name).ToList();
    }

    private static bool HasDeclaredAuth(JsonObject result)
    {
        if (result["authMethods"] is JsonArray methods && methods.Count > 0)
        {
            return true;
        }

        return result["agentCapabilities"] is JsonObject capabilities && capabilities.ContainsKey("auth");
    }
}

internal sealed class AcpSummarizingChatClient : IChatClient
{
    public ChatClientMetadata Metadata { get; } = new("acp-summarize");

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var blob = string.Join(" ", messages.Select(message => message.Text ?? ""));
        var text = blob.Contains(ModelContext.SummarizeMarker, StringComparison.Ordinal) ? "summary janus-0.9" : "ok";
        return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, text)]));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new ChatResponseUpdate(ChatRole.Assistant, "ok");
        await Task.CompletedTask;
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(ChatClientMetadata) ? Metadata : null;

    public void Dispose()
    {
    }
}
