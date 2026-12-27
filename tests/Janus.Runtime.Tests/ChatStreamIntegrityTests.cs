using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

/// <summary>Real OpenAI + MEAI parser, Turn loop, approval gate and workspace writes. Only HTTP is scripted.</summary>
public sealed class ChatStreamIntegrityTests(Xunit.Abstractions.ITestOutputHelper log) : IDisposable
{
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("janus-batch-");
    private readonly List<RuntimeEvent> _events = [];
    private readonly Replies _http = new();
    private readonly TaskCompletionSource _visible = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class ManualClock : TimeProvider
    {
        internal long Now;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => 1000;
    }
    private readonly ManualClock _clock = new();
    private const string Done = "data: [DONE]\n\n";
    private static string Frame(object delta, string? reason = null) => "data: " + JsonSerializer.Serialize(new
    {
        id = "c", @object = "chat.completion.chunk", created = 1, model = "fixture",
        choices = new[] { new { index = 0, delta, finish_reason = reason } }
    }) + "\n\n";
    private static string Text(string value = "ok") => Frame(new { role = "assistant", content = value }, "stop") + Done;
    private static string Call(int index, bool complete = true)
    {
        var args = JsonSerializer.Serialize(new { path = $"file{index}", contents = $"value{index}" });
        return Frame(new
        {
            tool_calls = new[] { new { index, id = $"w{index}", type = "function",
                function = new { name = "WriteFile", arguments = args[..9] } } }
        }) + Frame(new { tool_calls = new[] { new { index, function = new { arguments = complete ? args[9..] : args[9..^2] } } } });
    }

    private static string Partial => Frame(new { role = "assistant", content = "discard-me" }) + Call(0) + Call(1, false);
    private const string Usage = """
        data: {"id":"c","object":"chat.completion.chunk","created":1,"model":"fixture","choices":[],"usage":{"prompt_tokens":11,"completion_tokens":7,"total_tokens":18}}


        """;

    public void Dispose()
    {
        _http.Dispose();
        _workspace.Delete(true);
    }

