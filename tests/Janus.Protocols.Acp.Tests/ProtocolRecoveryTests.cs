using System.IO.Pipelines;
using System.Text.Json.Nodes;
using Janus.Protocols.Acp;
using Janus.Runtime;
using AhpAction = Janus.Ahp.Action;

namespace Janus.Protocols.Acp.Tests;

public sealed class ProtocolRecoveryTests
{
    private static async Task<string> Open(AcpPipeFixture pipe, string mode = "coding")
    {
        await pipe.RequestAsync("initialize",new { protocolVersion = 1 });
        var opened = await pipe.RequestAsync("session/new",new { cwd=pipe.Workspace,mode,mcpServers=Array.Empty<object>() });
        var modes = opened["modes"]!;
        Assert.Equal(mode,modes["currentModeId"]!.GetValue<string>());
        Assert.Equal(mode,Assert.Single(modes["availableModes"]!.AsArray())!["id"]!.GetValue<string>());
        return opened["sessionId"]!.GetValue<string>();
    }

    private static Task<JsonObject> Prompt(AcpPipeFixture pipe,string sessionId,string text) =>
        pipe.RequestAsync("session/prompt",new { sessionId,prompt=new[] { new { type="text",text } } });

    [Fact]
    public async Task ListMatchesTheNormalizedDirectoryOnly()
    {
        await using var pipe = AcpPipeFixture.Start();
        var id = await Open(pipe,"cowork");
        pipe.Host.CreateSession("Elsewhere",Directory.CreateDirectory(Path.Combine(pipe.Workspace,"nested")).FullName);
        var reply = await pipe.RequestAsync("session/list",new { cwd=Path.Combine(pipe.Workspace,".") + Path.DirectorySeparatorChar });
        Assert.Equal(id,Assert.Single(reply["sessions"]!.AsArray())!["sessionId"]!.GetValue<string>());
        var all = await pipe.RequestAsync("session/list",new { });
        Assert.Equal(2,all["sessions"]!.AsArray().Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipe.RequestAsync("session/list",new { cwd="relative" }));
    }

    [Theory]
    [InlineData("completed","end_turn")]
    [InlineData("aborted","cancelled")]
    [InlineData("failed",null)]
    public async Task SnapshotOnlyTerminalSettlesAnAlreadyBoundPrompt(string terminal,string? expected)
    {
        await using var pipe = AcpPipeFixture.Start();
        var id = await Open(pipe);
        var pending = Prompt(pipe,id,"edit readme");
        await pipe.WaitForAsync(m => m["method"]?.GetValue<string>() == "session/request_permission");
        var turn = pipe.Host.FindActiveTurn(id)!.Id;
        var end = terminal switch
        {
            "completed" => AhpAction.NewTurnCompleted(id,turn),
            "aborted" => AhpAction.NewTurnAborted(id,turn,"cancelled"),
            _ => AhpAction.NewTurnFailed(id,turn,"private")
        };
        var snapshot = Janus.Ahp.Reducer.reduce(pipe.Host.Snapshot,end).ResultValue;
        pipe.Resync(snapshot);
        pipe.Resync(snapshot);
        if (expected == null)
            Assert.DoesNotContain("private",(await Assert.ThrowsAsync<InvalidOperationException>(() => pending)).Message);
        else Assert.Equal(expected,(await pending)["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task LiveUpdatesCarryDeltasAndOneToolCreationPerTurn()
    {
        await using var pipe = AcpPipeFixture.Start(engine:new Updates());
        var id = await Open(pipe);
        for (var i=0; i<2; i++)
        {
            Assert.Equal("end_turn",(await Prompt(pipe,id,"stream"))["stopReason"]!.GetValue<string>());
            foreach (var kind in new[] { "agent_message_chunk", "agent_thought_chunk" })
                foreach (var chunk in new[] { "A"," ","B" })
                {
                    var next = await pipe.WaitForAsync(m => m["params"]?["update"]?["sessionUpdate"]?.GetValue<string>()==kind);
                    Assert.Equal(chunk,next["params"]!["update"]!["content"]!["text"]!.GetValue<string>());
                }
            foreach (var kind in new[] { "tool_call","tool_call_update" })
            {
                var next = await pipe.WaitForAsync(m => m["params"]?["update"]?["toolCallId"]?.GetValue<string>()=="cmd");
                Assert.Equal(kind,next["params"]!["update"]!["sessionUpdate"]!.GetValue<string>());
            }
        }
    }

    [Theory]
    [InlineData("Turn output budget reached (20 tokens).","max_tokens")]
    [InlineData("Turn exceeded max iterations (10).","max_turn_requests")]
    [InlineData("HTTP 500 private",null)]
    public async Task ProviderFailureIsAnErrorAndBudgetsUseDistinctStopReasons(string failure,string? reason)
    {
        await using var pipe = AcpPipeFixture.Start(engine:new Updates(failure));
        var result = Prompt(pipe,await Open(pipe),"test");
        if (reason == null)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => result);
            Assert.Contains("turn failed",error.Message);
            Assert.DoesNotContain("private",error.Message);
        }
        else Assert.Equal(reason,(await result)["stopReason"]!.GetValue<string>());
    }

    private sealed class Updates(string? failure=null) : ITurnEngine
    {
        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var (id,turn) = (request.SessionId,request.TurnId);
            if (failure != null)
            {
                yield return new TurnFailedEvent(id,turn,failure);
                yield break;
            }
            foreach (var text in new[] { "A","A","A ","A B" })
            {
                yield return new AgentMessageEvent(id,turn,"text",text);
                yield return new ReasoningEvent(id,turn,"thought",text);
            }
            yield return new CommandExecutionEvent(id,turn,"cmd","echo",CommandExecutionStatus.Running,"");
            yield return new CommandExecutionEvent(id,turn,"cmd","echo",CommandExecutionStatus.Completed,"ok");
            yield return new TurnCompletedEvent(id,turn);
        }
    }

