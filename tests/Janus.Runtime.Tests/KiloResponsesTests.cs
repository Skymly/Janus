using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public sealed class KiloResponsesTests
{
    private const string Endpoint = "https://ai-gateway.kilo.ai/api/v1";
    private const string Astra = "openai/gpt-6.3-astra";
    private static readonly ModelSettings Model = new("fixture", Astra, Endpoint, "kilo-gateway");
    private static readonly EffectiveModelOptions High = new("high", 1050000, 128000, false, null,
        ThinkingWireKind.ReasoningEffort, FastWireKind.None);

    private sealed class Gateway : HttpMessageHandler
    {
        internal List<JsonNode> Requests { get; } = [];
        internal Queue<string> Streams { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("Bearer fixture", request.Headers.Authorization?.ToString());
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!);
            if (request.RequestUri!.AbsoluteUri == Endpoint + "/chat/completions")
                return new(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""
                        {"error":{"message":"ChatGPT is enabled but does not support this API. Check the connection and use the Responses API (/v1/responses)."}}
                        """, Encoding.UTF8, "application/json")
                };
            Assert.Equal(Endpoint + "/responses", request.RequestUri.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new StringContent(Streams.Dequeue(), Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Event(string type, object body) =>
        $"event: {type}\ndata: {JsonSerializer.Serialize(body)}\n\n";

    private const string Arguments = """{"path":"result.txt","contents":"OK"}""";

    private static object Write(string args, int number = 1) => new
    {
        type = "function_call", id = $"fc_{number}", name = "WriteFile", call_id = $"call_{number}", arguments = args, status = "completed"
    };

    private static string ToolStart(int index = 0, string? callId = null) => Event("response.output_item.added", new
    {
        type = "response.output_item.added", sequence_number = index, output_index = index,
        item = new { type = "function_call", id = $"fc_{index + 1}", name = "WriteFile",
            call_id = callId ?? $"call_{index + 1}", arguments = "", status = "in_progress" }
    });

    private static string ToolStream(string args = Arguments, string? start = null) => (start ?? ToolStart()) +
        Event("response.function_call_arguments.delta", new
        {
            type = "response.function_call_arguments.delta", sequence_number = 1, output_index = 0, item_id = "fc_1", delta = args
        }) +
        Event("response.output_item.done", new
        {
            type = "response.output_item.done", sequence_number = 2, output_index = 0, item = Write(args)
        });

    private static string End(string status = "completed", string args = Arguments) =>
        Event("response." + status, new
        {
            type = "response." + status, sequence_number = 3,
            response = new
            {
                id = "resp_tool", @object = "response", created_at = 1, status, model = Astra,
                output = new[] { Write(args) }, usage = new { input_tokens = 10, output_tokens = 7, total_tokens = 17 }
            }
        });

    private const string Reply = """
        event: response.output_text.delta
        data: {"type":"response.output_text.delta","sequence_number":1,"output_index":0,"content_index":0,"item_id":"msg_1","delta":"OK"}

        event: response.completed
        data: {"type":"response.completed","sequence_number":2,"response":{"id":"resp_1","object":"response","created_at":1,"status":"completed","model":"openai/gpt-6.3-astra","output":[{"type":"message","id":"msg_1","status":"completed","role":"assistant","content":[{"type":"output_text","text":"OK","annotations":[]}]}],"usage":{"input_tokens":12,"output_tokens":2,"total_tokens":14}}}


        """;

    [Fact]
    public async Task AutomaticVisionUsesAnIsolatedConsentedAstraRequest()
    {
        var catalog = ProviderCatalog.Parse("""
            {"providers":{"kilo-gateway":{"baseUrl":"https://ai-gateway.kilo.ai/api/v1",
            "apiKey":"fixture","models":{"openai/gpt-6.3-astra":{},"eyes":{"imageInput":true}}},
            "disabled":{"baseUrl":"https://ai-gateway.kilo.ai/api/v1","apiKey":"fixture",
            "models":{"openai/gpt-6.3-astra":{"imageInput":false}}}}}
            """);
        var resolution = ProviderResolution.Isolated(new Dictionary<string,string?>(), catalog);
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "kilo-gateway/" + Astra, out var route, out _));
        await using var engine = new ModelTurnEngine(null);
        var vision = Assert.IsType<VisionRoute>(VisionRoute.Resolve(resolution, route, High, engine, "thread"));
        Assert.True(ChatClientFactory.TryResolveCatalogModel(resolution, "disabled/" + Astra, out var disabled, out _));
        Assert.Null(VisionRoute.Resolve(resolution, disabled, High, engine, "thread"));
        Assert.Equal("kilo-gateway/eyes",VisionRoute.Resolve(resolution, route,
            High with { FastMode=true, FastModelId="eyes", FastWire=FastWireKind.ModelVariantSwap }, engine, "thread")?.Target);
        Assert.Null(VisionRoute.Resolve(resolution, route with { BaseUrl="https://example.invalid/api/v1" }, High, engine, "thread"));
        Assert.Null(VisionRoute.Resolve(resolution, route, High with { FastMode=true, FastModelId="text" }, engine, "thread"));
        Assert.Null(VisionRoute.Resolve(resolution, route, High, new ScriptedTurnEngine(), "thread"));

        using var gateway = new Gateway();
        gateway.Streams.Enqueue(Reply.Replace("OK","PASS"));
        using var http = new HttpClient(gateway);
        var root = Directory.CreateTempSubdirectory("janus-vision-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName,"window.svg"),
                """<svg width="16" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="2" height="2"/></svg>""");
            var gate = new ApprovalGate();
            var request = new TurnRequest("thread","turn",root.FullName,"PRIVATE_HISTORY",new CodingLiteMode(),
                Model:route,ApprovalPolicy:ApprovalPolicyKind.Bypass)
                { Vision=vision with { Create=()=>ChatClientFactory.CreateChatClient(route,"thread",High,http) } };
            var approvals = 0;
            using var tools = new WorkspaceTools(request,gate,e =>
            {
                if (e is ApprovalRequestedEvent ask)
                {
                    Assert.Empty(gateway.Requests);
                    Assert.True(gate.TryResolve(ask.ApprovalId, ++approvals == 2));
                }
                return Task.CompletedTask;
            },default);
            await tools.ViewImageAsync("window.svg","board","ui","bounds");
            Assert.Empty(gateway.Requests);
            var result = await tools.ViewImageAsync("window.svg","board","ui","bounds");
            Assert.Equal(2,approvals);
            Assert.Contains("PASS",result);
            var body = Assert.Single(gateway.Requests);
            Assert.Equal(Astra,body["model"]!.GetValue<string>());
            Assert.Equal("high",body["reasoning"]!["effort"]!.GetValue<string>());
            Assert.True(body["max_output_tokens"]!.GetValue<int>() > 16);
            Assert.DoesNotContain("PRIVATE_HISTORY",body.ToJsonString());
            Assert.True(body["tools"] is null || body["tools"]!.AsArray().Count == 0);
            var content = Assert.Single(body["input"]!.AsArray())!["content"]!.AsArray();
            Assert.Equal(2,content.Count);
            Assert.Contains("bounds",content[0]!["text"]!.ToString());
            Assert.StartsWith("data:image/png;base64,",content[1]!["image_url"]!.ToString());
            var main = new List<ChatMessage>();
            tools.AppendImages(main);
            Assert.Empty(main);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task AstraHighUsesResponsesWithoutTryingChatCompletions()
    {
        using var gateway = new Gateway();
        gateway.Streams.Enqueue(Reply);
        using var http = new HttpClient(gateway);
        using var client = ChatClientFactory.CreateChatClient(Model, "session", High, http);
        var response = await client.GetStreamingResponseAsync("Reply OK").ToChatResponseAsync();
        Assert.Equal("OK", response.Text);
        Assert.Equal(12, response.Usage?.InputTokenCount);
        var request = Assert.Single(gateway.Requests);
        Assert.Equal(Astra, request["model"]!.GetValue<string>());
        Assert.Equal("high", request["reasoning"]!["effort"]!.GetValue<string>());
        Assert.True(request["stream"]!.GetValue<bool>());
        Assert.False(request["store"]!.GetValue<bool>());
        Assert.NotNull(request["input"]);
        Assert.Null(request["messages"]);
        Assert.Null(request["reasoning_effort"]);
    }

    [Fact]
    public void ProgressHistoryIsBoundedAndTransientEvenWithCollidingLocalCallIds()
    {
        var prompt = new ChatMessage(ChatRole.User,"work");
        var history = new List<ChatMessage> {prompt};
        var prefix = new LiveTurnState.Prefix(32000);
        IReadOnlyList<ChatMessage> Project(string state, long room = 8000) =>
            prefix.Project(history,prompt,state,WorkspaceToolLimits.Default,room);
        static string[] Results(IReadOnlyList<ChatMessage> sent) =>
            sent.SelectMany(m=>m.Contents).OfType<FunctionResultContent>().Select(c=>c.Result!.ToString()!).ToArray();
        var first = Project("initial");
        Assert.Equal(["initial"],Results(first));
        history.Add(new(ChatRole.User,"steer"));
        var second = Project("changed");
        Assert.Equal(["initial","changed"],Results(second));
        Assert.Equal(second, Project("changed"));
        Assert.Empty(Results(history));

        history.Add(new(ChatRole.Assistant,[new FunctionCallContent("janus_live_state","ReadFile",new Dictionary<string,object?>())]));
        history.Add(new(ChatRole.Tool,[new FunctionResultContent("janus_live_state","unchanged file")]));
        var afterCollision = Project("updated");
        Assert.Equal(["unchanged file","updated"],Results(afterCollision));
        var calls = afterCollision.SelectMany(m=>m.Contents).OfType<FunctionCallContent>().Select(c=>c.CallId).ToArray();
        Assert.Equal(calls.Distinct(),calls);
        Assert.Equal(calls,afterCollision.SelectMany(m=>m.Contents).OfType<FunctionResultContent>().Select(r=>r.CallId));
        Assert.Equal(["unchanged file","latest"], Results(Project("latest",0)));
        history = [prompt]; // The loop replaces its list on both trim and handoff.
        Assert.Equal(["latest"],Results(Project("latest")));
        Assert.Empty(Results(Project("")));
        Assert.Equal(["initial"],Results(first));
    }

    [Fact]
    public void PrefixDiagnosticsCompareOnlyLocalMessagesAndNeverExportTheirContents()
    {
        var tracker = new PromptPrefixTracker();
        var prompt = new ChatMessage(ChatRole.User,"private");
        var options = new ChatOptions { Instructions="private instructions" };
        ChatMessage Tool(string data) => new(ChatRole.Tool,[new FunctionResultContent("private-id",data)]);
        Assert.Null(tracker.Observe([prompt,Tool("private-data")],options));
        Assert.Equal(new PromptPrefix(2,2,null,"same"),tracker.Observe([prompt,Tool("private-data")],options));
        var changed = tracker.Observe([prompt,Tool("private-update")],options);
        Assert.Equal(new PromptPrefix(2,1,2,"tool_result"),changed);
        Assert.DoesNotContain("private",JsonSerializer.Serialize(changed));
        Assert.Equal(new PromptPrefix(2,1,2,"shorter"),tracker.Observe([prompt],options));
        options.Instructions = "reloaded";
        Assert.Equal("instructions",tracker.Observe([prompt],options)!.Change);
        options.Tools = [AIFunctionFactory.Create(() => "done","Tool")];
        Assert.Equal("tools",tracker.Observe([prompt],options)!.Change);
    }

    [Fact]
    public async Task ProgressKeepsThePreviousResponsesInputThroughToolsAndPlanChanges()
    {
        using var gateway = new Gateway();
        void Step(int id, string name, string args) =>
            gateway.Streams.Enqueue((ToolStream(args) + End(args: args))
                .Replace("WriteFile", name).Replace("call_1", $"call_{id}").Replace("fc_1", $"fc_{id}"));
        Step(1, "TaskCreate", """{"id":"a","label":"work","note":"first-note"}""");
        Step(2, "ListDir", "{}");
        Step(3, "TaskUpdate", """{"id":"a","status":"completed","note":"second-note"}""");
        Step(4, "TaskList", "{}");
        gateway.Streams.Enqueue(Reply);
        using var http = new HttpClient(gateway);
        using var client = ChatClientFactory.CreateChatClient(Model, "session", High, http);
        await using var engine = new CodingLiteTurnEngine(client);
        var workspace = Directory.CreateTempSubdirectory("janus-kilo-prefix-");
        try
        {
            var request = new TurnRequest("session","turn",workspace.FullName,"plan",new CodingLiteMode(),Model:Model);
            var events = new List<RuntimeEvent>();
            await foreach (var ev in engine.RunAsync(request,new ApprovalGate(),new SteerMailbox(),default)) events.Add(ev);
            Assert.IsType<TurnCompletedEvent>(events.Last());
            Assert.Equal(5,gateway.Requests.Count);
            JsonArray previous = [];
            foreach (var body in gateway.Requests)
            {
                var input = body["input"]!.AsArray();
                Assert.True(input.Count > previous.Count);
                Assert.True(previous.Zip(input).All(pair => JsonNode.DeepEquals(pair.First,pair.Second)),
                    "A previous input item changed at a tool boundary.");
                Assert.False(body["store"]!.GetValue<bool>());
                Assert.Null(body["previous_response_id"]);
                Assert.Null(body["prompt_cache_options"]);
                Assert.DoesNotContain("first-note",body["instructions"]!.ToString());
                previous = input;
            }
            var snapshots = previous.Where(m => m?["type"]?.ToString()=="function_call_output"
                && m["output"]!.ToString().Contains("Current Task Board")).ToArray();
            Assert.Equal(2,snapshots.Length);
            Assert.Contains("first-note",snapshots[0]!["output"]!.ToString());
            Assert.Contains("second-note",snapshots[1]!["output"]!.ToString());
        }
        finally { workspace.Delete(true); }
    }

    [Fact]
    public async Task CodingTurnApprovesOnceAndReplaysToolOutputWithoutServerState()
    {
        using var gateway = new Gateway();
        gateway.Streams.Enqueue(ToolStream() + End());
        gateway.Streams.Enqueue(Reply);
        using var http = new HttpClient(gateway);
        var caps = ModelCapabilityRegistry.Resolve(Model.ProviderId, Model.Model, null, Model.BaseUrl);
        var options = new ModelOptions("high");
        using var client = ChatClientFactory.CreateChatClient(Model, "session",
            ModelCapabilityRegistry.ResolveEffective(options, caps), http);
        await using var engine = new CodingLiteTurnEngine(client);
        var workspace = Directory.CreateTempSubdirectory("janus-kilo-");
        try
        {
            var request = new TurnRequest("session", "turn", workspace.FullName, "write", new CodingLiteMode(),
                Model: Model, ModelCapabilities: caps, ModelOptions: options);
            var gate = new ApprovalGate();
            var events = new List<RuntimeEvent>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await foreach (var ev in engine.RunAsync(request, gate, new SteerMailbox(), timeout.Token))
            {
                events.Add(ev);
                if (ev is ApprovalRequestedEvent approval)
                {
                    Assert.Equal(ApprovalKind.WriteFile, approval.Kind);
                    Assert.True(gate.TryResolve(approval.ApprovalId, true));
                }
            }

            Assert.Empty(events.OfType<TurnFailedEvent>());
            Assert.IsType<TurnCompletedEvent>(events.Last());
            Assert.Single(events.OfType<ApprovalRequestedEvent>());
            Assert.Equal("OK", File.ReadAllText(Path.Combine(workspace.FullName, "result.txt")));
            Assert.Equal(2, gateway.Requests.Count);
            Assert.All(gateway.Requests, body =>
            {
                Assert.Equal("high", body["reasoning"]!["effort"]!.GetValue<string>());
                Assert.False(body["store"]!.GetValue<bool>());
                Assert.Null(body["previous_response_id"]);
                Assert.NotNull(body["instructions"]);
                Assert.Contains(body["tools"]!.AsArray(), t => t!["type"]!.ToString() == "function"
                    && t["name"]!.ToString() == "WriteFile" && t["parameters"] != null);
            });
            var input = gateway.Requests[1]["input"]!.AsArray();
            var call = Assert.Single(input, i => i!["type"]!.ToString() == "function_call");
            var result = Assert.Single(input, i => i!["type"]!.ToString() == "function_call_output");
            Assert.Equal("call_1", call!["call_id"]!.ToString());
            Assert.Equal("call_1", result!["call_id"]!.ToString());
            Assert.NotNull(result["output"]);
            Assert.DoesNotContain("resp_tool", input.ToJsonString());
        }
        finally { workspace.Delete(true); }
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("missing-start")]
    [InlineData("changed-id")]
    [InlineData("abandoned-call")]
    [InlineData("incomplete")]
    [InlineData("failed")]
    [InlineData("changed")]
    [InlineData("duplicate")]
    public async Task InvalidResponsesDoNotReleasePendingToolCalls(string failure)
    {
        const string duplicate = """{"path":"a","path":"b","contents":"OK"}""";
        using var gateway = new Gateway();
        gateway.Streams.Enqueue(failure switch
        {
            "truncated" => ToolStream(),
            "missing-start" => ToolStream(start: "") + End(),
            "changed-id" => ToolStream(start: ToolStart(callId: "call_2")) + End(),
            "abandoned-call" => ToolStream() + ToolStart(1) + End(),
            "changed" => ToolStream() + End(args: "{}"),
            "duplicate" => ToolStream(duplicate) + End(args: duplicate),
            _ => ToolStream() + End(failure)
        });
        using var http = new HttpClient(gateway);
        using var client = ChatClientFactory.CreateChatClient(Model, "session", High, http);
        var calls = new List<FunctionCallContent>();
        var error = await Record.ExceptionAsync(async () =>
        {
            await foreach (var update in client.GetStreamingResponseAsync("write"))
                calls.AddRange(update.Contents.OfType<FunctionCallContent>());
        });
        Assert.Empty(calls);
        if (failure == "truncated") Assert.IsType<HttpIOException>(error);
        else Assert.IsType<IncompleteResponseException>(error);
    }

    [Fact]
    public async Task ParallelCallsFollowFinalOutputOrderEvenWhenSecondCallFinishesFirst()
    {
        using var gateway = new Gateway();
        gateway.Streams.Enqueue(ToolStart() + ToolStart(1) +
            Event("response.output_item.done", new { type = "response.output_item.done", sequence_number = 2,
                output_index = 1, item = Write("{}", 2) }) +
            Event("response.output_item.done", new { type = "response.output_item.done", sequence_number = 3,
                output_index = 0, item = Write(Arguments) }) +
            Event("response.completed", new { type = "response.completed", sequence_number = 4,
                response = new { id = "resp_two", @object = "response", created_at = 1, status = "completed", model = Astra,
                    output = new[] { Write(Arguments), Write("{}", 2) } } }));
        using var http = new HttpClient(gateway);
        using var client = ChatClientFactory.CreateChatClient(Model, "session", High, http);
        var response = await client.GetStreamingResponseAsync("write").ToChatResponseAsync();
        Assert.Equal(["call_1", "call_2"], response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId));
    }

    [Fact]
    public async Task KiloGpt5PreservesExplicitPriorityAndDropsPrivateReasoning()
    {
        using var gateway = new Gateway();
        gateway.Streams.Enqueue(Event("response.reasoning_summary_text.delta", new
        {
            type = "response.reasoning_summary_text.delta", sequence_number = 0, output_index = 0,
            item_id = "rs_1", summary_index = 0, delta = "private-marker"
        }) + Reply);
        using var http = new HttpClient(gateway);
        var settings = Model with { Model = "openai/gpt-5.4-mini" };
        var effective = High with { FastMode = true, FastWire = FastWireKind.ServiceTierPriority };
        using var client = ChatClientFactory.CreateChatClient(settings, "session", effective, http);
        var text = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync("Reply OK"))
        {
            Assert.Null(update.RawRepresentation);
            Assert.DoesNotContain(update.Contents, c => c is TextReasoningContent);
            text.Append(update.Text);
        }
        Assert.Equal("OK", text.ToString());
        var request = Assert.Single(gateway.Requests);
        Assert.Equal(settings.Model, request["model"]!.ToString());
        Assert.Equal("priority", request["service_tier"]!.ToString());
    }

    [Fact]
    public async Task FastVariantKeepsExactEffortAndStatelessAuxiliaryRequest()
    {
        using var gateway = new Gateway();
        gateway.Streams.Enqueue(Reply);
        using var http = new HttpClient(gateway);
        var settings = Model with { BaseUrl = Endpoint + "/", ProviderId = "renamed" };
        var effective = High with { ThinkingLevel = "max", FastMode = true, FastModelId = Astra + "-fast" };
        using var client = ChatClientFactory.CreateChatClient(settings, "session", effective, http);
        var response = await client.GetResponseAsync("Reply OK", new ChatOptions
        {
            ConversationId = "resp_previous", Reasoning = new() { Effort = ReasoningEffort.ExtraHigh }
        });
        Assert.Equal("OK", response.Text);
        var body = Assert.Single(gateway.Requests);
        Assert.Equal(Astra + "-fast", body["model"]!.ToString());
        Assert.Equal("max", body["reasoning"]!["effort"]!.ToString());
        Assert.False(body["store"]!.GetValue<bool>());
        Assert.Null(body["previous_response_id"]);
        Assert.Null(body["conversation"]);
        Assert.Null(body["service_tier"]);
    }

    [Theory]
    [InlineData(Endpoint, "kilo-auto/efficient")]
    [InlineData(Endpoint, "anthropic/claude-sonnet-4.6")]
    [InlineData(Endpoint, "openai/gpt-oss-120b")]
    [InlineData("https://other.example/api/v1", Astra)]
    [InlineData("https://ai-gateway.kilo.ai/proxy/v1", Astra)]
    [InlineData("http://ai-gateway.kilo.ai/api/v1", Astra)]
    [InlineData("https://ai-gateway.kilo.ai:444/api/v1", Astra)]
    public void OtherRoutesStillUseChatCompletions(string endpoint, string model)
    {
        using var client = ChatClientFactory.CreateChatClient(Model with { BaseUrl = endpoint, Model = model });
        Assert.NotNull(client.GetService<OpenAI.Chat.ChatClient>());
    }
}
