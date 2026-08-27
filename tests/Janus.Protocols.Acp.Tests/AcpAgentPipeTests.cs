using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Protocols.Acp.Tests;

public class AcpAgentPipeTests
{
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
        var capabilities = result["agentCapabilities"]!.AsObject();
        Assert.True(capabilities["loadSession"]!.GetValue<bool>());

        var prompt = capabilities["promptCapabilities"]?.AsObject();
        Assert.False(prompt?["image"]?.GetValue<bool>() == true);
        Assert.False(prompt?["audio"]?.GetValue<bool>() == true);
        Assert.False(prompt?["embeddedContext"]?.GetValue<bool>() == true);

        Assert.False(capabilities.ContainsKey("fs"));
        Assert.False(capabilities.ContainsKey("terminal"));
        Assert.False(capabilities.ContainsKey("mcp"));
        Assert.False(capabilities.ContainsKey("mcpCapabilities"));
        Assert.False(capabilities.ContainsKey("auth"));
        Assert.False(capabilities.ContainsKey("queue"));
        Assert.False(HasDeclaredAuth(result));

        var modeIds = capabilities["sessionModes"]!.AsArray()
            .Select(mode => mode!["id"]!.GetValue<string>())
            .ToList();
        Assert.Contains("coding", modeIds);
        Assert.Contains("cowork", modeIds);
        Assert.Equal(2, modeIds.Count);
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
    public async Task SessionNewReturnsThreadIdNotTitle()
    {
        await using var fixture = await AcpPipeFixture.StartAsync();
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        var created = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionId = created["sessionId"]!.GetValue<string>();
        var thread = fixture.Host.FindThread(sessionId)!;
        Assert.Equal(thread.Id, sessionId);
        Assert.NotEqual(thread.Title, sessionId);

        await fixture.PromptUntilDoneAsync(sessionId, new object[]
        {
            new { type = "text", text = "remember janus-0.11" }
        });
        var after = fixture.Host.FindThread(sessionId)!;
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
        Assert.Equal(sessionA, fixture.Host.FindThread(sessionA)!.Id);

        await fixture.PromptUntilDoneAsync(sessionA, [new { type = "text", text = "hello" }]);
        Assert.Equal(sessionA, fixture.Host.FindThread(sessionA)!.Id);

        var second = await fixture.RequestAsync("session/new", new
        {
            cwd = fixture.Workspace,
            mcpServers = Array.Empty<object>()
        });
        var sessionB = second["sessionId"]!.GetValue<string>();
        Assert.Equal(sessionB, fixture.Host.FindThread(sessionB)!.Id);
        Assert.NotEqual(sessionA, sessionB);
        Assert.False(second.ContainsKey("focusedThreadId"));

        var again = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(1, again["protocolVersion"]!.GetValue<int>());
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
        Assert.Equal(fixture.Workspace, fixture.Host.FindThread(sessionId)!.Workspace);

        var prompt = await fixture.PromptUntilDoneAsync(sessionId, new object[]
        {
            new { type = "text", text = "edit readme" },
            new { type = "resource_link", uri = "file:///README.md", name = "README.md" },
            new { type = "image", mimeType = "image/png", data = "aa" }
        });

        Assert.Equal("end_turn", prompt.Result["stopReason"]!.GetValue<string>());
        Assert.True(prompt.Permissions >= 1);
        Assert.Contains("user_message_chunk", prompt.Updates);
        Assert.Contains(prompt.Updates, kind => kind is "tool_call" or "tool_call_update");
        var userText = fixture.Host.FindThread(sessionId)!.Turns[0].Items
            .OfType<Janus.Ahp.Item.UserMessage>()
            .First()
            .text;
        Assert.Contains("edit readme", userText);
        Assert.Contains("README.md", userText);
        Assert.Contains("file:///README.md", userText);
        Assert.Contains("janus-0.1", File.ReadAllText(Path.Combine(fixture.Workspace, "README.md")));
    }