    [Fact]
    public async Task CompletedPromptStillDrainsAlreadyBufferedNotifications()
    {
        var incoming = new Pipe();
        await using var client = new AcpClient(incoming.Reader.AsStream(), Stream.Null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var prompt = client.PromptAsync("t", "go", timeout.Token);
        var messages = new[]
        {
            JsonRpcNdjson.Notification("session/update",new JsonObject { ["text"]="one" }),
            JsonRpcNdjson.Notification("session/update",new JsonObject { ["text"]="two" }),
            JsonRpcNdjson.Success(1,new JsonObject { ["stopReason"]="end_turn" })
        };
        foreach (var message in messages)
            await incoming.Writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonRpcNdjson.Encode(message) + "\n"));
        await prompt;
        var chunks = new List<string>();
        Assert.True(await ExternalAcpTurnEngine.FinishPromptAsync(client, prompt,
            notice => chunks.Add(notice["params"]!["text"]!.GetValue<string>()), timeout.Token));
        Assert.Equal(["one","two"],chunks);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(999)]
    public async Task CancelPendingPermissionOrRejectIncompatibleVersion(int version)
    {
        var inbound = new Pipe();
        var outbound = new Pipe();
        await using var peer = new FakeAcpServer(outbound.Reader.AsStream(), inbound.Writer.AsStream(),version);
        var engine = new ExternalAcpTurnEngine(_ => Task.FromResult(new AcpClient(inbound.Reader.AsStream(),outbound.Writer.AsStream())));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<RuntimeEvent>();
        async Task Run()
        {
            await foreach (var ev in engine.RunAsync(new TurnRequest("t","u","", "go",new CodingLiteMode()),
                new ApprovalGate(),new SteerMailbox(),stop.Token))
            {
                events.Add(ev);
                if (ev is ApprovalRequestedEvent) stop.Cancel();
            }
        }
        if (version != 1)
        {
            await Assert.ThrowsAsync<InvalidDataException>(Run);
            Assert.False(peer.Opened);
            return;
        }
        await Run();
        Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.Single(events.OfType<TurnAbortedEvent>());
        Assert.Equal("cancelled",await peer.Outcome.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ExternalUsesOfferedIdAndAccumulatesChunksIncludingWhitespace()
    {
        var inbound = new Pipe();
        var outbound = new Pipe();
        await using var peer = new FakeAcpServer(outbound.Reader.AsStream(),inbound.Writer.AsStream());
        var engine = new ExternalAcpTurnEngine(_ => Task.FromResult(new AcpClient(inbound.Reader.AsStream(),outbound.Writer.AsStream())));
        await using var pipe = AcpPipeFixture.Start(engine:engine);
        var id = await Open(pipe,"external");
        var result = await pipe.PromptUntilDoneAsync(id,[new { type="text",text="go" }]);
        Assert.Equal("fixture-ok",peer.PermissionOption);
        Assert.Equal("end_turn",result.Result["stopReason"]!.GetValue<string>());
        var message = Assert.Single(pipe.Host.FindSession(id)!.Turns[0].Items.OfType<Janus.Ahp.Item.AgentMessage>());
        Assert.Equal("janus 0.6",message.text);
    }

    [Fact]
    public void MissingOrBroaderExternalOptionsAreNeverSelected()
    {
        var offered = JsonNode.Parse("""[{"optionId":"always","kind":"allow_always"},{"optionId":"no","kind":"reject_once"}]""")!.AsArray();
        JsonNode Outcome(JsonArray? choices, ApprovalDecision decision) =>
            ExternalAcpTurnEngine.PermissionResponse(choices,decision)["outcome"]!;
        Assert.Equal("no", Outcome(offered,ApprovalDecision.Decline)["optionId"]!.GetValue<string>());
        Assert.Equal("cancelled",Outcome(offered,ApprovalDecision.Accept)["outcome"]!.GetValue<string>());
        Assert.Equal("cancelled",Outcome(null,ApprovalDecision.Accept)["outcome"]!.GetValue<string>());
    }
}