    private async Task RunAsync(string? thinking, string provider = "opencode-go", bool cancelRetry = false, int budget = 0,
        IMcpClient? mcp = null, bool bareSdk = false, TimeProvider? clock = null, int resultBytes = 1, SteerMailbox? steering = null)
    {
        var pilot = ProviderPilots.All.SingleOrDefault(p => p.Id == provider);
        var model = pilot != null ? new ModelSettings("fixture", pilot.Model, pilot.BaseUrl, provider) { IsPilot = true }
            : provider == "m3" ? new ModelSettings("fixture", ChatClientFactory.MiniMaxModel, ChatClientFactory.MiniMaxBaseUrl, "minimax")
            : new ModelSettings("fixture", "other", "https://example.test/v1", "custom");
        var caps = ModelCapabilityRegistry.Resolve(model.ProviderId, model.Model, null, model.BaseUrl);
        var options = thinking == null ? null : new ModelOptions(thinking);
        using var http = pilot == null ? new HttpClient(_http) : PilotTransport.CreateClient(_http);
        using var client = bareSdk
            ? new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential("fixture"), new OpenAI.OpenAIClientOptions
            {
                Endpoint = new Uri("https://example.test/v1"),
                Transport = new System.ClientModel.Primitives.HttpClientPipelineTransport(http)
            }).GetChatClient("fixture").AsIChatClient()
            : ChatClientFactory.CreateChatClient(model, "t", ModelCapabilityRegistry.ResolveEffective(options, caps), http);
        // A one-byte result limit makes every invocation (including errors) emit a result trace.
        await using var engine = new CodingLiteTurnEngine(client,
            harness: new HarnessRuntimeSettings(steering==null ? 5 : 6, null, null, MaxTurnOutputTokens: budget),
            tools: WorkspaceToolLimits.Default with { ResultBytes = resultBytes });
        var request = new TurnRequest("t", "u", _workspace.FullName, "edit", new CodingLiteMode(),
            Model: model, ModelOptions: options, ModelCapabilities: caps, ExtraMcp: mcp == null ? null : [mcp])
            { Clock = clock ?? TimeProvider.System };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var gate = new ApprovalGate();
        await foreach (var ev in engine.RunAsync(request, gate, steering ?? new SteerMailbox(), timeout.Token))
        {
            _events.Add(ev);
            if (ev is AgentMessageEvent { Text: "visible" }) _visible.TrySetResult();
            if (ev is ApprovalRequestedEvent approval)
            {
                Assert.True(approval.Kind == ApprovalKind.WriteFile || steering!=null && approval.Kind==ApprovalKind.RunCommand || mcp != null && approval.Kind == ApprovalKind.McpTool);
                Assert.True(gate.TryResolve(approval.ApprovalId, true));
            }
            if (cancelRetry && ev is ModelAttemptEvent { Name: "Retry" }) timeout.Cancel();
        }
    }

    private void AssertDispatches(int count)
    {
        Assert.Equal(count, _events.OfType<ApprovalRequestedEvent>().Count());
        Assert.Equal(count, _events.OfType<ToolCallEvent>().Count(e => e.Server == "janus.tools" && e.Name == "WriteFile"));
        Assert.Equal(count, _events.OfType<FileChangeEvent>().Count(e => e.Status == FileChangeStatus.Applied));
        Assert.Equal(count, _workspace.GetFiles().Length);
        for (int i = 0; i < count; i++)
            Assert.Equal($"value{i}", File.ReadAllText(Path.Combine(_workspace.FullName, $"file{i}")));
    }

    [Fact]
    public async Task IncompleteCheckContractRejectsWholeBatchBeforeAnySideEffects()
    {
        var args=new { executable="dotnet",arguments=new[]{"--version"},checkId="sdk",expectedChecks=1 };
        _http.Add(Call(0)+Frame(new { tool_calls=new[]{new {index=1,id="check",type="function",
            function=new { name="RunProcess",arguments=JsonSerializer.Serialize(args) }}}},"tool_calls")+Done);
        _http.Add(Text("全部测试通过。"));
        await RunAsync(null,resultBytes:512);
        AssertDispatches(0);
        Assert.DoesNotContain(_events,e=>e is CommandExecutionEvent);
        Assert.Contains("scope",_http.Requests[1]["messages"]!.AsArray().Last()!["content"]!.ToString());
        var reply=_events.OfType<AgentMessageEvent>().Last().Text;
        Assert.DoesNotContain("全部测试通过",reply);
        Assert.Contains("参数错误",reply);
        Assert.Contains("未核实",reply);
    }

    [Fact]
    public async Task InvalidDesktopTargetAndFrameworkRejectTheBatchBeforeAdjacentWrites()
    {
        string Check(string name,object args) => Call(0)+Frame(new { tool_calls=new[] {
            new {index=1,id="check",type="function",function=new { name,arguments=JsonSerializer.Serialize(args) }}
        }},"tool_calls")+Done;
        _http.Add(Check("CaptureAvalonia",new { project="Example.csproj",framework="net11.0",avaloniaVersion="12.1.6",
            appType="Sample.App",windowType="Sample.Window",target="not/unique",visualCheck="layout",scope="large",
            purpose="fully visible",checkPaths=new[]{"src"} }));
        _http.Add(Check("RunAvaloniaCheck",new { project="Example.csproj",framework="net7.0",avaloniaVersion="12.1.6",
            checkId="ui",scope="large",expectedChecks=1,body="Check(\"visible\",true);",checkPaths=new[]{"src"} }));
        _http.Add(Text("done"));
        await RunAsync(null,resultBytes:512);
        AssertDispatches(0);
        Assert.DoesNotContain(_events,e=>e is CommandExecutionEvent);
        Assert.Contains("target:",_http.Requests[1]["messages"]!.AsArray().Last()!["content"]!.ToString());
        Assert.Contains("framework:",_http.Requests[2]["messages"]!.AsArray().Last()!["content"]!.ToString());
    }

    [Fact]
    public async Task InvalidBuildOptionsRepairInBandBeforeAdjacentWriteAndExposeTheRealModes()
    {
        var args=new { executable="dotnet",arguments=new[]{"build","App.csproj"},build=true,
            checkId="compile",scope="debug",checkPaths=new[]{"src"},expectedChecks=1 };
        string Bad() => Frame(new { tool_calls=new[]{new {index=1,id="build",type="function",
            function=new { name="RunProcess",arguments=JsonSerializer.Serialize(args) }}}},"tool_calls")+Done;
        _http.Add(Call(0)+Bad());
        _http.Add(Call(0)+Bad());
        _http.Add(Call(0)+Frame(new {},"tool_calls")+Done);
        _http.Add(Text("done"));
        await RunAsync(null,resultBytes:512);
        AssertDispatches(1);
        Assert.DoesNotContain(_events,e=>e is CommandExecutionEvent or ToolCallEvent { Name:"Verification" });
        var tools=_http.Requests[0]["tools"]!.AsArray().Select(t=>t!["function"]!).ToDictionary(t=>t["name"]!.ToString());
        Assert.Contains("expectedChecks",tools["RunProcess"]["parameters"]!["properties"]!["build"]!["description"]!.ToString());
        Assert.DoesNotContain("body",tools["RunAvaloniaCheck"]["parameters"]!["required"]!.AsArray().Select(r=>r!.ToString()));
        Assert.Contains("inspect=false",tools["CaptureAvalonia"]["description"]!.ToString());
        var definitions=_http.Requests[0]["tools"]!.ToJsonString();
        var instructions=_http.Requests[0]["messages"]!.AsArray().First()!;
        log.WriteLine($"Wire JSON: tools={Encoding.UTF8.GetByteCount(definitions)}B; first {instructions["role"]} message={Encoding.UTF8.GetByteCount(instructions.ToJsonString())}B");
        Assert.Equal(definitions,_http.Requests[1]["tools"]!.ToJsonString());
        Assert.Equal(instructions.ToJsonString(),_http.Requests[1]["messages"]![0]!.ToJsonString());
        string Error(int i)=>_http.Requests[i]["messages"]!.AsArray().Last(r=>r!["role"]!.ToString()=="tool")!["content"]!.ToString();
        Assert.Contains("omit expectedChecks",Error(1));
        Assert.Contains("Repeated",Error(2));
        Assert.Contains("\"build\":true",Error(2));
    }

    [Fact]
    public async Task StreamCountsWireFramesWithoutPublishingPrivateContentOrKeepalives()
    {
        _http.Add(": ping\n\n" + Frame(new { role = "assistant" }) +
            Frame(new { reasoning_content = "private-marker" }) + Text());
        await RunAsync("high");
        var first = _events.OfType<ModelAttemptEvent>().First(e => e.Name == "Streaming");
        Assert.Equal(1, first.Frames);
        Assert.Equal(0, first.Updates);
        var last = _events.OfType<ModelAttemptEvent>().Last();
        Assert.Contains("3 帧", last.Summary);
        Assert.DoesNotContain("private-marker", string.Join("\n", _events));
        Assert.Null(last.Output);
    }

    [Fact]
    public async Task TransportClockSeparatesKeepaliveSplitFramesAndSdkTextWithNoRealWait()
    {
        var head = Frame(new { role="assistant" });
        var content = Frame(new { content="hello" });
        var tail = Frame(new {}, "stop") + Usage + Done;
        var parts = new[] { head, ": ping\n\n", content[..17], content[17..], tail };
        var times = new long[] { 910,23000,50000,98551,112611 };
        var wire = _http.Add(string.Concat(parts));
        wire.ReadSize = index =>
        {
            if (index >= parts.Length) return 1;
            _clock.Now = times[index];
            return Encoding.UTF8.GetByteCount(parts[index]);
        };
        await RunAsync(null,clock:_clock);
        var events = _events.OfType<ModelAttemptEvent>().ToArray();
        Assert.Single(events.Select(e=>e.ItemId).Distinct());
        var end = JsonSerializer.SerializeToElement(events[^1]);
        Assert.True(end.TryGetProperty("Body",out var body),end.ToString());
        Assert.Equal(Encoding.UTF8.GetByteCount(string.Concat(parts)),body.GetProperty("Count").GetInt64());
        Assert.Equal(910,body.GetProperty("FirstMs").GetInt64());
        Assert.Equal(48551,body.GetProperty("MaxGapMs").GetInt64());
        Assert.Equal(112611,body.GetProperty("LastMs").GetInt64());
        Assert.Equal(4,end.GetProperty("Sse").GetProperty("Count").GetInt64());
        Assert.Equal(97641,end.GetProperty("Sse").GetProperty("MaxGapMs").GetInt64());
        Assert.Equal(events[^1].Updates,end.GetProperty("Sdk").GetProperty("Count").GetInt32());
        Assert.Equal(events[^1].Updates,end.GetProperty("Consumed").GetProperty("Count").GetInt32());
        Assert.Equal(910,end.GetProperty("Consumed").GetProperty("FirstMs").GetInt64());
        Assert.Equal(1,end.GetProperty("Text").GetProperty("Count").GetInt64());
        Assert.Equal(98551,end.GetProperty("Text").GetProperty("FirstMs").GetInt64());
        Assert.Equal(98551,end.GetProperty("PublishedMs").GetInt64());
        Assert.Equal(14060,end.GetProperty("TextTailMs").GetInt64());
        Assert.Equal(7,events[^1].Output);
        Assert.Equal(7,Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
        foreach (long tick in new long[] { 23000,50000 })
        {
            var partial = events.Last(e=>e.ElapsedMs==tick);
            Assert.Equal(1,partial.Frames);
            Assert.Equal(0,JsonSerializer.SerializeToElement(partial).GetProperty("Text").GetProperty("Count").GetInt64());
            Assert.Null(partial.Output);
        }
        Assert.Single(_http.Requests);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Fact]
    public async Task EmptyAndKeepaliveOnlyAttemptsStaySeparateAcrossRetryAndConcurrentTurns()
    {
        using var other = new ChatStreamIntegrityTests(log);
        _http.Add("");
        _http.Add(": ping\n\n"+Done);
        _http.Add(Text("recovered"));
        other._http.Add(Text("different length"));
        await Task.WhenAll(RunAsync(null),other.RunAsync(null));
        var snapshots = _events.OfType<ModelAttemptEvent>().GroupBy(t=>t.Attempt)
            .Select(g=>JsonSerializer.SerializeToElement(g.Last())).ToArray();
        Assert.Equal(3,snapshots.Length);
        Assert.Equal(new long[]{0,8+Done.Length,Text("recovered").Length},
            snapshots.Select(s=>s.GetProperty("Body").GetProperty("Count").GetInt64()));
        Assert.Equal(new long[]{0,0,1},snapshots.Select(s=>s.GetProperty("Sse").GetProperty("Count").GetInt64()));
        Assert.Equal(Text("different length").Length,JsonSerializer.SerializeToElement(other._events.OfType<ModelAttemptEvent>().Last())
            .GetProperty("Body").GetProperty("Count").GetInt64());
        AssertDispatches(0);
    }

    [Theory]
    [InlineData(null, "eof")]
    [InlineData("high", "eof")]
    [InlineData(null, "done")]
    [InlineData("high", "done")]
    [InlineData(null, "exception")]
    [InlineData("high", "exception")]
    public async Task InterruptedBatchIsRetractedAndRetriedWithoutDispatch(string? level, string end)
    {
        var partial = _http.Add(Partial + (end == "done" ? Done : ""), failAtEnd: end == "exception");
        _http.Add(Text());
        await RunAsync(level);
        Assert.Equal(end == "exception", partial.FaultInjected);
        Assert.True(partial.Reads > 5);
        AssertDispatches(0);
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal(level == null ? "disabled" : "enabled", _http.Requests[0]["thinking"]!["type"]!.GetValue<string>());
        Assert.DoesNotContain("discard-me", _http.Requests[1].ToJsonString());
        Assert.DoesNotContain("file0", _http.Requests[1].ToJsonString());
        Assert.Single(_events.OfType<ModelAttemptEvent>(), e => e.Name == "Retry" && e.DelayMs == 600);
        Assert.Equal("Recovered", _events.OfType<ModelAttemptEvent>().Last().Name);
        Assert.Contains(_events.OfType<AgentMessageEvent>(), e => e.Text == "discard-me");
        Assert.Contains(_events.OfType<AgentMessageEvent>(), e => e.Text == "");
        Assert.Equal("ok", _events.OfType<AgentMessageEvent>().Last().Text);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData(null, "length", true)]
    [InlineData("high", "length", true)]
    [InlineData(null, "length", false)]
    [InlineData("high", "length", false)]
    [InlineData(null, "content_filter", true)]
    [InlineData(null, "stop", true)]
    [InlineData(null, "tool_calls", true)]
    [InlineData("high", "tool_calls", true)]
    [InlineData(null, "tool_calls", false)]
    public async Task InvalidFinishOrBrokenArgumentsFailTheWholeResponse(string? level, string reason, bool tools)
    {
        var content = tools ? Partial : Frame(new { role = "assistant", content = "discard-me" });
        _http.Add(content + Frame(new { }, reason) + Usage + Done);
        _http.Add(Text("unexpected"));
        await RunAsync(level);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        var failed = Assert.IsType<TurnFailedEvent>(_events.Last());
        Assert.Contains("未完整", failed.Error);
        var attempt = _events.OfType<ModelAttemptEvent>().Last();
        Assert.Equal("Failed", attempt.Name);
        Assert.Equal(7, attempt.Output);
        Assert.Equal(7, Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
        Assert.Equal("", _events.OfType<AgentMessageEvent>().Last().Text);
    }

    [Theory]
    [InlineData(null, 1, true)]
    [InlineData("high", 1, true)]
    [InlineData(null, 2, true)]
    [InlineData("high", 2, true)]
    [InlineData(null, 2, false)]
    [InlineData("high", 2, false)]
    public async Task FragmentedBatchRunsOnceAndOnlyPrivateReplayReceivesReasoning(string? level, int count, bool done)
    {
        _http.Add(Frame(new { role = "assistant", reasoning_content = "private-marker" })
            + string.Concat(Enumerable.Range(0, count).Select(i => Call(i)))
            + Frame(new { }, "tool_calls") + Usage + (done ? Done : ""));
        _http.Add(Text());
        await RunAsync(level);
        AssertDispatches(count);
        Assert.Equal(2, _http.Requests.Count);
        var followup = _http.Requests.Last()["messages"]!.AsArray();
        Assert.Equal(count, followup.Count(m => m!["role"]!.GetValue<string>() == "tool"));
        var assistant = Assert.Single(followup, m => m!["role"]!.GetValue<string>() == "assistant");
        Assert.Equal(level == null ? null : "private-marker", assistant!["reasoning_content"]?.GetValue<string>());
        Assert.DoesNotContain(_events, e => e.ToString()!.Contains("private-marker"));
        Assert.DoesNotContain(_events.OfType<ModelAttemptEvent>(), e => e.Name == "Retry");
        Assert.Equal(7, _events.OfType<TurnUsageEvent>().Last().OutputTokens);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("high")]
    public async Task LocalProgressPairDoesNotBorrowThePreviousCallsReasoning(string? level)
    {
        // The 1 B result limit forces the request-only TaskList pair.
        _http.Add(Frame(new { role = "assistant", reasoning_content = "private-marker" })
            + Frame(new
            {
                tool_calls = new[] { new { index = 0, id = "board", type = "function",
                    function = new { name = "UpdatePlan", arguments = JsonSerializer.Serialize(new { title = "scope", steps = "- [x] done" }) } } }
            }, "tool_calls") + Done);
        _http.Add(Text());
        await RunAsync(level, "deepseek");
        Assert.IsType<TurnCompletedEvent>(_events.Last());
        Assert.Equal(2, _http.Requests.Count);
        var rows = _http.Requests.Last()["messages"]!.AsArray().TakeLast(4).ToArray();
        Assert.Equal(["assistant", "tool", "assistant", "tool"], rows.Select(r => r!["role"]!.GetValue<string>()));
        Assert.Equal(level == null ? null : "private-marker", rows[0]!["reasoning_content"]?.GetValue<string>());
        Assert.Equal("board", rows[1]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal(level == null ? null : "", rows[2]!["reasoning_content"]?.GetValue<string>());
        var call = rows[2]!["tool_calls"]![0]!;
        Assert.Equal("TaskList", call["function"]!["name"]!.GetValue<string>());
        Assert.Equal(call["id"]!.GetValue<string>(), rows[3]!["tool_call_id"]!.GetValue<string>());
        Assert.Contains("Current Task Board", rows[3]!["content"]!.GetValue<string>());
        Assert.DoesNotContain(_events, e => e is ToolCallEvent { Name: "TaskList" } || e.ToString()!.Contains("private-marker"));
    }

    [Theory]
    [InlineData("deepseek", null)]
    [InlineData("deepseek", "high")]
    [InlineData("m3", null)]
    [InlineData("m3", "high")]
    [InlineData("custom", null)]
    [InlineData("openai", null)]
    public async Task AllCompatibleRoutesRequireSemanticCompletion(string provider, string? level)
    {
        _http.Add(Partial);
        _http.Add(Frame(new { role = "assistant", content = "正常" }, "stop"));
        await RunAsync(level, provider);
        AssertDispatches(0);
        Assert.Equal(2, _http.Requests.Count);
        Assert.Single(_events.OfType<ModelAttemptEvent>(), e => e.Name == "Retry");
        Assert.Equal("Recovered", _events.OfType<ModelAttemptEvent>().Last().Name);
        Assert.Equal("正常", _events.OfType<AgentMessageEvent>().Last().Text);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("high", false)]
    [InlineData(null, true)]
    [InlineData("high", true)]
    public async Task RepeatedInterruptionsRespectRetryLimitAndCancellation(string? level, bool cancel)
    {
        _http.Add(Partial);
        _http.Add(Partial + Done);
        _http.Add(Partial);
        await RunAsync(level, cancelRetry: cancel);
        AssertDispatches(0);
        Assert.Equal(cancel ? 1 : 3, _http.Requests.Count);
        var attempts = _events.OfType<ModelAttemptEvent>().ToArray();
        Assert.Equal(cancel ? [600] : new int?[] { 600, 1500 }, attempts.Where(a => a.Name == "Retry").Select(a => a.DelayMs));
        Assert.Equal(cancel ? "Cancelled" : "Exhausted", attempts.Last().Name);
        Assert.Equal(1, attempts.Last().HttpAttempts);
        Assert.Equal("", _events.OfType<AgentMessageEvent>().Last().Text);
        if (cancel) Assert.IsType<TurnAbortedEvent>(_events.Last());
        else Assert.Contains("重试耗尽", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
    }

    [Theory]
    [InlineData("aborted")]
    [InlineData("insufficient_system_resource")]
    public async Task RecoverableProviderInterruptionCannotExecuteOrReplayThePartialBatch(string reason)
    {
        _http.Add(Frame(new { role = "assistant", reasoning_content = "failed-thought" }) + Partial + Frame(new { }, reason) + Done);
        _http.Add(Call(0) + Call(1) + Frame(new { }, "tool_calls") + Done);
        _http.Add(Text());
        await RunAsync("high", "deepseek");
        AssertDispatches(2);
        Assert.Equal(3, _http.Requests.Count);
        Assert.DoesNotContain(_http.Requests, r => r.ToJsonString().Contains("failed-thought"));
        Assert.Single(_events.OfType<ModelAttemptEvent>(), e => e.Name == "Retry");
        Assert.Single(_events.OfType<ModelAttemptEvent>(), e => e.Name == "Recovered");
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(23)]
    public async Task InterruptedAttemptChargesReportedUsageBeforeRetryAndBeforeTools(int budget)
    {
        _http.Add(Partial + Usage + Done);
        _http.Add(Call(0) + Frame(new { }, "tool_calls") + Usage + Done);
        _http.Add(Text());
        await RunAsync(null, budget: budget);
        AssertDispatches(budget > 14 ? 1 : 0);
        Assert.Equal(budget == 7 ? 1 : budget == 14 ? 2 : 3, _http.Requests.Count);
        var attempts = _events.OfType<ModelAttemptEvent>().ToArray();
        Assert.Equal(7, attempts.Last(e => e.Step == 1 && e.Attempt == 1).Output);
        Assert.Equal(budget == 7 ? 7 : 14, _events.OfType<TurnUsageEvent>().Last().OutputTokens);
        for (var i = 0; i < _http.Requests.Count; i++)
        {
            var body = _http.Requests[i];
            Assert.Equal(budget - 7 * i, (body["max_tokens"] ?? body["max_completion_tokens"])!.GetValue<int>());
        }
        if (budget <= 14) Assert.Contains("budget", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
        else Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData("other-choice")]
    [InlineData("two-choices")]
    [InlineData("other-id")]
    [InlineData("legacy")]
    [InlineData("legacy-fragment")]
    [InlineData("error")]
    [InlineData("error-after-finish")]
    [InlineData("refusal")]
    public async Task AnotherCompletionOrHiddenErrorCannotCompleteAPartialBatch(string fault)
    {
        var finish = Frame(new { }, "tool_calls");
        const string error = "data: {\"error\":{\"message\":\"private-marker\",\"type\":\"server_error\"}}\n\n";
        var last = fault switch
        {
            "other-choice" => finish.Replace("\"index\":0", "\"index\":1"),
            "two-choices" => finish.Replace("]}", ",{\"index\":1,\"delta\":{\"content\":\"other\"},\"finish_reason\":\"length\"}]}"),
            "other-id" => finish.Replace("\"id\":\"c\"", "\"id\":\"other\""),
            "legacy" => Frame(new { function_call = new { name = "WriteFile", arguments = "{" } }) + finish,
            "legacy-fragment" => Frame(new { function_call = new { arguments = "{" } }) + finish,
            "error" => error + finish,
            "error-after-finish" => finish + error,
            _ => Frame(new { refusal = "private-marker" }) + finish
        };
        _http.Add(Call(0) + last + Usage + Done);
        _http.Add(Text("unexpected"));
        await RunAsync(null);
        AssertDispatches(0);
        Assert.DoesNotContain(_events, e => e.ToString()!.Contains("private-marker"));
        Assert.Single(_http.Requests);
        Assert.Equal("Failed", _events.OfType<ModelAttemptEvent>().Last().Name);
        Assert.Contains("未完整", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
    }

    [Theory]
    [InlineData("MultiEditFile", """{"path":"file1","edits":[null]}""")]
    [InlineData("MultiEditFile", """{"path":"file1","edits":[{"newText":"two"}]}""")]
    [InlineData("mcp_check", """{"n":[2]}""")]
    [InlineData("mcp_check", """{"n":1,"members":[{"id":true}]}""")]
    [InlineData("mcp_check", """{"n":1,"members":[{}]}""")]
    public async Task EveryCallMustBindBeforeAnyToolStarts(string name, string arguments)
    {
        var mcp = new TypedMcp();
        _http.Add(Call(0) + Frame(new
        {
            tool_calls = new[] { new { index = 1, id = "next", type = "function", function = new { name, arguments } } }
        }, "tool_calls") + Done);
        await RunAsync(null, mcp: mcp);
        Assert.Contains(_http.Requests[0]["tools"]!.AsArray(), t => t!["function"]!["name"]!.GetValue<string>() == name);
        AssertDispatches(0);
        Assert.Equal(0, mcp.Calls);
        Assert.Single(_http.Requests);
        Assert.Contains("未完整", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
    }

    private sealed class TypedMcp : IMcpClient
    {
        public int Calls;
        public string ServerName => "env";
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<McpTool>>([new("check", "Test schema", JsonSerializer.Deserialize<JsonElement>("""
                {"type":"object","properties":{"n":{"type":"integer"},"members":{"type":"array","items":{
                 "type":"object","properties":{"id":{"type":"string"}},"required":["id"]}}},"required":["n"]}
                """))]);
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken token)
        {
            Calls++;
            return Task.FromResult("called");
        }
    }

    [Fact]
    public async Task TextIsVisibleBeforeTheNextNetworkFrame()
    {
        var first = Frame(new { role = "assistant", content = "visible" });
        var stream = _http.Add(first + Frame(new { content = " now" }, "stop"));
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.BlockAfter = (Encoding.UTF8.GetByteCount(first), resume.Task);
        var run = RunAsync(null);
        try
        {
            await _visible.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.False(run.IsCompleted);
        }
        finally { resume.TrySetResult(); }
        await run;
        Assert.Equal("visible now", _events.OfType<AgentMessageEvent>().Last().Text);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData("m3", "high")]
    [InlineData("deepseek", "high")]
    [InlineData("opencode-go", null)]
    [InlineData("openai", null)]
    public async Task RealisticProviderFramesStreamWithoutProjectingPrivateFields(string provider, string? level)
    {
        var head = provider == "m3"
            ? Frame(new { role = "assistant", name = "MiniMax AI", audio_content = "", reasoning_content = "private-marker" })
            : Frame(new { role = "assistant", content = "", reasoning_content = "private-marker" });
        const string usage = """
            "usage":{"prompt_tokens":11,"completion_tokens":7,"total_tokens":18,"completion_tokens_details":{"reasoning_tokens":3}}
            """;
        var last = Frame(new { }, "stop");
        var completion = provider switch
        {
            "m3" => last.Replace("]}", "]," + usage + ",\"base_resp\":{\"status_code\":0,\"status_msg\":\"\"}}"),
            "deepseek" => last.Replace("]}", "]," + usage + "}"),
            _ => last + Usage
        };
        _http.Add(":keep-alive\r\n\r\n" + head + Frame(new { content = "answer" }) + completion + Done);
        await RunAsync(level, provider);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.Equal("answer", _events.OfType<AgentMessageEvent>().Last().Text);
        Assert.Equal(7, Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
        Assert.DoesNotContain(_events, e => e.ToString()!.Contains("private-marker"));
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Fact]
    public async Task ValidNestedLocalAndMcpArgumentsStillRun()
    {
        var mcp = new TypedMcp();
        static string Next(int index, string name, object arguments) => Frame(new
        {
            tool_calls = new[] { new { index, id = "call" + index, type = "function",
                function = new { name, arguments = JsonSerializer.Serialize(arguments) } } }
        });
        _http.Add(Call(0) + Next(1, "MultiEditFile", new { path = "file0",
            edits = new[] { new { oldText = "value0", newText = "edited" } } })
            + Next(2, "mcp_check", new { n = 1, members = new[] { new { id = "id" } } })
            + Frame(new { }, "tool_calls") + Done);
        _http.Add(Text());
        await RunAsync(null, mcp: mcp);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal(3, _events.OfType<ApprovalRequestedEvent>().Count());
        Assert.Equal("edited", File.ReadAllText(Path.Combine(_workspace.FullName, "file0")));
        Assert.Equal(1, mcp.Calls);
    }

    [Fact]
    public async Task InterleavedIndicesAreDispatchedInDeclaredOrder()
    {
        _http.Add(Call(1) + Call(0) + Frame(new { }, "tool_calls") + Done);
        _http.Add(Text());
        await RunAsync(null);
        AssertDispatches(2);
        Assert.Equal(["file0", "file1"], _events.OfType<FileChangeEvent>().Select(e => e.Path));
        Assert.Equal(2, _http.Requests.Count);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData("aborted", true)]
    [InlineData("insufficient_system_resource", false)]
    public async Task NonStandardFinishStillChargesItsUsageBeforeRetry(string reason, bool sameFrame)
    {
        var end = Frame(new { }, reason);
        var report = sameFrame
            ? end.Replace("]}", "],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":7,\"total_tokens\":18}}")
            : end + Usage;
        _http.Add(Partial + report + Done);
        _http.Add(Text("unexpected"));
        await RunAsync("high", "deepseek", budget: 7);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.Equal(7, Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
        Assert.Contains("budget", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("length")]
    [InlineData("aborted")]
    public async Task ARepeatedCumulativeUsageReportIsChargedOnlyOnce(string reason)
    {
        var finish = Frame(new { role = "assistant", content = "answer" }, reason);
        _http.Add(finish.Replace("]}", "],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":7,\"total_tokens\":18}}") + Usage + Done);
        _http.Add(Text());
        await RunAsync("high", budget: 10);
        AssertDispatches(0);
        Assert.Equal(7, _events.OfType<ModelAttemptEvent>().Last(a => a.Attempt == 1).Output);
        var settled = _events.OfType<TurnUsageEvent>().Last();
        Assert.Equal(11, settled.InputTokens);
        Assert.Equal(7, settled.OutputTokens);
        Assert.Equal(reason == "aborted" ? 2 : 1, _http.Requests.Count);
        if (reason == "length") Assert.IsType<TurnFailedEvent>(_events.Last());
        else Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData("tool_calls")]
    [InlineData("aborted")]
    public async Task AnEmptyUsageTailCannotResetTheBudgetBeforeDispatchOrRetry(string reason)
    {
        var finish = Frame(new { }, reason);
        var report = finish.Replace("]}", "],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":7,\"total_tokens\":18}}");
        _http.Add(Call(0) + report + Usage.Replace("\"completion_tokens\":7,\"total_tokens\":18", "\"completion_tokens\":0,\"total_tokens\":11") + Done);
        _http.Add(Text("unexpected"));
        await RunAsync("high", budget: 7);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        var settled = Assert.Single(_events.OfType<TurnUsageEvent>());
        Assert.Equal(11, settled.InputTokens);
        Assert.Equal(7, settled.OutputTokens);
        Assert.Contains("budget", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("content_filter")]
    [InlineData("unexpected-finish")]
    public async Task AFailedFinishPrecedesAnyLaterTransportFailure(string reason)
    {
        var wire = _http.Add(Partial + Frame(new { }, reason) + Usage, failAtEnd: true);
        _http.Add(Text("unexpected"));
        await RunAsync("high");
        Assert.True(wire.FaultInjected);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.Contains("未完整", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
        Assert.Equal("Failed", _events.OfType<ModelAttemptEvent>().Last().Name);
        Assert.Equal(7, Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
        Assert.Equal("", _events.OfType<AgentMessageEvent>().Last().Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInjectedSdkClientCannotAuthorizeAnUnfinishedBatch(bool malformedFinish)
    {
        var end = malformedFinish ? Frame(new { }, "tool_calls").Replace("\"index\":0", "\"index\":1") + Done : "";
        _http.Add(Frame(new { role = "assistant", reasoning_content = "private-marker" }) + Call(0) + end);
        _http.Add(Text());
        await RunAsync(null, "custom", bareSdk: true);
        AssertDispatches(0);
        Assert.DoesNotContain(_events, e => e.ToString()!.Contains("private-marker"));
        if (malformedFinish)
        {
            Assert.Single(_http.Requests);
            Assert.IsType<TurnFailedEvent>(_events.Last());
            return;
        }
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal("Recovered", _events.OfType<ModelAttemptEvent>().Last().Name);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Fact]
    public async Task PureFilterAnnotationsAfterStopStillAllowTheCompletedText()
    {
        var annotation = Frame(new { }).Replace("\"delta\":{}",
            "\"delta\":{},\"content_filter_results\":{\"violence\":{\"filtered\":false}},\"content_filter_offsets\":{\"check_offset\":2}");
        _http.Add(Frame(new { role = "assistant", content = "ok" }, "stop") + annotation + Usage + Done);
        await RunAsync(null, "custom");
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.Equal("ok", _events.OfType<AgentMessageEvent>().Last().Text);
        Assert.Equal(7, Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Theory]
    [InlineData("unknown-finish")]
    [InlineData("error-choice")]
    [InlineData("error-event")]
    [InlineData("invalid-role")]
    [InlineData("custom-tool")]
    [InlineData("missing-index")]
    [InlineData("string-index")]
    [InlineData("invalid-choice-index")]
    [InlineData("invalid-delta")]
    [InlineData("invalid-json")]
    [InlineData("non-string-content")]
    [InlineData("non-string-reasoning")]
    [InlineData("malformed-tool-list")]
    [InlineData("non-string-arguments")]
    [InlineData("non-string-name")]
    [InlineData("duplicate-argument")]
    [InlineData("extra-payload")]
    [InlineData("misplaced-root")]
    [InlineData("misplaced-choice")]
    [InlineData("misplaced-message")]
    [InlineData("misplaced-finish")]
    [InlineData("annotation-with-tools")]
    [InlineData("filtered-annotation")]
    public async Task UnsupportedOrAmbiguousFramesMustNotBeSilentlyFlattenedByTheSdk(string fault)
    {
        var finish = Frame(new { }, "tool_calls");
        var call = Call(0);
        const string hidden = """
            "tool_calls":[{"index":1,"id":"w1","function":{"name":"WriteFile","arguments":"{"}}],
            """;
        var body = fault switch
        {
            "misplaced-root" => call + finish.Replace("\"choices\":", hidden + "\"choices\":"),
            "misplaced-choice" => call + finish.Replace("\"delta\":", hidden + "\"delta\":"),
            "misplaced-message" => call + finish.Replace("\"choices\":", "\"message\":{" + hidden + "\"role\":\"assistant\"},\"choices\":"),
            "misplaced-finish" => call + Frame(new { finish_reason = "length" }) + finish,
            "annotation-with-tools" => call + finish + Frame(new { }).Replace("\"delta\":{}", "\"content_filter_results\":{},\"delta\":{" + hidden + "\"content\":\"\"}"),
            "filtered-annotation" => call + finish + Frame(new { }).Replace("\"delta\":{}", "\"delta\":{},\"content_filter_results\":{\"violence\":{\"filtered\":true}}"),
            "unknown-finish" => call + Frame(new { }, "private-marker"),
            "error-choice" => call + finish.Replace("\"delta\":{}", "\"delta\":{},\"error\":{\"message\":\"private-marker\"}"),
            "error-event" => call + "event: error\n" + finish,
            "invalid-role" => Frame(new { role = "user" }) + call + finish,
            "custom-tool" => call.Replace("\"type\":\"function\"", "\"type\":\"custom\"") + finish,
            "missing-index" => call.Replace("\"index\":0,\"id\":\"w0\"", "\"id\":\"w0\"") + finish,
            "string-index" => call + Call(1).Replace("\"index\":1", "\"index\":\"1\"") + finish,
            "invalid-choice-index" => call + finish.Replace("\"index\":0", "\"index\":true"),
            "invalid-delta" => call + Frame("private-marker") + finish,
            "invalid-json" => call + "data: {\"choices\":[\n\n" + finish,
            "non-string-content" => call + Frame(new { content = 42 }) + finish,
            "non-string-reasoning" => call + Frame(new { reasoning_content = new { text = "private-marker" } }) + finish,
            "malformed-tool-list" => call + Frame(new { tool_calls = new { index = 1 } }) + finish,
            "non-string-arguments" => call + Frame(new { tool_calls = new[] { new { index = 1, id = "w1",
                function = new { name = "WriteFile", arguments = new { path = "file1", contents = "private-marker" } } } } }) + finish,
            "non-string-name" => call + Frame(new { tool_calls = new[] { new { index = 1, id = "w1",
                function = new { name = 1, arguments = "{}" } } } }) + finish,
            "duplicate-argument" => Frame(new { tool_calls = new[] { new { index = 0, id = "w0", type = "function",
                function = new { name = "WriteFile", arguments = """{"path":"file0","contents":"private-marker","contents":"value0"}""" } } } }) + finish,
            _ => call + finish + Frame(new { reasoning_content = "private-marker" })
        };
        _http.Add(body + Usage + Done);
        _http.Add(Text("unexpected"));
        await RunAsync(null);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.DoesNotContain(_events, e => e.ToString()!.Contains("private-marker"));
        Assert.Contains("未完整", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
        Assert.Equal(7, Assert.Single(_events.OfType<TurnUsageEvent>()).OutputTokens);
    }

    [Fact]
    public async Task AProviderHttpFailureMustNotProjectRequestOrReasoningEchoes()
    {
        _http.Error = HttpStatusCode.BadRequest;
        await RunAsync(null, "custom");
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.Contains("400", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
        Assert.DoesNotContain(_events, ev => ev.ToString()!.Contains("private-marker"));
    }

    [Fact]
    public async Task TransportCancellationWithoutCallerCancellationRetries()
    {
        var input = _http.Add(Partial, failAtEnd: true);
        input.AbortRead = true;
        _http.Add(Text());
        await RunAsync("high");
        Assert.True(input.FaultInjected);
        AssertDispatches(0);
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal("Recovered", _events.OfType<ModelAttemptEvent>().Last().Name);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Fact]
    public async Task CompactionAndReusedCallIdsPreserveOnlyTheSurvivingMessagesPrivateReasoning()
    {
        var pilot = ProviderPilots.All.Single(p => p.Id == "deepseek");
        var model = new ModelSettings("fixture", pilot.Model, pilot.BaseUrl, pilot.Id) { IsPilot = true };
        var effective = ModelCapabilityRegistry.ResolveEffective(new ModelOptions("high"),
            ModelCapabilityRegistry.Resolve(pilot.Id, model.Model, null, model.BaseUrl));
        using var http = PilotTransport.CreateClient(_http);
        using var client = ChatClientFactory.CreateChatClient(model, "t", effective, http);
        List<ChatMessage> messages = [new(ChatRole.User, "discard"), new(ChatRole.User, "stay")];
        foreach (var tag in new[] { "first", "second", "plain" })
        {
            var tool = tag != "plain";
            _http.Add(Frame(new { role = "assistant", reasoning_content = tag })
                + (tool ? Call(0) + Frame(new { }, "tool_calls") + Done : Frame(new { content = "pa" }) + Text("rt")));
            var response = await client.GetStreamingResponseAsync(messages).ToChatResponseAsync();
            messages.AddRange(response.Messages);
            messages.Add(tool ? new ChatMessage(ChatRole.Tool, [new FunctionResultContent("w0", "ok")])
                : new ChatMessage(ChatRole.User, "continue"));
        }
        messages.RemoveAt(0);
        messages.Add(new ChatMessage(ChatRole.Assistant, "part"));
        _http.Add(Text());
        await client.GetStreamingResponseAsync(messages).ToChatResponseAsync();
        var assistants = _http.Requests.Last()["messages"]!.AsArray().Where(m => m!["role"]!.GetValue<string>() == "assistant");
        Assert.Equal(new string?[] { "first", "second", "plain", null },
            assistants.Select(m => m!["reasoning_content"]?.GetValue<string>()));
    }

    [Theory]
    [InlineData("no-name")]
    [InlineData("no-id")]
    [InlineData("duplicate")]
    [InlineData("missing-arguments")]
    [InlineData("null-arguments")]
    [InlineData("missing-required")]
    [InlineData("bad-type")]
    [InlineData("unknown")]
    [InlineData("conflicting-finish")]
    [InlineData("provider-error")]
    public async Task NothingRunsWhenSdkDropsOrMisrepresentsPartOfTheBatch(string fault)
    {
        var fragment = new
        {
            index = 1, id = fault switch { "no-id" => null, "duplicate" => "w0", _ => "w1" },
            type = "function",
            function = new
            {
                name = fault switch { "no-name" => null, "unknown" => "unknown_tool", _ => "WriteFile" },
                arguments = fault switch
                {
                    "missing-arguments" => null,
                    "null-arguments" => "null",
                    "missing-required" => """{"path":"file1"}""",
                    "bad-type" => """{"path":"file1","contents":["not text"]}""",
                    _ => """{"path":"file1","contents":"value1"}"""
                }
            }
        };
        _http.Add(Call(0) + Frame(new { tool_calls = new[] { fragment } })
            + Frame(new { }, fault == "provider-error" ? "private-marker" : "tool_calls")
            + (fault == "conflicting-finish" ? Frame(new { }, "length") : "") + Done);
        await RunAsync(null);
        AssertDispatches(0);
        Assert.Single(_http.Requests);
        Assert.DoesNotContain(_events, e => e.ToString()!.Contains("private-marker"));
        Assert.Contains("未完整", Assert.IsType<TurnFailedEvent>(_events.Last()).Error);
    }

    private static string Declaration(object payload, int index = 0) =>
        Frame(new { tool_calls = new[] { new { index, id="map", type="function",
            function=new { name="DeclareBehavior", arguments=JsonSerializer.Serialize(payload) } } } }) +
        Frame(new {}, "tool_calls") + Done;

    [Fact]
    public async Task DeclareBehaviorWireSchemaAndRepairUseTheSameContract()
    {
        _http.Add(Declaration(new { id="again", kind=42, behavior="PRIVATE-BAD", reason="unavailable" }));
        _http.Add(Declaration(new { id="again",kind="interaction",behavior="应答后再次输入生效",checkId="ui",scope="pointer",caseName="second" }));
        _http.Add(Text("done"));
        await RunAsync(null,resultBytes:512);
        var tool = _http.Requests[0]["tools"]!.AsArray().Select(t=>t!["function"]!)
            .Single(t=>t["name"]!.ToString()=="DeclareBehavior");
        var schema = tool["parameters"]!;
        var properties = schema["properties"]!;
        Assert.Equal(["behavior","id","kind"],schema["required"]!.AsArray().Select(x=>x!.ToString()).Order());
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(["build","startup","interaction","visual","other"],properties["kind"]!["enum"]!.AsArray().Select(x=>x!.ToString()));
        Assert.Equal(200,properties["behavior"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(64,properties["caseName"]!["maxLength"]!.GetValue<int>());
        Assert.Contains("literal",tool["description"]!.ToString());
        Assert.Contains("reason",tool["description"]!.ToString());
        Assert.Equal(3,_http.Requests.Count);
        var error = _http.Requests[1]["messages"]!.AsArray().Last(m=>m!["role"]!.ToString()=="tool")!["content"]!.ToString();
        Assert.StartsWith("kind:",error);
        Assert.Contains("interaction",error);
        Assert.Contains("Example",error);
        Assert.DoesNotContain("PRIVATE-BAD",error);
        Assert.DoesNotContain("PRIVATE-BAD",string.Join("\n",_events));
        var registration = Assert.Single(_events.OfType<ToolCallEvent>(),e=>e.Name=="Behavior");
        Assert.Equal("second",Acceptance.Read(registration.Arguments)!.CaseName);
        Assert.DoesNotContain(_events,e=>e is ToolCallEvent { Name:"Verification" });
        Assert.IsType<TurnCompletedEvent>(_events.Last());
    }

    [Fact]
    public async Task InvalidBehaviorDoesNotDispatchAnAdjacentWrite()
    {
        _http.Add(Call(0)+Declaration(new {id="a",kind="wrong",behavior="check",reason="missing"},1));
        _http.Add(Text("stopped"));
        await RunAsync(null,resultBytes:128);
        AssertDispatches(0);
        Assert.DoesNotContain(_events,e=>e is ToolCallEvent { Name:"Behavior" });
        Assert.Contains("kind:",_http.Requests[1].ToJsonString());
        Assert.Equal(2,_http.Requests[1]["messages"]!.AsArray().Count(m=>m!["role"]!.ToString()=="tool"));
    }

    private sealed class Replies : HttpMessageHandler
    {
        private readonly Queue<SegmentedStream> _responses = [];
        internal List<JsonObject> Requests { get; } = [];
        internal HttpStatusCode? Error { get; set; }
        internal SegmentedStream Add(string body, bool failAtEnd = false)
        {
            var stream = new SegmentedStream(Encoding.UTF8.GetBytes(body), failAtEnd);
            _responses.Enqueue(stream);
            return stream;
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!.AsObject());
            if (Error is { } code)
                return new HttpResponseMessage(code)
                {
                    ReasonPhrase = "private-marker",
                    Content = new StringContent("""{"error":{"message":"reasoning_content: private-marker"}}""",
                        Encoding.UTF8, "application/json")
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(_responses.Dequeue()) { Headers = { ContentType = new("text/event-stream") } }
            };
        }
    }

    // No seek, length or MemoryStream fast paths: every fragment and injected failure crosses Read/ReadAsync.
    private sealed class SegmentedStream(byte[] body, bool failAtEnd) : Stream
    {
        private int _offset;
        internal int Reads { get; private set; }
        internal bool FaultInjected { get; private set; }
        internal bool AbortRead { get; set; }
        internal Func<int,int>? ReadSize { get; set; }
        internal (int Offset, Task Resume)? BlockAfter { get; set; }
        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            Reads++;
            if (_offset == body.Length && failAtEnd)
            {
                FaultInjected = true;
                if (AbortRead) throw new OperationCanceledException("transport cancelled");
                throw new IOException("injected read failure");
            }
            var size = Math.Min(ReadSize?.Invoke(Reads-1) ?? 31, Math.Min(buffer.Length, body.Length - _offset));
            if (BlockAfter is { } block && _offset < block.Offset) size = Math.Min(size, block.Offset - _offset);
            body.AsSpan(_offset, size).CopyTo(buffer);
            _offset += size;
            return size;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (BlockAfter is { } block && _offset >= block.Offset) await block.Resume.WaitAsync(token);
            return Read(buffer.Span);
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CompleteArgumentsAreEarlierThanAuthorizedDispatch()
    {
        string[] blocks=[Call(0),":ping\n\n",Frame(new {},"tool_calls")+Done];
        var first=_http.Add(string.Concat(blocks));
        first.ReadSize=i=>{
            if (i>=blocks.Length) return 1;
            _clock.Now=new long[]{70,72000,80000}[i];
            return Encoding.UTF8.GetByteCount(blocks[i]);
        };
        _http.Add(Text("final"));
        await RunAsync(null,clock:_clock);
        AssertDispatches(1);
        var step=Assert.Single(_events.OfType<AttemptDetailEvent>(),e=>e.Snapshot.Step==1).Snapshot;
        var waiting=JsonSerializer.SerializeToElement(_events.OfType<ModelAttemptEvent>().Last(e=>e.ElapsedMs==72000));
        Assert.Equal(2,waiting.GetProperty("ArgumentDeltas").GetProperty("Count").GetInt64());
        Assert.Equal(70,waiting.GetProperty("ArgumentDeltas").GetProperty("LastMs").GetInt64());
        Assert.Equal(JsonValueKind.Null,waiting.GetProperty("ExecutableMs").ValueKind);
        Assert.Equal(70,step.ArgumentsMs);
        Assert.Equal(80000,step.ExecutableMs);
        Assert.Equal(80000,step.DispatchMs);
        Assert.Null(step.PublishedMs);
        Assert.Equal(0,step.Text?.Count);
        Assert.DoesNotContain("value0",JsonSerializer.Serialize(step));
        Assert.True(_events.OfType<ModelAttemptEvent>().Count()<18);
    }


    [Fact]
    public async Task LongStreamReorderAndSteerDeliverOneVerifiedReply()
    {
        var steering=new SteerMailbox();
        static string Op(int index,string id,string name,object arguments)=>Frame(new {
            tool_calls=new[]{new {index,id,type="function",function=new {name,arguments=JsonSerializer.Serialize(arguments)}}}
        });
        static string Finish()=>Frame(new {},"tool_calls")+Done;
        static string Verify(int index,string id)=>Op(index,id,"RunCommand",new {
            command=OperatingSystem.IsWindows()?"type metric":"cat metric",expectedStdout="17",
            checkId="evaluate",scope="local",checkPaths=new[]{"metric"}});
        var lead=Frame(new {role="assistant"});
        var first=_http.Add(lead+Op(0,"taskA","TaskCreate",new {id="alpha",label="read",note="retain"})+
            Op(1,"taskB","TaskCreate",new {id="beta",label="convert",blockedBy=new[]{"alpha"}})+
            Op(2,"seed","WriteFile",new {path="metric",contents="5"})+Verify(3,"first")+Finish());
        first.ReadSize=i=>{
            if (i==0) { _clock.Now=40; return Encoding.UTF8.GetByteCount(lead); }
            if (i==1) { _clock.Now=99000; steering.Post("keep","keep the nondefault mode"); }
            return 4096;
        };
        _http.Add(Frame(new {content="准备复测输出。"})+Op(0,"reorder","UpdatePlan",new {title="Check",steps="convert\nread"})+Finish());
        _http.Add(Frame(new {content="正在检查输出。"})+Op(0,"done","TaskUpdate",new {id="alpha",status="completed"})+Finish());
        _http.Add(Text("[输入](metric)\n保留非默认模式。\n全部通过。"));
        _http.Add(Op(0,"repair","WriteFile",new {path="metric",contents="17"})+Verify(1,"second")+
            Op(2,"complete","TaskUpdate",new {id="beta",status="completed"})+Finish());
        _http.Add(Text("交付非默认模式。"));
        await RunAsync(null,clock:_clock,resultBytes:16384,steering:steering);
        Assert.IsType<TurnCompletedEvent>(_events.Last());
        Assert.Equal(6,_http.Requests.Count);
        Assert.Contains("keep the nondefault mode",_http.Requests[1].ToJsonString());
        var board=_events.OfType<PlanUpdatedEvent>().Last().Steps;
        Assert.Equal(["beta","alpha"],board.Select(s=>s.Id));
        Assert.Equal("retain",board[1].Note);
        Assert.Equal(["alpha"],board[0].BlockedBy);
        Assert.All(board,x=>Assert.Equal(PlanStepStatus.Completed,x.Status));
        var stream=Assert.Single(_events.OfType<AttemptDetailEvent>(),a=>a.Snapshot.Step==1).Snapshot;
        Assert.Equal(98960,stream.Sse?.MaxGapMs);
        Assert.Equal(99000,stream.DispatchMs);
        Assert.Equal(4,_events.OfType<ApprovalRequestedEvent>().Count());
        var timing=Assert.Single(_events.OfType<ToolCallEvent>(),e=>e.Name=="Feedback");
        Assert.Contains("首次诊断 #1",timing.Output);
        Assert.Contains("首次运行验证 #5",timing.Output);
        var visible=_events.OfType<AgentMessageEvent>().ToArray();
        Assert.Equal(2,visible.Length);
        Assert.Equal("准备复测输出。",visible[0].Text);
        Assert.Contains("交付非默认模式",visible[1].Text);
        Assert.Contains("[输入](metric)",visible[1].Text);
        Assert.Contains("当前版本通过 1 项",visible[1].Text);
        Assert.DoesNotContain("全部通过",visible[1].Text);
    }

}