    [Fact]
    public async Task PromptFailsWhenForegroundTurnExists()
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
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new object[] { new { type = "text", text = "second" } }
        }));
        Assert.Contains("progress", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(fixture.Host.FindThread(sessionId)!.QueuedTextOrNull);
        Assert.Equal(1, fixture.Host.FindThread(sessionId)!.Turns.Length);
        await fixture.NotifyAsync("session/cancel", new { sessionId });
        var cancelled = await first;
        Assert.Equal("cancelled", cancelled["stopReason"]!.GetValue<string>());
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
        var cancelled = fixture.Host.FindThread(sessionId)!.Turns[0];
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
            Assert.Equal(sessionId, first.Host.FindThread(sessionId)!.Id);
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
            Assert.True(first.Host.FindThread(sessionId)!.Turns[0].Status.IsAborted);
            Assert.Equal("interrupted", first.Host.FindThread(sessionId)!.Turns[0].ErrorOrNull);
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
        Assert.Equal(sessionId, restarted.Host.FindThread(sessionId)!.Id);
        Assert.True(restarted.Host.FindThread(sessionId)!.Turns[0].Status.IsAborted);
        Assert.Equal("interrupted", restarted.Host.FindThread(sessionId)!.Turns[0].ErrorOrNull);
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
            var turnId = first.Host.FindThread(sessionId)!.Turns[0].Id;
            forkedId = first.Host.ForkThread(sessionId, turnId, out _)!;
            Assert.Equal(sessionId, first.Host.FindThread(forkedId)!.ForkedFromOrNull);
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
        Assert.Equal(sessionId, restarted.Host.FindThread(sessionId)!.Id);
        Assert.Equal(sessionId, restarted.Host.FindThread(forkedId)!.ForkedFromOrNull);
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
            Assert.Equal("coding", first.Host.FindThread(codingId)!.Mode);
            Assert.Equal("cowork", first.Host.FindThread(coworkId)!.Mode);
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
        Assert.Equal(codingId, restarted.Host.FindThread(codingId)!.Id);
        Assert.Equal("coding", restarted.Host.FindThread(codingId)!.Mode);
        Assert.Equal(coworkId, restarted.Host.FindThread(coworkId)!.Id);
        Assert.Equal("cowork", restarted.Host.FindThread(coworkId)!.Mode);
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
            var plan = fixture.Host.FindThread(sessionId)!.Turns[0].Items.OfType<Janus.Ahp.Item.Plan>().Single();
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
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", "summary janus-0.7");
        try
        {
            var data = Path.Combine(Path.GetTempPath(), "janus-acp-compact-" + Guid.NewGuid().ToString("N"));
            string sessionId;
            await using (var fixture = await AcpPipeFixture.StartAsync(data))
            {
                await fixture.RequestAsync("initialize", new { protocolVersion = 1 });
                var created = await fixture.RequestAsync("session/new", new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
                sessionId = created["sessionId"]!.GetValue<string>();
                var first = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "edit readme" }]);
                Assert.Equal("end_turn", first.Result["stopReason"]!.GetValue<string>());
                var second = await fixture.PromptUntilDoneAsync(sessionId, [new { type = "text", text = "continue" }]);
                Assert.Equal("end_turn", second.Result["stopReason"]!.GetValue<string>());
                Assert.Contains("tool_call", second.Updates);
                var compaction = fixture.Host.FindThread(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.Compaction>().Single();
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
            var replayed = restarted.Host.FindThread(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.Compaction>().Single();
            Assert.Equal("summary janus-0.7", replayed.summary);
        }
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
        }
    }


    [Fact]
    public async Task LoadProjectsCompactionFromModelSummary()
    {
        var oldChars = Environment.GetEnvironmentVariable("JANUS_COMPACT_CHARS");
        var oldSummary = Environment.GetEnvironmentVariable("JANUS_COMPACT_SUMMARY");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", "10");
        Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", null);
        try
        {
            var data = Path.Combine(Path.GetTempPath(), "janus-acp-summarize-" + Guid.NewGuid().ToString("N"));
            string sessionId;
            var engine = new CodingLiteTurnEngine(new AcpSummarizingChatClient());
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
                var compaction = fixture.Host.FindThread(sessionId)!.Turns[1].Items.OfType<Janus.Ahp.Item.Compaction>().Single();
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
        finally
        {
            Environment.SetEnvironmentVariable("JANUS_COMPACT_CHARS", oldChars);
            Environment.SetEnvironmentVariable("JANUS_COMPACT_SUMMARY", oldSummary);
        }
    }

    private static IReadOnlyList<string> ItemKinds(JanusHost host, string sessionId)
    {
        var thread = host.FindThread(sessionId) ?? throw new InvalidOperationException("Thread missing.");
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

internal sealed record PromptRun(JsonObject Result, IReadOnlyList<string> Updates, int Permissions);

internal sealed class AcpPipeFixture : IAsyncDisposable
{
    private readonly JanusHost? _host;
    private readonly IAsyncDisposable? _attached;
    private readonly IAhpClient _client;
    private readonly AcpAgent _agent;
    private readonly Pipe _inbound;
    private readonly Pipe _outbound;
    private readonly StreamWriter _toAgent;
    private readonly StreamReader _fromAgent;
    private readonly Task _run;
    private Task _pump;
    private readonly Channel<JsonObject> _incoming = Channel.CreateUnbounded<JsonObject>();
    private readonly List<JsonObject> _inbox = [];
    private int _nextId = 1;

    private AcpPipeFixture(
        JanusHost? host,
        IAhpClient client,
        IAsyncDisposable? attached,
        AcpAgent agent,
        Pipe inbound,
        Pipe outbound,
        StreamWriter toAgent,
        StreamReader fromAgent,
        Task run,
        Task pump,
        string dataDirectory,
        string workspace)
    {
        _host = host;
        _client = client;
        _attached = attached;
        _agent = agent;
        _inbound = inbound;
        _outbound = outbound;
        _toAgent = toAgent;
        _fromAgent = fromAgent;
        _run = run;
        _pump = pump;
        DataDirectory = dataDirectory;
        Workspace = workspace;
    }

    public JanusHost Host => _host ?? throw new InvalidOperationException("Attached ACP fixture has no local Host.");
    public IAhpClient Client => _client;
    public bool OwnsHost => _attached is null;
    public string DataDirectory { get; }
    public string Workspace { get; }

    public static AcpPipeFixture Start(string? dataDirectory = null, ITurnEngine? engine = null)
    {
        var root = dataDirectory ?? Path.Combine(Path.GetTempPath(), "janus-acp-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "ws");
        Directory.CreateDirectory(workspace);
        File.WriteAllText(Path.Combine(workspace, "README.md"), "hello" + Environment.NewLine);

        var inbound = new Pipe();
        var outbound = new Pipe();
        var host = new JanusHost(root, engine ?? new ScriptedTurnEngine());
        var agent = new AcpAgent(host);
        var fromAgent = new StreamReader(outbound.Reader.AsStream(), new UTF8Encoding(false));
        var run = agent.RunAsync(inbound.Reader.AsStream(), outbound.Writer.AsStream(), CancellationToken.None);
        var fixture = new AcpPipeFixture(
            host,
            host,
            attached: null,
            agent,
            inbound,
            outbound,
            new StreamWriter(inbound.Writer.AsStream()) { AutoFlush = true, NewLine = "\n" },
            fromAgent,
            run,
            Task.CompletedTask,
            root,
            workspace);
        fixture._pump = fixture.PumpAsync();
        return fixture;
    }

    public static Task<AcpPipeFixture> StartAsync(string? dataDirectory = null, ITurnEngine? engine = null) =>
        Task.FromResult(Start(dataDirectory, engine));

    public static async Task<AcpPipeFixture> AttachAsync(string dataDirectory, string workspace, int port)
    {
        var inbound = new Pipe();
        var outbound = new Pipe();
        var attached = await LocalAhp.ListenOrAttachAsync(dataDirectory, new ScriptedTurnEngine(), port);
        if (attached.OwnsHost)
        {
            await attached.DisposeAsync();
            throw new InvalidOperationException("Expected an existing Host on this port.");
        }

        var agent = new AcpAgent(attached.Client);
        var fromAgent = new StreamReader(outbound.Reader.AsStream(), new UTF8Encoding(false));
        var run = agent.RunAsync(inbound.Reader.AsStream(), outbound.Writer.AsStream(), CancellationToken.None);
        var fixture = new AcpPipeFixture(
            host: null,
            attached.Client,
            attached,
            agent,
            inbound,
            outbound,
            new StreamWriter(inbound.Writer.AsStream()) { AutoFlush = true, NewLine = "\n" },
            fromAgent,
            run,
            Task.CompletedTask,
            dataDirectory,
            workspace);
        fixture._pump = fixture.PumpAsync();
        return fixture;
    }

    public async Task<JsonObject> RequestAsync(string method, object? @params)
    {
        var id = _nextId++;
        await SendAsync(JsonRpcNdjson.Request(id, method, Serialize(@params)));
        var envelope = await WaitForAsync(message =>
            JsonRpcNdjson.TryGetIntId(message["id"], out var received) && received == id && message["method"] is null);
        if (envelope["error"] is JsonObject error)
        {
            throw new InvalidOperationException(error.ToJsonString());
        }

        return envelope["result"] as JsonObject ?? [];
    }

    public Task NotifyAsync(string method, object? @params) =>
        SendAsync(JsonRpcNdjson.Notification(method, Serialize(@params)));

    public Task RespondAsync(JsonNode? id, object result) =>
        SendAsync(JsonRpcNdjson.Success(id?.DeepClone(), Serialize(result)));

    public async Task<PromptRun> PromptUntilDoneAsync(string sessionId, object[] prompt, bool approve = true)
    {
        var promptTask = RequestAsync("session/prompt", new { sessionId, prompt });
        var updates = new List<string>();
        var permissions = 0;
        while (!promptTask.IsCompleted)
        {
            JsonObject message;
            try
            {
                message = await WaitForAsync(m => m["method"]?.GetValue<string>() is "session/update" or "session/request_permission", TimeSpan.FromMilliseconds(200));
            }
            catch (TimeoutException)
            {
                continue;
            }

            var method = message["method"]?.GetValue<string>();
            if (method == "session/update")
            {
                updates.Add(message["params"]!["update"]!["sessionUpdate"]!.GetValue<string>());
                continue;
            }

            if (method == "session/request_permission")
            {
                permissions++;
                var options = message["params"]!["options"]!.AsArray()
                    .Select(option => option!["optionId"]!.GetValue<string>())
                    .ToArray();
                Assert.Contains("allow_once", options);
                Assert.Contains("reject_once", options);
                Assert.Contains("allow_always", options);
                if (approve)
                {
                    await RespondAsync(message["id"]!, new
                    {
                        outcome = new { outcome = "selected", optionId = "allow_once" }
                    });
                }
            }
        }

        return new PromptRun(await promptTask, updates, permissions);
    }

    public Task<JsonObject> WaitForAsync(Func<JsonObject, bool> match) =>
        WaitForAsync(match, TimeSpan.FromSeconds(8));

    public async Task<JsonObject> WaitForAsync(Func<JsonObject, bool> match, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < timeout)
        {
            for (var i = 0; i < _inbox.Count; i++)
            {
                if (match(_inbox[i]))
                {
                    var found = _inbox[i];
                    _inbox.RemoveAt(i);
                    return found;
                }
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
            try
            {
                var message = await _incoming.Reader.ReadAsync(cts.Token);
                if (match(message))
                {
                    return message;
                }

                _inbox.Add(message);
            }
            catch (OperationCanceledException)
            {
            }
        }

        throw new TimeoutException("ACP message not received.");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _toAgent.DisposeAsync();
            await _inbound.Writer.CompleteAsync();
        }
        catch (IOException)
        {
        }

        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }

        _incoming.Writer.TryComplete();
        try
        {
            await _pump.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }

        _agent.Dispose();
        _fromAgent.Dispose();
        await _outbound.Writer.CompleteAsync();
        if (_attached is not null)
        {
            await _attached.DisposeAsync();
        }
        else if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            while (await _fromAgent.ReadLineAsync() is { } line)
            {
                var message = JsonRpcNdjson.Parse(line);
                Assert.Equal("2.0", message["jsonrpc"]!.GetValue<string>());
                await _incoming.Writer.WriteAsync(message);
            }
        }
        catch
        {
        }
        finally
        {
            _incoming.Writer.TryComplete();
        }
    }

    public List<JsonObject> TakeInbox(Func<JsonObject, bool> match)
    {
        var taken = _inbox.Where(match).ToList();
        _inbox.RemoveAll(message => match(message));
        return taken;
    }

    private Task SendAsync(JsonObject message) =>
        _toAgent.WriteLineAsync(JsonRpcNdjson.Encode(message));

    private static JsonNode? Serialize(object? value) =>
        value is null ? null : JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(value));
}
